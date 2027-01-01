// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using UnityEngine;

namespace com.google.apps.peltzer.client.model.core
{
    public static class FaceSubdivision
    {
        public struct Endpoint
        {
            public Vector3 Position { get; internal set; }
            internal int Start, End;
            // Equal IDs indicate an existing corner. Preserve traversal order for loop cuts.
            public (int start, int end) Edge => (Start, End);
        }

        // Use the nearest end of this edge within Open Blocks' reuse tolerance.
        // A nearby vertex on an unrelated surface must not join the cut.
        internal static Endpoint OnSegment(int a, int b, Vector3 start, Vector3 end, Vector3 position)
        {
            const float reuseSquared = 0.00000025f;
            float da = (position - start).sqrMagnitude;
            float db = (position - end).sqrMagnitude;
            if (da < reuseSquared && (da < db || (da == db && a < b))) return new Endpoint { Start = a, End = a, Position = start };
            if (db < reuseSquared) return new Endpoint { Start = b, End = b, Position = end };
            return new Endpoint { Start = a, End = b, Position = position };
        }

        private const float CutEpsilon = 1e-6f;

        // Count an on-plane corner only as the start of its outgoing edge.
        // Interpolate in ID order so opposite traversals agree at the reuse threshold.
        internal static bool TryIntersectEdge(int a, int b, Vector3 start, Vector3 end,
            float da, float db, out Endpoint hit)
        {
            if (Mathf.Abs(da) <= CutEpsilon)
            {
                hit = new Endpoint { Start = a, End = a, Position = start };
                return true;
            }
            if (Mathf.Abs(db) <= CutEpsilon || (da > 0) == (db > 0))
            {
                hit = default;
                return false;
            }
            var position = a < b ? Vector3.Lerp(start, end, da / (da - db))
                                 : Vector3.Lerp(end, start, db / (db - da));
            hit = OnSegment(a, b, start, end, position);
            return true;
        }

        public static bool TrySnapCut(MMesh mesh, Face face, ref Endpoint first, ref Endpoint second)
        {
            // Retain exact corner IDs and midpoints. Re-intersecting a rounded
            // line can move the cut or switch to a different side of a narrow face.
            var a = first;
            var b = second;
            float bestA = first.Start == first.End ? 0 : float.PositiveInfinity;
            float bestB = second.Start == second.End ? 0 : float.PositiveInfinity;
            var ids = face.vertexIds;
            for (int i = 0; i < ids.Count && (bestA > 0 || bestB > 0); i++)
            {
                int from = ids[i], to = ids[(i + 1) % ids.Count];
                var start = mesh.VertexPositionInMeshCoords(from);
                var end = mesh.VertexPositionInMeshCoords(to);
                var corner = new Endpoint { Start = from, End = from, Position = start };
                var midpoint = OnSegment(from, to, start, end, (start + end) * 0.5f);
                Consider(corner, first.Position, ref a, ref bestA);
                Consider(corner, second.Position, ref b, ref bestB);
                if (midpoint.Start == midpoint.End) continue;
                Consider(midpoint, first.Position, ref a, ref bestA);
                Consider(midpoint, second.Position, ref b, ref bestB);
            }

            // As for loop cuts, reject an existing edge or a chord that leaves a
            // concave polygon. A rejected snap must leave the free cut intact.
            if ((b.Position - a.Position).sqrMagnitude < 1e-12f || !IsInteriorCut(mesh, face, a, b)) return false;
            first = a;
            second = b;
            return true;

            static void Consider(Endpoint candidate, Vector3 position, ref Endpoint nearest, ref float best)
            {
                if (best == 0) return;
                float distance = (candidate.Position - position).sqrMagnitude;
                if (distance >= best) return;
                nearest = candidate;
                best = distance;
            }
        }

        public static (int x, int y) ProjectionAxes(Vector3 normal)
        {
            int drop = Mathf.Abs(normal.x) > Mathf.Abs(normal.y) ? 0 : 1;
            if (Mathf.Abs(normal.z) > Mathf.Abs(normal[drop])) drop = 2;
            return ((drop + 1) % 3, (drop + 2) % 3);
        }

        // Cast a 2D crossing ray in the face plane. This also handles concave polygons.
        public static bool ContainsPoint(MMesh mesh, Face face, Vector3 point)
        {
            var (x, y) = ProjectionAxes(face.normal);
            bool inside = false;
            var ids = face.vertexIds;
            var previous = mesh.VertexPositionInMeshCoords(ids[ids.Count - 1]);
            for (int i = 0; i < ids.Count; i++)
            {
                var next = mesh.VertexPositionInMeshCoords(ids[i]);
                if (CrossesBoundary(previous, next, point, x, y, ref inside)) return true;
                previous = next;
            }
            return inside;
        }

        // Snap geometry already holds a dense loop. A ray testing solid volume
        // needs a half-open polygon so two faces sharing a seam count only once.
        public static bool ContainsPoint(Vector3[] loop, Vector3 point, int x, int y, bool includeBoundary)
        {
            if (loop.Length < 3) return false;
            bool inside = false;
            var previous = loop[loop.Length - 1];
            foreach (var next in loop)
            {
                if (CrossesBoundary(previous, next, point, x, y, ref inside) && includeBoundary) return true;
                previous = next;
            }
            return inside;
        }

        // Report exact contact separately from crossings of the positive X ray.
        private static bool CrossesBoundary(Vector3 a, Vector3 b, Vector3 point, int x, int y, ref bool inside)
        {
            float ax = a[x] - point[x], ay = a[y] - point[y];
            float bx = b[x] - point[x], by = b[y] - point[y];
            float side = ax * by - ay * bx;
            if (side == 0) return ax * bx + ay * by <= 0;
            if ((ay > 0) != (by > 0) && (side > 0) == (by > ay)) inside = !inside;
            return false;
        }

        // The point must be in the picked polygon. On a concave face use the interval
        // containing that point, so the cut cannot bridge a gap outside the polygon.
        public static bool TryFindCut(MMesh mesh, Face face, Vector3 point, Vector3 direction,
            out Endpoint first, out Endpoint second)
        {
            first = second = default;
            direction = Vector3.ProjectOnPlane(direction, face.normal).normalized;
            // A snapped midpoint can land in the gap of a concave face even when
            // both snapped endpoints lie exactly on its boundary.
            if (direction == Vector3.zero || !ContainsPoint(mesh, face, point)) return false;
            var across = Vector3.Cross(face.normal, direction);
            float before = float.NegativeInfinity, after = float.PositiveInfinity;
            var ids = face.vertexIds;
            for (int i = 0; i < ids.Count; ++i)
            {
                int a = ids[i], b = ids[(i + 1) % ids.Count];
                var start = mesh.VertexPositionInMeshCoords(a);
                var end = mesh.VertexPositionInMeshCoords(b);
                float d0 = Vector3.Dot(start - point, across), d1 = Vector3.Dot(end - point, across);
                if (!TryIntersectEdge(a, b, start, end, d0, d1, out var hit)) continue;

                float along = Vector3.Dot(hit.Position - point, direction);
                if (Mathf.Abs(along) <= CutEpsilon) return false;
                if (along < 0 && along > before) { before = along; first = hit; }
                if (along > 0 && along < after) { after = along; second = hit; }
            }
            if (float.IsInfinity(before) || float.IsInfinity(after)) return false;
            return IsInteriorCut(mesh, face, first, second);
        }

        internal static bool IsInteriorCut(MMesh mesh, Face face, Endpoint first, Endpoint second)
        {
            var ids = face.vertexIds;
            if (first.Start == first.End && (first.Start == second.Start || first.Start == second.End)) return false;
            if (second.Start == second.End && (second.Start == first.Start || second.Start == first.End)) return false;
            // A bridged loop can visit either endpoint more than once. Reject a
            // cut along an existing edge at any occurrence of the two corners.
            if (first.Start == first.End && second.Start == second.End &&
                MeshMath.HasEdge(ids, first.Start, second.Start)) return false;
            // A loop cut or a reused corner can move a chord off the line used
            // to find it. Its midpoint alone can miss a narrow concave notch.
            var (x, y) = ProjectionAxes(face.normal);
            Vector2 Project(Vector3 p) => new Vector2(p[x], p[y]);

            var start = Project(first.Position);
            var end = Project(second.Position);
            var chord = end - start;
            if (chord.sqrMagnitude == 0) return false;
            var midpoint = (start + end) * 0.5f;
            bool inside = false;
            int previous = ids[ids.Count - 1];
            var a = Project(mesh.VertexPositionInMeshCoords(previous));
            float sideA = Cross(chord, a - start);
            foreach (int id in ids)
            {
                var b = Project(mesh.VertexPositionInMeshCoords(id));
                float sideB = Cross(chord, b - start);
                if (sideB == 0 && Vector2.Dot(b - start, b - end) < 0) return false;
                if ((sideA > 0) != (sideB > 0))
                {
                    var edge = b - a;
                    // Count crossings on the ray from the midpoint towards the end.
                    // Any other boundary crossing within the chord invalidates it.
                    if ((Cross(edge, midpoint - a) > 0) == (sideB > sideA)) inside = !inside;
                    if (!OnEdge(first, previous, id) && !OnEdge(second, previous, id) &&
                        (Cross(edge, start - a) > 0) != (Cross(edge, end - a) > 0)) return false;
                }
                previous = id;
                a = b;
                sideA = sideB;
            }
            return inside;

            static float Cross(Vector2 u, Vector2 v) => u.x * v.y - u.y * v.x;
            static bool OnEdge(Endpoint point, int a, int b) =>
                (point.Start == a || point.Start == b) && (point.End == a || point.End == b);
        }

        public static MMesh SplitFace(MMesh source, int faceId, Endpoint first, Endpoint second,
            bool allowNoncoplanarFaces = false)
            => MeshSubdivision.Apply(source, new[] { new MeshSubdivision.Cut(faceId, first, second) },
                allowNoncoplanarFaces);
    }
}
