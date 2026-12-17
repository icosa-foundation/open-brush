#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Runtime.InteropServices;

namespace TiltBrush
{
    internal sealed class WindowsMemoryProvider : IMemoryProvider
    {
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessCounters
        {
            public uint Size, PageFaultCount;
            public UIntPtr PeakWorkingSet, WorkingSet, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
                QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage,
                PeakPagefileUsage, PrivateUsage;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PerformanceInfo
        {
            public uint Size;
            public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable,
                SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
            public uint HandleCount, ProcessCount, ThreadCount;
        }

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();
        [DllImport("psapi.dll", SetLastError = true)]
        static extern bool GetProcessMemoryInfo(IntPtr process, out ProcessCounters counters, uint size);
        [DllImport("psapi.dll", SetLastError = true)]
        static extern bool GetPerformanceInfo(out PerformanceInfo info, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateMemoryResourceNotification(int type);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool QueryMemoryResourceNotification(IntPtr handle, out bool state);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        readonly IntPtr m_LowMemory = CreateMemoryResourceNotification(0);
        readonly int m_CreateError = Marshal.GetLastWin32Error();

        public MemorySample Read(bool refreshSystem)
        {
            long? working = null, privateBytes = null, available = null, total = null, remaining = null;
            bool? low = null;
            string error = null, systemError = null;
            if (GetProcessMemoryInfo(GetCurrentProcess(), out var process,
                (uint)Marshal.SizeOf<ProcessCounters>()))
            {
                working = checked((long)process.WorkingSet.ToUInt64());
                privateBytes = checked((long)process.PrivateUsage.ToUInt64());
            }
            else
            {
                error = $"GetProcessMemoryInfo {Marshal.GetLastWin32Error()}";
            }

            if (GetPerformanceInfo(out var info, (uint)Marshal.SizeOf<PerformanceInfo>()))
            {
                checked
                {
                    long page = (long)info.PageSize.ToUInt64();
                    available = (long)info.PhysicalAvailable.ToUInt64() * page;
                    total = (long)info.PhysicalTotal.ToUInt64() * page;
                    remaining = ((long)info.CommitLimit.ToUInt64() - (long)info.CommitTotal.ToUInt64()) * page;
                }
            }
            else
            {
                systemError = $"GetPerformanceInfo {Marshal.GetLastWin32Error()}";
            }

            if (m_LowMemory == IntPtr.Zero)
            {
                systemError = $"{systemError} CreateMemoryResourceNotification {m_CreateError}";
            }
            else if (QueryMemoryResourceNotification(m_LowMemory, out bool state))
            {
                low = state;
            }
            else
            {
                systemError = $"{systemError} QueryMemoryResourceNotification {Marshal.GetLastWin32Error()}";
            }

            return new MemorySample("Windows", FootprintMetric.WorkingSet, working, privateBytes,
                system: new SystemMemorySample(available, total, commitRemaining: remaining,
                    lowMemory: low, error: systemError), error: error);
        }

        public void Dispose()
        {
            if (m_LowMemory != IntPtr.Zero) { CloseHandle(m_LowMemory); }
        }
    }
}
#endif
