// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.csg;
using com.google.apps.peltzer.client.model.export;
using com.google.apps.peltzer.client.serialization;
using UnityEngine;
using Operation = com.google.apps.peltzer.client.model.csg.CsgOperations.CsgOperation;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        // The first volume hit selects a document. Reuse its result only while the
        // part still has the geometry it had when we picked it.
        private readonly struct BooleanCut
        {
            public readonly MMesh Cutter;
            public readonly MMesh Part;
            public readonly List<MMesh> Pieces;

            public BooleanCut(MMesh cutter, MMesh part, List<MMesh> pieces)
            {
                Cutter = cutter;
                Part = part;
                Pieces = pieces;
            }

            public List<MMesh> Apply(MMesh target, Operation operation) =>
                target == Part ? Pieces : CsgOperations.ApplyIfOverlapping(target, Cutter, operation);
        }

        // A reflection can leave the shape unchanged while reversing its frame.
        // Compare the vertex sets only for coincident bounds of this same preset.
        private static bool SameCutter(MMesh a, MMesh b)
        {
            if (a.bounds.center != b.bounds.center || a.bounds.size != b.bounds.size) return false;
            var center = a.bounds.center;
            float scale = 100000f / Mathf.Max(0.0001f, a.bounds.size.magnitude);
            Vector3Int Key(Vector3 point) => Vector3Int.RoundToInt((point - center) * scale);
            var points = new HashSet<Vector3Int>();
            foreach (var vertex in a.GetVertices()) points.Add(Key(vertex.loc));
            foreach (var vertex in b.GetVertices())
                if (!points.Contains(Key(vertex.loc))) return false;
            return true;
        }

        // Intersect with the combined volume. Serial intersections would throw
        // away both halves when the cutters are on opposite sides of a mesh.
        private static void MergeIntersectCutters(List<BooleanCut> cuts)
        {
            for (int i = 0; i < cuts.Count; ++i)
            {
                for (int j = i + 1; j < cuts.Count;)
                {
                    var joined = CsgOperations.ApplyIfOverlapping(cuts[i].Cutter, cuts[j].Cutter, Operation.UNION);
                    if (joined == null) { ++j; continue; }
                    if (joined.Count != 1) throw new InvalidOperationException("Cannot combine intersecting cutters.");
                    cuts[i] = new BooleanCut(joined[0], null, null);
                    cuts.RemoveAt(j);
                    // A later cutter can bridge previously disjoint volumes.
                    j = i + 1;
                }
            }
        }

        private static List<MMesh> EvaluateBoolean(PeltzerFile source, List<BooleanCut> cuts,
            Operation operation, out bool paintUnchanged)
        {
            paintUnchanged = false;
            bool painted = false;
            var meshes = new List<MMesh>(source.meshes);
            var origin = Vector3.zero;
            BlocksModelImporter.IdAllocator meshIds = null;
            if (operation == Operation.INTERSECT)
            {
                MergeIntersectCutters(cuts);
                for (int i = 0; i < source.meshes.Count; ++i)
                {
                    var part = source.meshes[i];
                    if (part.faceCount == 0) continue;
                    List<MMesh> regions = null;
                    foreach (var volume in cuts)
                    {
                        var overlap = volume.Apply(part, operation);
                        if (overlap == null) continue;
                        if (regions == null) regions = overlap;
                        else regions.AddRange(overlap);
                    }
                    if (regions != null && !Store(i, regions)) return null;
                }
                return meshes;
            }
            // Paint the primary pointer last so it wins in the shared volume.
            if (operation == Operation.PAINT_INTERSECT) cuts.Reverse();
            var targets = new List<(int index, List<MMesh> pieces)>();
            foreach (var cut in cuts)
            {
                targets.Clear();
                // Every subsequent cutter sees all pieces created so far, including
                // new slots from Split. Gather hits before appending any more.
                for (int i = 0; i < meshes.Count; ++i)
                {
                    var part = meshes[i];
                    if (part.faceCount == 0) continue;
                    // Merge only parts touched by the cutter itself, in document order.
                    bool accumulate = operation == Operation.UNION && targets.Count > 0;
                    var pieces = cut.Apply(part, accumulate ? Operation.INTERSECT : operation);
                    if (pieces != null) targets.Add((i, accumulate ? null : pieces));
                }
                // Union doubles as placement. A new island immediately becomes
                // eligible for merging with every subsequent cutter.
                if (operation == Operation.UNION && targets.Count == 0)
                {
                    if (meshIds == null)
                    {
                        origin = source.GetModelOrigin();
                        meshIds = BlocksModelImporter.MeshIds(source);
                    }
                    var cutter = cut.Cutter;
                    meshes.Add(cutter.CloneTransformed(Matrix4x4.Translate(-origin) * cutter.GetTransform(),
                        meshIds.Next(), MMesh.GROUP_NONE, origin, Quaternion.identity));
                    continue;
                }
                var union = cut.Cutter;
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
                    if (!Store(index, pieces)) return null;
                }
            }
            paintUnchanged = operation == Operation.PAINT_INTERSECT && !painted;
            return paintUnchanged ? null : meshes;

            bool Store(int index, List<MMesh> pieces)
            {
                var target = meshes[index];
                if (pieces.Count == 0)
                    meshes[index] = target.EmptyCopy();
                if (pieces.Count > 1)
                {
                    // Only additional pieces need fresh IDs and origin compensation.
                    // Reject an oversized split before showing an uncommittable cut.
                    if (meshes.Count + pieces.Count - 1 > SerializationConsts.MAX_MESHES_PER_FILE) return false;
                    if (meshIds == null)
                    {
                        origin = source.GetModelOrigin();
                        meshIds = BlocksModelImporter.MeshIds(source);
                    }
                }
                for (int i = 0; i < pieces.Count; i++)
                {
                    var piece = pieces[i];
                    if (piece.SerializationLimitError() != null) return false;
                    var offset = i == 0 ? target.offset : origin;
                    var frame = Matrix4x4.TRS(offset, target.rotation, Vector3.one).inverse * piece.GetTransform();
                    var result = piece.CloneTransformed(frame, i == 0 ? target.id : meshIds.Next(), target.groupId, offset, target.rotation);
                    if (i == 0) meshes[index] = result;
                    else meshes.Add(result);
                }
                return true;
            }
        }
    }
}
