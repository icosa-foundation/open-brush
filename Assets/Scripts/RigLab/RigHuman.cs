// SPDX-License-Identifier: Apache-2.0
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Newtonsoft.Json.Linq;
using System.Text.RegularExpressions;
namespace TiltBrush
{

    // Canonical rotation deltas are right-handed, +X anatomical left, +Y up.
    // Compose them in the reference body frame, never copy raw local Euler angles.
    internal static class Anatomy
    {
        internal const int Count = 52;
        internal static readonly string[] digits = { "thumb", "index", "middle", "ring", "little" };
        internal static int Side(int i) => i < 6 ? -1 : (i - 6) % 23;
        internal static int Mirror(int i) => i < 6 ? i : i < 29 ? i + 23 : i - 23;
        internal static Quaternion Reflect(Quaternion q) => new Quaternion(q.x, -q.y, -q.z, q.w);
        internal static Quaternion FlipZ(Quaternion q) => new Quaternion(-q.x, -q.y, q.z, q.w);
        internal static int Parent(int i)
        {
            if (i < 6) return i - 1;
            int k = Side(i);
            if (k == 0) return 3;
            if (k == 4) return 0;
            if (k >= 8 && (k - 8) % 3 == 0) return i - k + 3;
            return i - 1;
        }
        internal static bool Includes(int i, int part)
        {
            int k = Side(i);
            bool leg = i == 0 || k >= 4 && k <= 7;
            return part == 0 || (part == 1 && !leg) || (part == 2 && leg) ||
                (part == 3 && (k == 3 || k >= 8));
        }
        internal static int Slot(string name, bool mh = false, bool numbered = false)
        {
            if (string.IsNullOrEmpty(name) || name.StartsWith("__")) return -1;
            var n = name.Split('[')[0].Split(':').Last().ToLowerInvariant().Replace("mixamorig", "").Replace("j_bip_", "").Replace("bip001", "").Replace("bip01", "");
            n = Regex.Replace(n, @"^c_", "").Replace(" ", "");
            if (n == "hips" || n == "pelvis" || n == "hip" || n == "root_m" || n == "root") return 0;
            if (mh)
            {
                if (n == "spine05") return 1;
                if (n == "spine03") return 2;
                if (n == "spine01") return 3;
                if (n == "neck01" || n == "neck03") return 4;
                if (n == "neck02") return -1;
            }
            if (n == "spine" || n == "spine_01" || n == "spine1_m" || numbered && n == "spine1") return 1;
            if (n == "spine1" || n == "spine_02" || n == "chest" || numbered && n == "spine2") return 2;
            if (n == "upperchest" || n == "spine2" || n == "spine_03" || n == "chest_m") return 3;
            if (n == "neck" || n == "neck_m" || n == "neck_01" || n == "neck1") return 4;
            if (n == "head" || n == "head_m") return 5;
            int side;
            if (n.StartsWith("left") || n.StartsWith("right"))
            {
                side = n[0] == 'l' ? 6 : 29; n = n.Substring(side == 6 ? 4 : 5);
            }
            else if (n.StartsWith("l_") || n.StartsWith("r_"))
            {
                side = n[0] == 'l' ? 6 : 29; n = n.Substring(2);
            }
            else if (n.EndsWith(".l") || n.EndsWith("_l") || n.EndsWith(".r") || n.EndsWith("_r"))
            {
                side = n.EndsWith("l") ? 6 : 29; n = n.Substring(0, n.Length - 2);
            }
            else if (n.Length > 1 && (n[0] == 'l' || n[0] == 'r'))
            {
                side = n[0] == 'l' ? 6 : 29; n = n.Substring(1);
            }
            else return -1;
            n = n.Replace("_", "").Replace("-", "");
            switch (n)
            {
                case "clavicle": case "shoulder": case "collar": case "scapula": return side;
                case "upperarm": case "upperarm01": case "arm": case "shldr": return side + 1;
                case "lowerarm": case "lowerarm01": case "forearm": case "elbow": return side + 2;
                case "hand": case "wrist": return side + 3;
                case "upperleg": case "upperleg01": case "upleg": case "thigh": case "hip": return side + 4;
                case "lowerleg": case "lowerleg01": case "leg": case "shin": case "calf": case "knee": return side + 5;
                case "foot": case "ankle": return side + 6;
                case "ball": case "toebase": case "toes": case "toe": case "toe11": return side + 7;
            }
            if (mh && n.Length == 8 && n.StartsWith("finger") && n[6] >= '1' && n[6] <= '5' && n[7] >= '1' && n[7] <= '3')
                return side + 8 + (n[6] - '1') * 3 + n[7] - '1';
            n = n.Replace("hand", "").Replace("finger", "").Replace("pinky", "little");
            for (int k = 0; k < 5; k++) if (n.StartsWith(digits[k]))
            {
                var f = n.Substring(digits[k].Length).TrimStart('0');
                int j = f == "metacarpal" ? 1 : f == "proximal" ? (k == 0 ? 2 : 1) : f == "intermediate" ? 2 : f == "distal" ? 3 : f == "1" ? 1 : f == "2" ? 2 : f == "3" ? 3 : 0;
                if (j > 0) return side + 7 + k * 3 + j;
            }
            return -1;
        }
        internal static int[] Map(string[] names)
        {
            var ids = Enumerable.Repeat(-1, Count).ToArray();
            bool mh = names.Contains("spine05"), numbered = names.Contains("spine_01");
            bool longSpine = names.Any(s => s.Split('[')[0] == "Spine3") && names.Any(s => s.Split('[')[0] == "Chest");
            for (int j = 0; j < names.Length; j++)
            {
                int i = Slot(names[j], mh, numbered);
                if (longSpine)
                {
                    var label = names[j].Split('[')[0];
                    if (label == "Spine2") i = 2;
                    if (label == "Chest") i = 3;
                }
                if (i < 0) continue;
                if (ids[i] < 0 || i == 0 && names[j].ToLowerInvariant() != "root") ids[i] = j;
            }
            return ids;
        }
        internal static Quaternion Basis(int[] ids, Vector3[] p)
        {
            Vector3 Across(int l, int r) => ids[l] >= 0 && ids[r] >= 0 ? p[ids[l]] - p[ids[r]] : Vector3.zero;
            var left = Across(7, 30);
            if (left.sqrMagnitude < 1e-10f) left = Across(10, 33);
            var up = Across(5, 0);
            if (up.sqrMagnitude < 1e-10f) up = Across(4, 0);
            if (left.sqrMagnitude < 1e-10f || up.sqrMagnitude < 1e-10f) throw new InvalidDataException(RigText.Get("RIGLAB_HUMANOID_SKELETON_REQUIRED"));
            // Avoid a small head or pelvis offset tilting a standing character.
            var unit = up.normalized;
            foreach (var a in new[] { Vector3.up, Vector3.forward, Vector3.right, -Vector3.up, -Vector3.forward })
                if (Vector3.Dot(unit, a) > .96f) unit = a;
            return Quaternion.LookRotation(Vector3.Cross(left, unit), unit);
        }
        internal static Quaternion[] Calibrate(int[] ids, Vector3[] pos, Quaternion basis)
        {
            var result = Enumerable.Repeat(Quaternion.identity, Count).ToArray();
            for (int i = 6; i < Count; i++)
            {
                int k = Side(i);
                if (k == 3 || k >= 8) { result[i] = result[i - k + 2]; continue; }
                if (k == 0 || k >= 6 || ids[i] < 0 || ids[i + 1] < 0) continue;
                var axis = k >= 4 ? Vector3.down : i < 29 ? Vector3.right : Vector3.left;
                var v = Quaternion.Inverse(basis) * (pos[ids[i + 1]] - pos[ids[i]]);
                if (v.sqrMagnitude > 1e-10f) result[i] = Quaternion.FromToRotation(axis, v);
            }
            return result;
        }
    }
    internal sealed class MotionData
    {
        internal Quaternion[][] frames;
        internal bool[] mapped;
        internal float dt;
        internal Vector3[] travel;
        public float Length => dt * (frames.Length - 1);
        public MotionData(int size, float seconds, bool[] mask)
        {
            dt = seconds; mapped = mask; frames = new Quaternion[size][]; travel = new Vector3[size];
        }
    }
    internal sealed partial class RigModel
    {
        internal HumanRig human;
        internal Dictionary<int, string> humanNames = new Dictionary<int, string>();
        internal bool framePinned;
        internal void ReadHumanNames(JObject doc)
        {
            var names = new Dictionary<int, string>();
            var old = doc["extensions"]?["VRM"]?["humanoid"]?["humanBones"] as JArray;
            if (old != null) foreach (var x in old)
            {
                string key = (string)x["bone"];
                if (key == null) continue;
                if (key.Contains("Thumb")) key = key.Replace("Proximal", "Metacarpal").Replace("Intermediate", "Proximal");
                names[(int)x["node"]] = key;
            }
            var modern = doc["extensions"]?["VRMC_vrm"]?["humanoid"]?["humanBones"] as JObject;
            if (modern != null) foreach (var kv in modern) names[(int)kv.Value["node"]] = kv.Key;
            for (int i = 0; i < joints.Count; i++)
            {
                var m = Regex.Match(joints[i].bone.name, @"\[ob:(\d+)\]$");
                var key = m.Success && int.TryParse(m.Groups[1].Value, out int node) ? node : -1;
                var clean = joints[i].label.Trim();
                if (names.TryGetValue(key, out var label) && (string)doc["nodes"][key]["name"] == clean) humanNames[i] = label;
                else foreach (var pair in names)
                {
                    if ((string)doc["nodes"][pair.Key]["name"] == clean) { humanNames[i] = pair.Value; break; }
                }
            }
        }
    }
    internal sealed class HumanRig
    {
        readonly RigModel r;
        internal readonly int[] ids;
        readonly Quaternion basis;
        readonly Quaternion[] bind, adjust;
        readonly Vector3 hips;
        readonly float floor, height;
        readonly Quaternion[] applied = new Quaternion[Anatomy.Count];
        public bool Valid => bind != null;
        Transform At(int i) => r.joints[ids[i]].bone;
        Transform Root => r.widget.transform;
        public HumanRig(RigModel model)
        {
            r = model;
            ids = Anatomy.Map(r.joints.Select((j, i) => r.humanNames.TryGetValue(i, out var s) ? s : j.label.Trim()).ToArray());
            if (ids[0] < 0 || ids[7] < 0 || ids[30] < 0 || ids[10] < 0 || ids[33] < 0 || (ids[4] < 0 && ids[5] < 0)) return;
            var p = r.joints.Select(j => Root.InverseTransformPoint(j.bone.position)).ToArray();
            basis = Anatomy.Basis(ids, p);
            adjust = Anatomy.Calibrate(ids, p, basis);
            bind = ids.Select(k => k < 0 ? Quaternion.identity : Quaternion.Inverse(Root.rotation * basis) * r.joints[k].bone.rotation).ToArray();
            hips = At(0).localPosition;
            floor = Ground();
            height = Mathf.Max(.00001f, Y(0) - floor);
        }
        float Y(int i) => (Quaternion.Inverse(basis) * Root.InverseTransformPoint(At(i).position)).y;
        float Ground()
        {
            float v = Y(0);
            foreach (int i in new[] { 12, 13, 35, 36 }) if (ids[i] >= 0) v = Mathf.Min(v, Y(i));
            return v;
        }
        // Arm and leg slots are consecutive within each side: upper, lower, endpoint.
        internal bool TryGetLimb(int endpoint, out RigModel.Joint upper, out RigModel.Joint lower,
            out Vector3 bendHint)
        {
            upper = lower = null;
            bendHint = Vector3.zero;
            int slot = Array.IndexOf(ids, endpoint);
            int side = Anatomy.Side(slot);
            if (side != 3 && side != 6) return false; // wrist or ankle
            if (ids[slot - 2] < 0 || ids[slot - 1] < 0) return false;

            upper = r.joints[ids[slot - 2]];
            lower = r.joints[ids[slot - 1]];
            var tip = At(slot);
            if (!upper.bone || !lower.bone || !tip ||
                !lower.bone.IsChildOf(upper.bone) || !tip.IsChildOf(lower.bone)) return false;

            // A straight limb has no bend plane. Use the torso frame for elbows and
            // the pelvis frame for knees. The calibrated basis has +X toward the left.
            bool arm = side == 3;
            int body = arm && ids[3] >= 0 ? 3 : 0;
            var frame = Valid ? At(body).rotation * Quaternion.Inverse(bind[body]) : Root.rotation;
            bendHint = frame * (arm ? Vector3.down + Vector3.forward : Vector3.back);
            return true;
        }

        internal void ResetPosition() { if (Valid) At(0).localPosition = hips; }
        Quaternion Current(int i, Quaternion inv) => inv * At(i).rotation * Quaternion.Inverse(bind[i]) * adjust[i];
        internal MotionData Capture()
        {
            var x = new MotionData(1, 0, ids.Select(k => k >= 0).ToArray());
            var inv = Quaternion.Inverse(Root.rotation * basis);
            var q = x.frames[0] = new Quaternion[ids.Length];
            for (int i = 0; i < q.Length; i++) q[i] = ids[i] < 0 ? (i == 0 ? Quaternion.identity : q[Anatomy.Parent(i)]) : Anatomy.FlipZ(Current(i, inv));
            var delta = Quaternion.Inverse(Root.rotation * basis) * (At(0).position - At(0).parent.TransformPoint(hips));
            x.travel[0] = new Vector3(delta.x, delta.y, -delta.z) / (height * Mathf.Abs(Root.lossyScale.x));
            return x;
        }
        internal void Apply(MotionData clip, float seconds, int part, bool mirror, bool ground)
        {
            float t = clip.dt > 0 ? Mathf.Clamp(seconds / clip.dt, 0, clip.frames.Length - 1) : 0;
            int a = (int)t, b = Math.Min(a + 1, clip.frames.Length - 1);
            Quaternion Sample(int i)
            {
                int k = mirror ? Anatomy.Mirror(i) : i;
                var q = Quaternion.Slerp(clip.frames[a][k], clip.frames[b][k], t - a);
                return Anatomy.FlipZ(mirror ? Anatomy.Reflect(q) : q);
            }
            var frame = Root.rotation * basis;
            var inv = Quaternion.Inverse(frame);
            bool lower = part == 0 || part == 2;
            if (lower && clip.mapped[0]) ResetPosition();
            for (int i = 0; i < ids.Length; i++)
            {
                int parent = Anatomy.Parent(i);
                var before = parent < 0 ? Quaternion.identity : applied[parent];
                if (ids[i] < 0) { applied[i] = before; continue; }
                if (!Anatomy.Includes(i, part) || !clip.mapped[mirror ? Anatomy.Mirror(i) : i])
                {
                    applied[i] = Current(i, inv); continue;
                }
                // For partial poses rebase the selected subtree on the untouched parent.
                int anchor = parent;
                while (anchor >= 0 && (ids[anchor] < 0 || (Anatomy.Includes(anchor, part) && clip.mapped[mirror ? Anatomy.Mirror(anchor) : anchor]))) anchor = Anatomy.Parent(anchor);
                var desired = Sample(i);
                if (anchor >= 0) desired = applied[anchor] * Quaternion.Inverse(Sample(anchor)) * desired;
                applied[i] = desired;
                var j = r.joints[ids[i]];
                var local = Quaternion.Inverse(j.ParentFrame) * frame * desired * Quaternion.Inverse(adjust[i]) * bind[i];
                var e = (Quaternion.Inverse(j.rest) * local).eulerAngles;
                j.offset = new Vector3(Mathf.DeltaAngle(0, e.x), Mathf.DeltaAngle(0, e.y), Mathf.DeltaAngle(0, e.z));
                j.ApplyPose();
            }
            if (lower && clip.mapped[0])
            {
                var v = Vector3.Lerp(clip.travel[a], clip.travel[b], t - a);
                v.x *= mirror ? -1 : 1; v.z = -v.z;
                v *= height;
                if (ground) v.y = floor - Ground();
                At(0).position += Root.TransformVector(basis * v);
            }
        }
    }

}
