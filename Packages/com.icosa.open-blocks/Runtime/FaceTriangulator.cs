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

using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.util;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace com.google.apps.peltzer.client.model.render
{
    public struct Triangle : IEquatable<Triangle>
    {
        public int vertId0 { get; private set; }
        public int vertId1 { get; private set; }
        public int vertId2 { get; private set; }

        public Triangle(int v1, int v2, int v3)
        {
            vertId0 = v1;
            vertId1 = v2;
            vertId2 = v3;
        }

        public override string ToString()
        {
            return string.Format("[Triangle: vertId0={0}, vertId1={1}, vertId2={2}]", vertId0, vertId1, vertId2);
        }

        public override bool Equals(object obj)
        {
            return obj is Triangle ? Equals((Triangle)obj) : base.Equals(obj);
        }

        public bool Equals(Triangle other)
        {
            // Same vertices in same winding order.
            return (vertId0 == other.vertId0 && vertId1 == other.vertId1 && vertId2 == other.vertId2) ||
            (vertId0 == other.vertId1 && vertId1 == other.vertId2 && vertId2 == other.vertId0) ||
            (vertId0 == other.vertId2 && vertId1 == other.vertId0 && vertId2 == other.vertId1);
        }

        public override int GetHashCode()
        {
            // 10 bits for each id, ordered by size, beyond which collisions will occur.
            int min = Math.Min(vertId0, Math.Min(vertId1, vertId2));
            int max = Math.Max(vertId0, Math.Max(vertId1, vertId2));
            int mid = vertId0 + vertId1 + vertId2 - min - max;
            return (max << 20) + (mid << 10) + min;
        }
    }

    public class FaceTriangulator
    {

        /// <summary>
        ///   Triangulate an entire mesh and return all resulting triangles.
        /// </summary>
        /// <param name="mesh">The mesh to triangulate.</param>
        /// <returns>List of triangles that represent the same geometry as the given mesh.</returns>
        public static List<Triangle> TriangulateMesh(MMesh mesh)
        {
            List<Triangle> geometry = new List<Triangle>();
            foreach (Face f in mesh.GetFaces())
            {
                geometry.AddRange(f.GetTriangulation(mesh));
            }
            return geometry;
        }

        /// <summary>
        /// Triangulates the given face of the given mesh.
        /// </summary>
        /// <param name="mesh">The mesh to which the face belongs.</param>
        /// <param name="face">The face to triangulate.</param>
        /// <returns>The list of triangles that represents the geometry of the face.</returns>
        public static List<Triangle> TriangulateFace(MMesh mesh, Face face)
        {
            var ids = face.vertexIds;
            if (ids.Count == 3) return new List<Triangle>(1) { new Triangle(ids[2], ids[0], ids[1]) };
            List<Vertex> border = new List<Vertex>(face.vertexIds.Count);
            for (int i = 0; i < face.vertexIds.Count; i++)
            {
                border.Add(mesh.GetVertex(face.vertexIds[i]));
            }
            return Triangulate(border);
        }

        /// <summary>
        /// Triangulates the given face of the given mesh.
        /// </summary>
        /// <param name="mesh">The mesh to which the face belongs.</param>
        /// <param name="face">The face to triangulate.</param>
        /// <returns>The list of triangles that represents the geometry of the face.</returns>
        public static List<Triangle> TriangulateFace(MMesh.GeometryOperation operation, Face face)
        {

            List<Vertex> border = new List<Vertex>(face.vertexIds.Count);
            for (int i = 0; i < face.vertexIds.Count; i++)
            {
                border.Add(operation.GetCurrentVertex(face.vertexIds[i]));
            }
            return Triangulate(border);
        }

        public static List<Triangle> Triangulate(List<Vertex> border)
        {
            if (border.Count < 3) return new List<Triangle>();
            var triangles = new List<Triangle>(border.Count - 2);
            Triangulate(border, triangles);
            return triangles;
        }

        internal static bool TryTriangulateQuad(MMesh mesh, Face face, out Triangle first, out Triangle second)
        {
            var ids = face.vertexIds;
            return TryTriangulateQuad(mesh.GetVertex(ids[0]), mesh.GetVertex(ids[1]), mesh.GetVertex(ids[2]),
                mesh.GetVertex(ids[3]), face.normal, out first, out second);
        }

        // Clip the same first ear as the general path. A concave or warped
        // quad that cannot use this diagonal still needs full ear clipping.
        private static bool TryTriangulateQuad(Vertex a, Vertex b, Vertex c, Vertex d, Vector3 normal,
            out Triangle first, out Triangle second)
        {
            if (Math3d.IsConvex(a.loc, d.loc, b.loc, normal) &&
                !Math3d.TriangleContainsPoint(d.loc, a.loc, b.loc, c.loc) &&
                Math3d.IsConvex(b.loc, d.loc, c.loc, normal))
            {
                first = new Triangle(d.id, a.id, b.id);
                second = new Triangle(d.id, b.id, c.id);
                return true;
            }
            first = second = default;
            return false;
        }

        // Callers building an entire mesh can reuse the two lists across faces.
        public static void Triangulate(List<Vertex> border, List<Triangle> triangles)
        {
            triangles.Clear();
            if (border.Count < 3) return;
            if (border.Count == 3)
            {
                triangles.Add(new Triangle(border[2].id, border[0].id, border[1].id));
                return;
            }

            Vector3 faceNormal = MeshMath.CalculateNormal(border);
            if (border.Count == 4 && TryTriangulateQuad(border[0], border[1], border[2], border[3],
                faceNormal, out var first, out var second))
            {
                triangles.Add(first);
                triangles.Add(second);
                return;
            }

            // The border stays immutable. Splice ears from one ring of indices
            // without allocating a linked-list node per corner on every preview.
            int remaining = border.Count;
            // Native faces fit in 1 KiB. CSG can supply larger intermediate loops.
            Span<int> next = remaining <= 256 ? stackalloc int[remaining] : new int[remaining];
            for (int i = 1; i < remaining; i++) next[i - 1] = i;
            next[remaining - 1] = 0;
            int previous = remaining - 1;
            int skipped = 0;
            while (remaining > 2)
            {
                int current = next[previous];
                int after = next[current];
                var a = border[previous];
                var b = border[current];
                var c = border[after];
                bool ear = Math3d.IsConvex(b.loc, a.loc, c.loc, faceNormal);
                for (int i = next[after]; ear && i != previous; i = next[i])
                {
                    // Patched holes repeat exact points. Unity's approximate == can
                    // also skip a distinct corner inside a very small ear.
                    var point = border[i].loc;
                    if (point.Equals(a.loc) || point.Equals(b.loc) || point.Equals(c.loc)) continue;
                    if (Math3d.TriangleContainsPoint(a.loc, b.loc, c.loc, point)) ear = false;
                }
                if (ear)
                {
                    triangles.Add(new Triangle(a.id, b.id, c.id));
                    next[previous] = after;
                    remaining--;
                    skipped = 0;
                    continue;
                }

                previous = current;
                if (++skipped < remaining) continue;

                // Legacy fallback for a full circuit with no clippable ear.
                triangles.Clear();
                for (int i = 2; i < border.Count; i++)
                    triangles.Add(new Triangle(border[0].id, border[i - 1].id, border[i].id));
                break;
            }
        }
    }
}
