// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using com.google.apps.peltzer.client.serialization;
using Endpoint = com.google.apps.peltzer.client.model.core.FaceSubdivision.Endpoint;

namespace com.google.apps.peltzer.client.model.core
{
    public static class MeshSubdivision
    {
        public readonly struct Cut
        {
            public readonly int FaceId;
            public readonly Endpoint A, B;
            public Cut(int faceId, Endpoint a, Endpoint b) { FaceId = faceId; A = a; B = b; }
        }

        // Follow opposite edges of quads, retaining the fractional distance along each edge.
        public static List<Cut> Loop(MMesh mesh, Face face, Endpoint a, Endpoint b, bool snap = false)
        {
            var cuts = new List<Cut>();
            var ring = face.vertexIds;
            if (ring.Count != 4) return cuts;
            if (a.Start == a.End) (a,b) = (b,a);
            if (a.Start == a.End) return cuts;
            int index = ring.IndexOf(a.Start);
            if (index < 0) return cuts;
            if (ring[(index+1)%4] != a.End)
            {
                index = (index + 3) % 4;
                if (ring[index] != a.End) return cuts;
            }
            Vector3 start = mesh.VertexPositionInMeshCoords(ring[index]);
            Vector3 edge = mesh.VertexPositionInMeshCoords(ring[(index+1)%4]) - start;
            if (edge.sqrMagnitude == 0) return cuts;
            float fraction = snap ? 0.5f : Mathf.Clamp01(Vector3.Dot(a.Position-start,edge)/edge.sqrMagnitude);
            a = Along(ring[index],ring[(index+1)%4],fraction);
            b = Along(ring[(index+3)%4],ring[(index+2)%4],fraction);
            if (!AddCut(face, a, b)) return cuts;
            var visited = new HashSet<int> { face.id };
            Follow(a);
            Follow(b);
            return cuts;

            Endpoint Along(int from, int to, float t) => new Endpoint { Start = from, End = to,
                Position = Vector3.Lerp(mesh.VertexPositionInMeshCoords(from),mesh.VertexPositionInMeshCoords(to),t) };

            // Traverse with the original edge and fraction even when the preview
            // and committed cut reuse a corner on a short edge.
            Endpoint ResolveCorner(Endpoint p) => FaceSubdivision.OnSegment(p.Start, p.End,
                mesh.VertexPositionInMeshCoords(p.Start), mesh.VertexPositionInMeshCoords(p.End), p.Position);

            bool AddCut(Face target, Endpoint entry, Endpoint exit)
            {
                var first = ResolveCorner(entry);
                var second = ResolveCorner(exit);
                if (!FaceSubdivision.IsInteriorCut(mesh, target, first, second))
                    return false;
                cuts.Add(new Cut(target.id, first, second));
                return true;
            }

            void Follow(Endpoint entry)
            {
                while (entry.Start != entry.End)
                {
                    Face next = null;
                    int index = -1;
                    int incident = 0;
                    var edge = Key(entry.Start, entry.End);
                    var (candidates, other) = mesh.EdgeFaceCandidates(entry.Start, entry.End);
                    foreach (int id in candidates)
                    {
                        if (!other.Contains(id)) continue;
                        var candidate = mesh.GetFace(id);
                        var loop = candidate.vertexIds;
                        for (int i = 0; i < loop.Count; i++)
                        {
                            if (Key(loop[i], loop[(i + 1) % loop.Count]) != edge) continue;
                            // All incident faces count, including triangles and previously
                            // visited quads. A branching seam has no unique continuation.
                            if (++incident > 2 || loop.Count != 4) return;
                            if (visited.Contains(id)) continue;
                            next = candidate;
                            index = i;
                        }
                    }
                    if (incident != 2 || next == null) return;
                    var ids = next.vertexIds;
                    if ((mesh.VertexPositionInMeshCoords(entry.End) -
                        mesh.VertexPositionInMeshCoords(entry.Start)).sqrMagnitude == 0) return;
                    // Carry the original fraction across the strip. Reprojecting a rounded
                    // point on every edge accumulates drift, especially on narrow quads.
                    int v0 = ids[(index + 3) % 4], v1 = ids[(index + 2) % 4];
                    if (ids[index] != entry.Start) (v0, v1) = (v1, v0);
                    var exit = Along(v0, v1, fraction);
                    if (Key(v0,v1) == Key(a.Start,a.End)) exit = a;
                    if (Key(v0,v1) == Key(b.Start,b.End)) exit = b;
                    if (!AddCut(next, entry, exit)) return;
                    visited.Add(next.id);
                    entry = exit;
                }
            }
        }

        public static List<Cut> Plane(MMesh mesh, Vector3 point, Vector3 normal) =>
            Plane(mesh, new Plane(normal, point), null);

        public static List<Cut> Plane(MMesh mesh, Plane plane, IReadOnlyList<Face> candidates)
        {
            var cuts = new List<Cut>();
            // Project each hit once. Comparing rounded pairwise differences can
            // give inconsistent ordering for nearly coincident crossings.
            var hits = new List<(double along, Endpoint hit)>();
            var all = mesh.GetFaces().GetEnumerator();
            int next = 0;
            while (candidates == null ? all.MoveNext() : next < candidates.Count)
            {
                var face = candidates == null ? all.Current : candidates[next++];
                var axis = Vector3.Cross(plane.normal, face.normal).normalized;
                if (axis == Vector3.zero) continue;
                hits.Clear();
                void AddHit(Endpoint hit)
                {
                    var p = hit.Position;
                    hits.Add(((double)p.x * axis.x + (double)p.y * axis.y + (double)p.z * axis.z, hit));
                }

                var ids = face.vertexIds;
                for (int i = 0; i < ids.Count; i++)
                {
                    int a = ids[i], b = ids[(i + 1) % ids.Count];
                    var start = mesh.VertexPositionInMeshCoords(a);
                    var end = mesh.VertexPositionInMeshCoords(b);
                    float da = plane.GetDistanceToPoint(start), db = plane.GetDistanceToPoint(end);
                    if (FaceSubdivision.TryIntersectEdge(a, b, start, end, da, db, out var hit)) AddHit(hit);
                }
                if (hits.Count < 2) continue;
                hits.Sort((x, y) =>
                {
                    int order = x.along.CompareTo(y.along);
                    return order != 0 ? order : Key(x.hit.Start, x.hit.End).CompareTo(Key(y.hit.Start, y.hit.End));
                });
                for (int i = 1; i < hits.Count; i++)
                {
                    var a = hits[i - 1].hit;
                    var b = hits[i].hit;
                    // Keep the actual plane intersections. Re-intersecting a projected
                    // line on a warped face can move a shared endpoint off the plane.
                    if (FaceSubdivision.IsInteriorCut(mesh, face, a, b))
                        cuts.Add(new Cut(face.id, a, b));
                }
            }
            return cuts;
        }

        private static (int,int) Key(int a, int b) => a < b ? (a,b) : (b,a);

        public static MMesh Apply(MMesh source, IReadOnlyList<Cut> cuts, bool allowNoncoplanarFaces = false)
        {
            if (cuts.Count == 0) return null;
            var mesh = source.Clone();
            var op = mesh.StartOperation();
            var vertexSources = source.HasClosedTopology && source.ShellByVertex.Count != 0
                ? new Dictionary<int, int>() : null;
            if (!Split(source, cuts, op, vertexSources)) return null;
            op.Commit();
            return MeshFixer.TryFinishTopology(source, mesh, allowNoncoplanarFaces, out _, op,
                vertexSources: vertexSources) ? mesh : null;
        }

        // One per drag. Group members are checked sequentially and can reuse
        // the same storage. No preview vertices or faces escape into Apply.
        public sealed class PreviewBuffers
        {
            internal readonly HashSet<int> Affected = new();
            internal readonly Dictionary<(int, int), int> EdgeVertices = new();
            internal readonly Dictionary<int, List<(int, int)>> Chords = new();
            internal readonly Dictionary<int, Vertex> Vertices = new();
            internal readonly List<Face> Pieces = new();
            internal readonly HashSet<(int, int)> Before = new();
            internal readonly HashSet<(int, int)> After = new();
            internal readonly MMesh Patch;

            public PreviewBuffers()
            {
                // This mesh is only a vertex lookup for triangulation and repair.
                Patch = new MMesh(0, Vector3.zero, Quaternion.identity, Vertices,
                    new Dictionary<int, Face>(), default, default, null);
            }

            internal void Clear()
            {
                Affected.Clear();
                EdgeVertices.Clear();
                Chords.Clear();
                Vertices.Clear();
                Pieces.Clear();
                Before.Clear();
                After.Clear();
            }
        }

        public static bool CanApply(MMesh source, IReadOnlyList<Cut> cuts, bool allowNoncoplanarFaces = false,
            PreviewBuffers buffers = null)
        {
            if (cuts.Count == 0) return false;
            buffers ??= new PreviewBuffers();
            buffers.Clear();
            return Split(source, cuts, null, allowNoncoplanarFaces: allowNoncoplanarFaces, preview: buffers);
        }

        private static bool Split(MMesh source, IReadOnlyList<Cut> cuts, MMesh.GeometryOperation op,
            Dictionary<int, int> vertexSources = null, bool allowNoncoplanarFaces = false, PreviewBuffers preview = null)
        {
            int faceCount = source.faceCount;
            int vertexCount = source.vertexCount;
            int previewId = int.MaxValue;
            var affected = preview?.Affected ?? new HashSet<int>();
            var vertices = preview?.EdgeVertices ?? new Dictionary<(int, int), int>();
            var previewVertices = preview?.Vertices;
            var pieces = preview?.Pieces;
            var chords = preview?.Chords ?? new Dictionary<int, List<(int, int)>>();
            // Keep the common single-point edge path allocation-free. Only
            // mirrored cuts hitting the same edge need an ordered list.
            Dictionary<(int, int), List<int>> extra = null;
            int AddVertex(Vector3 position, int original)
            {
                ++vertexCount;
                if (op != null)
                {
                    int id = op.AddVertexMeshSpace(position).id;
                    vertexSources?.Add(id, original);
                    return id;
                }
                while (source.HasVertex(previewId)) --previewId;
                previewVertices.Add(previewId, new Vertex(previewId, position));
                return previewId--;
            }

            int Resolve(Endpoint p)
            {
                if (p.Start == p.End) return p.Start;
                var key = Key(p.Start, p.End);
                if (vertices.TryGetValue(key, out int id))
                {
                    if (Position(id) == p.Position) return id;
                    extra ??= new Dictionary<(int, int), List<int>>();
                    if (!extra.TryGetValue(key, out var points)) extra[key] = points = new List<int> { id };
                    foreach (int point in points)
                        if (Position(point) == p.Position) return point;
                    int next = AddVertex(p.Position, p.Start);
                    var start = Position(key.Item1);
                    float distance = (p.Position - start).sqrMagnitude;
                    int index = 0;
                    while (index < points.Count && (Position(points[index]) - start).sqrMagnitude < distance) ++index;
                    points.Insert(index, next);
                    return next;
                }
                id = AddVertex(p.Position, p.Start);
                vertices.Add(key, id);
                // Insert into every face sharing this edge, including uncut neighbours.
                var (candidates, other) = source.EdgeFaceCandidates(p.Start, p.End);
                foreach (int neighbor in candidates)
                    if (other.Contains(neighbor)) affected.Add(neighbor);
                return id;
            }

            Vector3 Position(int id)
            {
                if (op != null) return op.GetCurrentVertexPositionMeshSpace(id);
                return previewVertices.TryGetValue(id, out var vertex) ? vertex.loc : source.VertexPositionInMeshCoords(id);
            }

            bool ValidLoop(Face original, List<int> polygon)
            {
                if (polygon.Count < 3 || polygon.Count > SerializationConsts.MAX_VERTICES_PER_FACE) return false;
                if (op != null) return true; // The committed revision goes through TryFinishTopology.

                foreach (int id in polygon)
                    if (!previewVertices.ContainsKey(id)) previewVertices.Add(id, source.GetVertex(id));
                var face = new Face(original.id, polygon.AsReadOnly(), previewVertices, original.properties);
                int start = pieces.Count;
                if (!MeshFixer.PreviewCutFace(source, preview.Patch, face, allowNoncoplanarFaces, pieces)) return false;
                faceCount += pieces.Count - start - 1;
                return faceCount <= SerializationConsts.MAX_FACES_PER_MESH;
            }

            int Corner(List<int> polygon, int id, int other, Vector3 normal)
            {
                int first = polygon.IndexOf(id);
                if (first < 0 || first == polygon.LastIndexOf(id)) return first;

                // A bridge visits a corner twice. Follow the occurrence whose
                // interior angle contains the chord, including reflex angles.
                var point = Position(id);
                var direction = Position(other) - point;
                int match = -1;
                for (int i = first; i < polygon.Count; i++)
                {
                    if (polygon[i] != id) continue;
                    var incoming = point - Position(polygon[(i + polygon.Count - 1) % polygon.Count]);
                    var outgoing = Position(polygon[(i + 1) % polygon.Count]) - point;
                    bool leftIn = Vector3.Dot(Vector3.Cross(incoming, direction), normal) > 0;
                    bool leftOut = Vector3.Dot(Vector3.Cross(outgoing, direction), normal) > 0;
                    bool reflex = Vector3.Dot(Vector3.Cross(incoming, outgoing), normal) < 0;
                    if (reflex ? !(leftIn || leftOut) : !(leftIn && leftOut)) continue;
                    if (match >= 0) return -1;
                    match = i;
                }
                return match;
            }

            foreach (var cut in cuts)
            {
                affected.Add(cut.FaceId);
                if (!chords.TryGetValue(cut.FaceId, out var list)) chords[cut.FaceId] = list = new List<(int,int)>();
                int a = Resolve(cut.A), b = Resolve(cut.B);
                if (a == b) return false;
                // A reflected chord may have the same endpoints in reverse order.
                if (!list.Contains((a, b)) && !list.Contains((b, a))) list.Add((a, b));
            }
            if (vertexCount > SerializationConsts.MAX_VERTICES_PER_MESH) return false;
            foreach (int faceId in affected)
            {
                var face = source.GetFace(faceId);
                var ids = face.vertexIds;
                var loop = new List<int>();
                for (int i = 0; i < ids.Count; i++)
                {
                    loop.Add(ids[i]);
                    var edge = Key(ids[i], ids[(i + 1) % ids.Count]);
                    if (extra != null && extra.TryGetValue(edge, out var points))
                    {
                        if (ids[i] == edge.Item1) loop.AddRange(points);
                        else for (int j = points.Count - 1; j >= 0; --j) loop.Add(points[j]);
                    }
                    else if (vertices.TryGetValue(edge, out var added)) loop.Add(added);
                }
                if (!chords.TryGetValue(face.id, out var splits))
                {
                    if (loop.Count == ids.Count) continue;
                    if (!ValidLoop(face, loop)) return false;
                    op?.ModifyFace(face.id, loop, face.properties);
                    continue;
                }
                var polygons = new List<List<int>> { loop };
                // Every chord is expressed on the original face. Compute crossings
                // before changing its boundary so preview and commit share the same
                // junctions even when three or more pointers meet at one point.
                List<int>[] crossings = null;
                for (int i = 0; i < splits.Count; ++i)
                for (int j = i + 1; j < splits.Count; ++j)
                {
                    var (a,b) = splits[i];
                    var (c,d) = splits[j];
                    if (a == c || a == d || b == c || b == d) continue;
                    var p = Position(a);
                    var q = Position(c);
                    var u = Position(b) - p;
                    var v = Position(d) - q;
                    var cross = Vector3.Cross(u, v);
                    float denominator = cross.sqrMagnitude;
                    if (denominator <= 1e-12f * u.sqrMagnitude * v.sqrMagnitude) continue;
                    float t = Vector3.Dot(Vector3.Cross(q - p, v), cross) / denominator;
                    float r = Vector3.Dot(Vector3.Cross(q - p, u), cross) / denominator;
                    if (t <= 0 || t >= 1 || r <= 0 || r >= 1) continue;
                    var point = p + t * u;
                    // Skew chords on a warped face cannot share a vertex.
                    if (point != q + r * v) continue;
                    crossings ??= new List<int>[splits.Count];
                    var first = crossings[i] ??= new List<int>();
                    var second = crossings[j] ??= new List<int>();
                    int? existing = null;
                    foreach (int id in first)
                        if (Position(id) == point) { existing = id; break; }
                    int vertex = existing ?? AddVertex(point, ids[0]);
                    if (vertexCount > SerializationConsts.MAX_VERTICES_PER_MESH) return false;
                    if (!existing.HasValue) first.Add(vertex);
                    if (!second.Contains(vertex)) second.Add(vertex);
                }

                var inserted = crossings == null ? null : new HashSet<int>();
                for (int k = 0; k < splits.Count; ++k)
                {
                    var (a, b) = splits[k];
                    var path = crossings?[k];
                    if (path != null)
                    {
                        var start = Position(a);
                        path.Sort((x, y) => (Position(x) - start).sqrMagnitude.CompareTo((Position(y) - start).sqrMagnitude));
                    }
                    // Already inserted junctions divide the cut into chords of
                    // separate polygons. New junctions belong to both new loops.
                    List<int> interior = null;
                    if (path != null)
                    {
                        foreach (int id in path)
                        {
                            if (inserted.Add(id))
                            {
                                (interior ??= new List<int>()).Add(id);
                                continue;
                            }
                            if (!Bisect(a, id, interior)) return false;
                            a = id;
                            interior = null;
                        }
                    }
                    if (!Bisect(a, b, interior)) return false;
                }

                bool Bisect(int a, int b, List<int> interior)
                {
                    if (++faceCount > SerializationConsts.MAX_FACES_PER_MESH) return false;
                    List<int> part = null;
                    int i = -1, j = -1;
                    foreach (var polygon in polygons)
                    {
                        i = Corner(polygon, a, b, face.normal);
                        if (i < 0) continue;
                        j = Corner(polygon, b, a, face.normal);
                        if (j < 0) continue;
                        part = polygon;
                        break;
                    }
                    if (part == null) return false;
                    if (i > j)
                    {
                        (i,j) = (j,i);
                        interior?.Reverse();
                    }
                    if (j-i < 2 || part.Count-(j-i) < 2) return false;
                    var piece = part.GetRange(i, j-i+1);
                    polygons.Add(piece);
                    part.RemoveRange(i+1, j-i-1);
                    if (interior != null)
                    {
                        part.InsertRange(i + 1, interior);
                        for (int n = interior.Count - 1; n >= 0; --n) piece.Add(interior[n]);
                    }
                    return true;
                }
                foreach (var polygon in polygons)
                    if (!ValidLoop(face, polygon)) return false;
                if (op == null) continue;
                op.ModifyFace(face.id, loop, face.properties);
                foreach (var part in polygons.Skip(1)) op.AddFace(part, face.properties);
            }
            return op != null || MeshMath.ValidCutPatch(source, preview.Patch, pieces, preview.Before, preview.After);
        }
    }
}
