// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace TiltBrush
{
    // One display mesh per connected mass within this clay batch pool. The batches
    // remain authoritative for picking, save, undo, transforms and playback.
    public sealed class ClayFusion : MonoBehaviour
    {
        static readonly int BakedVertices = Shader.PropertyToID("_ClayBakedVertices");
        BatchPool m_Pool;
        // An append can grow or join existing masses but cannot split one. Other
        // edits clear all surfaces, so an unchanged first index and count prove reuse.
        sealed class Surface
        {
            internal int count, last;
            internal MeshRenderer renderer;
            internal Mesh mesh;
            internal ClayField.TileCache cache;

            internal void Release()
            {
                ReleaseMesh(mesh);
                if (!renderer) { return; }
                renderer.enabled = false;
                if (Application.isPlaying) { Destroy(renderer.gameObject); }
                else { DestroyImmediate(renderer.gameObject); }
            }
        }

        Dictionary<int, Surface> m_Published = new();
        Material m_Material;
        bool m_Visible = true;
        MaterialPropertyBlock m_Properties;
        float m_MinPressure, m_BakeAfter;
        bool m_Dirty;
        CancellationTokenSource m_Cancel;
        Task m_Bake;

        internal static ClayFusion Create(BatchPool pool, BrushDescriptor descriptor)
        {
            var owner = pool.Owner.Canvas;
            var root = new GameObject("Clay surface") { layer = owner.gameObject.layer };
            root.transform.SetParent(owner.transform, false);
            var fusion = root.AddComponent<ClayFusion>();
            fusion.m_Pool = pool;
            fusion.m_MinPressure = descriptor.PressureSizeMin(false);
            fusion.m_Material = descriptor.Material;
            fusion.m_Properties = new MaterialPropertyBlock();
            fusion.enabled = false;
            return fusion;
        }

        internal void SetVisibility(bool visible)
        {
            m_Visible = visible;
            foreach (var surface in m_Published.Values) { surface.renderer.enabled = visible; }
        }

        internal void Invalidate(bool append = false)
        {
            if (m_Pool == null) { return; }
            // Several batches can change in a single command. Snapshot only once
            // after their Stroke references and control points have been assigned.
            m_Cancel?.Cancel();
            m_Dirty = true;
            m_BakeAfter = Time.unscaledTime + .06f;
            if (!append) { RestoreSources(); }
            enabled = true;
        }

        void SetSourceMask(bool baked)
        {
            foreach (Batch batch in m_Pool.m_Batches)
            {
                var renderer = batch.GetComponent<MeshRenderer>();
                renderer.GetPropertyBlock(m_Properties);
                int count = 0;
                if (baked && batch.m_Groups.Count > 0)
                {
                    BatchSubset last = batch.m_Groups[batch.m_Groups.Count - 1];
                    count = last.m_StartVertIndex + last.m_VertLength;
                }
                m_Properties.SetFloat(BakedVertices, count);
                renderer.SetPropertyBlock(m_Properties);
            }
        }

        void RestoreSources()
        {
            if (m_Published.Count == 0) { return; }
            SetSourceMask(false);
            foreach (var surface in m_Published.Values) { surface.Release(); }
            m_Published.Clear();
        }

        internal static void ReleaseMesh(Mesh mesh)
        {
            if (Application.isPlaying) { Destroy(mesh); }
            else { DestroyImmediate(mesh); }
        }

        async Task<Surface> BuildSurface(ClayMass mass, Surface old, ComputeShader shader,
            CancellationToken token)
        {
            Mesh mesh = null;
            ClayField.TileCache cache = null;
            try
            {
                // Retry a dense mass at a lower resolution. A local budget overflow
                // must not permanently disable the GPU for this or any other mass.
                for (int attempt = 0; ; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (shader)
                        {
                            try
                            {
                                mesh = await ClayField.BakeGpuAsync(mass, shader, token);
                            }
                            catch (Exception e) when (!token.IsCancellationRequested &&
                                (!(e is ClayField.GridLimit) || attempt >= 2))
                            {
                                Debug.LogWarning($"[ClayFusion] Retrying mass {mass.First} on CPU. {e.Message}");
                            }
                        }
                        if (!mesh)
                        {
                            // Merging can interleave old stroke indices. Only copy cached
                            // tiles if the previous strokes are still the exact prefix.
                            bool prefix = old != null && mass.indices[old.count - 1] == old.last;
                            cache = new ClayField.TileCache(prefix ? old.cache : null);
                            var g = await Task.Run(() => BakeCpu(mass, token, cache), token);
                            token.ThrowIfCancellationRequested();
                            if (g.NumVerts == 0) { throw new InvalidOperationException("Empty clay surface."); }
                            mesh = ClayField.Upload(g, ClayField.Surface.Fused);
                        }
                        break;
                    }
                    catch (ClayField.GridLimit) when (attempt < 2)
                    {
                        mass.Coarsen();
                    }
                }
                token.ThrowIfCancellationRequested();
                var surface = CreateSurface(mesh, "Clay mass");
                surface.count = mass.strokes.Count;
                surface.last = mass.Last;
                surface.cache = cache;
                mesh = null;
                return surface;
            }
            finally
            {
                if (mesh) { ReleaseMesh(mesh); }
            }
        }

        Surface CreateSurface(Mesh mesh, string name)
        {
            var child = new GameObject(name) { layer = gameObject.layer };
            child.transform.SetParent(transform, false);
            child.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = child.AddComponent<MeshRenderer>();
            renderer.enabled = false;
            renderer.sharedMaterial = m_Material;
            return new Surface { mesh = mesh, renderer = renderer };
        }

        async Task BakeAndPublish(List<ClayField.Stroke> strokes, List<BatchSubset> unfused,
            CancellationToken token)
        {
            var timer = Stopwatch.StartNew();
            var masses = await Task.Run(() => ClayMass.Split(strokes, token), token);
            token.ThrowIfCancellationRequested();
            var shader = ClayField.SupportsGpu ? Resources.Load<ComputeShader>("X/Brushes/Clay/ClaySurface") : null;
            var next = new Dictionary<int, Surface>();
            var pending = new List<Surface>();
            int gpu = 0, vertices = 0;
            int cursor = 0;
            // Both continuations run on Unity's main thread. Only the worker-side
            // indexing and GPU requests overlap. Never queue the entire drawing.
            async Task BuildMasses()
            {
                while (cursor < masses.Count)
                {
                    token.ThrowIfCancellationRequested();
                    var mass = masses[cursor++];
                    m_Published.TryGetValue(mass.First, out var surface);
                    if (surface == null || surface.count != mass.strokes.Count)
                    {
                        try
                        {
                            surface = await BuildSurface(mass, surface, shader, token);
                        }
                        catch
                        {
                            cursor = masses.Count; // Stop the other worker picking up new work.
                            throw;
                        }
                        pending.Add(surface);
                        token.ThrowIfCancellationRequested();
                        if (surface.cache == null) { gpu++; }
                    }
                    vertices += surface.mesh.vertexCount;
                    next.Add(mass.First, surface);
                }
            }

            try
            {
                var first = BuildMasses();
                if (shader && cursor < masses.Count)
                {
                    // Drain both workers before releasing pending meshes on failure or cancellation.
                    await Task.WhenAll(first, BuildMasses());
                }
                else
                {
                    await first;
                }
                token.ThrowIfCancellationRequested();

                // The mask hides a whole batch prefix. Keep just the exceptional
                // subsets visible with their original geometry, even between fused strokes.
                int rebuilt = pending.Count;
                if (unfused != null)
                {
                    var geometry = new GeometryPool { Layout = ClayBrush.Layout };
                    foreach (var subset in unfused) { geometry.Append(subset); }
                    var source = CreateSurface(ClayField.Upload(geometry, ClayField.Surface.Separate), "Clay source");
                    pending.Add(source);
                    next.Add(-1, source); // Mass keys are nonnegative stroke indices.
                }

                // Swap the complete set together so a cancelled bridge never hides
                // either half of a sculpture or masks a stroke still being drawn.
                SetSourceMask(true);
                foreach (var pair in m_Published)
                {
                    if (!next.TryGetValue(pair.Key, out var kept) || kept != pair.Value)
                    {
                        pair.Value.Release();
                    }
                }
                m_Published = next;
                foreach (var surface in pending) { surface.renderer.enabled = m_Visible; }
                pending.Clear();
                string work = $"{gpu} GPU, {rebuilt - gpu} CPU, {masses.Count - rebuilt} reused";
                string size = $"{strokes.Count} strokes, {masses.Count} masses, {vertices} vertices";
                Debug.Log($"[ClayFusion] {size}, {work}, submitted after {timer.Elapsed.TotalMilliseconds:F1} ms");
            }
            finally
            {
                foreach (var surface in pending) { surface.Release(); }
            }
        }

        void LateUpdate()
        {
            if (m_Bake != null)
            {
                if (!m_Bake.IsCompleted) { return; }
                if (m_Bake.IsFaulted && !m_Cancel.IsCancellationRequested)
                {
                    RestoreSources();
                    Debug.LogWarning($"[ClayFusion] Using source strokes. {m_Bake.Exception.GetBaseException()}");
                }
                m_Bake = null;
                m_Cancel.Dispose();
                m_Cancel = null;
            }
            if (!m_Dirty) { enabled = false; return; }
            if (Time.unscaledTime < m_BakeAfter) { return; }
            m_Dirty = false;
            var strokes = new List<ClayField.Stroke>();
            List<BatchSubset> unfused = null;
            foreach (Batch batch in m_Pool.m_Batches)
            foreach (BatchSubset subset in batch.m_Groups)
            {
                if (!subset.m_Active || subset.m_VertLength == 0) { continue; }
                Stroke source = subset.m_Stroke;
                if (source?.m_ControlPoints != null)
                {
                    var stroke = Snapshot(source, m_MinPressure);
                    if (stroke.points.Length >= 2)
                    {
                        strokes.Add(stroke);
                        continue;
                    }
                }
                (unfused ??= new List<BatchSubset>()).Add(subset);
            }
            if (strokes.Count == 0) { RestoreSources(); return; }
            m_Cancel = new CancellationTokenSource();
            m_Bake = BakeAndPublish(strokes, unfused, m_Cancel.Token);
        }

        // Mirror GeometryBrush position/pressure smoothing without retaining live
        // Stroke references on the worker. Use the stroke's canvas-local scale.
        public static ClayField.Stroke Snapshot(Stroke source, float minimumPressure)
        {
            var controls = source.m_ControlPoints;
            // Resolve overrides on the main thread, aligned with retained control points.
            var colors = source.m_ColorOverrideMode != ColorOverrideMode.None && source.m_OverrideColors != null
                ? new Color32[controls.Length] : null;
            var points = new Vector3[controls.Length];
            var radii = new float[controls.Length];
            float radius = .5f * Mathf.Abs(source.SizeInLocalSpace);
            float window = .2f * App.METERS_TO_UNITS * Mathf.Abs(source.m_BrushScale);
            float pressure = 0;
            int n = 0;
            for (int i = 0; i < controls.Length; ++i)
            {
                if (source.m_ControlPointsToDrop != null && source.m_ControlPointsToDrop[i]) { continue; }
                Vector3 p = controls[i].m_Pos;
                if (n > 0 && (points[n-1] - p).sqrMagnitude < 1e-10f) { continue; }
                if (n <= 1) { pressure = controls[i].m_Pressure; }
                else
                {
                    float distance = Vector3.Distance(points[n-1], p);
                    float k = Mathf.Pow(.1f, distance / Mathf.Max(window, .00001f));
                    pressure = Mathf.Lerp(controls[i].m_Pressure, pressure, k);
                }
                points[n] = p;
                if (colors != null) { colors[n] = source.GetColor(i); }
                radii[n] = Mathf.Max(.0001f, radius * Mathf.Lerp(minimumPressure, 1, pressure));
                if (n == 1) { radii[0] = radii[1]; }
                ++n;
            }
            Vector3 previous = n > 0 ? points[0] : default;
            for (int i = 1; i < n - 1; ++i)
            {
                Vector3 centre = points[i];
                points[i] = (previous + 2 * centre + points[i+1]) * .25f;
                previous = centre;
            }
            Array.Resize(ref points, n);
            Array.Resize(ref radii, n);
            if (colors != null) { Array.Resize(ref colors, n); }
            return new ClayField.Stroke(points, radius, source.m_Color, group: source.Group,
                radii: radii, pointColors: colors);
        }

        static GeometryPool BakeCpu(ClayMass mass, CancellationToken token, ClayField.TileCache cache)
            => ClayField.BuildGeometry(mass.strokes, mass.Blend, mass.Reach, ClayField.Surface.Fused,
                mass.Step, token, cache);

        // Editor comparisons expect a single aggregate geometry pool.
        public static Task<GeometryPool> BakeAsync(List<ClayField.Stroke> strokes, CancellationToken token)
        {
            return Task.Run(() =>
            {
                var result = new GeometryPool { Layout = ClayBrush.Layout };
                foreach (var mass in ClayMass.Split(strokes, token))
                {
                    var g = BakeCpu(mass, token, null);
                    result.Append(g, 0, g.NumVerts, 0, g.NumTriIndices);
                }
                return result;
            }, token);
        }

        internal void Shutdown()
        {
            m_Cancel?.Cancel();
            m_Pool = null;
            enabled = false;
            gameObject.SetActive(false);
            Destroy(gameObject);
        }

        void OnDestroy()
        {
            m_Cancel?.Cancel();
            m_Cancel?.Dispose();
            foreach (var surface in m_Published.Values) { ReleaseMesh(surface.mesh); }
        }
    }
}
