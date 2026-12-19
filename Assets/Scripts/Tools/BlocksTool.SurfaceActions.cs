// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using com.google.apps.peltzer.client.model.core;
using UnityEngine;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private readonly BlocksTargetPreview m_SurfaceTarget = new();
        private BlocksSurfaceStroke m_SurfaceStroke;
        private bool m_PaintWhole;
        private float m_NextPaintFeedback;
        private (ModelWidget widget, MMesh mesh, int? face, Color32 color, int revision) m_LastPaint;
        private bool m_DeletePart;
        private readonly BlocksResultPreview m_PartPreview = new();
        private (Transform part, MMesh mesh, int? face, int revision) m_PaintHover;
        private FaceHit m_DissolveHover;
        private MMesh m_DissolveResult;
        private IReadOnlyCollection<int> m_DissolveChanged;
        private bool m_DissolveAllowNoncoplanar;
        private (string limit, string warning) m_DissolveRejection;

        private void ClearPartPreview()
        {
            m_PartPreview.ResetPieces();
            m_PaintHover = default;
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

            Color32 paint = App.BrushColor.BlocksColor;
            var material = App.BrushColor.BlocksMaterial;
            m_Material.color = Color.cyan;
            if (!held && !down && (material != BlocksMaterialChoice.Color || App.BrushColor.BlocksFinish.HasValue))
            {
                PreviewMaterial(hit, paint, material);
                return;
            }

            if (m_PaintHover.part != null) ClearPartPreview();
            if (!held && !down)
                m_SurfaceTarget.Draw(hit, m_PaintWhole, new Color32(paint.r, paint.g, paint.b, 210));
            else PaintTarget(hit, paint, material);
        }

        private void PreviewMaterial(FaceHit hit, Color32 paint, BlocksMaterialChoice material)
        {
            // A tint over the opaque original cannot show transmission. Replace
            // the renderer just for this hover, using the committed material slots.
            int? face = m_PaintWhole ? null : hit.Face.id;
            var key = (hit.Part, hit.Mesh, face, App.BrushColor.BlocksPaintRevision);
            if (m_PaintHover != key)
            {
                ClearPartPreview();
                var doc = hit.Widget.EditableBlocksDocument ?? hit.Widget.Model.BlocksSource;
                if (!hit.Matches(doc)) return;
                var selected = BlocksModelImporter.PaintMaterial(doc, paint, choice: material, finish: App.BrushColor.BlocksFinish);
                var result = hit.Mesh.Paint(selected.materialId, face);
                if (result != null) m_PartPreview.BuildPart(hit, doc, result, selected);
                m_PaintHover = key;
            }
            if (m_PartPreview.HasPreview) m_PartPreview.Draw(hit.NativeModelToWorld);
        }

        private void EndSurfaceStroke()
        {
            m_SurfaceStroke = null;
            m_LastPaint = default;
        }

        private void PaintTarget(FaceHit hit, Color32 paint, BlocksMaterialChoice material)
        {
            // A stationary whole-mesh brush would otherwise scan every face each frame.
            // An edit replaces the native mesh, so revisiting a changed part still works.
            int? face = m_PaintWhole ? null : hit.Face.id;
            if (m_LastPaint.widget == hit.Widget && m_LastPaint.mesh == hit.Mesh &&
                m_LastPaint.face == face && m_LastPaint.revision == App.BrushColor.BlocksPaintRevision && m_LastPaint.color.Equals(paint))
                return;

            bool changed = hit.Widget.PaintBlocksFace(hit, paint, m_PaintWhole,
                m_SurfaceStroke ??= new BlocksSurfaceStroke(), material, App.BrushColor.BlocksFinish);
            var current = hit.Widget.EditableBlocksDocument;
            var painted = changed && current != null && (uint)hit.DocumentIndex < current.meshes.Count
                ? current.meshes[hit.DocumentIndex] : hit.Mesh;
            m_LastPaint = (hit.Widget, painted, face, paint, App.BrushColor.BlocksPaintRevision);
            if (!changed) return;
            if (painted != hit.Mesh) BlocksSnapGeometry.AfterPaint(m_SnapGeometry, hit.Mesh, painted);
            else m_SnapGeometry.Remove(hit.Mesh);
            if (Time.unscaledTime < m_NextPaintFeedback) return;
            // Open Blocks Painter limits feedback to twice a second during a sweep.
            m_NextPaintFeedback = Time.unscaledTime + 0.5f;
            InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
        }
    }
}
