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

                var target = worldDelta * worldAtGrab;
                var local = Quaternion.Inverse(joint.ParentFrame) * target;
                var angles = (Quaternion.Inverse(joint.rest) * local).eulerAngles;
                for (int i = 0; i < 3; i++)
                    joint.offset[i] = Mathf.DeltaAngle(0, angles[i]);
            }
        }
    }
}
