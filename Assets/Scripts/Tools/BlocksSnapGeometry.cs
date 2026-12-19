// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using com.google.apps.peltzer.client.model.core;
using UnityEngine;

namespace TiltBrush
{
    // Immutable mesh revisions are shared between previews and undo. Keep the face search
    // in mesh coordinates so moving either widget doesn't require rebuilding its index.
    internal sealed class BlocksSnapGeometry
    {
        // Documents use immutable mesh revisions. Cache just the warped polygons,
        // and let their triangulations expire with the preview or undo revision.
        private static readonly ConditionalWeakTable<MMesh, Dictionary<int, Face[]>> s_WarpedFaces = new();

        internal static Dictionary<int, Face[]> WarpedFaces(MMesh mesh) =>
            s_WarpedFaces.GetValue(mesh, BuildWarpedFaces);

        private static Dictionary<int, Face[]> BuildWarpedFaces(MMesh mesh)
        {
            var surfaces = new Dictionary<int, Face[]>();
            foreach (var polygon in mesh.GetFaces())
            {
                if (MeshMath.AreVerticesCoplanar(mesh, polygon.vertexIds)) continue;
                var triangles = polygon.GetTriangulation(mesh);
                var faces = new Face[triangles.Count];
                for (int i = 0; i < triangles.Count; ++i)
                {
                    var t = triangles[i];
                    var normal = MeshMath.CalculateNormal(mesh.VertexPositionInMeshCoords(t.vertId0),
                        mesh.VertexPositionInMeshCoords(t.vertId1), mesh.VertexPositionInMeshCoords(t.vertId2));
                    faces[i] = new Face(polygon.id, Array.AsReadOnly(new[] { t.vertId0, t.vertId1, t.vertId2 }),
                        normal, polygon.properties);
                }
                if (faces.Length > 0) surfaces.Add(polygon.id, faces);
            }
            return surfaces;
        }

        private static IEnumerable<Face> SurfaceFaces(MMesh mesh)
        {
            var warped = WarpedFaces(mesh);
            foreach (var polygon in mesh.GetFaces())
            {
                if (warped.TryGetValue(polygon.id, out var triangles))
                {
                    foreach (var triangle in triangles) yield return triangle;
                }
                else yield return polygon;
            }
        }

        internal sealed class Polygon
        {
            internal readonly Vector3[] Points;
            internal readonly Vector3 Center, Normal;
            internal readonly Bounds Bounds;
            private readonly int m_X, m_Y;
            private Vector3? m_Tangent;
            private readonly int m_RenderDiagonals;

            internal readonly int Order;
            internal readonly Face NativeFace;

            internal Polygon(MMesh mesh, Face face, int order)
            {
                Order = order;
                Points = face.vertexIds.Select(mesh.VertexPositionInMeshCoords).ToArray();
                Normal = face.normal.normalized;
                var polygon = mesh.GetFace(face.id);
                NativeFace = polygon;
                if (polygon != face)
                {
                    // Only warped polygons are represented by triangle proxies.
                    // Keep their diagonals for containment, never for edge alignment.
                    var loop = polygon.vertexIds;
                    for (int i = 0; i < 3; i++)
                    {
                        if (!MeshMath.HasEdge(loop, face.vertexIds[i], face.vertexIds[(i + 1) % 3]))
                            m_RenderDiagonals |= 1 << i;
                    }
                    // Interior triangles have no outer edge. Use a projected native
                    // direction for the face grid without introducing a snap edge.
                    if (m_RenderDiagonals == 7)
                    {
                        for (int i = 0; i < loop.Count; i++)
                        {
                            var edge = mesh.VertexPositionInMeshCoords(loop[(i + 1) % loop.Count]) -
                                mesh.VertexPositionInMeshCoords(loop[i]);
                            var tangent = Vector3.ProjectOnPlane(edge, Normal).normalized;
                            if (tangent == Vector3.zero) continue;
                            m_Tangent = tangent;
                            break;
                        }
                    }
                }
                var bounds = new Bounds(Points[0], Vector3.zero);
                var sum = Vector3.zero;
                foreach (var p in Points) { sum += p; bounds.Encapsulate(p); }
                Bounds = bounds;
                Center = sum / Points.Length;
                (m_X, m_Y) = FaceSubdivision.ProjectionAxes(Normal);

                // A concave loop can put the vertex mean in empty space, causing
                // both false mesh intersections and a center snap into a notch.
                if (Points.Length > 3 && !Contains(Center))
                {
                    float largest = 0;
                    foreach (var triangle in face.GetTriangulation(mesh))
                    {
                        var a = mesh.VertexPositionInMeshCoords(triangle.vertId0);
                        var b = mesh.VertexPositionInMeshCoords(triangle.vertId1);
                        var c = mesh.VertexPositionInMeshCoords(triangle.vertId2);
                        float area = Vector3.Cross(b - a, c - a).sqrMagnitude;
                        if (area <= largest) continue;
                        var point = (a + b + c) / 3f;
                        if (!Contains(point)) continue;
                        Center = point;
                        largest = area;
                    }
                }
            }

            internal bool IsBoundary(int i) => (m_RenderDiagonals & (1 << i)) == 0;

            internal Vector3 Edge(int i) => Points[(i + 1) % Points.Length] - Points[i];

            internal Vector3 Tangent
            {
                get
                {
                    if (m_Tangent.HasValue) return m_Tangent.Value;
                    // Blocks uses the edge perpendicular to the most other edges as the face axis.
                    System.Span<Vector3> directions = Points.Length <= 256
                        ? stackalloc Vector3[Points.Length] : new Vector3[Points.Length];
                    int used = 0;
                    for (int i = 0; i < Points.Length; i++)
                    {
                        if (!IsBoundary(i)) continue;
                        var direction = Edge(i).normalized;
                        if (direction != Vector3.zero) directions[used++] = direction;
                    }
                    int best = -1;
                    Vector3 result = Vector3.zero;
                    for (int i = 0; i < used; i++)
                    {
                        var axis = directions[i];
                        int count = 0;
                        for (int j = 0; j < used; j++)
                            if (Mathf.Abs(Vector3.Dot(axis, directions[j])) < 0.001f) count++;
                        if (count > best) { best = count; result = axis; }
                    }
                    m_Tangent = result;
                    return result;
                }
            }

            internal bool Contains(Vector3 p) =>
                FaceSubdivision.ContainsPoint(Points, p, m_X, m_Y, includeBoundary: true);

            internal bool CrossesPositiveXRay(Vector3 p) =>
                FaceSubdivision.ContainsPoint(Points, p, 1, 2, includeBoundary: false);
        }

        private sealed class Node
        {
            internal Bounds Box;
            internal int Start, End;
            internal Node Left, Right;
        }

        internal readonly MMesh Mesh;
        internal readonly Polygon[] Faces;
        private readonly Node m_Root;

        internal BlocksSnapGeometry(MMesh mesh)
        {
            Mesh = mesh;
            Faces = SurfaceFaces(mesh).Where(f => f.vertexIds.Count >= 3 && f.normal.sqrMagnitude > 0)
                .Select((face, order) => new Polygon(mesh, face, order)).ToArray();
            if (Faces.Length > 0) m_Root = Build(0, Faces.Length);
        }

        private BlocksSnapGeometry(MMesh painted, BlocksSnapGeometry previous)
        {
            Mesh = painted;
            Faces = previous.Faces;
            m_Root = previous.m_Root;
        }

        // Called only after a material edit on the same part. Layer adoption may
        // bake a new transform into the vertices and must build its own index.
        internal static void AfterPaint(Dictionary<MMesh, BlocksSnapGeometry> cache, MMesh before, MMesh after)
        {
            cache.Remove(before, out var previous);
            if (!before.SharesTopology(after) || !before.SharesVertexPositions(after)) return;
            if (previous != null) cache[after] = new BlocksSnapGeometry(after, previous);
            // Warped triangles are geometric picking proxies. The hit always
            // resolves its material from the current document's native face.
            if (s_WarpedFaces.TryGetValue(before, out var surfaces) && !s_WarpedFaces.TryGetValue(after, out _))
                s_WarpedFaces.Add(after, surfaces);
        }

        internal static BlocksSnapGeometry Get(Dictionary<MMesh, BlocksSnapGeometry> cache, MMesh mesh)
        {
            if (!cache.TryGetValue(mesh, out var geometry))
                cache.Add(mesh, geometry = new BlocksSnapGeometry(mesh));
            return geometry;
        }

        private readonly List<Polygon> m_Nearby = new();
        private readonly List<Face> m_Picks = new();

        // Each local half-axis contributes its absolute projection on every output axis.
        // Keep the box conservative under rotation, reflection and nonuniform scale.
        internal static Vector3 TransformExtents(Vector3 e, Matrix4x4 frame) => new Vector3(
            Mathf.Abs(frame.m00) * e.x + Mathf.Abs(frame.m01) * e.y + Mathf.Abs(frame.m02) * e.z,
            Mathf.Abs(frame.m10) * e.x + Mathf.Abs(frame.m11) * e.y + Mathf.Abs(frame.m12) * e.z,
            Mathf.Abs(frame.m20) * e.x + Mathf.Abs(frame.m21) * e.y + Mathf.Abs(frame.m22) * e.z);

        internal static Bounds TransformBounds(Bounds box, Matrix4x4 frame) =>
            new Bounds(frame.MultiplyPoint3x4(box.center), 2 * TransformExtents(box.extents, frame));

        // Project a box onto the plane normal. Include a margin for endpoints that
        // the subdivision solver treats as lying on the plane.
        internal static bool Intersects(Plane plane, Bounds box)
        {
            var n = plane.normal;
            var e = box.extents;
            float radius = Mathf.Abs(n.x) * e.x + Mathf.Abs(n.y) * e.y + Mathf.Abs(n.z) * e.z;
            return Mathf.Abs(plane.GetDistanceToPoint(box.center)) <= radius + MeshMath.MaxCoplanarDistance;
        }

        internal List<Face> PlaneFaces(Plane plane) => QueryFaces(default, plane);
        internal List<Face> NearbyFaces(Bounds region) => QueryFaces(region, null);

        // Return native polygons, in the same order as the linear picker. Equal
        // distance hits on shared edges must not depend on the spatial tree layout.
        private List<Face> QueryFaces(Bounds region, Plane? plane)
        {
            m_Nearby.Clear();
            m_Picks.Clear();
            if (m_Root == null) return m_Picks;
            Collect(m_Root, region, plane);
            m_Nearby.Sort((a, b) => a.Order.CompareTo(b.Order));
            Face previous = null;
            foreach (var polygon in m_Nearby)
            {
                if (polygon.NativeFace == previous) continue;
                previous = polygon.NativeFace;
                m_Picks.Add(Mesh.GetFace(previous.id));
            }
            return m_Picks;
        }

        private void Collect(Node node, Bounds region, Plane? plane)
        {
            if (!(plane.HasValue ? Intersects(plane.Value, node.Box) : node.Box.Intersects(region))) return;
            if (node.Left != null)
            {
                Collect(node.Left, region, plane);
                Collect(node.Right, region, plane);
                return;
            }
            for (int i = node.Start; i < node.End; i++)
            {
                var box = Faces[i].Bounds;
                if (plane.HasValue ? Intersects(plane.Value, box) : box.Intersects(region)) m_Nearby.Add(Faces[i]);
            }
        }

        private Node Build(int start, int end)
        {
            var node = new Node { Box = Faces[start].Bounds, Start = start, End = end };
            for (int i = start + 1; i < end; i++) node.Box.Encapsulate(Faces[i].Bounds);
            if (end - start <= 8) return node;
            var size = node.Box.size;
            int axis = size.x >= size.y ? 0 : 1;
            if (size.z > size[axis]) axis = 2;
            Array.Sort(Faces, start, end - start, Comparer<Polygon>.Create((a, b) => a.Center[axis].CompareTo(b.Center[axis])));
            int middle = (start + end) / 2;
            node.Left = Build(start, middle);
            node.Right = Build(middle, end);
            return node;
        }

        // A concave solid can contain points in front of some face planes.
        // Count crossings toward +X, pruning subtrees using the existing face index.
        internal bool ContainsInterior(Vector3 point)
        {
            const float tolerance = 0.00001f;
            if (m_Root == null) return false;
            var lower = m_Root.Box.min;
            var upper = m_Root.Box.max;
            for (int i = 0; i < 3; i++)
                if (point[i] <= lower[i] + tolerance || point[i] >= upper[i] - tolerance) return false;
            if (!MeshMath.HasClosedVolume(Mesh)) return false;
            bool inside = false;
            return Visit(m_Root) && inside;

            bool Visit(Node node)
            {
                var min = node.Box.min;
                var max = node.Box.max;
                if (max.x < point.x - tolerance || point.y < min.y || point.y > max.y ||
                    point.z < min.z || point.z > max.z) return true;
                if (node.Left != null) return Visit(node.Left) && Visit(node.Right);
                for (int i = node.Start; i < node.End; ++i)
                {
                    var face = Faces[i];
                    float side = Vector3.Dot(point - face.Center, face.Normal);
                    // Flush contact should retain face snapping.
                    if (Mathf.Abs(side) <= tolerance && face.Contains(point)) return false;
                    if (side * face.Normal.x < 0 && face.CrossesPositiveXRay(point)) inside = !inside;
                }
                return true;
            }
        }

        internal enum Space { Universal, Face, Mesh }

        internal struct Match
        {
            internal Space Kind;
            internal Polygon SourceFace, TargetFace;
            internal float Score;
            internal float Facing;

            // At a shared edge the separation can be zero for both faces,
            // regardless of angle. Prefer less rotation, then keep the earlier hit.
            internal bool PreferredOver(Match other)
            {
                if (Kind != other.Kind) return Kind > other.Kind;
                if (Kind == Space.Universal) return false;
                if (Score != other.Score) return Score < other.Score;
                return Kind == Space.Face && Facing > other.Facing;
            }
        }

        // Frame matrices map native metres into world units (including the widget's signed size).
        // Score faces by both separation and flushness, as in Open Blocks' SnapDetector.
        internal Match Detect(BlocksSnapGeometry source, Matrix4x4 from, Matrix4x4 to)
        {
            var best = new Match { Score = float.PositiveInfinity };
            if (m_Root == null) return best;
            var inverse = to.inverse;
            var relative = inverse * from;
            float unit = to.MultiplyVector(Vector3.right).magnitude;
            var sourceBounds = source.Mesh.localBounds;
            var sourceCenter = relative.MultiplyPoint3x4(sourceBounds.center);
            float radius = Mathf.Max(sourceBounds.extents.x, sourceBounds.extents.y, sourceBounds.extents.z) *
                from.MultiplyVector(Vector3.right).magnitude / unit;
            float centerDistance = (sourceCenter - Mesh.localBounds.center).magnitude;
            var meshMatch = new Match { Kind = Space.Mesh, Score = centerDistance * unit };
            if (centerDistance < radius * 0.65f) return meshMatch;

            float reach = 0.06f * App.METERS_TO_UNITS / unit + radius;
            var normals = relative.inverse.transpose;
            foreach (var face in source.Faces)
            {
                Vector3 p = relative.MultiplyPoint3x4(face.Center);
                if (ContainsInterior(p)) return meshMatch;
                FindFace(m_Root, p, normals.MultiplyVector(face.Normal).normalized, face);
            }
            return best;

            void FindFace(Node node, Vector3 p, Vector3 normal, Polygon held)
            {
                if (node.Box.SqrDistance(p) > reach * reach) return;
                if (node.Left != null)
                {
                    FindFace(node.Left, p, normal, held);
                    FindFace(node.Right, p, normal, held);
                    return;
                }
                for (int i = node.Start; i < node.End; i++)
                {
                    var other = Faces[i];
                    float facing = -Vector3.Dot(normal, other.Normal);
                    if (facing <= 0.0001f) continue;
                    float d = Vector3.Dot(p - other.Center, other.Normal);
                    float separation = Mathf.Abs(d) * (1 + 1 / facing);
                    if (separation >= reach) continue;
                    var candidate = new Match
                    {
                        Kind = Space.Face, Score = separation * unit, Facing = facing,
                        SourceFace = held, TargetFace = other
                    };
                    if (candidate.PreferredOver(best) && other.Contains(p - d * other.Normal)) best = candidate;
                }
            }
        }
    }
}
