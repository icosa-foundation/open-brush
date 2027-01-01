// SPDX-License-Identifier: Apache-2.0
using System;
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
            [JsonIgnore] internal ModelPlaybackState playback;
            [JsonIgnore] internal bool flipped, aligned, frozen, hasTimeline;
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
                local = new float[a.Count * 3];
                scales = new float[a.Count * 3];
                UpdateSettings(model);
            }
            public void UpdateSettings(RigModel model, bool advancing = false)
            {
                hasTimeline = true;
                if (advancing && playback != null)
                {
                    playback.Time = model.Playback.Time;
                    playback.Paused = !model.Running;
                    // Embedded clips restore by sampling, so they need no per-frame joint copy.
                    if (!model.Playback.HasRigSource) return;
                }
                else playback = model.Playback.GetSaveState();
                source = model.libraryMotion;
                flipped = model.mirror;
                aligned = model.ground;
                selection = model.part;
                frozen = model.framePinned;
                for (int i = 0; i < dynamics.Length; i++)
                {
                    var j = model.joints[i];
                    dynamics[i] = j.dynamic;
                    var scale = j.bone.localScale;
                    for (int k = 0; k < 3; k++)
                    {
                        angles[3 * i + k] = j.offset[k];
                        scales[3 * i + k] = scale[k];
                        local[3 * i + k] = (j.mount ? j.mountPosition : j.bone.localPosition)[k];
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
                // Ignore a clip reaching its end between the last two LateUpdate calls.
                bool finished = playback != null && !playback.Paused && r.Playback.StoppedNaturally;
                if (source != r.libraryMotion || selection != r.part || flipped != r.mirror ||
                    aligned != r.ground || playback?.RigMotion != r.motionId ||
                    (playback?.Loop ?? false) != r.loop ||
                    (playback?.PoseOverride ?? false) != r.Playback.PoseOverride ||
                    (!finished && playback != null && playback.Paused == r.Running))
                    return false;
                if (simulate != r.WindOn || collide != r.Collision || wind[3] != r.Wind || wind[4] != r.Stiffness ||
                    !new Vector3(wind[0], wind[1], wind[2]).Equals(r.Direction))
                    return false;
                if (finished || r.Running) return true;
                if (playback != null && playback.Time != r.Playback.Time) return false;
                if (!r.Playback.HasRigSource) return true;
                if (frozen != r.framePinned) return false;
                for (int i = 0; i < dynamics.Length; i++)
                {
                    var j = r.joints[i];
                    var p = j.mount ? j.mountPosition : j.bone.localPosition;
                    if (local != null && (p.x != local[3 * i] || p.y != local[3 * i + 1] || p.z != local[3 * i + 2])) return false;
                    if (scales != null && !j.bone.localScale.Equals(new Vector3(scales[3 * i], scales[3 * i + 1], scales[3 * i + 2])))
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
                   dynamics.Length != bones.Length || wind.Length != 5 || (local != null && (local.Length != bones.Length * 3 || local.Any(x => float.IsNaN(x) || Math.Abs(x) > 100000))) ||
                   (scales != null && (scales.Length != bones.Length * 3 || scales.Any(x => float.IsNaN(x) || Mathf.Abs(x) > 1e7f))) ||
                   angles.Concat(wind).Any(v => float.IsNaN(v) || float.IsInfinity(v) || Mathf.Abs(v) > 360))
                    throw new InvalidDataException(RigText.Get("RIGLAB_POSE_DOES_NOT_MATCH_THIS_SKELETON"));
            }
            public void Apply(RigModel r)
            {
                Validate(r);
                if (hasTimeline) r.Playback.HoldPose();
                r.WindOn = simulate;
                for (int i = 0; i < bones.Length; i++)
                {
                    if (local != null) { var p = new Vector3(local[i * 3], local[i * 3 + 1], local[i * 3 + 2]); if (r.joints[i].mount) r.joints[i].mountPosition = p; else r.joints[i].bone.localPosition = p; }
                    if (scales != null)
                        r.joints[i].bone.localScale = new Vector3(scales[3 * i], scales[3 * i + 1], scales[3 * i + 2]);
                    r.joints[i].dynamic = dynamics[i];
                    r.joints[i].offset = new Vector3(angles[i * 3], angles[i * 3 + 1], angles[i * 3 + 2]);
                }
                r.framePinned = frozen;
                if (hasTimeline)
                {
                    r.mirror = flipped;
                    r.ground = aligned;
                    r.part = selection;
                }
                r.Collision = collide;
                r.Direction = new Vector3(wind[0], wind[1], wind[2]).normalized;
                r.Wind = Mathf.Clamp01(wind[3]);
                r.Stiffness = Mathf.Clamp01(wind[4]);
                r.ResetMotion();
                if (hasTimeline) r.Playback.RestorePosePlayback(playback, source);
            }
        }
        sealed class PoseCommand : BaseCommand
        {
            readonly RigLab lab;
            readonly RigModel target;
            readonly Pose before, after;

            public PoseCommand(RigLab lab, RigModel target, Pose before, Pose after)
            {
                this.lab = lab;
                this.target = target;
                this.before = before;
                this.after = after;
            }

            public override bool NeedsSave => true;
            protected override void OnUndo() => Apply(before);
            protected override void OnRedo() => Apply(after);

            void Apply(Pose pose)
            {
                if (!lab || !target.Live) return;
                pose.Apply(target);
                if (lab.rig != target) return;
                lab.TrackPose();
                lab.RefreshList();
            }
        }

        void PauseForEdit()
        {
            rig.Playback.HoldPose();
        }

        void StepHistory(bool forward)
        {
            if (GestureActive || drag != Drag.None || editingControl) return;
            CheckPoseEdits();
            var memory = SketchMemoryScript.m_Instance;
            if (forward)
            {
                if (memory.CanRedo()) memory.StepForward();
            }
            else if (memory.CanUndo()) memory.StepBack();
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
                    Notice(RigText.Get("RIGLAB_SAVED_TO_MEDIA_LIBRARY_RIG_POSES") + Path.GetFileName(path));
                }
                else
                {
                    if (!File.Exists(path))
                    {
                        Notice(RigText.Get("RIGLAB_NO_POSE_SAVED_FOR_THIS_MODEL"));
                        return;
                    }
                    var p = JsonConvert.DeserializeObject<Pose>(File.ReadAllText(path));
                    PauseForEdit();
                    p.Apply(rig);
                    RefreshList();
                    Notice(RigText.Get("RIGLAB_LOADED_POSE_AND_WIND"));
                }
            }
            catch (Exception e) { Notice(RigText.Get("RIGLAB_POSE_FILE") + e.Message); }
        }
    }
}
