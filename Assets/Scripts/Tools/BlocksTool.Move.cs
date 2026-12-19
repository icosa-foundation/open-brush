// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using UnityEngine;
using Handle = TiltBrush.TransformHandles.Handle;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private bool m_Clone;
        private bool Cloning => Mode == EditMode.Move && m_Clone;
        private float m_MeshScale = 1;
        private Vector3 m_MirrorSigns = Vector3.one;
        private Matrix4x4 m_MirrorFrame, m_Mirror;
        private readonly Dictionary<MMesh, (Mesh mesh, int frame)> m_Wires = new();
        private readonly List<MMesh> m_ExpiredWires = new();
        private readonly List<(MeshFilter filter, Renderer renderer, Material[] materials, bool wasHidden)> m_MoveSurfaces = new();
        private List<FaceHit> m_StepTargets;
        private bool m_GroupStep;
        private float m_StepReleaseTime;
        private Matrix4x4 m_LastMeshMotion;
        private Quaternion m_LastMeshTurn;

        private void DrawMoveSurfaces(List<FaceHit> targets, Matrix4x4 motion, bool clone)
        {
            if (clone && motion.isIdentity) return;
            if (m_MoveSurfaces.Count == 0)
            {
                foreach (var target in targets)
                {
                    var filter = target.Part.GetComponent<MeshFilter>();
                    var renderer = target.Part.GetComponent<Renderer>();
                    m_MoveSurfaces.Add((filter, renderer, renderer.sharedMaterials, renderer.forceRenderingOff));
                }
            }
            foreach (var part in m_MoveSurfaces)
            {
                if (part.wasHidden || part.filter == null || part.renderer == null) continue;
                part.renderer.forceRenderingOff = !clone;
                var mesh = part.filter.sharedMesh;
                for (int i = 0; i < mesh.subMeshCount && i < part.materials.Length; ++i)
                    Graphics.DrawMesh(mesh, motion * part.filter.transform.localToWorldMatrix,
                        part.materials[i], part.renderer.gameObject.layer, null, i);
            }
        }

        private void RestoreMoveSurfaces()
        {
            foreach (var part in m_MoveSurfaces)
                if (part.renderer != null) part.renderer.forceRenderingOff = part.wasHidden;
            m_MoveSurfaces.Clear();
        }

        private void ClearWireMeshes()
        {
            foreach (var wire in m_Wires.Values) Destroy(wire.mesh);
            m_Wires.Clear();
        }

        private void TrimWireMeshes()
        {
            // A sweep or hover can draw an entire group. Never evict it mid-frame,
            // even when the group itself exceeds the small idle cache.
            int frame = Time.frameCount;
            if (m_Wires.Count <= 32 || frame % 32 != 0) return;
            foreach (var pair in m_Wires)
                if (pair.Value.frame < frame - 1) m_ExpiredWires.Add(pair.Key);
            foreach (var mesh in m_ExpiredWires)
            {
                Destroy(m_Wires[mesh].mesh);
                m_Wires.Remove(mesh);
            }
            m_ExpiredWires.Clear();
        }

        private void DrawWire(MMesh source, Matrix4x4 frame, Material material = null)
        {
            bool profilePreview = m_Profile != null && source == m_ShapeMesh;
            m_Wires.TryGetValue(source, out var cached);
            var wire = cached.mesh;
            if (wire == null)
            {
                var indices = new Dictionary<int, int>();
                var edges = new HashSet<Vector2Int>();
                TopologyOverlay.IndexEdges(source, indices, edges);
                var vertices = new Vector3[indices.Count];
                foreach (var vertex in source.GetVertices()) vertices[indices[vertex.id]] = vertex.loc;
                var lines = new int[edges.Count * 2];
                int index = 0;
                foreach (var edge in edges)
                {
                    lines[index++] = edge.x;
                    lines[index++] = edge.y;
                }
                wire = new Mesh { name = "Blocks wire preview", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                wire.SetVertices(vertices);
                wire.SetIndices(lines, MeshTopology.Lines, 0);
                if (!profilePreview) wire.UploadMeshData(true);
            }
            if (profilePreview) m_ProfileWire.Update(wire, m_Profile, m_ProfileExpansion);
            if (wire != cached.mesh || cached.frame != Time.frameCount)
                m_Wires[source] = (wire, Time.frameCount);
            if (m_Material == null) BeginOutline(0, false);
            Graphics.DrawMesh(wire, frame, material != null ? material : m_Material, gameObject.layer);
        }

        private readonly List<FaceHit> m_HoverGroup = new();

        // Frame-local scratch only. Drags and stick steps own separate target lists.
        private List<FaceHit> HoverGroup(FaceHit hit)
        {
            m_HoverGroup.Clear();
            AppendMeshGroup(hit, m_HoverGroup);
            return m_HoverGroup;
        }

        private static void AppendMeshGroup(FaceHit hit, List<FaceHit> parts)
        {
            parts.Add(hit);
            if (hit.Mesh.groupId == MMesh.GROUP_NONE) return;
            var doc = hit.Widget.EditableBlocksDocument ?? hit.Widget.Model.BlocksSource;
            foreach (var filter in hit.Widget.GetMeshes())
            {
                if (!filter.TryGetComponent(out BlocksMeshPart part)) continue;
                if ((uint)part.DocumentIndex >= doc.meshes.Count) continue;
                var mesh = doc.meshes[part.DocumentIndex];
                if (mesh == hit.Mesh || mesh.groupId != hit.Mesh.groupId || mesh.faceCount == 0) continue;
                var faces = mesh.GetFaces().GetEnumerator();
                if (!faces.MoveNext()) continue;
                parts.Add(new FaceHit
                {
                    DocumentIndex = part.DocumentIndex,
                    Mesh = mesh, Face = faces.Current, Widget = hit.Widget,
                    Part = filter.transform, LocalToWorld = filter.transform.localToWorldMatrix
                });
            }
        }

        private bool m_RemovingMeshes;

        private bool MeshSelected(FaceHit hit)
        {
            foreach (var item in m_Selection)
                if (item.Mesh == hit.Mesh && item.Widget == hit.Widget) return true;
            return false;
        }

        private void SweepMeshGroup(FaceHit hit, bool record)
        {
            if (m_Selection.Count != 0 && m_Selection[0].Widget != hit.Widget) return;
            if (m_RemovingMeshes)
            {
                if (!RemoveMeshGroup(hit, record)) return;
            }
            else
            {
                // Groups enter and leave this selection as units. Holding the tip
                // still must not enumerate the entire group again on every frame.
                if (MeshSelected(hit)) return;
                int first = m_Selection.Count;
                AppendMeshGroup(hit, m_Selection);
                if (record) RecordSweepStep(first, m_Selection.Count - first);
            }
            InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
        }

        // Move grabs the full selection when the hit is already selected.
        // Select toggles just the hovered group, even inside a larger selection.
        private List<FaceHit> PreviewMeshHover(FaceHit hit, bool selecting)
        {
            bool selected = MeshSelected(hit);
            var parts = !selecting && selected ? m_Selection : HoverGroup(hit);
            var color = selecting && selected ? new Color(1f, 0.4f, 0.1f, 0.35f)
                : new Color(0.1f, 0.9f, 1f, 0.35f);
            foreach (var part in parts) m_SurfaceTarget.Draw(part, true, color);
            return parts;
        }

        private readonly TransformHandles m_MeshHandles = new();
        private TransformHandleDisplay m_MeshHandleDisplay;
        private Vector3 m_MeshRingNormal;
        private Quaternion m_MeshAxes;
        private const int MeshScaleAxes = 7;
        private bool m_MovePivot;
        private bool m_HoverMeshCenter;
        private Vector3? m_MeshPivotLocal;

        private Vector3 MeshPivot => m_MeshPivotLocal.HasValue
            ? m_Selection[0].Part.TransformPoint(m_MeshPivotLocal.Value)
            : MoveBounds(m_Selection, Matrix4x4.identity).center;

        private bool CanEditMeshPivot(Vector3 point) =>
            !Dragging && !m_Sweeping && m_StepTargets == null && m_Selection.Count > 0 &&
            Current(m_Selection[0]) &&
            TransformHandles.Pick(point, MeshPivot, Quaternion.identity, 0) == Handle.Center;

        private static Bounds MoveBounds(List<FaceHit> targets, Matrix4x4 frame)
        {
            var bounds = BlocksSnapGeometry.TransformBounds(targets[0].Mesh.localBounds, frame * targets[0].NativeMeshToWorld);
            for (int i = 1; i < targets.Count; i++)
                bounds.Encapsulate(BlocksSnapGeometry.TransformBounds(targets[i].Mesh.localBounds, frame * targets[i].NativeMeshToWorld));
            return bounds;
        }

        // Only a deliberate sweep exposes handles. Direct grabs retain Blocks placement snapping.
        private Handle UpdateMeshHandleHover(Vector3 point, bool down)
        {
            var pivot = MeshPivot;
            m_MeshAxes = BlocksSnapPose.PartAxes(m_Selection[0].LocalToWorld);
            m_MeshRingNormal = TransformHandles.ViewNormal(pivot);
            var hit = m_MovePivot ? TransformHandles.Pick(point, pivot, m_MeshAxes, 0, translationOnly: true)
                : TransformHandles.PickHandle(point, pivot, m_MeshAxes, MeshScaleAxes, m_MeshRingNormal);
            m_MeshHandleDisplay ??= new TransformHandleDisplay();
            if (!down || hit == Handle.None)
            {
                if (!down) m_MeshHandleDisplay.Draw(pivot, m_MeshAxes, MeshScaleAxes, hit, Handle.None,
                    m_MeshRingNormal, translationOnly: m_MovePivot);
                return hit;
            }
            m_MeshHandles.Begin(hit, point, pivot, m_MeshAxes);
            m_MeshHandles.SetSnapReference(App.Scene.Pose.rotation);
            return hit;
        }

        private Matrix4x4 MeshHandleMotion(Vector3 point, float pressure, bool releasing, out Quaternion turn)
        {
            var handle = m_MeshHandles.Active;
            var pivot = m_MeshHandles.Pivot;
            var phase = BlocksSnapPose.GetPhase(pressure, m_SnapLocked, releasing);
            SetSnapLock(phase == BlocksSnapPose.Phase.Locked, desktop: false);
            var motion = HandleTransform(point, m_SnapLocked, false, out turn);
            if (phase == BlocksSnapPose.Phase.Preview)
            {
                var proposed = HandleTransform(point, true, true, out _);
                if (proposed != motion)
                {
                    if (m_MovePivot) ShowPoint(proposed.MultiplyPoint3x4(pivot));
                    else DrawSelectionSnap(m_Selection, proposed);
                }
            }
            m_MeshHandleDisplay.Draw(motion.MultiplyPoint3x4(pivot), turn * m_MeshAxes, MeshScaleAxes,
                handle, Handle.None, m_MeshRingNormal, translationOnly: m_MovePivot);
            return motion;
        }

        private void DrawSelectionSnap(List<FaceHit> targets, Matrix4x4 motion)
        {
            foreach (var h in targets) DrawSnapWire(h.Mesh, motion * h.NativeMeshToWorld);
        }

        private Matrix4x4 HandleTransform(Vector3 point, bool snap, bool preview, out Quaternion turn)
        {
            var handle = m_MeshHandles.Active;
            var pivot = m_MeshHandles.Pivot;
            turn = Quaternion.identity;
            Matrix4x4 motion;
            bool uniform = handle == Handle.Uniform;
            if (uniform || TransformHandles.IsAxisScale(handle))
            {
                float ratio = uniform ? m_MeshHandles.UniformRatio(point, m_MeshRingNormal) : m_MeshHandles.Scale(point);
                ratio = Mathf.Clamp(TransformHandles.ScaleRatio(ratio, snap), 0.05f, 20f);
                if (ratio == 1f) return Matrix4x4.identity;
                if (uniform) return ScaleAroundPivot(pivot, ratio);
                Vector3 scale = Vector3.one;
                scale[TransformHandles.Index(handle)] = ratio;
                var basis = Matrix4x4.TRS(pivot, m_MeshAxes, Vector3.one);
                motion = basis * Matrix4x4.Scale(scale) * basis.inverse;
            }
            else
            {
                var delta = m_MeshHandles.ConstrainedDelta(point, m_Target.Widget,
                    TrTransform.TR(pivot, m_MeshAxes), snap, usePivot: true, preview: preview);
                turn = delta.rotation;
                motion = delta.ToMatrix4x4();
            }
            return motion;
        }

        private static bool SameMeshGroup(FaceHit a, FaceHit b) =>
            a.Widget == b.Widget && (a.Mesh == b.Mesh ||
                (a.Mesh.groupId != MMesh.GROUP_NONE && a.Mesh.groupId == b.Mesh.groupId));

        private bool RemoveMeshGroup(FaceHit hit, bool record = false)
        {
            // MeshGroup appends the entire group together. Remember its insertion
            // point so undo also restores the original primary mesh and axes.
            int first = m_Selection.FindIndex(item => SameMeshGroup(item, hit));
            if (first < 0) return false;
            int end = first + 1;
            while (end < m_Selection.Count && SameMeshGroup(m_Selection[end], hit)) end++;
            if (record) RecordSweepStep(first, end - first);
            m_Selection.RemoveRange(first, end - first);
            m_MeshPivotLocal = null;
            return true;
        }

        // Open Blocks Mover.CalculateGridFriendlyScaleFactor and Scaler.TryScalingMeshes.
        // Use native model coordinates so changing world zoom cannot change a step.
        private static float StepMeshScale(List<FaceHit> targets, float current, int steps)
        {
            const float grid = 0.01f;
            const int minUnits = 2;
            const int maxUnits = 500;
            static float LongestSide(Bounds bounds)
            {
                var size = bounds.size;
                return Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            }

            var bounds = targets[0].Mesh.bounds;
            float smallest = LongestSide(bounds);
            for (int i = 1; i < targets.Count; i++)
            {
                var part = targets[i].Mesh.bounds;
                bounds.Encapsulate(part);
                smallest = Mathf.Min(smallest, LongestSide(part));
            }

            float span = LongestSide(bounds);
            if (span * current < 0.001f) return current;
            int units = Mathf.RoundToInt(span * current / grid);
            if (steps > 0 ? units >= maxUnits : units <= minUnits) return current;
            int next = steps > 0 ? Mathf.Min(units + steps, maxUnits) : Mathf.Max(units + steps, minUnits);
            // A repeat can span several units. Stop at the last legal size for the smallest member.
            while (next < units && smallest * (next * grid / span) < minUnits * grid - 1e-6f) next++;
            if (next == units) return current;
            float scale = next * grid / span;
            // A grid-aligned span may differ from its rounded size by a few ulps.
            // Returning to that size must also clear the pending scale edit.
            return Mathf.Approximately(scale, 1f) ? 1f : scale;
        }

        private void UpdateMeshMove(Ray ray, Quaternion rotation, bool down, bool held, bool desktop, Vector2 delta,
            float snapPressure)
        {
            // Consume deflections even over empty space or a locked handle. A hold
            // must begin on an eligible target before it can scale that target.
            var step = StickStep(desktop);
            FaceHit hover = default;
            bool idle = !Dragging && m_StepTargets == null;
            if (idle ? !RefreshSelectionFrames() : !AllCurrent(m_StepTargets ?? m_Selection))
            {
                CancelGesture();
                return;
            }
            var handle = idle && !desktop && !m_Sweeping && m_Selection.Count > 0
                ? UpdateMeshHandleHover(ray.origin, down) : Handle.None;
            m_HoverMeshCenter = handle == Handle.Center;
            bool handleHit = down && handle != Handle.None;
            if (handleHit) hover = m_Selection[0];
            else if (idle && down)
            {
                m_MovePivot = false;
                m_MeshPivotLocal = null;
            }
            bool selecting = Mode == EditMode.Select;
            bool found = handleHit || (idle && FindTarget(ray, desktop, false, out hover,
                index: m_SnapGeometry));
            bool overMesh = idle && !held && !down && !m_Sweeping && !m_MovePivot && handle == Handle.None && found;
            List<FaceHit> hoverParts = null;
            if (RemovePickReleased(desktop, overMesh && m_Selection.Count > 0 ? hover : default))
                RemoveMeshGroup(hover);
            else if (overMesh) hoverParts = PreviewMeshHover(hover, selecting);

            if (idle && down && !handleHit && (selecting || !found))
            {
                if (!found || (m_Selection.Count > 0 && m_Selection[0].Widget != hover.Widget))
                    m_Selection.Clear();
                // The first contact chooses add or remove for the entire sweep.
                m_RemovingMeshes = found && MeshSelected(hover);
                m_Sweeping = true;
            }
            if (m_Sweeping)
            {
                if ((down || held) && (desktop || !HandleSweepHistory(hover)) && found)
                    SweepMeshGroup(hover, record: !desktop);
                if (!held) EndSweep();
            }
            else if (!Dragging && down && found && (!selecting || handleHit))
            {
                if (!MeshSelected(hover))
                {
                    m_Selection.Clear();
                    AppendMeshGroup(hover, m_Selection);
                }
                m_Target = hover;
                m_StartPosition = ray.origin;
                m_StartRotation = rotation;
                m_MeshScale = 1;
                m_MirrorSigns = Vector3.one;
            }
            var targets = m_StepTargets ?? (m_Selection.Count > 0 ? m_Selection :
                found && !selecting ? hoverParts ?? HoverGroup(hover) : null);
            if (!desktop) ShowPoint(ray.origin);
            else if (found) ShowElement(hover, Matrix4x4.identity);
            else if (m_Outline != null) m_Outline.enabled = false;
            if (targets == null || targets.Count == 0) { PreparePreviewLines(0, true); return; }

            if (m_MovePivot)
            {
                if (Dragging)
                {
                    if (held || down)
                        m_LastMeshMotion = MeshHandleMotion(ray.origin, snapPressure, !held, out _);
                    if (!held)
                    {
                        var pivot = m_LastMeshMotion.MultiplyPoint3x4(m_MeshHandles.Pivot);
                        m_MeshPivotLocal = m_Selection[0].Part.InverseTransformPoint(pivot);
                        m_MeshHandles.End();
                        m_Target = default;
                        m_MovePivot = false;
                        ClearMoveSnap();
                    }
                }
                foreach (var h in targets)
                    DrawWire(h.Mesh, h.NativeMeshToWorld);
                return;
            }
            // Release is a commit, not an extra controller sample. In particular,
            // do not acquire a different snap target or rotate a ring on trigger-up.
            if (Dragging && !desktop && !held && !down)
            {
                if (SnapReferenceValid()) CommitMeshMotion(targets, m_LastMeshMotion, m_LastMeshTurn);
                else CancelMeshMotion();
                return;
            }
            bool constrained = m_MeshHandles.Active != Handle.None && m_MeshHandles.Active != Handle.Center;
            if (constrained || (selecting && m_Selection.Count == 0) || m_Sweeping ||
                (m_StepTargets != null && ((step.x < 0) != m_GroupStep))) step = Vector2.zero;
            if (!Dragging && !m_Sweeping && (step.x > 0 || step.y != 0 || (step.x < 0 && targets.Count > 1)))
            {
                m_StepTargets ??= new List<FaceHit>(targets);
                m_GroupStep = step.x < 0;
                // Scroll has no release event. Keep successive wheel steps in the same preview.
                m_StepReleaseTime = Time.unscaledTime + (desktop && step.y != 0 ? 0.18f : 0);
            }
            // Arm repeats only after the initial step has passed the target checks.
            if (!desktop) step.y = RepeatScaleStep((int)step.y, 4);
            if (step.y != 0)
            {
                float nextScale = desktop
                    ? Mathf.Clamp(m_MeshScale * Mathf.Pow(1.2f, step.y), 0.05f, 20)
                    : StepMeshScale(targets, m_MeshScale, (int)step.y);
                if (!desktop && nextScale != m_MeshScale)
                    InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
                m_MeshScale = nextScale;
            }
            if (step.x > 0)
            {
                // Work in the displayed model frame. Opposite directions along
                // the same axis must select the same mirror plane.
                if (m_MirrorSigns == Vector3.one)
                {
                    m_MirrorFrame = targets[0].NativeModelToWorld;
                    m_MirrorFrame.SetColumn(3, new Vector4(0, 0, 0, 1));
                }
                var inverse = m_MirrorFrame.inverse;
                var direction = inverse.MultiplyVector(ray.direction);
                float x = Mathf.Abs(direction.x), y = Mathf.Abs(direction.y), z = Mathf.Abs(direction.z);
                var sign = z >= x && z >= y ? new Vector3(-1, 1, 1) :
                    x >= y ? new Vector3(1, 1, -1) : new Vector3(1, -1, 1);
                // Repeating a mirror must cancel exactly, even on a rotated layer.
                m_MirrorSigns = Vector3.Scale(m_MirrorSigns, sign);
                if (m_MirrorSigns != Vector3.one)
                    m_Mirror = m_MirrorFrame * Matrix4x4.Scale(m_MirrorSigns) * inverse;
            }
            // Include the release frame even when the scale returns to neutral.
            var stepPivot = Vector3.zero;
            if (m_StepTargets != null || m_MeshScale != 1f || m_MirrorSigns != Vector3.one)
                stepPivot = m_MeshPivotLocal.HasValue && m_Selection.Count > 0
                    ? MeshPivot : MoveBounds(targets, Matrix4x4.identity).center;
            var worldTurn = Quaternion.identity;
            var motion = Matrix4x4.identity;
            if (!constrained)
            {
                if (Dragging) motion = DragMotion(ray, rotation, desktop, delta, out worldTurn);
                if (m_MeshScale != 1f || m_MirrorSigns != Vector3.one)
                {
                    if (m_MirrorSigns == Vector3.one) motion *= ScaleAroundPivot(stepPivot, m_MeshScale);
                    else
                    {
                        var scale = Matrix4x4.Scale(Vector3.one * m_MeshScale) * m_Mirror;
                        motion *= Matrix4x4.Translate(stepPivot) * scale * Matrix4x4.Translate(-stepPivot);
                    }
                }
            }
            if (constrained)
                motion = MeshHandleMotion(ray.origin, snapPressure, !held, out worldTurn);
            else if (Dragging && targets.Count == 1)
            {
                var target = targets[0];
                var from = motion * target.NativeMeshToWorld;
                if (!UpdatePlacementSnap(target.Mesh, target.Widget, from, snapPressure, !held, desktop, out var correction))
                {
                    CancelMeshMotion();
                    return;
                }
                motion = correction * motion;
                worldTurn = correction.rotation * worldTurn;
            }
            else if (Dragging)
            {
                var phase = BlocksSnapPose.GetPhase(snapPressure, m_SnapLocked, !held);
                SetSnapLock(phase == BlocksSnapPose.Phase.Locked, desktop);
                if (phase != BlocksSnapPose.Phase.Free)
                {
                    var canvas = App.Scene.ActiveCanvas.transform;
                    var localTurn = Quaternion.Inverse(canvas.rotation) * worldTurn * canvas.rotation;
                    m_GroupSnapTurn = BlocksSnapPose.StickyTurn(localTurn, m_GroupSnapTurn);
                    var turn = canvas.rotation * m_GroupSnapTurn * Quaternion.Inverse(canvas.rotation);
                    var pivot = desktop ? m_Target.Point : ray.origin;
                    var snappedMotion = Matrix4x4.TRS(pivot, turn * Quaternion.Inverse(worldTurn), Vector3.one) *
                        Matrix4x4.Translate(-pivot) * motion;

                    // Form the bounds in canvas space after rotation, so rotated
                    // canvases and groups with different part sizes snap as a unit.
                    var frame = canvas.worldToLocalMatrix * snappedMotion;
                    var bounds = MoveBounds(targets, frame);
                    var offset = BlocksSnapPose.GridOffset(bounds, SelectionManager.m_Instance.ConfiguredSnappingGridSize);
                    snappedMotion = Matrix4x4.Translate(canvas.TransformVector(offset)) * snappedMotion;
                    if (m_SnapLocked)
                    {
                        motion = snappedMotion;
                        worldTurn = turn;
                    }
                    else
                    {
                        DrawSelectionSnap(targets, snappedMotion);
                    }
                }
                else m_GroupSnapTurn = Quaternion.identity;
            }
            // A light touch on an imported model must not promote it to the layer
            // document. Keep deliberate clones, handle edits and snap steps exact.
            if (!desktop && Dragging && !Cloning && !m_SnapLocked && m_MeshHandles.Active == Handle.None &&
                m_MeshScale == 1f && m_MirrorSigns == Vector3.one &&
                WithinHandJitter(MoveBounds(targets, Matrix4x4.identity), motion))
            {
                motion = Matrix4x4.identity;
                worldTurn = Quaternion.identity;
            }
            if (m_MeshHandles.Active == Handle.Center)
                m_MeshHandleDisplay.Draw(motion.MultiplyPoint3x4(m_MeshHandles.Pivot), worldTurn * m_MeshAxes,
                    MeshScaleAxes, Handle.Center, Handle.None, m_MeshRingNormal);
            bool stepReleased = m_StepTargets != null && step == Vector2.zero && (desktop
                ? Time.unscaledTime >= m_StepReleaseTime && !MoveStepKeyHeld()
                : !m_StickLatched);
            if ((Dragging && !held) || stepReleased)
            {
                CommitMeshMotion(targets, motion, worldTurn, stepReleased, stepPivot);
                return;
            }
            if (Dragging && !desktop)
            {
                m_LastMeshMotion = motion;
                m_LastMeshTurn = worldTurn;
            }
            if (!desktop && held && CanStamp && InputManager.Brush.DuplicateSelectionHeld())
            {
                // Stamp the preview pose. Layer adoption may replace the original parts
                // too, so rebind the ongoing drag to their remapped document slots.
                RestoreMoveSurfaces();
                var originals = ApplyMeshMotion(targets, motion, worldTurn,
                    clone: true, keepSelection: true, stamp: true);
                if (originals == null) { CancelMeshMotion(); return; }
                m_Selection.Clear();
                m_Selection.AddRange(originals);
                m_Target = m_Selection[0];
                m_MeshPivotLocal = m_Target.Part.InverseTransformPoint(m_MeshHandles.Pivot);
                targets = m_Selection;
                InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
            }
            if (m_GroupStep)
            {
                bool ungroup = WillUngroup(targets);
                if (ungroup)
                    for (int i = 0; i < targets.Count; i++)
                    {
                        var h = targets[i];
                        DrawGroupBounds(BlocksSnapGeometry.TransformBounds(h.Mesh.localBounds, h.NativeMeshToWorld), i, targets.Count);
                    }
                else DrawGroupBounds(MoveBounds(targets, Matrix4x4.identity), 0, 1);
            }
            else if (Dragging || m_StepTargets != null) DrawMoveSurfaces(targets, motion, Dragging && Cloning);
            foreach (var h in targets)
                DrawWire(h.Mesh, motion * h.NativeMeshToWorld);
        }

        private static bool WithinHandJitter(Bounds bounds, Matrix4x4 motion)
        {
            // Check the whole selection. A small wrist rotation can move a distant
            // corner significantly even when the brush tip barely translates.
            var min = bounds.min;
            var max = bounds.max;
            for (int i = 0; i < 8; i++)
            {
                var corner = BoxCorner(min, max, i);
                if ((motion.MultiplyPoint3x4(corner) - corner).sqrMagnitude > HandJitter * HandJitter) return false;
            }
            return true;
        }

        private void CancelMeshMotion()
        {
            // A rejected stamp or transform should leave an explicit selection
            // ready for another attempt. Never restore stale document slots or
            // turn an ordinary direct grab into a selection.
            bool explicitSelection = m_MeshHandles.Active != Handle.None || m_StepTargets != null;
            var picks = explicitSelection && m_Selection.Count != 0 && AllCurrent(m_Selection)
                ? new List<FaceHit>(m_Selection) : null;
            var pivot = m_MeshPivotLocal;
            CancelGesture();
            if (picks == null) return;
            m_Selection.AddRange(picks);
            m_MeshPivotLocal = pivot;
        }

        private void CommitMeshMotion(List<FaceHit> targets, Matrix4x4 motion, Quaternion worldTurn,
            bool stepReleased = false, Vector3 stepPivot = default)
        {
            RestoreMoveSurfaces();
            bool onHandle = m_MeshHandles.Active != Handle.None;
            bool keepSelection = onHandle || (stepReleased && m_Selection.Count > 0);
            var pivot = onHandle ? m_MeshHandles.Pivot : stepPivot;
            List<FaceHit> next = null;
            if (m_GroupStep) next = SetMeshGroup(targets, keepSelection);
            else if ((Dragging && Cloning) || !motion.isIdentity)
                next = ApplyMeshMotion(targets, motion, worldTurn, Dragging && Cloning, keepSelection);
            else if (keepSelection) next = new List<FaceHit>(targets);
            if (keepSelection && next == null)
            {
                CancelMeshMotion();
                return;
            }
            var newPivot = motion.MultiplyPoint3x4(pivot);
            CancelGesture();
            if (next != null && next.Count > 0)
            {
                m_Selection.AddRange(next);
                m_MeshPivotLocal = next[0].Part.InverseTransformPoint(newPivot);
            }
        }

        private static bool MoveStepKeyHeld()
        {
            var keys = UnityEngine.InputSystem.Keyboard.current;
            return keys != null && (keys.leftBracketKey.isPressed || keys.rightBracketKey.isPressed);
        }

        private void DrawGroupBounds(Bounds bounds, int index, int count)
        {
            if (m_Material == null) BeginOutline(0, false);
            if (index == 0) PreparePreviewLines(count, false);
            var line = m_PreviewLines[index];
            line.positionCount = CubeOutline.Length;
            var min = bounds.min;
            var max = bounds.max;
            for (int i = 0; i < CubeOutline.Length; ++i)
                line.SetPosition(i, BoxCorner(min, max, CubeOutline[i]));
        }

        private static bool WillUngroup(List<FaceHit> targets) => targets[0].Mesh.groupId != MMesh.GROUP_NONE &&
            targets.All(h => h.Mesh.groupId == targets[0].Mesh.groupId);

        private List<FaceHit> SetMeshGroup(List<FaceHit> targets, bool keepSelection)
        {
            var canvas = targets[0].Widget.Canvas;
            var indices = keepSelection ? new List<int>(targets.Count) : null;
            bool changed = targets[0].Widget.EditBlocksMeshes(doc =>
            {
                bool ungroup = WillUngroup(targets);
                int id = ungroup ? MMesh.GROUP_NONE : BlocksModelImporter.GroupIds(doc).Next();
                var result = new List<MMesh>(doc.meshes);
                foreach (var h in targets)
                {
                    if (!h.Matches(doc)) return null;
                    int index = h.DocumentIndex;
                    result[index] = h.Mesh.WithGroup(id);
                    indices?.Add(index);
                }
                return result;
            }, selectedSlots: indices);
            return changed && keepSelection ? ResolveMeshSelection(canvas, indices) : null;
        }

        // Bake motion into native vertices. Keeping the mean mesh offset fixed preserves
        // the widget origin when the .blocks payload is embedded and subsequently imported.
        private List<FaceHit> ApplyMeshMotion(List<FaceHit> targets, Matrix4x4 motion, Quaternion worldTurn,
            bool clone, bool keepSelection, bool stamp = false)
        {
            var widget = targets[0].Widget;
            var canvas = widget.Canvas;
            var indices = keepSelection ? new List<int>(targets.Count) : null;
            bool changed = widget.EditBlocksMeshes(doc =>
            {
                var meshes = new List<MMesh>(doc.meshes);
                // In-place moves retain IDs, groups and offsets. Only a copy needs new ones.
                var origin = clone ? doc.GetModelOrigin() : Vector3.zero;
                var meshIds = clone ? BlocksModelImporter.MeshIds(doc) : null;
                var groupIds = clone ? BlocksModelImporter.GroupIds(doc) : null;
                var groups = clone ? new Dictionary<int, int>() : null;
                Vector3 translation = motion.GetColumn(3);
                bool translateOnly = motion.Equals(Matrix4x4.Translate(translation));
                bool rotate = !worldTurn.Equals(Quaternion.identity);
                foreach (var h in targets)
                {
                    if (!h.Matches(doc)) return null;
                    var frame = h.NativeMeshToWorld;
                    var inverse = frame.inverse;
                    var local = translateOnly ? Matrix4x4.Translate(inverse.MultiplyVector(translation))
                        : inverse * motion * frame;
                    var mesh = h.Mesh;
                    var offset = clone ? origin : mesh.offset;
                    int group = mesh.groupId;
                    if (clone && group != MMesh.GROUP_NONE)
                    {
                        if (!groups.TryGetValue(group, out int copy)) groups[group] = copy = groupIds.Next();
                        group = copy;
                    }
                    local = Matrix4x4.Translate(Quaternion.Inverse(mesh.rotation) * (mesh.offset - offset)) * local;
                    // Retain the moved mesh's own axes for subsequent snaps and native saves.
                    // Offset remains fixed for the importer's origin convention.
                    // Conjugate through the full frame so mirrored widgets and paired OBJ
                    // coordinates rotate about the same axes as their visible geometry.
                    var rotation = mesh.rotation;
                    if (rotate)
                    {
                        var localTurn = (inverse * Matrix4x4.Rotate(worldTurn) * frame).rotation;
                        local = Matrix4x4.Rotate(Quaternion.Inverse(localTurn)) * local;
                        rotation *= localTurn;
                    }
                    var result = mesh.CloneTransformed(local, clone ? meshIds.Next() : mesh.id, group, offset, rotation);
                    int index = clone && !stamp ? meshes.Count : h.DocumentIndex;
                    if (clone) meshes.Add(result);
                    else meshes[index] = result;
                    indices?.Add(index);
                }
                return meshes;
            }, selectedSlots: indices);
            if (!changed || !keepSelection) return null;
            return ResolveMeshSelection(canvas, indices, stamp ? targets[0].Mesh : null);
        }

        internal bool HasMeshSelection => MeshMode && m_Selection.Count > 0;

        internal static void SelectConvertedMeshes(CanvasScript canvas, List<int> slots)
        {
            var panel = SketchSurfacePanel.m_Instance;
            panel.RequestHideActiveTool(true);
            panel.EnableSpecificTool(ToolType.BlocksTool);
            var tool = (BlocksTool)panel.GetToolOfType(ToolType.BlocksTool);
            tool.CancelGesture();
            tool.SelectMode(EditMode.Select);
            var picks = tool.ResolveMeshSelection(canvas, slots);
            if (picks == null) return;
            // Removal and sweep history operate on contiguous groups.
            tool.m_Selection.AddRange(picks.OrderBy(hit => hit.Mesh.groupId));
            tool.EatInput();
        }

        private List<FaceHit> ResolveMeshSelection(CanvasScript canvas, List<int> indices, MMesh stampSource = null)
        {
            // The edit can replace the owning widget, the part transforms and the meshes.
            var owner = ModelWidget.LayerBlocksModel(canvas);
            if (owner == null) return null;
            var parts = new Dictionary<int, Transform>();
            foreach (var filter in owner.GetMeshes())
                if (filter.TryGetComponent(out BlocksMeshPart part)) parts[part.DocumentIndex] = filter.transform;
            var selection = new List<FaceHit>(indices.Count);
            foreach (int index in indices)
            {
                if (!parts.TryGetValue(index, out var partTransform)) return null;
                var mesh = owner.EditableBlocksDocument.meshes[index];
                selection.Add(new FaceHit
                {
                    DocumentIndex = index, Widget = owner, Mesh = mesh, Face = mesh.GetFaces().First(),
                    Part = partTransform, LocalToWorld = partTransform.localToWorldMatrix
                });
            }
            if (stampSource != null) RefreshStampSnap(stampSource, selection[0], parts);
            return selection;
        }
    }
}
