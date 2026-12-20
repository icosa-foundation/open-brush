// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using com.google.apps.peltzer.client.model.core;
using TiltBrush.DocumentImport;
using TiltBrush.MeshEditing;
using UnityEngine;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private const float FillDelay = 0.3f;
        private readonly List<Matrix4x4> m_SymmetryMatrices = new();
        private readonly List<(Matrix4x4 Frame, Color Color)> m_Placements = new();
        private MaterialPropertyBlock m_PlacementTint;

        private void CollectSymmetry(bool desktop)
        {
            var pointers = PointerManager.m_Instance;
            if (!desktop && pointers != null)
            {
                pointers.GetGeometrySymmetryMatrices(m_SymmetryMatrices);
                return;
            }
            m_SymmetryMatrices.Clear();
            m_SymmetryMatrices.Add(Matrix4x4.identity);
        }

        private CanvasScript m_InsertionCanvas;
        private Matrix4x4 m_InsertStart, m_InsertPreview;
        private Vector3 m_InsertTip, m_FillScale, m_FillDirection;
        private float m_InsertTime;
        private bool m_UniformFill;
        private bool m_SquareFrameStamp;

        private void UpdateShape(Ray ray, Quaternion rotation, bool down, bool held, bool desktop)
        {
            var canvas = App.Scene.ActiveCanvas;
            bool boolean = Mode == EditMode.Boolean;
            if (!boolean) CollectSymmetry(desktop);
            int count = m_SymmetryMatrices.Count;
            bool blocked = !desktop && !boolean && ModelWidget.LayerBlocksModel(canvas)?.ShapePlacementIssue(canvas, count) != null;
            int previousScale = desktop ? m_DesktopCutterSteps : m_ShapeSizeCm;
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
                m_ProfileExpansion = Vector3.zero;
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
                    m_UniformFill = ShapePreset == FramePreset ? m_SquareFrameStamp : m_SnapLocked;
                    PreparePreviewLines(0, false);
                    commit = false;
                }
            }

            if (boolean)
            {
                bool resized = previousScale != (desktop ? m_DesktopCutterSteps : m_ShapeSizeCm);
                UpdateBoolean(frame, commit, commit || down || resized || wasLocked != m_SnapLocked);
                return;
            }
            var paint = App.BrushColor.BlocksColor;
            m_Placements.Clear();
            for (int i = 0; i < count; ++i)
            {
                // Mirror the finished frame, including Fill and snapping. A coincident
                // copy still belongs to its own pointer and remains independent.
                var pose = m_SymmetryMatrices[i] * frame;
                var color = count > 1 && PointerManager.m_Instance.CurrentSymmetryMode == PointerManager.SymmetryMode.MultiMirror
                    ? PointerManager.m_Instance.CalcColorShift(paint, (float)i / count) : paint;
                m_Placements.Add((pose, color));
                ShowPlacement(pose, color, blocked);
            }
            if (!commit) return;
            var placed = ModelWidget.PlaceBlocksShapes(PlacementGeometry(), frame, m_Placements);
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
                // Tube diameter is a shape setting, not an independent stretch axis.
                if (ShapePreset == TorusPreset && axis == 1) continue;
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
            bool square = m_UniformFill && ShapePreset == FramePreset;
            if (square)
            {
                // Match physical side lengths, not scale factors on a rectangular seed.
                float side = Mathf.Max(size.x * scale.x, size.z * scale.z);
                if (!Locked(0)) scale.x = side / size.x;
                if (!Locked(2)) scale.z = side / size.z;
                scale.y = m_FillScale.y;
            }
            else if (m_UniformFill)
            {
                float factor = Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z));
                for (int axis = 0; axis < 3; ++axis)
                    if (!Locked(axis) && !(ShapePreset == TorusPreset && axis == 1)) scale[axis] = factor;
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
                if (!(square && axis == 1) &&
                    (m_FillDirection[axis] == 0 || Mathf.Abs(delta[axis]) > size[axis] * 0.5f))
                    m_FillDirection[axis] = Mathf.Sign(delta[axis]);
                shift[axis] *= m_FillDirection[axis];
            }
            if (m_Profile != null)
            {
                // Keep the anchor shift. The profile takes over the axes on which
                // stretching the transform would distort a radius or border.
                var expansion = new Vector3(Mathf.Abs(shift.x), 0, Mathf.Abs(shift.z));
                if (m_Profile.Volume)
                {
                    expansion.y = Mathf.Abs(shift.y);
                    scale.y = 1;
                }
                scale.x = scale.z = 1;
                if (expansion != m_ProfileExpansion && m_Profile.Ring)
                {
                    // A partial sweep need not be centered on the ring origin.
                    // Measure its actual sampled bounds once per change.
                    m_RingBounds = m_Profile.Measure(ShapeMesh, expansion);
                }
                m_ProfileExpansion = expansion;
                if (m_Profile.Ring && expansion != Vector3.zero)
                {
                    var growthDelta = m_RingBounds.extents - ShapeMesh.localBounds.extents;
                    // Height remains a normal transform for a hollow cylinder.
                    shift.x = m_FillDirection.x * growthDelta.x - m_RingBounds.center.x;
                    shift.z = m_FillDirection.z * growthDelta.z - m_RingBounds.center.z;
                }
            }
            return m_InsertStart * Matrix4x4.TRS(shift, Quaternion.identity, scale);
        }

        // Keep the controller preview at a physical size. Grid snapping applies to placement and drag extents.
        private int m_ShapeSizeCm = 8;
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
                int sizeCm = Mathf.Clamp(m_ShapeSizeCm + step, 2, 226);
                if (sizeCm != m_ShapeSizeCm)
                {
                    m_ShapeSizeCm = sizeCm;
                    InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
                }
            }
            return m_ShapeSizeCm * 0.01f * App.METERS_TO_UNITS / ShapeDiameter;
        }

        private Vector3 m_ProfileExpansion;
        private readonly ProfilePreview m_ProfileSurface = new();
        private readonly ProfilePreview m_ProfileWire = new();

        private ShapeProfile m_Profile;
        private Bounds m_RingBounds;

        // Most shapes use an ordinary transform. For fixed-size details the same
        // profile maps the original vertices for wire, surface, placement and CSG.
        private sealed class ShapeProfile
        {
            public readonly bool Volume;
            public readonly bool Ring;
            private readonly Vector2 m_Center, m_ArcMid, m_ArcExtent;
            private readonly float m_InnerRadius;
            private readonly float m_HalfCos, m_HalfSin, m_Wall;
            private readonly Vector2 m_Left, m_Top;
            private Vector2 m_TubeGrowth;

            public ShapeProfile(bool volume) => Volume = volume;

            public ShapeProfile(ShapeOptions shape, Bounds bounds, float scale)
            {
                Ring = true;
                m_Center = new Vector2(-bounds.center.x, -bounds.center.z) * scale;
                // Both generators start at the outermost point on +X.
                bool tube = shape.Preset == CylinderPreset;
                float ratio = shape[1] / 100f;
                m_InnerRadius = bounds.max.x * scale * (tube ? ratio : (1 - ratio) / (1 + ratio));
                Vector2 min = Vector2.right, max = Vector2.right;
                int steps = tube ? (int)shape[0] : (int)shape[2];
                float sweep = tube ? 360 : shape[0];
                if (tube)
                {
                    m_Wall = bounds.max.x * scale - m_InnerRadius;
                    m_HalfCos = Mathf.Cos(Mathf.PI / steps);
                    m_HalfSin = Mathf.Sin(Mathf.PI / steps);
                }
                for (int i = 1; i <= steps; ++i)
                {
                    float angle = sweep * Mathf.Deg2Rad * i / steps;
                    var radial = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                    if (radial.x < min.x) m_Left = radial;
                    if (radial.y > max.y) m_Top = radial;
                    min = Vector2.Min(min, radial);
                    max = Vector2.Max(max, radial);
                }
                m_ArcMid = (min + max) * .5f;
                m_ArcExtent = Vector2.Max((max - min) * .5f, Vector2.one * .00001f);
            }

            public Vector3 Expand(Vector3 point, Vector3 expansion)
            {
                if (!Ring)
                {
                    point.x += Mathf.Sign(point.x) * expansion.x;
                    point.y += Mathf.Sign(point.y) * expansion.y;
                    point.z += Mathf.Sign(point.z) * expansion.z;
                    return point;
                }

                // Stretch the inner contour, then offset along its outward normal.
                // This preserves the circular section even at tight bends.
                var radial = new Vector2(point.x, point.z) - m_Center;
                float distance = radial.magnitude;
                var direction = radial / distance;
                var growth = m_Wall > 0 ? m_TubeGrowth :
                    new Vector2(expansion.x / m_ArcExtent.x, expansion.z / m_ArcExtent.y);
                var axes = new Vector2(m_InnerRadius + growth.y, m_InnerRadius + growth.x);
                var normal = m_Wall > 0 ? TubeCorner(direction, axes) : Vector2.Scale(direction, axes).normalized;
                var delta = Vector2.Scale(direction - m_ArcMid, growth)
                    + (distance - m_InnerRadius) * (normal - direction);
                return point + new Vector3(delta.x, 0, delta.y);
            }

            // Intersect adjacent offset edges. The perpendicular wall width is
            // the radial difference times cos(pi / sides), including on triangles.
            private Vector2 TubeCorner(Vector2 direction, Vector2 axes)
            {
                var tangent = new Vector2(-direction.y, direction.x);
                var a = Vector2.Scale(direction * m_HalfCos - tangent * m_HalfSin, axes).normalized;
                var b = Vector2.Scale(direction * m_HalfCos + tangent * m_HalfSin, axes).normalized;
                var bisector = (a + b).normalized;
                return bisector * (m_HalfCos / Mathf.Max(.00001f, Vector2.Dot(a, bisector)));
            }

            private Vector2 FitTube(Vector3 expansion)
            {
                // The offset at each corner depends only on the inner aspect ratio.
                // Solve that one variable once per resize, using the outer bounds
                // as the target. Otherwise narrow holes exaggerate the drag.
                var outer = (m_InnerRadius + m_Wall) * m_ArcExtent + new Vector2(expansion.x, expansion.z);
                float low = 0, high = 1;
                var inner = Vector2.zero;
                for (int i = 0; i < 20; ++i)
                {
                    float fraction = (low + high) * .5f;
                    var axes = new Vector2(1 - fraction, fraction);
                    float x = (TubeCorner(Vector2.right, axes).x - TubeCorner(m_Left, axes).x) * .5f;
                    float z = TubeCorner(m_Top, axes).y;
                    inner.x = (outer.x - m_Wall * x) / m_ArcExtent.x;
                    inner.y = (outer.y - m_Wall * z) / m_ArcExtent.y;
                    if (inner.x * axes.x > inner.y * axes.y) low = fraction;
                    else high = fraction;
                }
                return inner - Vector2.one * m_InnerRadius;
            }

            public Bounds Measure(MMesh mesh, Vector3 expansion)
            {
                if (m_Wall > 0) m_TubeGrowth = FitTube(expansion);
                var bounds = new Bounds();
                bool first = true;
                foreach (var vertex in mesh.GetVertices())
                {
                    Vector3 point = Expand(vertex.loc, expansion);
                    if (first) bounds = new Bounds(point, Vector3.zero);
                    else bounds.Encapsulate(point);
                    first = false;
                }
                return bounds;
            }
        }

        private Bounds PlacementBounds
        {
            get
            {
                var bounds = ShapeMesh.localBounds;
                if (m_ProfileExpansion == Vector3.zero) return bounds;
                if (m_Profile.Ring) return m_RingBounds;
                bounds.extents += m_ProfileExpansion;
                return bounds;
            }
        }

        private MMesh PlacementGeometry()
        {
            if (m_ProfileExpansion == Vector3.zero) return ShapeMesh;
            var result = ShapeMesh.Clone();
            var edit = result.StartOperation();
            foreach (var vertex in ShapeMesh.GetVertices())
                edit.ModifyVertexMeshSpace(vertex.id, m_Profile.Expand(vertex.loc, m_ProfileExpansion));
            edit.Commit();
            result.RecalcBounds();
            return result;
        }

        // During a drag, update only vertex positions. Build the editable mesh
        // on placement or when the Boolean tool actually evaluates a cut.
        private sealed class ProfilePreview
        {
            private Mesh m_Mesh;
            private Vector3[] m_Original, m_Positions;
            private Vector3 m_Expansion;

            public void Update(Mesh mesh, ShapeProfile profile, Vector3 expansion, float units = 1)
            {
                if (mesh != m_Mesh)
                {
                    m_Mesh = mesh;
                    m_Original = mesh.vertices;
                    m_Positions = new Vector3[m_Original.Length];
                    m_Expansion = Vector3.zero;
                }
                if (m_Expansion == expansion) return;
                m_Expansion = expansion;
                for (int i = 0; i < m_Original.Length; i++)
                    m_Positions[i] = expansion == Vector3.zero ? m_Original[i] :
                        profile.Expand(m_Original[i] / units, expansion) * units;
                mesh.SetVertices(m_Positions);
                if (profile.Ring && units != 1) mesh.RecalculateNormals();
            }
        }

        private MMesh m_ShapeMesh;
        private Mesh m_ShapePreviewMesh;
        private bool m_ShapePreviewHasShell;
        private Material m_ShapePreviewMaterial;
        private Material m_FinishPreview;
        private int m_FinishPreviewRevision = -1;

        // Cone uses the cylinder generator with a zero top radius. Keep Panel's Lab preset ID free.
        private const int FramePreset = 2;
        private const int CylinderPreset = 3;
        private const int TorusPreset = 6;
        private const int ConePreset = 9;

        internal sealed class ShapeParameter
        {
            public readonly string Label;
            public readonly float Min;
            public readonly float Max;
            public readonly int Decimals;
            public float Value { get; private set; }

            public ShapeParameter(string label, float min, float max, float initial, int decimals = 0)
            {
                Label = label;
                Min = min;
                Max = max;
                Value = initial;
                Decimals = decimals;
            }

            public bool SetValue(float input)
            {
                float next = Mathf.Clamp((float)Math.Round(input, Decimals), Min, Max);
                if (Value == next) return false;
                Value = next;
                return true;
            }
        }

        internal sealed class ShapeOptions
        {
            public readonly int Preset;
            public readonly ShapeParameter[] Parameters;
            public float this[int index] => Parameters[index].Value;

            public ShapeOptions(int preset, params ShapeParameter[] parameters)
            {
                Preset = preset;
                Parameters = parameters;
            }
        }

        private static ShapeParameter Sides() => new("Sides", 3, 64, 24);

        private readonly ShapeOptions[] m_Shapes =
        {
            new(0, new("Rounding %", 0, 45, 0), new("Segments", 1, 8, 3)),
            new(ConePreset, Sides(), new("Taper %", 0, 100, 100)),
            new(FramePreset,
                new("Border %", 1, 30, 7.5f, 1),
                new("Corners %", 0, 37, 0, 1)),
            new(CylinderPreset, Sides(), new("Hole %", 0, 95, 0)),
            new(5, new("Latitudes", 4, 24, 12), new("Longitudes", 3, 24, 24)),
            new(TorusPreset, new("Sweep", 1, 360, 360),
                new("Tube %", 1, 95, 36.4f, 1),
                new("Ring sides", 3, 96, 32), new("Tube sides", 3, 32, 12)),
            new(ProceduralShapes.PlatonicPreset, new ShapeParameter("Solid", 0,
                ProceduralShapes.SolidNames.Length - 1, ProceduralShapes.DefaultSolid)),
            new(8, new ShapeParameter("Steps", 1, 32, 6))
        };

        internal ShapeOptions OptionsFor(int preset) => Array.Find(m_Shapes, shape => shape.Preset == preset);
        internal int ShapePreset { get; private set; }
        internal event Action ShapeChanged;

        private MMesh ShapeMesh => m_ShapeMesh ??= BuildShape(OptionsFor(ShapePreset));

        private GeometryRecipeData ShapeRecipe(ShapeOptions shape)
        {
            int preset = shape.Preset;
            if (preset == ProceduralShapes.PlatonicPreset)
                return ProceduralShapes.CreateRecipe(preset, (int)shape[0]);

            var data = ProceduralShapes.CreateRecipe(preset == ConePreset ? CylinderPreset : preset).ToJson();
            var parameters = data["Generator"]["Parameters"];
            switch (preset)
            {
                case 0:
                    float rounding = (float)parameters["width"] * shape[0] / 100f;
                    parameters["cornerRadius"] = rounding;
                    parameters["edgeRadius"] = rounding;
                    parameters["cornerSegments"] = (int)shape[1];
                    parameters["edgeSegments"] = (int)shape[1];
                    break;
                case ConePreset:
                case CylinderPreset:
                    float radius = (float)parameters["bottomRadius"];
                    parameters["sides"] = (int)shape[0];
                    parameters["topRadius"] = preset == ConePreset ? radius * (1f - shape[1] / 100f) : radius;
                    break;
                case FramePreset:
                    float width = (float)parameters["width"];
                    if (m_SquareFrameStamp) parameters["height"] = width;
                    parameters["borderWidth"] = width * shape[0] / 100f;
                    parameters["radius"] = width * shape[1] / 100f;
                    break;
                case 5:
                    parameters["latitudeSegments"] = (int)shape[0];
                    parameters["longitudeSegments"] = (int)shape[1];
                    break;
                case TorusPreset:
                    parameters["sweepAngle"] = shape[0];
                    parameters["tubeRadius"] = (float)parameters["ringRadius"] * shape[1] / 100f;
                    parameters["pathSegments"] = (int)shape[2];
                    parameters["tubeSegments"] = (int)shape[3];
                    break;
                case 8:
                    parameters["steps"] = (int)shape[0];
                    break;
            }
            return new GeometryRecipeData(data);
        }

        // Revolve a rectangular wall section. Shared vertices join the outer
        // wall, top rim, inner wall and bottom rim into a closed manifold.
        private static MMesh BuildTube(int sides, float hole)
        {
            var vertices = new List<Vector3>(4 * sides);
            var faces = new List<List<int>>(4 * sides);
            var properties = new List<FaceProperties>(4 * sides);
            for (int i = 0; i < sides; ++i)
            {
                float angle = 2 * Mathf.PI * i / sides;
                var radial = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));
                vertices.Add(radial - Vector3.up);
                vertices.Add(radial + Vector3.up);
                vertices.Add(radial * hole + Vector3.up);
                vertices.Add(radial * hole - Vector3.up);

                int current = 4 * i;
                int next = 4 * ((i + 1) % sides);
                for (int j = 0; j < 4; ++j)
                {
                    int k = (j + 1) % 4;
                    faces.Add(new List<int>(4) { current + j, current + k, next + k, next + j });
                    properties.Add(new FaceProperties(0));
                }
            }
            return new MMesh(0, Vector3.zero, Quaternion.identity, vertices, faces, properties);
        }

        private MMesh BuildShape(ShapeOptions shape)
        {
            m_Profile = null;
            if (shape.Preset == 0 && shape[0] == 0)
            {
                var halfSize = Vector3.one * (ShapeDiameter * .5f);
                return Primitives.AxisAlignedBox(0, Vector3.zero, halfSize, 0);
            }

            bool tube = shape.Preset == CylinderPreset && shape[1] > 0;
            var mesh = tube
                ? BuildTube((int)shape[0], shape[1] / 100f)
                : EditableModelWidget.BuildBlocksMesh(EditableModelManager.Evaluate(ShapeRecipe(shape)), Vector3.one, 0);
            var size = mesh.localBounds.size;
            float scale = ShapeDiameter / Mathf.Max(size.x, size.y, size.z);
            if (tube || shape.Preset == TorusPreset)
                m_Profile = new ShapeProfile(shape, mesh.localBounds, scale);
            else if (shape.Preset == FramePreset || shape.Preset == 0)
                m_Profile = new ShapeProfile(volume: shape.Preset == 0);
            var normalize = Matrix4x4.Scale(Vector3.one * scale) * Matrix4x4.Translate(-mesh.localBounds.center);
            return mesh.CloneTransformed(normalize, 0, MMesh.GROUP_NONE, Vector3.zero, Quaternion.identity);
        }

        internal void SelectShape(int preset, float? choice = null, int parameter = 0)
        {
            var shape = OptionsFor(preset);
            if (shape == null) return;
            bool changed = choice.HasValue && shape.Parameters[parameter].SetValue(choice.Value);
            bool switched = preset != ShapePreset;
            if (!switched && !changed) return;
            SuspendGesture();
            ShapePreset = preset;
            // Slider drags can change the value many times before the next placement preview.
            InvalidateShapeMesh();
            if (switched || shape.Preset == ProceduralShapes.PlatonicPreset) ShapeChanged?.Invoke();
        }

        private void InvalidateShapeMesh()
        {
            m_ProfileExpansion = Vector3.zero;
            m_Profile = null;
            m_ShapeMesh = null;
            if (m_ShapePreviewMesh != null) Destroy(m_ShapePreviewMesh);
            m_ShapePreviewMesh = null;
        }

        // Placement and Boolean use the same hand offset, size, orientation and native geometry.
        private bool TryShapeFrame(Ray ray, Quaternion rotation, bool down, bool held, bool desktop,
            out Matrix4x4 frame, bool blocked = false)
        {
            float scale = PlacementScale(down, held, desktop);
            if (ShapePreset == FramePreset && !desktop)
            {
                // Square the stamp before snapping so a tap and its preview agree.
                bool square = BlocksSnapPose.GetPhase(MoveSnapPressure(false), m_SquareFrameStamp, false)
                    == BlocksSnapPose.Phase.Locked;
                if (square != m_SquareFrameStamp)
                {
                    m_SquareFrameStamp = square;
                    InvalidateShapeMesh();
                    ClearBooleanPreview();
                }
            }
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
