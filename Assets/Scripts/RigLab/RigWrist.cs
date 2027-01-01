// SPDX-License-Identifier: Apache-2.0
using UnityEngine;

namespace TiltBrush
{
    public sealed partial class RigLab
    {
        readonly struct RotationRoot
        {
            readonly RigModel.Joint joint;
            readonly Quaternion worldAtGrab;
            readonly Vector3 offsetAtGrab;

            public Vector3 Position => joint.bone.position;

            public RotationRoot(RigModel.Joint joint)
            {
                this.joint = joint;
                worldAtGrab = joint.bone.rotation;
                offsetAtGrab = joint.offset;
            }

            public void Turn(Quaternion worldDelta)
            {
                // Preserve the exact stored angles when the hand returns to its starting pose.
                if (worldDelta.x * worldDelta.x + worldDelta.y * worldDelta.y +
                    worldDelta.z * worldDelta.z < 1e-13f)
                {
                    joint.offset = offsetAtGrab;
                    return;
                }

                SetWorldRotation(worldDelta);
            }

            public void SetWorldRotation(Quaternion worldDelta)
            {
                var target = worldDelta * worldAtGrab;
                var local = Quaternion.Inverse(joint.ParentFrame) * target;
                var angles = (Quaternion.Inverse(joint.rest) * local).eulerAngles;
                for (int i = 0; i < 3; i++)
                    joint.offset[i] = Mathf.DeltaAngle(0, angles[i]);
            }

            public void Apply() => joint.ApplyPose();
        }

        // Only exists during a grip. The result is ordinary joint offsets, so a release,
        // undo, or saved sketch needs no IK state.
        sealed class LimbDrag
        {
            readonly RotationRoot upper, lower, tip;
            readonly Vector3 controllerStart, tipStart, first, second, axis, bend;

            public static LimbDrag Begin(RigModel model, int endpoint, RotationRoot tip, Vector3 controller)
            {
                if (model.human == null || !model.human.TryGetLimb(endpoint, out var a, out var b, out var hint))
                    return null;

                var first = b.bone.position - a.bone.position;
                var second = tip.Position - b.bone.position;
                if (first.sqrMagnitude < 1e-10f || second.sqrMagnitude < 1e-10f) return null;
                a.held = b.held = true;
                a.primed = b.primed = false;
                return new LimbDrag(new RotationRoot(a), new RotationRoot(b), tip, controller, first, second, hint);
            }

            LimbDrag(RotationRoot upper, RotationRoot lower, RotationRoot tip, Vector3 controller,
                Vector3 first, Vector3 second, Vector3 hint)
            {
                this.upper = upper;
                this.lower = lower;
                this.tip = tip;
                this.first = first;
                this.second = second;
                controllerStart = controller;
                tipStart = tip.Position;
                axis = (first + second).normalized;
                if (axis == Vector3.zero) axis = first.normalized;

                var pole = Vector3.ProjectOnPlane(first, axis);
                if (pole.sqrMagnitude < first.sqrMagnitude * 1e-6f)
                    pole = Vector3.ProjectOnPlane(hint, axis);
                if (pole.sqrMagnitude < 1e-10f)
                    pole = Vector3.Cross(axis, Mathf.Abs(axis.y) < .9f ? Vector3.up : Vector3.right);
                bend = pole.normalized;
            }

            public void Move(Vector3 controller, Quaternion rotation)
            {
                var displacement = controller - controllerStart;
                if (displacement.sqrMagnitude < 1e-12f)
                {
                    upper.Turn(Quaternion.identity);
                    lower.Turn(Quaternion.identity);
                    upper.Apply();
                    lower.Apply();
                    tip.Turn(rotation);
                }
                else
                {
                    Solve(first, second, axis, bend, tipStart + displacement - upper.Position,
                        out var upperDelta, out var lowerDelta);
                    // Convert each world rotation after its parent's new pose is applied.
                    upper.SetWorldRotation(upperDelta);
                    upper.Apply();
                    lower.SetWorldRotation(lowerDelta);
                    lower.Apply();
                    tip.SetWorldRotation(rotation);
                }
                tip.Apply();
            }

            static void Solve(Vector3 first, Vector3 second, Vector3 axis, Vector3 bend, Vector3 target,
                out Quaternion upperDelta, out Quaternion lowerDelta)
            {
                float a = first.magnitude, b = second.magnitude;
                float distance = target.magnitude;
                var direction = distance > 1e-6f ? target / distance : axis;
                float reach = Mathf.Clamp(distance, Mathf.Max(Mathf.Abs(a - b), 1e-6f), a + b);

                // Transport the original bend plane, then find the elbow or knee by
                // intersecting the two fixed-length segments at the clamped reach.
                var swing = Quaternion.FromToRotation(axis, direction);
                float along = (reach * reach + (a - b) * (a + b)) / (2 * reach);
                float height = Mathf.Sqrt(Mathf.Max(0, a * a - along * along));
                var mid = axis * along + bend * height;
                upperDelta = swing * Quaternion.FromToRotation(first, mid);
                lowerDelta = swing * Quaternion.FromToRotation(second, axis * reach - mid);
            }
        }
    }
}
