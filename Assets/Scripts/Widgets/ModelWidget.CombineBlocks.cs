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
        internal struct ConversionSummary
        {
            internal int Models, Shapes, Native, Voxels, Svgs, Hulls, Surfaces;
            internal int Editable, Images, Videos, Strokes, Other;
            internal string BlockedReason;
            internal bool Blocked => BlockedReason != null;
            internal int Count => Models + Shapes + Native + Voxels + Svgs + Hulls + Surfaces;
            internal int Total => Count + Editable + Images + Videos + Strokes + Other;
            internal bool Available => !Blocked && Count > 0;
        }

        internal sealed class ConversionSources
        {
            internal readonly List<GrabWidget> Widgets = new();
            internal readonly List<Stroke> Strokes = new();

            internal Vector3 Origin => Widgets.Count != 0 ? Widgets[0].transform.position :
                Strokes[0].StrokeTransform.position;

            internal SketchGroupTag CommonGroup
            {
                get
                {
                    var group = Widgets.Count != 0 ? Widgets[0].Group : Strokes[0].Group;
                    return Widgets.All(w => w.Group == group) && Strokes.All(s => s.Group == group)
                        ? group : SketchGroupTag.None;
                }
            }
        }

        internal static ConversionSummary InspectBlocksSelection(ConversionSources sources = null,
            bool availabilityOnly = false)
        {
            var selection = SelectionManager.m_Instance;
            if (selection == null || !selection.HasSelection) return default;
            var summary = new ConversionSummary();
            foreach (var item in selection.SelectedWidgets)
            {
                bool svg = BlocksSvgImport.IsSvg(item);
                if (item is ImageWidget && !svg) { ++summary.Images; continue; }
                if (item is VideoWidget) { ++summary.Videos; continue; }
                if (item.Pinned || !item.gameObject.activeInHierarchy || item.SymmetryPeerGroup != null ||
                    (item is ModelWidget model && !string.IsNullOrEmpty(model.Subtree)))
                {
                    ++summary.Other;
                    continue;
                }
                if (svg)
                {
                    ++summary.Svgs;
                    sources?.Widgets.Add(item);
                    continue;
                }
                if (item is not ModelWidget widget) { ++summary.Other; continue; }
                if (widget.EditableBlocksDocument != null && !widget.BlocksSnapshotOnly)
                {
                    ++summary.Editable;
                    continue;
                }
                if (widget is EditableModelWidget shape)
                {
                    if (shape.m_PolyMesh == null) { ++summary.Other; continue; }
                    ++summary.Shapes;
                }
                else if (widget.EditableBlocksDocument != null || widget.Model?.BlocksSource != null)
                    ++summary.Native;
                else if (widget.IsVoxModel())
                {
                    // This runs while hovering the button. Parse external VOX bytes only on conversion.
                    var document = widget.EditableVoxDocument;
                    bool available = document == null ? widget.Model.HasVoxSource :
                        document.FloatingSelection?.Region.Lifted == true ||
                        document.Models.Any(m => m.IsVisible && (m.Definition.IsDeferred || m.Voxels.Count > 0));
                    if (!available) { ++summary.Other; continue; }
                    ++summary.Voxels;
                }
                else if (widget.HasConvertibleGeometry()) ++summary.Models;
                else { ++summary.Other; continue; }
                sources?.Widgets.Add(widget);
            }
            if (!availabilityOnly || summary.Count == 0)
            {
                foreach (var stroke in selection.SelectedStrokes)
                {
                    switch (BlocksStrokeImport.Classify(stroke))
                    {
                        case BlocksStrokeImport.Kind.ConcaveHull:
                        case BlocksStrokeImport.Kind.Hull: ++summary.Hulls; break;
                        case BlocksStrokeImport.Kind.Surface: ++summary.Surfaces; break;
                        default: ++summary.Strokes; continue;
                    }
                    sources?.Strokes.Add(stroke);
                    if (availabilityOnly) break;
                }
            }
            if (summary.Count > 0)
            {
                var owner = LayerBlocksModel(App.Scene.ActiveCanvas);
                if (MultiplayerManager.m_Instance?.State == ConnectionState.IN_ROOM)
                    summary.BlockedReason = "Leave multiplayer first";
                else if (owner != null && owner.Pinned)
                    summary.BlockedReason = "Unpin the Blocks model";
                else if (owner != null && owner.SymmetryPeerGroup != null)
                    summary.BlockedReason = "Unlink symmetry first";
            }
            return summary;
        }

        private bool HasConvertibleGeometry()
        {
            if (Model == null || m_ObjModelScript?.m_SkinnedMeshChildren?.Length > 0) return false;
            bool any = false;
            foreach (var filter in GetMeshes())
            {
                if (filter == null || !filter.gameObject.activeInHierarchy) continue;
                var mesh = filter.sharedMesh;
                if (mesh == null || !mesh.isReadable || !filter.TryGetComponent<MeshRenderer>(out _)) return false;
                for (int slot = 0; slot < mesh.subMeshCount; ++slot)
                {
                    if (mesh.GetIndexCount(slot) == 0) continue;
                    if (mesh.GetTopology(slot) != MeshTopology.Triangles) return false;
                    any = true;
                }
            }
            return any;
        }

        internal static bool CanCombineBlocksSelection() => InspectBlocksSelection(availabilityOnly: true).Available;

        internal static void CombineBlocksSelection()
        {
            var selected = new ConversionSources();
            if (!InspectBlocksSelection(selected).Available) return;
            var canvas = App.Scene.ActiveCanvas;
            var rotation = canvas.transform.rotation;
            var origin = selected.Origin;
            float units = App.METERS_TO_UNITS;
            var modelToWorld = Matrix4x4.TRS(origin, rotation, Vector3.one * (canvas.Pose.scale * units));
            PeltzerFile result;
            try
            {
                result = BuildBlocksSelection(selected, modelToWorld.inverse);
                string limitError = result.SerializationLimitError();
                if (limitError != null) throw new InvalidOperationException(limitError);
            }
            catch (Exception error)
            {
                OutputWindowScript.Error($"Cannot convert selection to Blocks. {error.Message}");
                return;
            }

            var slots = Enumerable.Range(0, result.meshes.Count).ToList();
            var destination = LayerBlocksModel(canvas);
            if (destination != null)
            {
                var command = destination.AppendBlocksCommand(result, modelToWorld, slots);
                if (command == null) return;
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(new ConvertSelectionCommand(selected, command));
            }
            else
            {
                var center = result.GetModelOrigin();
                var pose = TrTransform.TRS(modelToWorld.MultiplyPoint3x4(center), rotation, 1);
                PlaceBlocksDocument(result, "Blocks Model", canvas, pose, 1, combinedSelection: selected);
            }
            SelectionManager.m_Instance.RemoveFromSelection(false);
            BlocksTool.SelectConvertedMeshes(canvas, slots);
        }

        // End the entire Open Brush selection first, baking its transform on the original
        // layer. Hide only the converted sources. Undo restores them before reselecting.
        private sealed class ConvertSelectionCommand : BaseCommand
        {
            internal ConvertSelectionCommand(ConversionSources selected, BaseCommand edit)
            {
                var end = SelectionManager.m_Instance.CreateEndSelectionCommand();
                end.SetParent(this);
                m_Children.Add(end);
                new HideSources(this, selected);
                edit.SetParent(this);
                m_Children.Add(edit);
            }

            private sealed class HideSources : BaseCommand
            {
                private readonly ConversionSources m_Sources;
                internal HideSources(BaseCommand parent, ConversionSources sources) : base(parent) =>
                    m_Sources = sources;

                protected override void OnRedo()
                {
                    // HideWidgetCommand snapshots local pose and signed size in its constructor.
                    if (HasChildren) return;
                    foreach (var source in m_Sources.Widgets) new HideWidgetCommand(source, this, propagate: false);
                    foreach (var stroke in m_Sources.Strokes) new DeleteStrokeCommand(stroke, this);
                }
            }
        }

        private static PeltzerFile BuildBlocksSelection(ConversionSources selected, Matrix4x4 worldToModel)
        {
            var canvas = App.Scene.ActiveCanvas;
            var result = BlocksPalette.Empty(LayerBlocksModel(canvas) == null ? canvas.PaletteState?.Draft : null);
            var reserved = BlocksModelImporter.ReservedMaterialIds(result);
            var sourceGroups = new Dictionary<SketchGroupTag, int>();
            int nextGroup = 1;
            int GroupId(SketchGroupTag tag)
            {
                if (tag == SketchGroupTag.None) return MMesh.GROUP_NONE;
                if (!sourceGroups.TryGetValue(tag, out int id)) sourceGroups.Add(tag, id = nextGroup++);
                return id;
            }

            void AddCenteredPart(MMesh mesh, Matrix4x4 part, int group)
            {
                // The part offset supplies the translation. Keep only relative vertex coordinates.
                var pivot = part.MultiplyPoint3x4(mesh.bounds.center);
                result.meshes.Add(CopyBlocksPart(mesh, result.meshes.Count, group,
                    Matrix4x4.Translate(-pivot) * part, face => face.properties.materialId, pivot));
            }

            foreach (var item in selected.Widgets)
            {
                int firstMesh = result.meshes.Count;
                int outerGroup = GroupId(item.Group);

                if (BlocksSvgImport.IsSvg(item))
                {
                    var root = item is ImageWidget image ? image.m_ImageQuad.transform :
                        ((ModelWidget)item).GetMeshes().First().transform;
                    var frame = worldToModel * root.localToWorldMatrix;
                    foreach (var mesh in BlocksSvgImport.Convert(item, result, reserved)) AddCenteredPart(mesh, frame, outerGroup);
                    if (result.meshes.Count == firstMesh) throw new InvalidOperationException("Empty SVG drawing.");
                    continue;
                }

                var widget = (ModelWidget)item;
                var shape = widget as EditableModelWidget;
                var source = shape != null ? shape.GetBlocksTopology() :
                    widget.EditableBlocksDocument ?? widget.Model?.BlocksSource;
                if (widget.IsVoxModel())
                {
                    var vox = widget.EditableVoxDocument ?? widget.Model.CreateEditableVoxDocument()
                        ?? throw new InvalidOperationException("The voxel source is unavailable.");
                    var frame = worldToModel * widget.m_ModelInstance.localToWorldMatrix;
                    foreach (var (mesh, pose) in BlocksVoxImport.Convert(vox, result, reserved))
                        AddCenteredPart(mesh, frame * pose, outerGroup);
                }
                else if (source == null)
                {
                    if (shape != null) throw new InvalidOperationException("Shape geometry is unavailable.");
                    foreach (var filter in widget.GetMeshes())
                    {
                        if (filter == null || !filter.gameObject.activeInHierarchy) continue;
                        var renderer = filter.GetComponent<MeshRenderer>();
                        var materials = widget.GetEditableVoxExportMaterials(renderer);
                        var mesh = BlocksPolygonImport.Convert(filter.sharedMesh, materials, result, reserved);
                        var frame = worldToModel * filter.transform.localToWorldMatrix;
                        result.meshes.Add(CopyBlocksPart(mesh, result.meshes.Count, outerGroup, frame,
                            face => face.properties.materialId));
                    }
                }
                else
                {
                    var groups = new Dictionary<int, int> { [MMesh.GROUP_NONE] = outerGroup };
                    var mapMaterial = BlocksModelImporter.MaterialMap(source, result, reserved);
                    void AddPart(MMesh mesh, Matrix4x4 partToWorld)
                    {
                        if (mesh.faceCount == 0) return;
                        var frame = worldToModel * partToWorld * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS);
                        if (!groups.TryGetValue(mesh.groupId, out int group))
                            groups.Add(mesh.groupId, group = nextGroup++);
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
                    if (result.meshes.Count - firstMesh != source.meshes.Count(mesh => mesh.faceCount > 0))
                        throw new InvalidOperationException("Could not read all parts of the selected Blocks models.");
                }
                if (result.meshes.Count == firstMesh) throw new InvalidOperationException("Empty model.");
            }

            // Read the displayed pose before ending the selection. Leave degenerate
            // strokes (for example an unfinished hull) out of the undoable hide step.
            int converted = 0;
            for (int i = 0; i < selected.Strokes.Count; ++i)
            {
                var stroke = selected.Strokes[i];
                var parts = BlocksStrokeImport.Convert(stroke, result, reserved);
                if (parts.Count == 0) continue;
                int group = GroupId(stroke.Group);
                if (parts.Count > 1 && group == MMesh.GROUP_NONE) group = nextGroup++;
                var pose = worldToModel * stroke.StrokeTransform.localToWorldMatrix;
                foreach (var mesh in parts) AddCenteredPart(mesh, pose, group);
                selected.Strokes[converted++] = stroke;
            }
            selected.Strokes.RemoveRange(converted, selected.Strokes.Count - converted);
            if (result.meshes.Count == 0) throw new InvalidOperationException("No usable stroke surfaces.");
            return result;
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

        internal static PeltzerFile MergeBlocksInFrame(PeltzerFile destination, Matrix4x4 destinationFrame,
            PeltzerFile source, Matrix4x4 sourceFrame, List<int> selectedSlots = null)
        {
            var toDisplay = Matrix4x4.Translate(-destination.GetModelOrigin()) * destinationFrame.inverse;
            return MergeBlocksDocuments(destination, source, toDisplay * sourceFrame, selectedSlots);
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
            var meshIds = BlocksModelImporter.MeshIds(destination);
            var groupIds = BlocksModelImporter.GroupIds(destination);
            var groups = new Dictionary<int, int> { [MMesh.GROUP_NONE] = MMesh.GROUP_NONE };
            var reserved = BlocksModelImporter.ReservedMaterialIds(destination);
            var mapMaterial = BlocksModelImporter.MaterialMap(source, result, reserved);
            int cursor = 0;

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
                if (!groups.TryGetValue(mesh.groupId, out int group))
                {
                    groups.Add(mesh.groupId, group = groupIds.Next());
                }
                var frame = sourceToDisplay * mesh.GetTransform();
                var offset = slot < meshes.Count ? meshes[slot].offset : origin;
                // The incoming frame is centered on the display origin. Account
                // for the translation the reused part transform will supply.
                if (slot < meshes.Count) frame = Matrix4x4.Translate(origin - offset) * frame;
                var copy = CopyBlocksPart(mesh, meshIds.Next(), group, frame, mapMaterial, offset);
                if (slot == meshes.Count) meshes.Add(copy);
                else meshes[slot] = copy;
            }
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
