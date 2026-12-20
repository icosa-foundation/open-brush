// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using UnityEngine;
using Match = TiltBrush.BlocksSnapGeometry.Match;
using Space = TiltBrush.BlocksSnapGeometry.Space;

namespace TiltBrush
{
    internal struct BlocksSnapPose
    {
        internal enum Phase { Free, Preview, Locked }

        // Preserve the displayed lock when the user releases both triggers together.
        internal static Phase GetPhase(float pressure, bool locked, bool releasing)
        {
            if (locked && releasing) return Phase.Locked;
            if (pressure >= (locked ? 0.70f : 0.85f)) return Phase.Locked;
            return pressure >= 0.5f ? Phase.Preview : Phase.Free;
        }

        internal const float ContactRetention = 1.2f;
        private const float PointReach = 0.03f * App.METERS_TO_UNITS;
        private const float AxisReach = 0.04f * App.METERS_TO_UNITS;
        internal Matrix4x4 Correction;
        internal Quaternion? AlignedTurn;
        internal (int index, bool reversed)? FaceAxis;
        internal Vector3 From, To;
        internal bool HasEdge;
        internal Vector3 EdgeStart, EdgeEnd;

        internal static Vector3 RoundPoint(Vector3 v, float grid)
        {
            if (grid <= 0) return v;
            return new Vector3(Mathf.Round(v.x / grid), Mathf.Round(v.y / grid), Mathf.Round(v.z / grid)) * grid;
        }

        // Open Blocks StickyRotationSnapper uses a 55 degree release angle
        // to keep a small controller wobble from toggling between quarter turns.
        private const float ReleaseAngle = 55f;
        private static readonly float AxisReleaseCos = Mathf.Cos(ReleaseAngle * Mathf.Deg2Rad);

        // Plane normals have no preferred sign. Rolling the controller about
        // its normal should not break the lock on the current document axis.
        internal static int PlaneAxis(Vector3 normal, int previous)
        {
            if (previous >= 0 && Mathf.Abs(normal[previous]) > AxisReleaseCos * normal.magnitude)
                return previous;
            int axis = Mathf.Abs(normal.x) > Mathf.Abs(normal.y) ? 0 : 1;
            return Mathf.Abs(normal.z) > Mathf.Abs(normal[axis]) ? 2 : axis;
        }

        internal static Quaternion StickyTurn(Quaternion current, Quaternion previous)
        {
            if (Quaternion.Angle(previous, current) < ReleaseAngle) return previous;
            return current.NearestAxisAligned();
        }

        internal static Vector3 GridOffset(Bounds bounds, float grid)
        {
            if (grid <= 0) return Vector3.zero;
            var lower = RoundPoint(bounds.min, grid) - bounds.min;
            var upper = RoundPoint(bounds.max, grid) - bounds.max;
            for (int i = 0; i < 3; i++)
                if (Mathf.Abs(lower[i]) < Mathf.Abs(upper[i])) upper[i] = lower[i];
            return upper;
        }

        private static BlocksSnapPose Align(Vector3 reference, Vector3 destination, Quaternion rotation) =>
            new BlocksSnapPose
            {
                From = reference, To = destination,
                Correction = Matrix4x4.TRS(destination, rotation, Vector3.one) * Matrix4x4.Translate(-reference)
            };

        // A paired OBJ or reflected parent can flip axes above a rotated part.
        // Keep forward and up from the displayed geometry and leave handedness in X.
        internal static Quaternion PartAxes(Matrix4x4 frame) =>
            Quaternion.LookRotation(frame.MultiplyVector(Vector3.forward), frame.MultiplyVector(Vector3.up));

        internal static BlocksSnapPose Solve(Match match, Matrix4x4 from, Matrix4x4 to,
            Bounds heldBounds, Vector3 targetCenter, Quaternion axes, float grid, Quaternion? previousTurn = null,
            (int index, bool reversed)? previousAxis = null)
        {
            if (match.Kind == Space.Face)
            {
                var facePose = FacePose(match, from, to, grid, previousAxis, out var axis);
                facePose.FaceAxis = axis;
                return facePose;
            }

            var center = from.MultiplyPoint3x4(heldBounds.center);
            var orientation = PartAxes(from);
            var relative = Quaternion.Inverse(axes) * orientation;
            var aligned = previousTurn.HasValue ? StickyTurn(relative, previousTurn.Value) : relative.NearestAxisAligned();
            var turn = axes * aligned * Quaternion.Inverse(orientation);
            var position = Quaternion.Inverse(axes) * (center - targetCenter);
            var result = RoundPoint(position, grid);
            if (match.Kind == Space.Mesh)
            {
                if (position.magnitude < PointReach) result = Vector3.zero;
                else
                {
                    int axis = Mathf.Abs(position.x) > Mathf.Abs(position.y) ? 0 : 1;
                    if (Mathf.Abs(position.z) > Mathf.Abs(position[axis])) axis = 2;
                    var projected = Vector3.zero;
                    projected[axis] = position[axis];
                    if ((projected - position).sqrMagnitude < AxisReach * AxisReach) result = RoundPoint(projected, grid);
                }
            }
            else if (grid > 0)
            {
                // As in Blocks, bring the closer side of the rotated bounding box onto each grid plane.
                var basis = Matrix4x4.Rotate(Quaternion.Inverse(axes) * turn) * from;
                var rotated = BlocksSnapGeometry.TransformExtents(heldBounds.extents, basis);
                result = position + GridOffset(new Bounds(position, 2 * rotated), grid);
            }
            var pose = Align(center, targetCenter + axes * result, turn);
            pose.AlignedTurn = aligned;
            return pose;
        }

        private static BlocksSnapPose FacePose(Match match, Matrix4x4 from, Matrix4x4 to, float grid,
            (int index, bool reversed)? previousAxis, out (int index, bool reversed)? chosenAxis)
        {
            var src = match.SourceFace;
            var dst = match.TargetFace;
            var center = from.MultiplyPoint3x4(src.Center);
            var origin = to.MultiplyPoint3x4(dst.Center);
            var normal = to.inverse.transpose.MultiplyVector(dst.Normal).normalized;
            var tangent = to.MultiplyVector(dst.Tangent).normalized;
            var turn = Quaternion.FromToRotation(from.inverse.transpose.MultiplyVector(src.Normal), -normal);
            // Align the closest source edge with the representative target edge. Use the
            // closest direction of that line so grabbing an already flush part doesn't flip it.
            chosenAxis = null;
            float bestScore = float.PositiveInfinity;
            var chosen = Vector3.zero;
            for (int i = 0; i < src.Points.Length; i++)
            {
                if (!src.IsBoundary(i)) continue;
                var edge = turn * from.MultiplyVector(src.Edge(i)).normalized;
                if (edge == Vector3.zero) continue;
                bool reverse = Vector3.Dot(edge, tangent) < 0;
                var candidateAxis = reverse ? -edge : edge;
                float score = (candidateAxis - tangent).sqrMagnitude;
                if (previousAxis is { } previous && previous.index == i)
                {
                    // Compare chord distances, so even a many-sided cap can
                    // switch to a finer alignment. Retain the direction as
                    // well as the edge when crossing perpendicular.
                    var held = previous.reversed ? -edge : edge;
                    float retained = (held - tangent).sqrMagnitude / (ContactRetention * ContactRetention);
                    if (retained < score)
                    {
                        score = retained;
                        reverse = previous.reversed;
                        candidateAxis = held;
                    }
                }
                if (score >= bestScore) continue;
                bestScore = score;
                chosenAxis = (i, reverse);
                chosen = candidateAxis;
            }
            if (chosenAxis.HasValue) turn = Quaternion.FromToRotation(chosen, tangent) * turn;
            var projection = center - normal * Vector3.Dot(center - origin, normal);
            if ((projection - origin).sqrMagnitude < PointReach * PointReach) return Align(center, origin, turn);
            if (grid > 0)
            {
                var basis = Quaternion.LookRotation(normal, Vector3.Cross(normal, tangent));
                projection = origin + basis * RoundPoint(Quaternion.Inverse(basis) * (projection - origin), grid);
            }

            var flush = Align(center, projection, turn);
            var aligned = flush.Correction * from;
            // A locked face is solved every frame. Transform the reference loop
            // once, even when matching two many-sided caps.
            System.Span<Vector3> target = dst.Points.Length <= 256
                ? stackalloc Vector3[dst.Points.Length] : new Vector3[dst.Points.Length];
            for (int j = 0; j < target.Length; j++) target[j] = to.MultiplyPoint3x4(dst.Points[j]);
            float closest = PointReach;
            Vector3 a = default, b = default, c = default, d = default;
            for (int i = 0; i < src.Points.Length; i++)
            {
                if (!src.IsBoundary(i)) continue;
                var p = aligned.MultiplyPoint3x4(src.Points[i]);
                var q = aligned.MultiplyPoint3x4(src.Points[(i + 1) % src.Points.Length]);
                var sourceEdge = q - p;
                if (sourceEdge.sqrMagnitude <= 1e-10f) continue;
                for (int j = 0; j < dst.Points.Length; j++)
                {
                    if (!dst.IsBoundary(j)) continue;
                    var u = target[j];
                    var v = target[(j + 1) % target.Length];
                    var edge = v - u;
                    // A short crossing edge can be entirely inside PointReach. Only
                    // refine the face alignment when closer to parallel than perpendicular.
                    float dot = Vector3.Dot(sourceEdge, edge);
                    if (edge.sqrMagnitude <= 1e-10f || 2 * dot * dot <= sourceEdge.sqrMagnitude * edge.sqrMagnitude)
                        continue;
                    if (!Overlaps(p, q, u, edge) && !Overlaps(u, v, p, sourceEdge)) continue;
                    var line = edge.normalized;
                    float distance = (Vector3.Cross(p - u, line).magnitude + Vector3.Cross(q - u, line).magnitude) * 0.5f;
                    if (distance >= closest) continue;
                    closest = distance;
                    a = p; b = q; c = u; d = v;
                }
            }
            if (closest >= PointReach) return flush;
            var direction = (d - c).normalized;
            if (Vector3.Dot(b - a, direction) < 0) direction = -direction;
            var edgeTurn = Quaternion.FromToRotation(b - a, direction);
            // Rotate about the midpoint so reversing the loop gives the same slide.
            var midpoint = (a + b) * 0.5f;
            var snappedMidpoint = c + Vector3.Project(midpoint - c, direction);
            var halfEdge = edgeTurn * (b - a) * 0.5f;
            var snappedA = snappedMidpoint - halfEdge;
            var snappedB = snappedMidpoint + halfEdge;
            Vector3 shift = Vector3.zero;
            float shortest = PointReach * PointReach;
            CheckCorner(c - snappedA); CheckCorner(d - snappedA);
            CheckCorner(c - snappedB); CheckCorner(d - snappedB);
            var edgePose = Align(midpoint, snappedMidpoint + shift, edgeTurn);
            edgePose.Correction *= flush.Correction;
            edgePose.From = center;
            edgePose.To = edgePose.Correction.MultiplyPoint3x4(center);
            edgePose.HasEdge = true;
            edgePose.EdgeStart = c;
            edgePose.EdgeEnd = d;
            return edgePose;

            void CheckCorner(Vector3 delta)
            {
                if (delta.sqrMagnitude >= shortest) return;
                shortest = delta.sqrMagnitude;
                shift = delta;
            }
        }

        private static bool Overlaps(Vector3 a, Vector3 b, Vector3 origin, Vector3 edge)
        {
            float start = Vector3.Dot(a - origin, edge), end = Vector3.Dot(b - origin, edge);
            return Mathf.Min(start, end) <= edge.sqrMagnitude && Mathf.Max(start, end) >= 0;
        }
    }
}
