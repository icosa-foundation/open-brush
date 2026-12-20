// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using UnityEngine;
using UnityEngine.Rendering;

namespace TiltBrush
{
    // Replaces only the rendered surfaces. Picking continues to use the original document.
    internal sealed class BlocksResultPreview
    {
        private readonly List<(Renderer renderer, bool wasHidden)> m_Sources = new();
        private readonly List<(Mesh mesh, Matrix4x4 pose, Material[] materials, bool split)> m_Pieces = new();
        private readonly List<Mesh> m_DisplayMeshes = new();
        private BlocksModelImporter.MeshBuffers m_Buffers;
        private Material m_SplitTint;
        private Model m_PlacementOwner;
        private int m_Layer;

        internal bool HasPreview => m_Sources.Count != 0 || m_Pieces.Count != 0;

        private void ReplaceRenderer(Renderer renderer)
        {
            m_Sources.Add((renderer, renderer.forceRenderingOff));
            m_Layer = renderer.gameObject.layer;
        }

        internal void HideImport(ModelWidget widget)
        {
            foreach (var filter in widget.GetMeshes()) ReplaceRenderer(filter.GetComponent<Renderer>());
        }

        internal void BuildPlacement(PeltzerFile document, int layer)
        {
            ResetPieces();
            m_Layer = layer;
            var colors = document.materials.ToDictionary(m => m.materialId);
            m_PlacementOwner ??= new Model("Blocks union preview.blocks");
            foreach (var part in document.meshes)
                if (part.faceCount > 0) AddPiece(part, m_PlacementOwner, colors, false);
        }

        internal void Build(ModelWidget widget, PeltzerFile source, List<MMesh> result,
            PeltzerMaterial paint = null, bool distinguishSplit = false, List<PeltzerMaterial> palette = null)
        {
            ResetPieces();
            var colors = (palette ?? source.materials).ToDictionary(m => m.materialId);
            if (paint != null) colors[paint.materialId] = paint;
            foreach (var filter in widget.GetMeshes())
            {
                int index = 0;
                if (widget is not EditableModelWidget)
                {
                    if (!filter.TryGetComponent(out BlocksMeshPart native)) continue;
                    index = native.DocumentIndex;
                }
                if (source.meshes[index] == result[index]) continue;
                ReplaceRenderer(filter.GetComponent<Renderer>());
            }
            for (int i = 0; i < result.Count; ++i)
            {
                var part = result[i];
                if (part.faceCount == 0 || (i < source.meshes.Count && part == source.meshes[i])) continue;
                AddPiece(part, widget.Model, colors, distinguishSplit && i >= source.meshes.Count);
            }
        }

        private void AddPiece(MMesh part, Model owner, Dictionary<int, PeltzerMaterial> colors, bool split)
        {
            // Refill a display mesh when the cutter moves. The previous
            // frame's immutable native revision is never modified.
            if (m_Pieces.Count == m_DisplayMeshes.Count)
            {
                var created = new Mesh { name = "Blocks edit preview" };
                created.MarkDynamic();
                m_DisplayMeshes.Add(created);
            }
            var mesh = m_DisplayMeshes[m_Pieces.Count];
            mesh.Clear();
            try
            {
                var slots = BlocksModelImporter.FillMesh(mesh, part, colors,
                    buffers: m_Buffers ??= new BlocksModelImporter.MeshBuffers(), preview: true);
                var pose = part.GetTransform() * Matrix4x4.Scale(Vector3.one / App.METERS_TO_UNITS);
                m_Pieces.Add((mesh, pose, slots.Select(i => BlocksModelImporter.ResolveMaterial(i, colors, owner)).ToArray(),
                    split));
            }
            catch
            {
                Clear();
                throw;
            }
        }

        internal void Draw(Matrix4x4 modelToWorld)
        {
            foreach (var source in m_Sources)
                if (source.renderer != null) source.renderer.forceRenderingOff = true;
            foreach (var piece in m_Pieces)
            {
                var frame = modelToWorld * piece.pose;
                for (int slot = 0; slot < piece.materials.Length; ++slot)
                {
                    Graphics.DrawMesh(piece.mesh, frame, piece.materials[slot], m_Layer, null, slot);
                    if (!piece.split) continue;
                    if (m_SplitTint == null)
                    {
                        m_SplitTint = new Material(Resources.Load<Shader>("Shaders/BlocksTargetTint"));
                        m_SplitTint.SetColor("_Tint", new Color(0, 1, 1, 0.45f));
                    }
                    Graphics.DrawMesh(piece.mesh, frame, m_SplitTint, m_Layer, null, slot, null,
                        ShadowCastingMode.Off, false);
                }
            }
        }

        internal void ResetPieces()
        {
            foreach (var source in m_Sources)
                if (source.renderer != null) source.renderer.forceRenderingOff = source.wasHidden;
            m_Sources.Clear();
            m_Pieces.Clear();
        }

        internal void Clear()
        {
            ResetPieces();
            foreach (var mesh in m_DisplayMeshes) Object.Destroy(mesh);
            m_DisplayMeshes.Clear();
            m_Buffers = null;
            m_PlacementOwner?.ReleaseFromCatalog();
            m_PlacementOwner = null;
        }

        internal void Dispose()
        {
            Clear();
            if (m_SplitTint != null) Object.Destroy(m_SplitTint);
        }
    }
}
