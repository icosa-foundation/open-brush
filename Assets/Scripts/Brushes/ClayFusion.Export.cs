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

        // GPU surfaces have no CPU-side vertex data. UnityGLTF needs a readable copy
        // for its synchronous traversal. Leave the original mesh and buffers intact.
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
                throw new InvalidOperationException("Could not read Clay mesh for GLB export.");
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
