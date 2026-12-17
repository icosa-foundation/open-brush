// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using UnityEngine;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private readonly BlocksTargetPreview m_SurfaceTarget = new();
        private bool m_PaintWhole;

        private void UpdateSurfaceAction(Ray ray, bool down, bool held, bool desktop)
        {
            bool sample = Mode == EditMode.Eyedropper;
            if (!FindTarget(ray, desktop, false, out var hit, toolRadius: TipRadius, sample: sample))
            {
                if (!desktop) ShowPoint(ray.origin);
                else if (m_Outline != null) m_Outline.enabled = false;
                return;
            }

            ShowElement(hit, Matrix4x4.identity);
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

            Color32 paint = App.BrushColor.CurrentColor;
            m_Material.color = Color.cyan;
            if (!held && !down)
                m_SurfaceTarget.Draw(hit, m_PaintWhole, new Color32(paint.r, paint.g, paint.b, 210));
            else if (hit.Widget.PaintBlocksFace(hit.Mesh.id, hit.Face.id, paint, m_PaintWhole))
                InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
        }
    }
}
