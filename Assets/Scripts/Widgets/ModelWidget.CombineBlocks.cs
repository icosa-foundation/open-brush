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
            var customColors = new Dictionary<int, int>();
            var usedMaterials = new HashSet<int>();
            int nextGroup = 1;
            foreach (ModelWidget widget in selected)
            {
                var shape = widget as EditableModelWidget;
                var source = shape != null ? shape.GetBlocksTopology() : widget.EditableBlocksDocument ?? widget.Model.BlocksSource;
                var groups = new Dictionary<int, int> { [MMesh.GROUP_NONE] = MMesh.GROUP_NONE };
                var materials = new Dictionary<int, int>();
                int firstMesh = result.meshes.Count;

                int MapMaterial(Face face)
                {
                    int oldId = face.properties.materialId;
                    if (materials.TryGetValue(oldId, out int id)) return id;
                    var color = BlocksModelImporter.FaceColor(source, face);
                    int rgb = (color.r << 16) | (color.g << 8) | color.b;
                    if (BlocksModelImporter.IsNativeMaterial(oldId)) id = oldId;
                    else if (!customColors.TryGetValue(rgb, out id))
                    {
                        id = 32 + customColors.Count;
                        customColors.Add(rgb, id);
                    }
                    if (usedMaterials.Add(id)) result.materials.Add(new PeltzerMaterial(id, rgb));
                    materials.Add(oldId, id);
                    return id;
                }

                void AddPart(MMesh mesh, Matrix4x4 partToWorld, Quaternion partRotation)
                {
                    if (mesh.faceCount == 0) return;
                    var frame = worldToModel * partToWorld * Matrix4x4.Scale(Vector3.one * units);
                    var partBasis = Quaternion.Inverse(rotation) * partRotation;
                    if (!groups.TryGetValue(mesh.groupId, out int group))
                    {
                        group = nextGroup++;
                        groups.Add(mesh.groupId, group);
                    }
                    result.meshes.Add(CopyBlocksPart(mesh, result.meshes.Count, group, frame, partBasis, MapMaterial));
                }

                if (shape != null) AddPart(source.meshes[0], shape.BlocksLocalToWorld, shape.transform.rotation);
                else
                {
                    foreach (var filter in widget.GetMeshes())
                    {
                        if (filter.TryGetComponent(out BlocksMeshPart part))
                            AddPart(source.meshes[part.DocumentIndex], filter.transform.localToWorldMatrix, filter.transform.rotation);
                    }
                }
                if (result.meshes.Count == firstMesh ||
                    result.meshes.Count - firstMesh != source.meshes.Count(mesh => mesh.faceCount > 0))
                {
                    OutputWindowScript.Error("Could not read all parts of the selected Blocks models.");
                    return;
                }
            }
            if (result.materials.Count > SerializationConsts.MAX_MATERIALS_PER_FILE ||
                result.meshes.Count > SerializationConsts.MAX_MESHES_PER_FILE)
            {
                OutputWindowScript.Error("The selection exceeds the Blocks file's mesh or material limit.");
                return;
            }

            // The native importer subtracts the mean part offset. Place the widget at that same point.
            var center = result.meshes.Aggregate(Vector3.zero, (sum, mesh) => sum + mesh.offset) / result.meshes.Count;
            var pose = TrTransform.TRS(modelToWorld.MultiplyPoint3x4(center), rotation, 1);
            PlaceBlocksDocument(result, "Combined Blocks Model", canvas, pose, 1, combinedSelection: selected);
        }

        private static MMesh CopyBlocksPart(MMesh mesh, int id, int group, Matrix4x4 frame, Quaternion rotation,
            Func<Face, int> mapMaterial, Vector3? fixedOffset = null)
        {
            // Keep the part's axes for subsequent Move and Snap operations. Bake its scale into the vertices.
            var linear = Matrix4x4.Rotate(Quaternion.Inverse(rotation)) * frame;
            var translation = fixedOffset.HasValue ? linear.MultiplyPoint3x4(Vector3.zero) : Vector3.zero;
            var vertices = mesh.GetVertices().ToDictionary(v => v.id,
                v => new Vertex(v.id, linear.MultiplyVector(v.loc) + translation));
            var faces = new Dictionary<int, Face>(mesh.faceCount);
            bool mirrored = linear.determinant < 0;
            foreach (var face in mesh.GetFaces())
            {
                var winding = mirrored ? face.vertexIds.Reverse().ToList().AsReadOnly() : face.vertexIds;
                faces.Add(face.id, new Face(face.id, winding, vertices, new FaceProperties(mapMaterial(face))));
            }
            var remixIds = mesh.remixIds == null ? null : new HashSet<string>(mesh.remixIds);
            return new MMesh(id, fixedOffset ?? frame.MultiplyPoint3x4(Vector3.zero), rotation, vertices, faces, group, remixIds);
        }
    }
}
