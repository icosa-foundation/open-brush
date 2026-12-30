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
    // One display mesh per clay batch pool (and therefore per canvas). The batches
    // remain authoritative for picking, save, undo, transforms and playback.
    public sealed class ClayFusion : MonoBehaviour
    {
        static readonly int BakedVertices = Shader.PropertyToID("_ClayBakedVertices");
        BatchPool m_Pool;
        MeshFilter m_Filter;
        MeshRenderer m_Renderer;
        MaterialPropertyBlock m_Properties;
        float m_MinPressure, m_BakeAfter;
        bool m_Dirty;
        CancellationTokenSource m_Cancel;
        Task m_Bake;
        ClayField.TileCache m_Published;
        bool m_GpuFailed;

        internal static ClayFusion Create(BatchPool pool, BrushDescriptor descriptor)
        {
            var owner = pool.Owner.Canvas;
            var root = new GameObject("Clay surface") { layer = owner.gameObject.layer };
            root.transform.SetParent(owner.transform, false);
            var fusion = root.AddComponent<ClayFusion>();
            fusion.m_Pool = pool;
            fusion.m_MinPressure = descriptor.PressureSizeMin(false);
            fusion.m_Filter = root.AddComponent<MeshFilter>();
            fusion.m_Renderer = root.AddComponent<MeshRenderer>();
            fusion.m_Renderer.sharedMaterial = descriptor.Material;
            fusion.m_Properties = new MaterialPropertyBlock();
            fusion.enabled = false;
            return fusion;
        }

        internal void SetVisibility(bool visible) => m_Renderer.enabled = visible;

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
            m_Published = null;
            if (!m_Filter.sharedMesh) { return; }
            SetSourceMask(false);
            ReleaseMesh(m_Filter.sharedMesh);
            m_Filter.sharedMesh = null;
        }

        internal static void ReleaseMesh(Mesh mesh)
        {
            if (Application.isPlaying) { Destroy(mesh); }
            else { DestroyImmediate(mesh); }
        }

        async Task BakeAndPublish(List<ClayField.Stroke> strokes, CancellationToken token)
        {
            var timer = Stopwatch.StartNew();
            Mesh next = null;
            try
            {
                if (!m_GpuFailed && ClayField.SupportsGpu)
                {
                    try
                    {
                        var shader = Resources.Load<ComputeShader>("X/Brushes/Clay/ClaySurface");
                        if (!shader) { throw new InvalidOperationException("Missing Clay compute shader."); }
                        next = await ClayField.BakeGpuAsync(strokes, shader, token);
                    }
                    catch (Exception e) when (!token.IsCancellationRequested)
                    {
                        m_GpuFailed = true;
                        Debug.LogWarning($"[ClayFusion] Switching this canvas to CPU. {e.Message}");
                    }
                }

                token.ThrowIfCancellationRequested();
                ClayField.TileCache pending = null;
                if (!next)
                {
                    pending = new ClayField.TileCache(m_Published);
                    GeometryPool g = await BakeAsync(strokes, token, pending);
                    token.ThrowIfCancellationRequested();
                    if (g.NumVerts == 0) { RestoreSources(); return; }
                    next = ClayField.Upload(g, ClayField.Surface.Fused);
                }

                Mesh previous = m_Filter.sharedMesh;
                m_Filter.sharedMesh = next;
                next = null;
                SetSourceMask(true);
                m_Published = pending;
                if (previous) { ReleaseMesh(previous); }
                string backend = pending == null ? "GPU" : $"CPU, reused {pending.Reused}/{pending.Count} tiles";
                Debug.Log($"[ClayFusion] {backend}, {m_Filter.sharedMesh.vertexCount} vertices, submitted after {timer.Elapsed.TotalMilliseconds:F1} ms");
            }
            finally
            {
                // Invalidation can arrive between GPU completion and the main thread continuation.
                if (next) { ReleaseMesh(next); }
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
            foreach (Batch batch in m_Pool.m_Batches)
            foreach (BatchSubset subset in batch.m_Groups)
            {
                if (!subset.m_Active || subset.m_VertLength == 0) { continue; }
                Stroke source = subset.m_Stroke;
                // Don't mask a batch that we cannot reproduce faithfully.
                if (source == null || source.m_ControlPoints == null ||
                    source.m_ColorOverrideMode != ColorOverrideMode.None)
                {
                    RestoreSources();
                    return;
                }
                var stroke = Snapshot(source, m_MinPressure);
                if (stroke.points.Length < 2) { RestoreSources(); return; }
                strokes.Add(stroke);
            }
            if (strokes.Count < 2) { RestoreSources(); return; }
            m_Cancel = new CancellationTokenSource();
            m_Bake = BakeAndPublish(strokes, m_Cancel.Token);
        }

        // Mirror GeometryBrush position/pressure smoothing without retaining live
        // Stroke references on the worker. Use the stroke's canvas-local scale.
        public static ClayField.Stroke Snapshot(Stroke source, float minimumPressure)
        {
            var controls = source.m_ControlPoints;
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
            return new ClayField.Stroke(points, radius, source.m_Color, group: source.Group, radii: radii);
        }

        public static Task<GeometryPool> BakeAsync(List<ClayField.Stroke> strokes, CancellationToken token)
            => BakeAsync(strokes, token, null);

        static Task<GeometryPool> BakeAsync(List<ClayField.Stroke> strokes, CancellationToken token,
            ClayField.TileCache cache)
        {
            return Task.Run(() =>
            {
                var (step, blend, reach) = Settings(strokes, token);
                return ClayField.BuildGeometry(strokes, blend, reach,
                    ClayField.Surface.Fused, step, token, cache);
            }, token);
        }

        internal static (float step, float blend, float reach) Settings(List<ClayField.Stroke> strokes, CancellationToken token)
        {
            float smallest = float.MaxValue;
            foreach (var stroke in strokes)
            {
                token.ThrowIfCancellationRequested();
                if (stroke.radii == null) { smallest = Mathf.Min(smallest, stroke.radius); }
                else
                {
                    foreach (float radius in stroke.radii) { smallest = Mathf.Min(smallest, radius); }
                }
            }
            // Fixed physical spacing for this bake, independent of the distance
            // between objects. Preserve thin strokes at the smallest pressure.
            float step = Mathf.Max(.000025f, smallest * .40f);
            float blend = smallest * 1.2f;
            return (step, blend, smallest * .56f);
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
            if (m_Filter && m_Filter.sharedMesh) { ReleaseMesh(m_Filter.sharedMesh); }
        }
    }
}
