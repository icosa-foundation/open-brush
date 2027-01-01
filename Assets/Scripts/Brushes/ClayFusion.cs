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
    // One display mesh per connected mass on this canvas. The batches
    // remain authoritative for picking, save, undo, transforms and playback.
    public sealed partial class ClayFusion : MonoBehaviour
    {
        static readonly int BakedVertices = Shader.PropertyToID("_ClayBakedVertices");
        BatchPool m_Pool;
        readonly List<(BatchPool pool, float pressure, ClayField.Operation operation)> m_Cutters = new();
        // A stroke may move to another batch, and erasing an earlier stroke shifts
        // every subsequent index. Only keep a mesh for the same ordered inputs.
        sealed class Surface
        {
            internal Stroke[] members;

            internal bool Matches(ClayMass mass, List<Stroke> order)
            {
                if (members.Length != mass.indices.Count) { return false; }
                for (int i = 0; i < members.Length; ++i)
                {
                    if (members[i] != order[mass.indices[i]]) { return false; }
                }
                return true;
            }

            internal MeshRenderer renderer;
            internal Mesh mesh;

            internal void Release()
            {
                ReleaseMesh(mesh);
                if (!renderer) { return; }
                renderer.gameObject.SetActive(false);
                if (Application.isPlaying) { Destroy(renderer.gameObject); }
                else { DestroyImmediate(renderer.gameObject); }
            }
        }

        Dictionary<Stroke, Surface> m_Published = new();
        Dictionary<Stroke, ClayField.Stroke> m_Inputs = new();
        List<Stroke> m_Order = new();
        bool m_Resnapshot, m_Queued;
        (int added, int edited, int removed) m_LastChange;
        readonly HashSet<Stroke> m_Hidden = new();
        readonly Dictionary<Batch, Texture2D> m_Masks = new();
        static readonly int SourceMask = Shader.PropertyToID("_ClaySourceMask");
        Material m_Material;
        bool m_Visible = true;
        MaterialPropertyBlock m_Properties;
        float m_MinPressure, m_BakeAfter;
        bool m_Dirty;
        CancellationTokenSource m_Cancel;
        Task m_Bake;

        internal static ClayFusion Create(BatchManager manager)
        {
            var owner = manager.Canvas;
            var root = new GameObject("Clay surface") { layer = owner.gameObject.layer };
            root.transform.SetParent(owner.transform, false);
            var fusion = root.AddComponent<ClayFusion>();
            fusion.m_Properties = new MaterialPropertyBlock();
            fusion.enabled = false;
            return fusion;
        }

        internal void Attach(BatchPool pool, BrushDescriptor descriptor, ClayField.Operation operation)
        {
            if (operation != ClayField.Operation.Add)
            {
                m_Cutters.Add((pool, descriptor.PressureSizeMin(false), operation));
                // Apply sharp cuts last so they keep their edge where tools cross,
                // regardless of which brush created its batch pool first.
                m_Cutters.Sort((a, b) => b.operation.CompareTo(a.operation));
            }
            else
            {
                m_Pool = pool;
                m_MinPressure = descriptor.PressureSizeMin(false);
                // One material per canvas survives both remeshing and source batch eviction.
                m_Material = new Material(descriptor.Material);
            }
        }

        internal void SetShaderFloat(BrushDescriptor brush, string parameter, float value)
        {
            if (m_Pool == null || (brush != null && brush.m_Guid != m_Pool.m_BrushGuid)) { return; }
            if (m_Material.HasFloat(parameter)) { m_Material.SetFloat(parameter, value); }
        }

        internal void SetVisibility(bool visible)
        {
            m_Visible = visible;
            foreach (var surface in m_Published.Values) { surface.renderer.enabled = visible; }
        }

        internal void Invalidate(bool append = false)
        {
            if (m_Pool == null && m_Cutters.Count == 0) { return; }
            // A command may invalidate several batches before assigning final stroke
            // references. Compare once in LateUpdate, before cancelling any work.
            m_Dirty = true;
            m_Resnapshot |= !append;
            enabled = true;
        }

        void RefreshInputs()
        {
            m_Dirty = false;
            var inputs = new Dictionary<Stroke, ClayField.Stroke>(m_Inputs.Count);
            var order = new List<Stroke>(m_Order.Count);
            var changed = new HashSet<Stroke>();
            int added = 0;
            bool reordered = false;
            void Collect(BatchPool pool, float pressure, ClayField.Operation operation)
            {
                if (pool == null) { return; }
                foreach (var batch in pool.m_Batches)
                    foreach (var subset in batch.m_Groups)
                    {
                        var source = subset.m_Stroke;
                        if (!subset.m_Active || subset.m_VertLength == 0 || source?.m_ControlPoints == null) { continue; }
                        bool known = m_Inputs.TryGetValue(source, out var previous);
                        var data = known && !m_Resnapshot ? previous : Snapshot(source, pressure, operation);
                        if (data.points.Length < 2) { continue; }
                        if (!known) { ++added; }
                        else if (m_Resnapshot && !previous.SameInput(data)) { changed.Add(source); }
                        if (order.Count >= m_Order.Count || m_Order[order.Count] != source) { reordered = true; }
                        order.Add(source);
                        inputs.Add(source, data);
                    }
            }
            Collect(m_Pool, m_MinPressure, ClayField.Operation.Add);
            int solids = order.Count;
            foreach (var cutter in m_Cutters) { Collect(cutter.pool, cutter.pressure, cutter.operation); }
            m_Resnapshot = false;

            // Keep the other masses rendered, even during the debounce interval.
            // A new stroke may later bridge two of them. Swap those only on success.
            var retired = new List<Stroke>();
            foreach (var pair in m_Published)
                foreach (var member in pair.Value.members)
                {
                    if (inputs.ContainsKey(member) && !changed.Contains(member)) { continue; }
                    pair.Value.Release();
                    retired.Add(pair.Key);
                    break;
                }
            foreach (var key in retired) { m_Published.Remove(key); }
            UpdateSourceMasks();
            // Even an empty GPU result should wait for a real edit before retrying.
            if (!reordered && order.Count == m_Order.Count && changed.Count == 0) { return; }

            m_Cancel?.Cancel();
            m_LastChange = (added, changed.Count, m_Order.Count + added - order.Count);
            m_Order = order;
            m_Inputs = inputs;
            m_Queued = solids > 0;
            m_BakeAfter = Time.unscaledTime + .06f;
        }

        void UpdateSourceMasks()
        {
            m_Hidden.Clear();
            foreach (var surface in m_Published.Values) { m_Hidden.UnionWith(surface.members); }
            // Keep the cutter's source geometry for picking, undo and persistence.
            // The live stroke remains visible until it enters the batch.
            foreach (var cutter in m_Cutters)
                foreach (var batch in cutter.pool.m_Batches)
                {
                    var renderer = batch.GetComponent<MeshRenderer>();
                    renderer.GetPropertyBlock(m_Properties);
                    m_Properties.SetFloat(BakedVertices, batch.Geometry.NumVerts);
                    renderer.SetPropertyBlock(m_Properties);
                }
            if (m_Pool == null) { return; }
            foreach (var batch in m_Pool.m_Batches)
            {
                int end = 0;
                bool visible = false, mixed = false;
                foreach (var subset in batch.m_Groups)
                {
                    if (!subset.m_Active || subset.m_VertLength == 0) { continue; }
                    if (!m_Hidden.Contains(subset.m_Stroke)) { visible = true; continue; }
                    end = subset.m_StartVertIndex + subset.m_VertLength;
                    mixed |= visible;
                }

                // Normally the baked vertices form a prefix and the shader only
                // needs a count. Use a byte mask for interleaved masses during edits.
                var renderer = batch.GetComponent<MeshRenderer>();
                renderer.GetPropertyBlock(m_Properties);
                if (mixed)
                {
                    if (!m_Masks.TryGetValue(batch, out var mask) || mask.width * mask.height < end)
                    {
                        if (mask) { ReleaseMask(mask); }
                        mask = new Texture2D(256, (end + 255) / 256, TextureFormat.R8, false, true)
                        {
                            name = "Clay source visibility", hideFlags = HideFlags.HideAndDontSave
                        };
                        m_Masks[batch] = mask;
                    }
                    var pixels = mask.GetRawTextureData<byte>();
                    foreach (var subset in batch.m_Groups)
                    {
                        if (!subset.m_Active || subset.m_StartVertIndex >= end) { continue; }
                        byte hide = m_Hidden.Contains(subset.m_Stroke) ? byte.MaxValue : (byte)0;
                        for (int i = 0; i < subset.m_VertLength; ++i)
                        {
                            pixels[subset.m_StartVertIndex + i] = hide;
                        }
                    }
                    mask.Apply(false, false);
                    m_Properties.SetTexture(SourceMask, mask);
                }
                m_Properties.SetFloat(BakedVertices, mixed ? -end : end);
                renderer.SetPropertyBlock(m_Properties);
            }
        }

        internal void ForgetBatch(Batch batch)
        {
            if (m_Masks.Remove(batch, out var mask)) { ReleaseMask(mask); }
        }

        static void ReleaseMask(Texture2D mask)
        {
            if (Application.isPlaying) { Destroy(mask); }
            else { DestroyImmediate(mask); }
        }

        internal static void ReleaseMesh(Mesh mesh)
        {
            if (Application.isPlaying) { Destroy(mesh); }
            else { DestroyImmediate(mesh); }
        }

        async Task<Surface> BuildSurface(ClayMass mass, ComputeShader shader,
            CancellationToken token)
        {
            Mesh mesh = null;
            try
            {
                // Retry a dense mass at a lower resolution. A local budget overflow
                // must not permanently disable the GPU for this or any other mass.
                for (int attempt = 0; ; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        mesh = await ClayField.BakeGpuAsync(mass, shader, token);
                        break;
                    }
                    catch (ClayField.GridLimit) when (attempt < 2)
                    {
                        mass.Coarsen();
                    }
                }
                token.ThrowIfCancellationRequested();
                var surface = CreateSurface(mesh);
                mesh = null;
                return surface;
            }
            finally
            {
                if (mesh) { ReleaseMesh(mesh); }
            }
        }

        Surface CreateSurface(Mesh mesh)
        {
            var child = new GameObject("Clay mass") { layer = gameObject.layer };
            child.transform.SetParent(transform, false);
            child.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = child.AddComponent<MeshRenderer>();
            renderer.enabled = false;
            renderer.sharedMaterial = m_Material;
            return new Surface { mesh = mesh, renderer = renderer };
        }

        async Task BakeAndPublish(List<Stroke> order, CancellationToken token)
        {
            var strokes = new List<ClayField.Stroke>(order.Count);
            foreach (var source in order) { strokes.Add(m_Inputs[source]); }
            var timer = Stopwatch.StartNew();
            var shader = ClayField.SupportsGpu ? Resources.Load<ComputeShader>("X/Brushes/Clay/ClaySurface") : null;
            if (!shader)
            {
                throw new NotSupportedException("Clay requires compute shaders, 32-bit indices and async GPU readback.");
            }
            var masses = await Task.Run(() => ClayMass.Split(strokes, token), token);
            token.ThrowIfCancellationRequested();
            var next = new Dictionary<Stroke, Surface>();
            var pending = new List<Surface>();
            int vertices = 0, failed = 0;
            int cursor = 0;
            // Both continuations run on Unity's main thread. Only the worker-side
            // indexing and GPU requests overlap. Never queue the entire drawing.
            async Task BuildMasses()
            {
                while (cursor < masses.Count)
                {
                    token.ThrowIfCancellationRequested();
                    var mass = masses[cursor++];
                    var key = order[mass.First];
                    if (!m_Published.TryGetValue(key, out var surface) || !surface.Matches(mass, order))
                    {
                        try
                        {
                            surface = await BuildSurface(mass, shader, token);
                        }
                        catch (Exception e) when (!token.IsCancellationRequested)
                        {
                            // A failed dispatch must not discard other successful meshes.
                            ++failed;
                            Debug.LogWarning($"[ClayFusion] GPU mass {mass.First} using source strokes. {e.Message}");
                            continue;
                        }
                        pending.Add(surface);
                        token.ThrowIfCancellationRequested();
                        surface.members = new Stroke[mass.indices.Count];
                        for (int i = 0; i < surface.members.Length; ++i)
                        {
                            surface.members[i] = order[mass.indices[i]];
                        }
                    }
                    vertices += surface.mesh.vertexCount;
                    next.Add(key, surface);
                }
            }

            try
            {
                var first = BuildMasses();
                if (cursor < masses.Count)
                {
                    // Drain both workers before releasing pending meshes on failure or cancellation.
                    await Task.WhenAll(first, BuildMasses());
                }
                else
                {
                    await first;
                }
                token.ThrowIfCancellationRequested();

                int rebuilt = pending.Count;
                // Only swap complete results. A cancelled bridge must never hide
                // either half of the original sculpture.
                foreach (var pair in m_Published)
                {
                    if (!next.TryGetValue(pair.Key, out var kept) || kept != pair.Value)
                    {
                        pair.Value.Release();
                    }
                }
                m_Published = next;
                UpdateSourceMasks();
                foreach (var surface in pending) { surface.renderer.enabled = m_Visible; }
                pending.Clear();
                string work = $"{rebuilt} GPU, {next.Count - rebuilt} reused, {failed} failed";
                string size = $"{strokes.Count} strokes, {masses.Count} masses, {vertices} vertices";
                var change = m_LastChange;
                Debug.Log($"[ClayFusion] {size}, {work}, submitted after {timer.Elapsed.TotalMilliseconds:F1} ms " +
                    $"(last update: {change.added} added, {change.edited} edited, {change.removed} removed)");
            }
            finally
            {
                foreach (var surface in pending) { surface.Release(); }
            }
        }

        void LateUpdate()
        {
            if (m_Dirty) { RefreshInputs(); }
            if (m_Bake != null)
            {
                if (!m_Bake.IsCompleted) { return; }
                if (m_Bake.IsFaulted && !m_Cancel.IsCancellationRequested)
                {
                    Debug.LogWarning($"[ClayFusion] Keeping unchanged masses. {m_Bake.Exception.GetBaseException()}");
                }
                m_Bake = null;
                m_Cancel.Dispose();
                m_Cancel = null;
            }
            if (!m_Queued) { enabled = false; return; }
            if (Time.unscaledTime < m_BakeAfter) { return; }
            m_Queued = false;
            m_Cancel = new CancellationTokenSource();
            m_Bake = BakeAndPublish(m_Order, m_Cancel.Token);
        }

        // Mirror GeometryBrush position/pressure smoothing without retaining live
        // Stroke references on the worker. Use the stroke's canvas-local scale.
        public static ClayField.Stroke Snapshot(Stroke source, float minimumPressure,
            ClayField.Operation operation = ClayField.Operation.Add)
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
                if (n > 0 && (points[n - 1] - p).sqrMagnitude < 1e-10f) { continue; }
                if (n <= 1) { pressure = controls[i].m_Pressure; }
                else
                {
                    float distance = Vector3.Distance(points[n - 1], p);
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
                points[i] = (previous + 2 * centre + points[i + 1]) * .25f;
                previous = centre;
            }
            Array.Resize(ref points, n);
            Array.Resize(ref radii, n);
            if (colors != null) { Array.Resize(ref colors, n); }
            // Selection temporarily puts strokes from multiple layers into one batch pool.
            // Ignore stale previous canvases once the stroke is back on a normal layer.
            var canvas = source.Canvas;
            if (source.m_PreviousCanvas != null && App.Instance != null && App.Scene != null &&
                canvas == App.Scene.SelectionCanvas)
            {
                canvas = source.m_PreviousCanvas;
            }
            return new ClayField.Stroke(points, radius, source.m_Color,
                canvas: canvas ? EntityId.ToULong(canvas.GetEntityId()) : 0, group: source.Group,
                radii: radii, pointColors: colors, operation: operation);
        }

#if UNITY_EDITOR
        // Explicit CPU reference for Editor comparisons only. Drawing never calls this.
        public static Task<GeometryPool> BakeAsync(List<ClayField.Stroke> strokes, CancellationToken token)
        {
            return Task.Run(() =>
            {
                var result = new GeometryPool { Layout = ClayBrush.Layout };
                foreach (var mass in ClayMass.Split(strokes, token))
                {
                    var g = ClayField.BuildGeometry(mass.strokes, mass.Blend, mass.Reach,
                        ClayField.Surface.Fused, mass.Step, token);
                    result.Append(g, 0, g.NumVerts, 0, g.NumTriIndices);
                }
                return result;
            }, token);
        }

#endif

        internal void Shutdown()
        {
            m_Cancel?.Cancel();
            m_Pool = null;
            m_Cutters.Clear();
            enabled = false;
            gameObject.SetActive(false);
            Destroy(gameObject);
        }

        void OnDestroy()
        {
            m_Cancel?.Cancel();
            m_Cancel?.Dispose();
            if (m_Material)
            {
                if (Application.isPlaying) { Destroy(m_Material); }
                else { DestroyImmediate(m_Material); }
            }
            foreach (var surface in m_Published.Values) { ReleaseMesh(surface.mesh); }
            foreach (var mask in m_Masks.Values) { ReleaseMask(mask); }
        }
    }
}
