// Copyright 2024 The Open Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using UnityEngine;

namespace TiltBrush
{

    public class RamLogger : MonoBehaviour
    {
        [SerializeField] private TMPro.TextMeshPro m_Text;
        private MemorySnapshot m_Displayed;

        // Operation boundaries are independent of the coalesced OS samples. In particular,
        // a save can finish before the next sample, or overlap an autosave write.
        internal sealed class OperationTrace
        {
            private static int s_NextId;
            private readonly int m_Id = ++s_NextId;
            private readonly double m_Start = MemorySample.Now;
            private readonly MemoryOperation m_Operation;

            internal OperationTrace(MemoryOperation operation, string detail)
            {
                m_Operation = operation;
                Mark("Begin", detail);
            }

            internal void Mark(string phase, string detail = null)
            {
                if (App.Instance == null || !App.Instance.RamLoggingActive) { return; }
                double now = MemorySample.Now;
                Debug.Log($"[OBRamWarning] t={now:F3} frame={Time.frameCount} event={m_Operation} " +
                    $"id={m_Id} phase={phase} elapsedMs={(now - m_Start) * 1000:F2} {detail}");
            }
        }

        internal static OperationTrace BeginOperation(MemoryOperation operation, string detail = null)
        {
            var app = App.Instance;
            return app != null && app.RamLoggingActive && app.RamMonitor != null
                ? new OperationTrace(operation, detail) : null;
        }

        static string MiB(long? bytes) => bytes.HasValue ? $"{bytes.Value / 1048576.0:F1}" : "n/a";

        internal static string Trace(MemorySnapshot snapshot)
        {
            var sample = snapshot.Sample;
            var system = sample.System;
            double now = MemorySample.Now;
            string systemAge = system == null ? "n/a" : $"{now - system.Time:F3}";
            string fraction = sample.BudgetFraction?.ToString("P1") ?? "n/a";
            string callbackDelay = snapshot.NotificationTime is double received
                ? $"{(snapshot.PublishTime - received) * 1000:F2}" : "n/a";
            return $"t={sample.Time:F3} source={sample.Source} state={snapshot.State} operation={snapshot.Operation} " +
                $"dispatchFrame={snapshot.DispatchFrame} publishFrame={snapshot.PublishFrame} " +
                $"lastVertices={snapshot.LastVertices} legacyExceeded={snapshot.LegacyExceeded} " +
                $"callback={snapshot.Notification} callbackTimeSec={snapshot.NotificationTime?.ToString("F3") ?? "n/a"} " +
                $"callbackToPublishMs={callbackDelay} " +
                $"candidateSeverity={snapshot.Assessment.Severity} " +
                $"reasons=[{snapshot.Assessment.Reasons}] queryMs={snapshot.DurationMs:F2} " +
                $"sampleAgeSec={now - sample.Time:F3} systemAgeSec={systemAge} " +
                $"MiB {sample.Metric}={MiB(sample.Footprint)} privateCommit={MiB(sample.PrivateCommit)} " +
                $"planningPssBudget={MiB(sample.PssBudget)} fraction={fraction} " +
                $"available={MiB(system?.Available)} total={MiB(system?.Total)} threshold={MiB(system?.Threshold)} " +
                $"margin={MiB(system?.Margin)} commitRemaining={MiB(system?.CommitRemaining)} " +
                $"lowMemory={system?.LowMemory?.ToString() ?? "n/a"} managed={MiB(snapshot.Managed)} " +
                $"unityAllocated={MiB(snapshot.UnityAllocated)} error={sample.Error} {system?.Error}";
        }

        void Update()
        {
            var app = App.Instance;
            var snapshot = app != null && app.RamLoggingActive ? app.RamMonitor?.Latest : null;
            if (snapshot == m_Displayed) { return; }
            m_Displayed = snapshot;
            if (snapshot == null)
            {
                m_Text.text = "";
                return;
            }

            var sample = snapshot.Sample;
            var system = sample.System;
            m_Text.text = $"{sample.Source} (MiB)\n" +
                $"{sample.Metric}: {MiB(sample.Footprint)}\n" +
                $"Available: {MiB(system?.Available)} / {MiB(system?.Total)}\n" +
                $"System margin: {MiB(system?.Margin)}\n" +
                $"Commit remaining: {MiB(system?.CommitRemaining)}\n" +
                $"Managed: {MiB(snapshot.Managed)}\n" +
                $"OS low: {system?.LowMemory?.ToString() ?? "n/a"} {snapshot.Notification}\n" +
                $"{sample.Error} {system?.Error}";
        }
    }
}
