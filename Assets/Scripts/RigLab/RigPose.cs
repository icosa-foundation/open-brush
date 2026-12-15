// SPDX-License-Identifier: Apache-2.0
#if UNITY_STANDALONE_WIN
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using Newtonsoft.Json;

namespace TiltBrush
{
    public sealed partial class RigLab
    {
        [Serializable]
        class Pose
        {
            public string[] bones;
            public bool[] dynamics;
            public float[] angles, wind;
            public bool simulate, collide;
            public Pose()
            {
            }
            public Pose(RigModel model)
            {
                var a = model.joints;
                bones = a.Select(j => j.bone.name).ToArray();
                dynamics = new bool[a.Count];
                angles = new float[3 * a.Count];
                wind = new float[5];
                UpdateSettings(model);
            }
            public void UpdateSettings(RigModel model)
            {
                for (int i = 0; i < dynamics.Length; i++)
                {
                    var j = model.joints[i];
                    dynamics[i] = j.dynamic;
                    for (int k = 0; k < 3; k++)
                        angles[3 * i + k] = j.offset[k];
                }
                wind[0] = model.Direction.x;
                wind[1] = model.Direction.y;
                wind[2] = model.Direction.z;
                wind[3] = model.Wind;
                wind[4] = model.Stiffness;
                simulate = model.WindOn;
                collide = model.Collision;
            }
            public bool SameSettings(RigModel r)
            {
                if (simulate != r.WindOn || collide != r.Collision || wind[3] != r.Wind || wind[4] != r.Stiffness ||
                    !new Vector3(wind[0], wind[1], wind[2]).Equals(r.Direction))
                    return false;
                for (int i = 0; i < dynamics.Length; i++)
                {
                    var j = r.joints[i];
                    if (j.dynamic != dynamics[i] || j.offset.x != angles[i * 3] ||
                       j.offset.y != angles[i * 3 + 1] || j.offset.z != angles[i * 3 + 2])
                        return false;
                }
                return true;
            }
            public void Validate(RigModel r)
            {
                if (bones == null || angles == null || dynamics == null || wind == null ||
                   !bones.SequenceEqual(r.joints.Select(j => j.bone.name)) || angles.Length != bones.Length * 3 ||
                   dynamics.Length != bones.Length || wind.Length != 5 ||
                   angles.Concat(wind).Any(v => float.IsNaN(v) || float.IsInfinity(v) || Mathf.Abs(v) > 360))
                    throw new InvalidDataException(RigText.Pick("Pose does not match this skeleton", "骨架或姿态数据不匹配"));
            }
            public void Apply(RigModel r)
            {
                Validate(r);
                if (r.Playing)
                    r.Pause();
                for (int i = 0; i < bones.Length; i++)
                {
                    r.joints[i].dynamic = dynamics[i];
                    r.joints[i].offset = new Vector3(angles[i * 3], angles[i * 3 + 1], angles[i * 3 + 2]);
                }
                r.WindOn = simulate;
                r.Collision = collide;
                r.Direction = new Vector3(wind[0], wind[1], wind[2]).normalized;
                r.Wind = Mathf.Clamp01(wind[3]);
                r.Stiffness = Mathf.Clamp01(wind[4]);
                r.ResetMotion();
            }
        }
        readonly List<Pose> undo = new List<Pose>(), redo = new List<Pose>();
        void Remember()
        {
            if (rig.Playing)
                rig.Pause();
            undo.Add(new Pose(rig));
            if (undo.Count > 64)
                undo.RemoveAt(0);
            redo.Clear();
        }
        void Restore(bool forward)
        {
            var stack = forward ? redo : undo;
            if (stack.Count == 0)
                return;
            (forward ? undo : redo).Add(new Pose(rig));
            stack[stack.Count - 1].Apply(rig);
            stack.RemoveAt(stack.Count - 1);
            RefreshList();
        }
        void Preset(bool save)
        {
            try
            {
                var dir = Path.Combine(App.UserPath(), "Rig Poses");
                Directory.CreateDirectory(dir);
                var name = Path.GetFileNameWithoutExtension(rig.file);
                string path = Path.Combine(dir, name + ".pose.json");
                if (save)
                {
                    File.WriteAllText(path, JsonConvert.SerializeObject(new Pose(rig), Formatting.Indented));
                    Notice(RigText.Pick("Saved to Rig Poses / ", "已保存到  Rig Poses / ") + Path.GetFileName(path));
                }
                else
                {
                    if (!File.Exists(path))
                    {
                        Notice(RigText.Pick("No pose saved for this model", "这个模型还没有保存过姿态"));
                        return;
                    }
                    var p = JsonConvert.DeserializeObject<Pose>(File.ReadAllText(path));
                    Remember();
                    p.Apply(rig);
                    RefreshList();
                    Notice(RigText.Pick("Loaded pose and wind", "已读取姿态和风场"));
                }
            }
            catch (Exception e) { Notice(RigText.Pick("Pose file · ", "姿态文件 · ") + e.Message); }
        }
    }
}
#endif
