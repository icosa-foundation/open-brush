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
        private float m_MeshScale = 1;
        private Matrix4x4 m_Mirror = Matrix4x4.identity;
        private readonly Dictionary<MMesh, (Mesh mesh, int frame)> m_Wires = new();
        private readonly List<MMesh> m_ExpiredWires = new();
        private readonly List<(MeshFilter filter, Renderer renderer, Material[] materials, bool wasHidden)> m_MoveSurfaces = new();
        private List<FaceHit> m_StepTargets;
        private bool m_GroupStep;
        private float m_StepReleaseTime;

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
                wire.UploadMeshData(true);
            }
            if (wire != cached.mesh || cached.frame != Time.frameCount)
                m_Wires[source] = (wire, Time.frameCount);
            if (m_Material == null) BeginOutline(0, false);
            Graphics.DrawMesh(wire, frame, material != null ? material : m_Material, gameObject.layer);
        }

        private IEnumerable<FaceHit> MeshGroup(FaceHit hit)
        {
            yield return hit;
            if (hit.Mesh.groupId == MMesh.GROUP_NONE || hit.Widget is EditableModelWidget) yield break;
            var doc = hit.Widget.EditableBlocksDocument ?? hit.Widget.Model.BlocksSource;
            foreach (var filter in hit.Widget.GetMeshes())
            {
                if (!filter.TryGetComponent(out BlocksMeshPart part)) continue;
                var mesh = doc.meshes[part.DocumentIndex];
                if (mesh == hit.Mesh || mesh.groupId != hit.Mesh.groupId || mesh.faceCount == 0) continue;
                yield return new FaceHit
                {
                    Mesh = mesh, Face = mesh.GetFaces().First(), Widget = hit.Widget,
                    Part = filter.transform, LocalToWorld = filter.transform.localToWorldMatrix
                };
            }
        }

        private void AddMeshGroup(FaceHit hit)
        {
            foreach (var item in MeshGroup(hit))
                if (!m_Selection.Any(s => s.Mesh == item.Mesh)) m_Selection.Add(item);
        }

        private readonly TransformHandles m_MeshHandles = new();
        private TransformHandleDisplay m_MeshHandleDisplay;
        private Vector3 m_MeshRingNormal;
        private Quaternion m_MeshAxes;
        private const int MeshScaleAxes = 7;
        private bool m_MovePivot;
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
            var units = Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS);
            var bounds = TransformBounds(targets[0].Mesh.localBounds, frame * targets[0].LocalToWorld * units);
            for (int i = 1; i < targets.Count; i++)
                bounds.Encapsulate(TransformBounds(targets[i].Mesh.localBounds, frame * targets[i].LocalToWorld * units));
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
            m_SnapLocked = phase == BlocksSnapPose.Phase.Locked;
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
            var units = Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS);
            foreach (var h in targets) DrawSnapWire(h.Mesh, motion * h.LocalToWorld * units);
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
                Vector3 scale = Vector3.one;
                if (uniform) scale *= ratio;
                else scale[TransformHandles.Index(handle)] = ratio;
                var basis = Matrix4x4.TRS(pivot, m_MeshAxes, Vector3.one);
                motion = ratio == 1f ? Matrix4x4.identity : basis * Matrix4x4.Scale(scale) * basis.inverse;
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

        private void UpdateMeshMove(Ray ray, Quaternion rotation, bool down, bool held, bool desktop, Vector2 delta,
            float snapPressure)
        {
            if ((m_StepTargets ?? m_Selection).Any(h => !Current(h))) { CancelGesture(); return; }
            FaceHit hover = default;
            bool idle = !Dragging && m_StepTargets == null;
            if (idle) RefreshSelectionFrames();
            var handle = idle && !desktop && !m_Sweeping && m_Selection.Count > 0
                ? UpdateMeshHandleHover(ray.origin, down) : Handle.None;
            bool handleHit = down && handle != Handle.None;
            if (handleHit) hover = m_Selection[0];
            else if (idle && down)
            {
                m_MovePivot = false;
                m_MeshPivotLocal = null;
            }
            bool found = handleHit || (idle && FindTarget(ray, desktop, false, out hover));
            if (idle && !held && !down && !m_Sweeping && !m_MovePivot && handle == Handle.None &&
                found && m_Selection.Count > 0 && RemovePickPressed(desktop))
            {
                // A sweep picks a group as a unit. Remove that same unit, keeping
                // ungrouped parts independent and leaving handle snap input alone.
                int group = hover.Mesh.groupId;
                if (m_Selection.RemoveAll(h => h.Widget == hover.Widget && (h.Mesh == hover.Mesh ||
                        (group != MMesh.GROUP_NONE && h.Mesh.groupId == group))) > 0)
                    m_MeshPivotLocal = null;
            }
            if (idle && down && !found) { m_Selection.Clear(); m_Sweeping = true; }
            if (m_Sweeping)
            {
                if (held && found && (m_Selection.Count == 0 || m_Selection[0].Widget == hover.Widget)) AddMeshGroup(hover);
                if (!held) m_Sweeping = false;
            }
            else if (!Dragging && down && found)
            {
                if (!m_Selection.Any(h => h.Widget == hover.Widget && h.Mesh == hover.Mesh))
                {
                    m_Selection.Clear();
                    AddMeshGroup(hover);
                }
                m_Target = hover;
                m_StartPosition = ray.origin;
                m_StartRotation = rotation;
                m_MeshScale = 1;
                m_Mirror = Matrix4x4.identity;
            }
            var targets = m_StepTargets ?? (m_Selection.Count > 0 ? m_Selection : found ? MeshGroup(hover).ToList() : null);
            if (!desktop) ShowPoint(ray.origin);
            else if (found) ShowElement(hover, Matrix4x4.identity);
            else if (m_Outline != null) m_Outline.enabled = false;
            if (targets == null || targets.Count == 0) { PreparePreviewLines(0, true); return; }

            if (m_MovePivot)
            {
                if (Dragging)
                {
                    var offset = MeshHandleMotion(ray.origin, snapPressure, !held, out _);
                    if (!held)
                    {
                        var pivot = offset.MultiplyPoint3x4(m_MeshHandles.Pivot);
                        m_MeshPivotLocal = m_Selection[0].Part.InverseTransformPoint(pivot);
                        m_MeshHandles.End();
                        m_Target = default;
                        m_MovePivot = false;
                        ClearMoveSnap();
                        ShowCurrentMode();
                    }
                }
                foreach (var h in targets)
                    DrawWire(h.Mesh, h.LocalToWorld * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS));
                return;
            }
            bool constrained = m_MeshHandles.Active != Handle.None && m_MeshHandles.Active != Handle.Center;
            var step = constrained ? Vector2.zero : StickStep(desktop);
            if (m_Sweeping || (m_StepTargets != null && ((step.x < 0) != m_GroupStep))) step = Vector2.zero;
            if (!Dragging && !m_Sweeping && (step.x > 0 || step.y != 0 || (step.x < 0 && targets.Count > 1)))
            {
                m_StepTargets ??= new List<FaceHit>(targets);
                m_GroupStep = step.x < 0;
                // Scroll has no release event. Keep successive wheel steps in the same preview.
                m_StepReleaseTime = Time.unscaledTime + (desktop && step.y != 0 ? 0.18f : 0);
            }
            var points = MoveBounds(targets, Matrix4x4.identity);
            m_MeshScale = Mathf.Clamp(m_MeshScale * Mathf.Pow(1.2f, step.y), 0.05f, 20);
            if (step.x > 0)
            {
                var axes = targets[0].Widget.transform.rotation;
                var direction = Quaternion.Inverse(axes) * ray.direction;
                float x = Mathf.Abs(direction.x), y = Mathf.Abs(direction.y), z = Mathf.Abs(direction.z);
                var sign = z >= x && z >= y ? new Vector3(-1, 1, 1) :
                    x >= y ? new Vector3(1, 1, -1) : new Vector3(1, -1, 1);
                m_Mirror = Matrix4x4.Rotate(axes) * Matrix4x4.Scale(sign) *
                    Matrix4x4.Rotate(Quaternion.Inverse(axes)) * m_Mirror;
            }
            var worldTurn = Dragging && !desktop ? rotation * Quaternion.Inverse(m_StartRotation) : Quaternion.identity;
            var motion = Matrix4x4.identity;
            if (!constrained)
            {
                if (Dragging) motion = DragMotion(ray, rotation, desktop, delta);
                motion *= Matrix4x4.Translate(points.center) * Matrix4x4.Scale(Vector3.one * m_MeshScale) *
                    m_Mirror * Matrix4x4.Translate(-points.center);
            }
            if (constrained)
                motion = MeshHandleMotion(ray.origin, snapPressure, !held, out worldTurn);
            else if (Dragging && targets.Count == 1)
            {
                var target = targets[0];
                var from = motion * target.LocalToWorld * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS);
                if (!UpdatePlacementSnap(target.Mesh, target.Widget, from, snapPressure, !held, desktop, out var correction))
                {
                    CancelGesture();
                    return;
                }
                motion = correction * motion;
                worldTurn = correction.rotation * worldTurn;
            }
            else if (Dragging)
            {
                var phase = BlocksSnapPose.GetPhase(snapPressure, m_SnapLocked, !held);
                m_SnapLocked = phase == BlocksSnapPose.Phase.Locked;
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
            if (m_MeshHandles.Active == Handle.Center)
                m_MeshHandleDisplay.Draw(motion.MultiplyPoint3x4(m_MeshHandles.Pivot), worldTurn * m_MeshAxes,
                    MeshScaleAxes, Handle.Center, Handle.None, m_MeshRingNormal);
            bool stepReleased = m_StepTargets != null && step == Vector2.zero && (desktop
                ? Time.unscaledTime >= m_StepReleaseTime && !MoveStepKeyHeld()
                : !m_StickLatched);
            if ((Dragging && !held) || stepReleased)
            {
                RestoreMoveSurfaces();
                bool keepSelection = m_MeshHandles.Active != Handle.None;
                List<FaceHit> next = null;
                if (m_GroupStep) SetMeshGroup(targets);
                else if ((Dragging && m_Clone) || !motion.isIdentity)
                    next = ApplyMeshMotion(targets, motion, worldTurn, Dragging && m_Clone, keepSelection);
                else if (keepSelection) next = new List<FaceHit>(targets);
                var newPivot = motion.MultiplyPoint3x4(m_MeshHandles.Pivot);
                CancelGesture();
                if (next != null && next.Count > 0)
                {
                    m_Selection.AddRange(next);
                    m_MeshPivotLocal = next[0].Part.InverseTransformPoint(newPivot);
                }
                return;
            }
            if (m_GroupStep)
            {
                bool ungroup = WillUngroup(targets);
                if (ungroup)
                    for (int i = 0; i < targets.Count; i++)
                    {
                        var h = targets[i];
                        DrawGroupBounds(TransformBounds(h.Mesh.localBounds, h.LocalToWorld *
                            Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS)), i, targets.Count);
                    }
                else DrawGroupBounds(points, 0, 1);
            }
            else if (Dragging || m_StepTargets != null) DrawMoveSurfaces(targets, motion, Dragging && m_Clone);
            foreach (var h in targets)
                DrawWire(h.Mesh, motion * h.LocalToWorld * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS));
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
            for (int i = 0; i < CubeOutline.Length; ++i)
            {
                int corner = CubeOutline[i];
                line.SetPosition(i, new Vector3((corner & 1) == 0 ? bounds.min.x : bounds.max.x,
                    (corner & 2) == 0 ? bounds.min.y : bounds.max.y, (corner & 4) == 0 ? bounds.min.z : bounds.max.z));
            }
        }

        private static bool WillUngroup(List<FaceHit> targets) => targets[0].Mesh.groupId != MMesh.GROUP_NONE &&
            targets.All(h => h.Mesh.groupId == targets[0].Mesh.groupId);

        private static void SetMeshGroup(List<FaceHit> targets)
        {
            targets[0].Widget.EditBlocksMeshes(doc =>
            {
                bool ungroup = WillUngroup(targets);
                int id = ungroup ? MMesh.GROUP_NONE : doc.meshes.Max(m => m.groupId) + 1;
                var result = new List<MMesh>(doc.meshes);
                foreach (var h in targets) result[result.IndexOf(h.Mesh)] = h.Mesh.CloneWithNewIdAndGroup(h.Mesh.id, id);
                return result;
            });
        }

        // Bake motion into native vertices. Keeping the mean mesh offset fixed preserves
        // the widget origin when the .blocks payload is embedded and subsequently imported.
        internal static MMesh TransformMesh(MMesh source, Matrix4x4 motion, int id, int group, Vector3 offset,
            Quaternion rotation, int? material = null)
        {
            var result = source.CloneWithNewIdAndGroup(id, group);
            result.offset = offset;
            result.rotation = rotation;
            var op = result.StartOperation();
            foreach (var v in source.GetVertices()) op.ModifyVertexMeshSpace(v.id, motion.MultiplyPoint3x4(v.loc));
            bool mirror = motion.determinant < 0;
            if (mirror || material.HasValue)
                foreach (var f in source.GetFaces())
                    op.ModifyFace(f.id, mirror ? f.vertexIds.Reverse().ToList() : f.vertexIds.ToList(),
                        material.HasValue ? new FaceProperties(material.Value) : f.properties);
            op.Commit();
            result.RecalcBounds();
            return result;
        }

        private static List<FaceHit> ApplyMeshMotion(List<FaceHit> targets, Matrix4x4 motion, Quaternion worldTurn,
            bool clone, bool keepSelection)
        {
            var widget = targets[0].Widget;
            var canvas = widget.Canvas;
            var indices = keepSelection ? new List<int>(targets.Count) : null;
            var owner = keepSelection ? ModelWidget.LayerBlocksModel(canvas) : null;
            bool changed = widget.EditBlocksMeshes(doc =>
            {
                var meshes = new List<MMesh>(doc.meshes);
                var origin = meshes.Aggregate(Vector3.zero, (sum, m) => sum + m.offset) / meshes.Count;
                int nextId = meshes.Max(m => m.id) + 1, nextGroup = meshes.Max(m => m.groupId) + 1;
                var groups = new Dictionary<int, int>();
                foreach (var h in targets)
                {
                    var frame = h.LocalToWorld * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS);
                    var local = frame.inverse * motion * frame;
                    var mesh = h.Mesh;
                    var offset = clone ? origin : mesh.offset;
                    int group = mesh.groupId;
                    if (clone && group != MMesh.GROUP_NONE)
                    {
                        if (!groups.TryGetValue(group, out int copy)) groups[group] = copy = nextGroup++;
                        group = copy;
                    }
                    local = Matrix4x4.Translate(Quaternion.Inverse(mesh.rotation) * (mesh.offset - offset)) * local;
                    // Retain the moved mesh's own axes for subsequent snaps and native saves.
                    // Offset remains fixed for the importer's origin convention.
                    // Conjugate through the full frame so mirrored widgets and paired OBJ
                    // coordinates rotate about the same axes as their visible geometry.
                    var localTurn = (frame.inverse * Matrix4x4.Rotate(worldTurn) * frame).rotation;
                    local = Matrix4x4.Rotate(Quaternion.Inverse(localTurn)) * local;
                    var result = TransformMesh(mesh, local, clone ? nextId++ : mesh.id, group, offset, mesh.rotation * localTurn);
                    int index = clone ? meshes.Count : meshes.IndexOf(mesh);
                    if (clone) meshes.Add(result);
                    else meshes[index] = result;
                    indices?.Add(index);
                }
                if (keepSelection && owner != null && owner != widget)
                {
                    // Absorbing another model appends visible parts in document order,
                    // skipping erased placeholders and assigning fresh mesh IDs.
                    int slot = owner.EditableBlocksDocument.meshes.Count;
                    var remap = new int[meshes.Count];
                    for (int i = 0; i < meshes.Count; i++)
                        if (meshes[i].faceCount > 0) remap[i] = slot++;
                    for (int i = 0; i < indices.Count; i++) indices[i] = remap[indices[i]];
                }
                return meshes;
            });
            if (!keepSelection || !changed) return null;

            // The edit can replace the owning widget, the part transforms and the meshes.
            owner = ModelWidget.LayerBlocksModel(canvas);
            if (owner == null) return null;
            var parts = new Dictionary<int, Transform>();
            foreach (var filter in owner.GetMeshes())
                if (filter.TryGetComponent(out BlocksMeshPart part)) parts[part.DocumentIndex] = filter.transform;
            var selection = new List<FaceHit>(targets.Count);
            foreach (int index in indices)
            {
                if (!parts.TryGetValue(index, out var partTransform)) return null;
                var mesh = owner.EditableBlocksDocument.meshes[index];
                selection.Add(new FaceHit
                {
                    Widget = owner, Mesh = mesh, Face = mesh.GetFaces().First(),
                    Part = partTransform, LocalToWorld = partTransform.localToWorldMatrix
                });
            }
            return selection;
        }
    }
}
