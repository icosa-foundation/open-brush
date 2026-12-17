// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using UnityEngine;

namespace com.google.apps.peltzer.client.model.core
{
    public static class FaceSubdivision
    {
        public struct Endpoint
        {
            public Vector3 Position { get; internal set; }
            internal int Start, End; // Equal IDs indicate an existing corner.
        }

        // Use the nearest end of this edge within Open Blocks' reuse tolerance.
        // A nearby vertex on an unrelated surface must not join the cut.
        internal static Endpoint OnSegment(int a, int b, Vector3 start, Vector3 end, Vector3 position)
        {
            const float reuseSquared = 0.00000025f;
            float da = (position - start).sqrMagnitude;
            float db = (position - end).sqrMagnitude;
            if (da < reuseSquared && da <= db) return new Endpoint { Start = a, End = a, Position = start };
            if (db < reuseSquared) return new Endpoint { Start = b, End = b, Position = end };
            return new Endpoint { Start = a, End = b, Position = position };
        }

        public static bool TrySnapCut(MMesh mesh, Face face, ref Endpoint first, ref Endpoint second)
        {
            var snappedFirst = NearestFeature(first);
            var snappedSecond = NearestFeature(second);
            var direction = snappedSecond - snappedFirst;
            if (direction.sqrMagnitude < 1e-12f) return false;
            if (!TryFindCut(mesh, face, (snappedFirst + snappedSecond) / 2, direction, out var a, out var b))
                return false;
            // A straight chord can cross outside a concave face. Use the snapped pair only
            // if the whole segment lies within the polygon.
            bool Matches(Vector3 x, Vector3 y) => (x - y).sqrMagnitude <= 1e-10f;
            if (!(Matches(a.Position, snappedFirst) && Matches(b.Position, snappedSecond)) &&
                !(Matches(a.Position, snappedSecond) && Matches(b.Position, snappedFirst))) return false;
            first = a;
            second = b;
            return true;

            Vector3 NearestFeature(Endpoint endpoint)
            {
                Vector3 nearest = endpoint.Position;
                float best = float.PositiveInfinity;
                var ids = face.vertexIds;
                for (int i = 0; i < ids.Count; ++i)
                {
                    var start = mesh.VertexPositionInMeshCoords(ids[i]);
                    var end = mesh.VertexPositionInMeshCoords(ids[(i + 1) % ids.Count]);
                    Consider(start);
                    Consider((start + end) / 2);
                }
                return nearest;

                void Consider(Vector3 point)
                {
                    float distance = (point - endpoint.Position).sqrMagnitude;
                    if (distance >= best) return;
                    best = distance;
                    nearest = point;
                }
            }
        }

        // The point must be in the picked polygon. On a concave face use the interval
        // containing that point, so the cut cannot bridge a gap outside the polygon.
        public static bool TryFindCut(MMesh mesh, Face face, Vector3 point, Vector3 direction,
            out Endpoint first, out Endpoint second)
        {
            first = second = default;
            direction = Vector3.ProjectOnPlane(direction, face.normal).normalized;
            if (direction == Vector3.zero) return false;
            var across = Vector3.Cross(face.normal, direction);
            float before = float.NegativeInfinity, after = float.PositiveInfinity;
            var ids = face.vertexIds;
            const float epsilon = 1e-6f;
            for (int i = 0; i < ids.Count; ++i)
            {
                int a = ids[i], b = ids[(i + 1) % ids.Count];
                var start = mesh.VertexPositionInMeshCoords(a);
                var end = mesh.VertexPositionInMeshCoords(b);
                float d0 = Vector3.Dot(start - point, across), d1 = Vector3.Dot(end - point, across);
                Endpoint hit;
                if (Mathf.Abs(d0) <= epsilon)
                    hit = new Endpoint { Start = a, End = a, Position = start };
                else if (Mathf.Abs(d1) > epsilon && (d1 > 0) != (d0 > 0))
                {
                    var position = Vector3.Lerp(start, end, d0 / (d0 - d1));
                    hit = OnSegment(a, b, start, end, position);
                }
                else continue;

                float along = Vector3.Dot(hit.Position - point, direction);
                if (Mathf.Abs(along) <= epsilon) return false;
                if (along < 0 && along > before) { before = along; first = hit; }
                if (along > 0 && along < after) { after = along; second = hit; }
            }
            if (float.IsInfinity(before) || float.IsInfinity(after)) return false;
            return IsInteriorCut(face, first, second);
        }

        internal static bool IsInteriorCut(Face face, Endpoint first, Endpoint second)
        {
            var ids = face.vertexIds;
            if (first.Start == first.End && (first.Start == second.Start || first.Start == second.End)) return false;
            if (second.Start == second.End && (second.Start == first.Start || second.Start == first.End)) return false;
            if (first.Start == first.End && second.Start == second.End)
            {
                int distance = Mathf.Abs(ids.IndexOf(first.Start) - ids.IndexOf(second.Start));
                if (distance == 1 || distance == ids.Count - 1) return false;
            }
            return true;
        }

        public static MMesh SplitFace(MMesh source, int faceId, Endpoint first, Endpoint second)
        {
            var mesh = source.Clone();
            var op = mesh.StartOperation();
            int start = VertexFor(first), end = VertexFor(second);
            var affected = new HashSet<int> { faceId };
            IncludeEdgeFaces(first);
            IncludeEdgeFaces(second);
            foreach (int id in affected)
            {
                var face = source.GetFace(id);
                var ids = face.vertexIds;
                var loop = new List<int>(ids.Count + 2);
                for (int i = 0; i < ids.Count; ++i)
                {
                    int a = ids[i], b = ids[(i + 1) % ids.Count];
                    loop.Add(a);
                    if (OnEdge(first, a, b)) loop.Add(start);
                    if (OnEdge(second, a, b)) loop.Add(end);
                }
                if (id != faceId)
                {
                    if (loop.Count != ids.Count) op.ModifyFace(id, loop, face.properties);
                    continue;
                }
                int left = loop.IndexOf(start), right = loop.IndexOf(end);
                if (left > right) (left, right) = (right, left);
                if (left < 0 || right - left < 2 || loop.Count - (right - left) < 2) return null;
                var half = loop.GetRange(left, right - left + 1);
                loop.RemoveRange(left + 1, right - left - 1);
                op.ModifyFace(id, loop, face.properties);
                op.AddFace(half, face.properties);
            }
            op.Commit();
            return mesh;

            int VertexFor(Endpoint p) => p.Start == p.End ? p.Start : op.AddVertexMeshSpace(p.Position).id;
            void IncludeEdgeFaces(Endpoint p)
            {
                if (p.Start != p.End) affected.UnionWith(source.reverseTable[p.Start]);
            }
        }

        private static bool OnEdge(Endpoint p, int a, int b) =>
            p.Start != p.End && ((a == p.Start && b == p.End) || (a == p.End && b == p.Start));
    }
}
