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
using System.Linq;
using System.Text;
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

    // Defines an extension to linked list to allow circular next operation and circular previous operation.
    public static class CircularLinkedList
    {
        public static LinkedListNode<Vertex> CircularNext(
            this LinkedListNode<Vertex> current)
        {
            if (current == current.List.Last)
            {
                return current.List.First;
            }
            else
            {
                return current.Next;
            }
        }
        public static LinkedListNode<Vertex> CircularPrevious(
            this LinkedListNode<Vertex> current)
        {
            if (current == current.List.First)
            {
                return current.List.Last;
            }
            else
            {
                return current.Previous;
            }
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
            if (border.Count == 3)
            {
                triangles.Add(new Triangle(border[2].id, border[0].id, border[1].id));
                return triangles;
            }

            Vector3 faceNormal = MeshMath.CalculateNormal(border);
            if (border.Count == 4)
            {
                // Clip the same first ear as the general path. Do not change the
                // diagonal of a warped quad or bridge a concave corner.
                var a = border[0];
                var b = border[1];
                var c = border[2];
                var d = border[3];
                if (Math3d.IsConvex(a.loc, d.loc, b.loc, faceNormal) &&
                    !Math3d.TriangleContainsPoint(d.loc, a.loc, b.loc, c.loc) &&
                    Math3d.IsConvex(b.loc, d.loc, c.loc, faceNormal))
                {
                    triangles.Add(new Triangle(d.id, a.id, b.id));
                    triangles.Add(new Triangle(d.id, b.id, c.id));
                    return triangles;
                }
            }

            // Store remaining vertices in a pseudo-circular linked list.
            LinkedList<Vertex> remaining = new LinkedList<Vertex>(border);

            // Initialize the three vertices to check for ears.
            LinkedListNode<Vertex> prev = remaining.Last;
            LinkedListNode<Vertex> current = remaining.First;
            LinkedListNode<Vertex> next = current.Next;

            bool noMoreEars = true;
            while (remaining.Count > 2)
            {
                if (Math3d.IsConvex(current.Value.loc, prev.Value.loc, next.Value.loc, faceNormal))
                {
                    bool cut = true;
                    // Check that none of the remaining vertices are inside.
                    LinkedListNode<Vertex> check = next.CircularNext();
                    while (check != prev)
                    {
                        // Because of hole patching, the same vertex might be in multiple places in the list.
                        // We can safely skip repetitions of the three points.
                        if (check.Value.loc == prev.Value.loc ||
                            check.Value.loc == current.Value.loc ||
                            check.Value.loc == next.Value.loc)
                        {
                            check = check.CircularNext();
                            continue;
                        }
                        if (Math3d.TriangleContainsPoint(prev.Value.loc, current.Value.loc, next.Value.loc, check.Value.loc))
                        {
                            cut = false;
                            break;
                        }
                        check = check.CircularNext();
                    }

                    if (cut)
                    {
                        noMoreEars = false;
                        triangles.Add(new Triangle(prev.Value.id, current.Value.id, next.Value.id));
                        remaining.Remove(current);
                        current = next;
                        next = next.CircularNext();

                        // Skip update logic which was handled above.
                        continue;
                    }
                }

                // Update node pointers.
                prev = current;
                current = next;
                next = next.CircularNext();

                // If looped around and no ear was cut, fall back to simple. convex implementation when ear-clipping fails.
                // NOTE: This should never happen provided we never have non-coplanar-faces, but we're just playing safe.
                if (current == remaining.First)
                {
                    if (noMoreEars)
                    {
                        // Fall back to simple. convex implementation when ear-clipping fails.
                        triangles = new List<Triangle>(border.Count);
                        for (int i = 2; i < border.Count; i++)
                        {
                            triangles.Add(new Triangle(
                              border[0].id,
                              border[i - 1].id,
                              border[i].id));
                        }
                        return triangles;
                    }
                    else
                    {
                        noMoreEars = true;
                    }
                }
            }
            return triangles;
        }
    }
}
