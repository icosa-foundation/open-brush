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
        private const float MAX_COPLANAR_DISTANCE = 0.001f;

        public static bool DeleteEdge(MMesh mesh, int a, int b)
        {
            var sides = new List<(Face face, int index)>();
            foreach (int id in mesh.reverseTable[a])
            {
                var face = mesh.GetFace(id);
                for (int i = 0; i < face.vertexIds.Count; i++)
                {
                    int from = face.vertexIds[i], to = face.vertexIds[(i + 1) % face.vertexIds.Count];
                    if ((from == a && to == b) || (from == b && to == a)) sides.Add((face, i));
                }
            }
            if (sides.Count != 2) return false;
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
                var cleanup = mesh.StartOperation();
                if (mesh.reverseTable[a].Count == 0) cleanup.DeleteVertex(a);
                if (mesh.reverseTable[b].Count == 0) cleanup.DeleteVertex(b);
                cleanup.Commit();
                return true;
            }
            if (first.vertexIds[i0] == second.vertexIds[i1]) return false;
            var merged = new List<int>();
            foreach (var (side, index) in sides)
                for (int i = 1; i < side.vertexIds.Count; i++)
                    merged.Add(side.vertexIds[(index + i) % side.vertexIds.Count]);
            if (new HashSet<int>(merged).Count != merged.Count) return false;
            if (AreFacesCoplanar(mesh, first, second))
            {
                var op = mesh.StartOperation();
                op.DeleteFace(second.id);
                op.ModifyFace(first.id, merged, first.properties);
                op.Commit();
            }
            else if (!TryDeleteEdgeAndMakePlanar(mesh, a, b, first, second, merged.AsReadOnly())) return false;
            RemoveRedundantColinearVertices(mesh, new[] { a, b });
            return true;
        }

        public static bool AreVerticesCoplanar(MMesh mesh, ReadOnlyCollection<int> vertexIds)
        {
            // Easy case: if there are 3 or fewer vertices, they are coplanar.
            if (vertexIds.Count <= 3) return true;

            Plane facePlane;
            int indexOfThird;
            if (!CalculateCommonPlane(mesh, vertexIds, out facePlane, out indexOfThird))
            {
                return false;
            }

            // Now we need to check the remaining vertices to see if they are on the same plane.
            // We start at i == 2 because we know 0 and 1 are on the plane (as they were part of the definition).
            for (int i = 2; i < vertexIds.Count; i++)
            {
                // The third vertex that was used to define the plane is also coplanar by definition, so skip it for
                // a mild performance gain.
                if (i == indexOfThird) continue;

                Vector3 pos = mesh.VertexPositionInMeshCoords(vertexIds[i]);

                // To check if it's coplanar, we just calculate the distance from the vertex to the plane.
                // If that's not close to 0, then the vertex is not on the face's plane.
                if (Mathf.Abs(facePlane.GetDistanceToPoint(pos)) > MAX_COPLANAR_DISTANCE)
                {
                    return false;
                }
            }

            // If we got here, we didn't find any vertices that were too far away from the face's plane, so we have
            // determined that the face is coplanar.
            return true;
        }

        public static bool AreFacesCoplanar(MMesh mesh, Face face1, Face face2)
        {
            Plane facePlane;
            int indexOfThird;
            if (!CalculateCommonPlane(mesh, face1.vertexIds, out facePlane, out indexOfThird))
            {
                return false;
            }

            foreach (int vertexId in face2.vertexIds)
            {
                Vector3 pos = mesh.VertexPositionInMeshCoords(vertexId);
                if (Mathf.Abs(facePlane.GetDistanceToPoint(pos)) > MAX_COPLANAR_DISTANCE)
                {
                    return false;
                }
            }

            return true;
        }

        public static bool RemoveRedundantColinearVertices(MMesh mesh, IEnumerable<int> candidateVertexIds)
        {
            bool mutated = false;
            HashSet<int> processedVertexIds = new HashSet<int>();
            foreach (int vertexId in candidateVertexIds)
            {
                if (!processedVertexIds.Add(vertexId) || !mesh.HasVertex(vertexId))
                {
                    continue;
                }

                HashSet<int> incidentFaceIds = new HashSet<int>(mesh.reverseTable[vertexId]);
                if (incidentFaceIds.Count == 0)
                {
                    continue;
                }

                List<Face> incidentFaces = new List<Face>(incidentFaceIds.Count);
                bool canRemoveVertex = true;
                foreach (int faceId in incidentFaceIds)
                {
                    Face face;
                    if (!mesh.TryGetFace(faceId, out face))
                    {
                        continue;
                    }

                    if (face.vertexIds.Count <= 3 || !IsVertexColinearInFace(mesh, face, vertexId))
                    {
                        canRemoveVertex = false;
                        break;
                    }

                    incidentFaces.Add(face);
                }

                if (!canRemoveVertex || incidentFaces.Count == 0)
                {
                    continue;
                }

                MMesh.GeometryOperation removeVertexFromFacesOperation = mesh.StartOperation();
                foreach (Face face in incidentFaces)
                {
                    List<int> updatedVertexIds = new List<int>(face.vertexIds);
                    updatedVertexIds.Remove(vertexId);
                    removeVertexFromFacesOperation.ModifyFace(face.id, updatedVertexIds, face.properties);
                }
                removeVertexFromFacesOperation.Commit();

                if (mesh.reverseTable[vertexId].Count == 0)
                {
                    MMesh.GeometryOperation deleteVertexOperation = mesh.StartOperation();
                    deleteVertexOperation.DeleteVertex(vertexId);
                    deleteVertexOperation.CommitWithoutRecalculation();
                }

                mutated = true;
            }

            return mutated;
        }

        public static bool TryDeleteEdgeAndMakePlanar(
            MMesh mesh, int a, int b, Face face1, Face face2, ReadOnlyCollection<int> mergedFaceVertexIds)
        {
            List<int> planeVertexIds = new List<int>();
            foreach (int vertexId in mergedFaceVertexIds)
            {
                if ((vertexId == a || vertexId == b) || planeVertexIds.Contains(vertexId))
                {
                    continue;
                }

                planeVertexIds.Add(vertexId);
            }

            Plane targetPlane;
            int indexOfThird;
            if (planeVertexIds.Count < 3
                || !AreVerticesCoplanar(mesh, planeVertexIds.AsReadOnly())
                || !CalculateCommonPlane(mesh, planeVertexIds.AsReadOnly(), out targetPlane, out indexOfThird))
            {
                return false;
            }

            MMesh.GeometryOperation planarDeleteOperation = mesh.StartOperation();
            planarDeleteOperation.ModifyVertexMeshSpace(
                a,
                ProjectPointOntoPlane(mesh.VertexPositionInMeshCoords(a), targetPlane));
            planarDeleteOperation.ModifyVertexMeshSpace(
                b,
                ProjectPointOntoPlane(mesh.VertexPositionInMeshCoords(b), targetPlane));
            planarDeleteOperation.DeleteFace(face1.id);
            planarDeleteOperation.DeleteFace(face2.id);
            planarDeleteOperation.AddFace(new List<int>(mergedFaceVertexIds), face1.properties);
            planarDeleteOperation.Commit();
            return true;
        }

        private static bool IsVertexColinearInFace(MMesh mesh, Face face, int vertexId)
        {
            int vertexIndex = face.vertexIds.IndexOf(vertexId);
            if (vertexIndex == -1)
            {
                return false;
            }

            int previousIndex = (vertexIndex - 1 + face.vertexIds.Count) % face.vertexIds.Count;
            int nextIndex = (vertexIndex + 1) % face.vertexIds.Count;
            return Math3d.AreColinear(
                mesh.VertexPositionInMeshCoords(face.vertexIds[previousIndex]),
                mesh.VertexPositionInMeshCoords(vertexId),
                mesh.VertexPositionInMeshCoords(face.vertexIds[nextIndex]));
        }

        public static bool CalculateCommonPlane(MMesh mesh, ReadOnlyCollection<int> vertexIds,
            out Plane commonPlane, out int indexOfThird)
        {
            commonPlane = new Plane();
            indexOfThird = -1;

            // We need at least 3 vertices to get a plane.
            if (vertexIds.Count < 3) return false;

            // We need three non-colinear vertices to define the face's plane.
            // We will use vertices 0, 1 and search for another one that's not colinear with them.
            Vector3 first = mesh.VertexPositionInMeshCoords(vertexIds[0]);
            Vector3 second = mesh.VertexPositionInMeshCoords(vertexIds[1]);
            for (int i = 2; i < vertexIds.Count; i++)
            {
                Vector3 third = mesh.VertexPositionInMeshCoords(vertexIds[i]);
                if (!Math3d.AreColinear(first, second, third))
                {
                    // Found it. Vertices 0, 1 and i are non-colinear so we will use them to define a plane.
                    commonPlane = new Plane(first, second, third);
                    indexOfThird = i;
                    return true;
                }
            }
            return false;
        }

        public static void DeleteFaceAndMergeAdjacentFaces(MMesh mesh, int faceId)
        {
            Face faceToDelete = mesh.GetFace(faceId);
            MMesh.GeometryOperation deleteFaceOperation = mesh.StartOperation();

            Vector3 mergedVertexPositionMeshSpace = Vector3.zero;
            foreach (int vertexId in faceToDelete.vertexIds)
            {
                mergedVertexPositionMeshSpace += mesh.VertexPositionInMeshCoords(vertexId);
            }
            mergedVertexPositionMeshSpace /= faceToDelete.vertexIds.Count;

            Vertex mergedVertex = deleteFaceOperation.AddVertexMeshSpace(mergedVertexPositionMeshSpace);
            HashSet<int> deletedVertexIds = new HashSet<int>(faceToDelete.vertexIds);

            // Every face referencing any of the deleted vertices must be rewritten - not just faces sharing
            // an edge with the deleted face. A face touching the deleted ring at only a single vertex would
            // otherwise keep referencing a deleted vertex, corrupting the mesh.
            HashSet<int> affectedFaceIds = new HashSet<int>();
            foreach (int vertexId in faceToDelete.vertexIds)
            {
                affectedFaceIds.UnionWith(mesh.reverseTable[vertexId]);
            }
            affectedFaceIds.Remove(faceToDelete.id);

            foreach (int adjacentFaceId in affectedFaceIds)
            {
                Face adjacentFace = mesh.GetFace(adjacentFaceId);
                List<int> replacementVertexIds = ReplaceDeletedFaceVerticesWithMergedVertex(
                    adjacentFace, deletedVertexIds, mergedVertex.id);

                deleteFaceOperation.DeleteFace(adjacentFaceId);
                // A face that collapses below 3 vertices is degenerate; delete it without a replacement.
                if (replacementVertexIds.Count >= 3)
                {
                    deleteFaceOperation.AddFace(replacementVertexIds, adjacentFace.properties);
                }
            }

            foreach (int vertexId in faceToDelete.vertexIds)
            {
                deleteFaceOperation.DeleteVertex(vertexId);
            }

            deleteFaceOperation.DeleteFace(faceToDelete.id);
            deleteFaceOperation.Commit();
        }

        public static void DeleteVertexAndMergeAdjacentFaces(MMesh mesh, int vertexId)
        {
            MMesh.GeometryOperation deleteVertexOperation = mesh.StartOperation();

            Dictionary<int, int> startVertToFace = new Dictionary<int, int>();
            Dictionary<int, List<int>> faceToRetainedVerts = new Dictionary<int, List<int>>();

            int nextFaceId = -1;
            foreach (int faceId in mesh.reverseTable[vertexId])
            {
                if (nextFaceId == -1)
                {
                    nextFaceId = faceId;
                }

                Face face = mesh.GetFace(faceId);
                for (int i = 0; i < face.vertexIds.Count; i++)
                {
                    if (face.vertexIds[i] != vertexId)
                    {
                        continue;
                    }

                    List<int> retainedVerts = new List<int>();
                    int startIndex = (i + 1) % face.vertexIds.Count;
                    startVertToFace[face.vertexIds[startIndex]] = faceId;
                    int count = 0;
                    while (count < face.vertexIds.Count)
                    {
                        if (face.vertexIds[startIndex] != vertexId)
                        {
                            retainedVerts.Add(face.vertexIds[startIndex]);
                        }
                        startIndex = (startIndex + 1) % face.vertexIds.Count;
                        count++;
                    }
                    faceToRetainedVerts[faceId] = retainedVerts;
                }
            }

            List<int> newFaceVertexIds = new List<int>();
            HashSet<int> faces = new HashSet<int>(mesh.reverseTable[vertexId]);
            int infiniteLoopFailsafeLimit = faces.Count * 2;
            int failSafeCount = 0;

            while (faces.Count > 0 && failSafeCount <= infiniteLoopFailsafeLimit)
            {
                List<int> retainedVerts = faceToRetainedVerts[nextFaceId];

                faces.Remove(nextFaceId);
                deleteVertexOperation.DeleteFace(nextFaceId);

                if (retainedVerts.Count == 0)
                {
                    foreach (int faceId in faces)
                    {
                        nextFaceId = faceId;
                        break;
                    }
                }
                else
                {
                    newFaceVertexIds.AddRange(retainedVerts);
                    AssertOrThrow.True(startVertToFace.TryGetValue(retainedVerts[^1], out nextFaceId),
                        $"DeleteVertexAndMergeAdjacentFaces failed for vertex {vertexId}: broken face ring at vertex "
                        + retainedVerts[^1]);
                }

                failSafeCount++;
            }

            AssertOrThrow.True(failSafeCount <= infiniteLoopFailsafeLimit,
                $"DeleteVertexAndMergeAdjacentFaces failed for vertex {vertexId}: infinite loop detected.");

            deleteVertexOperation.DeleteVertex(vertexId);
            if (nextFaceId != -1 && newFaceVertexIds.Count > 0)
            {
                deleteVertexOperation.AddFace(newFaceVertexIds, mesh.GetFace(nextFaceId).properties);
            }
            deleteVertexOperation.Commit();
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
