// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace TiltBrush
{
    // Only live renderers own a shell. Linked shapes, editing and export use the original mesh.
    internal sealed class TransparentShell : MonoBehaviour
    {
        private MeshFilter m_Filter;
        private Mesh m_Source;
        private Mesh m_Display;

        internal static Mesh Source(MeshFilter filter) =>
            filter.TryGetComponent<TransparentShell>(out var shell) && filter.sharedMesh == shell.m_Display
                ? shell.m_Source : filter.sharedMesh;

        internal static void Set(MeshFilter filter, bool enabled, bool[] slots = null)
        {
            var source = filter.sharedMesh;
            if (filter.TryGetComponent<TransparentShell>(out var shell) && source == shell.m_Display)
                source = shell.m_Source;
            if (!enabled || source == null || !source.isReadable)
            {
                if (shell != null)
                {
                    filter.sharedMesh = source;
                    shell.Release();
                }
                return;
            }

            if (shell == null) shell = filter.gameObject.AddComponent<TransparentShell>();
            // Material slider changes do not change the geometry of a procedural shape.
            if (slots == null && shell.m_Source == source && shell.m_Display != null)
            {
                if (filter.sharedMesh != shell.m_Display) filter.sharedMesh = shell.m_Display;
                return;
            }
            shell.Release();
            shell.m_Filter = filter;
            shell.m_Source = source;
            shell.m_Display = Create(source, slots);
            filter.sharedMesh = shell.m_Display;
        }

        internal void SetExporting(bool exporting)
        {
            if (m_Display != null && m_Filter.sharedMesh == (exporting ? m_Display : m_Source))
                m_Filter.sharedMesh = exporting ? m_Source : m_Display;
        }

        private void OnDestroy() => Release();

        private void Release()
        {
            if (m_Display != null)
            {
                if (Application.isPlaying) Destroy(m_Display);
                else DestroyImmediate(m_Display);
            }
            m_Source = m_Display = null;
        }

        internal static Mesh Create(Mesh source, bool[] slots = null)
        {
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var colors = new List<Color32>();
            var uvs = new List<Vector4>();
            source.GetVertices(positions);
            source.GetNormals(normals);
            source.GetColors(colors);
            source.GetUVs(0, uvs);
            var triangles = new List<int>[source.subMeshCount];
            var inner = new Dictionary<int, int>();
            for (int i = 0; i < triangles.Length; ++i)
            {
                var indices = triangles[i] = new List<int>();
                source.GetTriangles(indices, i);
                if (slots == null || slots[i])
                    AddInterior(indices, positions, normals, colors, inner, uvs);
            }

            var mesh = new Mesh
            {
                name = $"{source.name} (transparent shell)",
                indexFormat = positions.Count > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            mesh.SetVertices(positions);
            mesh.SetNormals(normals);
            if (colors.Count != 0) mesh.SetColors(colors);
            if (uvs.Count != 0) mesh.SetUVs(0, uvs);
            mesh.subMeshCount = triangles.Length;
            for (int i = 0; i < triangles.Length; ++i) mesh.SetTriangles(triangles[i], i, false);
            mesh.bounds = source.bounds;
            return mesh;
        }

        // Back-face culling selects one copy of each triangle. Blend the inside before
        // the outside in the same draw, regardless of the order of the original faces.
        internal static void AddInterior(List<int> indices, List<Vector3> positions, List<Vector3> normals,
            List<Color32> colors, Dictionary<int, int> inner, List<Vector4> uvs = null)
        {
            int Interior(int vertex)
            {
                if (inner.TryGetValue(vertex, out int copy)) return copy;
                copy = positions.Count;
                inner.Add(vertex, copy);
                positions.Add(positions[vertex]);
                normals.Add(-normals[vertex]);
                if (colors.Count != 0) colors.Add(colors[vertex]);
                if (uvs != null && uvs.Count != 0) uvs.Add(uvs[vertex]);
                return copy;
            }

            int count = indices.Count;
            indices.AddRange(indices);
            for (int i = 0; i < count; i += 3)
            {
                indices[i] = Interior(indices[count + i]);
                indices[i + 1] = Interior(indices[count + i + 2]);
                indices[i + 2] = Interior(indices[count + i + 1]);
            }
        }
    }
}
