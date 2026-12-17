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
        private sealed class PreviewPart
        {
            public FaceHit Hit;
            public int[] Vertices;
            public Dictionary<int, Vector3> FaceNormals;
            public MeshReshape.Motion Motion;
            public Vector3 MovedVertex(int id) => Frame.MultiplyPoint3x4(
                Motion.Apply(id, Hit.Mesh.VertexPositionInMeshCoords(id)));
            public int[] Faces;
            public Matrix4x4 Frame;
            public Renderer SourceRenderer;
            public bool WasHidden;
            public Mesh Surface;
            public Material[] Materials;
            public int[] Slots;
            public MMesh Candidate;
            public MMesh Accepted;
            public int? AcceptedWeld;
            public Mesh RejectedSurface;
            private Vector3[] m_RejectedPositions;
            private Dictionary<int, int> m_RejectedIndices;

            // Keep the last valid surface visible underneath the attempted reshape.
            // Only triangulate original faces incident to moved vertices. The rejected
            // pose may have collapsed edges and cannot safely be triangulated.
            public void UpdateRejectedSurface()
            {
                if (RejectedSurface == null)
                {
                    var mesh = Hit.Mesh;
                    var faces = new HashSet<int>();
                    foreach (int id in Vertices) faces.UnionWith(mesh.reverseTable[id]);
                    m_RejectedIndices = new Dictionary<int, int>();
                    var indices = new List<int>();
                    void Add(int id)
                    {
                        if (!m_RejectedIndices.TryGetValue(id, out int index))
                        {
                            index = m_RejectedIndices.Count;
                            m_RejectedIndices.Add(id, index);
                        }
                        indices.Add(index);
                    }
                    foreach (int id in faces)
                    {
                        foreach (var tri in mesh.GetFace(id).GetTriangulation(mesh))
                        {
                            Add(tri.vertId0);
                            Add(tri.vertId1);
                            Add(tri.vertId2);
                        }
                    }
                    m_RejectedPositions = new Vector3[m_RejectedIndices.Count];
                    foreach (var pair in m_RejectedIndices)
                        m_RejectedPositions[pair.Value] = mesh.VertexPositionInMeshCoords(pair.Key);
                    RejectedSurface = new Mesh { name = "Blocks rejected reshape",
                        indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                    RejectedSurface.MarkDynamic();
                    RejectedSurface.vertices = m_RejectedPositions;
                    RejectedSurface.SetTriangles(indices, 0, false);
                }
                foreach (int id in Vertices)
                {
                    if (m_RejectedIndices.TryGetValue(id, out int index))
                        m_RejectedPositions[index] = Motion.Apply(id, Hit.Mesh.VertexPositionInMeshCoords(id));
                }
                RejectedSurface.vertices = m_RejectedPositions;
                RejectedSurface.RecalculateBounds();
            }
        }

        private readonly List<PreviewPart> m_PreviewParts = new();
        private readonly BlocksTargetPreview m_RejectedPreview = new();
        private Dictionary<int, int> m_PreviewColors;
        private bool m_ProjectFaces;
        private bool m_PreviewProjectFaces;
        private bool m_PreviewAllowNoncoplanar;
        private float? m_NormalPull;
        private float? m_PreviewNormalPull;
        private Matrix4x4 m_PreviewPose;
        private int? m_PreviewWeld;
        private bool m_PreviewValid;
        private bool m_HasHeldSurface;
        private Vector3 m_TaperCenter;

        private void BeginSurfacePreview()
        {
            var document = m_Target.Widget is EditableModelWidget shape ? shape.GetBlocksTopology() :
                m_Target.Widget.EditableBlocksDocument ?? m_Target.Widget.Model.BlocksSource;
            m_PreviewColors = document.materials.ToDictionary(m => m.materialId, m => m.color);
            foreach (var group in m_Selection.GroupBy(h => h.Mesh))
            {
                var hit = group.First();
                var renderer = hit.Part.GetComponent<Renderer>();
                var slots = hit.Part.TryGetComponent(out BlocksMeshPart nativePart) ?
                    nativePart.MaterialSlots : new[] { 0 };
                m_PreviewParts.Add(new PreviewPart
                {
                    Hit = hit,
                    Vertices = group.SelectMany(ElementIds).Distinct().ToArray(),
                    FaceNormals = Mode == EditMode.Reshape
                        ? MeshReshape.FaceNormals(group.Where(h => h.Kind == Element.Face).Select(h => h.Face))
                        : null,
                    Motion = new MeshReshape.Motion(Matrix4x4.identity),
                    Faces = Mode == EditMode.Extrude ? group.Select(h => h.Face.id).ToArray() : null,
                    Frame = hit.LocalToWorld * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS),
                    SourceRenderer = renderer,
                    WasHidden = renderer.forceRenderingOff,
                    Slots = slots,
                    Materials = nativePart != null ? renderer.sharedMaterials :
                        new[] { BlocksModelImporter.SlotMaterial(0) }
                });
            }
            if (Mode == EditMode.Extrude)
            {
                var sum = Vector3.zero;
                int count = 0;
                foreach (var part in m_PreviewParts)
                {
                    foreach (int id in part.Vertices) sum += part.Hit.Vertex(id);
                    count += part.Vertices.Length;
                }
                m_TaperCenter = sum / count;
            }
            m_HasHeldSurface = false;
            m_PreviewProjectFaces = false;
            m_PreviewNormalPull = null;
            m_PreviewPose = Matrix4x4.identity;
            m_PreviewWeld = null;
            m_PreviewValid = true;
            SketchMemoryScript.m_Instance.CommandUndo += CancelSurfaceDrag;
            SketchMemoryScript.m_Instance.CommandRedo += CancelSurfaceDrag;
        }

        private void CancelSurfaceDrag(BaseCommand command) => CancelGesture();

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) CancelPendingPreview();
        }

        private void OnDisable() => CancelPendingPreview();

        private void CancelPendingPreview()
        {
            if (InputBlocked() || m_CheckedCandidates.Count != 0 || m_DissolveHover.Face != null)
                CancelGesture();
        }

        private void ClearSurfacePreview()
        {
            if (m_PreviewParts.Count == 0) return;
            if (SketchMemoryScript.m_Instance != null)
            {
                SketchMemoryScript.m_Instance.CommandUndo -= CancelSurfaceDrag;
                SketchMemoryScript.m_Instance.CommandRedo -= CancelSurfaceDrag;
            }
            foreach (var part in m_PreviewParts)
            {
                if (part.SourceRenderer != null) part.SourceRenderer.forceRenderingOff = part.WasHidden;
                if (part.Surface != null) Destroy(part.Surface);
                if (part.RejectedSurface != null) Destroy(part.RejectedSurface);
            }
            m_PreviewParts.Clear();
            m_PreviewColors = null;
        }

        private void UpdateSurfacePreview(Matrix4x4 motion, bool held, Vector3 tip)
        {
            bool allowNoncoplanar = Config.AllowNoncoplanarFaces;
            if (allowNoncoplanar != m_PreviewAllowNoncoplanar ||
                !motion.Equals(m_PreviewPose) || m_SnapVertex != m_PreviewWeld ||
                m_NormalPull != m_PreviewNormalPull || m_ProjectFaces != m_PreviewProjectFaces)
            {
                m_PreviewAllowNoncoplanar = allowNoncoplanar;
                m_PreviewProjectFaces = m_ProjectFaces;
                m_PreviewNormalPull = m_NormalPull;
                m_PreviewPose = motion;
                m_PreviewWeld = m_SnapVertex;
                m_PreviewValid = EvaluateSurface(motion, held);
                if (held && !m_PreviewValid && Mode == EditMode.Reshape)
                {
                    foreach (var part in m_PreviewParts)
                        if (!part.WasHidden) part.UpdateRejectedSurface();
                }
            }
            if (held)
            {
                m_HasHeldSurface = true;
                bool drewGrab = false;
                foreach (var part in m_PreviewParts)
                {
                    if (part.Hit.Mesh == m_Target.Mesh && !part.WasHidden)
                    {
                        var revision = part.Accepted ?? m_Target.Mesh;
                        var hover = m_Target;
                        // An extrusion replaces the base loop with new cap vertices. A full taper can remove the cap.
                        if (Mode == EditMode.Extrude) revision.TryGetFace(m_Target.Face.id, out hover.Face);
                        drewGrab = DrawTopology(m_Target, revision, tip, hover, part.AcceptedWeld) && hover.Face != null;
                    }
                    if (!m_PreviewValid && part.RejectedSurface != null && !part.WasHidden)
                        m_RejectedPreview.DrawMesh(part.RejectedSurface, part.Frame,
                            part.SourceRenderer.gameObject.layer, new Color(1, 0.05f, 0.02f, 0.48f));
                    if (part.Accepted == null || part.WasHidden) continue;
                    for (int slot = 0; slot < part.Slots.Length; ++slot)
                        Graphics.DrawMesh(part.Surface, part.Hit.LocalToWorld, part.Materials[slot],
                            part.SourceRenderer.gameObject.layer, null, slot);
                }
                m_Outline.enabled = false;
                m_Material.color = m_PreviewValid ? Color.cyan : Color.red;
                if (drewGrab && m_PreviewValid && m_Selection.Count == 1)
                    PreparePreviewLines(0, false);
                else DrawSelected(motion, true);
                return;
            }

            CommitSurfacePreview();
        }

        private void CommitSurfacePreview()
        {
            var widget = m_Target.Widget;
            var edits = m_PreviewParts.Where(p => p.Accepted != null).ToDictionary(p => p.Hit.Mesh, p => p.Accepted);
            CancelGesture();
            if (edits.Count > 0)
                widget.EditBlocksMeshes(doc => doc.meshes.Select(mesh => edits.GetValueOrDefault(mesh, mesh)).ToList());
        }

        private bool EvaluateSurface(Matrix4x4 motion, bool preview)
        {
            const float tolerance = 0.001f * App.METERS_TO_UNITS;
            foreach (var part in m_PreviewParts)
                part.Motion = new MeshReshape.Motion(part.Frame.inverse * motion * part.Frame,
                    m_PreviewProjectFaces ? part.FaceNormals : null);
            bool moved = m_PreviewParts.Any(part => part.Vertices.Any(id =>
                (part.MovedVertex(id) - part.Hit.Vertex(id)).sqrMagnitude > tolerance * tolerance));
            float mergeDistance = m_Taper != 1 ? 0.01f : 0;
            foreach (var part in m_PreviewParts)
            {
                if (!moved)
                {
                    part.Candidate = null;
                    continue;
                }
                if (Mode != EditMode.Extrude)
                    part.Candidate = MeshReshape.MoveVertices(part.Hit.Mesh, part.Vertices, part.Motion,
                        m_PreviewWeld, m_PreviewAllowNoncoplanar);
                else if (m_PreviewNormalPull.HasValue)
                {
                    float distance = m_PreviewNormalPull.Value;
                    var shift = m_Target.PullVector.normalized * distance;
                    var taper = part.Frame.inverse * Matrix4x4.Translate(-shift) * motion * part.Frame;
                    part.Candidate = FaceExtrusion.PullAlongNormals(part.Hit.Mesh, part.Faces, taper,
                        mergeDistance, distance / part.Frame.MultiplyVector(Vector3.right).magnitude,
                        m_PreviewAllowNoncoplanar);
                }
                else part.Candidate = FaceExtrusion.PullFaces(part.Hit.Mesh, part.Faces, part.Motion.Transform,
                    mergeDistance, m_PreviewAllowNoncoplanar);
                if (part.Candidate == null || part.Candidate.SerializationLimitError() != null) return false;
            }
            // Accept all selected parts together. An invalid sample leaves the previous surfaces visible.
            foreach (var part in m_PreviewParts)
            {
                part.Accepted = part.Candidate;
                part.AcceptedWeld = moved ? m_SnapVertex : null;
                if (!preview) continue;
                if (moved)
                {
                    if (part.Surface == null)
                    {
                        part.Surface = new Mesh { name = "Blocks surface preview" };
                        part.Surface.MarkDynamic();
                    }
                    part.Surface.Clear();
                    BlocksModelImporter.FillMesh(part.Surface, part.Accepted, m_PreviewColors, part.Slots);
                }
                part.SourceRenderer.forceRenderingOff = moved || part.WasHidden;
            }
            return true;
        }
    }
}
