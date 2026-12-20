// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.csg;
using com.google.apps.peltzer.client.model.export;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;
using Operation = com.google.apps.peltzer.client.model.csg.CsgOperations.CsgOperation;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private static readonly Operation[] BooleanModes =
            { Operation.SUBTRACT, Operation.INTERSECT, Operation.UNION, Operation.SPLIT, Operation.PAINT_INTERSECT };
        private int m_BooleanMode;
        private struct BooleanCandidate
        {
            public ModelWidget Widget;
            public MMesh Part;
            public PeltzerFile Document;
            public Matrix4x4 PartFrame, ModelFrame, CutterInModel;
            public float Distance;
            public int Pointer, Order;
            public Color32 Color;
        }

        // A layer can also contain untouched native imports. Each pointer picks
        // its first actual volume hit, then all cutters for that widget share a
        // single document revision, palette and replacement preview.
        private sealed class BooleanBatch
        {
            public readonly BlocksResultPreview Preview = new();
            public readonly List<BooleanCut> Cuts = new();
            public int Candidate;
            public ModelWidget Widget;
            public PeltzerFile Source;
            public PeltzerFile Result;
            public readonly List<MMesh> Consumed = new();
            public readonly List<ModelWidget> Absorbed = new();

            private int m_Pointer;
            private MMesh m_Cutter;
            private PeltzerMaterial m_Material;
            private HashSet<int> m_SourceIds, m_Reserved;

            public void Begin(int index, BooleanCandidate candidate, PeltzerFile combined = null)
            {
                Widget = candidate.Widget;
                var source = candidate.Document;
                if (Source != source || Absorbed.Count > 0) m_SourceIds = null;
                Source = source;
                Candidate = index;
                source = combined ?? source;
                Result = new PeltzerFile(source.metadata, source.zoomFactor, source.materials, source.meshes);
            }

            public void Reset()
            {
                Preview.ResetPieces();
                Consumed.Clear();
                if (Absorbed.Count > 0) m_SourceIds = null;
                Absorbed.Clear();
                Cuts.Clear();
                Widget = null;
                Result = null;
                m_Pointer = -1;
                m_Cutter = null;
                m_Material = null;
                m_Reserved = null;
            }

            public bool TryHit(BooleanCandidate candidate, MMesh shape, Operation operation)
            {
                if (m_Pointer != candidate.Pointer || m_Cutter == null)
                {
                    m_Pointer = candidate.Pointer;
                    // Reserving a custom colour can visit every face. Reuse the
                    // source IDs while the controller moves over the same model.
                    m_Reserved ??= m_SourceIds;
                    m_Material = BlocksModelImporter.PaintMaterial(Result, candidate.Color, ref m_Reserved,
                        App.BrushColor.BlocksMaterial, App.BrushColor.BlocksFinish);
                    m_SourceIds ??= m_Reserved;
                    m_Cutter = shape.CloneTransformed(candidate.CutterInModel, 0, MMesh.GROUP_NONE,
                        Vector3.zero, Quaternion.identity, _ => m_Material.materialId);
                    foreach (var cut in Cuts)
                        if (SameCutter(cut.Cutter, m_Cutter)) return true;
                }
                List<MMesh> pieces = null;
                if (operation != Operation.UNION)
                {
                    pieces = CsgOperations.ApplyIfOverlapping(candidate.Part, m_Cutter, operation);
                    if (pieces == null) return false;
                }
                Cuts.Add(new BooleanCut(m_Cutter, candidate.Part, pieces));
                int id = m_Material.materialId;
                if (!Result.materials.Exists(m => m.materialId == id))
                {
                    if (Result.materials == Source.materials)
                        Result.materials = new List<PeltzerMaterial>(Source.materials);
                    Result.materials.Add(m_Material);
                    if (m_Reserved != null)
                    {
                        if (m_Reserved == m_SourceIds) m_Reserved = new HashSet<int>(m_SourceIds);
                        m_Reserved.Add(id);
                    }
                }
                return true;
            }
        }

        private readonly List<BooleanBatch> m_BooleanBatches = new();
        private readonly List<(Matrix4x4 frame, Bounds bounds, Color32 color)> m_Cutters = new();
        private readonly List<BooleanCandidate> m_BooleanCandidates = new();
        private readonly List<BooleanCandidate> m_CheckedCandidates = new();
        private int m_BooleanBatchCount;
        private int m_BooleanTargetIndex = -1;
        private float m_NextOverlapCheck;
        private Operation m_CheckedOperation;
        private int m_CheckedPaintRevision;
        private bool m_PaintUnchanged;
        private string m_BooleanFailure;
        private Material m_BooleanTargetMaterial;
        private Vector3 m_CheckedProfileExpansion;

        // Throttling limits how often we rebuild, not the stall from a single
        // synchronous rebuild. Remember a slow set of overlapping parts for
        // this tool session, even across a brief miss or a trigger press.
        private sealed class BooleanPreviewBudget
        {
            private const double Milliseconds = 5;
            // Preview heuristics only. Count input geometry for each potential
            // Boolean and use face pairs to catch two moderately detailed inputs.
            private const int MaxFaces = 256;
            private const int MaxVertices = 512;
            private const int MaxTotalFacesAndVertices = 1024;
            private const int MaxFacePairs = 8192;
            private const int MaxActiveCutters = 32;
            private readonly Dictionary<int, Bounds> m_ActiveCutters = new();
            private int m_TotalGeometry, m_FacePairs;
            private readonly HashSet<(ModelWidget, int)> m_Overlaps = new();
            private readonly HashSet<(ModelWidget, int)> m_SlowParts = new();
            private MMesh m_Shape;
            private Operation m_Operation;
            private int m_Pointers;
            private bool m_SlowEmpty;

            public void Clear()
            {
                m_Shape = null;
                m_Overlaps.Clear();
                m_SlowParts.Clear();
                m_SlowEmpty = false;
            }

            public void Begin(MMesh shape, Operation operation, int pointers)
            {
                if (shape != m_Shape || operation != m_Operation || pointers < m_Pointers) Clear();
                m_Shape = shape;
                m_Operation = operation;
                m_Pointers = pointers;
                m_Overlaps.Clear();
                m_ActiveCutters.Clear();
                m_TotalGeometry = m_FacePairs = 0;
            }

            public static bool FitsMesh(MMesh mesh) =>
                mesh.faceCount <= MaxFaces && mesh.vertexCount <= MaxVertices;

            private bool CountPair(MMesh other)
            {
                m_TotalGeometry += other.faceCount + other.vertexCount + m_Shape.faceCount + m_Shape.vertexCount;
                m_FacePairs += other.faceCount * m_Shape.faceCount;
                return m_TotalGeometry <= MaxTotalFacesAndVertices && m_FacePairs <= MaxFacePairs;
            }

            // Union places even the cutters in empty space. For the other modes
            // only consider pointers whose bounds meet an editable part.
            public bool TryIncludeCutter(int pointer, Bounds bounds)
            {
                if (m_ActiveCutters.ContainsKey(pointer)) return true;
                if (m_ActiveCutters.Count >= MaxActiveCutters) return false;
                if (m_Operation == Operation.UNION)
                {
                    m_TotalGeometry += m_Shape.faceCount + m_Shape.vertexCount;
                    if (m_TotalGeometry > MaxTotalFacesAndVertices) return false;
                }
                // Bound the pair scan even for very large custom mirror sets.
                foreach (var previous in m_ActiveCutters.Values)
                    if (bounds.Intersects(previous) && !CountPair(m_Shape)) return false;
                m_ActiveCutters.Add(pointer, bounds);
                return true;
            }

            public bool TryIncludeTarget(FaceHit hit, int pointer, Bounds cutter)
            {
                if (!FitsMesh(hit.Mesh) || !CountPair(hit.Mesh)) return false;
                m_Overlaps.Add((hit.Widget, hit.Mesh.id));
                return m_Operation == Operation.UNION || m_Pointers == 1 || TryIncludeCutter(pointer, cutter);
            }

            // A new target or fewer overlapping parts can be cheaper. Reordering
            // pointers or touching an extra part cannot force a retry on its own.
            public bool CuttersOnly => m_Overlaps.Count == 0 ? m_SlowEmpty :
                m_SlowParts.Count > 0 && m_SlowParts.IsSubsetOf(m_Overlaps);

            public static bool Expired(long start) =>
                (Stopwatch.GetTimestamp() - start) * 1000.0 > Milliseconds * Stopwatch.Frequency;

            public void RememberSlowPreview()
            {
                // Union can also be expensive in empty space if cutters overlap.
                if (m_Overlaps.Count == 0) m_SlowEmpty = true;
                else
                {
                    m_SlowParts.Clear();
                    m_SlowParts.UnionWith(m_Overlaps);
                }
            }
        }

        private readonly BooleanPreviewBudget m_BooleanBudget = new();

        private string BooleanIcon => BooleanModes[m_BooleanMode] switch
        {
            Operation.SUBTRACT => ModeIcons + "Subtract",
            Operation.INTERSECT => ModeIcons + "Intersect",
            Operation.UNION => ModeIcons + "Union",
            Operation.SPLIT => ModeIcons + "Split",
            Operation.PAINT_INTERSECT => ModeIcons + "PaintOverlap",
            _ => null
        };

        private static void ShowCutterHint()
        {
            OutputWindowScript.m_Instance?.CreateInfoCardAtController(InputManager.ControllerName.Brush,
                "Move the cutter inside a Blocks mesh on the active layer.");
        }

        private void UpdateBoolean(Matrix4x4 frame, bool commit, bool immediate)
        {
            var operation = BooleanModes[m_BooleanMode];
            bool union = operation == Operation.UNION;
            var owner = union ? ModelWidget.LayerBlocksModel(App.Scene.ActiveCanvas) : null;
            var localBounds = PlacementBounds;
            m_BooleanBudget.Begin(ShapeMesh, operation, m_SymmetryMatrices.Count);
            m_Cutters.Clear();
            for (int i = 0; i < m_SymmetryMatrices.Count; ++i)
            {
                var pose = m_SymmetryMatrices[i] * frame;
                DrawWire(ShapeMesh, pose);
                m_Cutters.Add((pose, BlocksSnapGeometry.TransformBounds(localBounds, pose), PointerPaint(i)));
            }
            m_BooleanCandidates.Clear();
            try
            {
                if (!CollectBooleanCandidates(owner, union, commit))
                {
                    ShowBooleanCutters();
                    return;
                }
                if (!union && m_BooleanCandidates.Count == 0)
                {
                    ClearBooleanPreview(keepBuffers: true);
                    if (commit) ShowCutterHint();
                    return;
                }
                if (!commit && m_BooleanBudget.CuttersOnly)
                {
                    ShowBooleanCutters();
                    return;
                }
                m_BooleanCandidates.Sort((a, b) =>
                {
                    if (a.Pointer != b.Pointer) return a.Pointer.CompareTo(b.Pointer);
                    return a.Distance == b.Distance ? a.Order.CompareTo(b.Order) : a.Distance.CompareTo(b.Distance);
                });
                if (union)
                {
                    if (owner != null && !CanTarget(owner, App.Scene.ActiveCanvas))
                    {
                        ClearBooleanPreview(keepBuffers: true);
                        if (commit) OutputWindowScript.Error(owner.ShapePlacementIssue(App.Scene.ActiveCanvas, 0));
                        return;
                    }
                    AddUnionPlacements(frame, owner);
                }
                if (NeedsBooleanCheck(operation, immediate))
                {
                    long start = Stopwatch.GetTimestamp();
                    try { CheckBoolean(operation, commit, start); }
                    catch (InvalidOperationException ex)
                    {
                        // Never silently fall through an ambiguous cut to a model behind it.
                        m_BooleanFailure = ex.Message;
                    }
                    if (!commit && BooleanPreviewBudget.Expired(start))
                    {
                        m_BooleanBudget.RememberSlowPreview();
                        ShowBooleanCutters();
                        return;
                    }
                }
                var selected = m_BooleanCandidates[Math.Max(0, m_BooleanTargetIndex)];
                if (commit)
                {
                    if (m_BooleanFailure != null)
                    {
                        Debug.LogWarning($"[BlocksBoolean] Rejected operation: {m_BooleanFailure}");
                        SignalRejectedEdit();
                        OutputWindowScript.Error("No valid Boolean result at this cutter position.");
                    }
                    else if (m_BooleanTargetIndex < 0) ShowCutterHint();
                    else if (m_PaintUnchanged)
                        OutputWindowScript.m_Instance?.CreateInfoCardAtController(InputManager.ControllerName.Brush,
                            "Move the cutter across a surface with a different material.");
                    else CommitBoolean();
                    ClearBooleanPreview();
                }
                else if (m_BooleanFailure != null || m_BooleanTargetIndex < 0 || m_PaintUnchanged)
                    DrawBooleanTarget(selected.Part ?? ShapeMesh, selected.Part == null ? frame : selected.PartFrame,
                        m_BooleanFailure != null);
                else
                {
                    for (int i = 0; i < m_BooleanBatchCount; ++i)
                    {
                        var batch = m_BooleanBatches[i];
                        if (batch.Result == null) continue;
                        var modelFrame = m_BooleanCandidates[batch.Candidate].ModelFrame;
                        batch.Preview.Draw(modelFrame);
                        foreach (var part in batch.Consumed)
                            DrawBooleanTarget(part, modelFrame * part.GetTransform(), true);
                    }
                }
            }
            catch (Exception ex)
            {
                ClearBooleanPreview();
                Debug.LogWarning($"[BlocksBoolean] Rejected operation: {ex.Message}");
                if (commit) OutputWindowScript.Error("Could not apply the Boolean operation to this geometry.");
            }
            finally
            {
                m_BooleanCandidates.Clear();
            }
        }

        private bool CollectBooleanCandidates(ModelWidget owner, bool union, bool commit)
        {
            // A predicted overrun applies to this pose only. The timed fallback
            // remembers actual slow calculations separately.
            if (!commit)
            {
                if (!BooleanPreviewBudget.FitsMesh(ShapeMesh)) return false;
                if (union)
                    for (int i = 0; i < m_Cutters.Count; ++i)
                        if (!m_BooleanBudget.TryIncludeCutter(i, m_Cutters[i].bounds)) return false;
            }
            foreach (var part in TargetParts())
            {
                FaceHit hit = default;
                PeltzerFile document = null;
                for (int i = 0; i < m_Cutters.Count; ++i)
                {
                    var cutter = m_Cutters[i];
                    if (!part.Bounds.Intersects(cutter.bounds)) continue;
                    if (document == null && !part.Resolve(out hit, out document)) break;
                    if (!commit && !m_BooleanBudget.TryIncludeTarget(hit, i, cutter.bounds)) return false;
                    // Union evaluates the entire layer document once, including
                    // cutters outside its bounds. Only imports need picking.
                    if (union && hit.Widget == owner)
                    {
                        if (commit) break;
                        continue;
                    }
                    var modelFrame = hit.NativeModelToWorld;
                    m_BooleanCandidates.Add(new BooleanCandidate
                    {
                        Widget = hit.Widget, Part = hit.Mesh, Document = document,
                        PartFrame = hit.NativeMeshToWorld, ModelFrame = modelFrame,
                        Pointer = i, Color = cutter.color, CutterInModel = modelFrame.inverse * cutter.frame,
                        Distance = part.Bounds.SqrDistance(cutter.bounds.center), Order = m_BooleanCandidates.Count
                    });
                }
            }
            return true;
        }

        private void ShowBooleanCutters()
        {
            // Reset restores hidden renderers and invalidates the cached result.
            // The wireframes already follow the live pointer poses above.
            if (m_CheckedCandidates.Count > 0) ClearBooleanPreview(keepBuffers: true);
            foreach (var cutter in m_Cutters) DrawPlacementSurface(cutter.frame, cutter.color, false);
        }

        private void CheckBoolean(Operation operation, bool commit, long start)
        {
            ResetBooleanCheck();
            m_CheckedCandidates.AddRange(m_BooleanCandidates);
            m_CheckedOperation = operation;
            m_CheckedProfileExpansion = m_ProfileExpansion;
            m_CheckedPaintRevision = App.BrushColor.BlocksPaintRevision;
            m_NextOverlapCheck = Time.unscaledTime + 0.1f;
            var shape = PlacementGeometry();
            if (operation == Operation.UNION) CollectUnion(shape);
            else CollectBooleanHits(shape, operation);
            // Stop between stages if picking already consumed the preview budget.
            // The caller discards partial results. Commits always run to completion.
            if (!commit && BooleanPreviewBudget.Expired(start)) return;

            m_PaintUnchanged = operation == Operation.PAINT_INTERSECT;
            for (int i = 0; i < m_BooleanBatchCount; ++i)
            {
                var batch = m_BooleanBatches[i];
                if (batch.Cuts.Count == 0) { batch.Result = null; continue; }
                var source = batch.Source;
                var result = batch.Result;
                result.meshes = EvaluateBoolean(result, batch.Cuts, operation, out bool unchanged);
                if (unchanged) { batch.Result = null; continue; }
                if (result.meshes == null) throw new InvalidOperationException("Invalid Boolean geometry or size limit.");
                m_PaintUnchanged = false;
                if (result.materials != source.materials)
                    ModelWidget.PruneUnusedBlocksMaterials(result.materials, result.meshes);
                if (commit) continue;
                if (BooleanPreviewBudget.Expired(start)) return;
                if (batch.Widget == null) batch.Preview.BuildPlacement(result, gameObject.layer);
                else batch.Preview.Build(batch.Widget, source, result.meshes,
                    distinguishSplit: operation == Operation.SPLIT, palette: result.materials);
                foreach (var import in batch.Absorbed) batch.Preview.HideImport(import);
                if (operation == Operation.SUBTRACT)
                    for (int j = 0; j < source.meshes.Count; ++j)
                        if (source.meshes[j].faceCount > 0 && result.meshes[j].faceCount == 0)
                            batch.Consumed.Add(source.meshes[j]);
            }
        }

        private void CollectBooleanHits(MMesh shape, Operation operation)
        {
            int hitPointer = -1;
            for (int i = 0; i < m_BooleanCandidates.Count; ++i)
            {
                var candidate = m_BooleanCandidates[i];
                if (candidate.Pointer == hitPointer) continue;
                int slot = 0;
                while (slot < m_BooleanBatchCount &&
                       m_BooleanBatches[slot].Widget != candidate.Widget) ++slot;
                if (slot == m_BooleanBatches.Count) m_BooleanBatches.Add(new BooleanBatch());
                var batch = m_BooleanBatches[slot];
                if (slot == m_BooleanBatchCount)
                {
                    ++m_BooleanBatchCount;
                    batch.Begin(i, candidate);
                }
                if (!batch.TryHit(candidate, shape, operation)) continue;
                if (m_BooleanTargetIndex < 0) m_BooleanTargetIndex = i;
                hitPointer = candidate.Pointer;
            }
        }

        // Include every pointer in the pose cache, even when all of them miss.
        // Use the existing layer's coordinates or Place Shape's new-widget frame.
        private readonly PeltzerFile m_EmptyUnion = new(new Metadata("", "", ""), 1, new(), new());

        private void AddUnionPlacements(Matrix4x4 frame, ModelWidget owner)
        {
            var source = owner == null ? m_EmptyUnion : owner.EditableBlocksDocument;
            var modelFrame = owner == null ? ModelWidget.NewBlocksFrame(frame) : owner.BlocksModelFrame(source);
            var inverse = modelFrame.inverse;
            for (int i = 0; i < m_Cutters.Count; ++i)
            {
                var cutter = m_Cutters[i];
                m_BooleanCandidates.Add(new BooleanCandidate
                {
                    Widget = owner, Document = source, ModelFrame = modelFrame,
                    Pointer = i, Color = cutter.color, CutterInModel = inverse * cutter.frame
                });
            }
        }

        private void CollectUnion(MMesh shape)
        {
            int placements = m_BooleanCandidates.Count - m_Cutters.Count;
            int destination = placements;
            var target = m_BooleanCandidates[destination];
            if (m_BooleanBatches.Count == 0) m_BooleanBatches.Add(new BooleanBatch());
            var batch = m_BooleanBatches[0];
            m_BooleanBatchCount = 1;
            var source = target.Document;
            // An untouched native import joins the layer only on a real volume
            // hit. Bring all such documents into the same frame before welding.
            for (int i = 0; i < placements; ++i)
            {
                var hit = m_BooleanCandidates[i];
                if (hit.Widget == target.Widget || batch.Absorbed.Contains(hit.Widget)) continue;
                var test = shape.CloneTransformed(hit.CutterInModel, 0, MMesh.GROUP_NONE,
                    Vector3.zero, Quaternion.identity);
                if (CsgOperations.ApplyIfOverlapping(hit.Part, test, Operation.INTERSECT) == null) continue;
                if (target.Widget == null)
                {
                    destination = i;
                    target = hit;
                    source = hit.Document;
                    continue;
                }
                source = ModelWidget.MergeBlocksInFrame(source, target.ModelFrame, hit.Document, hit.ModelFrame)
                    ?? throw new InvalidOperationException("Combined Blocks imports exceed the model limit.");
                batch.Absorbed.Add(hit.Widget);
            }
            m_BooleanTargetIndex = destination;
            batch.Begin(destination, target, source);
            var inverse = target.ModelFrame.inverse;
            for (int i = placements; i < m_BooleanCandidates.Count; ++i)
            {
                var placement = m_BooleanCandidates[i];
                placement.CutterInModel = inverse * m_Cutters[placement.Pointer].frame;
                batch.TryHit(placement, shape, Operation.UNION);
            }
        }

        private void CommitBoolean()
        {
            // Restore renderer state before replacing meshes.
            for (int i = 0; i < m_BooleanBatchCount; ++i) m_BooleanBatches[i].Preview.ResetPieces();
            PrioritizeLayerModel(m_BooleanBatches, m_BooleanBatchCount, batch => batch.Widget);
            var stroke = m_BooleanBatchCount > 1 ? new BlocksSurfaceStroke() : null;
            bool changed = false;
            for (int i = 0; i < m_BooleanBatchCount; ++i)
            {
                var batch = m_BooleanBatches[i];
                if (batch.Result == null) continue;
                if (batch.Widget == null)
                {
                    var frame = m_BooleanCandidates[batch.Candidate].ModelFrame;
                    changed = ModelWidget.PlaceNewBlocksModel(batch.Result, frame) != null;
                    continue;
                }
                if (!batch.Widget.ApplyBlocksRevision(batch.Source, batch.Result, stroke, batch.Absorbed)) continue;
                changed = true;
                var original = batch.Source.meshes;
                for (int j = 0; j < original.Count; ++j)
                    if (original[j] != batch.Result.meshes[j]) m_SnapGeometry.Remove(original[j]);
            }
            if (!changed) return;
            if (m_HasSnapPreview && !RefreshSnapReference()) ClearMoveSnap();
            InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
        }

        private void DrawBooleanTarget(MMesh part, Matrix4x4 frame, bool warning)
        {
            if (m_BooleanTargetMaterial == null) m_BooleanTargetMaterial = new Material(m_Material);
            m_BooleanTargetMaterial.color = warning ? Color.red : new Color(1, 0.65f, 0.2f);
            DrawWire(part, frame, m_BooleanTargetMaterial);
        }

        private bool NeedsBooleanCheck(Operation operation, bool immediate)
        {
            // Check every pointer's pose on apply, even inside the motion throttle.
            bool checkPose = immediate || Time.unscaledTime >= m_NextOverlapCheck;
            if (operation != m_CheckedOperation || m_CheckedPaintRevision != App.BrushColor.BlocksPaintRevision ||
                m_CheckedCandidates.Count != m_BooleanCandidates.Count ||
                (checkPose && m_CheckedProfileExpansion != m_ProfileExpansion)) return true;
            for (int i = 0; i < m_CheckedCandidates.Count; ++i)
            {
                var previous = m_CheckedCandidates[i];
                var current = m_BooleanCandidates[i];
                if (previous.Widget != current.Widget || previous.Part != current.Part ||
                    previous.Document != current.Document || previous.Pointer != current.Pointer ||
                    !previous.Color.Equals(current.Color)) return true;
                if (checkPose && !previous.CutterInModel.Equals(current.CutterInModel)) return true;
            }
            return false;
        }

        private void ClearBooleanPreview(bool keepBuffers = false)
        {
            ResetBooleanCheck();
            foreach (var batch in m_BooleanBatches)
            {
                batch.Source = null;
                if (!keepBuffers) batch.Preview.Clear();
            }
        }

        private void ResetBooleanCheck()
        {
            for (int i = 0; i < m_BooleanBatchCount; ++i) m_BooleanBatches[i].Reset();
            m_BooleanBatchCount = 0;
            m_PaintUnchanged = false;
            m_BooleanFailure = null;
            m_CheckedCandidates.Clear();
            m_BooleanTargetIndex = -1;
        }
    }
}
