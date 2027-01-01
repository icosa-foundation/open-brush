// SPDX-License-Identifier: Apache-2.0
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Newtonsoft.Json.Linq;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
namespace TiltBrush
{

    internal static partial class RigMotionReader
    {
        internal static MotionData Read(byte[] bytes, string type)
        {
            if (bytes.Length > 32 * 1024 * 1024) throw new InvalidDataException("32 MB max");
            switch (type.ToLowerInvariant())
            {
                case ".bvh": return Bvh(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
                case ".vrma": case ".glb": return Glb(bytes);
                case ".vpd": return Vpd(bytes);
                case ".json": return Preset(JObject.Parse(Encoding.UTF8.GetString(bytes)));
                default: throw new InvalidDataException("BVH / VRMA / VPD / GLB");
            }
        }
        static float Safe(float f)
        {
            if (float.IsNaN(f) || Math.Abs(f) > 1000000) throw new InvalidDataException("Invalid motion value");
            return f;
        }
        static float Num(string s) => Safe(float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture));
        static Quaternion Q(float x, float y, float z, float w)
        {
            var q = new Quaternion(Safe(x), Safe(y), Safe(z), Safe(w));
            if (Quaternion.Dot(q, q) < 1e-9f) throw new InvalidDataException("Empty quaternion");
            return q.normalized;
        }
        static MotionData Preset(JObject d)
        {
            var f = d["rotation"]?.ToObject<float[]>();
            var mask = d["active"]?.ToObject<bool[]>();
            if ((int?)d["version"] != 1 || f?.Length != 4 * Anatomy.Count || mask?.Length != Anatomy.Count || !mask.Any(v => v)) throw new InvalidDataException("Invalid Rig Lab pose");
            var result = new MotionData(1, 0, mask);
            result.frames[0] = Enumerable.Range(0, Anatomy.Count).Select(i => Q(f[4 * i], f[4 * i + 1], f[4 * i + 2], f[4 * i + 3])).ToArray();
            var pos = d["translation"].ToObject<float[]>();
            result.travel[0] = new Vector3(Safe(pos[0]), Safe(pos[1]), Safe(pos[2]));
            if (result.travel[0].magnitude > 100) throw new InvalidDataException("Pose position");
            return result;
        }
        internal static string Save(MotionData m)
        {
            var t = m.travel[0];
            return JObject.FromObject(new { version = 1, active = m.mapped, rotation = m.frames[0].SelectMany(q => new[] { q.x, q.y, q.z, q.w }).ToArray(), translation = new[] { t.x, t.y, t.z } }).ToString();
        }

        // Construct world rotations in topological order, including all twist/helper nodes.
        class Source
        {
            public int[] parent, ids, order;
            public Vector3[] offset;
            public Quaternion[] local;
            Quaternion[] rest, world, correction;
            Vector3[] pos;
            Quaternion basis;
            Vector3 initial;
            float height;
            public MotionData clip;
            public Source(int count)
            {
                if (count < 1 || count > 4096) throw new InvalidDataException("Motion hierarchy size");
                parent = Enumerable.Repeat(-1, count).ToArray();
                local = Enumerable.Repeat(Quaternion.identity, count).ToArray();
                world = new Quaternion[count]; offset = new Vector3[count]; pos = new Vector3[count];
            }
            void Bake()
            {
                foreach (int i in order)
                {
                    int p = parent[i];
                    world[i] = p < 0 ? local[i] : world[p] * local[i];
                    pos[i] = p < 0 ? offset[i] : pos[p] + world[p] * offset[i];
                }
            }
            public void Prepare(int size, float dt)
            {
                if (size < 1 || size > 18000 || dt < 0 || dt > 60 || size * parent.Length > 8000000) throw new InvalidDataException("Motion size or timing");
                var depth = Enumerable.Repeat(-1, parent.Length).ToArray();
                for (int i = 0; i < parent.Length; i++)
                {
                    int h = 0;
                    for (int p = i; p >= 0; p = parent[p]) if (++h > 256) throw new InvalidDataException("Cyclic or deep hierarchy");
                    depth[i] = h;
                }
                order = Enumerable.Range(0, parent.Length).OrderBy(i => depth[i]).ToArray();
                Bake();
                basis = Anatomy.Basis(ids, pos);
                correction = Anatomy.Calibrate(ids, pos, basis);
                initial = pos[ids[0]];
                height = ids[12] < 0 ? Vector3.Distance(initial, pos[ids[5]]) : Vector3.Distance(initial, pos[ids[12]]);
                rest = world.ToArray();
                clip = new MotionData(size, dt, ids.Select(i => i >= 0).ToArray());
            }
            public void Frame(int index)
            {
                Bake();
                var row = clip.frames[index] = new Quaternion[Anatomy.Count];
                var inv = Quaternion.Inverse(basis);
                for (int i = 0; i < ids.Length; i++)
                {
                    int k = ids[i];
                    row[i] = k < 0 ? row[Anatomy.Parent(i)] : (inv * world[k] * Quaternion.Inverse(rest[k]) * basis * correction[i]).normalized;
                }
                if (index == 0) initial = pos[ids[0]];
                clip.travel[index] = inv * (pos[ids[0]] - initial) / Mathf.Max(.001f, height);
            }
        }
        static MotionData Bvh(string text, GameObject rigRoot = null)
        {
            int start = text.IndexOf("MOTION", StringComparison.Ordinal);
            if (start < 0 || start > 2000000) throw new InvalidDataException("Missing BVH motion");
            var tokens = Regex.Split(text.Substring(0, start).TrimStart('\uFEFF').Replace("{", " { ").Replace("}", " } ").Trim(), @"\s+");
            int at = 0; string Next() => tokens[at++];
            void Expect(string value) { if (Next() != value) throw new InvalidDataException("BVH expected " + value); }
            Expect("HIERARCHY");
            var names = new List<string>(); var parents = new List<int>(); var offsets = new List<Vector3>(); var channels = new List<string[]>();
            var tips = new Dictionary<int, Vector3>();
            void Parse(int p, int depth)
            {
                if (depth > 128 || names.Count >= 2048) throw new InvalidDataException("BVH depth");
                int id = names.Count; names.Add(Next()); parents.Add(p);
                Expect("{"); Expect("OFFSET");
                offsets.Add(new Vector3(Num(Next()), Num(Next()), Num(Next())));
                Expect("CHANNELS"); int count = int.Parse(Next());
                if (count < 0 || count > 9) throw new InvalidDataException("BVH channels");
                channels.Add(Enumerable.Range(0, count).Select(_ => Next()).ToArray());
                while (true)
                {
                    var tag = Next(); if (tag == "}") break;
                    if (tag == "JOINT") Parse(id, depth + 1);
                    else if (tag == "End")
                    {
                        Expect("Site"); Expect("{"); Expect("OFFSET");
                        tips[id] = new Vector3(Num(Next()), Num(Next()), Num(Next()));
                        Expect("}");
                    }
                    else throw new InvalidDataException("BVH joint");
                }
            }
            Expect("ROOT"); Parse(-1, 0);
            Source s = null;
            if (!rigRoot)
            {
                s = new Source(names.Count) { parent = parents.ToArray(), offset = offsets.ToArray(), ids = Anatomy.Map(names.ToArray()) };
                if (s.ids[0] < 0) s.ids[0] = 0;
            }
            var stream = new StringReader(text.Substring(start + 6).Trim());
            var size = int.Parse(stream.ReadLine().Split(':').Last().Trim());
            var dt = Num(stream.ReadLine().Split(':').Last().Trim());
            if (dt <= 0) throw new InvalidDataException("Invalid frame time");
            BvhSkeleton skeleton = null;
            if (rigRoot)
                skeleton = new BvhSkeleton(rigRoot, names, parents, offsets, channels, tips, size, dt);
            else
                s.Prepare(size, dt);
            var separators = new[] { ' ', '\t' };
            for (int k = 0; k < size; k++)
            {
                string line;
                do { line = stream.ReadLine(); if (line == null) throw new EndOfStreamException(); } while (string.IsNullOrWhiteSpace(line));
                var parts = line.Split(separators, StringSplitOptions.RemoveEmptyEntries); int cursor = 0;
                for (int i = 0; i < names.Count; i++)
                {
                    var q = Quaternion.identity;
                    var translation = Vector3.zero;
                    foreach (var ch in channels[i])
                    {
                        float value = Num(parts[cursor++]);
                        int axis = "XYZ".IndexOf(ch[0]); if (axis < 0) throw new InvalidDataException("BVH axis");
                        if (ch.EndsWith("rotation", StringComparison.OrdinalIgnoreCase))
                            q *= Quaternion.AngleAxis(value, axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward);
                        else if (skeleton != null) translation[axis] = value;
                        else if (i == 0) s.offset[0][axis] = value;
                    }
                    if (skeleton != null) skeleton.Sample(i, k, offsets[i] + translation, q);
                    else s.local[i] = q;
                }
                if (cursor != parts.Length) throw new InvalidDataException("BVH row size");
                s?.Frame(k);
            }
            skeleton?.Finish();
            return s?.clip;
        }
        static MotionData Vpd(byte[] bytes)
        {
            string text;
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException)
            {
                // Classic VPD files use Japanese Shift-JIS rather than UTF-8.
                try { text = Encoding.GetEncoding(932).GetString(bytes); }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
                {
                    throw new InvalidDataException("Shift-JIS is unavailable. Save the VPD as UTF-8.", ex);
                }
            }
            var slots = new Dictionary<string, int> { { "センター", 0 }, { "上半身", 1 }, { "上半身2", 2 }, { "上半身２", 2 }, { "首", 4 }, { "頭", 5 } };
            for (int side = 0; side < 2; side++)
            {
                string prefix = side == 0 ? "左" : "右"; int first = side == 0 ? 6 : 29;
                string[] jp = { "肩", "腕", "ひじ", "手首", "足", "ひざ", "足首", "つま先" };
                for (int j = 0; j < jp.Length; j++) slots[prefix + jp[j]] = first + j;
                slots[prefix + "肘"] = first + 2; slots[prefix + "膝"] = first + 5;
                string[] fingers = { "親指", "人指", "中指", "薬指", "小指" };
                for (int j = 0; j < 5; j++) for (int k = 0; k < 3; k++)
                {
                    var digit = k + (j == 0 ? 0 : 1);
                    slots[prefix + fingers[j] + digit] = first + 8 + j * 3 + k;
                    slots[prefix + "人差指" + digit] = first + 11 + k;
                }
            }
            var raw = Enumerable.Repeat(Quaternion.identity, Anatomy.Count).ToArray();
            var mask = new bool[Anatomy.Count]; Quaternion legs = Quaternion.identity;
            var translation = Vector3.zero;
            text = Regex.Replace(text, @"//[^\r\n]*", "").Normalize(NormalizationForm.FormKC);
            foreach (Match match in Regex.Matches(text, @"Bone\d+\s*\{([^\r\n{}]+)[\r\n]+([^{};]+);([^{};]+);"))
            {
                var name = match.Groups[1].Value.Trim();
                var v = match.Groups[3].Value.Split(',').Select(Num).ToArray();
                var q = Anatomy.FlipZ(Q(v[0], v[1], v[2], v[3]));
                if (name == "下半身") { legs = q; continue; }
                if (name == "全ての親" || name == "グルーブ") name = "センター";
                if (!slots.TryGetValue(name, out var id)) continue;
                raw[id] *= q; mask[id] = true;
                if (id == 0)
                {
                    var t = match.Groups[2].Value.Split(',').Select(Num).ToArray();
                    translation += new Vector3(t[0], t[1], -t[2]) / 10f;
                }
            }
            if (!mask.Any(v => v)) throw new InvalidDataException("No MMD pose bones");
            var data = new MotionData(1, 0, mask); data.travel[0] = translation;
            var row = data.frames[0] = new Quaternion[mask.Length];
            for (int i = 0; i < row.Length; i++)
            {
                int k = Anatomy.Side(i);
                var parent = i == 0 ? Quaternion.identity : row[Anatomy.Parent(i)];
                if (k == 4) parent *= legs;
                // Typical MMD models use an A-pose with 37 degree arm drop.
                Quaternion Bind(int j) => j > 0 && (Anatomy.Side(j) >= 8 || Anatomy.Side(j) >= 1 && Anatomy.Side(j) <= 3)
                    ? Quaternion.AngleAxis(j < 29 ? -37 : 37, Vector3.forward) : Quaternion.identity;
                row[i] = parent * Quaternion.Inverse(Bind(Anatomy.Parent(i))) * raw[i] * Bind(i);
            }
            return data;
        }
    }
}
