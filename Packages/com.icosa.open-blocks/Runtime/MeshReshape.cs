// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using UnityEngine;

namespace com.google.apps.peltzer.client.model.core
{
    public static class MeshReshape
    {
        // Open Blocks Reshaper assigns a shared vertex to the first selected face.
        // Loose edge and vertex selections still follow the full grid delta.
        public static Dictionary<int, Vector3> FaceNormals(IEnumerable<Face> faces)
        {
            var normals = new Dictionary<int, Vector3>();
            foreach (var face in faces)
                foreach (int id in face.vertexIds)
                    normals.TryAdd(id, face.normal);
            return normals;
        }

        public readonly struct Motion
        {
            public readonly Matrix4x4 Transform;
            private readonly IReadOnlyDictionary<int, Vector3> m_Normals;

            public Motion(Matrix4x4 transform, IReadOnlyDictionary<int, Vector3> normals = null)
            {
                Transform = transform;
                m_Normals = normals;
            }

            public Vector3 Apply(int id, Vector3 position)
            {
                if (m_Normals != null && m_Normals.TryGetValue(id, out var normal))
                    return position + Vector3.Project(Transform.GetColumn(3), normal);
                return Transform.MultiplyPoint3x4(position);
            }
        }

        public static MMesh MoveVertices(MMesh source, IReadOnlyList<int> vertices, Vector3 delta)
            => MoveVertices(source, vertices, Matrix4x4.Translate(delta));

        // Work on a revision so a rejected drag cannot modify the source or its undo state.
        public static MMesh MoveVertices(MMesh source, IReadOnlyList<int> vertices, Matrix4x4 motion)
            => MoveVertices(source, vertices, motion, null);

        public static MMesh MoveVertices(MMesh source, IReadOnlyList<int> vertices, Matrix4x4 motion, int? weldTo,
            bool allowNoncoplanarFaces = false)
            => MoveVertices(source, vertices, new Motion(motion), weldTo, allowNoncoplanarFaces);

        public static MMesh MoveVertices(MMesh source, IReadOnlyList<int> vertices, Motion motion, int? weldTo,
            bool allowNoncoplanarFaces = false)
            => MoveVertices(source, vertices, motion, weldTo, allowNoncoplanarFaces, out _);

        // Includes newly split polygons. A weld can remove an affected face, so resolve
        // these IDs against the returned revision before drawing its outline.
        public static MMesh MoveVertices(MMesh source, IReadOnlyList<int> vertices, Motion motion, int? weldTo,
            bool allowNoncoplanarFaces, out IReadOnlyCollection<int> affectedFaces)
        {
            affectedFaces = null;
            var result = source.Clone();
            if (weldTo.HasValue && (vertices.Count != 1 || vertices[0] == weldTo.Value ||
                !source.HasVertex(weldTo.Value))) return null;
            var moved = new HashSet<int>(vertices);
            var affected = MeshFixer.MoveAndJoin(result, moved, motion, weldTo);
            if (affected == null || result.faceCount == 0) return null;

            // Keep the original polygon wherever a moved convex corner can be split off.
            if (!allowNoncoplanarFaces && !MeshFixer.SplitWarpedFaces(result, affected, moved)) return null;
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
            if (!MeshMath.PreservesClosedVolume(source, result)) return null;
            affectedFaces = affected;
            return result;
        }
    }
}
