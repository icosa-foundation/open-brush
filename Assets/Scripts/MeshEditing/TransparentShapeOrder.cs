// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using UnityEngine;

namespace TiltBrush.MeshEditing
{
    // URP sorts renderers, not the surfaces of a single transparent mesh. Keep the
    // shared recipe mesh intact: linked instances can face different directions.
    [DisallowMultipleComponent]
    public sealed class TransparentShapeOrder : MonoBehaviour
    {
        private const int BucketCount = 512;
        private MeshFilter m_Filter;
        private Mesh m_Source;
        private Mesh m_Display;
        private Vector3[] m_Centers;
        private int[] m_Indices;
        private int[] m_Ordered;
        private int[] m_Buckets;
        private readonly int[] m_Offsets = new int[BucketCount];
        private Vector3 m_LastDirection;

        internal static void Configure(GameObject root, EditableModelMaterialData settings)
        {
            var order = root.GetComponent<TransparentShapeOrder>();
            bool blend = EditableModelMaterialRenderer.NeedsBlending(settings);
            if (blend && order == null) order = root.AddComponent<TransparentShapeOrder>();
            if (order != null) order.enabled = blend;
        }

        private void OnWillRenderObject()
        {
            var camera = Camera.current;
            if (camera == null) return;
            if (m_Filter == null) m_Filter = GetComponent<MeshFilter>();
            if (m_Filter == null || m_Filter.sharedMesh == null) return;
            if (m_Display != m_Filter.sharedMesh) Bind(m_Filter.sharedMesh);

            // Project local centers onto the depth axis. Both eyes use the same order.
            var direction = transform.localToWorldMatrix.transpose.MultiplyVector(camera.transform.forward).normalized;
            if (Vector3.Dot(direction, m_LastDirection) > .99999f) return;
            m_LastDirection = direction;
            Sort(direction);
        }

        private void Bind(Mesh source)
        {
            ReleaseDisplay();
            m_Source = source;
            m_Display = Instantiate(source);
            m_Display.MarkDynamic();
            m_Filter.sharedMesh = m_Display;
            m_LastDirection = Vector3.zero;

            var vertices = source.vertices;
            var center = source.bounds.center;
            m_Indices = source.triangles;
            m_Ordered = new int[m_Indices.Length];
            m_Centers = new Vector3[m_Indices.Length / 3];
            m_Buckets = new int[m_Centers.Length];
            for (int i = 0; i < m_Centers.Length; ++i)
            {
                int j = i * 3;
                m_Centers[i] = (vertices[m_Indices[j]] + vertices[m_Indices[j + 1]] +
                    vertices[m_Indices[j + 2]]) / 3f - center;
            }
        }

        private void Sort(Vector3 direction)
        {
            // Stable counting sort. No comparison sort or per-frame array allocations.
            System.Array.Clear(m_Offsets, 0, BucketCount);
            var extents = m_Source.bounds.extents;
            float range = Mathf.Abs(direction.x) * extents.x + Mathf.Abs(direction.y) * extents.y +
                Mathf.Abs(direction.z) * extents.z;
            if (range <= 0) return;
            var axis = direction * (BucketCount * .5f / range);
            for (int i = 0; i < m_Centers.Length; ++i)
            {
                int bucket = Mathf.Clamp((int)(BucketCount * .5f - Vector3.Dot(m_Centers[i], axis)), 0, BucketCount - 1);
                m_Buckets[i] = bucket;
                ++m_Offsets[bucket];
            }
            int start = 0;
            for (int i = 0; i < BucketCount; ++i)
            {
                int count = m_Offsets[i];
                m_Offsets[i] = start;
                start += count * 3;
            }
            for (int i = 0; i < m_Centers.Length; ++i)
            {
                int bucket = m_Buckets[i];
                int dest = m_Offsets[bucket];
                m_Offsets[bucket] += 3;
                int src = i * 3;
                m_Ordered[dest] = m_Indices[src];
                m_Ordered[dest + 1] = m_Indices[src + 1];
                m_Ordered[dest + 2] = m_Indices[src + 2];
            }
            m_Display.SetTriangles(m_Ordered, 0, false);
        }

        private void ReleaseDisplay()
        {
            if (m_Display == null) return;
            if (Application.isPlaying) Destroy(m_Display);
            else DestroyImmediate(m_Display);
        }

        private void OnDisable()
        {
            if (m_Filter != null && m_Filter.sharedMesh == m_Display) m_Filter.sharedMesh = m_Source;
            ReleaseDisplay();
            m_Source = m_Display = null;
            m_Centers = null;
            m_Indices = m_Ordered = m_Buckets = null;
        }
    }
}
