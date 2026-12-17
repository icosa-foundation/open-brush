// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.csg;
using com.google.apps.peltzer.client.model.export;
using TiltBrush.MeshEditing;
using UnityEngine;
using Operation = com.google.apps.peltzer.client.model.csg.CsgOperations.CsgOperation;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private static readonly Operation[] BooleanModes =
            { Operation.SUBTRACT, Operation.INTERSECT, Operation.UNION, Operation.SPLIT, Operation.PAINT_INTERSECT };
        private int m_BooleanMode;
        private MMesh m_Cutter;
        private float m_CutterScale = 1;
        private struct BooleanCandidate
        {
            public ModelWidget Widget;
            public MMesh Part;
            public PeltzerFile Document;
            public Matrix4x4 PartFrame, ModelFrame, CutterInModel;
            public float Distance;
            public int Order;
        }

        private readonly List<BooleanCandidate> m_BooleanCandidates = new();
        private readonly List<BooleanCandidate> m_CheckedCandidates = new();
        private int m_OverlapIndex = -1;
        private float m_NextOverlapCheck;
        private Operation m_CheckedOperation;
        private Color32 m_CheckedColor;
        private PeltzerMaterial m_CutterMaterial;
        private PeltzerFile m_CutterMaterialSource;
        private List<MMesh> m_BooleanResult;
        private readonly BlocksResultPreview m_BooleanPreview = new();
        private Material m_BooleanTargetMaterial;

        private static readonly string[] BooleanNames = { "Subtract", "Intersect", "Union", "Split", "Paint overlap" };

        internal void SetBooleanShape(int preset)
        {
            ClearBooleanPreview();
            var poly = EditableModelManager.Evaluate(ProceduralShapes.CreateRecipe(preset));
            m_Cutter = EditableModelWidget.BuildBlocksMesh(poly, Vector3.one, 0);
            m_CutterScale = 1;
            ClearMoveSnap();
        }

        private static Bounds TransformBounds(Bounds bounds, Matrix4x4 frame)
        {
            var x = frame.MultiplyVector(Vector3.right * bounds.extents.x);
            var y = frame.MultiplyVector(Vector3.up * bounds.extents.y);
            var z = frame.MultiplyVector(Vector3.forward * bounds.extents.z);
            return new Bounds(frame.MultiplyPoint3x4(bounds.center), 2 * new Vector3(
                Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x), Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
                Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z)));
        }

        private static void ShowCutterHint()
        {
            OutputWindowScript.m_Instance?.CreateInfoCardAtController(InputManager.ControllerName.Brush,
                "Move the cutter inside a Blocks mesh or shape on the active layer.");
        }

        private void UpdateBoolean(Ray ray, Quaternion rotation, bool down, bool desktop)
        {
            if (m_Cutter == null) SetBooleanShape(0);
            m_CutterScale = Mathf.Clamp(m_CutterScale * Mathf.Pow(1.2f, StickStep(desktop).y), 0.05f, 20);
            var center = desktop && FindTarget(ray, true, false, out var surface) ? surface.Point :
                ray.GetPoint((desktop ? 0.6f : 0.08f) * App.METERS_TO_UNITS);
            var size = m_Cutter.localBounds.size;
            float scale = 0.15f * App.METERS_TO_UNITS * App.Scene.ActiveCanvas.Pose.scale * m_CutterScale /
                Mathf.Max(size.x, size.y, size.z);
            var frame = Matrix4x4.TRS(center, rotation, Vector3.one * scale) *
                Matrix4x4.Translate(-m_Cutter.localBounds.center);
            BeginOutline(0, false);
            if (!UpdatePlacementSnap(m_Cutter, null, frame, MoveSnapPressure(desktop), false, desktop, out var correction))
            {
                ClearBooleanPreview();
                ClearMoveSnap();
                PreparePreviewLines(0, false);
                return;
            }
            frame = correction * frame;
            center = frame.MultiplyPoint3x4(m_Cutter.localBounds.center);
            DrawWire(m_Cutter, frame);
            var bounds = TransformBounds(m_Cutter.localBounds, frame);
            m_BooleanCandidates.Clear();
            foreach (var widget in WidgetManager.m_Instance.ModelWidgets.Concat(WidgetManager.m_Instance.EditableModelWidgets))
            {
                if (!CanTarget(widget, App.Scene.ActiveCanvas)) continue;
                foreach (var filter in widget.GetMeshes())
                {
                    var renderer = filter.GetComponent<Renderer>();
                    if (!renderer.gameObject.activeInHierarchy || !renderer.bounds.Intersects(bounds)) continue;
                    var shape = widget as EditableModelWidget;
                    var doc = shape != null ? shape.GetBlocksTopology() : widget.EditableBlocksDocument ?? widget.Model?.BlocksSource;
                    if (doc == null) continue;
                    MMesh mesh;
                    Matrix4x4 local;
                    if (shape != null) { mesh = doc.meshes[0]; local = shape.BlocksLocalToWorld; }
                    else if (filter.TryGetComponent(out BlocksMeshPart part))
                    {
                        mesh = doc.meshes[part.DocumentIndex];
                        local = filter.transform.localToWorldMatrix;
                    }
                    else continue;
                    var partFrame = local * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS);
                    var modelFrame = partFrame * mesh.GetTransform().inverse;
                    m_BooleanCandidates.Add(new BooleanCandidate
                    {
                        Widget = widget, Part = mesh, Document = doc,
                        PartFrame = partFrame, ModelFrame = modelFrame, CutterInModel = modelFrame.inverse * frame,
                        Distance = renderer.bounds.SqrDistance(center), Order = m_BooleanCandidates.Count
                    });
                }
            }
            if (m_BooleanCandidates.Count == 0)
            {
                ClearBooleanPreview();
                if (down) ShowCutterHint();
                return;
            }
            try
            {
                // Bounds only establish search order. A nearer bounding box may
                // surround empty space, especially in a multi-part Blocks layer.
                m_BooleanCandidates.Sort((a, b) => a.Distance == b.Distance
                    ? a.Order.CompareTo(b.Order) : a.Distance.CompareTo(b.Distance));
                var operation = BooleanModes[m_BooleanMode];
                Color32 color = App.BrushColor.CurrentColor;
                if (NeedsBooleanCheck(operation, color, down))
                {
                    ResetBooleanCheck();
                    if (!color.Equals(m_CheckedColor)) m_CutterMaterialSource = null;
                    m_CheckedOperation = operation;
                    m_CheckedColor = color;
                    m_NextOverlapCheck = Time.unscaledTime + 0.1f;
                    PeltzerFile cutterDocument = null;
                    Matrix4x4 cutterFrame = default;
                    MMesh cutter = null;
                    for (int i = 0; i < m_BooleanCandidates.Count; i++)
                    {
                        var candidate = m_BooleanCandidates[i];
                        m_CheckedCandidates.Add(candidate);
                        if (candidate.Document != cutterDocument || !candidate.CutterInModel.Equals(cutterFrame))
                        {
                            cutterDocument = candidate.Document;
                            cutterFrame = candidate.CutterInModel;
                            // Resolving a new paint ID can visit every face. Moving the
                            // cutter alone changes neither color nor document revision.
                            if (m_CutterMaterialSource != cutterDocument)
                            {
                                m_CutterMaterial = BlocksModelImporter.PaintMaterial(cutterDocument, color);
                                m_CutterMaterialSource = cutterDocument;
                            }
                            cutter = m_Cutter.CloneTransformed(cutterFrame, 0, MMesh.GROUP_NONE,
                                Vector3.zero, Quaternion.identity, _ => m_CutterMaterial.materialId);
                        }
                        var overlap = BooleanOverlap(candidate.Part, cutter);
                        if (overlap == null) continue;
                        m_OverlapIndex = i;
                        m_BooleanResult = EvaluateBoolean(candidate.Document, candidate.Part, cutter, operation, overlap);
                        if (!down && m_BooleanResult != null)
                            m_BooleanPreview.Build(candidate.Widget, candidate.Document, m_BooleanResult, m_CutterMaterial,
                                operation == Operation.SPLIT);
                        break;
                    }
                    if (m_BooleanResult == null) m_BooleanPreview.Clear();
                }
                var selected = m_BooleanCandidates[Math.Max(0, m_OverlapIndex)];
                if (down)
                {
                    bool overlaps = m_OverlapIndex >= 0;
                    var result = m_BooleanResult;
                    var material = m_CutterMaterial;
                    ClearBooleanPreview();
                    if (!overlaps) ShowCutterHint();
                    else if (result == null) OutputWindowScript.Error("No valid Boolean result at this cutter position.");
                    else if (selected.Widget.EditBlocksMeshes(
                        source => source == selected.Document ? result : null, material))
                        InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
                }
                else if (m_BooleanResult != null) m_BooleanPreview.Draw(selected.ModelFrame);
                else
                {
                    if (m_BooleanTargetMaterial == null)
                        m_BooleanTargetMaterial = new Material(m_Material) { color = new Color(1, 0.65f, 0.2f) };
                    DrawWire(selected.Part, selected.PartFrame, m_BooleanTargetMaterial);
                }
            }
            catch (Exception ex)
            {
                ClearBooleanPreview();
                Debug.LogWarning($"[BlocksBoolean] Rejected operation: {ex.Message}");
                if (down) OutputWindowScript.Error("Could not apply the Boolean operation to this geometry.");
            }
            finally
            {
                m_BooleanCandidates.Clear();
            }
        }

        private bool NeedsBooleanCheck(Operation operation, Color32 color, bool down)
        {
            // Only candidates up to the first real hit can influence the result.
            // Throttle moving previews, but always check the exact pose on apply.
            if (operation != m_CheckedOperation || !color.Equals(m_CheckedColor) ||
                m_CheckedCandidates.Count == 0 || m_CheckedCandidates.Count > m_BooleanCandidates.Count ||
                (m_OverlapIndex < 0 && m_CheckedCandidates.Count != m_BooleanCandidates.Count)) return true;
            for (int i = 0; i < m_CheckedCandidates.Count; i++)
            {
                var previous = m_CheckedCandidates[i];
                var current = m_BooleanCandidates[i];
                if (previous.Widget != current.Widget || previous.Part != current.Part ||
                    previous.Document != current.Document) return true;
                if ((down || Time.unscaledTime >= m_NextOverlapCheck) &&
                    !previous.CutterInModel.Equals(current.CutterInModel)) return true;
            }
            return false;
        }

        private static List<MMesh> BooleanOverlap(MMesh target, MMesh cutter)
        {
            if (!target.bounds.Intersects(cutter.bounds)) return null;
            var pieces = CsgOperations.DoCsgOperation(target, cutter, Operation.INTERSECT);
            foreach (var overlap in pieces)
            {
                var center = overlap.localBounds.center;
                double volume = 0;
                foreach (var face in overlap.GetFaces())
                {
                    foreach (var triangle in face.GetTriangulation(overlap))
                    {
                        var a = overlap.VertexPositionInMeshCoords(triangle.vertId0) - center;
                        var b = overlap.VertexPositionInMeshCoords(triangle.vertId1) - center;
                        var c = overlap.VertexPositionInMeshCoords(triangle.vertId2) - center;
                        volume += MeshMath.SignedSixVolume(a, b, c);
                    }
                }
                double radius = overlap.localBounds.extents.magnitude;
                if (System.Math.Abs(volume) > radius * radius * radius * 1e-7) return pieces;
            }
            return null;
        }

        private void ClearBooleanPreview()
        {
            m_BooleanPreview.Clear();
            m_CutterMaterialSource = null;
            m_CutterMaterial = null;
            ResetBooleanCheck();
        }

        private void ResetBooleanCheck()
        {
            m_BooleanResult = null;
            m_CheckedCandidates.Clear();
            m_OverlapIndex = -1;
        }

        private static List<MMesh> EvaluateBoolean(PeltzerFile source, MMesh confirmedPart, MMesh cutter,
            Operation operation, List<MMesh> confirmedOverlap)
        {
            var meshes = new List<MMesh>(source.meshes);
            var origin = source.GetModelOrigin();
            int nextId = meshes.Max(m => m.id) + 1;
            var targets = new List<(int index, List<MMesh> overlap)>();
            for (int i = 0; i < meshes.Count; i++)
            {
                var part = meshes[i];
                if (part.faceCount == 0) continue;
                var overlap = part == confirmedPart ? confirmedOverlap : BooleanOverlap(part, cutter);
                if (overlap != null)
                    targets.Add((i, operation == Operation.INTERSECT || operation == Operation.SPLIT ? overlap : null));
            }
            if (targets.Count == 0) return null;
            // The accumulator is placed only once even if the cutter touches several meshes.
            var union = cutter;
            foreach (var (index, overlap) in targets)
            {
                var target = meshes[index];
                var pieces = operation switch
                {
                    Operation.INTERSECT => overlap,
                    Operation.SPLIT => CsgOperations.Split(target, cutter, overlap),
                    Operation.UNION => CsgOperations.DoCsgOperation(target, union, operation),
                    _ => CsgOperations.DoCsgOperation(target, cutter, operation)
                };
                if (operation == Operation.UNION)
                {
                    if (pieces.Count != 1) return null;
                    union = pieces[0];
                    pieces.Clear();
                    if (index == targets[targets.Count - 1].index) pieces.Add(union);
                }
                if (pieces.Count == 0)
                    meshes[index] = new MMesh(target.id, target.offset, target.rotation, new Dictionary<int, Vertex>(),
                        new Dictionary<int, Face>(), target.groupId, target.remixIds);
                for (int i = 0; i < pieces.Count; i++)
                {
                    var piece = pieces[i];
                    if (piece.SerializationLimitError() != null) return null;
                    var offset = i == 0 ? target.offset : origin;
                    var frame = Matrix4x4.TRS(offset, target.rotation, Vector3.one).inverse * piece.GetTransform();
                    var result = piece.CloneTransformed(frame, i == 0 ? target.id : nextId++, target.groupId, offset, target.rotation);
                    if (i == 0) meshes[index] = result;
                    else meshes.Add(result);
                }
            }
            return meshes;
        }
    }
}
