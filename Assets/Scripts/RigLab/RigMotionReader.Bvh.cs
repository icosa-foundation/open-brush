// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace TiltBrush
{
    internal static partial class RigMotionReader
    {
        internal static GameObject ImportBvh(string path)
        {
            if (new FileInfo(path).Length > 32 * 1024 * 1024) throw new InvalidDataException("32 MB max");
            var root = new GameObject(Path.GetFileNameWithoutExtension(path));
            try
            {
                Bvh(File.ReadAllText(path), root);
                return root;
            }
            catch
            {
                UnityEngine.Object.Destroy(root);
                throw;
            }
        }

        // The library retargets humanoid motion. Model imports keep the original joint
        // hierarchy and channels, including non-humanoid rigs, in a regular Unity clip.
        sealed class BvhSkeleton
        {
            readonly GameObject root;
            readonly string[] paths;
            readonly Vector3[][] positions;
            readonly Quaternion[][] rotations;
            readonly float interval;
            readonly int frames;

            // BVH has no unit metadata. Use centimetres and mirror X into Unity space.
            static Vector3 Position(Vector3 p) => new Vector3(-p.x, p.y, p.z) * (.01f * App.METERS_TO_UNITS);

            internal BvhSkeleton(GameObject root, List<string> names, List<int> parents,
                List<Vector3> offsets, List<string[]> channels, Dictionary<int, Vector3> tips,
                int frames, float interval)
            {
                if (frames < 1 || frames > 18000 || interval > 60 || frames * names.Count > 8000000)
                    throw new InvalidDataException("BVH size or timing");
                this.root = root;
                this.frames = frames;
                this.interval = interval;
                paths = new string[names.Count];
                positions = new Vector3[names.Count][];
                rotations = new Quaternion[names.Count][];
                var joints = new List<Transform>();
                for (int i = 0; i < names.Count; ++i)
                {
                    var joint = new GameObject(names[i].Replace('/', '_')).transform;
                    joint.SetParent(parents[i] < 0 ? root.transform : joints[parents[i]], false);
                    joint.localPosition = Position(offsets[i]);
                    joints.Add(joint);
                    if (channels[i].Any(c => c.EndsWith("position", StringComparison.OrdinalIgnoreCase)))
                        positions[i] = new Vector3[frames];
                    if (channels[i].Any(c => c.EndsWith("rotation", StringComparison.OrdinalIgnoreCase)))
                        rotations[i] = new Quaternion[frames];
                }
                foreach (var tip in tips)
                {
                    var end = new GameObject("End Site").transform;
                    end.SetParent(joints[tip.Key], false);
                    end.localPosition = Position(tip.Value);
                    joints.Add(end);
                }
                if (!StandaloneRig.Attach(root, joints)) throw new InvalidDataException("No usable BVH hierarchy");
                Model.GenerateUniqueNames(root.transform);
                for (int i = 0; i < paths.Length; i++)
                    paths[i] = parents[i] < 0 ? joints[i].name : $"{paths[parents[i]]}/{joints[i].name}";
            }

            internal void Sample(int index, int frame, Vector3 p, Quaternion q)
            {
                if (positions[index] != null) positions[index][frame] = Position(p);
                if (rotations[index] != null) rotations[index][frame] = new Quaternion(q.x, -q.y, -q.z, q.w);
            }

            internal void Finish()
            {
                var clip = new AnimationClip { name = root.name, legacy = true, frameRate = 1 / interval };
                root.AddComponent<AssimpModelResources>().Initialize(new[] { clip });
                var keys = new Keyframe[frames];
                for (int i = 0; i < paths.Length; i++)
                {
                    if (positions[i] != null) AddCurves(i, "localPosition", 3);
                    if (rotations[i] != null) AddCurves(i, "localRotation", 4);
                }
                clip.EnsureQuaternionContinuity();
                root.AddComponent<PlayGltfAnimationClip>().PlayAnimation(new[] { clip });

                void AddCurves(int index, string property, int dimensions)
                {
                    for (int axis = 0; axis < dimensions; axis++)
                    {
                        for (int frame = 0; frame < frames; frame++)
                        {
                            float value = dimensions == 3 ? positions[index][frame][axis] : rotations[index][frame][axis];
                            keys[frame] = new Keyframe(frame * interval, value);
                        }
                        clip.SetCurve(paths[index], typeof(Transform), $"{property}.{"xyzw"[axis]}", new AnimationCurve(keys));
                    }
                }
            }
        }
    }
}
