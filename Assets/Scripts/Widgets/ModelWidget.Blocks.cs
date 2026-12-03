// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using OpenBrush.Multiplayer;
using UnityEngine;

namespace TiltBrush
{
    public partial class ModelWidget
    {
        internal PeltzerFile EditableBlocksDocument { get; private set; }
        private readonly Dictionary<int, Mesh> m_BlocksMeshes = new Dictionary<int, Mesh>();

        internal static ModelWidget PlaceBlocksCube(Vector3 worldCenter, float worldHalfSize)
        {
            var cube = Primitives.AxisAlignedBox(0, Vector3.zero, Vector3.one * 0.05f, 21);
            var document = new PeltzerFile(new Metadata("", "", ""), 1,
                new List<PeltzerMaterial> { new PeltzerMaterial(21, 0xffffff) }, new List<MMesh> { cube });
            var model = new Model($"Blocks Cube {Guid.NewGuid():N}.blocks");
            try
            {
                model.LoadBlocks(document, new List<string>());
                var canvas = App.Scene.ActiveCanvas;
                var pose = TrTransform.TRS(worldCenter, canvas.transform.rotation, 1);
                var command = new CreateWidgetCommand(WidgetManager.m_Instance.ModelWidgetPrefab, pose,
                    forceTransform: true);
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(command);
                var widget = (ModelWidget)command.Widget;
                widget.LoadingFromSketch = true;
                widget.Model = model;
                // A new primitive has no library file, including before its first edit.
                widget.EditableBlocksDocument = document;
                widget.Show(true, false);
                widget.SetCanvas(canvas);
                widget.transform.SetPositionAndRotation(worldCenter, pose.rotation);
                widget.SetSignedWidgetSize(worldHalfSize / (canvas.Pose.scale * 0.05f * App.METERS_TO_UNITS));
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

        internal bool MoveBlocksVertices(int meshId, IReadOnlyList<int> vertices, Matrix4x4 motion)
            => EditBlocksMesh(meshId, mesh => MeshReshape.MoveVertices(mesh, vertices, motion));

        private bool EditBlocksMesh(int meshId, Func<MMesh, MMesh> edit)
        {
            if (Pinned || !gameObject.activeInHierarchy || !string.IsNullOrEmpty(Subtree) ||
                MultiplayerManager.m_Instance?.State == ConnectionState.IN_ROOM)
                throw new InvalidOperationException("Blocks editing requires a visible, unpinned whole model in a local sketch.");
            var source = EditableBlocksDocument ?? Model?.BlocksSource;
            if (source == null) throw new InvalidOperationException("This widget has no native Blocks topology.");
            int index = source.meshes.FindIndex(mesh => mesh.id == meshId);
            if (index < 0) throw new ArgumentException($"Unknown Blocks mesh ID {meshId}.");

            var edited = edit(source.meshes[index]);
            if (edited == null) return false;
            var meshes = new List<MMesh>(source.meshes) { [index] = edited };
            // Share immutable, unaffected meshes between revisions, duplicates and the catalog.
            var after = new PeltzerFile(source.metadata, source.zoomFactor, source.materials, meshes);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new EditBlocksMeshCommand(this, after));
            return true;
        }

        internal void SetBlocksDocument(PeltzerFile document)
        {
            var template = Model.BlocksSource;
            var previous = EditableBlocksDocument ?? template;
            var next = document ?? template;
            var parts = m_ModelInstance.GetComponentsInChildren<BlocksMeshPart>(true);
            var replacements = new Dictionary<int, Mesh>();
            try
            {
                var colors = next.materials.ToDictionary(material => material.materialId, material => material.color);
                for (int i = 0; i < next.meshes.Count; i++)
                {
                    if (next.meshes[i] == previous.meshes[i] || next.meshes[i] == template.meshes[i]) continue;
                    var mesh = new Mesh { name = $"Mesh {next.meshes[i].id}" };
                    replacements.Add(i, mesh);
                    BlocksModelImporter.FillMesh(mesh, next.meshes[i], colors);
                }
            }
            catch
            {
                foreach (var mesh in replacements.Values) Destroy(mesh);
                throw;
            }

            // Extrusion retains the material slots. The visible renderer and its snap ghost
            // can both use the replacement geometry with their existing instance materials.
            int previousCost = GetTiltMeterCost();
            foreach (var part in parts)
            {
                int i = part.DocumentIndex;
                if (next.meshes[i] != previous.meshes[i])
                    part.GetComponent<MeshFilter>().sharedMesh =
                        replacements.TryGetValue(i, out var mesh) ? mesh : part.OriginalMesh;
            }
            for (int i = 0; i < next.meshes.Count; i++)
            {
                if (next.meshes[i] == previous.meshes[i]) continue;
                if (m_BlocksMeshes.Remove(i, out var old)) Destroy(old);
                if (replacements.TryGetValue(i, out var mesh)) m_BlocksMeshes.Add(i, mesh);
            }
            EditableBlocksDocument = document;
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
            if (document != null)
            {
                // Native bounds include each mesh pose. The display origin is fixed at import.
                var origin = Vector3.zero;
                foreach (var mesh in template.meshes) origin += mesh.offset;
                origin /= template.meshes.Count;
                var bounds = next.meshes.First(mesh => mesh.faceCount != 0).bounds;
                foreach (var mesh in next.meshes)
                    if (mesh.faceCount != 0) bounds.Encapsulate(mesh.bounds);
                m_MeshBounds = new Bounds((bounds.center - origin) * App.METERS_TO_UNITS,
                    bounds.size * App.METERS_TO_UNITS);
            }
            m_BoxCollider.transform.localPosition = MeshBounds.center;
            m_BoxCollider.size = MeshBounds.size + m_ContainerBloat;
            if (SelectionManager.m_Instance.IsWidgetSelected(this)) SelectionManager.m_Instance.UpdateSelectionWidget();
        }

        private static bool CreateEmbeddedBlocksWidgets(TiltModels75 entry, SceneFileInfo file)
        {
            string[] paths = entry.EditableBlocksPaths;
            var bytes = new byte[paths.Length][];
            var models = new List<Model>(paths.Length);
            try
            {
                // Read every available payload first. If any part of a group fails to load, the
                // missing-model record can carry the original bytes through a subsequent save.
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
                        using var buffer = new MemoryStream();
                        input.CopyTo(buffer);
                        bytes[i] = buffer.ToArray();
                    }
                    catch (IOException ex)
                    {
                        Debug.LogWarning($"[BlocksLoad] Cannot read {path}: {ex.Message}");
                    }
                }
                if (entry.RawTransforms?.Length != paths.Length || entry.EditableVoxPaths != null ||
                    paths.Length == 0 || bytes.Any(data => data == null) ||
                    entry.Subtrees?.Any(subtree => !string.IsNullOrEmpty(subtree)) == true)
                    throw new InvalidDataException("Incomplete embedded Blocks widget index.");

                foreach (byte[] data in bytes)
                {
                    var model = new Model(entry.FilePath ?? $"EmbeddedBlocks_{Guid.NewGuid():N}.blocks");
                    models.Add(model);
                    model.LoadBlocks(data, new List<string>());
                }
                for (int i = 0; i < models.Count; i++)
                    CreateEmbeddedWidget(models[i], entry, i, blocks: true);
                return true;
            }
            catch (Exception ex)
            {
                entry.MissingBlocksBytes = bytes;
                Debug.LogWarning($"[BlocksLoad] Cannot restore '{entry.FilePath}': {ex.Message}");
                return false;
            }
            finally
            {
                foreach (var model in models) model.ReleaseFromCatalog();
            }
        }

        private void ReleaseBlocksMeshes()
        {
            foreach (var mesh in m_BlocksMeshes.Values) Destroy(mesh);
            m_BlocksMeshes.Clear();
        }
    }
}
