// SPDX-License-Identifier: Apache-2.0
using System.Collections.Generic;
using UnityEngine;

namespace TiltBrush
{
    // Model-space segments from the bind matrices keep weights independent of the
    // displayed animation frame when a sketch is reopened or an edit is undone.
    internal sealed class RigBoneWeights
    {
        internal readonly Transform[] bones;
        internal readonly Matrix4x4[] bindposes;
        const int BlockSize = 4;
        readonly Segment[] segments;
        readonly Bounds[] blockBounds;
        readonly float minimumRadiusSquared;

        readonly struct Segment
        {
            public readonly int bone;
            readonly Vector3 start, axis;
            readonly float inverseLengthSquared;

            public Segment(int index, Vector3 a, Vector3 b)
            {
                bone = index;
                start = a;
                axis = b - a;
                float lengthSquared = axis.sqrMagnitude;
                inverseLengthSquared = lengthSquared > 0 ? 1 / lengthSquared : 0;
            }

            public Bounds Bounds
            {
                get
                {
                    var bounds = new Bounds(start, Vector3.zero);
                    bounds.Encapsulate(start + axis);
                    return bounds;
                }
            }

            public float DistanceSquared(Vector3 point)
            {
                Vector3 offset = point - start;
                float t = Mathf.Clamp01(Vector3.Dot(offset, axis) * inverseLengthSquared);
                return (offset - t * axis).sqrMagnitude;
            }
        }

        internal RigBoneWeights(Transform root, List<RigModel.Joint> joints,
            Dictionary<Transform, Matrix4x4> rest, HashSet<Transform> deformingBones = null)
        {
            var palette = new List<Transform>();
            var matrices = new List<Matrix4x4>();
            var lines = new List<Segment>();
            var hasChild = new bool[joints.Count];
            var indices = new int[joints.Count];
            var local = root.worldToLocalMatrix;
            var bounds = new Bounds();
            for (int i = 0; i < joints.Count; ++i)
            {
                var joint = joints[i];
                indices[i] = -1;
                if (!rest.TryGetValue(joint.bone, out var bind)) continue;
                var modelFromBone = local * bind;
                var start = (Vector3)modelFromBone.GetColumn(3);
                if (deformingBones == null || deformingBones.Contains(joint.bone))
                {
                    if (palette.Count == 0) bounds = new Bounds(start, Vector3.zero);
                    else bounds.Encapsulate(start);
                    indices[i] = palette.Count;
                    palette.Add(joint.bone);
                    matrices.Add(modelFromBone.inverse);
                }

                // An unused child can still be the endpoint of a deforming parent's
                // segment. Never bridge over an unused parent to a distant ancestor.
                int parent = joint.parent;
                if (parent < 0 || indices[parent] < 0) continue;
                var previous = local.MultiplyPoint3x4(rest[joints[parent].bone].GetColumn(3));
                if ((start - previous).sqrMagnitude < 1e-12f) continue;
                bounds.Encapsulate(start);
                lines.Add(new Segment(indices[parent], previous, start));
                hasChild[parent] = true;
            }
            // Use the same end markers and virtual tips as the joint tool.
            for (int i = 0; i < joints.Count; ++i)
            {
                if (hasChild[i] || indices[i] < 0) continue;
                var joint = joints[i];
                var bind = local * rest[joint.bone];
                Vector3 tip = bind.MultiplyPoint3x4(joint.localTail);
                lines.Add(new Segment(indices[i], bind.GetColumn(3), tip));
                bounds.Encapsulate(tip);
            }
            if (lines.Count == 0)
                throw new System.InvalidOperationException(RigText.Get("RIGLAB_NO_RIG"));
            bones = palette.ToArray();
            bindposes = matrices.ToArray();
            segments = lines.ToArray();

            // Joints arrive in hierarchy order, so nearby segments often share a limb.
            // Keep that order to preserve tie breaking at shared endpoints.
            blockBounds = new Bounds[(segments.Length + BlockSize - 1) / BlockSize];
            // Pad for rounding when reconstructing endpoints from the center and extents.
            float padding = 1e-5f * (bounds.center.magnitude + bounds.size.magnitude);
            for (int block = 0; block < blockBounds.Length; ++block)
            {
                int start = block * BlockSize;
                int end = Mathf.Min(start + BlockSize, segments.Length);
                var box = segments[start].Bounds;
                for (int i = start + 1; i < end; ++i) box.Encapsulate(segments[i].Bounds);
                box.Expand(padding);
                blockBounds[block] = box;
            }

            // Give points exactly on the skeleton a small, scale-independent blend radius.
            minimumRadiusSquared = Mathf.Max(1e-12f, bounds.size.sqrMagnitude * .005f * .005f);
        }

        struct Candidate { public int index; public float distance; }
        readonly Candidate[] nearest = new Candidate[4];

        internal BoneWeight Sample(Vector3 point, float falloff)
        {
            int count = 0;
            for (int block = 0; block < blockBounds.Length; ++block)
            {
                // A block farther away than the fourth candidate cannot contribute.
                if (count == 4 && blockBounds[block].SqrDistance(point) > nearest[3].distance) continue;
                int start = block * BlockSize;
                int end = Mathf.Min(start + BlockSize, segments.Length);
                for (int j = start; j < end; ++j)
                {
                    var segment = segments[j];
                    float distance = segment.DistanceSquared(point);
                    if (count == 4 && distance >= nearest[3].distance) continue;

                    // Several segments can start at one bone. Keep only its closest segment.
                    int slot = 0;
                    while (slot < count && nearest[slot].index != segment.bone) ++slot;
                    if (slot < count && distance >= nearest[slot].distance) continue;
                    if (slot == count && count < 4) ++count;
                    if (slot == 4) slot = 3;
                    while (slot > 0 && nearest[slot - 1].distance > distance)
                    {
                        nearest[slot] = nearest[slot - 1];
                        --slot;
                    }
                    nearest[slot] = new Candidate { index = segment.bone, distance = distance };
                }
            }

            float best = nearest[0].distance;
            float radius = Mathf.Max(best, minimumRadiusSquared) * (.125f + 8f * falloff * falloff);
            Vector4 weights = default;
            float sum = 0;
            for (int i = 0; i < 4; ++i)
            {
                if (i >= count) { nearest[i] = default; continue; }
                float t = Mathf.Clamp01(1 - (nearest[i].distance - best) / radius);
                weights[i] = t * t;
                sum += t * t;
            }
            return new BoneWeight
            {
                boneIndex0 = nearest[0].index, weight0 = weights[0] / sum,
                boneIndex1 = nearest[1].index, weight1 = weights[1] / sum,
                boneIndex2 = nearest[2].index, weight2 = weights[2] / sum,
                boneIndex3 = nearest[3].index, weight3 = weights[3] / sum
            };
        }
    }
}
