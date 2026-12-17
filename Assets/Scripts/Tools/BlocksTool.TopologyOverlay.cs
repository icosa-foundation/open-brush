// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using com.google.apps.peltzer.client.model.core;
using UnityEngine;
using UnityEngine.Rendering;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private const float RevealRadius = 0.045f * App.METERS_TO_UNITS;
        private TopologyOverlay m_TopologyOverlay;

        private bool DrawNearbyTopology(Ray ray, bool desktop, FaceHit hit, bool rejected = false)
        {
            var nearby = hit;
            if (nearby.Face == null && (desktop ||
                !FindTarget(ray, false, false, out nearby, RevealRadius, includeShapes: Mode != EditMode.Erase,
                    index: m_SnapGeometry))) return false;
            // A cut highlights its proposed path. The surrounding polygon edges provide context.
            return DrawTopology(nearby, nearby.Mesh, desktop ? hit.Point : ray.origin,
                Mode == EditMode.SubdivideFace ? default : hit, rejected: rejected);
        }

        private bool DrawTopology(FaceHit part, MMesh revision, Vector3 tip, FaceHit hover,
            int? weldedVertex = null, bool rejected = false, IReadOnlyCollection<int> changed = null)
        {
            m_TopologyOverlay ??= new TopologyOverlay();
            var region = (Mode == EditMode.Extrude || Mode == EditMode.Reshape) &&
                m_SelectCoplanar && hover.Face != null && hover.Kind == Element.Face
                ? ConnectedRegion(part) : null;
            return m_TopologyOverlay.Draw(part, revision, tip, hover, weldedVertex, Mode, region, m_SnapGeometry, rejected, changed);
        }

        private class OverlayBatch
        {
            private readonly Material m_Material = Resources.Load<Material>("Shaders/BlocksTopologyOverlay");
            protected readonly List<Vector4> m_Positions = new();
            // A complemented first index marks the hovered element.
            protected readonly List<Vector2Int> m_VisibleEdges = new();
            protected readonly List<Vector2Int> m_VisibleDots = new();
            private readonly MaterialPropertyBlock m_Properties = new();
            private Mesh m_Quad;
            private GraphicsBuffer m_PositionsBuffer, m_EdgeBuffer, m_DotBuffer;
            protected Bounds m_Bounds;

            protected static Vector2Int Edge(int a, int b) =>
                a < b ? new Vector2Int(a, b) : new Vector2Int(b, a);

            protected bool Prepare()
            {
                if (!SystemInfo.supportsInstancing || SystemInfo.maxComputeBufferInputsVertex < 2 ||
                    !m_Material || !m_Material.shader.isSupported) return false;
                if (m_Quad == null)
                {
                    m_Quad = new Mesh { name = "Blocks topology overlay quad" };
                    m_Quad.vertices = new[] { new Vector3(-1, -1), new Vector3(1, -1),
                        new Vector3(-1, 1), new Vector3(1, 1) };
                    m_Quad.triangles = new[] { 0, 2, 1, 1, 2, 3 };
                    m_Quad.UploadMeshData(true);
                }
                return true;
            }

            protected void UploadPositions() => Upload(ref m_PositionsBuffer, m_Positions, 16);

            private static void Upload<T>(ref GraphicsBuffer buffer, List<T> data, int stride) where T : struct
            {
                if (buffer == null || buffer.count < data.Count)
                {
                    buffer?.Dispose();
                    buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                        Mathf.NextPowerOfTwo(data.Count), stride);
                }
                buffer.SetData(data, 0, 0, data.Count);
            }

            protected void Render(int layer, Vector3 tip, float opacity, bool rejected = false, bool upload = true)
            {
                m_Properties.SetBuffer("_Positions", m_PositionsBuffer);
                m_Properties.SetVector("_Tip", tip);
                m_Properties.SetFloat("_Radius", RevealRadius);
                m_Properties.SetFloat("_ContextOpacity", opacity);
                m_Properties.SetFloat("_Rejected", rejected ? 1f : 0f);
                var render = new RenderParams(m_Material)
                {
                    worldBounds = m_Bounds,
                    layer = layer,
                    matProps = m_Properties,
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false
                };
                Submit(render, m_VisibleEdges, ref m_EdgeBuffer, false, upload);
                Submit(render, m_VisibleDots, ref m_DotBuffer, true, upload);
            }

            private void Submit(RenderParams render, List<Vector2Int> instances, ref GraphicsBuffer buffer, bool dots, bool upload)
            {
                if (instances.Count == 0) return;
                if (upload) Upload(ref buffer, instances, 8);
                m_Properties.SetBuffer("_Elements", buffer);
                m_Properties.SetFloat("_Dots", dots ? 1 : 0);
                Graphics.RenderMeshPrimitives(render, m_Quad, 0, instances.Count);
            }

            public void Dispose()
            {
                m_PositionsBuffer?.Dispose();
                m_EdgeBuffer?.Dispose();
                m_DotBuffer?.Dispose();
                if (m_Quad != null)
                {
                    if (Application.isPlaying) Destroy(m_Quad);
                    else DestroyImmediate(m_Quad);
                }
            }
        }

        private PreviewBatch m_PreviewBatch;

        // Preview paths can span parts. Share coincident world-space endpoints and edges.
        private sealed class PreviewBatch : OverlayBatch
        {
            private readonly Dictionary<Vector3, int> m_Indices = new();
            private readonly HashSet<Vector2Int> m_Edges = new();

            // Only the tool's idle element selection uses this cache. Picks,
            // history edits and frame changes invalidate it at the mutation site.
            // Any other use of this batch also invalidates it through Begin().
            private int m_UploadedCount = -1;

            public void ForgetSelection() => m_UploadedCount = -1;

            public bool DrawSelection(List<FaceHit> selection, int layer)
            {
                if (selection.Count == m_UploadedCount)
                {
                    Render(layer, m_Bounds.center, 1f, upload: false);
                    return true;
                }
                if (!Begin()) return false;
                foreach (var hit in selection) AddSelection(hit);
                Flush(layer, false);
                if (m_VisibleEdges.Count != 0 || m_VisibleDots.Count != 0) m_UploadedCount = selection.Count;
                return true;
            }

            public bool Begin()
            {
                ForgetSelection();
                m_Indices.Clear();
                m_Edges.Clear();
                m_Positions.Clear();
                m_VisibleEdges.Clear();
                m_VisibleDots.Clear();
                return Prepare();
            }

            private int Index(Vector3 point)
            {
                if (m_Indices.TryGetValue(point, out int index)) return index;
                index = m_Positions.Count;
                m_Indices.Add(point, index);
                m_Positions.Add(point);
                if (index == 0) m_Bounds = new Bounds(point, Vector3.zero);
                else m_Bounds.Encapsulate(point);
                return index;
            }

            public void AddDot(Vector3 point)
            {
                int id = Index(point);
                m_VisibleDots.Add(new Vector2Int(~id, id));
            }

            private void Connect(int a, int b)
            {
                if (a == b) return;
                var edge = Edge(a, b);
                if (m_Edges.Add(edge)) m_VisibleEdges.Add(new Vector2Int(~edge.x, edge.y));
            }

            public void AddSegment(Vector3 a, Vector3 b) => Connect(Index(a), Index(b));

            public void AddSelection(FaceHit hit)
            {
                var ids = hit.Face.vertexIds;
                if (hit.Kind == Element.Vertex)
                {
                    AddDot(hit.Vertex(ids[hit.Index]));
                    return;
                }
                if (hit.Kind == Element.Edge)
                {
                    AddSegment(hit.Vertex(ids[hit.Index]), hit.Vertex(ids[(hit.Index + 1) % ids.Count]));
                    return;
                }
                AddFace(hit.Mesh, hit.Face, hit.NativeMeshToWorld);
            }

            public void AddFace(MMesh mesh, Face face, Matrix4x4 frame)
            {
                var ids = face.vertexIds;
                int first = Index(frame.MultiplyPoint3x4(mesh.VertexPositionInMeshCoords(ids[0])));
                int previous = first;
                for (int i = 1; i < ids.Count; i++)
                {
                    int current = Index(frame.MultiplyPoint3x4(mesh.VertexPositionInMeshCoords(ids[i])));
                    Connect(previous, current);
                    previous = current;
                }
                Connect(previous, first);
            }

            public void AddPath(IEnumerable<Vector3> points, bool loop)
            {
                int first = -1, previous = -1;
                foreach (var point in points)
                {
                    int current = Index(point);
                    if (previous >= 0) Connect(previous, current);
                    else first = current;
                    previous = current;
                }
                if (loop && first >= 0) Connect(previous, first);
            }

            public void Flush(int layer, bool rejected)
            {
                if (m_VisibleEdges.Count == 0 && m_VisibleDots.Count == 0) return;
                m_Bounds.Expand(RevealRadius);
                UploadPositions();
                Render(layer, m_Bounds.center, 1f, rejected);
            }
        }

        // One active part. Sparse native vertex IDs map to compact GPU position indices.
        private sealed class TopologyOverlay : OverlayBatch
        {
            private readonly Dictionary<int, int> m_Indices = new();
            private readonly HashSet<Vector2Int> m_Edges = new();
            private readonly HashSet<Vector2Int> m_HoverEdges = new();
            private readonly HashSet<int> m_NearbyVertices = new();
            private readonly HashSet<Vector2Int> m_NearbyEdges = new();
            private Vector3? m_NearbyCenter;
            private MMesh m_Revision;
            private Matrix4x4 m_Frame;

            internal static void IndexEdges(MMesh mesh, Dictionary<int, int> indices, HashSet<Vector2Int> edges)
            {
                indices.Clear();
                edges.Clear();
                foreach (int id in mesh.GetVertexIds()) indices.Add(id, indices.Count);
                foreach (var face in mesh.GetFaces())
                {
                    var loop = face.vertexIds;
                    for (int i = 0; i < loop.Count; i++)
                        edges.Add(Edge(indices[loop[i]], indices[loop[(i + 1) % loop.Count]]));
                }
            }

            private bool m_LocalPreview;

            private void UpdateGeometry(MMesh mesh, Matrix4x4 frame, bool localPreview)
            {
                if (m_Revision == mesh && m_Frame.Equals(frame) && m_LocalPreview == localPreview) return;
                if (!localPreview)
                {
                    if (m_LocalPreview || !mesh.SharesTopology(m_Revision))
                    {
                        IndexEdges(mesh, m_Indices, m_Edges);
                        m_Positions.Clear();
                        for (int i = 0; i < m_Indices.Count; i++) m_Positions.Add(default);
                    }
                    foreach (var vertex in mesh.GetVertices())
                        m_Positions[m_Indices[vertex.id]] = frame.MultiplyPoint3x4(vertex.loc);
                    UploadPositions();
                }
                m_LocalPreview = localPreview;
                // Each accepted revision already has local bounds. Transform them
                // conservatively instead of scanning the entire position buffer again.
                m_Bounds = BlocksSnapGeometry.TransformBounds(mesh.localBounds, frame);
                m_Bounds.Expand(RevealRadius);
                m_Revision = mesh;
                m_Frame = frame;
            }

            private float EdgeDistanceSquared(Vector2Int edge, Vector3 tip)
            {
                Vector3 a = m_Positions[edge.x], b = m_Positions[edge.y];
                var segment = b - a;
                float lengthSquared = segment.sqrMagnitude;
                if (lengthSquared == 0) return float.PositiveInfinity;
                float t = Mathf.Clamp01(Vector3.Dot(tip - a, segment) / lengthSquared);
                return (a + segment * t - tip).sqrMagnitude;
            }

            private void FindNearby(Vector3 tip, Dictionary<MMesh, BlocksSnapGeometry> index,
                MMesh source, IReadOnlyCollection<int> changed, HashSet<int> region,
                MMesh revision, Matrix4x4 frame)
            {
                // The larger sphere contains the reveal sphere until the tip crosses the margin.
                const float margin = RevealRadius * 0.5f;
                if (m_Revision == revision && m_Frame.Equals(frame) && (!m_LocalPreview || changed != null) &&
                    m_NearbyCenter.HasValue && (tip - m_NearbyCenter.Value).sqrMagnitude <= margin * margin) return;

                // Query the immutable source, never cache a transient preview revision.
                var indexed = changed == null ? revision : source;
                List<Face> faces = null;
                if (index.ContainsKey(indexed))
                {
                    var inverse = frame.inverse;
                    faces = NearbyFaces(index, indexed, inverse.MultiplyPoint3x4(tip), inverse, RevealRadius + margin);
                }
                // A zoomed-out query can cover the whole part. Compact the GPU
                // position buffer only for local edits with a limited query.
                bool localPreview = faces != null && changed != null && source.faceCount >= 256 &&
                    (faces.Count + changed.Count) * 2 < source.faceCount;
                UpdateGeometry(revision, frame, localPreview);
                m_NearbyCenter = tip;
                const float rangeSquared = (RevealRadius + margin) * (RevealRadius + margin);
                m_NearbyVertices.Clear();
                m_NearbyEdges.Clear();
                if (m_LocalPreview)
                {
                    m_Indices.Clear();
                    m_Positions.Clear();
                    m_Edges.Clear();
                }
                if (faces != null)
                {
                    // Resolve old candidates against the current loops, skipping deletions.
                    // Include new faces and those moved into range from outside the query.
                    foreach (var face in faces)
                    {
                        if (changed == null) Include(face);
                        else if (m_Revision.TryGetFace(face.id, out var current)) Include(current);
                    }
                    if (changed != null)
                        foreach (int id in changed)
                            if (m_Revision.TryGetFace(id, out var edited)) Include(edited);
                    if (m_LocalPreview)
                    {
                        // A connected selection can extend beyond the reveal sphere.
                        if (region != null)
                            foreach (int id in region)
                                if (m_Revision.TryGetFace(id, out var selected)) Include(selected);
                        if (m_Positions.Count != 0) UploadPositions();
                    }
                    return;
                }
                for (int i = 0; i < m_Positions.Count; i++)
                    if (((Vector3)m_Positions[i] - tip).sqrMagnitude <= rangeSquared) m_NearbyVertices.Add(i);
                foreach (var edge in m_Edges)
                    if (EdgeDistanceSquared(edge, tip) <= rangeSquared) m_NearbyEdges.Add(edge);

                int Position(int id)
                {
                    if (m_Indices.TryGetValue(id, out int position)) return position;
                    position = m_Positions.Count;
                    m_Indices.Add(id, position);
                    m_Positions.Add(m_Frame.MultiplyPoint3x4(m_Revision.VertexPositionInMeshCoords(id)));
                    return position;
                }

                void Include(Face face)
                {
                    var loop = face.vertexIds;
                    if (loop.Count == 0) return;
                    int b = Position(loop[^1]);
                    for (int i = 0; i < loop.Count; i++)
                    {
                        int a = b;
                        b = Position(loop[i]);
                        if (((Vector3)m_Positions[a] - tip).sqrMagnitude <= rangeSquared)
                            m_NearbyVertices.Add(a);
                        var edge = Edge(a, b);
                        if (m_LocalPreview && !m_Edges.Add(edge)) continue;
                        if (EdgeDistanceSquared(edge, tip) <= rangeSquared) m_NearbyEdges.Add(edge);
                    }
                }
            }

            private int Highlight(FaceHit hover, int? weldedVertex, HashSet<int> region)
            {
                m_HoverEdges.Clear();
                if (hover.Face == null) return -1;
                if (region != null && region.Count > 1)
                {
                    foreach (int id in region)
                    {
                        if (!m_Revision.TryGetFace(id, out var face)) continue;
                        var ids = face.vertexIds;
                        for (int i = 0; i < ids.Count; ++i)
                        {
                            var edge = Edge(m_Indices[ids[i]], m_Indices[ids[(i + 1) % ids.Count]]);
                            if (!m_HoverEdges.Add(edge)) m_HoverEdges.Remove(edge);
                        }
                    }
                    return -1;
                }
                var loop = hover.Face.vertexIds;
                if (hover.Kind == Element.Vertex)
                    return m_Indices.TryGetValue(weldedVertex ?? loop[hover.Index], out int vertex) ? vertex : -1;
                for (int i = 0; i < loop.Count; i++)
                {
                    if (hover.Kind == Element.Edge && i != hover.Index) continue;
                    if (m_Indices.TryGetValue(loop[i], out int a) &&
                        m_Indices.TryGetValue(loop[(i + 1) % loop.Count], out int b))
                        m_HoverEdges.Add(Edge(a, b));
                }
                return -1;
            }

            public bool Draw(FaceHit part, MMesh revision, Vector3 tip, FaceHit hover, int? weldedVertex, EditMode mode,
                HashSet<int> region, Dictionary<MMesh, BlocksSnapGeometry> index, bool rejected,
                IReadOnlyCollection<int> changed)
            {
                if (revision.vertexCount == 0 || !Prepare()) return false;
                FindNearby(tip, index, part.Mesh, changed, region, revision, part.NativeMeshToWorld);
                if (m_Positions.Count == 0) return false;
                int hoveredDot = Highlight(hover, weldedVertex, region);
                const float radiusSquared = RevealRadius * RevealRadius;
                m_VisibleDots.Clear();
                if (mode == EditMode.Reshape || mode == EditMode.Erase)
                {
                    foreach (int i in m_NearbyVertices)
                        if (i != hoveredDot && ((Vector3)m_Positions[i] - tip).sqrMagnitude <= radiusSquared)
                            m_VisibleDots.Add(new Vector2Int(i, i));
                    if (hoveredDot >= 0) m_VisibleDots.Add(new Vector2Int(~hoveredDot, hoveredDot));
                }
                m_VisibleEdges.Clear();
                foreach (var edge in m_NearbyEdges)
                    if (!m_HoverEdges.Contains(edge) && EdgeDistanceSquared(edge, tip) <= radiusSquared)
                        m_VisibleEdges.Add(edge);
                // A grabbed face can extend well beyond the neighbourhood.
                foreach (var edge in m_HoverEdges)
                    if (m_Edges.Contains(edge) && !m_Positions[edge.x].Equals(m_Positions[edge.y]))
                        m_VisibleEdges.Add(new Vector2Int(~edge.x, edge.y));
                Render(part.Part.gameObject.layer, tip, mode == EditMode.SubdivideFace ? 0.4f : 0.85f, rejected);
                return true;
            }

        }
    }
}
