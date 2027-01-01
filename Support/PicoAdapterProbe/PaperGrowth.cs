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
#if OB_PROBE_FIRE || OB_PROBE_WIRE
            public byte[] Attributes;
#endif
        }

#if OB_PROBE_PARTICLES
        private const string Fixture = "Particles";
#elif OB_PROBE_VIEWER
        private const string Fixture = "ProbeViewer";
#elif OB_PROBE_WIRE
        private const string Fixture = "ProbeWire";
#elif OB_PROBE_FIRE
        private const string Fixture = "ProbeFire";
#else
        private const string Fixture = "ProbePaper";
#endif

        private static List<Frame> Load()
        {
#if OB_PROBE_PARTICLES
            // All corners coincide until the vertex shader expands them.
            const int count = 6;
            var frame = new Frame { Positions = new Vector3[4 * count + 3], Indices = new int[12 * count + 6] };
            int[] quad = { 0, 1, 2, 2, 1, 3, 2, 1, 0, 3, 1, 2 };
            for (int i = 0; i < count; ++i)
            {
                for (int j = 0; j < 4; ++j)
                    frame.Positions[4 * i + j] = new Vector3((i % 3 - 1) * .10f, (i / 3 - .5f) * .12f, 0);
                for (int j = 0; j < quad.Length; ++j)
                    frame.Indices[quad.Length * i + j] = 4 * i + quad[j];
            }
            // A non-degenerate reference submitted with the same material and transform.
            int start = 4 * count;
            frame.Positions[start] = new Vector3(-.025f, -.02f, 0);
            frame.Positions[start + 1] = new Vector3(.025f, -.02f, 0);
            frame.Positions[start + 2] = new Vector3(0, .02f, 0);
            for (int i = 0; i < 3; ++i)
            {
                frame.Indices[quad.Length * count + i] = start + i;
                frame.Indices[quad.Length * count + 3 + i] = start + 2 - i;
            }
            return new List<Frame> { frame };
#else
            var asset = Resources.Load<TextAsset>(Fixture);
            if (!asset) throw new InvalidDataException($"{Tag} Missing {Fixture}.bytes");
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
#if OB_PROBE_FIRE || OB_PROBE_WIRE
                frame.Attributes = new byte[count * 40];
#endif
                for (int i = 0; i < count; ++i)
                {
                    // Undo the capture's handedness conversion before feeding Unity.
                    var v = new Vector3(reader.ReadSingle(), reader.ReadSingle(), -reader.ReadSingle());
#if OB_PROBE_VIEWER
                    if (!float.IsFinite(v.x) || !float.IsFinite(v.y) || !float.IsFinite(v.z))
                        throw new InvalidDataException($"{Tag} Non-finite vertex");
#else
                    if (!(Mathf.Abs(v.x) <= .3f && Mathf.Abs(v.y) <= .3f && Mathf.Abs(v.z) <= .3f))
                        throw new InvalidDataException($"{Tag} Outside probe bounds");
#endif
                    frame.Positions[i] = v;
#if OB_PROBE_FIRE || OB_PROBE_WIRE
                    if (reader.Read(frame.Attributes, 40 * i, 40) != 40)
                        throw new EndOfStreamException();
#else
                    reader.BaseStream.Position += 40; // packed color, UV, normal, tangent
#endif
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
#if OB_PROBE_VIEWER
            if (frames.Count != 2 || reader.BaseStream.Position != reader.BaseStream.Length)
                throw new InvalidDataException($"{Tag} Expected a single sketch");
            var vertices = frames[1].Positions;
            var bounds = new Bounds(vertices[0], Vector3.zero);
            foreach (var vertex in vertices) bounds.Encapsulate(vertex);
            // Fit the longest extent to 90% of the target's 60 cm cube.
            float extent = Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z);
            if (!(extent > 0) || !float.IsFinite(extent)) throw new InvalidDataException("Invalid sketch bounds");
            float scale = .54f / extent;
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = (vertices[i] - bounds.center) * scale;
            Debug.Log($"[OBVolumeViewer] bounds={bounds} scale={scale}");
#else
            if (frames.Count < 3 || reader.BaseStream.Position != reader.BaseStream.Length)
                throw new InvalidDataException($"{Tag} Incomplete capture");
#endif
            return frames;
#endif
        }

        public static IEnumerator Run(MeshFilter filter, Mesh mesh, bool useRaw, bool resize, int cycles, bool inspect)
        {
            var frames = Load();
            int peak = frames.Count - 1;
            int vertices = 0, indices = 0;
            foreach (var f in frames)
            {
                vertices = Math.Max(vertices, f.Positions.Length);
                indices = Math.Max(indices, f.Indices.Length);
            }
            Debug.Log($"{Tag} BEGIN raw={useRaw} frames={peak} capacity={vertices}/{indices} resize={resize} cycles={cycles}");
#if OB_PROBE_UV
            if (useRaw && inspect && !resize && cycles == 1)
            {
                var held = frames[peak];
                mesh.vertices = held.Positions;
                mesh.SetTriangles(held.Indices, 0, false);
                mesh.bounds = new Bounds(Vector3.zero, Vector3.one * .6f);
                var raw = new RawRibbon(filter, held.Positions, held.Indices, dynamicIndices: true);
#if OB_PROBE_FIRE || OB_PROBE_WIRE || OB_PROBE_PARTICLES
#if OB_PROBE_PARTICLES
                raw.UVPhase = -1;
#else
                raw.Attributes = held.Attributes;
#endif
#if OB_PROBE_FIRE
                raw.Additive = true;
#endif
                raw.Submit();
                yield return null;
                if (!raw.Ready || raw.Completed != 1)
                {
                    Debug.LogError($"{Tag} FAILED attribute submission error={raw.Error}");
                    yield break;
                }
                Debug.Log($"{Tag} {Fixture} held vertices={held.Positions.Length} indices={held.Indices.Length}");
#if OB_PROBE_PARTICLES
                yield return new WaitForSecondsRealtime(2.2f);
                filter.transform.localRotation *= Quaternion.Euler(0, 55, 0);
                Debug.Log($"{Tag} rotated 55 degrees");
                yield return new WaitForSecondsRealtime(2.3f);
#else
                yield return new WaitForSecondsRealtime(4.5f);
#endif
                Debug.Log($"{Tag} DONE raw=True attributeUpdates={raw.Completed}");
#else
                // Same positions and indices throughout. Only UV data changes.
                foreach (int phase in new[] { 0, 1, 2, 3, 0 })
                {
                    int previous = raw.Completed;
                    raw.UVPhase = phase;
                    raw.Submit();
                    yield return null;
                    if (!raw.Ready || raw.Completed != previous + 1)
                    {
                        Debug.LogError($"{Tag} FAILED phase={phase} error={raw.Error}");
                        yield break;
                    }
                    Debug.Log($"{Tag} uvPhase={phase}");
                    yield return new WaitForSecondsRealtime(previous == 0 ? 1.15f : .85f);
                }
                Debug.Log($"{Tag} DONE raw=True uvUpdates={raw.Completed}");
#endif
                yield break;
            }
#endif

            var replay = new ReplayState();
            for (int cycle = 0; cycle < cycles; ++cycle)
            {
                yield return Replay(filter, mesh, useRaw, resize, frames, vertices, indices, cycles > 1, inspect, replay);
                if (!replay.Completed) yield break;
                Debug.Log($"{Tag} cycle={cycle+1} complete");
            }
            Debug.Log($"{Tag} DONE raw={useRaw} updates={3 * peak * cycles}");
        }

        private sealed class ReplayState { public bool Completed; }
        private static IEnumerator Replay(MeshFilter filter, Mesh mesh, bool useRaw, bool resize,
            List<Frame> frames, int vertices, int indices, bool stress, bool inspect, ReplayState replay)
        {
            replay.Completed = false;
            int peak = frames.Count - 1;
            if (resize)
            {
                vertices = frames[1].Positions.Length;
                indices = frames[1].Indices.Length;
                mesh.Clear(false);
            }
            var positions = new Vector3[vertices];
            var triangles = new int[indices];
            var raw = useRaw ? new RawRibbon(filter, positions, triangles, dynamicIndices: true) : null;
            int generationStart = 1;
            int binds = 1;
            long bindTicks = 0, writeTicks = 0;
            int writes = 0;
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
                if (frame.Positions.Length > positions.Length || frame.Indices.Length > triangles.Length)
                {
                    // The previous callback completed before this step. Bind a
                    // fully populated replacement on the same adapter entity.
                    while (vertices < frame.Positions.Length) vertices *= 2;
                    while (indices < frame.Indices.Length) indices *= 2;
                    positions = new Vector3[vertices];
                    triangles = new int[indices];
                    if (useRaw) raw = new RawRibbon(filter, positions, triangles, dynamicIndices: true);
                    generationStart = step;
                    ++binds;
                }
                frame.Positions.CopyTo(positions, 0);
                frame.Indices.CopyTo(triangles, 0);
                Array.Clear(triangles, frame.Indices.Length, indices - frame.Indices.Length);
                mesh.vertices = positions;
                mesh.SetTriangles(triangles, 0, false);
                mesh.bounds = new Bounds(Vector3.zero, Vector3.one * .6f);
                if (useRaw) raw.Submit();
                else SpatialAdapterRuntime.Instance.SyncMesh(filter, VertexAttributeFlags.POSITION);
                yield return null;
                if (useRaw && (!raw.Ready || raw.Completed != step - generationStart + 1))
                {
                    Debug.LogError($"{Tag} FAILED step={step} error={raw.Error} completed={raw.Completed}");
                    yield break;
                }
                if (step == generationStart)
                {
                    if (useRaw) bindTicks += raw.LastTicks;
                    double swapUs = useRaw ? raw.LastTicks * 1e6 / System.Diagnostics.Stopwatch.Frequency : 0;
                    Debug.Log($"{Tag} generation={binds} step={step} capacity={vertices}/{indices} bindUs={swapUs:F1}");
                }
                else if (useRaw)
                {
                    writeTicks += raw.LastTicks;
                    ++writes;
                }
                if (step == 1 || step % peak == 0 || step % 24 == 0)
                    Debug.Log($"{Tag} step={step} active={active} indices={frame.Indices.Length}");
                if (inspect && (step % peak == 0 || step == generationStart))
                    yield return new WaitForSecondsRealtime(step == 1 ? 2f : 1f);
                else if (!stress && step % peak == 0)
                    yield return new WaitForSecondsRealtime(.5f);
            }
            if (useRaw)
            {
                double us = 1e6 / System.Diagnostics.Stopwatch.Frequency;
                Debug.Log($"{Tag} binds={binds} writes={writes} bindUs={bindTicks*us/binds:F1} writeUs={writeTicks*us/Math.Max(1,writes):F1}");
            }
            replay.Completed = true;
        }
    }
}
#endif