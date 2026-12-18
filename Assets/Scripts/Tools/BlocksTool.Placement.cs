// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using com.google.apps.peltzer.client.model.core;
using TiltBrush.MeshEditing;
using UnityEngine;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private const float FillDelay = 0.3f;
        private CanvasScript m_InsertionCanvas;
        private Matrix4x4 m_InsertStart, m_InsertPreview;
        private Vector3 m_InsertTip, m_FillScale;
        private float m_InsertTime;
        private bool m_UniformFill;

        private void UpdateShape(Ray ray, Quaternion rotation, bool down, bool held, bool desktop)
        {
            var canvas = App.Scene.ActiveCanvas;
            bool boolean = Mode == EditMode.Boolean;
            bool blocked = !desktop && !boolean && ModelWidget.LayerBlocksModel(canvas)?.ShapePlacementIssue(canvas) != null;
            int previousScale = m_ShapeScaleSteps;
            bool wasLocked = m_SnapLocked;
            bool commit = down;
            Matrix4x4 frame;

            if (m_InsertionCanvas != null)
            {
                if (canvas != m_InsertionCanvas || !SnapReferenceValid())
                {
                    CancelGesture();
                    EatInput();
                    return;
                }
                // Ignore release jitter and commit the last preview the user saw.
                if (held && Time.unscaledTime - m_InsertTime >= FillDelay)
                {
                    m_UniformFill = BlocksSnapPose.GetPhase(MoveSnapPressure(false), m_UniformFill, false)
                        == BlocksSnapPose.Phase.Locked;
                    m_InsertPreview = FillFrame(ray.origin);
                }
                frame = m_InsertPreview;
                commit = !held;
                if (commit) m_InsertionCanvas = null;
            }
            else
            {
                if (!TryShapeFrame(ray, rotation, down, held, desktop, out frame, blocked))
                {
                    if (boolean) ClearBooleanPreview();
                    return;
                }
                if (!desktop && down && held)
                {
                    m_InsertionCanvas = canvas;
                    m_InsertStart = m_InsertPreview = frame;
                    m_InsertTip = ray.origin;
                    m_InsertTime = Time.unscaledTime;
                    m_FillScale = Vector3.one;
                    m_UniformFill = m_SnapLocked;
                    PreparePreviewLines(0, false);
                    commit = false;
                }
            }

            if (boolean)
            {
                UpdateBoolean(frame, commit, commit || down || previousScale != m_ShapeScaleSteps ||
                    wasLocked != m_SnapLocked);
                return;
            }
            ShowPlacement(frame, blocked);
            if (!commit) return;
            var placed = ModelWidget.PlaceBlocksShape(ShapeMesh, frame);
            if (placed == null) return;
            if (m_HasSnapPreview && !RefreshSnapReference()) ClearMoveSnap();
            if (!desktop) InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
        }

        private Matrix4x4 FillFrame(Vector3 tip)
        {
            // Work in the orientation frozen at trigger-down. Each axis grows away
            // from its opposite face, switching anchors when the hand crosses back.
            var delta = m_InsertStart.inverse.MultiplyVector(tip - m_InsertTip);
            var size = ShapeMesh.localBounds.size;
            var scale = Vector3.one;
            for (int axis = 0; axis < 3; ++axis)
            {
                if (size[axis] <= 0) continue;
                float extra = Mathf.Abs(delta[axis]) - size[axis] * 0.5f;
                // Open Blocks uses a dead band to keep a one-axis drag from
                // accidentally stretching the other two dimensions.
                float threshold = m_FillScale[axis] < 1.1f ? 0.2f : 0f;
                if (extra > size[axis] * threshold) scale[axis] += extra / size[axis];
            }
            if (m_UniformFill) scale = Vector3.one * Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z));
            m_FillScale = scale;
            var shift = Vector3.Scale(size, scale - Vector3.one) * 0.5f;
            for (int axis = 0; axis < 3; ++axis)
                if (delta[axis] < 0) shift[axis] = -shift[axis];
            return m_InsertStart * Matrix4x4.TRS(shift, Quaternion.identity, scale);
        }

        private float PlacementScale(ref int steps, bool down, bool held, bool desktop)
        {
            int previousScale = steps;
            float step = StickStep(desktop).y;
            if (!desktop)
            {
                // Commit the displayed size even if a repeat falls on trigger-down.
                // Consume deflections while held so release cannot restart scaling.
                if (down || held)
                {
                    m_ScaleRepeat = 0;
                    step = 0;
                }
                else step = RepeatScaleStep((int)step, 1);
            }
            float scale = StepScale(ref steps, step);
            if (!desktop && previousScale != steps)
                InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
            return scale;
        }

        private int m_ShapeScaleSteps;
        private MMesh m_ShapeMesh;
        private Mesh m_ShapePreviewMesh;
        private Material m_ShapePreviewMaterial;

        internal int ShapePreset { get; private set; }
        internal event Action ShapeChanged;

        private MMesh ShapeMesh => m_ShapeMesh ??= BuildShape(ShapePreset);

        private static MMesh BuildShape(int preset)
        {
            if (preset == 0)
                return Primitives.AxisAlignedBox(0, Vector3.zero, Vector3.one * (ShapeDiameter * 0.5f), 0);
            var poly = EditableModelManager.Evaluate(ProceduralShapes.CreateRecipe(preset));
            var mesh = EditableModelWidget.BuildBlocksMesh(poly, Vector3.one, 0);
            var size = mesh.localBounds.size;
            float scale = ShapeDiameter / Mathf.Max(size.x, size.y, size.z);
            var normalize = Matrix4x4.Scale(Vector3.one * scale) * Matrix4x4.Translate(-mesh.localBounds.center);
            return mesh.CloneTransformed(normalize, 0, MMesh.GROUP_NONE, Vector3.zero, Quaternion.identity);
        }

        internal void SelectShape(int preset)
        {
            if (!ProceduralShapes.IsPresetVisible(preset) || preset == ShapePreset) return;
            var mesh = BuildShape(preset);
            SuspendGesture();
            ShapePreset = preset;
            m_ShapeMesh = mesh;
            if (m_ShapePreviewMesh != null) Destroy(m_ShapePreviewMesh);
            m_ShapePreviewMesh = null;
            ShapeChanged?.Invoke();
        }

        // Placement and Boolean use the same hand offset, size, orientation and native geometry.
        private bool TryShapeFrame(Ray ray, Quaternion rotation, bool down, bool held, bool desktop,
            out Matrix4x4 frame, bool blocked = false)
        {
            float scale = App.METERS_TO_UNITS * (desktop && Mode == EditMode.PlaceShape ? 1f :
                PlacementScale(ref m_ShapeScaleSteps, down, held, desktop));
            var center = ray.GetPoint(0.25f * ShapeMesh.localBounds.size.magnitude * scale);
            if (desktop)
            {
                center = Mode == EditMode.Boolean && FindTarget(ray, true, false, out var surface)
                    ? surface.Point : ray.GetPoint(0.6f * App.METERS_TO_UNITS);
                if (Mode == EditMode.PlaceShape) rotation = App.Scene.ActiveCanvas.transform.rotation;
            }
            frame = Matrix4x4.TRS(center, rotation, Vector3.one * scale);
            BeginOutline(0, false);
            if (blocked)
            {
                ClearMoveSnap();
                PreparePreviewLines(0, false);
                return true;
            }
            if (desktop && Mode == EditMode.PlaceShape) return true;
            if (!UpdatePlacementSnap(ShapeMesh, null, frame, MoveSnapPressure(desktop),
                false, desktop, out var correction))
            {
                ClearMoveSnap();
                PreparePreviewLines(0, false);
                return false;
            }
            frame = correction * frame;
            return true;
        }
    }
}
