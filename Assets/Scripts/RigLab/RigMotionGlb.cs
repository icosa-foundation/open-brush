// SPDX-License-Identifier: Apache-2.0
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Newtonsoft.Json.Linq;
using System.Text;
namespace TiltBrush
{

    internal static partial class RigMotionReader
    {
        // Only decode the humanoid motion. Never resolve remote buffers, scripts or textures.
        static MotionData Glb(byte[] bytes)
        {
            using var reader = new BinaryReader(new MemoryStream(bytes));
            if (reader.ReadUInt32() != 0x46546c67 || reader.ReadUInt32() != 2 || reader.ReadUInt32() != bytes.Length)
                throw new InvalidDataException("Expected binary glTF 2.0");
            int len = reader.ReadInt32();
            if (len < 2 || len > 8000000 || reader.ReadUInt32() != 0x4e4f534a) throw new InvalidDataException("glTF JSON chunk");
            var doc = JObject.Parse(Encoding.UTF8.GetString(reader.ReadBytes(len)));
            int binSize = reader.ReadInt32();
            if (reader.ReadUInt32() != 0x004e4942 || binSize > bytes.Length - reader.BaseStream.Position) throw new InvalidDataException("glTF BIN");
            int origin = (int)reader.BaseStream.Position;
            var nodes = (JArray)doc["nodes"];
            var s = new Source(nodes.Count);
            var names = nodes.Select(t => (string)t["name"] ?? "").ToArray();
            var scales = new float[nodes.Count];
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (n["matrix"] != null) throw new InvalidDataException("Export TRS transforms");
                if (n["translation"] is JArray p) s.offset[i] = new Vector3(Safe((float)p[0]), Safe((float)p[1]), Safe((float)p[2]));
                if (n["rotation"] is JArray r) s.local[i] = Q((float)r[0], (float)r[1], (float)r[2], (float)r[3]);
                scales[i] = Safe((float?)n["scale"]?[0] ?? 1);
                foreach (int child in (n["children"] as JArray ?? new JArray()).Values<int>())
                {
                    if (s.parent[child] >= 0) throw new InvalidDataException("Multiple parents");
                    s.parent[child] = i;
                }
            }
            if (doc["extensions"]?["VRMC_vrm_animation"]?["humanoid"]?["humanBones"] is JObject human)
                foreach (var pair in human) names[(int)pair.Value["node"]] = pair.Key;
            s.ids = Anatomy.Map(names);
            if (s.ids[0] < 0) throw new InvalidDataException("No humanoid hips");
            var units = new float[nodes.Count];
            for (int i = 0; i < nodes.Count; i++)
            {
                units[i] = 1; int depth = 0;
                for (int p = s.parent[i]; p >= 0; p = s.parent[p])
                {
                    if (++depth > 256) throw new InvalidDataException("glTF hierarchy");
                    units[i] = Safe(units[i] * scales[p]);
                }
                s.offset[i] *= units[i];
            }
            int budget = 8000000;
            float[] Access(int id, int width)
            {
                var ac = doc["accessors"][id];
                var view = doc["bufferViews"][(int)ac["bufferView"]];
                int n = (int)ac["count"], stride = (int?)view["byteStride"] ?? 4 * width;
                if (n < 1 || n > 150000 || stride < 4 * width || stride > 252 || (budget -= n * width) < 0 ||
                    (int)ac["componentType"] != 5126 || (string)ac["type"] != (width == 1 ? "SCALAR" : "VEC" + width) ||
                    (int)view["buffer"] != 0 || ac["sparse"] != null) throw new InvalidDataException("Invalid glTF track");
                long start = ((long?)view["byteOffset"] ?? 0) + ((long?)ac["byteOffset"] ?? 0);
                if (start < 0 || start > binSize - (long)(n - 1) * stride - 4 * width) throw new InvalidDataException("glTF buffer bounds");
                var values = new float[n * width];
                for (int i = 0; i < n; i++) for (int j = 0; j < width; j++) values[i * width + j] = Safe(BitConverter.ToSingle(bytes, origin + (int)start + i * stride + j * 4));
                return values;
            }
            var anim = doc["animations"]?.First ?? throw new InvalidDataException("No clip");
            var curves = new List<Action<float>>();
            float duration = 0;
            foreach (var channel in anim["channels"])
            {
                var to = channel["target"];
                if (to["node"] == null) continue;
                int id = (int)to["node"];
                bool rot = (string)to["path"] == "rotation";
                if (!rot && (string)to["path"] != "translation") continue;
                var sampler = anim["samplers"][(int)channel["sampler"]];
                string mode = (string)sampler["interpolation"] ?? "LINEAR";
                int width = rot ? 4 : 3;
                var times = Access((int)sampler["input"], 1);
                var values = Access((int)sampler["output"], width);
                bool cubic = mode == "CUBICSPLINE";
                if (values.Length != times.Length * width * (cubic ? 3 : 1) || id < 0 || id >= nodes.Count) throw new InvalidDataException("Track length");
                for (int i = 1; i < times.Length; i++) if (times[i] <= times[i - 1]) throw new InvalidDataException("Time order");
                duration = Mathf.Max(duration, times[times.Length - 1]);
                int a = 0;
                Quaternion Rot(int offset) => Q(values[offset], values[offset + 1], values[offset + 2], values[offset + 3]);
                curves.Add(t =>
                {
                    while (a + 1 < times.Length && times[a + 1] <= t) a++;
                    int b = Math.Min(a + 1, times.Length - 1);
                    float dt = times[b] - times[a], u = dt == 0 || mode == "STEP" ? 0 : Mathf.Clamp01((t - times[a]) / dt);
                    float Value(int k)
                    {
                        if (!cubic) return Mathf.Lerp(values[a * width + k], values[b * width + k], u);
                        int p = (a * 3 + 1) * width + k, q = (b * 3 + 1) * width + k;
                        return Mathf.Lerp(values[p], values[q], u * u * (3 - 2 * u)) + dt * u * (1 - u) * ((1 - u) * values[p + width] - u * values[q - width]);
                    }
                    if (rot) s.local[id] = cubic ? Q(Value(0), Value(1), Value(2), Value(3)) : Quaternion.Slerp(Rot(a * 4), Rot(b * 4), u);
                    else s.offset[id] = units[id] * new Vector3(Value(0), Value(1), Value(2));
                });
            }
            if (curves.Count == 0 || duration > 300) throw new InvalidDataException("No motion or over 5 minutes");
            int steps = Mathf.CeilToInt(duration * 30);
            if (steps * curves.Count > 4000000) throw new InvalidDataException("Animation too large");
            s.Prepare(steps + 1, steps > 0 ? duration / steps : 0);
            for (int frame = 0; frame <= steps; frame++)
            {
                foreach (var curve in curves) curve(frame * s.clip.dt);
                s.Frame(frame);
            }
            return s.clip;
        }
    }
}
