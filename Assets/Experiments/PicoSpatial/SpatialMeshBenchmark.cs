using System.Collections;
using System.IO;
using System.Runtime.InteropServices;
using ByteDance.PICO.SpatialAdapter;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace TiltBrush.PicoSpatial
{
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class SpatialMeshBenchmark : MonoBehaviour
    {
        public TextAsset Fixture;
        private Mesh m_Mesh;
        private const string Tag = "[OBMeshBench]";

        private static long Nanos() => (long)(Stopwatch.GetTimestamp() * (1e9 / Stopwatch.Frequency));

#if UNITY_ANDROID && !UNITY_EDITOR
        [StructLayout(LayoutKind.Sequential)]
        private struct Timespec { public long Seconds, Nanoseconds; }

        [DllImport("libc")]
        private static extern int clock_gettime(int clock, out Timespec time);

        private static long CpuTime(int clock)
        {
            if (System.IntPtr.Size != 8 || clock_gettime(clock, out var t) != 0) { return -1; }
            return t.Seconds * 1000000000L + t.Nanoseconds;
        }
        private static long Pss()
        {
            using var debug = new AndroidJavaClass("android.os.Debug");
            return debug.CallStatic<long>("getPss");
        }
#else
        private static long CpuTime(int clock) => -1;
        private static long Pss() => -1;
#endif

        private static Vector3[] Read(BinaryReader reader, int size)
        {
            var data = new Vector3[size];
            for (int i = 0; i < size; i++)
            {
                data[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            }
            return data;
        }

        private IEnumerator Start()
        {
            var filter = GetComponent<MeshFilter>();
            using var reader = new BinaryReader(new MemoryStream(Fixture.bytes));
            int count = reader.ReadInt32(), indexCount = reader.ReadInt32();
            int tail = reader.ReadInt32(), frames = reader.ReadInt32();
            if (count != 9984 || indexCount != 29640 || tail != 32 || frames != 190)
            {
                throw new InvalidDataException("Unexpected mesh benchmark fixture");
            }
            var positions = Read(reader, count);
            var indices = new int[indexCount];
            for (int i = 0; i < indices.Length; ++i) { indices[i] = reader.ReadUInt16(); }
            var patches = Read(reader, frames * tail);
            int trial = -1;
            int target = -1;
            bool local = false, useRaw = false;
#if OB_RAW_RIBBON
            bool growth = false, resize = false, inspect = false;
            Vector3 offset = Vector3.zero;
            int cycles = 1;
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var intent = activity.Call<AndroidJavaObject>("getIntent"))
            {
                target = intent.Call<int>("getIntExtra", "ob_hz", -1);
                local = intent.Call<bool>("getBooleanExtra", "ob_local", false);
#if OB_RAW_RIBBON
                inspect = intent.Call<bool>("getBooleanExtra", "ob_inspect", false);
                offset.x = Mathf.Clamp(intent.Call<float>("getFloatExtra", "ob_x", 0f), -.28f, .28f);
                offset.y = Mathf.Clamp(intent.Call<float>("getFloatExtra", "ob_y", 0f), -.4f, .4f);
                resize = intent.Call<bool>("getBooleanExtra", "ob_resize", false);
                cycles = Mathf.Clamp(intent.Call<int>("getIntExtra", "ob_cycles", 1), 1, 50);
                growth = intent.Call<bool>("getBooleanExtra", "ob_growth", false);
                useRaw = !local && intent.Call<bool>("getBooleanExtra", "ob_raw", false);
#endif
                trial = intent.Call<int>("getIntExtra", "ob_trial", -1);
            }
#endif
            string mode = local ? "LOCAL" : useRaw ? "RAW" : "UNITY";
            int period = frames;
            if (trial >= 0) { frames = 36; }
            var wall = new long[frames];
            var cpu = new long[frames];
            var intervals = new long[frames];
            var deadline = Time.realtimeSinceStartup + 30f;
            while (SpatialCamera.Current == null || !SpatialCamera.Current.WindowOpen ||
                   SpatialAdapterRuntime.Instance == null)
            {
                if (Time.realtimeSinceStartup > deadline)
                {
                    Debug.LogError($"{Tag} FAILED waiting for Shared Space");
                    yield break;
                }
                yield return null;
            }
            var runtime = SpatialAdapterRuntime.Instance;
            Debug.Log($"{Tag} CONFIG defaultTarget={Application.targetFrameRate} displayHz={Screen.currentResolution.refreshRateRatio.value} mode={mode} requested={target}");
            if (target > 0) { Application.targetFrameRate = target; }
            m_Mesh = filter.mesh;
            m_Mesh.Clear(false);
            m_Mesh.MarkDynamic();
#if OB_RAW_RIBBON
#if OB_PROBE_VIEWER
            growth = useRaw = inspect = true;
            resize = false;
            cycles = 1;
#endif
            if (growth)
            {
                filter.transform.localPosition += offset;
                yield return PaperGrowth.Run(filter, m_Mesh, useRaw, resize, cycles, inspect);
                yield break;
            }
#endif
            m_Mesh.vertices = positions;
            m_Mesh.triangles = indices;
            m_Mesh.bounds = new Bounds(Vector3.zero, Vector3.one * .6f);
#if OB_RAW_RIBBON
            var raw = useRaw ? new RawRibbon(filter, positions, indices) : null;
            if (useRaw) raw.Submit();
            else
#endif
            runtime.SyncMesh(filter, VertexAttributeFlags.POSITION);
            for (int round = trial < 0 ? 0 : trial; round < (trial < 0 ? 3 : trial + 1); round++)
            {
                Debug.Log($"{Tag} RATE {Application.targetFrameRate}");
                Debug.Log($"{Tag} BEGIN,{round},{mode}");
                long startPss = Pss(), process = 0, alloc = 0, previous = 0;
                for (int i = trial < 0 ? -60 : -12; i <= frames; i++)
                {
                    yield return null;
                    if (!SpatialCamera.Current || !SpatialCamera.Current.WindowOpen || !Application.isFocused)
                    {
                        Debug.LogError($"{Tag} FAILED lost focus or volume");
                        yield break;
                    }
                    long now = Nanos();
                    if (i > 0) { intervals[i - 1] = now - previous; }
                    if (i == frames) { break; }
                    previous = now;
                    if (i == 0)
                    {
                        process = CpuTime(2);
                        alloc = System.GC.GetAllocatedBytesForCurrentThread();
                    }
#if OB_RAW_RIBBON
                    if (useRaw && !raw.Ready)
                    {
                        Debug.LogError($"{Tag} FAILED raw={raw.Error} completed={raw.Completed}");
                        yield break;
                    }
#endif
                    System.Array.Copy(patches, ((i + period) % period) * tail, positions, count - tail, tail);
                    long startCpu = CpuTime(3), start = Nanos();
                    m_Mesh.vertices = positions;
#if OB_RAW_RIBBON
                    if (useRaw) raw.Submit();
                    else
#endif
                    if (!local) { runtime.SyncMesh(filter, VertexAttributeFlags.POSITION); }
                    long elapsed = Nanos() - start;
                    long spent = CpuTime(3) - startCpu;
                    if (i >= 0)
                    {
                        wall[i] = elapsed;
                        cpu[i] = startCpu < 0 ? -1 : spent;
                    }
                }
                long bytes = System.GC.GetAllocatedBytesForCurrentThread() - alloc;
                long processMs = process < 0 ? -1 : (CpuTime(2) - process) / 1000000;
                long endPss = Pss();
                for (int i = 0; i < frames; i++)
                {
                    Debug.Log($"{Tag} FRAME,{round},{mode},{i},{wall[i]},{cpu[i]},{intervals[i]}");
                }
                Debug.Log($"{Tag} END,{round},{mode},{processMs},{bytes},{startPss},{endPss}");
            }
#if OB_RAW_RIBBON
            if (useRaw)
            {
                yield return null;
                if (!raw.Ready) { Debug.LogError($"{Tag} FAILED final raw={raw.Error}"); yield break; }
                Debug.Log($"{Tag} RAW completed={raw.Completed}");
            }
#endif
            Debug.Log($"{Tag} DONE");
        }

        private void OnDestroy()
        {
            if (m_Mesh != null) { Destroy(m_Mesh); }
        }
    }
}
