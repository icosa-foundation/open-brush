// SPDX-License-Identifier: Apache-2.0
// Local pose state belongs to a single widget, never the cached media prefab.
#if UNITY_STANDALONE_WIN
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TiltBrush
{
    internal sealed partial class RigModel
    {
        internal sealed class Joint
        {
            public Transform bone;
            public int parent, depth;
            public string label;
            public Quaternion rest;
            public Vector3 offset;
            public Quaternion Pose => rest * Quaternion.Euler(offset);
            public bool auto, dynamic, primed, held, skirt;
            public Transform mount;
            public Vector3 mountPosition, originalPosition;
            public Quaternion originalRotation;
            public Quaternion ParentFrame => (mount ? mount : bone.parent).rotation;
            public void ApplyPose()
            {
                if (mount)
                    bone.SetPositionAndRotation(mount.TransformPoint(mountPosition), mount.rotation * Pose);
                else
                    bone.localRotation = Pose;
            }
            public float radius, spring = 1, drag = .3f;
            public Vector3 previous, tip, localTail;
            public int chain = -1;
            public HashSet<int> groups;
        }
        sealed class Proxy
        {
            public Transform anchor, end;
            public Vector3 offset, tail;
            public float radius;
            public int group;
            public Vector3 a, b;
            public float r;
        }
        public readonly ModelWidget widget;
        public readonly List<Joint> joints = new List<Joint>();
        public readonly SkinnedMeshRenderer[] skins;
        readonly List<Proxy> body = new List<Proxy>();
        public readonly string file;
        public string DemoSource;
        public bool IsDemo => DemoSource != null;
        public readonly float extent;
        public int Selected;
        public Joint Current => joints[Selected];
        public bool WindOn = true, Collision = true, Playing;
        public float Wind = .55f, Stiffness = .55f;
        public Vector3 Direction = new Vector3(.95f, .16f, -.25f).normalized;
        public int Hits;
        public int ColliderCount => body.Count;
        public bool HasMetadata;
        readonly Animation[] clips;
        readonly Animator[] animators;
        public bool HasAnimation => clips.Length + animators.Length > 0;
        public bool Live => widget && widget.gameObject.activeInHierarchy && joints.Count > 0 && joints[0].bone;
        static readonly string[] DynamicWords = { "hair", "braid", "tail", "ponytail", "skirt", "ribbon", "scarf", "mantle", "cape", "tassel", "cloth", "sleeve", "spring", "jiggle", "sway", "耳飾", "髪", "发辫", "头发", "尾巴", "尻尾", "裙", "飘带", "マント", "スカート", "머리카락", "꼬리" };
        static bool IsChainName(string name)
        {
            string s = name.ToLowerInvariant();
            if (s.Contains("tailbone") || s.Contains("detail") || s.Contains("retail"))
                return false;
            return DynamicWords.Any(s.Contains);
        }

        public RigModel(ModelWidget w)
        {
            widget = w;
            file = w.Model.GetLocation().AbsolutePath;
            skins = w.GetComponentsInChildren<SkinnedMeshRenderer>(false)
                .Where(s => s.sharedMesh && s.bones.Length > 0).ToArray();
            clips = w.GetComponentsInChildren<Animation>(false).Where(c => c.enabled).ToArray();
            animators = w.GetComponentsInChildren<Animator>(false).Where(c => c.enabled).ToArray();
            var bones = new HashSet<Transform>(skins.SelectMany(s => s.bones).Where(t => t && t.IsChildOf(w.transform)));
            if (bones.Count == 0)
                return;
            var byTransform = new Dictionary<Transform, int>();
            var names = new Dictionary<string, Joint>();
            extent = Mathf.Max(.00001f, w.MeshBounds.size.MaxComponentRig());
            // Enumerating the hierarchy (not the skin palette) puts parents before children.
            foreach (Transform t in w.GetComponentsInChildren<Transform>(true))
            {
                if (!bones.Contains(t))
                    continue;
                int p = -1;
                for (var up = t.parent; up && up != w.transform; up = up.parent)
                    if (byTransform.ContainsKey(up))
                    {
                        p = byTransform[up];
                        break;
                    }
                int id = joints.Count;
                string clean = System.Text.RegularExpressions.Regex.Replace(t.name, @"\[ob:\d+\]$", "");
                var j = new Joint
                {
                    bone = t, rest = t.localRotation, parent = p, depth = p < 0 ? 0 : joints[p].depth + 1,
                    label = clean.StartsWith("HairJoint-") ? "Hair " + (id + 1).ToString("00") : clean,
                    auto = IsChainName(clean), radius = extent * .005f
                };
                if (p >= 0 && joints[p].auto && !t.name.StartsWith("J_Bip"))
                    j.auto = true;
                joints.Add(j);
                byTransform.Add(t, id);
                names[clean] = j;
            }
            ConfigureSkirts();
            Pause();
            foreach (var s in skins)
                s.updateWhenOffscreen = true;
            for (int i = 0; i < joints.Count; i++)
            {
                var j = joints[i];
                var t = j.bone;
                // Use unweighted end markers too. A leaf without a marker gets a virtual tip.
                var child = joints.FirstOrDefault(k => k.parent == i && (k.bone.position - t.position).sqrMagnitude > 1e-12f)?.bone;
                if (!child)
                    foreach (Transform c in t)
                        if ((c.name.ToLowerInvariant().Contains("end") || t.childCount == 1) && c.localPosition.sqrMagnitude > 1e-12f)
                        {
                            child = c;
                            break;
                        }
                if (child)
                    j.localTail = t.InverseTransformPoint(child.position);
                else if (j.parent >= 0)
                    j.localTail = -t.InverseTransformPoint(joints[j.parent].bone.position) * .63f;
                if (j.localTail.sqrMagnitude < 1e-12f)
                    j.localTail = Vector3.up * .02f;
            }
            try
            {
                ReadSprings(names);
            }
            catch (Exception ex) { Debug.LogWarning("[RigLab] Spring metadata fallback: " + ex.Message); }
            if (body.Count == 0)
                AddBodyProxies();
            foreach (var j in joints)
                j.dynamic = j.auto;
            basePositions = joints.Select(j=>j.mount?j.mountPosition:j.bone.localPosition).ToArray();
            baseScales = joints.Select(j=>j.bone.localScale).ToArray();
            try { human = new HumanRig(this); } catch(Exception e) { Debug.LogWarning("[RigLab] Mapping "+e.Message); }
            Selected = Mathf.Max(0, joints.FindIndex(j => j.auto && (j.label.ToLowerInvariant().Contains("hair") || j.label.ToLowerInvariant().Contains("tail"))));
            Debug.Log("[RigLab] " + Path.GetFileName(file) + " skins=" + skins.Length + " joints=" + joints.Count + " dynamic=" + joints.Count(j => j.dynamic) + " metadata=" + HasMetadata + " proxies=" + body.Count + " extent=" + extent);
        }
        public void Pause()
        {
            rolling=false;
            if(Playing) FreezeNative();
            foreach (var a in clips)
                if (a)
                {
                    a.Stop();
                    a.enabled = false;
                }
            foreach (var a in animators)
                if (a)
                    a.enabled = false;
            Playing = false;
            UseGarmentBind(true);
            ResetMotion();
        }
        public void Play()
        {
            if (!HasAnimation)
                return;
            UseGarmentBind(false);
            foreach (var j in joints)
                if (j.mount && j.bone)
                    j.bone.SetLocalPositionAndRotation(j.originalPosition, j.originalRotation);
            foreach (var a in clips)
                if (a)
                {
                    a.enabled = true;
                    a.Play();
                }
            foreach (var a in animators)
                if (a)
                    a.enabled = true;
            Playing = true;
            framePinned=true;
            SampleEmbedded();
        }
        public void ResetMotion()
        {
            foreach (var j in joints)
            {
                j.primed = false;
                if (j.bone)
                    j.ApplyPose();
            }
        }
        public void Chain(int index, bool enabled)
        {
            for (int i = index; i < joints.Count; i++)
            {
                int cursor = i;
                while (cursor > index)
                    cursor = joints[cursor].parent;
                if (cursor == index)
                    joints[i].dynamic = enabled;
            }
            ResetMotion();
        }
        static Vector3 Vector(JToken v, bool legacy)
        {
            if (v == null)
                return Vector3.zero;
            if (legacy)
                return new Vector3(-(float)v["x"], (float)v["y"], (float)v["z"]);
            return new Vector3(-(float)v[0], (float)v[1], (float)v[2]);
        }
        void ReadSprings(Dictionary<string, Joint> names)
        {
            if (!File.Exists(file))
                return;
            JObject doc;
            using (var reader = new BinaryReader(File.OpenRead(file)))
            {
                if (reader.ReadUInt32() != 0x46546c67)
                    return;
                reader.BaseStream.Position = 12;
                int n = reader.ReadInt32();
                if (n < 2 || n > 32 * 1024 * 1024 || reader.ReadUInt32() != 0x4e4f534a)
                    return;
                doc = JObject.Parse(System.Text.Encoding.UTF8.GetString(reader.ReadBytes(n)));
            }
            ReadHumanNames(doc);
            var legacy = doc["extensions"]?["VRM"]?["secondaryAnimation"];
            var modern = doc["extensions"]?["VRMC_springBone"];
            if (legacy == null && modern == null)
                return;
            Joint Node(JToken token)
            {
                if (token == null)
                    return null;
                int k = (int)token;
                var nodes = doc["nodes"] as JArray;
                if (nodes == null || k < 0 || k >= nodes.Count)
                    return null;
                names.TryGetValue((string)nodes[k]["name"] ?? "", out var j);
                return j;
            }
            void Mark(Joint j, JToken spec, HashSet<int> groups, int chain, bool recurse)
            {
                if (j == null)
                    return;
                j.auto = true;
                j.chain = chain;
                j.groups = groups;
                j.radius = Mathf.Max(0, (float?)spec["hitRadius"] ?? j.radius);
                j.spring = Mathf.Clamp((float?)(spec["stiffness"] ?? spec["stiffiness"]) ?? 1, .2f, 3);
                j.drag = Mathf.Clamp01((float?)spec["dragForce"] ?? .3f);
                if (recurse)
                {
                    int id = joints.IndexOf(j);
                    foreach (var sub in joints)
                        if (sub.parent == id)
                            Mark(sub, spec, groups, chain, true);
                }
                HasMetadata = true;
            }
            void Add(Joint anchor, JToken shape, int group, bool old)
            {
                if (anchor == null || shape == null)
                    return;
                var o = Vector(shape["offset"], old);
                body.Add(new Proxy
                {
                    anchor = anchor.bone, offset = o, tail = shape["tail"] != null ? Vector(shape["tail"], old) : o,
                    radius = (float)shape["radius"], group = group
                });
            }
            int ordinal = 0, groupId = 0;
            if (legacy != null)
            {
                foreach (var group in legacy["colliderGroups"] ?? new JArray())
                {
                    foreach (var c in group["colliders"] ?? new JArray())
                        Add(Node(group["node"]), c, groupId, true);
                    groupId++;
                }
                foreach (var spec in legacy["boneGroups"] ?? new JArray())
                {
                    var groups = new HashSet<int>((spec["colliderGroups"] ?? new JArray()).Values<int>());
                    foreach (var b in spec["bones"] ?? new JArray())
                        Mark(Node(b), spec, groups, ordinal++, true);
                }
            }
            else
            {
                foreach (var group in modern["colliderGroups"] ?? new JArray())
                {
                    foreach (int idx in (group["colliders"] ?? new JArray()).Values<int>())
                    {
                        var c = modern["colliders"][idx];
                        Add(Node(c["node"]), c["shape"]?["sphere"] ?? c["shape"]?["capsule"], groupId, false);
                    }
                    groupId++;
                }
                foreach (var spec in modern["springs"] ?? new JArray())
                {
                    var groups = new HashSet<int>((spec["colliderGroups"] ?? new JArray()).Values<int>());
                    foreach (var j in spec["joints"] ?? new JArray())
                        Mark(Node(j["node"]), j, groups, ordinal, false);
                    ordinal++;
                }
            }
        }
        void AddBodyProxies()
        {
            foreach (var j in joints)
            {
                if (j.auto)
                    continue;
                var n = j.bone.name.ToLowerInvariant();
                bool head = n.Contains("head") || n.Contains("頭");
                bool torso = n.Contains("hip") || n.Contains("spine") || n.Contains("chest") || n.Contains("胸");
                bool limb = n.Contains("arm") || n.Contains("leg") || n.Contains("thigh") || n.Contains("neck");
                if (!head && !torso && !limb)
                    continue;
                var p = j.parent >= 0 ? joints[j.parent].bone : j.bone;
                body.Add(new Proxy { anchor = j.bone, end = head ? null : p, radius = extent * (head ? .066f : torso ? .059f : .027f), group = -1 });
            }
        }
        // Integrate in widget space. Neither resizing the canvas nor moving the widget stretches a bone.
        public void Step(float delta, float time)
        {
            if (!Live || Playing || Mathf.Abs(widget.transform.lossyScale.x) < 1e-7f)
                return;
            var root = widget.transform;
            var inv = root.worldToLocalMatrix;
            var wind = root.InverseTransformDirection(Direction);
            int steps = Mathf.Clamp(Mathf.CeilToInt(delta * 90), 1, 6);
            float dt = Mathf.Clamp(delta / steps, .0001f, 1f / 60);
            Hits = 0;
            foreach (var j in joints)
                if (j.bone)
                    j.ApplyPose();
            if (!WindOn)
                return;
            if (Collision)
                foreach (var c in body)
                {
                    if (!c.anchor)
                        continue;
                    c.a = inv.MultiplyPoint3x4(c.anchor.TransformPoint(c.offset));
                    c.b = inv.MultiplyPoint3x4(c.end ? c.end.position : c.anchor.TransformPoint(c.tail));
                    c.r = c.group < 0 ? c.radius : c.radius * inv.MultiplyVector(c.anchor.TransformVector(Vector3.up)).magnitude;
                }
            for (int s = 0; s < steps; s++)
                for (int i = 0; i < joints.Count; i++)
                {
                    Joint j = joints[i];
                    Transform t = j.bone;
                    if (!t || !j.dynamic || j.held)
                        continue;
                    j.ApplyPose();
                    var origin = inv.MultiplyPoint3x4(t.position);
                    var target = inv.MultiplyPoint3x4(t.TransformPoint(j.localTail));
                    var rest = target - origin;
                    float len = rest.magnitude;
                    if (len < 1e-7f)
                        continue;
                    if (!j.primed)
                    {
                        j.previous = j.tip = target;
                        j.primed = true;
                    }
                    float k = (68 + Stiffness * 220) * Mathf.Sqrt(j.spring);
                    float damping = Mathf.Exp(-dt * (6 + j.drag * 18 + Stiffness * 6));
                    float gust = .74f + .18f * Mathf.Sin(time * 3.1f + i * .34f) + .08f * Mathf.Sin(time * 6.9f - i * .17f);
                    Vector3 next = j.tip + (j.tip - j.previous) * damping +
                        ((target - j.tip) * k + wind * (Wind * gust * len * 158)) * dt * dt;
                    var d = (next - origin).normalized;
                    if (Vector3.Dot(rest, d) < .7109f * len)
                        d = Vector3.RotateTowards(rest, d * len, .78f, 0).normalized;
                    next = origin + d * len;
                    if (Collision)
                        foreach (var c in body)
                        {
                            if (c.anchor == t || (j.groups != null && c.group >= 0 && !j.groups.Contains(c.group)))
                                continue;
                            if (Project(ref next, origin, len, c.a, c.b, c.r + j.radius))
                                Hits++;
                        }
                    j.previous = j.tip;
                    j.tip = next;
                    var world = root.TransformVector(next - origin);
                    if (world.sqrMagnitude > 1e-14f)
                        t.rotation = Quaternion.FromToRotation(t.TransformVector(j.localTail), world) * t.rotation;
                }
        }
        // Test the tip and shaft against a capsule. Reproject onto the fixed length sphere.
        public static bool Project(ref Vector3 next, Vector3 origin, float len, Vector3 a, Vector3 b, float r)
        {
            var axis = b - a;
            float norm = Mathf.Max(axis.sqrMagnitude, 1e-12f);
            bool hit = false;
            for (int k = 0; k < 3; k++)
            {
                float u = k == 0 ? 1f : k == 1 ? .5f : 1f;
                var x = Vector3.Lerp(origin, next, u);
                var center = a + axis * Mathf.Clamp01(Vector3.Dot(x - a, axis) / norm);
                var normal = x - center;
                if (normal.sqrMagnitude >= r * r)
                    continue;
                Vector3 oc = origin - center;
                float dist = oc.magnitude;
                if (dist < 1e-7f)
                    continue;
                var side = Vector3.ProjectOnPlane(next - origin, oc);
                if (side.sqrMagnitude < 1e-14f)
                    side = Vector3.Cross(oc, Mathf.Abs(oc.y) < dist * .9f ? Vector3.up : Vector3.right);
                float l = len * u;
                float cos = Mathf.Clamp((r * r - dist * dist - l * l) / (2 * l * dist), -1, 1);
                next = origin + len * (oc.normalized * cos + side.normalized * Mathf.Sqrt(1 - cos * cos));
                hit = true;
            }
            return hit;
        }
    }

    static class RigMath
    {
        public static float MaxComponentRig(this Vector3 a) => Mathf.Max(a.x, Mathf.Max(a.y, a.z));
    }
}
#endif
