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
            if (weldTo.HasValue && (vertices.Count != 1 || vertices[0] == weldTo.Value ||
                !source.HasVertex(weldTo.Value))) return null;
            var moved = new HashSet<int>(vertices);
            var affected = MeshFixer.MoveAndJoin(result, moved, motion, weldTo);
            if (affected == null || result.faceCount == 0) return null;

            // Keep the original polygon wherever a moved convex corner can be split off.
            var repair = result.StartOperation();
            foreach (int id in affected)
            {
                if (!result.TryGetFace(id, out var face)) continue;
                if (!MeshFixer.SplitFaceIfNeeded(result, repair, face, moved)) return null;
            }
            repair.Commit();
            affected.UnionWith(repair.addedFaces);
            foreach (int id in affected)
            {
                if (!result.TryGetFace(id, out var face)) continue;
                if (face.normal.sqrMagnitude < 0.5f) return null;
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
                }
            }
            result.RecalcBounds();
            return MeshMath.PreservesClosedVolume(source, result) ? result : null;
        }
    }
}
