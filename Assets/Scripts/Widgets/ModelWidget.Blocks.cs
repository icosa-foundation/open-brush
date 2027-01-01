// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using com.google.apps.peltzer.client.serialization;
using OpenBrush.Multiplayer;
using UnityEngine;

namespace TiltBrush
{
    public partial class ModelWidget
    {
        internal PeltzerFile EditableBlocksDocument { get; private set; }

        // The widget also owns selection and missing-model indicators. Only the
        // model instance is content, and its snap ghost duplicates every part.
        internal void CollectBlocksExportHelpers(HashSet<Transform> helpers)
        {
            if (m_ModelInstance == null || (EditableBlocksDocument == null && Model?.BlocksSource == null)) return;
            foreach (Transform child in transform)
                if (child != m_ModelInstance) helpers.Add(child);
            if (m_SnapGhost != null) helpers.Add(m_SnapGhost);
        }
        // A duplicate needs its own embedded geometry even before its first edit.
        // Having a payload alone does not make it the layer's editing destination.
        internal bool BlocksSnapshotOnly { get; private set; }
        private readonly Dictionary<int, Mesh> m_BlocksMeshes = new Dictionary<int, Mesh>();
        private readonly Dictionary<Material, Material> m_BlocksKeywordMaterials = new Dictionary<Material, Material>();

        private void InitBlocksShells(PeltzerFile document)
        {
            if (!document.materials.Any(m => BlocksModelImporter.NeedsShell(m.finish))) return;
            var palette = document.materials.ToDictionary(m => m.materialId);
            foreach (var part in m_ModelInstance.GetComponentsInChildren<BlocksMeshPart>(true))
                BlocksModelImporter.UpdateShell(part, part.MaterialSlots, palette);
        }

        private void AdoptBlocksDocument(PeltzerFile document)
        {
            // The loaded model already has display-space bounds. Initialize the instance
            // before MeshBounds switches to it and size restoration updates the collider.
            m_MeshBounds = Model.m_MeshBounds;
            EditableBlocksDocument = document;
        }

        // Resolve ownership at edit time so undo, layer changes and loading a sketch
        // need no separate focus state. A catalog BlocksSource alone is just an import.
        internal bool OwnsBlocksPalette(CanvasScript canvas) =>
            Showing && !BlocksSnapshotOnly && EditableBlocksDocument != null &&
            (Canvas == App.Scene.SelectionCanvas ? m_PreviousCanvas : Canvas) == canvas;

        internal static ModelWidget LayerBlocksModel(CanvasScript canvas)
        {
            foreach (var widget in WidgetManager.m_Instance.ModelWidgets)
                if (widget.OwnsBlocksPalette(canvas)) return widget;
            return null;
        }

        // Layer commands preserve each incoming widget's pose, group and materials.
        // Keep one owner, treating additional models like duplicates until first edit.
        internal static List<ModelWidget> PrepareBlocksLayerMove(IEnumerable<GrabWidget> incoming, CanvasScript target)
        {
            List<ModelWidget> displaced = null;
            ModelWidget owner = null;
            foreach (var item in incoming)
            {
                if (item is not ModelWidget model || model.EditableBlocksDocument == null ||
                    model.BlocksSnapshotOnly || !model.Showing) continue;
                owner ??= LayerBlocksModel(target) ?? model;
                if (model == owner) continue;
                model.BlocksSnapshotOnly = true;
                (displaced ??= new List<ModelWidget>()).Add(model);
            }
            return displaced;
        }

        internal static void RestoreBlocksLayerOwners(List<ModelWidget> displaced)
        {
            if (displaced == null) return;
            foreach (var model in displaced) model.BlocksSnapshotOnly = false;
        }

        private string LayerEditIssue(CanvasScript canvas) =>
            BlocksTool.CanTarget(this, canvas) ? null : "Deselect or unpin the layer's Blocks model before editing it.";

        internal bool CanExtendBlocksModel(CanvasScript canvas)
        {
            var issue = LayerEditIssue(canvas);
            if (issue == null) return true;
            OutputWindowScript.m_Instance?.CreateInfoCardAtController(InputManager.ControllerName.Brush, issue);
            return false;
        }

        internal string ShapePlacementIssue(CanvasScript canvas, int count)
        {
            var issue = LayerEditIssue(canvas);
            if (issue != null) return issue;
            var meshes = EditableBlocksDocument.meshes;
            int limit = SerializationConsts.MAX_MESHES_PER_FILE;
            return meshes.Count + count > limit && meshes.Count(mesh => mesh.faceCount != 0) + count > limit
                ? "This Blocks model has reached its mesh limit." : null;
        }

        internal static ModelWidget PlaceBlocksShapes(MMesh shape, Matrix4x4 frame,
            IReadOnlyList<(Matrix4x4 Frame, Color Color)> placements)
        {
            var canvas = App.Scene.ActiveCanvas;
            var layerModel = LayerBlocksModel(canvas);
            var material = canvas.BlocksPalette.Selected;
            if (layerModel != null)
            {
                var issue = layerModel.ShapePlacementIssue(canvas, placements.Count);
                if (issue != null)
                {
                    OutputWindowScript.m_Instance?.CreateInfoCardAtController(InputManager.ControllerName.Brush, issue);
                    return null;
                }
                var toNative = Matrix4x4.Scale(Vector3.one / App.METERS_TO_UNITS) * layerModel.BlocksDisplayFrame().inverse;
                return layerModel.EditBlocksDocument(source =>
                    AddPlacedShapes(source, shape, toNative, placements, material)) ? layerModel : null;
            }

            var modelFrame = NewBlocksFrame(frame);
            var document = AddPlacedShapes(null, shape, modelFrame.inverse, placements, material);
            return PlaceNewBlocksModel(document, modelFrame);
        }

        // Only the unsymmetrised frame defines the widget. Bake each pointer's
        // reflection and nonuniform scale into its own mesh.
        internal static Matrix4x4 NewBlocksFrame(Matrix4x4 frame)
        {
            var size = frame.lossyScale;
            float uniform = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            return Matrix4x4.TRS(frame.MultiplyPoint3x4(Vector3.zero), frame.rotation, uniform * Vector3.one);
        }

        internal Matrix4x4 BlocksModelFrame(PeltzerFile document) =>
            BlocksDisplayFrame() * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS) *
            Matrix4x4.Translate(-document.GetModelOrigin());

        internal static ModelWidget PlaceNewBlocksModel(PeltzerFile document, Matrix4x4 modelFrame)
        {
            var canvas = App.Scene.ActiveCanvas;
            var pose = TrTransform.TRS(modelFrame.MultiplyPoint3x4(Vector3.zero), modelFrame.rotation, 1);
            float uniform = modelFrame.lossyScale.x;
            var error = document.SerializationLimitError();
            if (error != null)
            {
                OutputWindowScript.Error(error);
                return null;
            }
            return PlaceBlocksDocument(document, "Blocks Model", canvas, pose,
                uniform / (canvas.Pose.scale * App.METERS_TO_UNITS));
        }

        private static PeltzerFile AddPlacedShapes(PeltzerFile source, MMesh shape, Matrix4x4 worldToNative,
            IReadOnlyList<(Matrix4x4 Frame, Color Color)> placements,
            PeltzerMaterial material)
        {
            var result = source == null
                ? BlocksPalette.Empty(App.Scene.ActiveCanvas.PaletteState?.Draft)
                : new PeltzerFile(source.metadata, source.zoomFactor,
                    new List<PeltzerMaterial>(source.materials), new List<MMesh>(source.meshes));
            var ids = BlocksModelImporter.MeshIds(result);
            var origin = result.GetModelOrigin();
            var reserved = BlocksModelImporter.ReservedMaterialIds(result);
            foreach (var placement in placements)
            {
                var paint = BlocksModelImporter.PaintMaterial(result, placement.Color, ref reserved, material);
                if (reserved.Add(paint.materialId)) result.materials.Add(paint);
                result.meshes.Add(CopyBlocksPart(shape, ids.Next(), MMesh.GROUP_NONE,
                    worldToNative * placement.Frame, _ => paint.materialId, origin));
            }
            return result;
        }

        // Includes the X reflection on paired OBJ imports. Individual part
        // transforms are relative to this frame, in Open Brush units.
        private Matrix4x4 BlocksDisplayFrame() => GetMeshes()[0].transform.parent.localToWorldMatrix;

        // Empty slots retain an offset so the native document origin stays fixed.
        // Reuse them in order, without moving any surviving part or reusing its ID.
        private static int NextBlocksSlot(List<MMesh> meshes, int originalCount, ref int cursor, int append)
        {
            while (cursor < originalCount)
            {
                int slot = cursor++;
                if (meshes[slot].faceCount == 0) return slot;
            }
            return append;
        }

        // Run once per edit, before slot reuse and undo recording. Boolean Split
        // can already have appended parts, so reserve IDs from the entire result.
        private static void SeparateBlocksSolids(PeltzerFile source, PeltzerFile after, List<int> selectedSlots)
        {
            var meshes = after.meshes;
            BlocksModelImporter.IdAllocator ids = null;
            int NextId() => (ids ??= BlocksModelImporter.MeshIds(after)).Next();
            int count = meshes.Count;
            for (int i = 0; i < count; ++i)
            {
                var mesh = meshes[i];
                if (mesh.faceCount == 0 || (i < source.meshes.Count &&
                    (mesh == source.meshes[i] || mesh.SharesTopology(source.meshes[i])))) continue;
                var parts = MeshMath.SplitDisconnectedSolids(mesh, NextId);
                if (parts == null) continue;
                meshes[i] = parts[0];
                bool selected = selectedSlots?.Contains(i) == true;
                for (int j = 1; j < parts.Count; ++j)
                {
                    if (selected) selectedSlots.Add(meshes.Count);
                    meshes.Add(parts[j]);
                }
            }
        }

        private static void PlaceAddedParts(PeltzerFile source, List<MMesh> meshes, List<int> selectedSlots)
        {
            int originalCount = source.meshes.Count;
            if (meshes.Count <= originalCount) return;
            var origin = source.GetModelOrigin();
            int cursor = 0, append = originalCount;
            var remap = selectedSlots == null ? null : new int[meshes.Count - originalCount];
            for (int i = originalCount; i < meshes.Count; ++i)
            {
                var part = meshes[i];
                int slot = NextBlocksSlot(meshes, originalCount, ref cursor, append);
                var offset = slot < originalCount ? meshes[slot].offset : origin;
                if (!part.offset.Equals(offset))
                {
                    var delta = Quaternion.Inverse(part.rotation) * (part.offset - offset);
                    part = part.CloneTransformed(Matrix4x4.Translate(delta),
                        part.id, part.groupId, offset, part.rotation);
                }
                meshes[slot] = part;
                if (slot == append) ++append;
                if (remap != null) remap[i - originalCount] = slot;
            }
            if (append < meshes.Count) meshes.RemoveRange(append, meshes.Count - append);
            if (remap == null) return;
            for (int i = 0; i < selectedSlots.Count; ++i)
                if (selectedSlots[i] >= originalCount) selectedSlots[i] = remap[selectedSlots[i] - originalCount];
        }

        private static ModelWidget PlaceBlocksDocument(PeltzerFile document, string name, CanvasScript canvas,
            TrTransform pose, float size, ConversionSources combinedSelection = null)
        {
            var model = new Model($"{name} {Guid.NewGuid():N}.blocks");
            try
            {
                model.LoadBlocks(document, new List<string>());
                var command = new CreateWidgetCommand(WidgetManager.m_Instance.ModelWidgetPrefab, pose,
                    forceTransform: true, skipIntroAnimation: combinedSelection != null);
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(combinedSelection == null
                    ? (BaseCommand)command : new ConvertSelectionCommand(combinedSelection, command));
                var widget = (ModelWidget)command.Widget;
                widget.LoadingFromSketch = true;
                widget.Model = model;
                widget.AdoptBlocksDocument(document);
                widget.Show(true, false);
                widget.SetCanvas(canvas);
                widget.transform.SetPositionAndRotation(pose.translation, pose.rotation);
                if (combinedSelection != null)
                {
                    widget.RestoreSignedWidgetSize(size);
                    widget.Group = combinedSelection.CommonGroup;
                }
                else widget.SetSignedWidgetSize(size);
                command.SetWidgetCost(widget.GetTiltMeterCost());
                return widget;
            }
            finally
            {
                model.ReleaseFromCatalog();
            }
        }

        internal void ExtrudeBlocksFace(int meshId, int faceId, float distance)
            => EditBlocksMesh(meshId, mesh => FaceExtrusion.PullFace(mesh, faceId, distance));

        internal bool SubdivideBlocksFace(int meshId, int faceId, FaceSubdivision.Endpoint first, FaceSubdivision.Endpoint second)
            => EditBlocksMesh(meshId, mesh => FaceSubdivision.SplitFace(mesh, faceId, first, second,
                Config.AllowNoncoplanarFaces));

        internal bool MoveBlocksVertices(int meshId, IReadOnlyList<int> vertices, Matrix4x4 motion)
            => EditBlocksMesh(meshId, mesh =>
            {
                var result = MeshReshape.MoveVertices(mesh, vertices, new MeshReshape.Motion(motion),
                    null, Config.AllowNoncoplanarFaces, out var affected);
                return affected?.Count > 0 ? result : null;
            });

        internal bool PaintBlocksFace(BlocksTool.FaceHit hit, Color32 color, bool wholeMesh = false,
            BlocksSurfaceStroke stroke = null)
        {
            if (hit.Widget != this) return false;
            return EditBlocksDocument(doc => PaintBlocksFaces(doc, new[] { (hit, color) }, wholeMesh, null),
                stroke: stroke);
        }

        // All pointers sample one immutable document. Accumulate the face
        // colours before creating any replacement meshes or updating the widget.
        internal static PeltzerFile PaintBlocksFaces(PeltzerFile source,
            IReadOnlyList<(BlocksTool.FaceHit Hit, Color32 Color)> hits, bool wholeMesh,
            PeltzerMaterial selected)
        {
            var result = new PeltzerFile(source.metadata, source.zoomFactor, source.materials,
                new List<MMesh>(source.meshes));
            HashSet<int> reserved = null;
            Dictionary<int, Dictionary<int, int>> faces = null;
            bool changed = false;
            foreach (var (hit, color) in hits)
            {
                if (!hit.Matches(source)) return null;
                int slot = hit.DocumentIndex;
                var material = BlocksModelImporter.PaintMaterial(result, color, ref reserved, selected);
                int id = material.materialId;
                if (!result.materials.Exists(m => m.materialId == id))
                {
                    if (result.materials == source.materials)
                        result.materials = new List<PeltzerMaterial>(source.materials);
                    result.materials.Add(material);
                    reserved?.Add(id);
                }

                if (wholeMesh || hits.Count == 1)
                {
                    var painted = hit.Mesh.Paint(id, wholeMesh ? null : hit.Face.id);
                    if (painted == null) continue;
                    result.meshes[slot] = painted;
                    changed = true;
                }
                else
                {
                    faces ??= new Dictionary<int, Dictionary<int, int>>();
                    if (!faces.TryGetValue(slot, out var colors)) faces.Add(slot, colors = new Dictionary<int, int>());
                    colors.TryAdd(hit.Face.id, id);
                }
            }
            if (faces != null)
            {
                foreach (var entry in faces)
                {
                    var painted = source.meshes[entry.Key].PaintFaces(entry.Value);
                    if (painted == null) continue;
                    result.meshes[entry.Key] = painted;
                    changed = true;
                }
            }
            if (!changed) return null;
            return result;
        }

        internal bool ApplyBlocksRevision(PeltzerFile before, PeltzerFile after, BlocksSurfaceStroke stroke,
            List<ModelWidget> absorbed = null, List<int> selectedSlots = null) =>
            after != null && EditBlocksDocument(current => current == before ? after : null, selectedSlots, stroke, absorbed);

        internal bool EraseBlocksMeshes(IReadOnlyList<BlocksTool.FaceHit> parts, BlocksSurfaceStroke stroke = null)
        {
            if (parts.Count == 0) return false;
            return EditBlocksMeshes(source =>
            {
                // Keep the original slots and offsets. Reject the whole group if
                // even one target no longer belongs to the displayed revision.
                var meshes = new List<MMesh>(source.meshes);
                foreach (var part in parts)
                {
                    if (part.Widget != this || !part.Matches(source) || part.Mesh.faceCount == 0) return null;
                    meshes[part.DocumentIndex] = part.Mesh.EmptyCopy();
                }
                return meshes;
            }, stroke: stroke);
        }

        // Each hit identifies an element on the original revision. Resolve it
        // by ID on the evolving mesh, never by picking the replacement surface.
        internal static PeltzerFile PreviewDissolve(PeltzerFile source, IReadOnlyList<BlocksTool.FaceHit> hits,
            bool allowNoncoplanar, out IReadOnlyCollection<int> changed,
            out (string limit, string warning) rejection)
        {
            changed = null;
            rejection = default;
            var meshes = new List<MMesh>(source.meshes);
            try
            {
                foreach (var hit in hits)
                {
                    if (!hit.Matches(source)) return null;
                    int slot = hit.DocumentIndex;
                    var mesh = meshes[slot];
                    if (mesh.faceCount == 0) continue;
                    var ids = hit.Face.vertexIds;
                    MMesh result;
                    IReadOnlyCollection<int> affected;
                    if (hit.Kind == BlocksTool.Element.Face)
                    {
                        if (!mesh.HasFace(hit.Face.id)) continue;
                        result = MeshDissolve.PreviewDeleteFace(mesh, hit.Face.id, allowNoncoplanar, out affected);
                    }
                    else if (hit.Kind == BlocksTool.Element.Vertex)
                    {
                        int id = ids[hit.Index];
                        if (!mesh.HasVertex(id)) continue;
                        result = MeshDissolve.PreviewDeleteVertex(mesh, id, allowNoncoplanar, out affected);
                    }
                    else
                    {
                        int a = ids[hit.Index], b = ids[(hit.Index + 1) % ids.Count];
                        if (mesh != hit.Mesh && (!mesh.reverseTable.TryGetValue(a, out var incident) ||
                            !incident.Any(id => MeshMath.HasEdge(mesh.GetFace(id).vertexIds, a, b)))) continue;
                        result = MeshDissolve.PreviewDeleteEdge(mesh, a, b, allowNoncoplanar, out affected);
                    }
                    if (result == null) return null;
                    rejection.limit = result.SerializationLimitError();
                    if (rejection.limit != null) return null;
                    meshes[slot] = result;
                    // The local preview patch is relative to one input revision.
                    // Multiple dissolves on a part require the combined topology.
                    if (slot == hits[0].DocumentIndex) changed = mesh == hit.Mesh ? affected : null;
                }
                return new PeltzerFile(source.metadata, source.zoomFactor, source.materials, meshes);
            }
            catch (Exception ex)
            {
                rejection.warning = ex.Message;
                return null;
            }
        }

        private bool EditBlocksMesh(int meshId, Func<MMesh, MMesh> edit)
        {
            return EditBlocksMeshes(source =>
            {
                int index = source.meshes.FindIndex(mesh => mesh.id == meshId);
                if (index < 0) throw new ArgumentException($"Unknown Blocks mesh ID {meshId}.");
                return ReplacePart(source, index, edit(source.meshes[index]));
            });
        }

        private static List<MMesh> ReplacePart(PeltzerFile source, int index, MMesh edited) =>
            edited == null ? null : new List<MMesh>(source.meshes) { [index] = edited };

        // An edit can retain a selection by adding its new document indices to
        // selectedSlots. Layer adoption remaps them to their final display slots.
        internal bool EditBlocksMeshes(Func<PeltzerFile, List<MMesh>> edit, PeltzerMaterial material = null,
            List<int> selectedSlots = null, BlocksSurfaceStroke stroke = null)
        {
            return EditBlocksDocument(source =>
            {
                var meshes = edit(source);
                if (meshes == null) return null;
                var materials = source.materials;
                if (material != null && !materials.Exists(m => m.materialId == material.materialId))
                {
                    materials = new List<PeltzerMaterial>(materials) { material };
                }
                return new PeltzerFile(source.metadata, source.zoomFactor, materials, meshes);
            }, selectedSlots, stroke);
        }

        private bool EditBlocksDocument(Func<PeltzerFile, PeltzerFile> edit,
            List<int> selectedSlots = null, BlocksSurfaceStroke stroke = null, List<ModelWidget> absorbed = null)
        {
            if (Pinned || !gameObject.activeInHierarchy || !string.IsNullOrEmpty(Subtree) ||
                MultiplayerManager.m_Instance?.State == ConnectionState.IN_ROOM) return false;
            if (this is EditableModelWidget) return false;
            var source = EditableBlocksDocument ?? Model?.BlocksSource;
            if (source == null) return false;
            var after = edit(source);
            if (after == null) return false;
            var meshes = after.meshes;
            if (meshes.All(mesh => mesh.faceCount == 0))
            {
                BlocksSurfaceStroke.Record(new HideWidgetCommand(this), stroke);
                return true;
            }
            SeparateBlocksSolids(source, after, selectedSlots);
            PlaceAddedParts(source, meshes, selectedSlots);
            string limitError = after.SerializationLimitError(source);
            if (limitError != null)
            {
                OutputWindowScript.Error(limitError);
                return false;
            }
            var destination = LayerBlocksModel(Canvas);
            if (destination != null && destination != this)
            {
                if (!destination.CanExtendBlocksModel(Canvas)) return false;
                var frame = BlocksDisplayFrame();
                return destination.AbsorbBlocksDocument(after, frame, this, selectedSlots, stroke);
            }
            if (destination == null && Canvas.PaletteState?.Draft is { } draft)
            {
                after = BlocksPalette.Adopt(draft, after);
                if (after.SerializationLimitError(source) is { } issue)
                {
                    OutputWindowScript.Error(issue);
                    return false;
                }
            }
            // Native imports already carry their original polygon topology.
            var command = new EditBlocksMeshCommand(this, after);
            if (absorbed != null)
                foreach (var original in absorbed) new HideWidgetCommand(original, command, propagate: false);
            BlocksSurfaceStroke.Record(command, stroke);
            return true;
        }

        private bool TryRepaintOwnedMesh(PeltzerFile previous, PeltzerFile next)
        {
            if (previous == null || next == null || previous.meshes.Count != next.meshes.Count) return false;
            int slot = -1;
            for (int i = 0; i < next.meshes.Count; i++)
            {
                if (previous.meshes[i] == next.meshes[i]) continue;
                if (slot >= 0) return false;
                slot = i;
            }
            // Never mutate catalog meshes or another widget's render data.
            if (slot < 0 || !m_BlocksMeshes.TryGetValue(slot, out var mesh) || mesh == null) return false;
            var before = previous.meshes[slot];
            var after = next.meshes[slot];
            if (before.id != after.id || before.groupId != after.groupId ||
                after == Model.BlocksSource.meshes.ElementAtOrDefault(slot) ||
                !before.offset.Equals(after.offset) || !before.rotation.Equals(after.rotation) ||
                !before.SharesTopology(after) || !before.SharesVertexPositions(after)) return false;
            return BlocksModelImporter.TryRepaint(mesh, before, after, previous, next);
        }

        private bool OnlyGroupsChanged(PeltzerFile before, PeltzerFile after)
        {
            if (before == after || before.materials != after.materials || before.meshes.Count != after.meshes.Count)
                return false;
            // Undo to an import must release any owned replacements.
            if (after == Model.BlocksSource && m_BlocksMeshes.Count != 0) return false;
            bool changed = false;
            for (int i = 0; i < before.meshes.Count; i++)
            {
                var a = before.meshes[i];
                var b = after.meshes[i];
                if (a == b) continue;
                if (a.id != b.id || !a.SharesRenderData(b)) return false;
                changed = true;
            }
            return changed;
        }

        internal void SetBlocksDocument(PeltzerFile document, bool snapshotOnly = false)
        {
            var template = Model.BlocksSource;
            var previous = EditableBlocksDocument ?? template;
            var next = document ?? template;
            bool paletteOnly = previous.meshes == next.meshes && previous.materials != next.materials;
            if (paletteOnly || TryRepaintOwnedMesh(EditableBlocksDocument, document) ||
                OnlyGroupsChanged(previous, next))
            {
                if (paletteOnly) RefreshLinkedFinishes(previous, next);
                EditableBlocksDocument = document;
                BlocksSnapshotOnly = snapshotOnly;
                return;
            }
            var parts = m_ModelInstance.GetComponentsInChildren<BlocksMeshPart>(true).ToList();
            var replacements = new Dictionary<int, Mesh>();
            var slotMap = new Dictionary<int, int[]>();
            var origin = template.GetModelOrigin();
            Dictionary<int, PeltzerMaterial> colors = null;
            try
            {
                // A grouped edit can rebuild many parts. Unity copies the buffers
                // on upload, so keep a single scratch set for this revision.
                BlocksModelImporter.MeshBuffers buffers = null;
                for (int i = 0; i < next.meshes.Count; i++)
                {
                    var source = next.meshes[i];
                    if ((i < previous.meshes.Count && source == previous.meshes[i]) ||
                        (i < template.meshes.Count && source == template.meshes[i])) continue;
                    // Empty slots preserve the file origin but have no display geometry.
                    if (source.faceCount == 0) continue;
                    var mesh = new Mesh { name = $"Mesh {source.id}" };
                    replacements.Add(i, mesh);
                    colors ??= next.materials.ToDictionary(material => material.materialId);
                    slotMap[i] = BlocksModelImporter.FillMesh(mesh, source, colors,
                        buffers: buffers ??= new BlocksModelImporter.MeshBuffers());
                }
            }
            catch
            {
                foreach (var mesh in replacements.Values) Destroy(mesh);
                throw;
            }

            int previousCost = GetTiltMeterCost();
            bool hierarchyChanged = next.meshes.Count != previous.meshes.Count;
            HashSet<int> existingSlots = null;
            BlocksMeshPart[] siblings = null;
            List<Renderer> expandedRenderers = null;
            for (int i = 0; i < next.meshes.Count; i++)
            {
                var source = next.meshes[i];
                // Paint and vertex edits cannot introduce a new renderer. Only
                // appended or previously empty slots need a hierarchy lookup.
                if (source.faceCount == 0 || (i < previous.meshes.Count && previous.meshes[i].faceCount > 0))
                    continue;
                existingSlots ??= new HashSet<int>(parts.Select(p => p.DocumentIndex));
                if (existingSlots.Contains(i)) continue;
                // The model and its snap ghost each own a sibling set of parts.
                siblings ??= parts.GroupBy(p => p.transform.parent).Select(g => g.First()).ToArray();
                foreach (var sibling in siblings)
                {
                    var added = Instantiate(sibling, sibling.transform.parent);
                    added.name = $"Mesh {source.id}";
                    added.DocumentIndex = i;
                    added.OriginalMesh = null;
                    parts.Add(added);
                }
                hierarchyChanged = true;
            }
            foreach (var part in parts)
            {
                int i = part.DocumentIndex;
                if (i >= next.meshes.Count)
                {
                    part.gameObject.SetActive(false);
                    var hidden = part.GetComponent<MeshFilter>();
                    hidden.sharedMesh = null;
                    TransparentShell.Set(hidden, false);
                    continue;
                }
                var source = next.meshes[i];
                if (i < previous.meshes.Count && source == previous.meshes[i]) continue;
                bool visible = source.faceCount > 0;
                if (i >= previous.meshes.Count || previous.meshes[i].id != source.id)
                    part.name = $"Mesh {source.id}";
                hierarchyChanged |= part.gameObject.activeSelf != visible;
                part.gameObject.SetActive(visible);
                part.transform.localPosition = (source.offset - origin) * App.METERS_TO_UNITS;
                part.transform.localRotation = source.rotation;
                var mesh = replacements.TryGetValue(i, out var replacement) ? replacement : part.OriginalMesh;
                var filter = part.GetComponent<MeshFilter>();
                filter.sharedMesh = visible ? mesh : null;
                if (!visible || mesh == null)
                {
                    TransparentShell.Set(filter, false);
                    continue;
                }
                // Preserve renderer materials and ghost overrides. New parts inherit the
                // source material layout when cloning or splitting an existing mesh.
                if (!slotMap.TryGetValue(i, out var slots))
                {
                    // Undo can restore the imported mesh. Resolve its layout once
                    // for the displayed part and the matching snap ghost.
                    colors ??= next.materials.ToDictionary(m => m.materialId);
                    slots = template.meshes[i].GetFaces().Select(f => BlocksModelImporter.MaterialSlot(f.properties.materialId, colors))
                        .Append(0).Distinct().OrderBy(slot => slot).ToArray();
                    slotMap.Add(i, slots);
                }
                if (m_SnapGhost == null || !part.transform.IsChildOf(m_SnapGhost))
                    BlocksModelImporter.UpdateShell(part, slots, colors);
                // Selection caches only active renderers. A restored slot may
                // have been hidden when the cache was built, just like a new part.
                bool appeared = i >= previous.meshes.Count || previous.meshes[i].faceCount == 0;
                if (!part.MaterialSlots.SequenceEqual(slots) || (appeared && m_InitialMaterials != null))
                    UpdateBlocksMaterialSlots(part, slots, colors, ref expandedRenderers);
                if (part.TryGetComponent(out BoxCollider collider))
                {
                    collider.center = mesh.bounds.center;
                    collider.size = mesh.bounds.size;
                }
            }
            if (expandedRenderers != null) m_WidgetRenderers = expandedRenderers.ToArray();
            foreach (int i in m_BlocksMeshes.Keys.ToArray())
            {
                if (i < next.meshes.Count && i < previous.meshes.Count && next.meshes[i] == previous.meshes[i]) continue;
                Destroy(m_BlocksMeshes[i]);
                m_BlocksMeshes.Remove(i);
            }
            foreach (var pair in replacements) m_BlocksMeshes.Add(pair.Key, pair.Value);
            EditableBlocksDocument = document;
            BlocksSnapshotOnly = snapshotOnly;
            // A clone can inherit several palette and topology edits at once.
            // Parts still sharing the template mesh also need the current finish.
            if (snapshotOnly && previous.materials != next.materials) RefreshLinkedFinishes(previous, next);
            if (hierarchyChanged)
            {
                m_ObjModelScript.UpdateAllMeshChildren();
                HierarchyUtils.RecursivelySetMaterialBatchID(m_ModelInstance, m_BatchId);
            }
            m_ObjModelScript.InvalidateMeshVertexCount();
            var vertices = m_ObjModelScript.GetNumVertsInMeshes();
            WidgetManager.m_Instance.AdjustModelVertCount(vertices - m_NumVertsTrackedByWidgetManager);
            m_NumVertsTrackedByWidgetManager = vertices;
            var cost = GetTiltMeterCost();
            if (previousCost != cost)
            {
                TiltMeterScript.m_Instance.AdjustMeterWithWidget(previousCost, up: false);
                TiltMeterScript.m_Instance.AdjustMeterWithWidget(cost, up: true);
            }
            {
                // Native bounds include each mesh pose. The display origin is fixed at import.
                var bounds = next.meshes.First(mesh => mesh.faceCount != 0).bounds;
                foreach (var mesh in next.meshes)
                    if (mesh.faceCount != 0) bounds.Encapsulate(mesh.bounds);
                var nativeBounds = new Bounds((bounds.center - origin) * App.METERS_TO_UNITS,
                    bounds.size * App.METERS_TO_UNITS);
                // Parts share the import coordinate root, which reflects X for paired
                // model.obj files. Express native document bounds in widget display space.
                var displayFrame = transform.worldToLocalMatrix * GetMeshes()[0].transform.parent.localToWorldMatrix;
                m_MeshBounds = BlocksSnapGeometry.TransformBounds(nativeBounds, displayFrame);
            }
            m_BoxCollider.transform.localPosition = MeshBounds.center;
            m_BoxCollider.size = MeshBounds.size + m_ContainerBloat;
            if (SelectionManager.m_Instance.IsWidgetSelected(this)) SelectionManager.m_Instance.UpdateSelectionWidget();
        }

        private static void ReadBlocksPayloads(SceneFileInfo file, string[] paths, byte[][] bytes)
        {
            var templates = paths.Length > 1 ? new Dictionary<Hash128, int>() : null;
            using var buffer = new MemoryStream();
            for (int i = 0; i < paths.Length; i++)
            {
                string path = paths[i];
                const string prefix = "blocks/widgets/";
                if (file == null || path == null || !path.StartsWith(prefix, StringComparison.Ordinal) ||
                    !path.EndsWith(".blocks", StringComparison.OrdinalIgnoreCase)) continue;
                string leaf = path.Substring(prefix.Length);
                if (leaf.Length == ".blocks".Length || leaf.Contains("..") ||
                    leaf.IndexOfAny(new[] { '/', '\\', ':', '\0' }) >= 0) continue;
                try
                {
                    using var input = file.GetReadStream(path);
                    if (input == null) continue;
                    buffer.SetLength(0);
                    input.CopyTo(buffer);
                    if (templates != null && buffer.Length > 0)
                    {
                        var data = buffer.GetBuffer();
                        int length = (int)buffer.Length;
                        var key = Hash128.Compute(data, 0, length);
                        if (templates.TryGetValue(key, out int earlier) &&
                            data.AsSpan(0, length).SequenceEqual(bytes[earlier]))
                        {
                            bytes[i] = bytes[earlier];
                            continue;
                        }
                        templates[key] = i;
                    }
                    bytes[i] = buffer.ToArray();
                }
                catch (IOException ex)
                {
                    Debug.LogWarning($"[BlocksLoad] Cannot read {path}: {ex.Message}");
                }
            }
        }

        private static bool CreateEmbeddedBlocksWidgets(TiltModels75 entry, SceneFileInfo file)
        {
            string[] paths = entry.EditableBlocksPaths;
            var bytes = new byte[paths.Length][];
            var models = new Dictionary<byte[], Model>();
            var created = new List<ModelWidget>();
            int completed = 0;
            try
            {
                // Preserve available payloads for a resave if any member fails to load.
                ReadBlocksPayloads(file, paths, bytes);
                if (entry.RawTransforms?.Length != paths.Length || entry.EditableVoxPaths != null ||
                    entry.RawTransforms.Any(xf => !xf.IsFinite() || xf.scale == 0) ||
                    paths.Length == 0 || bytes.Any(data => data == null) ||
                    entry.Subtrees?.Any(subtree => !string.IsNullOrEmpty(subtree)) == true)
                    throw new InvalidDataException("Incomplete embedded Blocks widget index.");

                // Match normal widget duplication. Only the immutable template is
                // shared. Each placement keeps its own pose and editable revision.
                foreach (var data in bytes)
                {
                    if (models.ContainsKey(data)) continue;
                    var model = new Model(entry.FilePath ?? $"EmbeddedBlocks_{Guid.NewGuid():N}.blocks");
                    models.Add(data, model);
                    model.LoadBlocks(data, new List<string>());
                }
                for (int i = 0; i < bytes.Length; i++)
                {
                    CreateEmbeddedWidget(models[bytes[i]], entry, i, blocks: true, created: created);
                    completed++;
                }
                return true;
            }
            catch (Exception ex)
            {
                // The retained record includes every placement, including any we already showed.
                for (int i = created.Count - 1; i >= 0; --i)
                {
                    var widget = created[i];
                    if (widget == null) continue;
                    if (i < completed)
                        TiltMeterScript.m_Instance.AdjustMeterWithWidget(widget.GetTiltMeterCost(), up: false);
                    widget.gameObject.SetActive(false);
                    WidgetManager.m_Instance.UnregisterGrabWidget(widget.gameObject);
                    Destroy(widget.gameObject);
                }
                entry.MissingBlocksBytes = bytes;
                Debug.LogWarning($"[BlocksLoad] Cannot restore '{entry.FilePath}': {ex.Message}");
                return false;
            }
            finally
            {
                foreach (var model in models.Values) model.ReleaseFromCatalog();
            }
        }

        // Keep live slider changes widget-local. Imported materials can be shared
        // with other instances, and caching each intermediate value would leak them.
        private readonly Dictionary<int, Material> m_LinkedFinishes = new();

        private void RefreshLinkedFinishes(PeltzerFile previous, PeltzerFile next)
        {
            // Appending a duplicate (or undoing it) leaves existing slots intact.
            Dictionary<int, PeltzerMaterial> colors = null;
            for (int i = 0; i < Math.Min(previous.materials.Count, next.materials.Count); ++i)
            {
                var entry = next.materials[i];
                var old = previous.materials[i];
                if (entry == old) continue;
                if (old.materialId != entry.materialId || !old.finish.HasValue || !entry.finish.HasValue)
                    continue;

                int id = entry.materialId;
                var settings = BlocksModelImporter.Settings(entry.finish.Value);
                var color = BlocksPalette.ColorOf(entry);
                if (!m_LinkedFinishes.TryGetValue(id, out var material))
                    m_LinkedFinishes.Add(id, MeshEditing.EditableModelMaterialRenderer.Create(settings, color));
                else MeshEditing.EditableModelMaterialRenderer.Apply(material, settings, color);
                bool shellChanged = BlocksModelImporter.NeedsShell(old.finish) != BlocksModelImporter.NeedsShell(entry.finish);
                List<Renderer> expanded = null;
                foreach (var part in m_ModelInstance.GetComponentsInChildren<BlocksMeshPart>(true))
                {
                    if (!part.gameObject.activeSelf || Array.IndexOf(part.MaterialSlots, id) < 0 ||
                        (m_SnapGhost != null && part.transform.IsChildOf(m_SnapGhost))) continue;
                    if (shellChanged || m_InitialMaterials != null)
                        colors ??= next.materials.ToDictionary(m => m.materialId);
                    if (shellChanged) BlocksModelImporter.UpdateShell(part, part.MaterialSlots, colors);
                    UpdateBlocksMaterialSlots(part, part.MaterialSlots, colors, ref expanded, id);
                }
                if (expanded != null) m_WidgetRenderers = expanded.ToArray();
            }
        }

        private void UpdateBlocksMaterialSlots(BlocksMeshPart part, int[] slots, Dictionary<int, PeltzerMaterial> colors,
            ref List<Renderer> expandedRenderers, int refreshId = -1)
        {
            var renderer = part.GetComponent<MeshRenderer>();
            Material[] previous = renderer.sharedMaterials;
            Material[] previousInstances = null;
            if (m_InitialMaterials != null && m_InitialMaterials.TryGetValue(renderer, out var initial))
            {
                previous = initial;
                previousInstances = m_NewMaterials[renderer];
            }

            bool isGhost = m_SnapGhost != null && part.transform.IsChildOf(m_SnapGhost);
            bool register = !isGhost && m_InitialMaterials != null && previousInstances == null;
            if (register)
            {
                expandedRenderers ??= new List<Renderer>(m_WidgetRenderers);
                expandedRenderers.Add(renderer);
            }
            var materials = new Material[slots.Length];
            var instances = register || previousInstances != null ? new Material[slots.Length] : null;
            for (int i = 0; i < slots.Length; i++)
            {
                // Never cache a sibling's transient highlight as the original material.
                // A ghost keeps the override even as paint adds or removes slots.
                int old = isGhost ? 0 : register ? -1 : Array.IndexOf(part.MaterialSlots, slots[i]);
                if (old >= 0 && slots[i] != refreshId)
                {
                    materials[i] = previous[old];
                    if (instances != null) instances[i] = previousInstances[old];
                    continue;
                }

                var material = slots[i] == refreshId ? m_LinkedFinishes[refreshId] :
                    BlocksModelImporter.ResolveMaterial(slots[i], colors, Model);
                materials[i] = material;
                if (instances == null) continue;
                if (!m_BlocksKeywordMaterials.TryGetValue(material, out var instance))
                {
                    instance = new Material(material);
                    m_BlocksKeywordMaterials.Add(material, instance);
                }
                else if (slots[i] == refreshId)
                {
                    instance.shader = material.shader;
                    instance.CopyPropertiesFromMaterial(material);
                }
                instance.shaderKeywords = material.shaderKeywords;
                foreach (var keyword in m_Keywords) instance.EnableKeyword(keyword);
                instances[i] = instance;
            }

            if (instances != null)
            {
                m_InitialMaterials[renderer] = materials;
                m_NewMaterials[renderer] = instances;
            }
            renderer.sharedMaterials = instances != null && m_Keywords.Count > 0 ? instances : materials;
            part.MaterialSlots = slots;
        }

        private void ReleaseBlocksMeshes()
        {
            foreach (var material in m_BlocksKeywordMaterials.Values) Destroy(material);
            m_BlocksKeywordMaterials.Clear();
            foreach (var material in m_LinkedFinishes.Values) Destroy(material);
            m_LinkedFinishes.Clear();
            foreach (var mesh in m_BlocksMeshes.Values) Destroy(mesh);
            m_BlocksMeshes.Clear();
        }
    }
}
