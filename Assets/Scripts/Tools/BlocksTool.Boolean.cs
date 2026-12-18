// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.csg;
using com.google.apps.peltzer.client.model.export;
using com.google.apps.peltzer.client.serialization;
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
        private int m_CutterScaleSteps;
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
        private int m_BooleanTargetIndex = -1;
        private float m_NextOverlapCheck;
        private Operation m_CheckedOperation;
        private Color32 m_CheckedColor;
        private BlocksMaterialChoice m_CheckedMaterial;
        private PeltzerMaterial m_CutterMaterial;
        private PeltzerFile m_CutterMaterialSource;
        private List<MMesh> m_BooleanResult;
        private bool m_PaintUnchanged;
        private string m_BooleanFailure;
        private readonly BlocksResultPreview m_BooleanPreview = new();
        private Material m_BooleanTargetMaterial;
        private readonly List<MMesh> m_SubtractedParts = new();

        private static readonly string[] BooleanNames = { "Subtract", "Intersect", "Union", "Split", "Paint overlap" };

        internal void SetBooleanShape(int preset)
        {
            ClearBooleanPreview();
            var poly = EditableModelManager.Evaluate(ProceduralShapes.CreateRecipe(preset));
            m_Cutter = EditableModelWidget.BuildBlocksMesh(poly, Vector3.one, 0);
            m_CutterScaleSteps = 0;
            m_ScaleRepeat = 0;
            ClearMoveSnap();
        }

        private static void ShowCutterHint()
        {
            OutputWindowScript.m_Instance?.CreateInfoCardAtController(InputManager.ControllerName.Brush,
                "Move the cutter inside a Blocks mesh or shape on the active layer.");
        }

        private void UpdateBoolean(Ray ray, Quaternion rotation, bool down, bool held, bool desktop)
        {
            if (m_Cutter == null) SetBooleanShape(0);
            int previousScale = m_CutterScaleSteps;
            bool wasLocked = m_SnapLocked;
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
            float cutterScale = StepScale(ref m_CutterScaleSteps, step);
            if (!desktop && previousScale != m_CutterScaleSteps)
                InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
            var center = desktop && FindTarget(ray, true, false, out var surface) ? surface.Point :
                ray.GetPoint((desktop ? 0.6f : 0.08f) * App.METERS_TO_UNITS);
            var size = m_Cutter.localBounds.size;
            float scale = 0.15f * App.METERS_TO_UNITS * App.Scene.ActiveCanvas.Pose.scale * cutterScale /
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
            var bounds = BlocksSnapGeometry.TransformBounds(m_Cutter.localBounds, frame);
            m_BooleanCandidates.Clear();
            foreach (var part in TargetParts())
            {
                if (!part.Bounds.Intersects(bounds) || !part.Resolve(out var hit, out var document)) continue;
                var modelFrame = hit.NativeModelToWorld;
                m_BooleanCandidates.Add(new BooleanCandidate
                {
                    Widget = hit.Widget, Part = hit.Mesh, Document = document,
                    PartFrame = hit.NativeMeshToWorld, ModelFrame = modelFrame, CutterInModel = modelFrame.inverse * frame,
                    Distance = part.Bounds.SqrDistance(center), Order = m_BooleanCandidates.Count
                });
            }
            if (m_BooleanCandidates.Count == 0)
            {
                ClearBooleanPreview(keepBuffers: true);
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
                // A discrete size or lock change should update the cut at the
                // same time as the wireframe, even inside the motion throttle.
                bool immediate = down || previousScale != m_CutterScaleSteps || wasLocked != m_SnapLocked;
                var choice = App.BrushColor.BlocksMaterial;
                bool materialChanged = choice != m_CheckedMaterial || !color.Equals(m_CheckedColor);
                if (materialChanged || NeedsBooleanCheck(operation, immediate))
                {
                    ResetBooleanCheck();
                    if (materialChanged) m_CutterMaterialSource = null;
                    m_CheckedOperation = operation;
                    m_CheckedColor = color;
                    m_CheckedMaterial = choice;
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
                                m_CutterMaterial = BlocksModelImporter.PaintMaterial(cutterDocument, color, choice: choice);
                                m_CutterMaterialSource = cutterDocument;
                            }
                            cutter = m_Cutter.CloneTransformed(cutterFrame, 0, MMesh.GROUP_NONE,
                                Vector3.zero, Quaternion.identity, _ => m_CutterMaterial.materialId);
                        }
                        try
                        {
                            var pieces = CsgOperations.ApplyIfOverlapping(candidate.Part, cutter, operation);
                            if (pieces == null) continue;
                            m_BooleanResult = EvaluateBoolean(candidate.Document, candidate.Part, cutter, operation, pieces,
                                out m_PaintUnchanged);
                        }
                        catch (InvalidOperationException ex)
                        {
                            // Cache a rejected pose just like a valid one. Never fall
                            // through to a different mesh behind an ambiguous cut.
                            m_BooleanFailure = ex.Message;
                        }
                        m_BooleanTargetIndex = i;
                        if (!down && m_BooleanResult != null)
                        {
                            m_BooleanPreview.Build(candidate.Widget, candidate.Document, m_BooleanResult, m_CutterMaterial,
                                operation == Operation.SPLIT);
                            // A fully consumed part has no replacement surface to preview.
                            if (operation == Operation.SUBTRACT)
                            {
                                var parts = candidate.Document.meshes;
                                for (int j = 0; j < parts.Count; j++)
                                    if (parts[j].faceCount > 0 && m_BooleanResult[j].faceCount == 0)
                                        m_SubtractedParts.Add(parts[j]);
                            }
                        }
                        break;
                    }
                    if (m_BooleanResult == null) m_BooleanPreview.ResetPieces();
                }
                var selected = m_BooleanCandidates[Math.Max(0, m_BooleanTargetIndex)];
                if (down)
                {
                    bool hasTarget = m_BooleanTargetIndex >= 0;
                    var result = m_BooleanResult;
                    var material = m_CutterMaterial;
                    bool unchanged = m_PaintUnchanged;
                    if (m_BooleanFailure != null) Debug.LogWarning($"[BlocksBoolean] Rejected operation: {m_BooleanFailure}");
                    ClearBooleanPreview();
                    if (!hasTarget) ShowCutterHint();
                    else if (unchanged)
                        OutputWindowScript.m_Instance?.CreateInfoCardAtController(InputManager.ControllerName.Brush,
                            "Move the cutter across a surface with a different material.");
                    else if (result == null)
                    {
                        SignalRejectedEdit();
                        OutputWindowScript.Error("No valid Boolean result at this cutter position.");
                    }
                    else if (selected.Widget.EditBlocksMeshes(
                        source => source == selected.Document ? result : null, material))
                    {
                        // The cutter remains active between presses. Drop replaced
                        // geometry now so the next sample can acquire a fresh lock.
                        if (m_HasSnapPreview && !RefreshSnapReference()) ClearMoveSnap();
                        else
                        {
                            var original = selected.Document.meshes;
                            for (int i = 0; i < original.Count; i++)
                                if (original[i] != result[i]) m_SnapGeometry.Remove(original[i]);
                        }
                        InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
                    }
                }
                else if (m_BooleanResult != null)
                {
                    m_BooleanPreview.Draw(selected.ModelFrame);
                    foreach (var part in m_SubtractedParts)
                        DrawBooleanTarget(part, selected.ModelFrame * part.GetTransform(), true);
                }
                else DrawBooleanTarget(selected.Part, selected.PartFrame, m_BooleanTargetIndex >= 0 && !m_PaintUnchanged);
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

        private void DrawBooleanTarget(MMesh part, Matrix4x4 frame, bool warning)
        {
            if (m_BooleanTargetMaterial == null) m_BooleanTargetMaterial = new Material(m_Material);
            m_BooleanTargetMaterial.color = warning ? Color.red : new Color(1, 0.65f, 0.2f);
            DrawWire(part, frame, m_BooleanTargetMaterial);
        }

        private bool NeedsBooleanCheck(Operation operation, bool immediate)
        {
            // Only candidates up to the first real hit can influence the result.
            // Throttle moving previews, but always check the exact pose on apply.
            if (operation != m_CheckedOperation ||
                m_CheckedCandidates.Count == 0 || m_CheckedCandidates.Count > m_BooleanCandidates.Count ||
                (m_BooleanTargetIndex < 0 && m_CheckedCandidates.Count != m_BooleanCandidates.Count)) return true;
            for (int i = 0; i < m_CheckedCandidates.Count; i++)
            {
                var previous = m_CheckedCandidates[i];
                var current = m_BooleanCandidates[i];
                if (previous.Widget != current.Widget || previous.Part != current.Part ||
                    previous.Document != current.Document) return true;
                if ((immediate || Time.unscaledTime >= m_NextOverlapCheck) &&
                    !previous.CutterInModel.Equals(current.CutterInModel)) return true;
            }
            return false;
        }

        private void ClearBooleanPreview(bool keepBuffers = false)
        {
            if (keepBuffers) m_BooleanPreview.ResetPieces();
            else m_BooleanPreview.Clear();
            m_CutterMaterialSource = null;
            m_CutterMaterial = null;
            ResetBooleanCheck();
        }

        private void ResetBooleanCheck()
        {
            m_BooleanResult = null;
            m_PaintUnchanged = false;
            m_BooleanFailure = null;
            m_CheckedCandidates.Clear();
            m_SubtractedParts.Clear();
            m_BooleanTargetIndex = -1;
        }

        private static List<MMesh> EvaluateBoolean(PeltzerFile source, MMesh confirmedPart, MMesh cutter,
            Operation operation, List<MMesh> confirmedPieces, out bool paintUnchanged)
        {
            paintUnchanged = false;
            bool painted = false;
            var meshes = new List<MMesh>(source.meshes);
            var origin = Vector3.zero;
            BlocksModelImporter.IdAllocator meshIds = null;
            var targets = new List<(int index, List<MMesh> pieces)>();
            for (int i = 0; i < meshes.Count; i++)
            {
                var part = meshes[i];
                if (part.faceCount == 0) continue;
                // Reuse the first union in document order. Later parts must overlap the
                // original cutter, even though we merge them into the growing union.
                bool accumulate = operation == Operation.UNION && targets.Count > 0;
                var pieces = part == confirmedPart ? confirmedPieces :
                    CsgOperations.ApplyIfOverlapping(part, cutter, accumulate ? Operation.INTERSECT : operation);
                if (pieces != null) targets.Add((i, accumulate ? null : pieces));
            }
            if (targets.Count == 0) return null;
            var union = cutter;
            foreach (var (index, prepared) in targets)
            {
                var target = meshes[index];
                var pieces = prepared ?? CsgOperations.DoCsgOperation(target, union, Operation.UNION);
                if (operation == Operation.PAINT_INTERSECT)
                {
                    if (pieces.Count != 1 || pieces[0].faceCount == 0) return null;
                    if (pieces[0] == target) continue;
                    painted = true;
                }
                if (operation == Operation.UNION)
                {
                    if (pieces.Count != 1) return null;
                    union = pieces[0];
                    if (index != targets[targets.Count - 1].index) pieces.Clear();
                }
                if (pieces.Count == 0)
                    meshes[index] = target.EmptyCopy();
                if (pieces.Count > 1)
                {
                    // Only additional pieces need fresh IDs and origin compensation.
                    // Reject an oversized split before showing an uncommittable cut.
                    if (meshes.Count + pieces.Count - 1 > SerializationConsts.MAX_MESHES_PER_FILE) return null;
                    if (meshIds == null)
                    {
                        origin = source.GetModelOrigin();
                        meshIds = BlocksModelImporter.MeshIds(source);
                    }
                }
                for (int i = 0; i < pieces.Count; i++)
                {
                    var piece = pieces[i];
                    if (piece.SerializationLimitError() != null) return null;
                    var offset = i == 0 ? target.offset : origin;
                    var frame = Matrix4x4.TRS(offset, target.rotation, Vector3.one).inverse * piece.GetTransform();
                    var result = piece.CloneTransformed(frame, i == 0 ? target.id : meshIds.Next(), target.groupId, offset, target.rotation);
                    if (i == 0) meshes[index] = result;
                    else meshes.Add(result);
                }
            }
            paintUnchanged = operation == Operation.PAINT_INTERSECT && !painted;
            return paintUnchanged ? null : meshes;
        }
    }
}
