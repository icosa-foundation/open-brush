// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using UnityEngine;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private bool m_Clone;
        private float m_MeshScale = 1;
        private Matrix4x4 m_Mirror = Matrix4x4.identity;
        private readonly Dictionary<MMesh, Mesh> m_Wires = new();

        private void ClearWireMeshes()
        {
            foreach (var mesh in m_Wires.Values) Destroy(mesh);
            m_Wires.Clear();
        }

        private void DrawWire(MMesh source, Matrix4x4 frame, Material material = null)
        {
            if (!m_Wires.TryGetValue(source, out var wire))
            {
                if (m_Wires.Count >= 32) ClearWireMeshes();
                var vertices = source.GetVertices().ToList();
                var indices = vertices.Select((v, i) => (v.id, i)).ToDictionary(v => v.id, v => v.i);
                var edges = new HashSet<(int, int)>();
                foreach (var f in source.GetFaces())
                    for (int i = 0; i < f.vertexIds.Count; i++)
                    {
                        int a = indices[f.vertexIds[i]], b = indices[f.vertexIds[(i + 1) % f.vertexIds.Count]];
                        edges.Add(a < b ? (a, b) : (b, a));
                    }
                wire = new Mesh { name = "Blocks wire preview", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                wire.SetVertices(vertices.Select(v => v.loc).ToList());
                wire.SetIndices(edges.SelectMany(e => new[] { e.Item1, e.Item2 }).ToArray(), MeshTopology.Lines, 0);
                m_Wires.Add(source, wire);
            }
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

        private void UpdateMeshMove(Ray ray, Quaternion rotation, bool down, bool held, bool desktop, Vector2 delta,
            float snapPressure)
        {
            if (m_Selection.Any(h => !Current(h))) { CancelGesture(); return; }
            FaceHit hover = default;
            bool found = !Dragging && FindTarget(ray, desktop, false, out hover);
            if (!Dragging && down && !found) { m_Selection.Clear(); m_Sweeping = true; }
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
            var targets = m_Selection.Count > 0 ? m_Selection : found ? MeshGroup(hover).ToList() : null;
            if (!desktop) ShowPoint(ray.origin);
            else if (found) ShowElement(hover, Matrix4x4.identity);
            else if (m_Outline != null) m_Outline.enabled = false;
            if (targets == null || targets.Count == 0) { PreparePreviewLines(0, true); return; }

            var step = StickStep(desktop);
            if (step.x < 0 && !Dragging && targets.Count > 1)
            {
                SetMeshGroup(targets);
                CancelGesture();
                return;
            }
            var points = TransformBounds(targets[0].Mesh.localBounds,
                targets[0].LocalToWorld * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS));
            for (int i = 1; i < targets.Count; i++)
                points.Encapsulate(TransformBounds(targets[i].Mesh.localBounds,
                    targets[i].LocalToWorld * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS)));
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
            var motion = Dragging ? DragMotion(ray, rotation, desktop, delta) : Matrix4x4.identity;
            motion *= Matrix4x4.Translate(points.center) * Matrix4x4.Scale(Vector3.one * m_MeshScale) *
                m_Mirror * Matrix4x4.Translate(-points.center);
            var worldTurn = Dragging && !desktop ? rotation * Quaternion.Inverse(m_StartRotation) : Quaternion.identity;
            if (Dragging && targets.Count == 1)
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
                m_SnapLocked = snapPressure >= (m_SnapLocked ? 0.70f : 0.85f) || (!held && m_SnapLocked);
                if (m_SnapLocked)
                {
                    var canvas = App.Scene.ActiveCanvas.transform;
                    var center = motion.MultiplyPoint3x4(points.center);
                    var local = canvas.InverseTransformPoint(center);
                    float grid = SelectionManager.m_Instance.ConfiguredSnappingGridSize;
                    if (grid > 0)
                    {
                        var snapped = new Vector3(Mathf.Round(local.x / grid), Mathf.Round(local.y / grid),
                            Mathf.Round(local.z / grid)) * grid;
                        motion = Matrix4x4.Translate(canvas.TransformPoint(snapped) - center) * motion;
                    }
                }
            }
            if ((Dragging && !held) || (!Dragging && (step.y != 0 || step.x > 0)))
            {
                if ((Dragging && m_Clone) || !motion.isIdentity)
                    ApplyMeshMotion(targets, motion, worldTurn, Dragging && m_Clone);
                m_MeshScale = 1;
                m_Mirror = Matrix4x4.identity;
                CancelGesture();
                return;
            }
            foreach (var h in targets)
                DrawWire(h.Mesh, motion * h.LocalToWorld * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS));
        }

        private static void SetMeshGroup(List<FaceHit> targets)
        {
            targets[0].Widget.EditBlocksMeshes(doc =>
            {
                int first = targets[0].Mesh.groupId;
                bool ungroup = first != MMesh.GROUP_NONE && targets.All(h => h.Mesh.groupId == first);
                int id = ungroup ? MMesh.GROUP_NONE : doc.meshes.Max(m => m.groupId) + 1;
                var result = new List<MMesh>(doc.meshes);
                foreach (var h in targets) result[result.IndexOf(h.Mesh)] = h.Mesh.CloneWithNewIdAndGroup(h.Mesh.id, id);
                return result;
            });
        }

        // Bake motion into native vertices. Keeping the mean mesh offset fixed preserves
        // the widget origin when the .blocks payload is embedded and subsequently imported.
        private static MMesh TransformMesh(MMesh source, Matrix4x4 motion, int id, int group, Vector3 offset,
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

        private static void ApplyMeshMotion(List<FaceHit> targets, Matrix4x4 motion, Quaternion worldTurn, bool clone)
        {
            targets[0].Widget.EditBlocksMeshes(doc =>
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
                    if (clone) meshes.Add(result);
                    else meshes[meshes.IndexOf(mesh)] = result;
                }
                return meshes;
            });
        }
    }
}
