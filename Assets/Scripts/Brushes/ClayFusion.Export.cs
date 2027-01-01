// Copyright 2026 The Tilt Brush Authors
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace TiltBrush
{
    public sealed partial class ClayFusion
    {
        internal bool Pending => m_Dirty || m_Queued || m_Bake != null;
        internal bool Exporting { get; private set; }

        // A mass is keyed by its first additive stroke. Only that stroke emits geometry.
        // Other members and fully carved masses are replaced by an empty result.
        internal bool TryGetExportSurface(Stroke stroke, out Mesh mesh)
        {
            if (Pending) { throw new InvalidOperationException("Clay mesh is busy."); }
            mesh = null;
            if (!m_Hidden.Contains(stroke)) { return false; }
            if (m_Published.TryGetValue(stroke, out var surface) && surface.mesh.vertexCount > 0)
            {
                mesh = surface.mesh;
            }
            return true;
        }

        internal static IEnumerable<GeometryPool> ExportGeometry(Mesh mesh, int vertexLimit)
        {
            var geometry = new GeometryPool { Layout = ClayBrush.Layout };
            var readable = ReadSurface(mesh);
            try { geometry.Append(readable); }
            finally { ReleaseMesh(readable); }

            if (geometry.NumVerts <= vertexLimit)
            {
                yield return geometry;
                yield break;
            }

            // The collector normally splits between strokes. A single fused surface
            // can exceed the limit, so remap whole triangles into independent pools.
            var indices = new Dictionary<int, int>();
            var part = new GeometryPool { Layout = ClayBrush.Layout };
            for (int i = 0; i < geometry.m_Tris.Count; i += 3)
            {
                if (part.NumVerts + 3 > vertexLimit)
                {
                    yield return part;
                    indices.Clear();
                    part = new GeometryPool { Layout = ClayBrush.Layout };
                }
                for (int j = i; j < i + 3; ++j)
                {
                    int src = geometry.m_Tris[j];
                    if (!indices.TryGetValue(src, out int dst))
                    {
                        dst = part.NumVerts;
                        indices.Add(src, dst);
                        part.m_Vertices.Add(geometry.m_Vertices[src]);
                        part.m_Normals.Add(geometry.m_Normals[src]);
                        part.m_Colors.Add(geometry.m_Colors[src]);
                        part.m_Texcoord0.v4.Add(geometry.m_Texcoord0.v4[src]);
                    }
                    part.m_Tris.Add(dst);
                }
            }
            if (part.NumVerts > 0) { yield return part; }
        }

        // GPU surfaces have no CPU-side vertex data. Leave the live buffers intact.
        static Mesh ReadSurface(Mesh source)
        {
            using var vertices = source.GetVertexBuffer(0);
            using var indices = source.GetIndexBuffer();
            var vb = AsyncGPUReadback.Request(vertices);
            var ib = AsyncGPUReadback.Request(indices);
            vb.WaitForCompletion();
            ib.WaitForCompletion();
            if (vb.hasError || ib.hasError)
            {
                throw new InvalidOperationException("Could not read Clay mesh for export.");
            }

            var copy = new Mesh { name = source.name, hideFlags = HideFlags.HideAndDontSave };
            try
            {
                copy.SetVertexBufferParams(source.vertexCount, source.GetVertexAttributes());
                var data = vb.GetData<uint>();
                copy.SetVertexBufferData(data, 0, 0, data.Length);
                var triangles = ib.GetData<uint>();
                copy.SetIndexBufferParams(triangles.Length, IndexFormat.UInt32);
                copy.SetIndexBufferData(triangles, 0, 0, triangles.Length);
                copy.SetSubMesh(0, new SubMeshDescriptor(0, triangles.Length));
                copy.RecalculateBounds();
                return copy;
            }
            catch
            {
                ReleaseMesh(copy);
                throw;
            }
        }

        internal IDisposable PrepareGlb()
        {
            if (Pending || Exporting) { throw new InvalidOperationException("Clay mesh is busy."); }
            var scope = new GlbMeshes(this);
            try
            {
                Exporting = true;
                if (m_Pool == null) { return scope; }
                foreach (var surface in m_Published.Values)
                {
                    if (surface.mesh.vertexCount == 0) { continue; }
                    scope.Replace(surface.renderer.GetComponent<MeshFilter>(), ReadSurface(surface.mesh));
                }
                // Keep the source MeshFilters intact. Keep Strokes flushes and
                // validates all live batches, even those excluded from the GLB.
                GeometryPool source = null;
                foreach (var batch in m_Pool.m_Batches)
                {
                    // Shader visibility masks don't travel with a GLB. Include just
                    // the original subsets that have no published replacement.
                    foreach (var subset in batch.m_Groups)
                    {
                        if (!subset.m_Active || subset.m_VertLength == 0 || m_Hidden.Contains(subset.m_Stroke))
                        {
                            continue;
                        }
                        source ??= new GeometryPool { Layout = ClayBrush.Layout };
                        source.Append(subset);
                    }
                }
                if (source != null) { scope.IncludeSources(source); }
                return scope;
            }
            catch
            {
                scope.Dispose();
                throw;
            }
        }

        sealed class GlbMeshes : IDisposable
        {
            readonly ClayFusion m_Owner;
            readonly List<(MeshFilter filter, Mesh original, Mesh temporary)> m_Swaps = new();
            Surface m_Unfused;

            internal GlbMeshes(ClayFusion owner) { m_Owner = owner; }

            internal void IncludeSources(GeometryPool source)
            {
                m_Unfused = m_Owner.CreateSurface(ClayField.Upload(source, ClayField.Surface.Separate));
                m_Unfused.renderer.enabled = true;
            }

            internal void Replace(MeshFilter filter, Mesh temporary)
            {
                m_Swaps.Add((filter, filter.sharedMesh, temporary));
                filter.sharedMesh = temporary;
            }

            public void Dispose()
            {
                m_Unfused?.Release();
                m_Unfused = null;
                foreach (var (filter, original, temporary) in m_Swaps)
                {
                    if (filter) { filter.sharedMesh = original; }
                    if (temporary) { ReleaseMesh(temporary); }
                }
                m_Swaps.Clear();
                m_Owner.Exporting = false;
            }
        }
    }
}
