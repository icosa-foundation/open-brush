#if OB_RAW_RIBBON
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using ByteDance.PICO.SpatialAdapter;
using UnityEngine;

namespace TiltBrush.PicoSpatial
{
    // Geometry-only OBM3 replay. Keep the benchmark material for both modes.
    internal static class PaperGrowth
    {
        private const string Tag = "[OBPaperGrowth]";
        private sealed class Frame
        {
            public Vector3[] Positions;
            public int[] Indices;
        }

        private static List<Frame> Load()
        {
            var asset = Resources.Load<TextAsset>("ProbePaper");
            if (!asset) throw new InvalidDataException($"{Tag} Missing ProbePaper.bytes");
            using var reader = new BinaryReader(new MemoryStream(asset.bytes));
            if (reader.ReadInt32() != 0x334D424F) throw new InvalidDataException($"{Tag} Expected OBM3");
            var frames = new List<Frame> { new Frame { Positions = Array.Empty<Vector3>(), Indices = Array.Empty<int>() } };
            while (true)
            {
                int count = reader.ReadInt32();
                if (count == 0) break;
                int size = reader.ReadInt32();
                if (count < 3 || count > 65535 || size < 3 || size > 393210 || size % 3 != 0)
                    throw new InvalidDataException($"{Tag} Bad frame size {count}/{size}");
                var frame = new Frame { Positions = new Vector3[count], Indices = new int[size] };
                for (int i = 0; i < count; ++i)
                {
                    // Undo the capture's handedness conversion before feeding Unity.
                    var v = new Vector3(reader.ReadSingle(), reader.ReadSingle(), -reader.ReadSingle());
                    if (!(Mathf.Abs(v.x) <= .3f && Mathf.Abs(v.y) <= .3f && Mathf.Abs(v.z) <= .3f))
                        throw new InvalidDataException($"{Tag} Outside probe bounds");
                    frame.Positions[i] = v;
                    reader.BaseStream.Position += 40; // packed color, UV, normal, tangent
                }
                for (int i = 0; i < size; i += 3)
                {
                    frame.Indices[i] = reader.ReadUInt16();
                    frame.Indices[i+2] = reader.ReadUInt16();
                    frame.Indices[i+1] = reader.ReadUInt16();
                }
                if (Array.Exists(frame.Indices, index => index >= count))
                    throw new InvalidDataException($"{Tag} Index outside active vertices");
                frames.Add(frame);
            }
            if (frames.Count < 3 || reader.BaseStream.Position != reader.BaseStream.Length)
                throw new InvalidDataException($"{Tag} Incomplete capture");
            return frames;
        }

        public static IEnumerator Run(MeshFilter filter, Mesh mesh, bool useRaw)
        {
            var frames = Load();
            int peak = frames.Count - 1;
            int vertices = 0, indices = 0;
            foreach (var f in frames)
            {
                vertices = Math.Max(vertices, f.Positions.Length);
                indices = Math.Max(indices, f.Indices.Length);
            }
            var positions = new Vector3[vertices];
            var triangles = new int[indices];
            var raw = useRaw ? new RawRibbon(filter, positions, triangles, dynamicIndices: true) : null;
            Debug.Log($"{Tag} BEGIN raw={useRaw} frames={peak} capacity={vertices}/{indices}");
            // The renderer still draws the full capacity. Unused triangles all
            // reference vertex zero. Rewrite the tail on shrink, including zero.
            for (int step = 1; step <= 3 * peak; step++)
            {
                if (!SpatialCamera.Current || !SpatialCamera.Current.WindowOpen || !Application.isFocused)
                {
                    Debug.LogError($"{Tag} FAILED lost focus or volume at step={step}");
                    yield break;
                }
                int active = step <= peak ? step : Math.Abs(2 * peak - step);
                var frame = frames[active];
                frame.Positions.CopyTo(positions, 0);
                frame.Indices.CopyTo(triangles, 0);
                Array.Clear(triangles, frame.Indices.Length, indices - frame.Indices.Length);
                mesh.vertices = positions;
                mesh.SetTriangles(triangles, 0, false);
                mesh.bounds = new Bounds(Vector3.zero, Vector3.one * .6f);
                if (useRaw) raw.Submit();
                else SpatialAdapterRuntime.Instance.SyncMesh(filter, VertexAttributeFlags.POSITION);
                yield return null;
                if (useRaw && (!raw.Ready || raw.Completed != step))
                {
                    Debug.LogError($"{Tag} FAILED step={step} error={raw.Error} completed={raw.Completed}");
                    yield break;
                }
                if (step == 1 || step % peak == 0 || step % 24 == 0)
                    Debug.Log($"{Tag} step={step} active={active} indices={frame.Indices.Length}");
                if (step % peak == 0) yield return new WaitForSecondsRealtime(.5f);
            }
            Debug.Log($"{Tag} DONE raw={useRaw} updates={3 * peak}");
        }
    }
}
#endif