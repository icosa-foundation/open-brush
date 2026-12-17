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

using System.Collections.Generic;
using System.Collections.ObjectModel;
using com.google.apps.peltzer.client.model.util;
using UnityEngine;

namespace com.google.apps.peltzer.client.model.core
{
    public static class MeshDissolve
    {
        public static bool TryFinish(MMesh source, MMesh mesh, bool allowNoncoplanarFaces) =>
            MeshFixer.TryFinishTopology(source, mesh, allowNoncoplanarFaces, out _);

        public static MMesh PreviewDeleteEdge(MMesh source, int a, int b, bool allowNoncoplanarFaces,
            out IReadOnlyCollection<int> changed)
        {
            changed = null;
            var mesh = source.Clone();
            if (!DeleteEdge(mesh, a, b, allowNoncoplanarFaces)) return null;
            // Straightening and cleanup can span multiple operations.
            return MeshFixer.TryFinishTopology(source, mesh, allowNoncoplanarFaces, out changed) ? mesh : null;
        }

        // Face and vertex dissolves each commit one operation. Its edit log
        // identifies the complete patch without comparing every unchanged loop.
        private static MMesh FinishPreview(MMesh source, MMesh.GeometryOperation op, bool allowNoncoplanarFaces,
            out IReadOnlyCollection<int> changed)
        {
            changed = null;
            if (op == null) return null;
            var result = op.GetMesh();
            return MeshFixer.TryFinishTopology(source, result, allowNoncoplanarFaces, out changed, op) ? result : null;
        }

        public static bool DeleteEdge(MMesh mesh, int a, int b, bool allowNoncoplanarFaces = false)
        {
            var sides = new List<(Face face, int index)>();
            var (candidates, other) = mesh.EdgeFaceCandidates(a, b);
            foreach (int id in candidates)
            {
                if (!other.Contains(id)) continue;
                var face = mesh.GetFace(id);
                for (int i = 0; i < face.vertexIds.Count; i++)
                {
                    int from = face.vertexIds[i], to = face.vertexIds[(i + 1) % face.vertexIds.Count];
                    if ((from == a && to == b) || (from == b && to == a)) sides.Add((face, i));
                }
            }
            if (sides.Count != 2) return false;
            // The surviving face supplies the material. Keep it independent of which
            // side the controller hit and the order of the vertex incidence sets.
            if (sides[0].face.id > sides[1].face.id) sides.Reverse();
            var (first, i0) = sides[0];
            var (second, i1) = sides[1];
            if (first == second)
            {
                var loop = new List<int>(first.vertexIds);
                int count = loop.Count;
                if ((i1 + 1) % count == i0) (i0, i1) = (i1, i0);
                if ((i0 + 1) % count != i1 || count < 5) return false;
                var retained = new List<int>();
                for (int i = 0; i < count - 2; i++) retained.Add(loop[(i1 + 1 + i) % count]);
                var op = mesh.StartOperation();
                op.ModifyFace(first.id, retained, first.properties);
                op.Commit();
                MeshFixer.RemoveUnusedVertices(mesh, new[] { a, b });
                return true;
            }
            if (first.vertexIds[i0] == second.vertexIds[i1]) return false;
            // Two faces can share a subdivided straight edge. Removing only
            // the picked segment would leave a retraced spur in the merged loop.
            var left = first.vertexIds;
            var right = second.vertexIds;
            int LeftVertex(int n) => left[(i0 + n + left.Count) % left.Count];
            int RightVertex(int n) => right[(i1 + n + right.Count) % right.Count];
            int before = 0, after = 0;
            List<int> interior = null;
            int limit = Mathf.Min(left.Count, right.Count) - 2;
            while (after < limit && LeftVertex(2 + after) == RightVertex(-1 - after))
            {
                if (!CanRemove(LeftVertex(after), LeftVertex(1 + after), LeftVertex(2 + after))) return false;
                (interior ??= new List<int>()).Add(LeftVertex(1 + after));
                after++;
            }
            while (before + after < limit && LeftVertex(-1 - before) == RightVertex(2 + before))
            {
                if (!CanRemove(LeftVertex(1 - before), LeftVertex(-before), LeftVertex(-1 - before))) return false;
                (interior ??= new List<int>()).Add(LeftVertex(-before));
                before++;
            }
            a = LeftVertex(-before);
            b = LeftVertex(1 + after);
            var merged = new List<int>(left.Count + right.Count - 2 * (1 + before + after));
            for (int i = 1 + after; i < left.Count - before; i++) merged.Add(LeftVertex(i));
            for (int i = 1 + before; i < right.Count - after; i++) merged.Add(RightVertex(i));
            // A corner used again elsewhere is a bridge endpoint, not a
            // redundant subdivision on this seam.
            if (interior != null && new HashSet<int>(interior).Overlaps(merged)) return false;
            if (merged.Count < 3 || MeshMath.HasNewPinch(left, merged, right)) return false;
            if (allowNoncoplanarFaces || AreFacesCoplanar(mesh, first, second))
            {
                var op = mesh.StartOperation();
                op.DeleteFace(second.id);
                op.ModifyFace(first.id, merged, first.properties);
                op.Commit();
            }
            else if (!TryDeleteEdgeAndMakePlanar(mesh, a, b, first, second, merged.AsReadOnly())) return false;
            if (interior != null) MeshFixer.RemoveUnusedVertices(mesh, interior);
            RemoveRedundantColinearVertices(mesh, new[] { a, b });
            return true;

            bool CanRemove(int start, int middle, int end) =>
                mesh.reverseTable[middle].Count == 2 && Straight(mesh, start, middle, end);
        }

        public static bool AreVerticesCoplanar(MMesh mesh, ReadOnlyCollection<int> vertexIds)
            => MeshMath.AreVerticesCoplanar(mesh, vertexIds);

        public static bool AreFacesCoplanar(MMesh mesh, Face face1, Face face2)
            => MeshMath.TryGetPlanarLoop(mesh, face1.vertexIds, out var plane) &&
                MeshMath.VerticesOnPlane(mesh, face2.vertexIds, plane);

        public static bool RemoveRedundantColinearVertices(MMesh mesh, IEnumerable<int> candidateVertexIds)
        {
            bool mutated = false;
            foreach (int vertexId in candidateVertexIds)
            {
                if (!mesh.HasVertex(vertexId) || !mesh.reverseTable.TryGetValue(vertexId, out var incident) ||
                    incident.Count == 0) continue;

                // A junction can be straight through each individual face while
                // still joining different spans. Only erase a shared subdivision.
                (int, int)? span = null;
                foreach (int id in incident)
                {
                    var face = mesh.GetFace(id);
                    if (face.vertexIds.Count <= 3 || !TryGetStraightSpan(mesh, face, vertexId, out var current) ||
                        (span.HasValue && span.Value != current))
                    {
                        span = null;
                        break;
                    }
                    span = current;
                }
                if (!span.HasValue) continue;

                // The incidence set stays valid until commit. Every loop contains
                // the corner exactly once, so delete it in the same operation.
                var op = mesh.StartOperation();
                foreach (int id in incident)
                {
                    var face = mesh.GetFace(id);
                    var loop = new List<int>(face.vertexIds);
                    loop.Remove(vertexId);
                    op.ModifyFace(id, loop, face.properties);
                }
                op.DeleteVertex(vertexId);
                op.Commit();
                mutated = true;
            }

            return mutated;
        }

        public static bool TryDeleteEdgeAndMakePlanar(
            MMesh mesh, int a, int b, Face face1, Face face2, ReadOnlyCollection<int> mergedFaceVertexIds)
        {
            // Existing bridge endpoints can occur twice on the same plane.
            var fixedVertices = new List<int>(mergedFaceVertexIds.Count);
            foreach (int id in mergedFaceVertexIds)
                if (id != a && id != b) fixedVertices.Add(id);
            if (!MeshMath.TryGetPlanarLoop(mesh, fixedVertices.AsReadOnly(), out var targetPlane)) return false;

            MMesh.GeometryOperation planarDeleteOperation = mesh.StartOperation();
            planarDeleteOperation.ModifyVertexMeshSpace(
                a,
                ProjectPointOntoPlane(mesh.VertexPositionInMeshCoords(a), targetPlane));
            planarDeleteOperation.ModifyVertexMeshSpace(
                b,
                ProjectPointOntoPlane(mesh.VertexPositionInMeshCoords(b), targetPlane));
            planarDeleteOperation.DeleteFace(face2.id);
            planarDeleteOperation.ModifyFace(face1.id, mergedFaceVertexIds, face1.properties);
            planarDeleteOperation.Commit();
            return true;
        }

        private static bool TryGetStraightSpan(MMesh mesh, Face face, int vertexId, out (int, int) span)
        {
            span = default;
            int vertexIndex = face.vertexIds.IndexOf(vertexId);
            if (vertexIndex == -1)
            {
                return false;
            }

            // Removing just one occurrence disconnects the two sides of a bridge.
            for (int i = vertexIndex + 1; i < face.vertexIds.Count; i++)
                if (face.vertexIds[i] == vertexId) return false;

            int previousIndex = (vertexIndex - 1 + face.vertexIds.Count) % face.vertexIds.Count;
            int nextIndex = (vertexIndex + 1) % face.vertexIds.Count;
            int a = face.vertexIds[previousIndex], b = face.vertexIds[nextIndex];
            span = a < b ? (a, b) : (b, a);
            return Straight(mesh, a, vertexId, b);
        }

        private static bool Straight(MMesh mesh, int a, int vertexId, int b)
        {
            var previous = mesh.VertexPositionInMeshCoords(a);
            var point = mesh.VertexPositionInMeshCoords(vertexId);
            var next = mesh.VertexPositionInMeshCoords(b);
            // A reversal is collinear too, but removing its tip changes the outline.
            return Vector3.Dot(point - previous, next - point) > 0 && Math3d.AreColinear(previous, point, next);
        }

        public static bool CalculateCommonPlane(MMesh mesh, ReadOnlyCollection<int> vertexIds,
            out Plane commonPlane, out int indexOfThird)
            => MeshMath.CalculateCommonPlane(mesh, vertexIds, out commonPlane, out indexOfThird);

        public static void DeleteFaceAndMergeAdjacentFaces(MMesh mesh, int faceId)
        {
            AssertOrThrow.True(TryDeleteFace(mesh, faceId),
                $"Cannot collapse face {faceId} without pinching an adjacent face.");
        }

        public static bool TryDeleteFace(MMesh mesh, int faceId) =>
            DeleteFace(mesh, faceId, inPlace: true) != null;

        public static MMesh PreviewDeleteFace(MMesh source, int faceId, bool allowNoncoplanarFaces,
            out IReadOnlyCollection<int> changed) =>
            FinishPreview(source, DeleteFace(source, faceId, inPlace: false), allowNoncoplanarFaces, out changed);

        private static MMesh.GeometryOperation DeleteFace(MMesh source, int faceId, bool inPlace)
        {
            var face = source.GetFace(faceId);
            var deleted = new HashSet<int>(face.vertexIds);
            if (deleted.Count < 3 || deleted.Count != face.vertexIds.Count) return null;
            var affected = new HashSet<int>();
            var center = Vector3.zero;
            foreach (int id in face.vertexIds)
            {
                center += source.VertexPositionInMeshCoords(id);
                // Include faces that only touch the deleted ring at a vertex.
                affected.UnionWith(source.reverseTable[id]);
            }
            affected.Remove(faceId);

            // Two separate runs would collapse to the same corner twice. Dropping
            // the second occurrence would invent an edge across the neighbour.
            foreach (int id in affected)
            {
                var loop = source.GetFace(id).vertexIds;
                if (loop.Count < 3) return null;
                bool previous = deleted.Contains(loop[^1]);
                int runs = 0;
                foreach (int vertex in loop)
                {
                    bool remove = deleted.Contains(vertex);
                    if (remove && !previous && ++runs > 1) return null;
                    previous = remove;
                }
            }

            var mesh = inPlace ? source : source.Clone();
            var op = mesh.StartOperation();
            int merged = op.AddVertexMeshSpace(center / deleted.Count).id;
            var cleanup = new HashSet<int>();
            foreach (int id in affected)
            {
                var adjacent = source.GetFace(id);
                var replacement = ReplaceDeletedFaceVerticesWithMergedVertex(adjacent, deleted, merged);
                if (replacement.Count >= 3) op.ModifyFace(id, replacement, adjacent.properties);
                else
                {
                    op.DeleteFace(id);
                    cleanup.UnionWith(replacement);
                }
            }
            foreach (int id in deleted) op.DeleteVertex(id);
            op.DeleteFace(faceId);
            // Only the replacement loops can reference the new center.
            if (op.modifiedFaces.Count == 0) op.DeleteVertex(merged);
            cleanup.Remove(merged);
            MeshFixer.RemoveUnusedOriginals(source, op, cleanup);
            op.Commit();
            return op;
        }

        public static void DeleteVertexAndMergeAdjacentFaces(MMesh mesh, int vertexId)
        {
            AssertOrThrow.True(TryDeleteVertex(mesh, vertexId),
                $"Cannot dissolve vertex {vertexId} into a single polygon.");
        }

        public static bool TryDeleteVertex(MMesh mesh, int vertexId) =>
            DeleteVertex(mesh, vertexId, inPlace: true) != null;

        public static MMesh PreviewDeleteVertex(MMesh source, int vertexId, bool allowNoncoplanarFaces,
            out IReadOnlyCollection<int> changed) =>
            FinishPreview(source, DeleteVertex(source, vertexId, inPlace: false), allowNoncoplanarFaces, out changed);

        private static MMesh.GeometryOperation DeleteVertex(MMesh source, int vertexId, bool inPlace)
        {
            if (!source.reverseTable.TryGetValue(vertexId, out var incident) || incident.Count == 0) return null;

            // Each incident face contributes a directed path, from the vertex after
            // the removed corner to the one before it. Reject branches and bad winding.
            var paths = new Dictionary<int, (Face face, int corner)>(incident.Count);
            var ends = new HashSet<int>();
            int start = 0;
            foreach (int faceId in incident)
            {
                var face = source.GetFace(faceId);
                var ids = face.vertexIds;
                int corner = ids.IndexOf(vertexId);
                if (corner < 0 || ids.Count < 3) return null;
                int from = ids[(corner + 1) % ids.Count];
                int to = ids[(corner + ids.Count - 1) % ids.Count];
                if (from == vertexId || to == vertexId || from == to ||
                    !paths.TryAdd(from, (face, corner)) || !ends.Add(to)) return null;
                // A closed fan has no boundary to choose the first face. Keep
                // its material and first ear stable across adjacency rebuilds.
                if (paths.Count == 1 || faceId < paths[start].face.id) start = from;
            }

            // A boundary fan has exactly one unmatched start. A closed ring can
            // start anywhere. Multiple fans touching only at this vertex cannot merge.
            bool open = false;
            foreach (int from in paths.Keys)
            {
                if (ends.Contains(from)) continue;
                if (open) return null;
                start = from;
                open = true;
            }

            var first = paths[start].face;
            var loop = new List<int>();
            var seen = new HashSet<int>();
            int current = start;
            while (paths.Remove(current, out var path))
            {
                var ids = path.face.vertexIds;
                for (int i = 1; i < ids.Count - 1; ++i)
                {
                    int id = ids[(path.corner + i) % ids.Count];
                    if (id == vertexId || !seen.Add(id)) return null;
                    loop.Add(id);
                }
                current = ids[(path.corner + ids.Count - 1) % ids.Count];
            }
            if (paths.Count != 0) return null;
            if (open)
            {
                if (!seen.Add(current)) return null;
                loop.Add(current);
            }
            else if (current != start) return null;
            if (loop.Count < 3) return null;

            var mesh = inPlace ? source : source.Clone();
            var op = mesh.StartOperation();
            foreach (int faceId in incident)
                if (faceId != first.id) op.DeleteFace(faceId);
            op.ModifyFace(first.id, loop, first.properties);
            op.DeleteVertex(vertexId);
            op.Commit();
            return op;
        }

        private static List<int> ReplaceDeletedFaceVerticesWithMergedVertex(
            Face face, HashSet<int> deletedVertexIds, int mergedVertexId)
        {
            List<int> replacementVertexIds = new List<int>();
            bool mergedVertexAdded = false;

            foreach (int vertexId in face.vertexIds)
            {
                if (!deletedVertexIds.Contains(vertexId))
                {
                    replacementVertexIds.Add(vertexId);
                    continue;
                }

                if (mergedVertexAdded)
                {
                    continue;
                }

                mergedVertexAdded = true;
                replacementVertexIds.Add(mergedVertexId);
            }

            return replacementVertexIds;
        }

        private static Vector3 ProjectPointOntoPlane(Vector3 point, Plane plane)
        {
            return point - plane.normal * plane.GetDistanceToPoint(point);
        }
    }
}
