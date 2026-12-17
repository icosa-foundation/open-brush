using System;
using System.Threading;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;

namespace TiltBrush
{
    [Flags]
    internal enum MemoryOperation
    {
        Periodic = 0, Startup = 1, Resume = 2, Notification = 4, Load = 8, Loaded = 16,
        Clear = 32, MediaWidget = 64, Duplicate = 128, Undo = 256, Redo = 512,
        Save = 1024, SaveEnded = 2048, Autosave = 4096, AutosaveEnded = 8192, Import = 16384,
        VertexLimit = 32768
    }

    internal sealed class MemorySnapshot
    {
        public readonly MemorySample Sample;
        public readonly MemoryOperation Operation;
        public readonly double DurationMs;
        public readonly int DispatchFrame;
        public readonly int PublishFrame = Time.frameCount;
        public readonly long Managed = GC.GetTotalMemory(false);
        public readonly long UnityAllocated = Profiler.GetTotalAllocatedMemoryLong();
        public readonly int? LastVertices;
        public readonly bool LegacyExceeded;
        public readonly MemorySignal Notification;
        public readonly double? NotificationTime;
        public readonly double PublishTime = MemorySample.Now;
        public readonly MemoryAssessment Assessment;
        public readonly App.AppState State = App.CurrentState;

        public MemorySnapshot(MemorySample sample, MemoryOperation operation, double durationMs,
            MemorySignal notification, double? notificationTime, int dispatchFrame)
        {
            Sample = sample;
            Operation = operation;
            DurationMs = durationMs;
            DispatchFrame = dispatchFrame;
            Notification = notification;
            NotificationTime = notificationTime;
            Assessment = new MemoryAssessment(sample, notification, PublishTime);
            var sketch = SketchMemoryScript.m_Instance;
            if (sketch != null)
            {
                LastVertices = sketch.LastCheckedVertCount;
                LegacyExceeded = sketch.MemoryExceeded;
            }
        }
    }

    // Requests and publication are main-thread only. The worker never touches scene objects.
    internal sealed class MemoryMonitor : IDisposable
    {
        static readonly ProfilerMarker s_Tick = new ProfilerMarker("OBRamWarning.Tick");
        static readonly ProfilerMarker s_Read = new ProfilerMarker("OBRamWarning.Read");
        static readonly ProfilerMarker s_Publish = new ProfilerMarker("OBRamWarning.Publish");

        readonly object m_Gate = new object();
        readonly Thread m_Worker = null;
        bool m_Stop;
        bool m_Requested;
        MemoryOperation m_Operation;
        int m_DispatchFrame;
        MemorySample m_Result;
        double m_DurationMs;
        bool m_Busy;
        bool m_Discard;
        bool m_Paused;
        double m_NextSample;
        double m_Earliest;
        MemoryOperation m_Pending = MemoryOperation.Startup;
        volatile MemorySignal m_PendingSignal;
        double m_PendingSignalTime;
        MemorySignal m_CurrentSignal;
        double? m_CurrentSignalTime;

        public MemorySnapshot Latest { get; private set; }
        public event Action<MemorySnapshot> Changed;

        public MemoryMonitor()
        {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN || (UNITY_ANDROID && !UNITY_EDITOR)
            m_Worker = new Thread(Collect) { IsBackground = true, Name = "OBRamWarning" };
            m_Worker.Start();
#endif
            Application.lowMemory += OnLowMemory;
            Application.memoryUsageChanged += OnUsageChanged;
        }

        void QueueSignal(MemorySignal signal)
        {
            // Keep the first timestamp at the highest severity in this burst.
            // The worker releases this lock before calling the OS.
            lock (m_Gate)
            {
                if (signal <= m_PendingSignal) { return; }
                m_PendingSignalTime = MemorySample.Now;
                m_PendingSignal = signal;
            }
        }

        void OnLowMemory() => QueueSignal(MemorySignal.LowMemoryOrCritical);

        void OnUsageChanged(in ApplicationMemoryUsageChange change)
        {
            if (change.memoryUsage == ApplicationMemoryUsage.Critical) { OnLowMemory(); }
            else if (change.memoryUsage == ApplicationMemoryUsage.High)
            {
                QueueSignal(MemorySignal.High);
            }
        }

        public void Request(MemoryOperation operation) => m_Pending |= operation;

        public void Pause(bool paused)
        {
            if (m_Paused == paused) { return; }
            // A callback queued during suspension may be minutes old by the time we resume.
            // Start a fresh observation window on both transitions.
            lock (m_Gate) { m_PendingSignal = MemorySignal.None; }
            m_Paused = paused;
            if (paused)
            {
                m_Discard = m_Busy;
                m_Pending = MemoryOperation.Periodic;
                Latest = null;
            }
            else
            {
                Request(MemoryOperation.Resume);
                m_Earliest = 0;
            }
        }

        public void Tick()
        {
            using var tick = s_Tick.Auto();
            if (m_Paused) { return; }
            if (m_Busy)
            {
                var result = Volatile.Read(ref m_Result);
                if (result == null) { return; }
                m_Result = null;
                m_Busy = false;
                if (!m_Discard) { Publish(result); }
                m_Discard = false;
            }

            double now = MemorySample.Now;
            if (now < m_Earliest) { return; }
            if (m_Pending == MemoryOperation.Periodic && now < m_NextSample &&
                m_PendingSignal == MemorySignal.None) { return; }

            lock (m_Gate)
            {
                m_CurrentSignal = m_PendingSignal;
                m_CurrentSignalTime = m_CurrentSignal == MemorySignal.None ? (double?)null : m_PendingSignalTime;
                m_PendingSignal = MemorySignal.None;
            }
            if (m_CurrentSignal != MemorySignal.None) { Request(MemoryOperation.Notification); }

            m_Operation = m_Pending;
            m_DispatchFrame = Time.frameCount;
            m_Pending = MemoryOperation.Periodic;
            m_NextSample = now + MemorySample.IntervalSeconds;
            // Bound bursts from repeated edits and overlapping OS notifications.
            m_Earliest = now + 1;
            if (m_Worker == null)
            {
                Publish(new MemorySample("Unity only"));
                return;
            }
            m_Busy = true;
            lock (m_Gate)
            {
                m_Requested = true;
                Monitor.Pulse(m_Gate);
            }
        }

        void Publish(MemorySample result)
        {
            using var publish = s_Publish.Auto();
            Latest = new MemorySnapshot(result, m_Operation, m_DurationMs,
                m_CurrentSignal, m_CurrentSignalTime, m_DispatchFrame);
            Changed?.Invoke(Latest);
        }

        static IMemoryProvider CreateProvider()
        {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
            return new WindowsMemoryProvider();
#elif UNITY_ANDROID && !UNITY_EDITOR
            return new AndroidMemoryProvider();
#else
            throw new PlatformNotSupportedException();
#endif
        }

        void Collect()
        {
            IMemoryProvider provider = null;
            Profiler.BeginThreadProfiling("Open Brush", "OBRamWarning");
            try
            {
                while (true)
                {
                    lock (m_Gate)
                    {
                        while (!m_Requested && !m_Stop) { Monitor.Wait(m_Gate); }
                        if (m_Stop) { return; }
                        m_Requested = false;
                    }
                    using var read = s_Read.Auto();
                    double start = MemorySample.Now;
                    MemorySample result;
                    try
                    {
                        provider ??= CreateProvider();
                        result = provider.Read(m_Operation != MemoryOperation.Periodic);
                    }
                    catch (Exception ex)
                    {
                        result = new MemorySample("Provider failure", error: ex.Message);
                    }
                    m_DurationMs = (MemorySample.Now - start) * 1000;
                    Volatile.Write(ref m_Result, result);
                }
            }
            finally
            {
                provider?.Dispose();
                Profiler.EndThreadProfiling();
            }
        }

        public void Dispose()
        {
            Application.lowMemory -= OnLowMemory;
            Application.memoryUsageChanged -= OnUsageChanged;
            lock (m_Gate)
            {
                m_Stop = true;
                Monitor.Pulse(m_Gate);
            }
            m_Worker?.Join();
        }
    }
}
