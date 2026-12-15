// SPDX-License-Identifier: Apache-2.0
#if UNITY_STANDALONE_WIN && RIGLAB_CHECKS
using UnityEngine;

namespace TiltBrush
{
    public sealed partial class RigLab
    {
        // Measure motion at the distal endpoint, never at the bone's Euler fields.
        // The old direct world delta fails this check when the shaft faces the user.
        void CheckPitch(int id, int end, string label)
        {
            var j = rig.joints[id];
            var child = rig.joints[end].bone;
            var initial = j.offset;
            var axis = (child.position - j.bone.position).normalized;
            var flat = Vector3.ProjectOnPlane(axis, Vector3.up).normalized;
            var length = Vector3.Distance(child.position, j.bone.position);
            bool ok = length > 1e-5f;
            float min = 1;
            foreach (float yaw in new[] { 0f, 90f, 180f, -90f })
            {
                StopGesture(true);
                picked.Add(id);
                pickedModel = rig;
                var facing = Quaternion.AngleAxis(yaw, Vector3.up) * flat;
                var start = Quaternion.LookRotation(facing, Vector3.up) * Quaternion.Euler(14, 0, 33);
                var pitch = Quaternion.AngleAxis(19, Vector3.Cross(facing, Vector3.up));
                BeginTurn(start);
                RotateHeld(pitch * start);
                rig.Step(.016f, 0);
                var up = child.position - j.bone.position;
                RotateHeld(Quaternion.Inverse(pitch) * start);
                rig.Step(.016f, 0);
                var down = child.position - j.bone.position;
                float change = Mathf.Min(up.normalized.y - axis.y, axis.y - down.normalized.y);
                min = Mathf.Min(min, change);
                ok &= change > .12f && Mathf.Abs(up.magnitude - length) < .0001f && Mathf.Abs(down.magnitude - length) < .0001f;
                RotateHeld(start);
                rig.Step(.016f, 0);
                ok &= j.offset.Equals(initial);
                StopGesture(true);
            }
            if (!ok)
                Debug.Log("[RigLab] minimum vertical change " + min + " for " + label);
            Check(ok, "up/down pitch at four grip headings " + label);
        }
        void VerifyWrist()
        {
            int Find(string suffix) => rig.joints.FindIndex(j => j.label.EndsWith(suffix));
            foreach (var side in new[] { "L_", "R_" })
            {
                CheckPitch(Find(side + "UpperArm"), Find(side + "LowerArm"), side + "upper arm");
                CheckPitch(Find(side + "LowerArm"), Find(side + "Hand"), side + "forearm");
                CheckPitch(Find(side + "Hand"), Find(side + "Middle1"), side + "palm");
                foreach (string finger in new[] { "Index", "Little", "Thumb", "Middle", "Ring" })
                    for (int k = 1; k <= 3; k++)
                    {
                        string key = side + finger + k;
                        CheckPitch(Find(key), Find(k == 3 ? key + "_end" : side + finger + (k + 1)), key);
                    }
                // Exercise the actual sphere and button transition path on a tiny
                // shaft, then grip a second time from the previously bent pose.
                int fingerId = Find(side + "Index1");
                var fingerRoot = rig.joints[fingerId];
                var tip = rig.joints[Find(side + "Index3_end")].bone;
                var target = (fingerRoot.bone.position + rig.joints[Find(side + "Index2")].bone.position) * .5f;
                var fingerPose = fingerRoot.offset;
                var direction = Vector3.ProjectOnPlane(fingerRoot.bone.position - tip.position, Vector3.up).normalized;
                var wrist = Quaternion.LookRotation(direction, Vector3.up);
                var up = Quaternion.AngleAxis(17, -(wrist * Vector3.right)) * wrist;
                var y = tip.position.y;
                void Sample(bool trigger, bool grip, Quaternion rotation)
                {
                    Gesture(target, rotation, trigger, grip);
                    rig.Step(.016f, 0);
                }
                Sample(true, false, wrist);
                Sample(false, false, wrist);
                bool onlyFinger = picked.SetEquals(new[] { fingerId });
                Sample(false, true, wrist);
                Sample(false, true, up);
                Sample(false, false, up);
                float first = tip.position.y;
                Sample(false, true, wrist);
                bool stable = Mathf.Abs(tip.position.y - first) < .0001f;
                Sample(false, true, up);
                Sample(false, false, up);
                Check(onlyFinger && first > y && stable && tip.position.y > first,
                      side + "index shaft pick and repeated grip raise fingertip");
                StopGesture(true);
                fingerRoot.offset = fingerPose;
                rig.ResetMotion();
            }
            var model = rig.widget.transform;
            var orientation = model.rotation;
            model.rotation = Quaternion.Euler(0, 128, 0) * orientation;
            CheckPitch(Find("R_Index1"), Find("R_Index2"), "rotated model");
            model.rotation = orientation;
            var brush = Quaternion.identity;
            int left = Find("L_UpperArm"), right = Find("R_UpperArm");
            var a = rig.joints[Find("L_LowerArm")].bone;
            var b = rig.joints[Find("R_LowerArm")].bone;
            var origin = a.position;
            var other = b.position;
            pickedModel = rig;
            picked.Add(left);
            picked.Add(right);
            BeginTurn(brush);
            RotateHeld(Quaternion.Euler(-22, 0, 0));
            rig.Step(.016f, 0);
            Check(roots.Count == 2 && a.position.y > origin.y && b.position.y > other.y, "opposite arms both rise with one grip");
            RotateHeld(brush);
            rig.Step(.016f, 0);
            RotateHeld(Quaternion.AngleAxis(41, Vector3.forward));
            rig.Step(.016f, 0);
            Check((a.position - origin).magnitude < .0001f && (b.position - other).magnitude < .0001f &&
                  rig.joints[left].offset.magnitude > 30 && rig.joints[right].offset.magnitude > 30, "roll twists each arm without swinging its axis");
            RotateHeld(brush);
            rig.Step(.016f, 0);
            StopGesture(true);

            // Synthetic imports with arbitrary bind roll, non-unit scales and
            // reflection at different levels of a hierarchy.
            var outer = new GameObject("Grip test").transform;
            var parent = new GameObject("Frame").transform;
            var pivot = new GameObject("Joint").transform;
            var end = new GameObject("End").transform;
            parent.SetParent(outer, false);
            pivot.SetParent(parent, false);
            end.SetParent(pivot, false);
            outer.rotation = Quaternion.Euler(39, -75, 43);
            parent.localRotation = Quaternion.Euler(12, 38, 87);
            var j = new RigModel.Joint { bone = pivot, rest = Quaternion.Euler(-32, 90, 151) };
            var start = Quaternion.Euler(0, 25, 0);
            var desired = Quaternion.Euler(0, 205, 0) * Vector3.forward;
            var lift = Quaternion.AngleAxis(25, -(start * Vector3.right));
            int passed = 0;
            foreach (var scale in new[]{Vector3.one,new Vector3(-1,1,1),new Vector3(1,-1,1),
                new Vector3(1,1,-1),new Vector3(-1.4f,.6f,.91f),new Vector3(.28f,2.5f,1.3f)})
            {
                outer.localScale = scale;
                j.offset = new Vector3(9, -3, 5);
                j.ApplyPose();
                end.position = pivot.position + desired;
                var root = new RotationRoot { joint = j };
                root.Calibrate(start, end.position - pivot.position);
                root.Turn(lift);
                j.ApplyPose();
                var d = (end.position - pivot.position).normalized;
                if (Mathf.Abs(d.y - Mathf.Sin(25 * Mathf.Deg2Rad)) < .0001f)
                    passed++;
            }
            Check(passed == 6, "arbitrary bind rolls and mirrored/non-uniform parents " + passed + "/6");
            Destroy(outer.gameObject);
        }
    }
}
#endif
