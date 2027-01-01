// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using UnityEngine;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private static bool ApplyElementRevisions(List<FaceHit> targets, List<MMesh> revisions,
            List<int> selectedSlots = null) => EditMeshTargets(targets, selectedSlots, null, revisions);

        // An untouched native import still has its own document. Merge only on
        // commit, rebase the picked slots, then edit and hide the imports in
        // the same undo command. Hovering and sweeping never convert anything.
        private static bool EditMeshTargets(List<FaceHit> targets, List<int> indices,
            System.Func<PeltzerFile, List<FaceHit>, List<MMesh>> edit, List<MMesh> revisions = null)
        {
            var first = targets[0].Widget;
            bool single = targets.All(hit => hit.Widget == first);
            if (single && revisions == null)
                return first.EditBlocksMeshes(doc => edit(doc, targets), selectedSlots: indices);

            // Element revisions are in the picked part's coordinates. Install
            // them before merging so the normal transform, winding, material
            // and ID remapping also covers newly created faces and vertices.
            PeltzerFile Prepare(ModelWidget widget, PeltzerFile source)
            {
                if (revisions == null) return source;
                List<MMesh> meshes = null;
                for (int i = 0; i < targets.Count; ++i)
                {
                    var hit = targets[i];
                    if (hit.Widget != widget) continue;
                    if (!hit.Matches(source)) return null;
                    meshes ??= new List<MMesh>(source.meshes);
                    meshes[hit.DocumentIndex] = revisions[i];
                }
                return meshes == null ? source : new PeltzerFile(source.metadata, source.zoomFactor, source.materials, meshes);
            }

            var owner = single ? first : ModelWidget.LayerBlocksModel(first.Canvas) ?? first;
            if (!CanTarget(owner, first.Canvas))
            {
                OutputWindowScript.Error(owner.ShapePlacementIssue(first.Canvas, 0));
                return false;
            }
            var before = owner.EditableBlocksDocument ?? owner.Model.BlocksSource;
            var combined = Prepare(owner, before);
            if (combined == null) return false;
            if (single)
            {
                if (indices != null)
                    foreach (var hit in targets) indices.Add(hit.DocumentIndex);
                return owner.ApplyBlocksRevision(before, combined, null, selectedSlots: indices);
            }
            var modelFrame = owner.BlocksModelFrame(before);
            var absorbed = new List<ModelWidget>();
            var rebound = new List<FaceHit>(targets);
            var toDisplayUnits = Matrix4x4.Scale(Vector3.one / App.METERS_TO_UNITS);
            foreach (var group in Enumerable.Range(0, targets.Count).GroupBy(i => targets[i].Widget))
            {
                if (group.Key == owner) continue;
                var source = group.Key.EditableBlocksDocument ?? group.Key.Model.BlocksSource;
                var slots = new List<int>();
                foreach (int i in group)
                {
                    if (!targets[i].Matches(source)) return false;
                    slots.Add(targets[i].DocumentIndex);
                }
                source = Prepare(group.Key, source);
                if (source == null) return false;
                combined = ModelWidget.MergeBlocksInFrame(combined, modelFrame, source,
                    targets[group.First()].NativeModelToWorld, slots);
                if (combined == null)
                {
                    OutputWindowScript.Error("Combined Blocks imports exceed the model limit.");
                    return false;
                }
                absorbed.Add(group.Key);
                int next = 0;
                foreach (int i in group)
                {
                    var hit = targets[i];
                    hit.DocumentIndex = slots[next++];
                    hit.Mesh = combined.meshes[hit.DocumentIndex];
                    hit.LocalToWorld = modelFrame * hit.Mesh.GetTransform() * toDisplayUnits;
                    rebound[i] = hit;
                }
            }
            if (revisions == null)
            {
                var edited = edit(combined, rebound);
                if (edited == null) return false;
                combined = new PeltzerFile(combined.metadata, combined.zoomFactor, combined.materials, edited);
            }
            else if (indices != null)
                foreach (var hit in rebound) indices.Add(hit.DocumentIndex);
            return owner.ApplyBlocksRevision(before, combined, null, absorbed, indices);
        }
    }
}
