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
        [DllImport("obribbon")]
        private static extern int OBUpdateRibbon(int uid, IntPtr positions, IntPtr indices);

        private readonly MeshFilter m_Filter;
        private readonly Vector3[] m_Positions;
        private int[] m_Indices;
        private bool m_Pending;
        public int Completed { get; private set; }
        public int Error { get; private set; }

        public RawRibbon(MeshFilter filter, Vector3[] positions, int[] indices)
        {
            if (positions.Length != 9984 || indices.Length != 29640)
                throw new ArgumentException("Unexpected ribbon capacity");
            m_Filter = filter;
            m_Positions = positions;
            m_Indices = indices;
        }

        public bool Ready => !m_Pending && Error == 0;

        public void Submit()
        {
            if (!Ready) throw new InvalidOperationException($"Pending or failed ribbon update {Error}");
            m_Pending = true;
            SpatialAdapterRuntime.Instance._backendCallerQueue.Enqueue(this);
        }

        public int Run()
        {
            GCHandle vertices = default, indices = default;
            try
            {
                var uid = SpatialAdapterRuntime.Instance.GetUid(m_Filter.gameObject);
                if (uid < 0) return Error = -10;
                vertices = GCHandle.Alloc(m_Positions, GCHandleType.Pinned);
                if (m_Indices != null) indices = GCHandle.Alloc(m_Indices, GCHandleType.Pinned);
                Error = OBUpdateRibbon(uid, vertices.AddrOfPinnedObject(),
                    indices.IsAllocated ? indices.AddrOfPinnedObject() : IntPtr.Zero);
                if (Error == 0)
                {
                    ++Completed;
                    m_Indices = null;
                }
                else Debug.LogError($"[OBAdapter] FAILED uid={uid} error={Error} completed={Completed}");
                return Error;
            }
            finally
            {
                if (vertices.IsAllocated) vertices.Free();
                if (indices.IsAllocated) indices.Free();
                m_Pending = false;
            }
        }
    }
}
#endif