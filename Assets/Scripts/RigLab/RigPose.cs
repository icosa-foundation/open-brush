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
            public float[] local, scales;
            // Undo must also restore the source and time shown by the library.
            [JsonIgnore] internal MotionData source;
            [JsonIgnore] internal string sourceId;
            [JsonIgnore] internal float time;
            [JsonIgnore] internal bool flipped, aligned, frozen, looping, hasTimeline;
            [JsonIgnore] internal int selection;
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
                local = new float[a.Count*3];
                scales = new float[a.Count * 3];
                UpdateSettings(model);
            }
            public void UpdateSettings(RigModel model)
            {
                hasTimeline=true;
                source=model.libraryMotion;
                sourceId=model.motionId;
                time=model.cursor;
                flipped=model.mirror;
                aligned=model.ground;
                selection=model.part;
                frozen=model.framePinned;
                looping = model.loop;
                for (int i = 0; i < dynamics.Length; i++)
                {
                    var j = model.joints[i];
                    dynamics[i] = j.dynamic;
                    var scale = j.bone.localScale;
                    for (int k = 0; k < 3; k++)
                    {
                        angles[3 * i + k] = j.offset[k];
                        scales[3 * i + k] = scale[k];
                        local[3*i+k]=(j.mount?j.mountPosition:j.bone.localPosition)[k];
                    }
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
                if (sourceId != r.motionId || selection != r.part || flipped != r.mirror ||
                    aligned != r.ground || looping != r.loop)
                    return false;
                // Playback advances the cursor and samples the skeleton every frame.
                // Manual seeking pauses the clip, so compare its frame only when paused.
                if (r.Running)
                    return true;
                if (time != r.cursor || frozen != r.framePinned)
                    return false;
                if (simulate != r.WindOn || collide != r.Collision || wind[3] != r.Wind || wind[4] != r.Stiffness ||
                    !new Vector3(wind[0], wind[1], wind[2]).Equals(r.Direction))
                    return false;
                for (int i = 0; i < dynamics.Length; i++)
                {
                    var j = r.joints[i];
                    var p=j.mount?j.mountPosition:j.bone.localPosition;
                    if(local!=null && (p.x!=local[3*i]||p.y!=local[3*i+1]||p.z!=local[3*i+2]))return false;
                    if (scales != null && !j.bone.localScale.Equals(new Vector3(scales[3*i], scales[3*i+1], scales[3*i+2])))
                        return false;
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
                   dynamics.Length != bones.Length || wind.Length != 5 || (local!=null&&(local.Length!=bones.Length*3||local.Any(x=>float.IsNaN(x)||Math.Abs(x)>100000))) ||
                   (scales != null && (scales.Length != bones.Length * 3 || scales.Any(x => float.IsNaN(x) || Mathf.Abs(x) > 1e7f))) ||
                   angles.Concat(wind).Any(v => float.IsNaN(v) || float.IsInfinity(v) || Mathf.Abs(v) > 360))
                    throw new InvalidDataException(RigText.Pick("Pose does not match this skeleton", "骨架或姿态数据不匹配"));
            }
            public void Apply(RigModel r)
            {
                Validate(r);
                if (r.Running)
                    r.Pause();
                for (int i = 0; i < bones.Length; i++)
                {
                    if(local!=null){var p=new Vector3(local[i*3],local[i*3+1],local[i*3+2]);if(r.joints[i].mount)r.joints[i].mountPosition=p;else r.joints[i].bone.localPosition=p;}
                    if (scales != null)
                        r.joints[i].bone.localScale = new Vector3(scales[3*i], scales[3*i+1], scales[3*i+2]);
                    r.joints[i].dynamic = dynamics[i];
                    r.joints[i].offset = new Vector3(angles[i * 3], angles[i * 3 + 1], angles[i * 3 + 2]);
                }
                r.libraryMotion=source;
                r.motionId=sourceId;
                r.cursor=time;
                r.framePinned=frozen;
                if(hasTimeline){
                    r.mirror=flipped;
                    r.ground=aligned;
                    r.part=selection;
                    r.loop = looping;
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
            if (rig.Running)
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
            if(rig.Running)rig.Pause();
            (forward ? undo : redo).Add(new Pose(rig));
            revision++;
            stack[stack.Count - 1].Apply(rig);
            stack.RemoveAt(stack.Count - 1);
            RefreshList();
        }
        void Preset(bool save)
        {
            try
            {
                var dir = BookDir;
                Directory.CreateDirectory(dir);
                var name = Path.GetFileNameWithoutExtension(rig.file);
                string path = Path.Combine(dir, name + ".pose.json");
                if (save)
                {
                    File.WriteAllText(path, JsonConvert.SerializeObject(new Pose(rig), Formatting.Indented));
                    Notice(RigText.Pick("Saved to Media Library / Rig Poses / ", "已保存到 Media Library / Rig Poses / ") + Path.GetFileName(path));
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
