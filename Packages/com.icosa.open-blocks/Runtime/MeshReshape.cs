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
        {
            var result = source.Clone();
            var move = result.StartOperation();
            var affected = new HashSet<int>();
            foreach (int id in vertices)
            {
                affected.UnionWith(source.reverseTable[id]);
                move.ModifyVertexMeshSpace(id, motion.MultiplyPoint3x4(source.VertexPositionInMeshCoords(id)));
            }
            move.Commit();

            // Native Blocks faces are planar. Keep polygon loops wherever possible, and split
            // just the incident faces that a vertex or edge move has bent out of plane.
            var repair = result.StartOperation();
            foreach (int id in affected)
            {
                var face = result.GetFace(id);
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
                    if (Vector3.Dot(Vector3.Cross(b - a, c - a), face.normal) <= 0) return null;
                    if (!warped) continue;
                    var loop = new List<int> { tri.vertId0, tri.vertId1, tri.vertId2 };
                    if (i == 0) repair.ModifyFace(id, loop, face.properties);
                    else repair.AddFace(loop, face.properties);
                }
            }
            repair.Commit();
            result.RecalcBounds();
            return result;
        }
    }
}
