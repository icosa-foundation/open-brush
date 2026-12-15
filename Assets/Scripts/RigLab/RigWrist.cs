// SPDX-License-Identifier: Apache-2.0
#if UNITY_STANDALONE_WIN
using UnityEngine;

namespace TiltBrush
{
    public sealed partial class RigLab
    {
        // Use the real proximal-to-distal direction. Bind axes, bone roll and
        // left/right naming conventions are arbitrary across imported rigs.
        Vector3 GripShaft(int id)
        {
            var joints = rig.joints;
            var joint = joints[id];
            var origin = joint.bone.position;
            int best = -1;
            Vector3 sum = Vector3.zero, longest = Vector3.zero;
            // Ignore coincident helper joints and do not treat a sleeve as a wrist.
            for (int k = id + 1; k < joints.Count; k++)
            {
                var child = joints[k];
                if (!child.bone || child.skirt != joint.skirt)
                    continue;
                int p = child.parent;
                while (p > id && joints[p].bone && (joints[p].bone.position - origin).sqrMagnitude < 1e-12f)
                    p = joints[p].parent;
                if (p != id)
                    continue;
                var d = child.bone.position - origin;
                if (d.sqrMagnitude < 1e-12f)
                    continue;
                int score = (picked.Contains(k) ? 4 : 0) + (child.auto == joint.auto ? 2 : 0) +
                    (child.dynamic == joint.dynamic ? 1 : 0);
                if (score < best)
                    continue;
                if (score > best)
                {
                    sum = longest = Vector3.zero;
                    best = score;
                }
                // A palm with multiple fingers uses the center of those rays.
                sum += d;
                if (d.sqrMagnitude > longest.sqrMagnitude)
                    longest = d;
            }
            if (best >= 0)
                return sum.sqrMagnitude > longest.sqrMagnitude * .01f ? sum : longest;
            // Tip bones often have an unweighted end marker. Otherwise localTail
            // extrapolates the incoming segment in this joint's own coordinates.
            return joint.bone.TransformVector(joint.localTail);
        }

        struct RotationRoot
        {
            public RigModel.Joint joint;
            public int id;
            Matrix4x4 toParent;
            Quaternion alignment, fromStart;
            Vector3 shaft, normal, startOffset;
            bool valid;

            static Quaternion Upright(Vector3 direction, Vector3 fallback)
            {
                var up = Vector3.ProjectOnPlane(Vector3.up, direction);
                if (up.sqrMagnitude < .0001f)
                    up = Vector3.ProjectOnPlane(fallback, direction);
                return Quaternion.LookRotation(direction, up);
            }
            // Rebuild the full orientation from two directions in parent space.
            // Unlike Transform.rotation this includes reflected and scaled ancestors.
            bool ParentBasis(Vector3 forward, Vector3 up, out Quaternion basis)
            {
                basis = Quaternion.identity;
                var f = toParent.MultiplyVector(forward);
                var u = toParent.MultiplyVector(up);
                if (f.sqrMagnitude < 1e-18f || u.sqrMagnitude < 1e-18f)
                    return false;
                f /= f.magnitude;
                u = Vector3.ProjectOnPlane(u, f);
                if (u.sqrMagnitude < 1e-18f)
                    return false;
                basis = Quaternion.LookRotation(f, u / u.magnitude);
                return true;
            }
            public void Calibrate(Quaternion hand, Vector3 segment)
            {
                startOffset = joint.offset;
                var parent = joint.bone.parent;
                toParent = parent ? parent.worldToLocalMatrix : Matrix4x4.identity;
                if (joint.mount && parent)
                    toParent = Matrix4x4.Rotate(Quaternion.Inverse(joint.mount.rotation) * parent.rotation) * toParent;
                shaft = segment.sqrMagnitude > 1e-12f ? segment / segment.magnitude : Vector3.down;
                // Near vertical the azimuth is ill-defined. Preserve direct world
                // rotation there, especially for standing legs and the spine.
                bool vertical = Mathf.Abs(shaft.y) > .97f;
                normal = Vector3.ProjectOnPlane(vertical ? Vector3.forward : Vector3.up, shaft).normalized;
                alignment = Quaternion.identity;
                if (!vertical)
                {
                    var grip = Upright(hand * Vector3.forward, hand * Vector3.up);
                    var bone = Upright(shaft, Vector3.forward);
                    alignment = bone * Quaternion.Inverse(grip);
                }
                valid = ParentBasis(shaft, normal, out var initial);
                fromStart = Quaternion.Inverse(initial) * joint.Pose;
            }
            public void Turn(Quaternion delta)
            {
                if (!valid)
                    return;
                if (delta.x * delta.x + delta.y * delta.y + delta.z * delta.z < 1e-13f)
                {
                    joint.offset = startOffset;
                    return;
                }
                // The tip and the bone now share a pitch direction and an axial
                // twist, even if they pointed in opposite directions at pickup.
                var turn = alignment * delta * Quaternion.Inverse(alignment);
                if (!ParentBasis(turn * shaft, turn * normal, out var basis))
                    return;
                var local = basis * fromStart;
                var e = (Quaternion.Inverse(joint.rest) * local).eulerAngles;
                for (int i = 0; i < 3; i++)
                    joint.offset[i] = Mathf.DeltaAngle(0, e[i]);
            }
        }
    }
}
#endif
