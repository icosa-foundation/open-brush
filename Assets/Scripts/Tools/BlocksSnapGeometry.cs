// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using UnityEngine;

namespace TiltBrush
{
    // Immutable mesh revisions are shared between previews and undo. Keep the face search
    // in mesh coordinates so moving either widget doesn't require rebuilding its index.
    internal sealed class BlocksSnapGeometry
    {
        internal sealed class Polygon
        {
            internal readonly Vector3[] Points;
            internal readonly Vector3 Center, Normal;
            internal readonly Bounds Bounds;
            private readonly int m_X, m_Y;
            private Vector3? m_Tangent;

            internal Polygon(MMesh mesh, Face face)
            {
                Points = face.vertexIds.Select(mesh.VertexPositionInMeshCoords).ToArray();
                Normal = face.normal.normalized;
                var bounds = new Bounds(Points[0], Vector3.zero);
                var sum = Vector3.zero;
                foreach (var p in Points) { sum += p; bounds.Encapsulate(p); }
                Bounds = bounds;
                Center = sum / Points.Length;
                int drop = Mathf.Abs(Normal.x) > Mathf.Abs(Normal.y) ? 0 : 1;
                if (Mathf.Abs(Normal.z) > Mathf.Abs(Normal[drop])) drop = 2;
                m_X = (drop + 1) % 3;
                m_Y = (drop + 2) % 3;
            }

            internal Vector3 Edge(int i) => Points[(i + 1) % Points.Length] - Points[i];

            internal Vector3 Tangent
            {
                get
                {
                    if (m_Tangent.HasValue) return m_Tangent.Value;
                    // Blocks uses the edge perpendicular to the most other edges as the face axis.
                    int best = -1;
                    Vector3 result = Vector3.zero;
                    for (int i = 0; i < Points.Length; i++)
                    {
                        var axis = Edge(i).normalized;
                        if (axis == Vector3.zero) continue;
                        int count = 0;
                        for (int j = 0; j < Points.Length; j++)
                            if (Mathf.Abs(Vector3.Dot(axis, Edge(j).normalized)) < 0.001f) count++;
                        if (count > best) { best = count; result = axis; }
                    }
                    m_Tangent = result;
                    return result;
                }
            }

            internal bool Contains(Vector3 p)
            {
                bool inside = false;
                var a = Points[Points.Length - 1];
                foreach (var b in Points)
                {
                    if ((a[m_Y] > p[m_Y]) != (b[m_Y] > p[m_Y]) && p[m_X] <
                        (b[m_X] - a[m_X]) * (p[m_Y] - a[m_Y]) / (b[m_Y] - a[m_Y]) + a[m_X]) inside = !inside;
                    a = b;
                }
                return inside;
            }
        }

        private sealed class Node
        {
            internal Bounds Box;
            internal int Start, End;
            internal Node Left, Right;
        }

        internal readonly MMesh Mesh;
        internal readonly Polygon[] Faces;
        private readonly Node m_Root;

        internal BlocksSnapGeometry(MMesh mesh)
        {
            Mesh = mesh;
            Faces = mesh.GetFaces().Where(f => f.vertexIds.Count >= 3 && f.normal.sqrMagnitude > 0)
                .Select(f => new Polygon(mesh, f)).ToArray();
            if (Faces.Length > 0) m_Root = Build(0, Faces.Length);
        }

        private Node Build(int start, int end)
        {
            var node = new Node { Box = Faces[start].Bounds, Start = start, End = end };
            for (int i = start + 1; i < end; i++) node.Box.Encapsulate(Faces[i].Bounds);
            if (end - start <= 8) return node;
            var size = node.Box.size;
            int axis = size.x >= size.y ? 0 : 1;
            if (size.z > size[axis]) axis = 2;
            Array.Sort(Faces, start, end - start, Comparer<Polygon>.Create((a, b) => a.Center[axis].CompareTo(b.Center[axis])));
            int middle = (start + end) / 2;
            node.Left = Build(start, middle);
            node.Right = Build(middle, end);
            return node;
        }

        internal enum Space { Universal, Face, Mesh }

        internal struct Match
        {
            internal Space Kind;
            internal Polygon SourceFace, TargetFace;
            internal float Score;
        }

        // Frame matrices map native metres into world units (including the widget's signed size).
        // Score faces by both separation and flushness, as in Open Blocks' SnapDetector.
        internal Match Detect(BlocksSnapGeometry source, Matrix4x4 from, Matrix4x4 to)
        {
            var best = new Match { Score = float.PositiveInfinity };
            if (m_Root == null) return best;
            var inverse = to.inverse;
            var relative = inverse * from;
            float unit = to.MultiplyVector(Vector3.right).magnitude;
            var sourceBounds = source.Mesh.localBounds;
            var sourceCenter = relative.MultiplyPoint3x4(sourceBounds.center);
            float radius = Mathf.Max(sourceBounds.extents.x, sourceBounds.extents.y, sourceBounds.extents.z) *
                from.MultiplyVector(Vector3.right).magnitude / unit;
            float centerDistance = (sourceCenter - Mesh.localBounds.center).magnitude;
            var meshMatch = new Match { Kind = Space.Mesh, Score = centerDistance * unit };
            if (centerDistance < radius * 0.65f) return meshMatch;

            float reach = 0.06f * App.METERS_TO_UNITS / unit + radius;
            var normals = relative.inverse.transpose;
            foreach (var face in source.Faces)
            {
                Vector3 p = relative.MultiplyPoint3x4(face.Center);
                if (Mesh.localBounds.Contains(p) && InsideAllPlanes(p)) return meshMatch;
                FindFace(m_Root, p, normals.MultiplyVector(face.Normal).normalized, face);
            }
            return best;

            bool InsideAllPlanes(Vector3 p)
            {
                foreach (var f in Faces)
                    if (Vector3.Dot(p - f.Center, f.Normal) >= -0.00001f) return false;
                return true;
            }

            void FindFace(Node node, Vector3 p, Vector3 normal, Polygon held)
            {
                if (node.Box.SqrDistance(p) > reach * reach) return;
                if (node.Left != null)
                {
                    FindFace(node.Left, p, normal, held);
                    FindFace(node.Right, p, normal, held);
                    return;
                }
                for (int i = node.Start; i < node.End; i++)
                {
                    var other = Faces[i];
                    float facing = -Vector3.Dot(normal, other.Normal);
                    if (facing <= 0.0001f) continue;
                    float d = Vector3.Dot(p - other.Center, other.Normal);
                    float separation = Mathf.Abs(d) * (1 + 1 / facing);
                    if (separation >= reach || separation * unit >= best.Score ||
                        !other.Contains(p - d * other.Normal)) continue;
                    best = new Match { Kind = Space.Face, Score = separation * unit, SourceFace = held, TargetFace = other };
                }
            }
        }
    }
}
