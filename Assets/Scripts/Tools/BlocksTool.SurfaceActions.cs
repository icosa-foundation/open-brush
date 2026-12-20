// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using UnityEngine;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private readonly BlocksTargetPreview m_SurfaceTarget = new();
        private BlocksSurfaceStroke m_SurfaceStroke;
        private bool m_PaintWhole;
        private float m_NextPaintFeedback;
        private bool m_DeletePart;
        private readonly BlocksResultPreview m_PartPreview = new();
        private FaceHit m_DissolveHover;
        private MMesh m_DissolveResult;
        private IReadOnlyCollection<int> m_DissolveChanged;
        private bool m_DissolveAllowNoncoplanar;
        private (string limit, string warning) m_DissolveRejection;

        private void ClearPartPreview()
        {
            m_PartPreview.ResetPieces();
            ClearSurfaceBatches();
            m_DissolveHover = default;
            m_DissolveResult = null;
            m_DissolveChanged = null;
            m_DissolveRejection = default;
        }

        private MMesh ResolveDissolve(FaceHit hit, bool preview)
        {
            bool allowNoncoplanar = Config.AllowNoncoplanarFaces;
            if (allowNoncoplanar != m_DissolveAllowNoncoplanar ||
                hit.Part != m_DissolveHover.Part || !SameElement(hit, m_DissolveHover))
            {
                ClearPartPreview();
                m_DissolveAllowNoncoplanar = allowNoncoplanar;
                m_DissolveHover = hit;
                m_DissolveResult = ModelWidget.PreviewDissolve(hit, out m_DissolveChanged,
                    out m_DissolveRejection);
            }
            if (preview && m_DissolveResult != null)
            {
                if (!m_PartPreview.HasPreview)
                {
                    var doc = hit.Widget.EditableBlocksDocument ?? hit.Widget.Model.BlocksSource;
                    if (!hit.Matches(doc)) return null;
                    m_PartPreview.BuildPart(hit, doc, m_DissolveResult);
                }
                m_PartPreview.Draw(hit.NativeModelToWorld);
            }
            return m_DissolveResult;
        }

        private void UpdateErase(FaceHit hit, bool down, bool held)
        {
            m_Material.color = Color.cyan;
            if (m_DeletePart)
            {
                if (!down) return;
                var result = ResolveDissolve(hit, preview: false);
                var rejection = m_DissolveRejection;
                ClearPartPreview();
                if (result == null)
                {
                    SignalRejectedEdit();
                    if (rejection.warning != null)
                        Debug.LogWarning($"[BlocksDissolve] Rejected invalid topology: {rejection.warning}");
                    OutputWindowScript.m_Instance?.CreateInfoCardAtController(InputManager.ControllerName.Brush,
                        rejection.limit ?? "This part can’t be removed. Try a different vertex, edge or face.");
                    return;
                }
                if (!hit.Widget.DissolveBlocksPart(hit, result)) return;
                m_SnapGeometry.Remove(hit.Mesh);
            }
            else
            {
                var parts = HoverGroup(hit);
                if (!down && !held)
                {
                    foreach (var part in parts)
                        m_SurfaceTarget.Draw(part, true, new Color(1, 0.15f, 0.07f, 0.55f));
                    return;
                }
                if (!hit.Widget.EraseBlocksMeshes(parts, m_SurfaceStroke ??= new BlocksSurfaceStroke())) return;
                foreach (var part in parts) m_SnapGeometry.Remove(part.Mesh);
            }
            AudioManager.m_Instance.ShowHideWidget(false, hit.Point);
            InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
        }

        private void UpdateSurfaceAction(Ray ray, bool down, bool held, bool desktop)
        {
            if (down || !held) EndSurfaceStroke();
            if (Mode == EditMode.Paint)
            {
                UpdatePaint(ray, down || held, desktop);
                return;
            }
            bool sample = Mode == EditMode.Eyedropper;
            bool dissolve = Mode == EditMode.Erase && m_DeletePart;
            // Painted parts retain their spatial index. Erased parts disappear,
            // so avoid building new indices for a single erase sample.
            bool erasing = Mode == EditMode.Erase && !dissolve && (down || held);
            if (!FindTarget(ray, desktop, dissolve, out var hit, toolRadius: TipRadius,
                sample: sample, index: m_SnapGeometry, reuseIndexOnly: erasing))
            {
                ClearPartPreview();
                if (dissolve && !held && !down) DrawNearbyTopology(ray, desktop, default);
                if (m_Material != null) m_Material.color = Color.cyan;
                if (!desktop) ShowPoint(ray.origin);
                else if (m_Outline != null) m_Outline.enabled = false;
                return;
            }

            if (dissolve && !held && !down)
            {
                bool rejected = ResolveDissolve(hit, preview: true) == null;
                if (!desktop && !rejected)
                {
                    // Show surviving edges at their new positions. Only the brush
                    // target itself should be outlined on the original geometry.
                    DrawTopology(hit, m_DissolveResult, ray.origin, default, changed: m_DissolveChanged);
                    ShowElement(hit, Matrix4x4.identity);
                    m_Material.color = Color.cyan;
                }
                else if (DrawNearbyTopology(ray, desktop, hit, rejected))
                {
                    if (m_Outline != null) m_Outline.enabled = false;
                }
                else
                {
                    ShowElement(hit, Matrix4x4.identity);
                    m_Material.color = rejected ? Color.red : Color.cyan;
                }
                return;
            }

            ShowElement(hit, Matrix4x4.identity);
            if (Mode == EditMode.Erase)
            {
                UpdateErase(hit, down, held);
                return;
            }
            if (sample)
            {
                var document = hit.Widget.EditableBlocksDocument ?? hit.Widget.Model.BlocksSource;
                var color = BlocksModelImporter.FaceColor(document, hit.Face);
                m_Material.color = color;
                m_SurfaceTarget.Draw(hit, false, new Color(1, 1, 1, 0.28f));
                if (!down) return;
                PanelManager.m_Instance.SetCurrentColorOnAllColorPickers(color);
                AudioManager.m_Instance.PlayDropperPickSound(hit.Point);
                m_RequestExit = true;
                return;
            }

        }

        // Reuse per-widget working lists while the tip moves. All hits for one
        // document must be resolved before an edit replaces any of its meshes.
        private sealed class SurfaceBatch
        {
            public ModelWidget Widget;
            public readonly List<(FaceHit Hit, Color32 Color)> Targets = new();
            public readonly BlocksResultPreview Preview = new();
            private readonly HashSet<(MMesh, Element, int, int)> m_Claimed = new();
            private readonly List<(int Slot, int Face, Color32 Color)> m_PaintKeys = new();
            private PeltzerFile m_PaintSource;
            private int m_PaintRevision;
            private bool m_PaintWhole;
            private bool m_Previewing;

            public PeltzerFile Source => Widget.EditableBlocksDocument ?? Widget.Model.BlocksSource;

            public void Begin(ModelWidget widget)
            {
                if (Widget != widget) Reset();
                Widget = widget;
                Targets.Clear();
                m_Claimed.Clear();
            }

            public void Reset()
            {
                Preview.ResetPieces();
                Widget = null;
                m_PaintSource = null;
                Targets.Clear();
                m_Claimed.Clear();
                m_PaintKeys.Clear();
            }

            public void Add(FaceHit hit, bool whole, Color32 color)
            {
                var key = whole ? (hit.Mesh, Element.Face, -1, -1) : ElementKey(hit);
                // Input is in pointer order. A second hit on the same target
                // must not repaint it with a different colour or erase it twice.
                if (m_Claimed.Add(key)) Targets.Add((hit, color));
            }

            private bool SamePaint(PeltzerFile source, bool whole, bool preview)
            {
                if (source != m_PaintSource || m_PaintRevision != App.BrushColor.BlocksPaintRevision ||
                    whole != m_PaintWhole || preview != m_Previewing || m_PaintKeys.Count != Targets.Count)
                    return false;
                for (int i = 0; i < Targets.Count; ++i)
                {
                    var (hit, color) = Targets[i];
                    var key = m_PaintKeys[i];
                    if (key.Slot != hit.DocumentIndex || (!whole && key.Face != hit.Face.id) ||
                        !key.Color.Equals(color)) return false;
                }
                return true;
            }

            // A held tip should not repaint every face each frame. A new
            // document or pointer colour invalidates the entire sample.
            public bool Paint(bool whole, bool preview, BlocksSurfaceStroke stroke,
                Dictionary<MMesh, BlocksSnapGeometry> spatialIndex)
            {
                var source = Source;
                bool applied = false;
                if (!SamePaint(source, whole, preview))
                {
                    Preview.ResetPieces();
                    var result = ModelWidget.PaintBlocksFaces(source, Targets, whole,
                        App.BrushColor.BlocksMaterial, App.BrushColor.BlocksFinish);
                    if (preview && result != null)
                        Preview.Build(Widget, source, result.meshes, palette: result.materials);
                    else if (!preview && Widget.ApplyBlocksSurface(source, result, stroke))
                    {
                        applied = true;
                        var current = Widget.EditableBlocksDocument;
                        foreach (var (hit, _) in Targets)
                        {
                            if (current == null || (uint)hit.DocumentIndex >= current.meshes.Count)
                            {
                                spatialIndex.Remove(hit.Mesh);
                                continue;
                            }
                            var painted = current.meshes[hit.DocumentIndex];
                            if (painted != hit.Mesh) BlocksSnapGeometry.AfterPaint(spatialIndex, hit.Mesh, painted);
                        }
                    }
                    m_PaintKeys.Clear();
                    foreach (var (hit, color) in Targets)
                        m_PaintKeys.Add((hit.DocumentIndex, hit.Face.id, color));
                    m_PaintSource = applied ? Source : source;
                    m_PaintWhole = whole;
                    m_Previewing = preview;
                    m_PaintRevision = App.BrushColor.BlocksPaintRevision;
                }
                if (preview && Preview.HasPreview) Preview.Draw(Targets[0].Hit.NativeModelToWorld);
                return applied;
            }
        }

        private readonly List<SurfaceBatch> m_SurfaceBatches = new();
        private int m_SurfaceBatchCount;

        private void ClearSurfaceBatches()
        {
            while (m_SurfaceBatchCount > 0) m_SurfaceBatches[--m_SurfaceBatchCount].Reset();
        }

        private SurfaceBatch BatchFor(ModelWidget widget)
        {
            for (int i = 0; i < m_SurfaceBatchCount; ++i)
                if (m_SurfaceBatches[i].Widget == widget) return m_SurfaceBatches[i];
            if (m_SurfaceBatches.Count == m_SurfaceBatchCount) m_SurfaceBatches.Add(new SurfaceBatch());
            var batch = m_SurfaceBatches[m_SurfaceBatchCount++];
            batch.Begin(widget);
            return batch;
        }

        private bool CollectSurfaceTargets(Ray ray, bool desktop, bool painting, bool dissolve, bool erasing)
        {
            CollectSymmetry(desktop);
            GatherHits(ray, desktop, dissolve, surface: true, reuseIndexOnly: erasing);
            int previous = m_SurfaceBatchCount;
            m_SurfaceBatchCount = 0;
            foreach (var hit in m_SpatialHits)
            {
                var batch = BatchFor(hit.Widget);
                batch.Add(hit, painting ? m_PaintWhole : !dissolve, painting ? PointerPaint(hit.Pointer) : default);
            }
            for (int i = m_SurfaceBatchCount; i < previous; ++i) m_SurfaceBatches[i].Reset();
            if (m_SurfaceBatchCount > 0) return true;
            if (dissolve && !desktop) DrawNearbyTopology(ray, false, default);
            if (m_Material != null) m_Material.color = Color.cyan;
            if (!desktop) ShowPoint(ray.origin);
            else if (m_Outline != null) m_Outline.enabled = false;
            return false;
        }

        private void UpdatePaint(Ray ray, bool applying, bool desktop)
        {
            if (!CollectSurfaceTargets(ray, desktop, true, false, false)) return;
            ShowElement(m_SpatialHits[0], Matrix4x4.identity);
            m_Material.color = Color.cyan;
            bool tint = !applying && App.BrushColor.BlocksMaterial == BlocksMaterialChoice.Color &&
                !App.BrushColor.BlocksFinish.HasValue;
            if (applying) m_SurfaceStroke ??= new BlocksSurfaceStroke();
            bool changed = false;
            int slot = 0;
            for (int i = 0; i < m_SurfaceBatchCount; ++i)
            {
                var batch = m_SurfaceBatches[i];
                if (tint)
                {
                    if (batch.Preview.HasPreview) batch.Preview.ResetPieces();
                    foreach (var (hit, color) in batch.Targets)
                        m_SurfaceTarget.Draw(hit, m_PaintWhole, new Color32(color.r, color.g, color.b, 210), slot++);
                }
                else changed |= batch.Paint(m_PaintWhole, !applying, m_SurfaceStroke, m_SnapGeometry);
            }
            if (!changed || Time.unscaledTime < m_NextPaintFeedback) return;
            // Open Blocks Painter limits feedback to twice a second during a sweep.
            m_NextPaintFeedback = Time.unscaledTime + 0.5f;
            InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
        }

        private void EndSurfaceStroke() => m_SurfaceStroke = null;
    }
}
