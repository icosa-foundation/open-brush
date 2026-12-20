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

        public static float NormalDistance(Vector3 delta, Vector3 unitNormal, float grid)
        {
            float distance = Vector3.Dot(delta, unitNormal);
            return grid > 0 ? Mathf.Round(distance / grid) * grid : distance;
        }

        public readonly struct Motion
        {
            public readonly Matrix4x4 Transform;
            internal readonly bool AlignOnly;
            // A spatial edit can move different parts of one mesh in opposite
            // directions. Keep the driver for each vertex until topology repair.
            internal readonly IReadOnlyDictionary<int, (Vector3 Position, int Pointer)> Targets;
            // A null value is alignment to a surface or another mesh. Only a
            // contact on this mesh supplies a vertex to weld to.
            internal readonly IReadOnlyDictionary<int, int?> Contacts;
            private readonly IReadOnlyDictionary<int, Vector3> m_Normals;

            private readonly IReadOnlyDictionary<Vector3, Vector3> m_Offsets;

            public Motion(Matrix4x4 transform, IReadOnlyDictionary<int, Vector3> normals = null,
                IReadOnlyDictionary<Vector3, Vector3> offsets = null, bool alignOnly = false)
            {
                Transform = transform;
                AlignOnly = alignOnly;
                Targets = null;
                Contacts = null;
                m_Normals = normals;
                m_Offsets = offsets;
            }

            public Motion(IReadOnlyDictionary<int, (Vector3 Position, int Pointer)> targets,
                IReadOnlyDictionary<int, int?> contacts = null) : this(Matrix4x4.identity)
            {
                Targets = targets;
                Contacts = contacts;
            }

            public Vector3 Apply(int id, Vector3 position)
            {
                if (Targets != null) return Targets[id].Position;
                if (m_Normals != null && m_Normals.TryGetValue(id, out var normal))
                    return position + (m_Offsets == null ? Vector3.Project(Transform.GetColumn(3), normal)
                        : m_Offsets[normal]);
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
            if (weldTo.HasValue && (vertices.Count != 1 || vertices[0] == weldTo.Value ||
                !source.HasVertex(weldTo.Value))) return null;
            var result = source.Clone();
            var moved = new HashSet<int>(vertices);
            var affected = MeshFixer.MoveAndJoin(source, result, moved, motion, weldTo);
            if (affected == null || result.faceCount == 0) return null;

            if (!MeshFixer.RepairAndValidate(source, result, affected, moved, allowNoncoplanarFaces,
                reshape: true, completePatch: true)) return null;
            affectedFaces = affected;
            return result;
        }
    }
}
