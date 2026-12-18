// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using System;
using System.Linq;
using System.Collections.Generic;
using OpenBrush.Multiplayer;
using UnityEngine;
using UnityEngine.InputSystem;
using TiltBrush.MeshEditing;

namespace TiltBrush
{
    public partial class BlocksTool : BaseTool
    {
        public enum EditMode { PlaceShape, Extrude, Reshape, SubdivideFace, Move, Boolean, Paint, Eyedropper, Erase, Select }
        internal enum Element { Face, Edge, Vertex }
        private enum CutMode { Face, Loop, Plane }
        private CutMode m_CutMode;
        public EditMode Mode { get; private set; } = EditMode.PlaceShape;
        internal event Action ModeChanged;
        private Texture2D m_ModeIcon;

        private bool CanStamp => MeshMode && m_MeshHandles.Active != TransformHandles.Handle.None && !m_MovePivot;

        public override float GetSizeRatio(InputManager.ControllerName controller, VrInput input) =>
            controller == InputManager.ControllerName.Brush && CanStamp
                ? InputManager.Brush.DuplicateHoldProgress
                : base.GetSizeRatio(controller, input);

        public override void AssignControllerMaterials(InputManager.ControllerName controller)
        {
            if (controller == InputManager.ControllerName.Wand && m_Sweeping)
            {
                InputManager.Wand.Geometry.ShowUndoRedo(m_SweepCursor > 0, m_SweepCursor < m_SweepSteps.Count);
                return;
            }
            if (controller != InputManager.ControllerName.Brush) return;
            var geometry = InputManager.Brush.Geometry;
            if (CanStamp)
            {
                geometry.ShowDuplicateOption();
                return;
            }
            if (m_ModeIcon == null || InputBlocked()) return;
            bool? alternate = Mode switch
            {
                EditMode.Erase => m_DeletePart,
                EditMode.Paint => m_PaintWhole,
                // At the center the button edits the pivot, even in Clone mode.
                EditMode.Move or EditMode.Select when m_MovePivot || m_HoverMeshCenter => m_MovePivot,
                EditMode.Move => m_Clone,
                EditMode.Boolean => m_BooleanMode != 0,
                EditMode.SubdivideFace => m_CutMode != CutMode.Face,
                EditMode.Extrude or EditMode.Reshape => m_SelectCoplanar,
                _ => null
            };
            if (alternate.HasValue) geometry.ShowModeButton(alternate.Value, m_ModeIcon);
        }

        internal void ShowCurrentMode()
        {
            string label = Mode switch
            {
                EditMode.Boolean => BooleanNames[m_BooleanMode],
                EditMode.Erase => m_DeletePart ? "Delete part" : "Erase mesh or group",
                EditMode.Paint => m_PaintWhole ? "Paint mesh" : "Paint face",
                EditMode.Eyedropper => "Pick face color",
                EditMode.Select => m_MovePivot ? "Move pivot" : "Select meshes",
                EditMode.Move => m_MovePivot ? "Move pivot" : m_Clone ? "Clone" : "Move",
                EditMode.SubdivideFace => $"{m_CutMode} Cut",
                EditMode.Extrude or EditMode.Reshape => m_SelectCoplanar ? "Connected faces" : "Individual elements",
                _ => null
            };
            if (label != null) OutputWindowScript.m_Instance?.CreateInfoCardAtController(
                InputManager.ControllerName.Brush, label, alsoConsole: false);
        }

        private bool MeshMode => Mode == EditMode.Move || Mode == EditMode.Select;

        private bool ElementMode => Mode == EditMode.Reshape || Mode == EditMode.Extrude;

        internal void SelectMode(EditMode mode, Texture2D icon = null)
        {
            m_ModeIcon = icon;
            if (Mode == mode) return;
            bool keepMeshes = MeshMode && (mode == EditMode.Move || mode == EditMode.Select);
            bool keepFaces = ElementMode && (mode == EditMode.Reshape || mode == EditMode.Extrude);
            SuspendGesture(keepMeshes || keepFaces);
            if (keepFaces) m_Selection.RemoveAll(hit => hit.Kind != Element.Face);
            if (!keepMeshes) ReleaseGeometryCaches();
            Mode = mode;
            ModeChanged?.Invoke();
        }

        private const float ShapeDiameter = 0.1f; // Native metres, before thumbstick scaling.
        private const float HandJitter = 0.001f * App.METERS_TO_UNITS;
        private const float FaceDepth = 0.015f * App.METERS_TO_UNITS;
        private static readonly int[] CubeOutline = { 0, 1, 3, 2, 0, 4, 5, 1, 5, 7, 3, 7, 6, 2, 6, 4 };

        internal struct FaceHit
        {
            internal ModelWidget Widget;
            internal MMesh Mesh;
            internal int DocumentIndex;

            // A slot can be reused after deletion. Match the immutable revision as well.
            internal bool Matches(PeltzerFile document) => document != null &&
                (uint)DocumentIndex < document.meshes.Count && document.meshes[DocumentIndex] == Mesh;

            internal Face Face;
            internal Transform Part;
            internal Vector3 Point;
            internal Element Kind;
            internal int Index;

            internal Matrix4x4 LocalToWorld;
            internal Matrix4x4 CurrentFrame => Widget is EditableModelWidget shape
                ? shape.BlocksLocalToWorld : Part.localToWorldMatrix;
            internal Matrix4x4 NativeMeshToWorld =>
                LocalToWorld * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS);
            internal Matrix4x4 NativeModelToWorld => NativeMeshToWorld * Mesh.GetTransform().inverse;
            internal Vector3 Vertex(int id) =>
                LocalToWorld.MultiplyPoint3x4(Mesh.VertexPositionInMeshCoords(id) * App.METERS_TO_UNITS);
            internal Vector3 PullVector => LocalToWorld.MultiplyVector(Face.normal * App.METERS_TO_UNITS);
        }

        private LineRenderer m_Outline;
        private Material m_Material;
        private FaceHit m_Target;
        private Vector3 m_StartPosition;
        private Quaternion m_StartRotation;
        private float m_Pull;
        private int m_TaperSteps;

        // Step 17 is the first power of 1.2 beyond 20. Keep the integer position
        // through clamping so reversing the stick always returns to exactly 1.
        private static float StepScale(ref int steps, float input, bool allowCollapse = false)
        {
            const int limit = 17;
            steps = Mathf.Clamp(steps + (int)input, allowCollapse ? -limit - 1 : -limit, limit);
            if (steps == 0) return 1;
            if (steps < -limit) return 0;
            return Mathf.Clamp(Mathf.Pow(1.2f, steps), 0.05f, 20f);
        }
        private static Matrix4x4 ScaleAroundPivot(Vector3 center, float scale) =>
            Matrix4x4.TRS(center * (1 - scale), Quaternion.identity, Vector3.one * scale);

        private bool m_StickLatched;
        private int m_ScaleRepeat;
        private float m_NextScaleTime;

        private int RepeatScaleStep(int step, int maxSteps)
        {
            if (step != 0)
            {
                m_ScaleRepeat = step;
                m_NextScaleTime = Time.unscaledTime + 0.5f;
                return step;
            }
            if (m_ScaleRepeat == 0 || Time.unscaledTime < m_NextScaleTime) return 0;
            m_NextScaleTime = Time.unscaledTime + 0.2f;
            m_ScaleRepeat = Mathf.Clamp(m_ScaleRepeat + (int)Mathf.Sign(m_ScaleRepeat), -maxSteps, maxSteps);
            return m_ScaleRepeat;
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

        private CanvasScript m_PlacementCanvas;
        private int m_ShapeScaleSteps;
        private Matrix4x4 m_PlacementFrame;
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
        private Matrix4x4 ShapeFrame(Ray ray, Quaternion rotation, bool down, bool held, bool desktop,
            Vector3 desktopCenter)
        {
            float scale = App.METERS_TO_UNITS * (desktop && Mode == EditMode.PlaceShape ? 1f :
                PlacementScale(ref m_ShapeScaleSteps, down, held, desktop));
            var center = desktop ? desktopCenter :
                ray.GetPoint(0.11f * App.METERS_TO_UNITS + ShapeDiameter * 0.5f * scale);
            return Matrix4x4.TRS(center, rotation, Vector3.one * scale);
        }

        private Vector2 m_CutMouseDrag;
        private int m_PlaneAxis = -1;
        // Release must use the same face repair policy as the last displayed cut.
        private readonly List<(FaceHit part, List<MeshSubdivision.Cut> cuts, bool allowNoncoplanar)> m_CutPreview = new();
        private (CutMode mode, (int, int) first, (int, int) second, bool allowNoncoplanar)? m_SnappedCutKey;
        private MeshSubdivision.PreviewBuffers m_CutBuffers;
        private bool m_CutValid;
        private bool Dragging => m_Target.Face != null;

        public override bool LockPointerToSketchSurface() => false;
        public override bool CanAdjustSize() => false;
        public override bool AllowsWidgetManipulation() => !InputBlocked();
        public override bool AllowWorldTransformation() => !InputBlocked();
        public override bool InputBlocked() =>
            Dragging || m_PlacementCanvas != null || m_Sweeping || m_StepTargets != null || m_SurfaceStroke != null;

        public override void EnableTool(bool enable)
        {
            base.EnableTool(enable);
            SuspendGesture();
            if (enable) EatInput();
            else ReleaseGeometryCaches();
        }

        public override void HideTool(bool hide)
        {
            base.HideTool(hide);
            if (hide) SuspendGesture(keepSelection: MeshMode || ElementMode);
        }

        protected override void OnDestroy()
        {
            RestoreMoveSurfaces();
            m_BooleanPreview.Dispose();
            if (m_TrailMesh != null) Destroy(m_TrailMesh);
            m_MeshHandleDisplay?.Dispose();
            ClearSurfacePreview();
            ReleaseGeometryCaches();
            if (m_SnapPreviewMaterial != null) Destroy(m_SnapPreviewMaterial);
            if (m_BooleanTargetMaterial != null) Destroy(m_BooleanTargetMaterial);
            if (m_ShapePreviewMesh != null) Destroy(m_ShapePreviewMesh);
            if (m_ShapePreviewMaterial != null) Destroy(m_ShapePreviewMaterial);
            if (m_Material != null) Destroy(m_Material);
            base.OnDestroy();
        }

        // Blocks panel buttons share one tool. Keep buffers across gestures, but
        // release the last mesh and its GPU buffers when leaving the mode.
        private void ReleaseGeometryCaches()
        {
            m_TopologyOverlay?.Dispose();
            m_TopologyOverlay = null;
            m_PreviewBatch?.Dispose();
            m_PreviewBatch = null;
            m_RegionMesh = null;
            m_RegionSeed = null;
            m_RegionFaces.Clear();
            m_RejectedPreview.Dispose();
            m_SurfaceTarget.Dispose();
            m_SurfaceBuffers = null;
            m_PartPreview.Dispose();
            ClearWireMeshes();
        }

        private SketchMemoryScript m_History;

        private void OnDisable()
        {
            if (m_History != null)
            {
                m_History.CommandUndo -= OnHistoryChanged;
                m_History.CommandRedo -= OnHistoryChanged;
                m_History = null;
            }
            CancelGesture();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) InterruptGesture();
        }

        private void OnHistoryChanged(BaseCommand command) => InterruptGesture();

        private void InterruptGesture()
        {
            // Undo may replace a widget's renderers or the entire layer document.
            // A held paint or erase trigger must not immediately redo the edit.
            SuspendGesture(keepSelection: MeshMode && AllCurrent(m_Selection));
            EatInput();
        }

        private void SuspendGesture(bool keepSelection = false)
        {
            // EatInput covers the trigger. Require neutral on the stick as well
            // before accepting scale, mirror or group on a newly tracked part.
            m_StickLatched = true;
            CancelGesture(keepSelection);
        }

        private void CancelGesture(bool keepSelection = false)
        {
            // Panel focus can hide the tool before SelectMode runs. Only carry finished
            // picks. UpdateElements checks their revisions and frames on return.
            keepSelection = keepSelection && !InputBlocked() && m_Selection.Count > 0;
            EndSurfaceStroke();
            ClearPartPreview();
            ClearBooleanPreview();
            ClearSurfacePreview();
            m_PreviewBatch?.ForgetSelection();
            ClearMovePreview();
            if (m_Material != null) m_Material.color = Color.cyan;
            m_MeshHandles.End();
            m_HoverMeshCenter = false;
            m_HoverGroup.Clear();
            m_MovePivot = false;
            if (!keepSelection)
            {
                m_MeshPivotLocal = null;
                m_Selection.Clear();
            }
            ClearMoveSnap();
            m_PendingRemoval = default;
            m_Target = default;
            m_PlacementCanvas = null;
            m_CutMouseDrag = Vector2.zero;
            m_PlaneAxis = -1;
            m_CutPreview.Clear();
            m_SnappedCutKey = null;
            m_CutBuffers = null;
            m_Pull = 0;
            m_TaperSteps = 0;
            EndSweep();
            m_MeshScale = 1;
            m_ScaleRepeat = 0;
            m_MirrorSigns = Vector3.one;
            if (m_Outline != null) m_Outline.enabled = false;
        }

        public override void UpdateTool()
        {
            base.UpdateTool();
            bool panelInput = ToolHidden() || IsEatingInput;
            bool inactive = ExitRequested() || SketchControlsScript.m_Instance.IsViewOnly ||
                MultiplayerManager.m_Instance?.State == ConnectionState.IN_ROOM;
            if (!m_AllowDrawing || panelInput || inactive)
            {
                SuspendGesture(keepSelection: !inactive && (ElementMode || (MeshMode && panelInput)));
                return;
            }
            bool desktop = App.Config.m_SdkMode == SdkMode.Monoscopic || !App.VrSdk.IsHmdInitialized();
            Ray ray;
            var rotation = Quaternion.identity;
            if (desktop)
            {
                if (Mouse.current == null) { CancelGesture(); return; }
                var camera = App.VrSdk.GetVrCamera();
                ray = Cursor.lockState == CursorLockMode.Locked
                    ? camera.ViewportPointToRay(new Vector3(0.5f, 0.5f))
                    : camera.ScreenPointToRay(Mouse.current.position.ReadValue());
            }
            else
            {
                // Tracking can return over a different part while the trigger is
                // still down. Require a release before resuming paint or erase.
                if (!InputManager.Brush.IsTrackedObjectValid) { InterruptGesture(); return; }
                var brush = InputManager.m_Instance.GetBrushControllerAttachPoint();
                ray = new Ray(brush.position, brush.forward);
                rotation = brush.rotation;
            }

            var input = InputManager.m_Instance;
            bool down = input.GetCommandDown(InputManager.SketchCommands.Activate);
            bool held = input.GetCommand(InputManager.SketchCommands.Activate);
            bool switchMode = desktop ? Keyboard.current?.backslashKey.wasPressedThisFrame == true :
                input.GetCommandDown(InputManager.SketchCommands.ToggleReshape);
            if (!InputBlocked() && !held && switchMode)
            {
                if (Mode == EditMode.Boolean)
                {
                    m_ScaleRepeat = 0;
                    m_BooleanMode = (m_BooleanMode + 1) % BooleanModes.Length;
                }
                else if (Mode == EditMode.Erase)
                {
                    ClearPartPreview();
                    m_DeletePart = !m_DeletePart;
                }
                else if (Mode == EditMode.Paint) m_PaintWhole = !m_PaintWhole;
                else if (MeshMode)
                {
                    if (m_MovePivot) m_MovePivot = false;
                    else if (!desktop && CanEditMeshPivot(ray.origin)) m_MovePivot = true;
                    else if (Mode == EditMode.Move) m_Clone = !m_Clone;
                }
                else if (Mode == EditMode.SubdivideFace) m_CutMode = (CutMode)(((int)m_CutMode + 1) % 3);
                else if (Mode == EditMode.Extrude || Mode == EditMode.Reshape) ToggleCoplanarSelection();
                ShowCurrentMode();
            }
            UpdateGesture(ray, rotation, down, held, desktop, desktop ? Mouse.current.delta.ReadValue() : Vector2.zero);
            if (m_Sweeping && !desktop) DrawSweepTrail(ray.origin);
        }

        internal void UpdateGesture(Ray ray, Quaternion rotation, bool down, bool held, bool desktop, Vector2 mouseDelta)
        {
            if (m_History == null && SketchMemoryScript.m_Instance != null)
            {
                m_History = SketchMemoryScript.m_Instance;
                m_History.CommandUndo += OnHistoryChanged;
                m_History.CommandRedo += OnHistoryChanged;
            }
            // The stick can return to neutral between drags or while pointing at empty space.
            if (!desktop && m_StickLatched)
            {
                var stick = ReadStick();
                if (stick.sqrMagnitude < 0.09f) m_StickLatched = false;
                if (stick.sqrMagnitude < 0.36f || Mathf.Abs(stick.x) > Mathf.Abs(stick.y) ||
                    stick.y * m_ScaleRepeat <= 0) m_ScaleRepeat = 0;
            }
            if (down || held) m_PendingRemoval = default;
            m_HoverGroup.Clear();
            TrimWireMeshes();
            if (Mode == EditMode.Paint || Mode == EditMode.Eyedropper || Mode == EditMode.Erase)
            {
                UpdateSurfaceAction(ray, down, held, desktop);
                return;
            }
            if (Mode == EditMode.Boolean)
            {
                UpdateBoolean(ray, rotation, down, held, desktop);
                return;
            }
            if (MeshMode)
            {
                UpdateMeshMove(ray, rotation, down, held, desktop, mouseDelta, MoveSnapPressure(desktop));
                return;
            }
            if (Mode == EditMode.SubdivideFace)
            {
                UpdateSubdivision(ray, rotation, down, held, desktop, mouseDelta);
                return;
            }
            if (Mode != EditMode.PlaceShape)
            {
                UpdateElements(ray, rotation, down, held, desktop, mouseDelta);
                return;
            }

            var canvas = App.Scene.ActiveCanvas;
            if (m_PlacementCanvas != null && m_PlacementCanvas != canvas)
            {
                CancelGesture();
                return;
            }
            if (!desktop && m_PlacementCanvas != null && !held)
            {
                // Trigger release may move the brush or drop the snap modifier.
                FinishPlacement(desktop);
                return;
            }
            var frame = ShapeFrame(ray, desktop ? canvas.transform.rotation : rotation, down, held, desktop,
                ray.GetPoint(0.6f * App.METERS_TO_UNITS));
            BeginOutline(0, false);
            bool blocked = !desktop && ModelWidget.LayerBlocksModel(canvas)?.ShapePlacementIssue(canvas) != null;
            if (blocked)
            {
                ClearMoveSnap();
                PreparePreviewLines(0, false);
            }
            else if (!desktop)
            {
                if (!UpdatePlacementSnap(ShapeMesh, null, frame, MoveSnapPressure(false),
                    false, false, out var correction))
                {
                    CancelGesture();
                    EatInput();
                    return;
                }
                frame = correction * frame;
            }
            ShowPlacement(frame, blocked);
            if (down) m_PlacementCanvas = canvas;
            if (m_PlacementCanvas == null) return;
            m_PlacementFrame = frame;
            if (!held) FinishPlacement(desktop);
        }

        private void FinishPlacement(bool desktop)
        {
            if (SnapReferenceValid())
            {
                var placed = ModelWidget.PlaceBlocksShape(ShapeMesh, m_PlacementFrame);
                if (placed != null && !desktop)
                    InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
            }
            CancelGesture();
        }

        internal static bool CanTarget(ModelWidget widget, CanvasScript canvas, bool sample = false) =>
            widget != null && widget.Showing && widget.gameObject.activeInHierarchy && (sample || !widget.Pinned) &&
            string.IsNullOrEmpty(widget.Subtree) && widget.Canvas == canvas;

        private void UpdateSubdivision(Ray ray, Quaternion rotation, bool down, bool held, bool desktop, Vector2 mouseDelta)
        {
            foreach (var line in m_PreviewLines) line.enabled = false;
            if (Dragging && !IsCurrentTarget()) { CancelGesture(); return; }
            if (Dragging && !held)
            {
                CommitSubdivision(desktop);
                CancelGesture();
                return;
            }
            // A missed sample removes the preview and must also disarm the previous cut.
            var previousKey = m_SnappedCutKey;
            var previousCuts = previousKey.HasValue && m_CutPreview.Count == 1 ? m_CutPreview[0].cuts : null;
            m_SnappedCutKey = null;
            m_CutPreview.Clear();
            void SetCutValidity(bool valid)
            {
                if (!desktop && Dragging && !valid && (down || m_CutValid)) SignalRejectedEdit();
                m_CutValid = valid;
            }

            void ShowMissingCut()
            {
                if (!desktop)
                {
                    ShowPoint(ray.origin);
                    m_Material.color = Dragging ? Color.red : Color.cyan;
                }
                else if (m_Outline != null) m_Outline.enabled = false;
                SetCutValidity(false);
            }

            FaceHit hit;
            if (Dragging && (desktop || m_CutMode == CutMode.Plane))
            {
                // The press fixes the point on the face; mouse movement sets the cut angle.
                hit = m_Target;
                m_CutMouseDrag += mouseDelta;
            }
            else if (!FindTarget(ray, desktop, false, out hit, index: m_SnapGeometry) ||
                (Dragging && (hit.Widget != m_Target.Widget || hit.Mesh != m_Target.Mesh || hit.Face != m_Target.Face)))
            {
                if (!Dragging) DrawNearbyTopology(ray, desktop, default);
                ShowMissingCut();
                return;
            }

            // Lock the face on press even when the initial direction runs along
            // an edge. A later sample can still produce a valid cut on this face.
            if (down) m_Target = hit;
            DrawNearbyTopology(ray, desktop, hit);
            Vector3 direction = rotation * Vector3.right;
            if (desktop)
            {
                var camera = App.VrSdk.GetVrCamera().transform;
                direction = m_CutMouseDrag.sqrMagnitude < 4 ? camera.right :
                    camera.right * m_CutMouseDrag.x + camera.up * m_CutMouseDrag.y;
            }
            var inverse = hit.LocalToWorld.inverse;
            var batches = m_CutPreview;
            bool snapped = false;
            bool reuseCut = false;
            bool allowNoncoplanar = Config.AllowNoncoplanarFaces;
            if (m_CutMode == CutMode.Plane)
            {
                Vector3 point = desktop ? hit.Point : ray.origin;
                Vector3 normal = desktop ? Vector3.Cross(direction, ray.direction) : rotation * Vector3.up;
                if (SnapHeld(desktop))
                {
                    // Snap once in document space. Rotated group members share the same world plane.
                    var model = hit.NativeModelToWorld;
                    var local = model.transpose.MultiplyVector(normal);
                    int axis = BlocksSnapPose.PlaneAxis(local, m_PlaneAxis);
                    if (Dragging && !desktop) m_PlaneAxis = axis;
                    var aligned = Vector3.zero;
                    aligned[axis] = 1;
                    normal = model.inverse.transpose.MultiplyVector(aligned).normalized;
                }
                else m_PlaneAxis = -1;
                foreach (var part in HoverGroup(hit))
                {
                    var frame = part.NativeMeshToWorld;
                    var plane = new Plane(frame.transpose.MultiplyVector(normal).normalized,
                        frame.inverse.MultiplyPoint3x4(point));
                    if (!BlocksSnapGeometry.Intersects(plane, part.Mesh.localBounds)) continue;
                    var candidates = part.Mesh.faceCount <= DirectPickFaceLimit ? null :
                        BlocksSnapGeometry.Get(m_SnapGeometry, part.Mesh).PlaneFaces(plane);
                    var cuts = MeshSubdivision.Plane(part.Mesh, plane, candidates);
                    if (cuts.Count > 0) batches.Add((part, cuts, allowNoncoplanar));
                }
            }
            else
            {
                if (!FaceSubdivision.TryFindCut(hit.Mesh, hit.Face,
                    inverse.MultiplyPoint3x4(hit.Point) / App.METERS_TO_UNITS, inverse.MultiplyVector(direction),
                    out var first, out var second))
                {
                    ShowMissingCut();
                    return;
                }
                bool snap = SnapHeld(desktop);
                snapped = snap && (m_CutMode == CutMode.Loop ||
                    FaceSubdivision.TrySnapCut(hit.Mesh, hit.Face, ref first, ref second));
                // The gesture locks the mesh revision and face. While snapped,
                // the endpoint IDs determine the corners or exact edge midpoints.
                if (Dragging && snapped)
                {
                    m_SnappedCutKey = (m_CutMode, first.Edge, second.Edge, allowNoncoplanar);
                    reuseCut = previousCuts != null && previousKey == m_SnappedCutKey;
                }
                var cuts = reuseCut ? previousCuts :
                    m_CutMode == CutMode.Loop ? MeshSubdivision.Loop(hit.Mesh, hit.Face, first, second, snap) :
                    new List<MeshSubdivision.Cut> { new(hit.Face.id, first, second) };
                if (cuts.Count > 0) batches.Add((hit, cuts, allowNoncoplanar));
            }
            if (batches.Count == 0)
            {
                ShowMissingCut();
                return;
            }
            BeginOutline(0, false);
            bool valid = true;
            if (reuseCut) valid = m_CutValid;
            else if (held || down)
            {
                m_CutBuffers ??= new MeshSubdivision.PreviewBuffers();
                foreach (var batch in batches)
                {
                    if (MeshSubdivision.CanApply(batch.part.Mesh, batch.cuts, batch.allowNoncoplanar, m_CutBuffers)) continue;
                    valid = false;
                    break;
                }
            }
            m_Material.color = valid || !held ? Color.cyan : Color.red;
            bool gpu = (m_PreviewBatch ??= new PreviewBatch()).Begin();
            // Mark just the grabbed chord of a snapped loop, so a long cut
            // stays legible. A rejected snap falls back to an unmarked free cut.
            bool mark = snapped && valid && !desktop;
            PreparePreviewLines(gpu ? 0 : batches.Sum(batch => batch.cuts.Count) + (mark ? 2 : 0), false);
            int index = 0;
            foreach (var (part, cuts, _) in batches)
            {
                var frame = part.NativeMeshToWorld;
                foreach (var cut in cuts)
                {
                    var start = frame.MultiplyPoint3x4(cut.A.Position);
                    var end = frame.MultiplyPoint3x4(cut.B.Position);
                    if (mark)
                    {
                        if (gpu)
                        {
                            m_PreviewBatch.AddDot(start);
                            m_PreviewBatch.AddDot(end);
                        }
                        else
                        {
                            DrawPoint(m_PreviewLines[index++], start);
                            DrawPoint(m_PreviewLines[index++], end);
                        }
                        mark = false;
                    }
                    if (gpu)
                    {
                        m_PreviewBatch.AddSegment(start, end);
                        continue;
                    }
                    var line = m_PreviewLines[index++];
                    line.positionCount = 2;
                    line.SetPosition(0, start);
                    line.SetPosition(1, end);
                }
            }
            if (gpu) m_PreviewBatch.Flush(gameObject.layer, !valid && held);
            SetCutValidity(valid);
            if (!Dragging) m_CutPreview.Clear();
        }

        private static void SignalRejectedEdit()
        {
            // Throttle rapid crossings at the edge of a valid pose.
            if (InputManager.m_Instance != null && InputManager.Brush.IsTrackedObjectValid)
                InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.12f, 0.3f);
        }

        private void CommitSubdivision(bool desktop)
        {
            if (m_CutPreview.Count == 0) return;
            bool applied = m_CutValid && m_Target.Widget.EditBlocksMeshes(doc =>
            {
                // All parts must still belong to this revision. Keep the operation atomic.
                var result = new List<MMesh>(doc.meshes);
                foreach (var (part, cuts, allowNoncoplanar) in m_CutPreview)
                {
                    if (!part.Matches(doc)) return null;
                    var revision = MeshSubdivision.Apply(part.Mesh, cuts, allowNoncoplanar);
                    if (revision == null) return null;
                    result[part.DocumentIndex] = revision;
                }
                return result;
            });
            if (!desktop && !applied)
            {
                // An invalid preview already pulsed when it turned red.
                if (m_CutValid) SignalRejectedEdit();
                OutputWindowScript.m_Instance?.CreateInfoCardAtController(InputManager.ControllerName.Brush,
                    "Couldn’t apply this cut. Try moving or rotating the cut.");
            }
        }

        private bool IsCurrentTarget() => Current(m_Target);

        // Reject unrelated widgets before touching their renderers. Defer
        // procedural topology and transform work until a part passes the bounds check.
        private static IEnumerable<TargetPart> TargetParts(bool sample = false, bool snapReferences = false)
        {
            var manager = WidgetManager.m_Instance;
            var candidates = manager.ModelWidgets;
            // Recipes are read-only snap references until the user converts them.
            if (snapReferences) candidates = candidates.Concat(manager.EditableModelWidgets);
            foreach (var widget in candidates)
            {
                if (!CanTarget(widget, App.Scene.ActiveCanvas, sample)) continue;
                var document = widget.EditableBlocksDocument ?? widget.Model?.BlocksSource;
                if (widget is EditableModelWidget ? !snapReferences : document == null) continue;
                foreach (var filter in widget.GetMeshes())
                {
                    if (filter == null || !filter.gameObject.activeInHierarchy ||
                        !filter.TryGetComponent(out Renderer renderer)) continue;
                    yield return new TargetPart(widget, document, filter, renderer.bounds);
                }
            }
        }

        private readonly struct TargetPart
        {
            private readonly ModelWidget m_Widget;
            private readonly PeltzerFile m_Document;
            private readonly MeshFilter m_Filter;
            internal readonly Bounds Bounds;

            internal TargetPart(ModelWidget widget, PeltzerFile document, MeshFilter filter, Bounds bounds)
            {
                m_Widget = widget;
                m_Document = document;
                m_Filter = filter;
                Bounds = bounds;
            }

            internal bool Resolve(out FaceHit target, out PeltzerFile document)
            {
                target = default;
                var shape = m_Widget as EditableModelWidget;
                document = shape != null ? shape.GetBlocksTopology() : m_Document;
                if (document == null) return false;
                int slot = 0;
                if (shape == null)
                {
                    if (!m_Filter.TryGetComponent(out BlocksMeshPart part)) return false;
                    slot = part.DocumentIndex;
                }
                if ((uint)slot >= document.meshes.Count || document.meshes[slot].faceCount == 0) return false;
                target.Widget = m_Widget;
                target.DocumentIndex = slot;
                target.Mesh = document.meshes[slot];
                target.Part = m_Filter.transform;
                target.LocalToWorld = target.CurrentFrame;
                return true;
            }
        }

        private static Bounds TipRegion(Vector3 center, Matrix4x4 inverse, float radius)
        {
            // A sphere becomes an ellipsoid under a non-uniform inverse transform.
            // Its axis extents are the lengths of the three linear rows.
            var extents = new Vector3(((Vector3)inverse.GetRow(0)).magnitude,
                ((Vector3)inverse.GetRow(1)).magnitude, ((Vector3)inverse.GetRow(2)).magnitude);
            return new Bounds(center, 2 * radius * extents);
        }

        private const int DirectPickFaceLimit = 64;

        // Null means scan directly. Building the index only pays for repeated,
        // localized controller queries on larger meshes.
        private static List<Face> NearbyFaces(Dictionary<MMesh, BlocksSnapGeometry> index,
            MMesh mesh, Vector3 center, Matrix4x4 inverse, float radius)
        {
            if (index == null || mesh.faceCount <= DirectPickFaceLimit) return null;
            var region = TipRegion(center, inverse, radius);
            region.Expand(2 * MeshMath.MaxCoplanarDistance);
            if (region.Contains(mesh.localBounds.min) && region.Contains(mesh.localBounds.max)) return null;
            return BlocksSnapGeometry.Get(index, mesh).NearbyFaces(region);
        }

        internal static bool FindTarget(Ray ray, bool desktop, bool reshape, out FaceHit hit,
            float toolRadius = -1, bool sample = false,
            Dictionary<MMesh, BlocksSnapGeometry> index = null, bool reuseIndexOnly = false)
        {
            hit = default;
            float closest = float.PositiveInfinity;
            float reach = toolRadius >= 0 ? toolRadius : TipRadius + FaceDepth;
            if (reshape) reach = Mathf.Max(reach, PickRadius);
            foreach (var part in TargetParts(sample))
            {
                if (desktop ? !part.Bounds.IntersectRay(ray) : part.Bounds.SqrDistance(ray.origin) > reach * reach)
                    continue;
                if (!part.Resolve(out var target, out _)) continue;
                var mesh = target.Mesh;
                var frame = target.LocalToWorld;
                float scale = frame.MultiplyVector(Vector3.right).magnitude;
                if (scale < Mathf.Epsilon) continue;
                var inverse = frame.inverse;
                var localRay = new Ray(inverse.MultiplyPoint3x4(ray.origin) / App.METERS_TO_UNITS,
                    inverse.MultiplyVector(ray.direction));
                var warped = BlocksSnapGeometry.WarpedFaces(mesh);
                var nearby = desktop || (reuseIndexOnly && index?.ContainsKey(mesh) != true)
                    ? null : NearbyFaces(index, mesh, localRay.origin, inverse, reach / App.METERS_TO_UNITS);
                // Keep the direct path's value-type enumerator for small parts.
                var all = mesh.GetFaces().GetEnumerator();
                int next = 0;
                while (nearby == null ? all.MoveNext() : next < nearby.Count)
                {
                    var polygon = nearby == null ? all.Current : nearby[next++];
                    if (polygon.vertexIds.Count < 3) continue;
                    var candidate = target;
                    candidate.Face = polygon;
                    // Keep picking and editing on native edges, never the render diagonals.
                    if (!desktop && reshape) PickBoundary(candidate, ray.origin, ref hit, ref closest);
                    if (!desktop && hit.Kind != Element.Face) continue;
                    Face[] surfaces = null;
                    if (warped.Count != 0) warped.TryGetValue(polygon.id, out surfaces);
                    for (int i = 0; i < (surfaces?.Length ?? 1); ++i)
                    {
                        var face = surfaces == null ? polygon : surfaces[i];
                        if (face.normal == Vector3.zero) continue;
                        var normal = face.normal;
                        var first = mesh.VertexPositionInMeshCoords(face.vertexIds[0]);
                        if (!desktop)
                        {
                            float depth = Vector3.Dot(localRay.origin - first, normal);
                            float worldDepth = depth * App.METERS_TO_UNITS * scale;
                            float frontReach = toolRadius >= 0 ? toolRadius : reshape ? TipRadius : TipRadius + FaceDepth;
                            float backReach = toolRadius >= 0 ? toolRadius : FaceDepth;
                            if (worldDepth < -backReach || worldDepth > frontReach ||
                                Mathf.Abs(worldDepth) >= closest) continue;
                            var projection = localRay.origin - depth * normal;
                            if (!FaceSubdivision.ContainsPoint(mesh, face, projection))
                            {
                                if (toolRadius < 0) continue;
                                projection = ClosestBoundaryPoint(mesh, face, projection);
                            }
                            candidate.Point = frame.MultiplyPoint3x4(projection * App.METERS_TO_UNITS);
                            float distanceToFace = Vector3.Distance(candidate.Point, ray.origin);
                            if (distanceToFace >= closest || (toolRadius >= 0 && distanceToFace > toolRadius)) continue;
                            hit = candidate;
                            closest = distanceToFace;
                            continue;
                        }
                        float facing = Vector3.Dot(normal, localRay.direction);
                        if (facing >= -0.000001f) continue;
                        float along = Vector3.Dot(normal, first - localRay.origin) / facing;
                        if (along < 0) continue;
                        var point = localRay.GetPoint(along);
                        var worldPoint = frame.MultiplyPoint3x4(point * App.METERS_TO_UNITS);
                        float distance = Vector3.Dot(worldPoint - ray.origin, ray.direction);
                        if (distance >= closest || !FaceSubdivision.ContainsPoint(mesh, face, point)) continue;
                        closest = distance;
                        candidate.Point = worldPoint;
                        hit = candidate;
                    }
                }
            }
            if (desktop && reshape && hit.Face != null)
            {
                closest = float.PositiveInfinity;
                PickBoundary(hit, hit.Point, ref hit, ref closest);
            }
            return hit.Face != null;
        }

        private static Vector3 ClosestOnEdge(Vector3 start, Vector3 end, Vector3 point)
        {
            var edge = end - start;
            float lengthSquared = edge.sqrMagnitude;
            return lengthSquared == 0 ? start :
                start + edge * Mathf.Clamp01(Vector3.Dot(point - start, edge) / lengthSquared);
        }

        private static Vector3 ClosestBoundaryPoint(MMesh mesh, Face face, Vector3 point)
        {
            var ids = face.vertexIds;
            var start = mesh.VertexPositionInMeshCoords(ids[ids.Count - 1]);
            var closest = start;
            float best = float.PositiveInfinity;
            foreach (int id in ids)
            {
                var end = mesh.VertexPositionInMeshCoords(id);
                var next = ClosestOnEdge(start, end, point);
                float distance = (point - next).sqrMagnitude;
                if (distance < best) { closest = next; best = distance; }
                start = end;
            }
            return closest;
        }

        private void BeginOutline(int count, bool closed)
        {
            if (m_Outline == null)
            {
                m_Outline = gameObject.AddComponent<LineRenderer>();
                m_Material = new Material(Shader.Find("Unlit/Color")) { color = Color.cyan };
                m_Outline.sharedMaterial = m_Material;
                m_Outline.useWorldSpace = true;
                m_Outline.widthMultiplier = 0.002f * App.METERS_TO_UNITS;
            }
            m_Outline.enabled = true;
            m_Outline.loop = closed;
            m_Outline.positionCount = count;
        }

        private static Vector3 BoxCorner(Vector3 min, Vector3 max, int i) =>
            new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z);

        private void ShowPlacement(Matrix4x4 frame, bool blocked)
        {
            if (m_ShapePreviewMesh == null)
            {
                m_ShapePreviewMesh = new Mesh { name = "Blocks placement preview" };
                BlocksModelImporter.FillMesh(m_ShapePreviewMesh, ShapeMesh, new Dictionary<int, int>());
            }
            if (m_ShapePreviewMaterial == null)
                m_ShapePreviewMaterial = new Material(Resources.Load<Shader>("Shaders/BlocksTargetTint"));
            m_Material.color = blocked ? Color.red : Color.cyan;
            var material = m_ShapePreviewMaterial;
            var choice = App.BrushColor.BlocksMaterial;
            if (!blocked && choice != BlocksMaterialChoice.Color)
            {
                material = BlocksModelImporter.SlotMaterial((int)choice);
            }
            else
            {
                Color tint = blocked ? Color.red : App.BrushColor.CurrentColor;
                tint.a = 0.6f;
                material.SetColor("_Tint", tint);
            }
            // FillMesh emits Open Brush units. The topology wire uses native metres.
            Graphics.DrawMesh(m_ShapePreviewMesh, frame * Matrix4x4.Scale(Vector3.one / App.METERS_TO_UNITS),
                material, gameObject.layer, null, 0, null, UnityEngine.Rendering.ShadowCastingMode.Off, false);
            DrawWire(ShapeMesh, frame);
        }
    }
}
