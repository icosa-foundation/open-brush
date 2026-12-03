// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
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

        internal void ExtrudeBlocksFace(int meshId, int faceId, float distance)
        {
            if (Pinned || !gameObject.activeInHierarchy || !string.IsNullOrEmpty(Subtree) ||
                MultiplayerManager.m_Instance?.State == ConnectionState.IN_ROOM)
                throw new InvalidOperationException("Blocks editing requires a visible, unpinned whole model in a local sketch.");
            var source = EditableBlocksDocument ?? Model?.BlocksSource;
            if (source == null) throw new InvalidOperationException("This widget has no native Blocks topology.");
            int index = source.meshes.FindIndex(mesh => mesh.id == meshId);
            if (index < 0) throw new ArgumentException($"Unknown Blocks mesh ID {meshId}.");

            var meshes = new List<MMesh>(source.meshes);
            meshes[index] = FaceExtrusion.PullFace(meshes[index], faceId, distance);
            // Share immutable, unaffected meshes between revisions, duplicates and the catalog.
            var after = new PeltzerFile(source.metadata, source.zoomFactor, source.materials, meshes);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new ExtrudeBlocksFaceCommand(this, after));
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

        private void ReleaseBlocksMeshes()
        {
            foreach (var mesh in m_BlocksMeshes.Values) Destroy(mesh);
            m_BlocksMeshes.Clear();
        }
    }
}
