#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using UnityEngine;

namespace TiltBrush
{
    // Created, sampled and disposed on the monitor's dedicated worker.
    internal sealed class AndroidMemoryProvider : IMemoryProvider
    {
        SystemMemorySample m_System;
        string m_Source = "Android";
        long? m_Budget;
        bool m_Identified;

        public AndroidMemoryProvider()
        {
            if (AndroidJNI.AttachCurrentThread() != 0)
            {
                throw new InvalidOperationException("AndroidJNI.AttachCurrentThread failed");
            }
        }

        void Identify()
        {
            using var build = new AndroidJavaClass("android.os.Build");
            string manufacturer = build.GetStatic<string>("MANUFACTURER");
            string device = build.GetStatic<string>("DEVICE");
            m_Source = $"Android/{manufacturer}/{device}";
            // Same Build identifiers as MobileVertexLimits. Planning values only.
            // https://developers.meta.com/vr/essentials/memory-ram/
            if (string.Equals(manufacturer?.Trim(), "oculus", StringComparison.OrdinalIgnoreCase))
            {
                const long GiB = 1L << 30;
                switch (device?.Trim().ToLowerInvariant())
                {
                    case "hollywood": // Quest 2
                    case "seacliff":  // Pro
                        m_Budget = (long)(4.4 * GiB);
                        break;
                    case "eureka": // Quest 3
                    case "panther": // 3S
                        m_Budget = (long)(5.75 * GiB);
                        break;
                }
            }
            m_Identified = true;
        }

        static SystemMemorySample ReadSystem()
        {
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var manager = activity.Call<AndroidJavaObject>("getSystemService", "activity");
            using var info = new AndroidJavaObject("android.app.ActivityManager$MemoryInfo");
            manager.Call("getMemoryInfo", info);
            return new SystemMemorySample(info.Get<long>("availMem"), info.Get<long>("totalMem"),
                info.Get<long>("threshold"), lowMemory: info.Get<bool>("lowMemory"));
        }

        public MemorySample Read(bool refreshSystem)
        {
            string error = null;
            long? pss = null;
            if (!m_Identified)
            {
                try { Identify(); }
                catch (Exception ex) { error = $"Build: {ex.Message}"; }
            }
            if (refreshSystem || m_System == null || m_System.LowMemory == true || m_System.Margin < 0 ||
                MemorySample.Now - m_System.Time >= SystemMemorySample.AndroidIntervalSeconds)
            {
                try { m_System = ReadSystem(); }
                catch (Exception ex) { m_System = new SystemMemorySample(error: ex.Message); }
            }
            try
            {
                using var debug = new AndroidJavaClass("android.os.Debug");
                long kib = debug.CallStatic<long>("getPss");
                if (kib > 0) { pss = checked(kib * 1024); }
                else { error = $"{error} Invalid PSS {kib}"; }
            }
            catch (Exception ex) { error = $"{error} getPss: {ex.Message}"; }

            return new MemorySample(m_Source, FootprintMetric.Pss, pss, pssBudget: m_Budget,
                system: m_System, error: error);
        }

        public void Dispose() => AndroidJNI.DetachCurrentThread();
    }
}
#endif
