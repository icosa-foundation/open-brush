// Copyright 2020 The Blocks Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using com.google.apps.peltzer.client.model.render;
using com.google.apps.peltzer.client.model.util;
using UnityEngine;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace com.google.apps.peltzer.client.model.core
{
    public static class MeshMath
    {
        // Ported from Open Blocks Selector.FindCoplanarFaces and MeshUtil.
        // All candidates must lie on the original plane, even across a long chain.
        public const float MaxCoplanarDistance = 0.001f;

        public static void FindCoplanarFaces(MMesh mesh, Face seed, HashSet<int> result)
        {
            result.Clear();
            result.Add(seed.id);
            if (!CalculateCommonPlane(mesh, seed.vertexIds, out var plane, out _)) return;

            var normal = plane.normal;
            if (!IsFaceCoplanarToPlane(mesh, seed, plane, normal)) return;
            var pending = new Queue<Face>();
            pending.Enqueue(seed);
            while (pending.Count > 0)
            {
                var loop = pending.Dequeue().vertexIds;
                for (int i = 0; i < loop.Count; i++)
                {
                    int start = loop[i], end = loop[(i + 1) % loop.Count];
                    // Use the mesh's reverse table instead of building a second edge index.
                    var (candidates, other) = mesh.EdgeFaceCandidates(end, start);
                    foreach (int id in candidates)
                    {
                        if (result.Contains(id) || !other.Contains(id)) continue;
                        var face = mesh.GetFace(id);
                        if (!HasEdge(face.vertexIds, start, end)) continue;
                        if (!IsFaceCoplanarToPlane(mesh, face, plane, normal)) continue;
                        result.Add(id);
                        pending.Enqueue(face);
                    }
                }
            }
        }

        // A loop bridged around a hole can visit a vertex more than once.
        public static bool HasEdge(ReadOnlyCollection<int> loop, int start, int end, bool directed = false)
        {
            for (int i = 0; i < loop.Count; i++)
            {
                if (loop[i] != start) continue;
                if (loop[(i + 1) % loop.Count] == end || (!directed && loop[(i + loop.Count - 1) % loop.Count] == end))
                    return true;
            }
            return false;
        }

        // A repeated corner is valid only where the source loop already
        // traversed a bridge in both directions and the edited loop still does.
        internal static bool HasNewPinch(ReadOnlyCollection<int> source, List<int> loop,
            ReadOnlyCollection<int> second = null)
        {
            static bool Bridge(ReadOnlyCollection<int> ids, int a, int b) =>
                HasEdge(ids, a, b, directed: true) && HasEdge(ids, b, a, directed: true);

            var seen = new HashSet<int>();
            for (int i = 0; i < loop.Count; i++)
            {
                int id = loop[i];
                if (seen.Add(id)) continue;
                var edited = loop.AsReadOnly();
                int exits = 0;
                for (int j = 0; j < loop.Count; j++)
                {
                    if (loop[j] != id) continue;
                    int next = loop[(j + 1) % loop.Count];
                    if (HasEdge(edited, next, id, directed: true) &&
                        (Bridge(source, id, next) || (second != null && Bridge(second, id, next)))) continue;
                    if (++exits > 1) return true;
                }
            }
            return false;
        }

        // The connected search uses a tolerance relative to its seed. Two nearby
        // planes can therefore include different faces at the far end of a patch.
        public static bool SameSelectionPlane(MMesh mesh, Face a, Face b)
        {
            if (!CalculateCommonPlane(mesh, a.vertexIds, out var first, out _) ||
                !CalculateCommonPlane(mesh, b.vertexIds, out var second, out _)) return false;
            return (first.normal.Equals(second.normal) && first.distance == second.distance) ||
                (first.normal.Equals(-second.normal) && first.distance == -second.distance);
        }

        internal static bool CalculateCommonPlane(MMesh mesh, ReadOnlyCollection<int> vertexIds,
            out Plane commonPlane, out int indexOfThird) =>
            FindPlane(mesh, vertexIds, out commonPlane, out _, out indexOfThird);

        private static bool FindPlane(MMesh mesh, ReadOnlyCollection<int> vertexIds,
            out Plane commonPlane, out int indexOfSecond, out int indexOfThird)
        {
            commonPlane = new Plane();
            indexOfSecond = 1;
            indexOfThird = -1;

            // We need at least 3 vertices to get a plane.
            if (vertexIds.Count < 3) return false;

            // Filtering the two endpoints of a dissolved edge can leave two
            // occurrences of a bridge corner together. Keep distinct tiny edges.
            Vector3 first = mesh.VertexPositionInMeshCoords(vertexIds[0]);
            Vector3 second = mesh.VertexPositionInMeshCoords(vertexIds[indexOfSecond]);
            while (first.Equals(second))
            {
                if (++indexOfSecond >= vertexIds.Count - 1) return false;
                second = mesh.VertexPositionInMeshCoords(vertexIds[indexOfSecond]);
            }
            for (int i = indexOfSecond + 1; i < vertexIds.Count; i++)
            {
                Vector3 third = mesh.VertexPositionInMeshCoords(vertexIds[i]);
                if (!Math3d.AreColinear(first, second, third))
                {
                    var normal = CalculateNormal(first, second, third);
                    if (normal == Vector3.zero) continue;
                    commonPlane = new Plane(normal, first);
                    indexOfThird = i;
                    return true;
                }
            }
            return false;
        }

        private static bool IsFaceCoplanarToPlane(MMesh mesh, Face face, Plane plane, Vector3 normalizedPlaneNormal)
        {
            if (face.normal.sqrMagnitude > Mathf.Epsilon && normalizedPlaneNormal.sqrMagnitude > Mathf.Epsilon)
            {
                Vector3 normalizedFaceNormal = face.normal.normalized;
                float alignment = Mathf.Abs(Vector3.Dot(normalizedFaceNormal, normalizedPlaneNormal));
                if (alignment < 0.999f)
                {
                    return false;
                }
            }

            return VerticesOnPlane(mesh, face.vertexIds, plane);
        }

        // Open Blocks MeshUtil.AreVerticesCoplanar. Skip the three vertices that
        // define the plane, particularly for small faces far from the origin.
        public static bool AreVerticesCoplanar(MMesh mesh, ReadOnlyCollection<int> vertexIds)
        {
            if (vertexIds.Count <= 3) return true;
            return TryGetPlanarLoop(mesh, vertexIds, out _);
        }

        internal static bool TryGetPlanarLoop(MMesh mesh, ReadOnlyCollection<int> vertexIds, out Plane plane) =>
            FindPlane(mesh, vertexIds, out plane, out int second, out int third) &&
            VerticesOnPlane(mesh, vertexIds, plane, second + 1, third);

        internal static bool VerticesOnPlane(MMesh mesh, ReadOnlyCollection<int> vertexIds,
            Plane plane, int start = 0, int third = -1)
        {
            for (int i = start; i < vertexIds.Count; i++)
            {
                if (i == third) continue;
                Vector3 vertexPosition = mesh.VertexPositionInMeshCoords(vertexIds[i]);
                float distance = Mathf.Abs(plane.GetDistanceToPoint(vertexPosition));
                if (distance > MaxCoplanarDistance)
                {
                    return false;
                }
            }

            return true;
        }

        public static bool PreservesClosedVolume(MMesh source, MMesh candidate) =>
            PreservesClosedVolume(source, candidate, null);

        internal static bool PreservesClosedVolume(MMesh source, MMesh candidate, HashSet<int> affected)
        {
            // Open surfaces are supported. Require a closed, consistently wound input before
            // treating a zero or reversed signed volume as evidence of a broken solid.
            double before = source.ClosedSixVolume;
            if (before == 0)
            {
                // Oppositely wound closed shells can cancel exactly. Their
                // combined sign carries no information, but a hole is still invalid.
                return !source.HasClosedTopology || source.ShellByVertex.Count == 0 ||
                    candidate.HasClosedTopology;
            }

            // Use the same origin as the cached source sum so unchanged terms
            // cancel. Never carry a delta forward into the committed revision.
            if (affected != null && affected.Count * 2 < source.faceCount &&
                (source.SharesTopology(candidate) || (source.faceCount >= 256 &&
                    affected.Count * 4 <= source.faceCount && PreservesPatchBoundary(source, candidate, affected))))
            {
                var center = source.localBounds.center;
                double estimate = before;
                foreach (int id in affected)
                {
                    if (source.TryGetFace(id, out var old)) estimate -= FaceSixVolume(source, old, center);
                    if (candidate.TryGetFace(id, out var current)) estimate += FaceSixVolume(candidate, current, center);
                }

                // Only fast-accept well-separated values. For thin solids,
                // reversals or near-cancellation use the full centered sum below.
                double span = Mathf.Max(source.localBounds.size.magnitude, candidate.localBounds.size.magnitude);
                if (estimate / before > 1e-5 && System.Math.Abs(estimate) > 1e-6 * span * span * span)
                    return true;
            }
            double after = candidate.ClosedSixVolume;
            return ValidVolumeChange(candidate, before, after);
        }

        private static bool ValidVolumeChange(MMesh mesh, double before, double after) =>
            after / before > 1e-6 && HasSignificantVolume(mesh, after);

        public static bool HasClosedVolume(MMesh mesh) =>
            HasSignificantVolume(mesh, mesh.ClosedSixVolume);

        private static bool HasSignificantVolume(MMesh mesh, double sixVolume)
        {
            // Open Blocks MeshValidator compares absolute volume with the cube of
            // the longest side. Self-intersection alone does not invalidate a solid.
            const double minRelativeVolume = 1e-12;
            var size = mesh.localBounds.size;
            double span = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            return System.Math.Abs(sixVolume) > 6 * minRelativeVolume * span * span * span;
        }

        // Six times the signed volume of the tetrahedron formed with the origin.
        // Promote before multiplying so nearly cancelling faces retain precision.
        public static double SignedSixVolume(Vector3 a, Vector3 b, Vector3 c) =>
            a.x * ((double)b.y * c.z - (double)b.z * c.y) +
            a.y * ((double)b.z * c.x - (double)b.x * c.z) +
            a.z * ((double)b.x * c.y - (double)b.y * c.x);

        internal static double FaceSixVolume(MMesh mesh, Face face, Vector3 center)
        {
            var loop = face.vertexIds;
            if (loop.Count < 3) return 0;
            double volume = 0;
            if (AreVerticesCoplanar(mesh, loop))
            {
                // For planar polygons the signed sum is independent of the diagonal,
                // including concave loops whose exterior triangles cancel.
                var a = mesh.VertexPositionInMeshCoords(loop[0]) - center;
                var b = mesh.VertexPositionInMeshCoords(loop[1]) - center;
                for (int i = 2; i < loop.Count; i++)
                {
                    var c = mesh.VertexPositionInMeshCoords(loop[i]) - center;
                    volume += SignedSixVolume(a, b, c);
                    b = c;
                }
            }
            else if (loop.Count == 4 && FaceTriangulator.TryTriangulateQuad(mesh, face, out var first, out var second))
            {
                return TriangleVolume(first) + TriangleVolume(second);
            }
            else
            {
                foreach (var triangle in face.GetTriangulation(mesh)) volume += TriangleVolume(triangle);
            }
            return volume;

            double TriangleVolume(Triangle triangle) => SignedSixVolume(
                mesh.VertexPositionInMeshCoords(triangle.vertId0) - center,
                mesh.VertexPositionInMeshCoords(triangle.vertId1) - center,
                mesh.VertexPositionInMeshCoords(triangle.vertId2) - center);
        }

        private static bool AddDirectedEdges(Face face, HashSet<(int, int)> edges)
        {
            var loop = face.vertexIds;
            if (loop.Count < 3) return false;
            for (int i = 0; i < loop.Count; ++i)
            {
                int left = loop[i], right = loop[(i + 1) % loop.Count];
                if (left == right || !edges.Add((left, right))) return false;
            }
            return true;
        }

        // The source is known closed. Boundary edges must survive with their
        // original winding. Internal edges can only appear or disappear in pairs.
        private static bool PreservesPatchBoundary(MMesh source, MMesh candidate, HashSet<int> affected)
        {
            var before = new HashSet<(int, int)>();
            var after = new HashSet<(int, int)>();
            foreach (int id in affected)
            {
                if (source.TryGetFace(id, out var old) && !AddDirectedEdges(old, before)) return false;
                if (candidate.TryGetFace(id, out var current) && !AddDirectedEdges(current, after)) return false;
            }
            return MatchesBoundary(source, before, after);
        }

        // Preview pieces retain their original face ID and are emitted together,
        // including extra triangles introduced by planar repair.
        internal static bool ValidCutPatch(MMesh source, MMesh patch, List<Face> pieces,
            HashSet<(int, int)> before, HashSet<(int, int)> after)
        {
            if (!source.HasClosedTopology) return true;
            var byVertex = source.ShellByVertex;
            double original = source.ClosedSixVolume;
            // Match the release policy for a single zero-volume surface,
            // including double-sided sheets that share boundary vertices.
            if (original == 0 && byVertex.Count == 0) return true;
            var volumes = byVertex.Count == 0 ? null : new Dictionary<Shell, double>();
            double volume = original;
            var center = source.localBounds.center;
            Face previous = null;
            Shell shell = null;
            foreach (var piece in pieces)
            {
                Face removed = null;
                if (piece.id != previous?.id)
                {
                    previous = removed = source.GetFace(piece.id);
                    if (!AddDirectedEdges(removed, before)) return false;
                    if (volumes != null) shell = source.SolidShells[byVertex[removed.vertexIds[0]]];
                    if (original != 0) volume -= FaceSixVolume(source, removed, center);
                }
                if (!AddDirectedEdges(piece, after)) return false;
                if (original != 0) volume += FaceSixVolume(patch, piece, center);
                if (shell != null) UpdateShellVolume(volumes, shell, source, removed, patch, piece);
            }
            // Cuts only insert points on existing edges, so the bounds are unchanged.
            return MatchesBoundary(source, before, after) &&
                (original == 0 || ValidVolumeChange(source, original, volume)) &&
                (volumes == null || ValidShellVolumes(volumes));
        }

        private static bool MatchesBoundary(MMesh source, HashSet<(int, int)> before, HashSet<(int, int)> after)
        {
            foreach (var (a, b) in before)
            {
                if (after.Contains((a, b))) continue;
                if (!before.Contains((b, a)) || after.Contains((b, a))) return false;
            }
            foreach (var (a, b) in after)
            {
                if (before.Contains((a, b))) continue;
                if (!after.Contains((b, a)) || before.Contains((b, a))) return false;
                // A new diagonal between old vertices could duplicate an edge
                // outside the edit. Check the less connected endpoint once.
                if (a > b || !source.HasVertex(a) || !source.HasVertex(b)) continue;
                if (!source.reverseTable.ContainsKey(a) || !source.reverseTable.ContainsKey(b)) continue;
                var (faces, other) = source.EdgeFaceCandidates(a, b);
                foreach (int id in faces)
                    if (other.Contains(id) && HasEdge(source.GetFace(id).vertexIds, a, b)) return false;
            }
            return true;
        }

        internal static bool CheckClosedTopology(MMesh mesh)
        {
            var edges = new HashSet<(int, int)>();
            foreach (var face in mesh.GetFaces())
                if (!AddDirectedEdges(face, edges)) return false;
            foreach (var (a, b) in edges)
                if (!edges.Contains((b, a))) return false;
            return true;
        }

        internal sealed class Shell
        {
            internal Vector3 Origin;
            internal double Volume;
        }

        // A disconnected solid can invert while the total volume stays positive.
        // Build the index once per topology. For the common single
        // shell, discard the traversal data and use the normal whole-mesh check.
        internal static Dictionary<int, int> FindSolidShells(MMesh mesh)
        {
            var byVertex = new Dictionary<int, int>(mesh.vertexCount);
            var pending = new Stack<Face>();
            var visited = new HashSet<int>();
            int count = 0;
            foreach (var seed in mesh.GetFaces())
            {
                if (!visited.Add(seed.id)) continue;
                count++;
                int shell = seed.vertexIds[0];
                pending.Push(seed);
                while (pending.Count != 0)
                {
                    var face = pending.Pop();
                    var loop = face.vertexIds;
                    for (int i = 0; i < loop.Count; i++)
                    {
                        int id = loop[i];
                        if (!byVertex.TryAdd(id, shell)) continue;
                        foreach (int next in mesh.reverseTable[id])
                            if (visited.Add(next)) pending.Push(mesh.GetFace(next));
                    }
                }
            }
            return count <= 1 ? new Dictionary<int, int>() : byVertex;
        }

        internal static Dictionary<int, Shell> MeasureShells(MMesh mesh)
        {
            var byVertex = mesh.ShellByVertex;
            var shells = new Dictionary<int, Shell>();
            foreach (var face in mesh.GetFaces())
            {
                int seed = byVertex[face.vertexIds[0]];
                if (!shells.TryGetValue(seed, out var shell))
                {
                    shell = new Shell { Origin = mesh.VertexPositionInMeshCoords(seed) };
                    shells.Add(seed, shell);
                }
                shell.Volume += FaceSixVolume(mesh, face, shell.Origin);
            }
            return shells;
        }

        // Returns null for a single solid. A hollow solid has multiple shells, so
        // connectivity alone would turn the walls of a cavity into a separate part.
        public static List<MMesh> SplitDisconnectedSolids(MMesh mesh, System.Func<int> nextId)
        {
            if (!mesh.HasClosedTopology || mesh.ShellByVertex.Count == 0) return null;
            var shells = mesh.SolidShells;
            double largest = 0;
            foreach (var shell in shells.Values)
            {
                if (shell.Volume == 0) return null;
                if (System.Math.Abs(shell.Volume) > System.Math.Abs(largest)) largest = shell.Volume;
            }

            var bodies = new List<int>();
            foreach (var pair in shells)
                if ((pair.Value.Volume > 0) == (largest > 0)) bodies.Add(pair.Key);
            if (bodies.Count < 2) return null;
            // Keep the largest body in the original slot. Smaller nested bodies
            // get first claim on their own cavities.
            bodies.Sort((a, b) => System.Math.Abs(shells[b].Volume).CompareTo(System.Math.Abs(shells[a].Volume)));
            var faces = new Dictionary<int, Dictionary<int, Face>>();
            foreach (int seed in shells.Keys) faces.Add(seed, new Dictionary<int, Face>());
            foreach (var face in mesh.GetFaces())
                faces[mesh.ShellByVertex[face.vertexIds[0]]].Add(face.id, face);

            var owners = new Dictionary<int, int>();
            foreach (var pair in shells)
            {
                if ((pair.Value.Volume > 0) == (largest > 0)) continue;
                int owner = bodies.FindLastIndex(seed =>
                    ShellContains(mesh, faces[seed].Values, pair.Value.Origin));
                if (owner < 0) return null;
                owners.Add(pair.Key, bodies[owner]);
            }
            foreach (var pair in owners)
                foreach (var face in faces[pair.Key].Values) faces[pair.Value].Add(face.id, face);

            var parts = new List<MMesh>(bodies.Count);
            foreach (int seed in bodies)
            {
                var vertices = new Dictionary<int, Vertex>();
                foreach (var face in faces[seed].Values)
                    foreach (int id in face.vertexIds) vertices.TryAdd(id, mesh.GetVertex(id));
                parts.Add(new MMesh(parts.Count == 0 ? mesh.id : nextId(), mesh.offset, mesh.rotation,
                    vertices, faces[seed], mesh.groupId,
                    mesh.remixIds == null ? null : new HashSet<string>(mesh.remixIds)));
            }
            return parts;
        }

        // The winding of a closed shell is +/-4 pi inside and zero outside.
        // Only needed when an edit leaves both multiple bodies and a cavity.
        private static bool ShellContains(MMesh mesh, IEnumerable<Face> faces, Vector3 point)
        {
            double angle = 0;
            foreach (var face in faces)
            {
                foreach (var triangle in face.GetTriangulation(mesh))
                {
                    var a = mesh.VertexPositionInMeshCoords(triangle.vertId0) - point;
                    var b = mesh.VertexPositionInMeshCoords(triangle.vertId1) - point;
                    var c = mesh.VertexPositionInMeshCoords(triangle.vertId2) - point;
                    double x = a.magnitude, y = b.magnitude, z = c.magnitude;
                    angle += 2 * System.Math.Atan2(SignedSixVolume(a, b, c),
                        x * y * z + Vector3.Dot(a, b) * z + Vector3.Dot(b, c) * x + Vector3.Dot(c, a) * y);
                }
            }
            return System.Math.Abs(angle) > 2 * System.Math.PI;
        }

        internal static bool PreservesSolidShells(MMesh source, MMesh candidate,
            IReadOnlyCollection<int> affected, Dictionary<int, int> vertexSources = null)
        {
            if (!source.HasClosedTopology) return true;
            var byVertex = source.ShellByVertex;
            if (byVertex.Count == 0) return true;
            var shells = source.SolidShells;
            var volumes = new Dictionary<Shell, double>();
            foreach (int id in affected)
            {
                source.TryGetFace(id, out var old);
                candidate.TryGetFace(id, out var current);
                if (old == null && current == null) continue;
                var loop = (old ?? current).vertexIds;
                int seed;
                if (old != null) seed = byVertex[loop[0]];
                else if (vertexSources != null)
                {
                    // New walls, caps and cut faces may start at an inserted vertex.
                    seed = byVertex[vertexSources.TryGetValue(loop[0], out int original) ? original : loop[0]];
                }
                else
                {
                    // Split triangles have at least two original corners. The
                    // third can be a new dissolve center or a cross-shell weld.
                    if ((!byVertex.TryGetValue(loop[0], out seed) ||
                         !byVertex.TryGetValue(loop[1], out var second) || second != seed) &&
                        !byVertex.TryGetValue(loop[2], out seed)) return false;
                }
                UpdateShellVolume(volumes, shells[seed], source, old, candidate, current);
            }
            return ValidShellVolumes(volumes);
        }

        private static void UpdateShellVolume(Dictionary<Shell, double> volumes, Shell shell,
            MMesh source, Face old, MMesh candidate, Face current)
        {
            if (!volumes.TryGetValue(shell, out double volume)) volume = shell.Volume;
            if (old != null) volume -= FaceSixVolume(source, old, shell.Origin);
            if (current != null) volume += FaceSixVolume(candidate, current, shell.Origin);
            volumes[shell] = volume;
        }

        private static bool ValidShellVolumes(Dictionary<Shell, double> volumes)
        {
            foreach (var pair in volumes)
                if (pair.Key.Volume != 0 && pair.Value / pair.Key.Volume <= 1e-6) return false;
            return true;
        }

        internal static double CalculateClosedSixVolume(MMesh mesh)
        {
            if (!mesh.HasClosedTopology) return 0;
            double volume = 0;
            var center = mesh.localBounds.center;
            foreach (var face in mesh.GetFaces()) volume += FaceSixVolume(mesh, face, center);
            return volume;
        }

        // Newell's area vector as a sum of cross products about a local origin.
        // Subtract before multiplying so small faces retain precision far from zero.
        internal struct PolygonNormal
        {
            private readonly Vector3 m_Origin;
            private Vector3 m_Previous;
            private Vector3 m_Area;

            public PolygonNormal(Vector3 first, Vector3 second)
            {
                m_Origin = first;
                m_Previous = second - first;
                m_Area = Vector3.zero;
            }

            public void Add(Vector3 point)
            {
                var next = point - m_Origin;
                m_Area += Vector3.Cross(m_Previous, next);
                m_Previous = next;
            }

            public Vector3 Normal => Math3d.Normalize(m_Area);
        }

        public static Vector3 CalculateNormal(List<Vertex> vertices)
        {
            if (vertices.Count < 3) return Vector3.zero;
            var normal = new PolygonNormal(vertices[0].loc, vertices[1].loc);
            for (int i = 2; i < vertices.Count; ++i) normal.Add(vertices[i].loc);
            return normal.Normal;
        }

        public static Vector3 CalculateNormal(ReadOnlyCollection<int> vertices, Dictionary<int, Vertex> verticesById)
        {
            if (vertices.Count < 3) return Vector3.zero;
            var normal = new PolygonNormal(verticesById[vertices[0]].loc, verticesById[vertices[1]].loc);
            for (int i = 2; i < vertices.Count; ++i) normal.Add(verticesById[vertices[i]].loc);
            return normal.Normal;
        }

        public static Vector3 CalculateNormal(Vector3 v1, Vector3 v2, Vector3 v3)
        {
            return Math3d.Normalize(Vector3.Cross(v2 - v1, v3 - v1));
        }
    }
}
