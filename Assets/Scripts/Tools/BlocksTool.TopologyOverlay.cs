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

        private bool DrawNearbyTopology(Ray ray, bool desktop, FaceHit hit)
        {
            var nearby = hit;
            if (nearby.Face == null && (desktop ||
                !FindTarget(ray, false, false, out nearby, RevealRadius, includeShapes: true))) return false;
            // A cut highlights its proposed path. The surrounding polygon edges provide context.
            return DrawTopology(nearby, nearby.Mesh, desktop ? hit.Point : ray.origin,
                Mode == EditMode.SubdivideFace ? default : hit);
        }

        private bool DrawTopology(FaceHit part, MMesh revision, Vector3 tip, FaceHit hover, int? weldedVertex = null)
        {
            m_TopologyOverlay ??= new TopologyOverlay();
            return m_TopologyOverlay.Draw(part, revision, tip, hover, weldedVertex, Mode);
        }

        // One active part. Sparse native vertex IDs map to compact GPU position indices.
        private sealed class TopologyOverlay
        {
            private readonly Material m_Material = Resources.Load<Material>("Shaders/BlocksTopologyOverlay");
            private readonly Dictionary<int, int> m_Indices = new();
            private readonly List<Vector4> m_Positions = new();
            private readonly HashSet<Vector2Int> m_Edges = new();
            private readonly HashSet<Vector2Int> m_HoverEdges = new();
            // A complemented first index marks the hovered element.
            private readonly List<Vector2Int> m_VisibleEdges = new();
            private readonly List<Vector2Int> m_VisibleDots = new();
            private readonly MaterialPropertyBlock m_Properties = new();
            private Mesh m_Quad;
            private GraphicsBuffer m_PositionsBuffer, m_EdgeBuffer, m_DotBuffer;
            private MMesh m_Revision;
            private Matrix4x4 m_Frame;
            private Bounds m_Bounds;

            private static Vector2Int Edge(int a, int b) =>
                a < b ? new Vector2Int(a, b) : new Vector2Int(b, a);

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

            // Reshape clones share unchanged face loops. A weld or a planarity repair changes them.
            private bool SameTopology(MMesh mesh)
            {
                if (m_Revision == null || mesh.vertexCount != m_Revision.vertexCount ||
                    mesh.faceCount != m_Revision.faceCount) return false;
                foreach (var face in mesh.GetFaces())
                    if (!m_Revision.TryGetFace(face.id, out var previous) || previous.vertexIds != face.vertexIds)
                        return false;
                foreach (int id in mesh.GetVertexIds())
                    if (!m_Indices.ContainsKey(id)) return false;
                return true;
            }

            private void UpdateGeometry(MMesh mesh, Matrix4x4 frame)
            {
                if (m_Revision == mesh && m_Frame.Equals(frame)) return;
                if (m_Revision != mesh && !SameTopology(mesh))
                {
                    m_Indices.Clear();
                    m_Positions.Clear();
                    m_Edges.Clear();
                    foreach (int id in mesh.GetVertexIds())
                    {
                        m_Indices.Add(id, m_Positions.Count);
                        m_Positions.Add(default);
                    }
                    foreach (var face in mesh.GetFaces())
                    {
                        var loop = face.vertexIds;
                        for (int i = 0; i < loop.Count; ++i)
                            m_Edges.Add(Edge(m_Indices[loop[i]], m_Indices[loop[(i + 1) % loop.Count]]));
                    }
                }
                foreach (var vertex in mesh.GetVertices())
                    m_Positions[m_Indices[vertex.id]] = frame.MultiplyPoint3x4(vertex.loc * App.METERS_TO_UNITS);
                m_Bounds = new Bounds(m_Positions[0], Vector3.zero);
                foreach (Vector3 p in m_Positions) m_Bounds.Encapsulate(p);
                m_Bounds.Expand(RevealRadius);
                Upload(ref m_PositionsBuffer, m_Positions, 16);
                m_Revision = mesh;
                m_Frame = frame;
            }

            private int Highlight(FaceHit hover, int? weldedVertex)
            {
                m_HoverEdges.Clear();
                if (hover.Face == null) return -1;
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

            public bool Draw(FaceHit part, MMesh revision, Vector3 tip, FaceHit hover, int? weldedVertex, EditMode mode)
            {
                if (!SystemInfo.supportsInstancing || SystemInfo.maxComputeBufferInputsVertex < 2 ||
                    !m_Material || !m_Material.shader.isSupported || revision.vertexCount == 0) return false;
                if (m_Quad == null)
                {
                    m_Quad = new Mesh { name = "Blocks topology overlay quad" };
                    m_Quad.vertices = new[] { new Vector3(-1, -1), new Vector3(1, -1),
                        new Vector3(-1, 1), new Vector3(1, 1) };
                    m_Quad.triangles = new[] { 0, 2, 1, 1, 2, 3 };
                    m_Quad.UploadMeshData(true);
                }
                UpdateGeometry(revision, part.LocalToWorld);
                int hoveredDot = Highlight(hover, weldedVertex);
                const float radiusSquared = RevealRadius * RevealRadius;
                m_VisibleDots.Clear();
                if (mode == EditMode.Reshape)
                {
                    for (int i = 0; i < m_Positions.Count; i++)
                    {
                        if (i == hoveredDot || ((Vector3)m_Positions[i] - tip).sqrMagnitude <= radiusSquared)
                            m_VisibleDots.Add(new Vector2Int(i == hoveredDot ? ~i : i, i));
                    }
                }
                m_VisibleEdges.Clear();
                foreach (var edge in m_Edges)
                {
                    Vector3 a = m_Positions[edge.x], b = m_Positions[edge.y];
                    Vector3 segment = b - a;
                    float lengthSquared = segment.sqrMagnitude;
                    if (lengthSquared == 0) continue;
                    float t = Mathf.Clamp01(Vector3.Dot(tip - a, segment) / lengthSquared);
                    bool highlighted = m_HoverEdges.Contains(edge);
                    if (highlighted || (a + segment * t - tip).sqrMagnitude <= radiusSquared)
                        m_VisibleEdges.Add(new Vector2Int(highlighted ? ~edge.x : edge.x, edge.y));
                }
                m_Properties.SetBuffer("_Positions", m_PositionsBuffer);
                m_Properties.SetVector("_Tip", tip);
                m_Properties.SetFloat("_Radius", RevealRadius);
                m_Properties.SetFloat("_ContextOpacity", mode == EditMode.SubdivideFace ? 0.4f : 0.85f);
                var render = new RenderParams(m_Material)
                {
                    worldBounds = m_Bounds,
                    layer = part.Part.gameObject.layer,
                    matProps = m_Properties,
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false
                };
                Submit(render, m_VisibleEdges, ref m_EdgeBuffer, false);
                Submit(render, m_VisibleDots, ref m_DotBuffer, true);
                return true;
            }

            private void Submit(RenderParams render, List<Vector2Int> instances, ref GraphicsBuffer buffer, bool dots)
            {
                if (instances.Count == 0) return;
                Upload(ref buffer, instances, 8);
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
    }
}
