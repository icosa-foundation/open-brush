// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using com.google.apps.peltzer.client.serialization;
using OpenBrush.Multiplayer;
using UnityEngine;

namespace TiltBrush
{
    public partial class ModelWidget
    {
        internal static bool CanCombineBlocksSelection()
        {
            var selection = SelectionManager.m_Instance;
            if (selection == null || !selection.HasSelection || selection.SelectedStrokeCount != 0 ||
                MultiplayerManager.m_Instance?.State == ConnectionState.IN_ROOM) return false;

            int count = 0;
            foreach (var selected in selection.SelectedWidgets)
            {
                if (!(selected is ModelWidget widget) || widget.Pinned || !widget.gameObject.activeInHierarchy ||
                    !string.IsNullOrEmpty(widget.Subtree) || widget.SymmetryPeerGroup != null) return false;
                bool hasTopology = widget is EditableModelWidget shape ? shape.m_PolyMesh != null :
                    (widget.EditableBlocksDocument ?? widget.Model?.BlocksSource) != null;
                if (!hasTopology) return false;
                ++count;
            }
            return count >= 2;
        }

        internal static void CombineBlocksSelection()
        {
            if (!CanCombineBlocksSelection()) return;
            var selected = SelectionManager.m_Instance.SelectedWidgets.ToList();
            var canvas = App.Scene.ActiveCanvas;
            var rotation = canvas.transform.rotation;
            var origin = selected[0].transform.position;
            float units = App.METERS_TO_UNITS;
            var modelToWorld = Matrix4x4.TRS(origin, rotation, Vector3.one * (canvas.Pose.scale * units));
            var worldToModel = modelToWorld.inverse;
            var result = new PeltzerFile(new Metadata("", "", ""), 1, new List<PeltzerMaterial>(), new List<MMesh>());
            var reserved = BlocksModelImporter.ReservedMaterialIds(result);
            int nextGroup = 1;
            foreach (ModelWidget widget in selected)
            {
                var shape = widget as EditableModelWidget;
                var source = shape != null ? shape.GetBlocksTopology() : widget.EditableBlocksDocument ?? widget.Model.BlocksSource;
                var groups = new Dictionary<int, int> { [MMesh.GROUP_NONE] = MMesh.GROUP_NONE };
                var mapMaterial = BlocksModelImporter.MaterialMap(source, result, reserved);
                int firstMesh = result.meshes.Count;

                void AddPart(MMesh mesh, Matrix4x4 partToWorld)
                {
                    if (mesh.faceCount == 0) return;
                    var frame = worldToModel * partToWorld * Matrix4x4.Scale(Vector3.one * units);
                    if (!groups.TryGetValue(mesh.groupId, out int group))
                    {
                        group = nextGroup++;
                        groups.Add(mesh.groupId, group);
                    }
                    result.meshes.Add(CopyBlocksPart(mesh, result.meshes.Count, group, frame, mapMaterial));
                }

                if (shape != null) AddPart(source.meshes[0], shape.BlocksLocalToWorld);
                else
                {
                    foreach (var filter in widget.GetMeshes())
                    {
                        if (filter.TryGetComponent(out BlocksMeshPart part))
                            AddPart(source.meshes[part.DocumentIndex], filter.transform.localToWorldMatrix);
                    }
                }
                if (result.meshes.Count == firstMesh ||
                    result.meshes.Count - firstMesh != source.meshes.Count(mesh => mesh.faceCount > 0))
                {
                    OutputWindowScript.Error("Could not read all parts of the selected Blocks models.");
                    return;
                }
            }
            string limitError = result.SerializationLimitError();
            if (limitError != null)
            {
                OutputWindowScript.Error(limitError);
                return;
            }

            // Combining the layer model itself replaces it. Otherwise add the
            // selected geometry to the existing model, in its own display frame.
            var destination = LayerBlocksModel(canvas);
            if (destination != null && !selected.Contains(destination))
            {
                if (!destination.CanExtendBlocksModel(canvas)) return;
                var command = destination.AppendBlocksCommand(result, modelToWorld);
                if (command == null) return;
                command.ReplaceSelection(selected);
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(command);
                SelectionManager.m_Instance.RemoveFromSelection(false);
                return;
            }

            // The native importer subtracts the mean part offset. Place the widget at that same point.
            var center = result.GetModelOrigin();
            var pose = TrTransform.TRS(modelToWorld.MultiplyPoint3x4(center), rotation, 1);
            PlaceBlocksDocument(result, "Combined Blocks Model", canvas, pose, 1, combinedSelection: selected);
        }

        private bool AbsorbBlocksDocument(PeltzerFile source, Matrix4x4 displayFrame, ModelWidget original,
            List<int> selectedSlots, BlocksSurfaceStroke stroke)
        {
            // Imported parts are displayed relative to their mean offset. Use the
            // post-edit part transforms, including new clones and Boolean pieces.
            var origin = source.GetModelOrigin();
            var nativeToWorld = displayFrame * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS) *
                Matrix4x4.Translate(-origin);
            var command = AppendBlocksCommand(source, nativeToWorld, selectedSlots);
            if (command == null) return false;
            new HideWidgetCommand(original, command, propagate: false);
            BlocksSurfaceStroke.Record(command, stroke);
            return true;
        }

        private EditBlocksMeshCommand AppendBlocksCommand(PeltzerFile source, Matrix4x4 nativeToWorld,
            List<int> selectedSlots = null)
        {
            var worldToNative = Matrix4x4.Scale(Vector3.one / App.METERS_TO_UNITS) * BlocksDisplayFrame().inverse;
            var after = MergeBlocksDocuments(EditableBlocksDocument, source, worldToNative * nativeToWorld, selectedSlots);
            if (after == null)
            {
                OutputWindowScript.Error("The layer would exceed the Blocks mesh or material limit.");
                return null;
            }
            return new EditBlocksMeshCommand(this, after);
        }

        // sourceToDisplay maps incoming native coordinates into the destination's
        // centred native frame. Keep existing mesh references intact for undo.
        internal static PeltzerFile MergeBlocksDocuments(PeltzerFile destination, PeltzerFile source,
            Matrix4x4 sourceToDisplay, List<int> selectedSlots = null)
        {
            var meshes = new List<MMesh>(destination.meshes);
            if (meshes.Count(m => m.faceCount > 0) + source.meshes.Count(m => m.faceCount > 0) >
                SerializationConsts.MAX_MESHES_PER_FILE)
                return null;
            var materials = new List<PeltzerMaterial>(destination.materials);
            var result = new PeltzerFile(destination.metadata, destination.zoomFactor, materials, meshes);
            var origin = destination.GetModelOrigin();
            var meshIds = new HashSet<int>(meshes.Select(m => m.id));
            var groupIds = new HashSet<int>(meshes.Select(m => m.groupId));
            var groups = new Dictionary<int, int> { [MMesh.GROUP_NONE] = MMesh.GROUP_NONE };
            var reserved = BlocksModelImporter.ReservedMaterialIds(destination);
            var mapMaterial = BlocksModelImporter.MaterialMap(source, result, reserved);
            int nextMesh = meshes.Count, nextGroup = 1, cursor = 0;

            var slots = selectedSlots == null ? null : new int[source.meshes.Count];
            for (int i = 0; i < source.meshes.Count; i++)
            {
                var mesh = source.meshes[i];
                if (mesh.faceCount == 0)
                {
                    if (slots != null) slots[i] = -1;
                    continue;
                }
                int slot = NextBlocksSlot(meshes, destination.meshes.Count, ref cursor, meshes.Count);
                if (slots != null) slots[i] = slot;
                while (meshIds.Contains(nextMesh)) ++nextMesh;
                if (!groups.TryGetValue(mesh.groupId, out int group))
                {
                    while (groupIds.Contains(nextGroup)) ++nextGroup;
                    groups.Add(mesh.groupId, group = nextGroup++);
                }
                var frame = sourceToDisplay * mesh.GetTransform();
                var offset = slot < meshes.Count ? meshes[slot].offset : origin;
                // The incoming frame is centered on the display origin. Account
                // for the translation the reused part transform will supply.
                if (slot < meshes.Count) frame = Matrix4x4.Translate(origin - offset) * frame;
                var copy = CopyBlocksPart(mesh, nextMesh++, group, frame, mapMaterial, offset);
                if (slot == meshes.Count) meshes.Add(copy);
                else meshes[slot] = copy;
            }
            PruneUnusedBlocksMaterials(materials, meshes);
            if (materials.Count > SerializationConsts.MAX_MATERIALS_PER_FILE) return null;
            if (selectedSlots != null)
            {
                for (int i = 0; i < selectedSlots.Count; i++) selectedSlots[i] = slots[selectedSlots[i]];
                selectedSlots.RemoveAll(index => index < 0);
            }
            return result;
        }

        private static MMesh CopyBlocksPart(MMesh mesh, int id, int group, Matrix4x4 frame,
            Func<Face, int> mapMaterial, Vector3? fixedOffset = null)
        {
            // Keep the part's axes for subsequent Move and Snap operations. Bake its scale into the vertices.
            var rotation = BlocksSnapPose.PartAxes(frame);
            var motion = Matrix4x4.Rotate(Quaternion.Inverse(rotation)) * frame;
            var offset = fixedOffset ?? frame.MultiplyPoint3x4(Vector3.zero);
            if (!fixedOffset.HasValue) motion.SetColumn(3, new Vector4(0, 0, 0, 1));
            return mesh.CloneTransformed(motion, id, group, offset, rotation, mapMaterial);
        }
    }
}
