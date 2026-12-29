// Copyright 2026 The Open Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Point = TiltBrush.PointerManager.ControlPoint;

namespace TiltBrush
{
    // All coordinates, rotations and sizes stay in Open Brush canvas/pointer units.
    internal sealed class StrokePacket
    {
        public const string Binary = "application/vnd.openbrush.strokes";
        public const string Json = "application/json";
        public const int MaxBytes = 16 * 1024 * 1024;
        internal const int MaxStrokes = 4096;
        private const int HeaderBytes = 56;
        private const int PointBytes = 36;
        private const uint Magic = 0x3153424f; // ASCII OBS1 in little-endian order
        internal string Brush;
        internal Color Color;
        internal float Size;
        internal float Scale;
        internal int Seed;
        internal Point[] Points;

        // Account for decoded control points even when the upload used compact JSON or gzip.
        internal int QueuedBytes => HeaderBytes + PointBytes * Points.Length + sizeof(char) * Brush.Length;

        internal static byte[] Encode(IReadOnlyList<Point> points, Guid brush, Color color,
            float size, float scale, int seed, uint sequence, bool json)
        {
            if (json)
            {
                var rows = new object[points.Count][];
                for (int i = 0; i < rows.Length; ++i)
                {
                    var p = points[i];
                    rows[i] = new object[] { p.m_Pos.x, p.m_Pos.y, p.m_Pos.z,
                        p.m_Orient.x, p.m_Orient.y, p.m_Orient.z, p.m_Orient.w, p.m_Pressure, p.m_TimestampMs };
                }
                return Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new
                {
                    brush,
                    color = new[] { color.r, color.g, color.b, color.a },
                    size,
                    scale,
                    seed,
                    sequence,
                    points = rows
                }));
            }

            // One fixed 56-byte header, followed by 36 bytes per point.
            byte[] data = new byte[checked(HeaderBytes + PointBytes * points.Count)];
            using var writer = new BinaryWriter(new MemoryStream(data));
            writer.Write(Magic);
            writer.Write(sequence);
            writer.Write(brush.ToByteArray());
            writer.Write(color.r);
            writer.Write(color.g);
            writer.Write(color.b);
            writer.Write(color.a);
            writer.Write(size);
            writer.Write(scale);
            writer.Write(seed);
            writer.Write(points.Count);
            for (int i = 0; i < points.Count; ++i)
            {
                var p = points[i];
                writer.Write(p.m_Pos.x);
                writer.Write(p.m_Pos.y);
                writer.Write(p.m_Pos.z);
                writer.Write(p.m_Orient.x);
                writer.Write(p.m_Orient.y);
                writer.Write(p.m_Orient.z);
                writer.Write(p.m_Orient.w);
                writer.Write(p.m_Pressure);
                writer.Write(p.m_TimestampMs);
            }
            return data;
        }

        internal static List<StrokePacket> Read(Stream input, string type, bool gzip)
        {
            using var decoded = gzip ? new GZipStream(input, CompressionMode.Decompress, true) : null;
            Stream source = decoded ?? input;
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[8192];
            int n;
            while ((n = source.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Length + n > MaxBytes) throw new InvalidDataException("Stroke body too large");
                buffer.Write(chunk, 0, n);
            }
            var packets = new List<StrokePacket>();
            buffer.Position = 0;
            if (type == Json)
            {
                var text = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
                packets.Add(ReadJson(JObject.Parse(text)));
            }
            else if (type == Binary)
            {
                using var reader = new BinaryReader(buffer);
                while (buffer.Position < buffer.Length)
                {
                    if (packets.Count >= MaxStrokes) throw new InvalidDataException("Too many strokes");
                    packets.Add(ReadBinary(reader));
                }
            }
            if (packets.Count == 0) throw new InvalidDataException("Missing stroke");
            foreach (var packet in packets) packet.Validate();
            return packets;
        }

        private static StrokePacket ReadBinary(BinaryReader r)
        {
            long available = r.BaseStream.Length - r.BaseStream.Position;
            if (available < HeaderBytes || r.ReadUInt32() != Magic) throw new InvalidDataException("Invalid OBS1 header");
            r.ReadUInt32(); // Sequence is informational. One POST at a time preserves order.
            var stroke = new StrokePacket
            {
                Brush = new Guid(r.ReadBytes(16)).ToString(),
                Color = new Color(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
                Size = r.ReadSingle(), Scale = r.ReadSingle(), Seed = r.ReadInt32()
            };
            int count = r.ReadInt32();
            if (count < 2 || count > (available - HeaderBytes) / PointBytes) throw new InvalidDataException("Invalid point count");
            stroke.Points = new Point[count];
            for (int i = 0; i < count; ++i)
            {
                stroke.Points[i] = new Point
                {
                    m_Pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
                    m_Orient = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
                    m_Pressure = r.ReadSingle(), m_TimestampMs = r.ReadUInt32()
                };
            }
            return stroke;
        }

        private static StrokePacket ReadJson(JObject obj)
        {
            if (!(obj["points"] is JArray points) || points.Count < 2 ||
                !(obj["color"] is JArray c) || (c.Count != 3 && c.Count != 4) ||
                obj["brush"]?.Type != JTokenType.String || obj["size"] == null)
                throw new InvalidDataException("Expected brush, color, size and points");
            var stroke = new StrokePacket
            {
                Brush = (string)obj["brush"], Size = (float)obj["size"],
                Color = new Color((float)c[0], (float)c[1], (float)c[2], c.Count == 4 ? (float)c[3] : 1),
                Scale = (float?)obj["scale"] ?? 1, Seed = (int?)obj["seed"] ?? 0,
                Points = new Point[points.Count]
            };
            for (int i = 0; i < points.Count; i++)
            {
                if (!(points[i] is JArray p) || (p.Count != 3 && p.Count != 4 && p.Count != 7 && p.Count != 8 && p.Count != 9))
                    throw new InvalidDataException("Invalid point");
                stroke.Points[i] = new Point
                {
                    m_Pos = new Vector3((float)p[0], (float)p[1], (float)p[2]),
                    m_Orient = p.Count >= 7 ? new Quaternion((float)p[3], (float)p[4], (float)p[5], (float)p[6])
                                             : Quaternion.identity,
                    m_Pressure = p.Count == 4 ? (float)p[3] : p.Count >= 8 ? (float)p[7] : 1,
                    m_TimestampMs = p.Count == 9 ? (uint)p[8] : (uint)i * 16
                };
            }
            return stroke;
        }

        private void Validate()
        {
            bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
            if (string.IsNullOrWhiteSpace(Brush) || !(Size > 0 && Scale > 0 && Finite(Size * Scale)) ||
                !Finite(Color.r) || !Finite(Color.g) || !Finite(Color.b) || !Finite(Color.a))
                throw new InvalidDataException("Invalid stroke metadata");
            foreach (var p in Points)
            {
                var q = p.m_Orient;
                if (!Finite(p.m_Pos.sqrMagnitude) || !Finite(p.m_Pressure) ||
                    !Finite(Quaternion.Dot(q, q)) || Quaternion.Dot(q, q) < 1e-12f)
                    throw new InvalidDataException("Invalid control point");
            }
        }
    }
}
