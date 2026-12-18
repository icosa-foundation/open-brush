// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using com.google.apps.peltzer.client.model.core;
using TiltBrush.DocumentImport;
using TiltBrush.MeshEditing;
using UnityEngine;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private const float FillDelay = 0.3f;
        private CanvasScript m_InsertionCanvas;
        private Matrix4x4 m_InsertStart, m_InsertPreview;
        private Vector3 m_InsertTip, m_FillScale, m_FillDirection;
        private float m_InsertTime;
        private bool m_UniformFill;

        private void UpdateShape(Ray ray, Quaternion rotation, bool down, bool held, bool desktop)
        {
            var canvas = App.Scene.ActiveCanvas;
            bool boolean = Mode == EditMode.Boolean;
            bool blocked = !desktop && !boolean && ModelWidget.LayerBlocksModel(canvas)?.ShapePlacementIssue(canvas) != null;
            int previousScale = desktop ? m_DesktopCutterSteps : m_ShapeCells;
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
                // Consume deflections while the gesture owns the controller.
                if (ReadStick().sqrMagnitude >= 0.36f) m_StickLatched = true;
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
                    m_FillDirection = Vector3.zero;
                    m_UniformFill = m_SnapLocked;
                    PreparePreviewLines(0, false);
                    commit = false;
                }
            }

            if (boolean)
            {
                bool resized = previousScale != (desktop ? m_DesktopCutterSteps : m_ShapeCells);
                UpdateBoolean(frame, commit, commit || down || resized || wasLocked != m_SnapLocked);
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
            var settings = SelectionManager.m_Instance;
            var scale = Vector3.one;
            bool Locked(int axis) => axis == 0 ? settings.m_LockTranslationX :
                axis == 1 ? settings.m_LockTranslationY : settings.m_LockTranslationZ;
            // Work in the shape's frozen axes. A Y lock keeps a slab's thickness
            // even when the slab is tilted relative to the canvas.
            var growth = Vector3.zero;
            for (int axis = 0; axis < 3; ++axis)
            {
                if (Locked(axis) || size[axis] <= 0) continue;
                float extra = Mathf.Abs(delta[axis]) - size[axis] * 0.5f;
                // Open Blocks uses a dead band to keep a one-axis drag from
                // accidentally stretching the other two dimensions.
                float threshold = m_FillScale[axis] < 1.1f ? 0.2f : 0f;
                // A frame lies in XZ. A small wobble normal to the profile can be
                // several times its shell thickness, especially with grid snapping.
                float span = size[axis];
                if (ShapePreset == FramePreset && axis == 1)
                {
                    if (m_UniformFill) continue;
                    span = Mathf.Max(span, Mathf.Min(size.x, size.z));
                }
                if (extra > span * threshold) growth[axis] = extra;
            }
            float toCanvas = m_InsertStart.MultiplyVector(Vector3.right).magnitude / m_InsertionCanvas.Pose.scale;
            var snapped = settings.SnapToGrid_CS((size + growth) * toCanvas) / toCanvas;
            for (int axis = 0; axis < 3; ++axis)
            {
                if (growth[axis] > 0) scale[axis] = Mathf.Max(1, snapped[axis] / size[axis]);
            }
            if (m_UniformFill)
            {
                float factor = Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z));
                for (int axis = 0; axis < 3; ++axis)
                    if (!Locked(axis)) scale[axis] = factor;
            }
            m_FillScale = scale;
            var shift = Vector3.Scale(size, scale - Vector3.one) * 0.5f;
            for (int axis = 0; axis < 3; ++axis)
            {
                if (scale[axis] == 1f)
                {
                    m_FillDirection[axis] = 0;
                    continue;
                }
                // Proportional fill also grows axes the hand barely moved along.
                // Keep their anchors until the hand leaves the starting bounds.
                if (m_FillDirection[axis] == 0 || Mathf.Abs(delta[axis]) > size[axis] * 0.5f)
                    m_FillDirection[axis] = Mathf.Sign(delta[axis]);
                shift[axis] *= m_FillDirection[axis];
            }
            return m_InsertStart * Matrix4x4.TRS(shift, Quaternion.identity, scale);
        }

        // Open Blocks uses (scaleDelta + 6) grid cells, with a default of 8.
        private int m_ShapeCells = 8;
        private int m_DesktopCutterSteps;

        private float PlacementScale(bool down, bool held, bool desktop)
        {
            if (desktop)
                return App.METERS_TO_UNITS * (Mode == EditMode.PlaceShape ? 1f :
                    StepScale(ref m_DesktopCutterSteps, StickStep(true).y));

            var stick = StickStep(false);
            if (down || held) m_ScaleRepeat = 0;
            else if (stick.x != 0)
            {
                int index = Array.IndexOf(m_Shapes, OptionsFor(ShapePreset));
                int count = m_Shapes.Length;
                SelectShape(m_Shapes[(index + (int)stick.x + count) % count].Preset);
            }
            else
            {
                int step = RepeatScaleStep((int)stick.y, 4);
                int cells = Mathf.Clamp(m_ShapeCells + step, 2, 226);
                if (cells != m_ShapeCells)
                {
                    m_ShapeCells = cells;
                    InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
                }
            }
            return m_ShapeCells * WorldGridSize / ShapeDiameter;
        }

        private MMesh m_ShapeMesh;
        private Mesh m_ShapePreviewMesh;
        private Material m_ShapePreviewMaterial;

        // Cone uses the cylinder generator with a zero top radius. Keep Panel's Lab preset ID free.
        private const int FramePreset = 2;
        private const int ConePreset = 9;

        internal sealed class ShapeOptions
        {
            public readonly int Preset;
            public readonly string Label;
            public readonly float Min;
            public readonly float Max;
            public readonly int Decimals;
            public float Value { get; private set; }
            public bool IsPlatonic => Preset == ProceduralShapes.PlatonicPreset;
            public string Description => IsPlatonic ? ProceduralShapes.SolidNames[(int)Value] : $"{Label} {Value:g}";

            public ShapeOptions(int preset, string label, float min, float max, float initial, int decimals = 0)
            {
                Preset = preset;
                Label = label;
                Min = min;
                Max = max;
                Value = initial;
                Decimals = decimals;
            }

            public float Clamp(float input) => Mathf.Clamp((float)Math.Round(input, Decimals), Min, Max);
            public void Select(float value) => Value = value;
        }

        // Values are in display units. Proportions are relative to the unscaled shape width.
        private readonly ShapeOptions[] m_Shapes =
        {
            new(0, "Height (% of width)", 10, 400, 100),
            new(ConePreset, "Cone sides", 3, 64, 24),
            new(FramePreset, "Border (% of width)", 1, 30, 7.5f, 1),
            new(3, "Cylinder sides", 3, 64, 24),
            new(5, "Latitude segments", 4, 12, 12),
            new(6, "Sweep (degrees)", 1, 360, 360),
            new(ProceduralShapes.PlatonicPreset, "Solid", 0, ProceduralShapes.SolidNames.Length - 1,
                ProceduralShapes.DefaultSolid),
            new(8, "Steps", 1, 32, 6)
        };

        internal ShapeOptions OptionsFor(int preset) => Array.Find(m_Shapes, shape => shape.Preset == preset);
        internal int ShapePreset { get; private set; }
        internal event Action ShapeChanged;

        private MMesh ShapeMesh => m_ShapeMesh ??= BuildShape(OptionsFor(ShapePreset));

        private static GeometryRecipeData ShapeRecipe(int preset, float value)
        {
            if (preset == ProceduralShapes.PlatonicPreset)
                return ProceduralShapes.CreateRecipe(preset, (int)value);

            var data = ProceduralShapes.CreateRecipe(preset == ConePreset ? 3 : preset).ToJson();
            var parameters = data["Generator"]["Parameters"];
            switch (preset)
            {
                case ConePreset:
                    parameters["topRadius"] = 0f;
                    goto case 3;
                case 3:
                    parameters["sides"] = (int)value;
                    break;
                case FramePreset:
                    parameters["radius"] = 0f;
                    parameters["borderWidth"] = (float)parameters["width"] * value / 100f;
                    break;
                case 5:
                    parameters["latitudeSegments"] = (int)value;
                    parameters["longitudeSegments"] = 2 * (int)value;
                    break;
                case 6:
                    parameters["sweepAngle"] = value;
                    break;
                case 8:
                    parameters["steps"] = (int)value;
                    break;
            }
            return new GeometryRecipeData(data);
        }

        private static MMesh BuildShape(ShapeOptions shape)
        {
            float value = shape.Value;
            if (shape.Preset == 0)
            {
                float height = value / 100f;
                var halfSize = new Vector3(1, height, 1) * (ShapeDiameter * .5f / Mathf.Max(1, height));
                return Primitives.AxisAlignedBox(0, Vector3.zero, halfSize, 0);
            }

            var poly = EditableModelManager.Evaluate(ShapeRecipe(shape.Preset, value));
            var mesh = EditableModelWidget.BuildBlocksMesh(poly, Vector3.one, 0);
            var size = mesh.localBounds.size;
            float scale = ShapeDiameter / Mathf.Max(size.x, size.y, size.z);
            var normalize = Matrix4x4.Scale(Vector3.one * scale) * Matrix4x4.Translate(-mesh.localBounds.center);
            return mesh.CloneTransformed(normalize, 0, MMesh.GROUP_NONE, Vector3.zero, Quaternion.identity);
        }

        internal void SelectShape(int preset, float? choice = null)
        {
            var shape = OptionsFor(preset);
            if (shape == null) return;
            float value = shape.Clamp(choice ?? shape.Value);
            if (preset == ShapePreset && value == shape.Value) return;
            SuspendGesture();
            ShapePreset = preset;
            shape.Select(value);
            // Slider drags can change the value many times before the next placement preview.
            m_ShapeMesh = null;
            if (m_ShapePreviewMesh != null) Destroy(m_ShapePreviewMesh);
            m_ShapePreviewMesh = null;
            ShapeChanged?.Invoke();
        }

        // Placement and Boolean use the same hand offset, size, orientation and native geometry.
        private bool TryShapeFrame(Ray ray, Quaternion rotation, bool down, bool held, bool desktop,
            out Matrix4x4 frame, bool blocked = false)
        {
            float scale = PlacementScale(down, held, desktop);
            var center = ray.GetPoint(0.25f * ShapeMesh.localBounds.size.magnitude * scale);
            if (desktop)
            {
                center = Mode == EditMode.Boolean && FindTarget(ray, true, false, out var surface)
                    ? surface.Point : ray.GetPoint(0.6f * App.METERS_TO_UNITS);
                if (Mode == EditMode.PlaceShape) rotation = App.Scene.ActiveCanvas.transform.rotation;
            }
            var canvas = App.Scene.ActiveCanvas;
            var settings = SelectionManager.m_Instance;
            if (!desktop && settings.SnappingAngle > 0)
            {
                var axes = canvas.Pose.rotation;
                rotation = axes * settings.QuantizeAngle_CS(Quaternion.Inverse(axes) * rotation);
            }
            frame = Matrix4x4.TRS(center, rotation, Vector3.one * scale);
            if (!desktop && settings.SnappingGridSize > 0)
            {
                // Snap the closest side of each bound, respecting the canvas axis toggles.
                var bounds = BlocksSnapGeometry.TransformBounds(ShapeMesh.localBounds,
                    canvas.transform.worldToLocalMatrix * frame);
                var offset = BlocksSnapPose.GridOffset(bounds, settings.SnappingGridSize);
                if (!settings.m_EnableSnapTranslationX) offset.x = 0;
                if (!settings.m_EnableSnapTranslationY) offset.y = 0;
                if (!settings.m_EnableSnapTranslationZ) offset.z = 0;
                frame = Matrix4x4.Translate(canvas.transform.TransformVector(offset)) * frame;
            }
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
