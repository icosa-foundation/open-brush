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

namespace TiltBrush
{
    public partial class BlocksTool : BaseTool
    {
        public enum EditMode { PlaceShape, Extrude, Reshape, SubdivideFace, Move, Boolean, Paint, Eyedropper, Erase }
        internal enum Element { Face, Edge, Vertex }
        private enum CutMode { Face, Loop, Plane }
        private CutMode m_CutMode;
        public EditMode Mode { get; private set; } = EditMode.PlaceShape;
        internal event Action ModeChanged;
        private const string ModeIcons = "Icons/BlocksModes/";
        private string m_ModeIconPath;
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
            // The icon represents the active state. Resolve assets only on a change,
            // including when pivot editing ends without another button press.
            string path = Mode switch
            {
                EditMode.Boolean => BooleanIcon,
                EditMode.Erase => m_DeletePart ? ModeIcons + "DeletePart" : ModeIcons + "DeleteMesh",
                EditMode.Paint => m_PaintWhole ? ModeIcons + "PaintMesh" : ModeIcons + "PaintFace",
                EditMode.Move when m_MovePivot => ModeIcons + "Pivot",
                EditMode.Move => m_Clone ? ModeIcons + "Clone" : ModeIcons + "Move",
                EditMode.SubdivideFace => m_CutMode switch
                {
                    CutMode.Face => "Icons/BlocksSubdivide",
                    CutMode.Loop => ModeIcons + "CutLoop",
                    CutMode.Plane => ModeIcons + "CutPlane",
                    _ => null
                },
                EditMode.Extrude or EditMode.Reshape => m_SelectCoplanar
                    ? ModeIcons + "Connected" : ModeIcons + "Single",
                _ => null
            };
            if (path == null) return;
            if (path != m_ModeIconPath)
            {
                m_ModeIcon = Resources.Load<Texture2D>(path);
                m_ModeIconPath = path;
            }
            if (m_ModeIcon != null) geometry.ShowModeButton(m_ModeIcon);
        }

        private bool MeshMode => Mode == EditMode.Move;

        private bool ElementMode => Mode == EditMode.Reshape || Mode == EditMode.Extrude;

        internal void SelectMode(EditMode mode)
        {
            if (Mode == mode) return;
            bool keepFaces = ElementMode && (mode == EditMode.Reshape || mode == EditMode.Extrude);
            SuspendGesture(keepFaces);
            if (keepFaces) m_Selection.RemoveAll(hit => hit.Kind != Element.Face);
            ReleaseGeometryCaches();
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
            internal int Pointer;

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

        private Vector2 m_CutMouseDrag;
        private readonly List<int> m_PlaneAxes = new();
        private readonly List<(Vector3 Start, Vector3 End)> m_CutMarkers = new();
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
            Dragging || m_InsertionCanvas != null || m_Sweeping || m_StepTargets != null || m_SurfaceStroke != null;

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
            foreach (var batch in m_BooleanBatches) batch.Preview.Dispose();
            if (m_TrailMesh != null) Destroy(m_TrailMesh);
            m_MeshHandleDisplay?.Dispose();
            ClearSurfacePreview();
            ReleaseGeometryCaches();
            if (m_SnapPreviewMaterial != null) Destroy(m_SnapPreviewMaterial);
            if (m_BooleanTargetMaterial != null) Destroy(m_BooleanTargetMaterial);
            if (m_ShapePreviewMesh != null) Destroy(m_ShapePreviewMesh);
            if (m_ShapePreviewMaterial != null) Destroy(m_ShapePreviewMaterial);
            if (m_FinishPreview != null) Destroy(m_FinishPreview);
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
            m_ElementSnapBatch?.Dispose();
            m_ElementSnapBatch = null;
            m_RegionMesh = null;
            m_RegionSeed = null;
            m_RegionFaces.Clear();
            m_RejectedPreview.Dispose();
            m_SurfaceTarget.Dispose();
            m_SurfaceBuffers = null;
            foreach (var batch in m_SurfaceBatches) batch.Preview.Dispose();
            m_SurfaceBatches.Clear();
            m_SurfaceBatchCount = 0;
            m_BooleanBudget.Clear();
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
            ClearSurfaceBatches();
            ClearBooleanPreview();
            ClearSurfacePreview();
            InvalidateElementSelection();
            ClearMovePreview();
            if (m_Material != null) m_Material.color = Color.cyan;
            m_MeshHandles.End();
            m_HoverGroup.Clear();
            m_DriverParts.Clear();
            m_RemovalHits.Clear();
            m_MeshFrames.Clear();
            m_MovePivot = false;
            if (!keepSelection)
            {
                m_MeshPivotLocal = null;
                m_Selection.Clear();
            }
            ClearMoveSnap();
            m_Target = default;
            m_InsertionCanvas = null;
            m_CutMouseDrag = Vector2.zero;
            m_PlaneAxes.Clear();
            m_SpatialHits.Clear();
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
                    ClearSurfaceBatches();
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
            if (down || held) m_RemovalHits.Clear();
            m_HoverGroup.Clear();
            TrimWireMeshes();
            if (Mode == EditMode.Paint || Mode == EditMode.Eyedropper || Mode == EditMode.Erase)
            {
                UpdateSurfaceAction(ray, down, held, desktop);
                return;
            }
            if (Mode == EditMode.Boolean || Mode == EditMode.PlaceShape)
            {
                UpdateShape(ray, rotation, down, held, desktop);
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
            UpdateElements(ray, rotation, down, held, desktop, mouseDelta);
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

            // Lock each pointer to its own starting face. A primary miss does
            // not prevent a reflected pointer from beginning or continuing a cut.
            bool continuing = Dragging;
            if (continuing && !AllCurrent(m_SpatialHits))
            {
                CancelGesture();
                return;
            }
            if (!continuing)
            {
                CollectSymmetry(desktop);
                if (!FindElementTargets(ray, desktop, out var firstHit))
                {
                    DrawNearbyTopology(ray, desktop, default);
                    ShowMissingCut();
                    return;
                }
                m_PlaneAxes.Clear();
                foreach (var unused in m_SpatialHits) m_PlaneAxes.Add(-1);
                if (down) m_Target = firstHit;
            }
            else if (desktop) m_CutMouseDrag += mouseDelta;

            var direction = rotation * Vector3.right;
            if (desktop)
            {
                var camera = App.VrSdk.GetVrCamera().transform;
                direction = m_CutMouseDrag.sqrMagnitude < 4 ? camera.right :
                    camera.right * m_CutMouseDrag.x + camera.up * m_CutMouseDrag.y;
            }

            bool snap = SnapHeld(desktop);
            bool reuseCut = false;
            bool allowNoncoplanar = Config.AllowNoncoplanarFaces;
            var batches = m_CutPreview;
            m_CutMarkers.Clear();

            // Always give the polygon splitter all chords on a mesh at once.
            // A later pointer must never overwrite an earlier pointer's revision.
            void AddCuts(FaceHit part, List<MeshSubdivision.Cut> cuts)
            {
                if (cuts.Count == 0) return;
                if (m_SpatialHits.Count > 1)
                {
                    foreach (var batch in batches)
                    {
                        if (!SamePartRevision(batch.part, part)) continue;
                        batch.cuts.AddRange(cuts);
                        return;
                    }
                }
                batches.Add((part, cuts, allowNoncoplanar));
            }

            bool drewTopology = false;
            for (int i = 0; i < m_SpatialHits.Count; ++i)
            {
                var seed = m_SpatialHits[i];
                var matrix = m_SymmetryMatrices[seed.Pointer];
                var copy = new Ray(matrix.MultiplyPoint3x4(ray.origin), matrix.MultiplyVector(ray.direction));
                var hit = seed;
                if (continuing && !desktop && m_CutMode != CutMode.Plane &&
                    (!FindTarget(copy, false, false, out hit, index: m_SnapGeometry) ||
                     !SameElement(seed, hit))) continue;

                if (!drewTopology)
                {
                    DrawNearbyTopology(copy, desktop, hit);
                    drewTopology = true;
                }
                if (m_CutMode == CutMode.Plane)
                {
                    var point = desktop ? hit.Point : copy.origin;
                    var normal = desktop ? Vector3.Cross(direction, ray.direction)
                        : matrix.MultiplyVector(rotation * Vector3.up);
                    if (snap)
                    {
                        // Use one snapped world plane across this pointer's group.
                        var model = hit.NativeModelToWorld;
                        int axis = BlocksSnapPose.PlaneAxis(model.transpose.MultiplyVector(normal), m_PlaneAxes[i]);
                        if (Dragging && !desktop) m_PlaneAxes[i] = axis;
                        var aligned = Vector3.zero;
                        aligned[axis] = 1;
                        normal = model.inverse.transpose.MultiplyVector(aligned).normalized;
                    }
                    else m_PlaneAxes[i] = -1;
                    foreach (var part in HoverGroup(hit))
                    {
                        var frame = part.NativeMeshToWorld;
                        var plane = new Plane(frame.transpose.MultiplyVector(normal).normalized,
                            frame.inverse.MultiplyPoint3x4(point));
                        if (!BlocksSnapGeometry.Intersects(plane, part.Mesh.localBounds)) continue;
                        var candidates = part.Mesh.faceCount <= DirectPickFaceLimit ? null :
                            BlocksSnapGeometry.Get(m_SnapGeometry, part.Mesh).PlaneFaces(plane);
                        AddCuts(part, MeshSubdivision.Plane(part.Mesh, plane, candidates));
                    }
                    continue;
                }

                var inverse = hit.LocalToWorld.inverse;
                if (!FaceSubdivision.TryFindCut(hit.Mesh, hit.Face,
                    inverse.MultiplyPoint3x4(hit.Point) / App.METERS_TO_UNITS,
                    inverse.MultiplyVector(matrix.MultiplyVector(direction)), out var first, out var second)) continue;
                bool snapped = snap && (m_CutMode == CutMode.Loop ||
                    FaceSubdivision.TrySnapCut(hit.Mesh, hit.Face, ref first, ref second));
                // A single locked and snapped chord is fully identified by its
                // endpoints. A multi-pointer batch also depends on the other hits.
                if (Dragging && snapped && m_SpatialHits.Count == 1)
                {
                    m_SnappedCutKey = (m_CutMode, first.Edge, second.Edge, allowNoncoplanar);
                    reuseCut = previousCuts != null && previousKey == m_SnappedCutKey;
                }
                var cuts = reuseCut ? previousCuts :
                    m_CutMode == CutMode.Loop ? MeshSubdivision.Loop(hit.Mesh, hit.Face, first, second, snap) :
                    new List<MeshSubdivision.Cut> { new(hit.Face.id, first, second) };
                if (snapped && !desktop && cuts.Count > 0)
                {
                    var frame = hit.NativeMeshToWorld;
                    m_CutMarkers.Add((frame.MultiplyPoint3x4(cuts[0].A.Position),
                        frame.MultiplyPoint3x4(cuts[0].B.Position)));
                }
                AddCuts(hit, cuts);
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
            // Mark only each pointer's grabbed chord, not the entire loop.
            int markerCount = valid ? m_CutMarkers.Count : 0;
            PreparePreviewLines(gpu ? 0 : batches.Sum(batch => batch.cuts.Count) + 2 * markerCount, false);
            int index = 0;
            for (int i = 0; i < markerCount; ++i)
            {
                var (start, end) = m_CutMarkers[i];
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
            }
            foreach (var (part, cuts, _) in batches)
            {
                var frame = part.NativeMeshToWorld;
                foreach (var cut in cuts)
                {
                    var start = frame.MultiplyPoint3x4(cut.A.Position);
                    var end = frame.MultiplyPoint3x4(cut.B.Position);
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
            bool applied = false;
            if (m_CutValid)
            {
                var targets = new List<FaceHit>(m_CutPreview.Count);
                var revisions = new List<MMesh>(m_CutPreview.Count);
                foreach (var (part, cuts, allowNoncoplanar) in m_CutPreview)
                {
                    if (!Current(part)) break;
                    var revision = MeshSubdivision.Apply(part.Mesh, cuts, allowNoncoplanar);
                    if (revision == null) break;
                    targets.Add(part);
                    revisions.Add(revision);
                }
                if (targets.Count == m_CutPreview.Count) applied = ApplyElementRevisions(targets, revisions);
            }
            if (!desktop && !applied)
            {
                // An invalid preview already pulsed when it turned red.
                if (m_CutValid) SignalRejectedEdit();
                OutputWindowScript.m_Instance?.CreateInfoCardAtController(InputManager.ControllerName.Brush,
                    "Couldn’t apply this cut. Try moving or rotating the cut.");
            }
        }

        private bool IsCurrentTarget() => Current(m_Target);

        // Editing a native import can append its parts to the layer model.
        // Commit that model's own hits first while its captured revision is
        // still current. Pointer priority within each model stays unchanged.
        private static void PrioritizeLayerModel<T>(List<T> batches, int count, Func<T, ModelWidget> widget)
        {
            if (count < 2) return;
            var owner = ModelWidget.LayerBlocksModel(App.Scene.ActiveCanvas);
            for (int i = 1; i < count; ++i)
            {
                if (widget(batches[i]) != owner) continue;
                (batches[0], batches[i]) = (batches[i], batches[0]);
                break;
            }
        }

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

        private void ShowPlacement(Matrix4x4 frame, Color paint, bool blocked)
        {
            DrawPlacementSurface(frame, paint, blocked);
            DrawWire(ShapeMesh, frame);
        }

        private void DrawPlacementSurface(Matrix4x4 frame, Color paint, bool blocked)
        {
            var choice = BlocksPalette.Active.Choice;
            bool shell = !blocked && choice == BlocksMaterialChoice.Color &&
                BlocksModelImporter.NeedsShell(BlocksPalette.Active.Selected.finish);
            if (m_ShapePreviewMesh == null || m_ShapePreviewHasShell != shell)
            {
                if (m_ShapePreviewMesh != null) Destroy(m_ShapePreviewMesh);
                m_ShapePreviewHasShell = shell;
                m_ShapePreviewMesh = new Mesh { name = "Blocks placement preview" };
                BlocksModelImporter.FillMesh(m_ShapePreviewMesh, ShapeMesh, new Dictionary<int, PeltzerMaterial>(),
                    preview: true, translucentPlacement: shell);
            }
            if (m_Profile != null)
                m_ProfileSurface.Update(m_ShapePreviewMesh, m_Profile, m_ProfileExpansion, App.METERS_TO_UNITS);
            if (m_ShapePreviewMaterial == null)
                m_ShapePreviewMaterial = new Material(Resources.Load<Shader>("Shaders/BlocksTargetTint"));
            m_Material.color = blocked ? Color.red : Color.cyan;
            var material = m_ShapePreviewMaterial;
            // DrawMesh queues all copies with the same material. Capture each
            // pointer's colour at submission time, including custom finishes.
            m_PlacementTint ??= new MaterialPropertyBlock();
            m_PlacementTint.Clear();
            if (!blocked && choice != BlocksMaterialChoice.Color)
            {
                material = BlocksModelImporter.SlotMaterial((int)choice);
            }
            else if (!blocked && BlocksPalette.Active.Selected.finish is { } finish)
            {
                if (m_FinishPreview == null || m_FinishPreviewRevision != BlocksPalette.Active.Revision)
                {
                    var settings = BlocksModelImporter.Settings(finish);
                    var color = BlocksPalette.Active.CurrentColor;
                    if (m_FinishPreview == null)
                        m_FinishPreview = MeshEditing.EditableModelMaterialRenderer.Create(settings, color);
                    else MeshEditing.EditableModelMaterialRenderer.Apply(m_FinishPreview, settings, color);
                    m_FinishPreviewRevision = BlocksPalette.Active.Revision;
                }
                material = m_FinishPreview;
                paint.a = finish.Transparent ? finish.Opacity : 1;
                m_PlacementTint.SetColor("_Color", paint);
                m_PlacementTint.SetColor("_BaseColor", paint);
                m_PlacementTint.SetColor("_BaseColorFactor", paint);
            }
            else
            {
                Color tint = blocked ? Color.red : paint;
                tint.a = 0.6f;
                m_PlacementTint.SetColor("_Tint", tint);
            }
            // FillMesh emits Open Brush units. The topology wire uses native metres.
            Graphics.DrawMesh(m_ShapePreviewMesh, frame * Matrix4x4.Scale(Vector3.one / App.METERS_TO_UNITS),
                material, gameObject.layer, null, 0, m_PlacementTint, UnityEngine.Rendering.ShadowCastingMode.Off, false);
        }
    }
}
