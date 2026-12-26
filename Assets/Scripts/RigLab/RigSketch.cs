// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TiltBrush
{
    public sealed partial class RigLab
    {
        // This record is stored inside metadata.json. No filename, global pose preset,
        // transform comparison or load-order heuristic is used to identify an instance.
        sealed class SketchPose : Pose
        {
            public int version;
            public bool pinned;
            // Legacy sketches kept transport here. New sketches use ModelPlaybackState.
            [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public string clipId;
            [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public float seconds;
            [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public bool once;
            public int region;
            public bool mirrored, freeHeight;
            public int[] parents;
            public float[] positions, bind, rotations, motion;
            public SketchPose()
            {
            }
            static void Write(float[] data, int i, Vector3 v)
            {
                data[i] = v.x;
                data[i + 1] = v.y;
                data[i + 2] = v.z;
            }
            static void Write(float[] data, int i, Quaternion q)
            {
                data[i] = q.x;
                data[i + 1] = q.y;
                data[i + 2] = q.z;
                data[i + 3] = q.w;
            }
            static Vector3 Vec(float[] data, int i) => new Vector3(data[i], data[i + 1], data[i + 2]);
            static Quaternion Rot(float[] data, int i) => new Quaternion(data[i], data[i + 1], data[i + 2], data[i + 3]);
            public SketchPose(RigModel r) : base(r)
            {
                version = 2;
                local = null;
                pinned = r.Running || r.framePinned;
                region=r.part;
                mirrored=r.mirror;
                freeHeight=!r.ground;
                int n = r.joints.Count;
                parents = new int[n];
                positions = new float[3 * n];
                bind = new float[4 * n];
                rotations = new float[4 * n];
                if (simulate && !r.EmbeddedActive && r.joints.Any(j => j.primed && j.dynamic))
                    motion = new float[7 * n];
                for (int i = 0; i < n; i++)
                {
                    var j = r.joints[i];
                    parents[i] = j.parent;
                    // Skirt roots use their independent hip frame, not the thigh's frame.
                    var q = r.EmbeddedActive || (simulate && j.dynamic && j.primed && !j.held)
                        ? (j.mount ? Quaternion.Inverse(j.mount.rotation) * j.bone.rotation : j.bone.localRotation)
                        : j.Pose;
                    var p = j.mount ? (r.EmbeddedActive ? j.mount.InverseTransformPoint(j.bone.position) : j.mountPosition) : j.bone.localPosition;
                    Write(positions, 3 * i, p);
                    Write(bind, 4 * i, j.rest);
                    Write(rotations, 4 * i, q);
                    if (pinned)
                    {
                        // Pin the current animation sample as an editable pose on reopen.
                        var e = (Quaternion.Inverse(j.rest) * q).eulerAngles;
                        for (int k = 0; k < 3; k++)
                            angles[3 * i + k] = Mathf.DeltaAngle(0, e[k]);
                    }
                    if (motion != null && j.dynamic && j.primed && !j.held)
                    {
                        motion[7 * i] = 1;
                        Write(motion, 7 * i + 1, j.tip);
                        Write(motion, 7 * i + 4, j.previous);
                    }
                }
            }
            static void CheckArray(float[] a, int length)
            {
                if (a == null || a.Length != length || a.Any(x => float.IsNaN(x) || Mathf.Abs(x) > 1e7f))
                    throw new InvalidDataException(RigText.Get("RIGLAB_INVALID_JOINT_COORDINATES"));
            }
            public void RestoreOn(RigModel r)
            {
                Validate(r);
                int n = r.joints.Count;
                CheckArray(positions, 3 * n);
                CheckArray(bind, 4 * n);
                CheckArray(rotations, 4 * n);
                if (motion != null)
                    CheckArray(motion, 7 * n);
                // Older sketches also used hip-relative skirt roots when wind was off.
                bool MatchesParents(bool mounted) => parents.SequenceEqual(
                    Enumerable.Range(0, n).Select(i => r.PoseParent(i, mounted)));
                if ((version != 1 && version != 2) || parents == null || !(MatchesParents(simulate) || MatchesParents(true)))
                    throw new InvalidDataException(RigText.Get("RIGLAB_INCOMPATIBLE_HIERARCHY_OR_VERSION"));
                for (int i = 0; i < n; i++)
                {
                    var b = Rot(bind, 4 * i);
                    var q = Rot(rotations, 4 * i);
                    if (Mathf.Abs(Quaternion.Dot(b, b) - 1) > .001f || Mathf.Abs(Quaternion.Dot(q, q) - 1) > .001f)
                        throw new InvalidDataException(RigText.Get("RIGLAB_INVALID_JOINT_ROTATION"));
                }
                // Apply only after validating the entire record. Keep the FK rotation
                // separate from the simulated sample, so the wind is never baked twice.
                Apply(r);
                r.framePinned=pinned;
                r.part=Mathf.Clamp(region,0,3);
                r.mirror=mirrored;
                r.ground=!freeHeight;
                if (pinned && version == 1) r.WindOn = false;
                for (int i = 0; i < n; i++)
                {
                    var j = r.joints[i];
                    if(scales!=null)j.bone.localScale=Vec(scales,3*i);
                    var p = Vec(positions, 3 * i);
                    var q = Rot(rotations, 4 * i).normalized;
                    if (j.parent != parents[i])
                    {
                        // A pinned frame or legacy pose may need converting back to the imported parent.
                        var hip = r.joints[parents[i]].bone;
                        j.bone.SetPositionAndRotation(hip.TransformPoint(p), hip.rotation * q);
                        j.offset = (Quaternion.Inverse(j.rest) * j.bone.localRotation).eulerAngles;
                        j.primed = false;
                        continue;
                    }
                    j.rest = Rot(bind, 4 * i).normalized;
                    if (j.mount)
                    {
                        j.mountPosition = p;
                        j.bone.SetPositionAndRotation(j.mount.TransformPoint(p), j.mount.rotation * q);
                    }
                    else
                        j.bone.SetLocalPositionAndRotation(p, q);
                    j.primed = motion != null && motion[7 * i] == 1 && j.dynamic && simulate;
                    if (j.primed)
                    {
                        j.tip = Vec(motion, 7 * i + 1);
                        j.previous = Vec(motion, 7 * i + 4);
                    }
                }
            }
        }

        // Widget creation is asynchronous. Each record owns its own RawTransforms
        // array, which the two stock model loaders pass through without copying.
        static readonly ConditionalWeakTable<TrTransform[], JToken[]> byTransforms =
            new ConditionalWeakTable<TrTransform[], JToken[]>();
        readonly Dictionary<ModelWidget, JToken> pendingPoses = new Dictionary<ModelWidget, JToken>();
        readonly List<ModelWidget> readyPoses = new List<ModelWidget>();
        public static JToken[] CaptureSketchPoses(MetadataUtils.WidgetMetadata[] ordered, GroupIdMapping groups)
        {
            if (!Instance)
                return null;
            JToken[] poses = null;
            for (int i = 0; i < ordered.Length; i++)
            {
                var widget = ordered[i].modelWidget;
                if (!widget)
                    continue;
                var token = Instance.CapturePose(widget);
                var skin = Instance.rigs.Find(r => r.widget == widget)?.strokeSkin;
                if (skin != null && skin.HasState)
                {
                    token ??= new JObject { ["version"] = 2 };
                    token["skin"] = skin.Save(groups);
                }
                if (token == null)
                    continue;
                if (poses == null)
                    poses = new JToken[ordered.Length];
                poses[i] = token;
            }
            return poses;
        }
        JToken CapturePose(ModelWidget widget)
        {
            if (pendingPoses.TryGetValue(widget, out var pending))
                return pending;
            var model = rigs.Find(x => x.widget == widget && x.joints.Count > 0 && x.joints[0].bone);
            if (model == null || model.joints.Any(j => !j.bone))
                return null;
            if (!model.Playback.HasRigSource)
            {
                // A region preference alone must not take ownership of an animated skeleton.
                return model.part == 0 ? null : new JObject { ["version"] = 2, ["region"] = model.part };
            }
            return JObject.FromObject(new SketchPose(model));
        }

        public static void CopySketchPose(ModelWidget source, ModelWidget clone)
        {
            if (!Instance)
                return;
            if (Instance.pendingPoses.ContainsKey(source))
                Instance.TryRestorePose(source);
            var token = Instance.CapturePose(source);
            if (token != null)
            {
                var copy = (JObject)token.DeepClone();
                // Serialized IDs belong to the original. Copy the geometry separately.
                copy.Remove("skin");
                Instance.pendingPoses[clone] = copy;
                Instance.TryRestorePose(clone);
            }

            // A character can have bound paint without any pose edits.
            var skin = Instance.rigs.Find(r => r.widget == source)?.strokeSkin;
            if (skin == null || !skin.HasState) return;
            skin.RestoreWhenReady();
            var target = Instance.GetOrCreateRig(clone);
            if (target != null) skin.CopyTo(target.StrokeSkin);
        }

        public static void StageSketchPoses(TrTransform[] transforms, JToken[] poses)
        {
            if (transforms == null || poses == null || poses.Length != transforms.Length)
                return;
            byTransforms.Remove(transforms);
            byTransforms.Add(transforms, poses);
        }
        public static void RestoreSketchPose(ModelWidget widget, TrTransform[] transforms, int index)
        {
            if (!widget || !Instance || transforms == null || !byTransforms.TryGetValue(transforms, out var poses) ||
               index < 0 || index >= poses.Length || !(poses[index] is JObject token))
                return;
            Instance.pendingPoses[widget] = token;
            Instance.TryRestorePose(widget);
        }
        internal bool HasPendingPose(ModelWidget widget) => widget && pendingPoses.ContainsKey(widget);

        void RestorePending()
        {
            if (pendingPoses.Count == 0)
                return;
            readyPoses.AddRange(pendingPoses.Keys);
            foreach (var w in readyPoses)
                TryRestorePose(w);
            readyPoses.Clear();
        }
        void TryRestorePose(ModelWidget w)
        {
            if (!w)
            {
                pendingPoses.Remove(w);
                return;
            }
            if (!w.gameObject.activeInHierarchy || w.Model == null || !w.Model.m_Valid ||
               Mathf.Abs(w.transform.lossyScale.x) < 1e-7f)
                return;
            var token = pendingPoses[w];
            pendingPoses.Remove(w);
            try
            {
                var data = token.ToObject<SketchPose>();
                var r = rigs.Find(a => a.widget == w && a.Live) ?? new RigModel(w);
                if (!r.Live)
                    throw new InvalidDataException(RigText.Get("RIGLAB_MISSING_SKELETON"));
                if (data.version == 2 && data.parents == null)
                    r.part = Mathf.Clamp(data.region, 0, 3);
                else
                {
                    data.RestoreOn(r);
                    r.Playback.RestoreSketchTransport(data.clipId,
                        data.seconds >= 0 && data.seconds < 100000 ? data.seconds : 0, !data.once);
                }
                if (token["skin"] is JObject skin)
                    r.StrokeSkin.Restore(skin);
                if (!rigs.Contains(r))
                    rigs.Add(r);
                if (rig == r)
                    TrackPose();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[RigLab] Skipped incompatible sketch pose: " + e.Message);
            }
        }

        // Only user edits should schedule an autosave. Spring motion and loading
        // an existing sketch must never make it dirty on every frame.
        Pose tracked;
        Component editingControl;

        void TrackPose()
        {
            tracked = rig != null && rig.Live ? new Pose(rig) : null;
            BoneSettingsChanged?.Invoke();
            UpdateCardSelection();
        }

        internal void BeginControlEdit(Component control)
        {
            if (editingControl == control) return;
            CheckPoseEdits();
            editingControl = control;
        }

        internal void EndControlEdit(Component control)
        {
            if (editingControl != control) return;
            editingControl = null;
            CheckPoseEdits();
        }

        internal void PlaybackChanged(RigModel model)
        {
            if (model != rig) return;
            TrackPose();
        }

        internal void SyncPlaybackFrame(RigModel model)
        {
            if (model == rig && !editingControl && drag == Drag.None && !heldBone)
                tracked?.UpdateSettings(model, advancing: true);
        }

        void CheckPoseEdits(bool finish = false)
        {
            if (!finish && (heldBone || drag != Drag.None || editingControl)) return;
            if (tracked == null || rig == null || !rig.Live || tracked.SameSettings(rig)) return;
            var before = tracked;
            TrackPose();
            // The next frame of playback can mutate the tracking snapshot.
            SketchMemoryScript.m_Instance.RecordCommand(new PoseCommand(this, rig, before, new Pose(rig)));
        }
    }
}
