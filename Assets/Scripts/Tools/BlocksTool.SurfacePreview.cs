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
        private BlocksModelImporter.MeshBuffers m_SurfaceBuffers;

        private sealed class PreviewPart
        {
            public FaceHit Hit;
            public Dictionary<int, PeltzerMaterial> Colors;
            public int[] Vertices;
            public Dictionary<int, Vector3> FaceNormals;
            public Dictionary<Vector3, Vector3> FaceOffsets;
            private Vector3[] m_Directions;
            private bool m_HasFaceOffset;

            public bool HasGridMotion(Vector3 translation) => m_HasFaceOffset ||
                (FaceNormals.Count < Vertices.Length && !translation.Equals(Vector3.zero));

            // Faces can cross a normal step without crossing an XYZ step.
            // Sample once per direction, even for a large coplanar patch.
            public bool ProjectFaces(Vector3 worldDelta, float worldGrid)
            {
                if (Symmetry != null) return Symmetry.ProjectFaces(worldDelta, worldGrid);
                if (FaceNormals == null || FaceNormals.Count == 0) return false;
                m_Directions ??= FaceNormals.Values.Distinct().ToArray();
                FaceOffsets ??= new Dictionary<Vector3, Vector3>(m_Directions.Length);
                bool changed = false;
                m_HasFaceOffset = false;
                foreach (var normal in m_Directions)
                {
                    var axis = Frame.MultiplyVector(normal);
                    float scale = axis.magnitude;
                    float distance = scale > 0
                        ? MeshReshape.NormalDistance(worldDelta, axis / scale, worldGrid) / scale : 0;
                    var offset = normal * distance;
                    m_HasFaceOffset |= distance != 0;
                    if (FaceOffsets.TryGetValue(normal, out var previous) && previous.Equals(offset)) continue;
                    FaceOffsets[normal] = offset;
                    changed = true;
                }
                return changed;
            }

            public SymmetricMotion Symmetry;
            public MeshReshape.Motion Motion;
            public Vector3 MovedVertex(int id) => Frame.MultiplyPoint3x4(
                Motion.Apply(id, Hit.Mesh.VertexPositionInMeshCoords(id)));
            public bool HasMoved()
            {
                foreach (int id in Vertices)
                    if ((MovedVertex(id) - Hit.Vertex(id)).sqrMagnitude > HandJitter * HandJitter) return true;
                return false;
            }

            public int[] Faces;
            public HashSet<(int start, int end)> CollapsedCaps;
            public Matrix4x4 Taper;
            public float? NormalDistance;
            private FaceExtrusion.Selection m_Extrusion;
            public FaceExtrusion.Selection Extrusion
            {
                get
                {
                    if (m_Extrusion == null || m_Extrusion.AlongNormals != NormalDistance.HasValue)
                        m_Extrusion = new FaceExtrusion.Selection(Hit.Mesh, Faces, NormalDistance.HasValue,
                            sharedMotion: Symmetry?.MultipleDrivers == true);
                    return m_Extrusion;
                }
            }

            public Vector3 CapPoint(Face face, int id)
            {
                if (!NormalDistance.HasValue) return MovedVertex(id);
                float distance = NormalDistance.Value;
                // Incompatible planes have no shared corner. Show the gap between individual caps.
                if (!Extrusion.TryGetNormalOffset(face.id, id, distance, out var offset))
                    offset = face.normal * distance;
                var start = Hit.Mesh.VertexPositionInMeshCoords(id);
                var cap = Symmetry != null ? Motion.Apply(id, start) : Taper.MultiplyPoint3x4(start);
                return Frame.MultiplyPoint3x4(cap + offset);
            }

            public IReadOnlyCollection<int> AffectedFaces;
            private HashSet<int> m_OriginalFaces;

            public HashSet<int> OriginalFaces
            {
                get
                {
                    if (m_OriginalFaces != null) return m_OriginalFaces;
                    m_OriginalFaces = new HashSet<int>();
                    foreach (int id in Vertices) m_OriginalFaces.UnionWith(Hit.Mesh.reverseTable[id]);
                    return m_OriginalFaces;
                }
            }
            public Matrix4x4 Frame;
            public Renderer SourceRenderer;
            public bool WasHidden;
            public Mesh Surface;
            public Mesh Stationary;
            public bool DrawStationary;
            private HashSet<int> m_Patch;
            private HashSet<int> m_Upload;

            public void UploadSurface(Dictionary<int, PeltzerMaterial> colors, BlocksModelImporter.MeshBuffers buffers)
            {
                if (Surface == null)
                {
                    Surface = new Mesh { name = "Blocks surface preview" };
                    Surface.MarkDynamic();
                    // An extra draw only pays for localized edits. Keep transparent
                    // materials together so their sorting and slot order never change.
                    if (Slots.Length == 1 && Slots[0] == 0 && Hit.Mesh.faceCount >= 256 &&
                        Vertices.Length * 2 < Hit.Mesh.vertexCount)
                    {
                        var patch = Faces == null ? OriginalFaces : new HashSet<int>(Faces);
                        if (patch.Count * 4 <= Hit.Mesh.faceCount) m_Patch = patch;
                    }
                }
                Surface.Clear();
                DrawStationary = m_Patch != null;
                if (DrawStationary)
                {
                    // A weld may also rewrite faces incident to a stationary corner.
                    // Use a full upload for that sample, retaining the original split
                    // for subsequent samples from the same immutable source.
                    foreach (int id in AffectedFaces)
                    {
                        if (m_Patch.Contains(id) || !Hit.Mesh.HasFace(id)) continue;
                        DrawStationary = false;
                        break;
                    }
                }
                if (DrawStationary)
                {
                    if (Stationary == null)
                    {
                        Stationary = new Mesh { name = "Blocks stationary preview" };
                        BlocksModelImporter.FillMesh(Stationary, Hit.Mesh, colors, Slots, buffers, m_Patch,
                            exclude: true, preview: true);
                    }
                    m_Upload ??= new HashSet<int>();
                    m_Upload.Clear();
                    m_Upload.UnionWith(m_Patch);
                    m_Upload.UnionWith(AffectedFaces);
                }
                BlocksModelImporter.FillMesh(Surface, Accepted, colors, Slots, buffers,
                    DrawStationary ? m_Upload : null, preview: true);
            }

            public Material[] Materials;
            public int[] Slots;
            public MMesh Candidate;
            public IReadOnlyCollection<int> CandidateFaces;
            public MMesh Accepted;
            public int? AcceptedWeld;
            // An automatic join removes the stationary corner. Read the accepted
            // result so feedback follows the actual repair, including at tiny scales.
            public bool AutoWelded => AcceptedWeld == null && Accepted != null &&
                Accepted.vertexCount < Hit.Mesh.vertexCount;
            public Mesh RejectedSurface;
            private Vector3[] m_RejectedPositions;
            private Dictionary<int, int> m_RejectedIndices;

            // Keep the last valid surface visible underneath the attempted reshape.
            // Only triangulate original faces incident to moved vertices. The rejected
            // pose may have collapsed edges and cannot safely be triangulated.
            public Vector3 RejectedVertex(int id) => m_RejectedIndices.TryGetValue(id, out int index)
                ? Frame.MultiplyPoint3x4(m_RejectedPositions[index]) : Hit.Vertex(id);

            public void UpdateRejectedSurface()
            {
                if (RejectedSurface == null)
                {
                    var mesh = Hit.Mesh;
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
                    foreach (int id in OriginalFaces)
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
                    RejectedSurface = new Mesh
                    {
                        name = "Blocks rejected reshape",
                        indexFormat = UnityEngine.Rendering.IndexFormat.UInt32
                    };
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
        private bool m_ProjectFaces;
        private bool m_GridStep;
        private bool m_PreviewGridStep;
        private bool m_ProjectionChanged;
        private bool m_PreviewProjectFaces;
        private bool m_PreviewAllowNoncoplanar;
        private float? m_NormalPull;
        private float? m_PreviewNormalPull;
        private Matrix4x4 m_PreviewPose;
        private int? m_PreviewWeld;
        private Vector3? m_PreviewVertexSnap;
        private bool m_PreviewValid;
        private bool m_HasHeldSurface;
        private Vector3 m_TaperCenter;
        private float m_PreviewTaper;

        // The taper belongs to a pointer's selection, not the bounds of all
        // its copies. Include a shared corner once in each participating cap.
        private Dictionary<int, Vector3> TaperCenters()
        {
            var centers = new Dictionary<int, Vector3>();
            foreach (var group in m_Selection.GroupBy(h =>
                h.Pointer < m_SymmetryMatrices.Count ? h.Pointer : 0))
            {
                var seen = new HashSet<(Transform, int)>();
                var sum = Vector3.zero;
                foreach (var hit in group)
                    foreach (int id in hit.Face.vertexIds)
                        if (seen.Add((hit.Part, id))) sum += hit.Vertex(id);
                centers[group.Key] = sum / seen.Count;
            }
            return centers;
        }

        private void BeginSurfacePreview()
        {
            var palettes = new Dictionary<PeltzerFile, Dictionary<int, PeltzerMaterial>>();
            bool symmetric = m_SymmetryMatrices.Count > 1;
            var centers = symmetric && Mode == EditMode.Extrude ? TaperCenters() : null;
            // Multiple instances of a catalog model can share the same native mesh.
            foreach (var group in m_Selection.GroupBy(h => h.Part))
            {
                var hit = group.First();
                var document = hit.Widget.EditableBlocksDocument ?? hit.Widget.Model.BlocksSource;
                if (!palettes.TryGetValue(document, out var colors))
                    palettes.Add(document, colors = document.materials.ToDictionary(m => m.materialId));
                var renderer = hit.Part.GetComponent<Renderer>();
                var slots = hit.Part.TryGetComponent(out BlocksMeshPart nativePart) ?
                    nativePart.MaterialSlots : new[] { 0 };
                m_PreviewParts.Add(new PreviewPart
                {
                    Hit = hit, Colors = colors,
                    Vertices = group.SelectMany(ElementIds).Distinct().ToArray(),
                    FaceNormals = Mode == EditMode.Reshape
                        ? MeshReshape.FaceNormals(group.Where(h => h.Kind == Element.Face).Select(h => h.Face))
                        : null,
                    Symmetry = symmetric
                        ? new SymmetricMotion(group, hit.NativeMeshToWorld, m_SymmetryMatrices, centers) : null,
                    Motion = new MeshReshape.Motion(Matrix4x4.identity),
                    Faces = Mode == EditMode.Extrude ? group.Select(h => h.Face.id).ToArray() : null,
                    Frame = hit.NativeMeshToWorld,
                    SourceRenderer = renderer,
                    WasHidden = renderer.forceRenderingOff,
                    Slots = slots,
                    Materials = nativePart != null ? renderer.sharedMaterials :
                        new[] { BlocksModelImporter.SlotMaterial(0) }
                });
            }
            if (Mode == EditMode.Extrude && !symmetric)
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
            m_PreviewGridStep = false;
            m_PreviewNormalPull = null;
            m_PreviewPose = Matrix4x4.identity;
            m_PreviewTaper = 1;
            m_PreviewWeld = null;
            m_PreviewVertexSnap = null;
            m_PreviewValid = true;
        }

        private void ClearSurfacePreview()
        {
            m_VertexContact = null;
            m_MirroredContacts.Clear();
            if (m_PreviewParts.Count == 0) return;
            foreach (var part in m_PreviewParts)
            {
                if (part.SourceRenderer != null) part.SourceRenderer.forceRenderingOff = part.WasHidden;
                if (part.Surface != null) Destroy(part.Surface);
                if (part.Stationary != null) Destroy(part.Stationary);
                if (part.RejectedSurface != null) Destroy(part.RejectedSurface);
            }
            m_PreviewParts.Clear();
        }

        private void UpdateSurfacePreview(Matrix4x4 motion, float taper, bool held, Vector3 tip)
        {
            bool allowNoncoplanar = Config.AllowNoncoplanarFaces;
            var snap = m_VertexContact?.Local;
            if ((m_ProjectFaces && m_ProjectionChanged) || allowNoncoplanar != m_PreviewAllowNoncoplanar ||
                taper != m_PreviewTaper || !motion.Equals(m_PreviewPose) || !System.Nullable.Equals(m_PreviewVertexSnap, snap) ||
                m_PreviewWeld != WeldVertexId || m_PreviewGridStep != m_GridStep ||
                m_NormalPull != m_PreviewNormalPull || m_ProjectFaces != m_PreviewProjectFaces)
            {
                m_PreviewAllowNoncoplanar = allowNoncoplanar;
                m_PreviewProjectFaces = m_ProjectFaces;
                m_PreviewGridStep = m_GridStep;
                m_PreviewNormalPull = m_NormalPull;
                m_PreviewPose = motion;
                m_PreviewTaper = taper;
                m_PreviewWeld = WeldVertexId;
                m_PreviewVertexSnap = snap;
                m_PreviewValid = EvaluateSurface(motion, taper, held);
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
                    if (SamePartRevision(part.Hit, m_Target) && !part.WasHidden)
                    {
                        var revision = part.Accepted ?? m_Target.Mesh;
                        var hover = m_Target;
                        // An extrusion replaces the base loop with new cap vertices. A full taper can remove the cap.
                        if (Mode == EditMode.Extrude)
                        {
                            revision.TryGetFace(m_Target.Face.id, out hover.Face);
                            // A shortened loop can be only the remainder of a split
                            // cap. Let DrawSelected outline every piece, even for a
                            // single grab that normally uses the hover overlay alone.
                            if (m_PreviewValid && !m_PreviewAllowNoncoplanar && hover.Face != null &&
                                hover.Face.vertexIds.Count < m_Target.Face.vertexIds.Count)
                                hover.Face = null;
                        }
                        // Invalid samples keep the previous accepted revision on screen.
                        drewGrab = DrawTopology(m_Target, revision, tip, hover, part.AcceptedWeld,
                            changed: part.AffectedFaces) && hover.Face != null;
                    }
                    if (!m_PreviewValid && part.RejectedSurface != null && !part.WasHidden)
                        m_RejectedPreview.DrawMesh(part.RejectedSurface, part.Frame,
                            part.SourceRenderer.gameObject.layer, new Color(1, 0.05f, 0.02f, 0.48f));
                    if (part.Accepted == null || part.WasHidden) continue;
                    if (part.DrawStationary)
                    {
                        Graphics.DrawMesh(part.Stationary, part.Hit.LocalToWorld, part.Materials[0],
                            part.SourceRenderer.gameObject.layer);
                        if (part.Surface.vertexCount == 0) continue;
                    }
                    for (int slot = 0; slot < part.Slots.Length; ++slot)
                        Graphics.DrawMesh(part.Surface, part.Hit.LocalToWorld, part.Materials[slot],
                            part.SourceRenderer.gameObject.layer, null, slot);
                }
                m_Outline.enabled = false;
                m_Material.color = m_PreviewValid ? Color.cyan : Color.red;
                bool covered = drewGrab && m_PreviewValid && m_Selection.Count == 1;
                if (covered && (m_VertexContact == null || m_VertexContact.Value.Kind == Element.Vertex))
                    PreparePreviewLines(0, false);
                else DrawSelected(true, covered);
                return;
            }

            CommitSurfacePreview();
        }

        private void CommitSurfacePreview()
        {
            // Handle edits retain the selected loops. A stationary import should
            // stay untouched even if another pointer moved a different model.
            bool keep = m_MeshHandles.Active != TransformHandles.Handle.None;
            var canvas = m_Target.Widget.Canvas;
            var picks = keep ? m_Selection.ToArray() : null;
            var targets = new List<FaceHit>(m_PreviewParts.Count);
            var revisions = new List<MMesh>(m_PreviewParts.Count);
            var slots = keep ? new List<int>(m_PreviewParts.Count) : null;
            var partBySlot = keep ? new Dictionary<(ModelWidget, int), int>() : null;
            var affected = keep ? new HashSet<ModelWidget>() : null;
            if (keep)
            {
                foreach (var part in m_PreviewParts)
                    if (part.Accepted != null) affected.Add(part.Hit.Widget);
                if (affected.Count > 0) affected.Add(ModelWidget.LayerBlocksModel(canvas));
            }
            foreach (var part in m_PreviewParts)
            {
                var hit = part.Hit;
                if (part.Accepted == null && (!keep || !affected.Contains(hit.Widget))) continue;
                partBySlot?.Add((hit.Widget, hit.DocumentIndex), targets.Count);
                targets.Add(hit);
                revisions.Add(part.Accepted ?? hit.Mesh);
            }
            CancelGesture();
            bool applied = targets.Count > 0 && ApplyElementRevisions(targets, revisions, slots);
            if (!keep) return;
            if (!applied)
            {
                if (picks.All(Current)) m_Selection.AddRange(picks);
                return;
            }

            var parts = ResolveMeshSelection(canvas, slots);
            if (parts == null) return;
            foreach (var pick in picks)
            {
                if (!partBySlot.TryGetValue((pick.Widget, pick.DocumentIndex), out int index))
                {
                    if (Current(pick)) m_Selection.Add(pick);
                    continue;
                }
                var hit = parts[index];
                if (!hit.Mesh.TryGetFace(pick.Face.id, out hit.Face)) continue;
                hit.Pointer = pick.Pointer;
                hit.Kind = pick.Kind;
                hit.Index = pick.Index;
                var loop = hit.Face.vertexIds;
                if (!hit.Mesh.SharesTopology(pick.Mesh) && !loop.SequenceEqual(pick.Face.vertexIds))
                {
                    // Adoption through a reflected frame reverses winding. Keep
                    // the same physical vertex or edge rather than its old index.
                    if (!loop.SequenceEqual(pick.Face.vertexIds.Reverse())) continue;
                    if (hit.Kind == Element.Vertex) hit.Index = loop.Count - 1 - pick.Index;
                    if (hit.Kind == Element.Edge) hit.Index = (2 * loop.Count - 2 - pick.Index) % loop.Count;
                }
                hit.Point = hit.Vertex(loop[hit.Kind == Element.Face ? 0 : hit.Index]);
                m_Selection.Add(hit);
            }
        }

        private bool EvaluateSurface(Matrix4x4 motion, float taper, bool preview)
        {
            bool? movedTogether = null;
            foreach (var part in m_PreviewParts)
            {
                if (m_PreviewVertexSnap is { } point)
                {
                    // Only a single grabbed vertex can snap. Map it straight to the
                    // destination, avoiding a round trip through world coordinates.
                    var mesh = part.Hit.Mesh;
                    // Allow coincident welds and preserve precise snaps below hand jitter.
                    movedTogether = m_PreviewWeld.HasValue ||
                        !point.Equals(mesh.VertexPositionInMeshCoords(part.Vertices[0]));
                    part.Motion = new MeshReshape.Motion(Matrix4x4.TRS(point, Quaternion.identity, Vector3.zero),
                        alignOnly: !m_PreviewWeld.HasValue);
                    continue;
                }
                if (part.Symmetry != null)
                {
                    // A snapped extrusion adds its own normal offset for every
                    // face. Its transform need only supply the per-pointer taper.
                    part.NormalDistance = m_PreviewNormalPull / part.Frame.MultiplyVector(Vector3.right).magnitude;
                    part.Motion = part.Symmetry.Apply(part.NormalDistance.HasValue ? Matrix4x4.identity : motion,
                        m_PreviewProjectFaces, m_MirroredContacts, taper);
                    if (m_PreviewNormalPull is float pull)
                        movedTogether = taper != 1 || Mathf.Abs(pull) > (m_PreviewGridStep ? 0 : HandJitter);
                    continue;
                }
                var inverse = part.Frame.inverse;
                var localMotion = m_PreviewProjectFaces || (m_PreviewGridStep && taper == 1)
                    ? Matrix4x4.Translate(inverse.MultiplyVector(motion.GetColumn(3)))
                    : inverse * motion * part.Frame;
                part.Motion = new MeshReshape.Motion(localMotion,
                    m_PreviewProjectFaces ? part.FaceNormals : null, part.FaceOffsets);
                part.NormalDistance = null;
                if (m_PreviewNormalPull.HasValue)
                {
                    float distance = m_PreviewNormalPull.Value;
                    // The geometry code adds each plane offset itself. Avoid subtracting
                    // the world pull back out of the pose on every snapped preview.
                    part.Taper = taper == 1 ? Matrix4x4.identity
                        : ScaleAroundPivot(inverse.MultiplyPoint3x4(m_TaperCenter), taper);
                    part.NormalDistance = distance / part.Frame.MultiplyVector(Vector3.right).magnitude;
                }
            }
            // Projected faces can stay still on one part while another moves.
            // Keep rigid gestures together, but avoid repairing stationary parts.
            Vector3 translation = motion.GetColumn(3);
            // A deliberate canvas grid step can be smaller than the hand jitter
            // threshold when the canvas is scaled down.
            if (!movedTogether.HasValue && !m_PreviewProjectFaces)
                movedTogether = m_PreviewGridStep ? taper != 1 || !translation.Equals(Vector3.zero)
                    : m_PreviewParts.Any(part => part.HasMoved());
            // Expanding a finely subdivided cap must not collapse its short edges.
            float mergeDistance = taper < 1 ? 0.01f : 0;
            foreach (var part in m_PreviewParts)
            {
                bool moved = movedTogether ?? (m_PreviewGridStep
                    ? part.Symmetry?.Moved ?? part.HasGridMotion(translation) : part.HasMoved());
                if (part.Symmetry != null && !part.NormalDistance.HasValue &&
                    !m_PreviewVertexSnap.HasValue && !part.Symmetry.Moved) moved = false;
                if (!moved)
                {
                    part.Candidate = null;
                    continue;
                }
                if (Mode != EditMode.Extrude)
                {
                    part.Candidate = MeshReshape.MoveVertices(part.Hit.Mesh, part.Vertices, part.Motion,
                        m_PreviewWeld, m_PreviewAllowNoncoplanar, out part.CandidateFaces);
                    // A rigid group motion can leave individual parts fixed on the pivot.
                    // Keep those revisions intact without rejecting the rest of the grab.
                    if (part.CandidateFaces?.Count == 0)
                    {
                        part.Candidate = null;
                        continue;
                    }
                }
                else
                {
                    if (preview && mergeDistance > 0) part.CollapsedCaps ??= new HashSet<(int, int)>();
                    var transform = part.NormalDistance.HasValue && part.Symmetry == null
                        ? new MeshReshape.Motion(part.Taper) : part.Motion;
                    part.Candidate = FaceExtrusion.Extrude(part.Extrusion, transform,
                        mergeDistance, part.NormalDistance, m_PreviewAllowNoncoplanar, part.CollapsedCaps,
                        out part.CandidateFaces);
                }
                if (part.Candidate == null || part.Candidate.SerializationLimitError() != null) return false;
            }
            // Accept all selected parts together. An invalid sample leaves the previous surfaces visible.
            foreach (var part in m_PreviewParts)
            {
                part.Accepted = part.Candidate;
                bool moved = part.Accepted != null;
                part.AffectedFaces = moved ? part.CandidateFaces : null;
                part.AcceptedWeld = moved ? WeldVertexId : null;
                if (!preview) continue;
                if (moved && !part.WasHidden)
                    part.UploadSurface(part.Colors, m_SurfaceBuffers ??= new BlocksModelImporter.MeshBuffers());
                part.SourceRenderer.forceRenderingOff = moved || part.WasHidden;
            }
            return true;
        }
    }
}
