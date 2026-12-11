// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using UnityEngine;

namespace com.google.apps.peltzer.client.model.core
{
    public static class MeshReshape
    {
        public static MMesh MoveVertices(MMesh source, IReadOnlyList<int> vertices, Vector3 delta)
            => MoveVertices(source, vertices, Matrix4x4.Translate(delta));

        // Work on a revision so a rejected drag cannot modify the source or its undo state.
        public static MMesh MoveVertices(MMesh source, IReadOnlyList<int> vertices, Matrix4x4 motion)
            => MoveVertices(source, vertices, motion, null);

        public static MMesh MoveVertices(MMesh source, IReadOnlyList<int> vertices, Matrix4x4 motion, int? weldTo)
        {
            var result = source.Clone();
            var move = result.StartOperation();
            var affected = new HashSet<int>();
            foreach (int id in vertices)
            {
                affected.UnionWith(source.reverseTable[id]);
                if (weldTo == null)
                {
                    move.ModifyVertexMeshSpace(id, motion.MultiplyPoint3x4(source.VertexPositionInMeshCoords(id)));
                    continue;
                }
                if (vertices.Count != 1 || id == weldTo.Value || !source.HasVertex(weldTo.Value)) return null;
                foreach (int faceId in source.reverseTable[id])
                {
                    var face = source.GetFace(faceId);
                    var loop = new List<int>();
                    foreach (int old in face.vertexIds)
                    {
                        int next = old == id ? weldTo.Value : old;
                        if (loop.Count == 0 || loop[loop.Count - 1] != next) loop.Add(next);
                    }
                    if (loop.Count > 1 && loop[0] == loop[loop.Count-1]) loop.RemoveAt(loop.Count-1);
                    if (loop.Count < 3) move.DeleteFace(faceId);
                    else if (new HashSet<int>(loop).Count != loop.Count) return null;
                    else move.ModifyFace(faceId, loop, face.properties);
                }
                move.DeleteVertex(id);
            }
            move.Commit();
            if (result.faceCount == 0) return null;

            // Native Blocks faces are planar. Keep polygon loops wherever possible, and split
            // just the incident faces that a vertex or edge move has bent out of plane.
            var repair = result.StartOperation();
            foreach (int id in affected)
            {
                if (!result.TryGetFace(id, out var face)) continue;
                if (face.normal.sqrMagnitude < 0.5f) return null;
                var first = result.VertexPositionInMeshCoords(face.vertexIds[0]);
                bool warped = false;
                foreach (int vertex in face.vertexIds)
                {
                    float height = Vector3.Dot(result.VertexPositionInMeshCoords(vertex) - first, face.normal);
                    if (Mathf.Abs(height) > 0.00001f) warped = true;
                }

                var triangles = face.GetTriangulation(result);
                if (triangles.Count != face.vertexIds.Count - 2) return null;
                for (int i = 0; i < triangles.Count; ++i)
                {
                    var tri = triangles[i];
                    var a = result.VertexPositionInMeshCoords(tri.vertId0);
                    var b = result.VertexPositionInMeshCoords(tri.vertId1);
                    var c = result.VertexPositionInMeshCoords(tri.vertId2);
                    // A collapsed wall can retain a sliver of area after a world-to-mesh transform.
                    // Scale the tolerance to this triangle's original area so small models still reshape.
                    var originalA = source.VertexPositionInMeshCoords(tri.vertId0);
                    var originalB = source.VertexPositionInMeshCoords(tri.vertId1);
                    var originalC = source.VertexPositionInMeshCoords(tri.vertId2);
                    float originalArea = Vector3.Cross(originalB - originalA, originalC - originalA).magnitude;
                    if (Vector3.Dot(Vector3.Cross(b - a, c - a), face.normal) <= originalArea * 0.00001f) return null;
                    if (!warped) continue;
                    var loop = new List<int> { tri.vertId0, tri.vertId1, tri.vertId2 };
                    if (i == 0) repair.ModifyFace(id, loop, face.properties);
                    else repair.AddFace(loop, face.properties);
                }
            }
            repair.Commit();
            result.RecalcBounds();
            return MeshMath.PreservesClosedVolume(source, result) ? result : null;
        }
    }
}
