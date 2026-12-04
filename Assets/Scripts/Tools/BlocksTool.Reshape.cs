// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using UnityEngine;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private sealed class ReshapePart
        {
            public FaceHit Hit;
            public int[] Vertices;
            public Matrix4x4 Frame;
            public Renderer SourceRenderer;
            public bool WasHidden;
            public Mesh Surface;
            public Material[] Materials;
            public int[] Slots;
            public MMesh Candidate;
            public MMesh Accepted;
        }

        private readonly List<ReshapePart> m_ReshapeParts = new();
        private Dictionary<int, int> m_ReshapeColors;
        private Matrix4x4 m_ReshapePose;
        private int? m_ReshapeWeld;
        private bool m_ReshapeValid;

        private void BeginReshapePreview()
        {
            var document = m_Target.Widget is EditableModelWidget shape ? shape.GetBlocksTopology() :
                m_Target.Widget.EditableBlocksDocument ?? m_Target.Widget.Model.BlocksSource;
            m_ReshapeColors = document.materials.ToDictionary(m => m.materialId, m => m.color);
            foreach (var group in m_Selection.GroupBy(h => h.Mesh))
            {
                var hit = group.First();
                var renderer = hit.Part.GetComponent<Renderer>();
                var slots = hit.Part.TryGetComponent(out BlocksMeshPart nativePart) ?
                    nativePart.MaterialSlots : new[] { 0 };
                m_ReshapeParts.Add(new ReshapePart
                {
                    Hit = hit,
                    Vertices = group.SelectMany(ElementIds).Distinct().ToArray(),
                    Frame = hit.LocalToWorld * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS),
                    SourceRenderer = renderer,
                    WasHidden = renderer.forceRenderingOff,
                    Slots = slots,
                    Materials = nativePart != null ? renderer.sharedMaterials :
                        new[] { BlocksModelImporter.SlotMaterial(0) }
                });
            }
            m_ReshapePose = Matrix4x4.identity;
            m_ReshapeWeld = null;
            m_ReshapeValid = true;
            SketchMemoryScript.m_Instance.CommandUndo += CancelReshape;
            SketchMemoryScript.m_Instance.CommandRedo += CancelReshape;
        }

        private void CancelReshape(BaseCommand command) => CancelGesture();

        private void OnApplicationFocus(bool focused)
        {
            if (!focused && m_ReshapeParts.Count > 0) CancelGesture();
        }

        private void OnDisable()
        {
            if (m_ReshapeParts.Count > 0) CancelGesture();
        }

        private void ClearReshapePreview()
        {
            if (m_ReshapeParts.Count == 0) return;
            if (SketchMemoryScript.m_Instance != null)
            {
                SketchMemoryScript.m_Instance.CommandUndo -= CancelReshape;
                SketchMemoryScript.m_Instance.CommandRedo -= CancelReshape;
            }
            foreach (var part in m_ReshapeParts)
            {
                if (part.SourceRenderer != null) part.SourceRenderer.forceRenderingOff = part.WasHidden;
                if (part.Surface != null) Destroy(part.Surface);
            }
            m_ReshapeParts.Clear();
            m_ReshapeColors = null;
            if (m_Material != null) m_Material.color = Color.cyan;
        }

        private void UpdateReshapePreview(Matrix4x4 motion, bool held)
        {
            if (!motion.Equals(m_ReshapePose) || m_SnapVertex != m_ReshapeWeld)
            {
                m_ReshapePose = motion;
                m_ReshapeWeld = m_SnapVertex;
                m_ReshapeValid = EvaluateReshape(motion, held);
            }
            if (held)
            {
                foreach (var part in m_ReshapeParts)
                {
                    if (part.Accepted == null || part.WasHidden) continue;
                    for (int slot = 0; slot < part.Slots.Length; ++slot)
                        Graphics.DrawMesh(part.Surface, part.Hit.LocalToWorld, part.Materials[slot],
                            part.SourceRenderer.gameObject.layer, null, slot);
                }
                m_Outline.enabled = false;
                m_Material.color = m_ReshapeValid ? Color.cyan : Color.red;
                DrawSelected(motion, true);
                return;
            }

            var widget = m_Target.Widget;
            var edits = m_ReshapeParts.Where(p => p.Accepted != null).ToDictionary(p => p.Hit.Mesh, p => p.Accepted);
            CancelGesture();
            if (edits.Count > 0)
                widget.EditBlocksMeshes(doc => doc.meshes.Select(mesh => edits.GetValueOrDefault(mesh, mesh)).ToList());
        }

        private bool EvaluateReshape(Matrix4x4 motion, bool preview)
        {
            const float tolerance = 0.001f * App.METERS_TO_UNITS;
            bool moved = m_ReshapeParts.Any(part => part.Vertices.Any(id =>
            {
                var point = part.Hit.Vertex(id);
                return (motion.MultiplyPoint3x4(point) - point).sqrMagnitude > tolerance * tolerance;
            }));
            foreach (var part in m_ReshapeParts)
            {
                part.Candidate = moved ? MeshReshape.MoveVertices(part.Hit.Mesh, part.Vertices,
                    part.Frame.inverse * motion * part.Frame, m_ReshapeWeld) : null;
                if (moved && part.Candidate == null) return false;
            }
            // Accept all selected parts together. An invalid sample leaves the previous surfaces visible.
            foreach (var part in m_ReshapeParts)
            {
                part.Accepted = part.Candidate;
                if (!preview) continue;
                if (moved)
                {
                    if (part.Surface == null)
                    {
                        part.Surface = new Mesh { name = "Blocks reshape preview" };
                        part.Surface.MarkDynamic();
                    }
                    part.Surface.Clear();
                    BlocksModelImporter.FillMesh(part.Surface, part.Accepted, m_ReshapeColors, part.Slots);
                }
                part.SourceRenderer.forceRenderingOff = moved || part.WasHidden;
            }
            return true;
        }
    }
}
