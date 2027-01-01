#if OB_RAW_RIBBON
using System;
using System.Runtime.InteropServices;
using ByteDance.PICO.SpatialAdapter;
using ByteDance.PICO.SpatialAdapter.Util;
using UnityEngine;

namespace TiltBrush.PicoSpatial
{
    // The benchmark reuses its arrays, with only one pending update at a time.
    internal sealed class RawRibbon : IFunctionCaller<int>
    {
#if OB_PROBE_UV
        public bool Additive { get; set; }
        public byte[] Attributes { get; set; }
        public int UVPhase { get; set; }
        [DllImport("obribbon")]
        private static extern int OBUpdateMeshAttributes(int uid, IntPtr positions, int vertexCapacity,
            IntPtr indices, int indexCapacity, int bind, int phase, IntPtr attributes, int additive);
#else
        [DllImport("obribbon")]
        private static extern int OBUpdateMesh(int uid, IntPtr positions, int vertexCapacity,
            IntPtr indices, int indexCapacity, int bind);
#endif

        private readonly MeshFilter m_Filter;
        private readonly Vector3[] m_Positions;
        private readonly int[] m_Indices;
        private readonly bool m_DynamicIndices;
        private bool m_Pending;
        public long LastTicks { get; private set; }
        public int Completed { get; private set; }
        public int Error { get; private set; }

        public RawRibbon(MeshFilter filter, Vector3[] positions, int[] indices, bool dynamicIndices = false)
        {
            if (positions.Length == 0 || indices.Length == 0 || indices.Length % 3 != 0)
                throw new ArgumentException("Unexpected ribbon capacity");
            m_Filter = filter;
            m_Positions = positions;
            m_Indices = indices;
            m_DynamicIndices = dynamicIndices;
        }

        public bool Ready => !m_Pending && Error == 0;

        public void Submit()
        {
            if (!Ready) throw new InvalidOperationException($"Pending or failed ribbon update {Error}");
            m_Pending = true;
            SpatialAdapterRuntime.Instance.EnqueueRibbon(this);
        }

        public int Run()
        {
            GCHandle vertices = default, indices = default;
#if OB_PROBE_UV
            GCHandle attributes = default;
#endif
            try
            {
                var uid = SpatialAdapterRuntime.Instance.GetUid(m_Filter.gameObject);
                if (uid < 0) return Error = -10;
                vertices = GCHandle.Alloc(m_Positions, GCHandleType.Pinned);
                if (Completed == 0 || m_DynamicIndices)
                    indices = GCHandle.Alloc(m_Indices, GCHandleType.Pinned);
#if OB_PROBE_UV
                if (Attributes != null)
                {
                    if (Attributes.Length != 40 * m_Positions.Length)
                        throw new ArgumentException("Invalid OBM3 attribute count");
                    attributes = GCHandle.Alloc(Attributes, GCHandleType.Pinned);
                }
#endif
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
#if OB_PROBE_UV
                Error = OBUpdateMeshAttributes(uid, vertices.AddrOfPinnedObject(), m_Positions.Length,
                    indices.IsAllocated ? indices.AddrOfPinnedObject() : IntPtr.Zero, m_Indices.Length,
                    Completed == 0 ? 1 : 0, UVPhase, attributes.IsAllocated ? attributes.AddrOfPinnedObject() : IntPtr.Zero,
                    Additive ? 1 : 0);
#else
                Error = OBUpdateMesh(uid, vertices.AddrOfPinnedObject(), m_Positions.Length,
                    indices.IsAllocated ? indices.AddrOfPinnedObject() : IntPtr.Zero, m_Indices.Length, Completed == 0 ? 1 : 0);
#endif
                LastTicks = System.Diagnostics.Stopwatch.GetTimestamp() - start;
                if (Error == 0)
                {
                    ++Completed;
                }
                else Debug.LogError($"[OBAdapter] FAILED uid={uid} error={Error} completed={Completed}");
                return Error;
            }
            finally
            {
#if OB_PROBE_UV
                if (attributes.IsAllocated) attributes.Free();
#endif
                if (vertices.IsAllocated) vertices.Free();
                if (indices.IsAllocated) indices.Free();
                m_Pending = false;
            }
        }
    }
}
#endif