using UnityEngine;

namespace TiltBrush
{
    // All positions are in room space. The owner supplies the pivot and pose, and decides
    // how to apply the resulting rigid delta (widget, selection, or mesh geometry).
    internal sealed class TransformHandles
    {
        // Triplets are ordered by axis (plane handles use their normal).
        internal enum Handle
        {
            None, Center, MoveX, MoveY, MoveZ, PlaneYZ, PlaneZX, PlaneXY,
            RotateX, RotateY, RotateZ, ScaleX, ScaleY, ScaleZ, Uniform
        }

        internal const float PlaneOffset = .43f;
        internal const float PlaneHalfSize = .115f;

        internal const float Radius = .105f * App.METERS_TO_UNITS;
        internal const float Arrow = 1.4f;
        internal const float Cube = .68f;
        internal const float OuterRadius = 1.72f;
        internal static Handle PickHandle(Vector3 point, Vector3 pivot, Quaternion orientation, int mask, Vector3 normal)
        {
            return OnOuterRing(point, pivot, normal) ? Handle.Uniform : Pick(point, pivot, orientation, mask);
        }

        internal static float ScaleRatio(float ratio, bool snap) =>
            snap ? Mathf.Max(.1f, Mathf.Round(ratio * 10) / 10) : ratio;

        internal static Vector3 ViewNormal(Vector3 pivot)
        {
            Camera camera = App.VrSdk.GetVrCamera();
            return camera == null ? Vector3.zero : (camera.transform.position - pivot).normalized;
        }

        internal static bool IsAxisScale(Handle h) => h >= Handle.ScaleX && h <= Handle.ScaleZ;

        // A zero normal means uniform scaling is unavailable.
        internal static bool OnOuterRing(Vector3 point, Vector3 pivot, Vector3 normal)
        {
            if (normal == Vector3.zero) { return false; }
            Vector3 offset = (point - pivot) / Radius;
            float depth = Vector3.Dot(offset, normal);
            float distance = (offset - normal * depth).magnitude - OuterRadius;
            return depth * depth + distance * distance < .14f * .14f;
        }
        internal static Vector3 Axis(int i) => i == 0 ? Vector3.right : i == 1 ? Vector3.up : Vector3.forward;
        internal static int Index(Handle h) => ((int)h - (int)Handle.MoveX) % 3;
        internal static bool IsRing(Handle h) => h >= Handle.RotateX && h <= Handle.RotateZ;

        // Same dimensions as the display mesh. Test in normalized handle space so the
        // interaction tolerances stay constant when the user scales the world.
        internal static Handle Pick(Vector3 point, Vector3 pivot, Quaternion orientation, int scaleMask,
            bool translationOnly = false)
        {
            Vector3 p = Quaternion.Inverse(orientation) * (point - pivot) / Radius;
            if (p.sqrMagnitude < .23f * .23f) { return Handle.Center; }
            if (p.sqrMagnitude > 2.56f) { return Handle.None; }
            float best = .145f * .145f;
            Handle hit = Handle.None;
            for (int i = 0; i < 3; i++)
            {
                Vector3 axis = Axis(i);
                float along = p[i];
                float radial = (p - axis * along).magnitude;
                // At ring/shaft crossings the shaft wins on its centreline.
                float line = (p - axis * Mathf.Clamp(along, .23f, Arrow)).sqrMagnitude;
                if (line < best)
                {
                    best = line;
                    hit = Handle.MoveX + i;
                }
                Vector3 square = p - (Vector3.one - axis) * PlaneOffset;
                float a = Mathf.Max(0, Mathf.Abs(square[(i + 1) % 3]) - PlaneHalfSize);
                float b = Mathf.Max(0, Mathf.Abs(square[(i + 2) % 3]) - PlaneHalfSize);
                float plane = along * along + a * a + b * b;
                if (plane < best)
                {
                    best = plane;
                    hit = Handle.PlaneYZ + i;
                }
                if (translationOnly) continue;
                float ring = along * along + (radial - 1) * (radial - 1) + .001f;
                if (ring < best)
                {
                    best = ring;
                    hit = Handle.RotateX + i;
                }
                float cube = (p + axis * Cube).sqrMagnitude;
                if ((scaleMask & (1 << i)) != 0 && cube < best)
                {
                    best = cube;
                    hit = Handle.ScaleX + i;
                }
            }
            return hit;
        }

        // A desktop ray has no tip depth. Project onto the actual ring or square,
        // and onto a camera-facing plane containing each shaft for translation
        // and scale. Pick uses the same geometry and priorities as VR.
        internal static Handle PickRay(Ray ray, Vector3 pivot, Quaternion orientation, int scaleMask,
            Vector3 view, bool translationOnly, out Vector3 point, out Plane dragPlane)
        {
            point = default;
            dragPlane = new Plane(view, pivot);
            if (!dragPlane.Raycast(ray, out float depth)) return Handle.None;
            point = ray.GetPoint(depth);
            if ((point - pivot).sqrMagnitude < Radius * Radius * .23f * .23f) return Handle.Center;
            if (!translationOnly && OnOuterRing(point, pivot, view)) return Handle.Uniform;

            float nearest = float.PositiveInfinity;
            Handle best = Handle.None;
            for (int i = 0; i < 3; i++)
            {
                var axis = orientation * Axis(i);
                for (int pass = 0; pass < 2; pass++)
                {
                    bool shaft = pass == 0;
                    var normal = shaft ? Vector3.ProjectOnPlane(view, axis).normalized : axis;
                    // Nearly edge-on planes amplify a pixel of movement into a large jump.
                    if (Mathf.Abs(Vector3.Dot(normal, ray.direction)) < .08f) continue;
                    var plane = new Plane(normal, pivot);
                    if (!plane.Raycast(ray, out depth) || depth >= nearest) continue;
                    var p = ray.GetPoint(depth);
                    var hit = Pick(p, pivot, orientation, scaleMask, translationOnly);
                    if (hit == Handle.None || hit == Handle.Center || Index(hit) != i) continue;
                    bool onShaft = (hit >= Handle.MoveX && hit <= Handle.MoveZ) || IsAxisScale(hit);
                    if (shaft != onShaft) continue;
                    nearest = depth;
                    best = hit;
                    dragPlane = plane;
                    point = p;
                }
            }
            return best;
        }

        internal Handle Active { get; private set; }
        internal Vector3 Pivot { get; private set; }
        private Vector3 m_StartPoint;
        private Vector3 m_Axis;
        private Vector3 m_Radial;
        private float m_Angle;
        private float m_StartTwist;
        private float m_SnapStep;
        private float m_SnappedTwist;
        private Quaternion m_Orientation;

        internal void Begin(Handle handle, Vector3 point, Vector3 pivot, Quaternion orientation)
        {
            Active = handle;
            Pivot = pivot;
            m_StartPoint = point;
            m_Axis = orientation * Axis(Index(handle));
            m_Radial = Vector3.ProjectOnPlane(point - pivot, m_Axis);
            m_Angle = 0;
            m_StartTwist = 0;
            m_SnapStep = 0;
            m_Orientation = orientation;
        }

        // Use the scene as the zero reference, even when the object starts between steps.
        internal void SetSnapReference(Quaternion rotation)
        {
            if (!IsRing(Active)) { return; }
            // Swing-twist decomposition around the dragged local axis preserves the
            // other two degrees of freedom. At a singularity fall back to relative steps.
            Quaternion q = Quaternion.Inverse(rotation) * m_Orientation;
            float component = q[Index(Active)];
            if (component * component + q.w * q.w > 1e-8f)
            {
                float sign = q.w < 0 ? -1 : 1;
                m_StartTwist = 2 * Mathf.Rad2Deg * Mathf.Atan2(component * sign, q.w * sign);
            }
        }

        internal void End() => Active = Handle.None;

        internal Vector3 Translation(Vector3 point)
        {
            return ConstrainTranslation(point - m_StartPoint);
        }

        private Vector3 ConstrainTranslation(Vector3 delta)
        {
            if (Active == Handle.Center) { return delta; }
            return Active >= Handle.PlaneYZ && Active <= Handle.PlaneXY
                ? Vector3.ProjectOnPlane(delta, m_Axis) : Vector3.Project(delta, m_Axis);
        }

        internal TrTransform ConstrainedDelta(Vector3 point, GrabWidget target, TrTransform start, bool snap,
            bool usePivot = false, bool preview = false)
        {
            var settings = SelectionManager.m_Instance;
            if (IsRing(Active))
            {
                float step = settings.SnappingAngle;
                if (snap && step <= 0) step = 15;
                if (!settings.RotationSnapEnabled(Index(Active))) step = 0;
                if (preview) return RotationDelta(step, target.SnapReleaseAngle(step), true);
                return Delta(point, step, target.SnapReleaseAngle(step));
            }
            float grid = settings.SnappingGridSize;
            if (snap && grid <= 0) grid = settings.ConfiguredSnappingGridSize;
            return TrTransform.T(GridTranslation(point, target, start, grid, usePivot));
        }

        internal Vector3 GridTranslation(Vector3 point, GrabWidget widget, TrTransform start, float gridSize,
            bool usePivot = false)
        {
            var delta = Translation(point);
            if (gridSize <= 0) return delta;
            // Snap the same widget anchor as a direct grab. Constrain both the
            // input and the correction so neither can move a locked axis.
            var position = (usePivot ? Pivot : start.translation) + delta;
            var snapped = usePivot ? SelectionManager.m_Instance.SnapToGrid_GS(position, gridSize)
                : widget.SnapPositionToGrid_GS(position, start.rotation, gridSize);
            return delta + ConstrainTranslation(snapped - position);
        }

        internal float UniformRatio(Vector3 point, Vector3 normal)
        {
            float start = Vector3.ProjectOnPlane(m_StartPoint - Pivot, normal).magnitude;
            float radius = Vector3.ProjectOnPlane(point - Pivot, normal).magnitude;
            return start > Mathf.Epsilon ? Mathf.Max(.01f, radius / start) : 1;
        }

        internal float Scale(Vector3 point) =>
            Mathf.Max(.01f, 1 - Vector3.Dot(point - m_StartPoint, m_Axis) / (Cube * Radius));

        internal TrTransform Delta(Vector3 point, float snapDegrees, float releaseAngle)
        {
            if (!IsRing(Active)) { return TrTransform.T(Translation(point)); }
            Vector3 radial = Vector3.ProjectOnPlane(point - Pivot, m_Axis);
            // Passing through the pivot has no defined angle. Rebase on leaving it.
            float deadZone = Radius * Radius * .01f;
            if (radial.sqrMagnitude > deadZone && m_Radial.sqrMagnitude > deadZone)
            {
                m_Angle += Vector3.SignedAngle(m_Radial, radial, m_Axis);
            }
            m_Radial = radial;
            return RotationDelta(snapDegrees, releaseAngle, false);
        }

        // Evaluate a ghost from the angle already sampled for the live drag.
        // Previewing must not change either the turn count or the sticky snap.
        private TrTransform RotationDelta(float snapDegrees, float releaseAngle, bool preview)
        {
            float angle = m_Angle;
            if (snapDegrees > 0)
            {
                // Keep an unwrapped twist so multiple turns never switch Euler axes.
                float twist = m_StartTwist + m_Angle;
                float snapped = m_SnappedTwist;
                if (m_SnapStep != snapDegrees || Mathf.Abs(twist - snapped) > releaseAngle)
                    snapped = SelectionManager.QuantizeDegrees(twist, snapDegrees);
                if (!preview) m_SnappedTwist = snapped;
                angle = snapped - m_StartTwist;
            }
            if (!preview) m_SnapStep = snapDegrees;
            var rotation = Quaternion.AngleAxis(angle, m_Axis);
            return TrTransform.TR(Pivot - rotation * Pivot, rotation);
        }
    }
}
