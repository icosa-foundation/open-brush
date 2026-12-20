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

        private void UpdateSurfaceAction(Ray ray, bool down, bool held, bool desktop)
        {
            if (down || !held) EndSurfaceStroke();
            if (Mode == EditMode.Paint)
            {
                UpdatePaint(ray, down || held, desktop);
                return;
            }
            if (Mode == EditMode.Erase)
            {
                UpdateErase(ray, down, held, desktop);
                return;
            }

            // Eyedropper always samples the primary pointer.
            if (!FindTarget(ray, desktop, false, out var hit, toolRadius: TipRadius,
                sample: true, index: m_SnapGeometry))
            {
                ShowSurfaceMiss(ray, desktop);
                return;
            }
            ShowElement(hit, Matrix4x4.identity);
            var document = hit.Widget.EditableBlocksDocument ?? hit.Widget.Model.BlocksSource;
            var color = BlocksModelImporter.FaceColor(document, hit.Face);
            m_Material.color = color;
            m_SurfaceTarget.Draw(hit, false, new Color(1, 1, 1, 0.28f));
            if (!down) return;
            PanelManager.m_Instance.SetCurrentColorOnAllColorPickers(color);
            AudioManager.m_Instance.PlayDropperPickSound(hit.Point);
            m_RequestExit = true;
        }

        private void ShowSurfaceMiss(Ray ray, bool desktop)
        {
            if (m_Material != null) m_Material.color = Color.cyan;
            if (!desktop) ShowPoint(ray.origin);
            else if (m_Outline != null) m_Outline.enabled = false;
        }

        private void UpdateErase(Ray ray, bool down, bool held, bool desktop)
        {
            if (!CollectSurfaceTargets(ray, desktop, down || held)) return;
            var first = m_SpatialHits[0];
            if (m_DeletePart && !held && !down)
            {
                PreviewDeleteParts(ray, desktop, first);
                return;
            }

            ShowElement(first, Matrix4x4.identity);
            m_Material.color = Color.cyan;
            if (m_DeletePart && !down) return;
            for (int i = 0; i < m_SurfaceBatchCount; ++i)
            {
                var batch = m_SurfaceBatches[i];
                if (m_DeletePart)
                {
                    if (!batch.ResolveDissolve())
                    {
                        var rejection = batch.Rejection;
                        ClearSurfaceBatches();
                        SignalRejectedEdit();
                        if (rejection.warning != null)
                            Debug.LogWarning($"[BlocksDissolve] Rejected invalid topology: {rejection.warning}");
                        OutputWindowScript.m_Instance?.CreateInfoCardAtController(InputManager.ControllerName.Brush,
                            rejection.limit ?? "This part can’t be removed. Try a different vertex, edge or face.");
                        return;
                    }
                }
                else
                {
                    batch.CollectGroups();
                    if (!down && !held)
                        foreach (var part in batch.Parts)
                            m_SurfaceTarget.Draw(part, true, new Color(1, 0.15f, 0.07f, 0.55f));
                }
            }
            if (!down && !held) return;
            bool changed = false;
            m_SurfaceStroke ??= new BlocksSurfaceStroke();
            for (int i = 0; i < m_SurfaceBatchCount; ++i)
            {
                var batch = m_SurfaceBatches[i];
                batch.Preview.ResetPieces();
                bool applied = m_DeletePart ? batch.ApplyDissolve(m_SurfaceStroke)
                    : batch.Widget.EraseBlocksMeshes(batch.Parts, m_SurfaceStroke);
                if (!applied) continue;
                foreach (var part in batch.Parts) m_SnapGeometry.Remove(part.Mesh);
                changed = true;
            }
            if (m_DeletePart) ClearSurfaceBatches();
            if (!changed) return;
            AudioManager.m_Instance.ShowHideWidget(false, first.Point);
            InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
        }

        private void PreviewDeleteParts(Ray ray, bool desktop, FaceHit first)
        {
            bool valid = true;
            for (int i = 0; i < m_SurfaceBatchCount; ++i)
                valid &= m_SurfaceBatches[i].ResolveDissolve();
            for (int i = 0; i < m_SurfaceBatchCount; ++i)
            {
                var batch = m_SurfaceBatches[i];
                if (valid) batch.DrawDissolve();
                else batch.Preview.ResetPieces();
            }
            var matrix = m_SymmetryMatrices[first.Pointer];
            var tip = matrix.MultiplyPoint3x4(ray.origin);
            if (valid && !desktop)
            {
                var batch = m_SurfaceBatches[0];
                var mesh = batch.Dissolved.meshes[first.DocumentIndex];
                if (mesh.faceCount != 0) DrawTopology(first, mesh, tip, default, changed: batch.ChangedFaces);
                ShowElement(first, Matrix4x4.identity);
                m_Material.color = Color.cyan;
                DrawReflectedHits();
            }
            else if (DrawNearbyTopology(new Ray(tip, matrix.MultiplyVector(ray.direction)), desktop, first, !valid))
            {
                if (m_Outline != null) m_Outline.enabled = false;
            }
            else
            {
                ShowElement(first, Matrix4x4.identity);
                m_Material.color = valid ? Color.cyan : Color.red;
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
            public readonly List<FaceHit> Parts = new();
            private readonly HashSet<int> m_Groups = new();
            private PeltzerFile m_DissolveSource;
            private bool m_AllowNoncoplanar;
            public PeltzerFile Dissolved;
            public IReadOnlyCollection<int> ChangedFaces;
            public (string limit, string warning) Rejection;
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
                m_DissolveSource = null;
                Dissolved = null;
                ChangedFaces = null;
                Rejection = default;
                Parts.Clear();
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

            public void CollectGroups()
            {
                Parts.Clear();
                m_Groups.Clear();
                foreach (var (hit, _) in Targets)
                    if (hit.Mesh.groupId == MMesh.GROUP_NONE || m_Groups.Add(hit.Mesh.groupId))
                        AppendMeshGroup(hit, Parts);
            }

            private bool SameDissolve()
            {
                if (m_DissolveSource != Source || m_AllowNoncoplanar != Config.AllowNoncoplanarFaces ||
                    Parts.Count != Targets.Count) return false;
                for (int i = 0; i < Parts.Count; ++i)
                    if (Parts[i].Part != Targets[i].Hit.Part || !SameElement(Parts[i], Targets[i].Hit)) return false;
                return true;
            }

            public bool ResolveDissolve()
            {
                if (!SameDissolve())
                {
                    Preview.ResetPieces();
                    m_DissolveSource = Source;
                    m_AllowNoncoplanar = Config.AllowNoncoplanarFaces;
                    Parts.Clear();
                    foreach (var (hit, _) in Targets) Parts.Add(hit);
                    Dissolved = ModelWidget.PreviewDissolve(m_DissolveSource, Parts, m_AllowNoncoplanar,
                        out ChangedFaces, out Rejection);
                }
                return Dissolved != null;
            }

            public void DrawDissolve()
            {
                if (!Preview.HasPreview) Preview.Build(Widget, m_DissolveSource, Dissolved.meshes);
                Preview.Draw(Targets[0].Hit.NativeModelToWorld);
            }

            public bool ApplyDissolve(BlocksSurfaceStroke stroke) =>
                Widget.ApplyBlocksSurface(m_DissolveSource, Dissolved, stroke);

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

        private bool CollectSurfaceTargets(Ray ray, bool desktop, bool applying)
        {
            bool painting = Mode == EditMode.Paint;
            bool dissolve = !painting && m_DeletePart;
            CollectSymmetry(desktop);
            // Do not build a new spatial index just to delete its mesh.
            GatherHits(ray, desktop, dissolve, surface: true, reuseIndexOnly: !painting && !dissolve && applying);
            int previous = m_SurfaceBatchCount;
            m_SurfaceBatchCount = 0;
            foreach (var hit in m_SpatialHits)
            {
                var batch = BatchFor(hit.Widget);
                batch.Add(hit, painting ? m_PaintWhole : !dissolve, painting ? PointerPaint(hit.Pointer) : default);
            }
            for (int i = m_SurfaceBatchCount; i < previous; ++i) m_SurfaceBatches[i].Reset();
            // Editing a native import can append its parts to the layer model.
            // Commit that model's own hits first while its captured revision
            // is still current. Pointer priority within each model is unchanged.
            if (applying && m_SurfaceBatchCount > 1)
            {
                var owner = ModelWidget.LayerBlocksModel(App.Scene.ActiveCanvas);
                for (int i = 1; i < m_SurfaceBatchCount; ++i)
                {
                    if (m_SurfaceBatches[i].Widget != owner) continue;
                    (m_SurfaceBatches[0], m_SurfaceBatches[i]) = (m_SurfaceBatches[i], m_SurfaceBatches[0]);
                    break;
                }
            }
            if (m_SurfaceBatchCount > 0) return true;
            if (dissolve && !applying && !desktop) DrawNearbyTopology(ray, false, default);
            ShowSurfaceMiss(ray, desktop);
            return false;
        }

        private void UpdatePaint(Ray ray, bool applying, bool desktop)
        {
            if (!CollectSurfaceTargets(ray, desktop, applying)) return;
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
