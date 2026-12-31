// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace TiltBrush
{
    public sealed partial class ClayField
    {
        // Sequential layouts shared with ClaySurface.compute.
        struct GpuTile
        {
            public Vector3Int origin;
            public int first;
        }

        struct GpuSegment
        {
            public Vector3 a;
            public float radius;
            public Vector3 axis;
            public float deltaRadius;
            public float inverseLengthSquared;
            public uint starts, colorA, colorB;
        }

        sealed class GpuInput
        {
            public readonly List<GpuTile> tiles = new();
            public readonly List<GpuSegment> segments = new();
            public Bounds bounds;
            public float step, blend, reach;
            public ClayShape shape;
            public bool hasCuts;

            public Vector2Int[] occluders;
            public Vector3Int aoOrigin, aoSize;
            public float aoBucketSize;

            public void AddTile(ClayField field, Vector3Int key)
            {
                var tile = new GpuTile
                {
                    origin = key * TileCells - Vector3Int.one,
                    first = segments.Count
                };
                Append(field.m_Index[key]);
                tiles.Add(tile);
                Vector3 min = (Vector3)tile.origin * step;
                if (tiles.Count == 1) { bounds = new Bounds(min, Vector3.zero); }
                // Projection can move a vertex up to one cell past its starting tile.
                bounds.Encapsulate(min - Vector3.one * step);
                bounds.Encapsulate(min + Vector3.one * ((TileCells + 2) * step));
            }

            // One coarse grid per connected mass, shared by all its colours.
            // Only the (first, end) table is dense. Empty buckets cost 8 bytes.
            public void PackOccluders(Dictionary<Vector3Int, List<ClayField>> nearby, float bucketSize)
            {
                // A mass belongs to one canvas. Close its last surface range
                // before appending AO segments, keeping each tile one int4.
                tiles.Add(new GpuTile { first = segments.Count });
                aoBucketSize = bucketSize;
                aoOrigin = new Vector3Int(int.MaxValue, int.MaxValue, int.MaxValue);
                var max = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);
                foreach (var key in nearby.Keys)
                {
                    aoOrigin = Vector3Int.Min(aoOrigin, key);
                    max = Vector3Int.Max(max, key);
                }
                aoSize = max - aoOrigin + Vector3Int.one;
                int count = aoSize.x * aoSize.y * aoSize.z;
                if (count <= 0 || count > 8192) { throw new GridLimit("Clay AO grid exceeds budget."); }
                occluders = new Vector2Int[count];
                foreach (var pair in nearby)
                {
                    int first = segments.Count;
                    for (int i = 0; i < pair.Value.Count; i++)
                    {
                        var field = pair.Value[i];
                        field.m_Cancel.ThrowIfCancellationRequested();
                        Append(field.m_Occluders[pair.Key]);
                    }
                    Vector3Int p = pair.Key - aoOrigin;
                    occluders[p.x + aoSize.x * (p.y + aoSize.y * p.z)] = new Vector2Int(first, segments.Count);
                }
            }

            static uint Pack(Color32 c) => (uint)(c.r | c.g << 8 | c.b << 16 | c.a << 24);

            void Append(List<Capsule> bucket)
            {
                // Bound the duplicated input and avoid dispatching unbounded work on dense sketches.
                if (segments.Count + bucket.Count > 262144)
                {
                    throw new GridLimit("Clay GPU candidate budget exceeded.");
                }
                // Bits 0 and 1 mark stroke and partition boundaries. High bits
                // carry the operation without widening the 48-byte segment.
                int previous = -1;
                foreach (var cap in bucket)
                {
                    segments.Add(new GpuSegment
                    {
                        a = cap.a, radius = cap.radius, axis = cap.axis, deltaRadius = cap.deltaRadius,
                        inverseLengthSquared = cap.inverseLengthSquared,
                        starts = (previous < 0 ? 3u : previous != cap.stroke ? 1u : 0u) | ((uint)cap.operation << 2),
                        colorA = Pack(cap.colorA), colorB = Pack(cap.colorB)
                    });
                    previous = cap.stroke;
                }
            }
        }

        internal static bool SupportsGpu =>
            SystemInfo.supportsComputeShaders && SystemInfo.supportsAsyncGPUReadback &&
            SystemInfo.supports32bitsIndexBuffer;

        // All canvases share the same GPU. Reserve on Unity's main thread only,
        // after indexing tells us the exact scratch buffer sizes. A single large
        // mass can still use its existing resolution, but must run alone.
        internal const int MaxConcurrentBakes = 2;
        readonly struct ScratchLease : IDisposable
        {
            static long s_Bytes;
            static int s_Active;
            static TaskCompletionSource<bool> s_Released;
            readonly long m_Bytes;

            ScratchLease(long bytes) { m_Bytes = bytes; }

            public static async Task<ScratchLease> Acquire(long bytes, CancellationToken token)
            {
                long budget = (Application.isMobilePlatform ? 48L : 128L) * 1024 * 1024;
                while (s_Active >= MaxConcurrentBakes || (s_Active > 0 && s_Bytes + bytes > budget))
                {
                    s_Released ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    await s_Released.Task;
                    token.ThrowIfCancellationRequested();
                }
                s_Bytes += bytes;
                ++s_Active;
                return new ScratchLease(bytes);
            }

            public void Dispose()
            {
                s_Bytes -= m_Bytes;
                --s_Active;
                var released = s_Released;
                s_Released = null;
                released?.SetResult(true);
            }
        }

        // Start on the main thread. Only the immutable snapshot and spatial index go to the worker.
        internal static async Task<Mesh> BakeGpuAsync(ClayMass mass, ComputeShader shader,
            CancellationToken token)
        {
            // Reject unsupported kernels before building an index or allocating scratch buffers.
            int sample = shader.FindKernel("SampleGrid");
            int allocate = shader.FindKernel("AllocateCells");
            int emit = shader.FindKernel("EmitSurface");
            if (!shader.IsSupported(sample) || !shader.IsSupported(allocate) || !shader.IsSupported(emit))
            {
                throw new NotSupportedException("Unsupported Clay compute kernel.");
            }

            var input = await Task.Run(() =>
            {
                var data = new GpuInput { step = mass.Step, blend = mass.Blend, reach = mass.Reach };
                data.hasCuts = mass.strokes[mass.strokes.Count - 1].carve;
                foreach (var canvas in Index(mass.strokes, mass.Blend, mass.Reach, mass.Step, token, null))
                {
                    canvas.Pack(data);
                }
                return data;
            }, token);
            token.ThrowIfCancellationRequested();

            var result = await DispatchGpuAsync(input, shader, sample, allocate, emit, token);
            if (result) { return result; }

            // Reuse the immutable stroke index, but release the failed dispatch's
            // buffers and scratch reservation before retrying at the same resolution.
            Debug.LogWarning($"[ClayFusion] Invalid GPU triangle for mass {mass.First}. Retrying with fresh buffers.");
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            result = await DispatchGpuAsync(input, shader, sample, allocate, emit, token);
            if (!result) { throw new InvalidOperationException("Invalid Clay GPU triangle after retry."); }
            return result;
        }

        static async Task<Mesh> DispatchGpuAsync(GpuInput input, ComputeShader shader,
            int sample, int allocate, int emit, CancellationToken token)
        {
            int count = input.tiles.Count - 1; // The final range boundary is never dispatched.
            if (count <= 0) { throw new InvalidOperationException("No clay tiles."); }
            const int grid = TileCells + 2, cells = TileCells + 1;
            int sampleCount = count * grid * grid * grid;
            int cellCount = count * cells * cells * cells;
            const int tileStride = 16, rangeStride = 8, segmentStride = 48, pressStride = 32;
            var shape = input.shape;
            long scratch = (long)input.tiles.Count * tileStride + (long)input.occluders.Length * rangeStride +
                (long)input.segments.Count * segmentStride + sampleCount * sizeof(float) +
                cellCount * rangeStride + 2 * sizeof(uint) + shape.presses.Length * pressStride;
            // Dispose the buffers before returning their reservation, even on a failed readback.
            using var lease = await ScratchLease.Acquire(scratch, token);
            const GraphicsBuffer.Target target = GraphicsBuffer.Target.Structured;
            using var tiles = new GraphicsBuffer(target, input.tiles.Count, tileStride);
            using var presses = new GraphicsBuffer(target, shape.presses.Length, pressStride);
            using var occluders = new GraphicsBuffer(target, input.occluders.Length, rangeStride);
            using var segments = new GraphicsBuffer(target, input.segments.Count, segmentStride);
            using var samples = new GraphicsBuffer(target, sampleCount, sizeof(float));
            using var offsets = new GraphicsBuffer(target, cellCount, rangeStride);
            using var counts = new GraphicsBuffer(target, 2, sizeof(uint));
            tiles.SetData(input.tiles);
            presses.SetData(shape.presses);
            occluders.SetData(input.occluders);
            segments.SetData(input.segments);
            counts.SetData(new uint[2]);

            // Each canvas can be waiting on a different readback. Bind all shared shader
            // state again before emitting, including the physical spacing of this bake.
            void BindField(int kernel)
            {
                shader.SetFloat("_Step", input.step);
                shader.SetVector("_Shape", shape.parameters);
                shader.SetBuffer(kernel, "_Presses", presses);
                shader.SetFloat("_PressRate", ClayShape.CellRate);
                shader.SetInts("_PressOrigin", shape.origin.x, shape.origin.y, shape.origin.z);
                shader.SetInts("_PressSize", shape.size.x, shape.size.y, shape.size.z);
                shader.SetFloat("_Blend", input.blend);
                shader.SetFloat("_Reach", input.reach);
                shader.SetBuffer(kernel, "_Tiles", tiles);
                shader.SetBuffer(kernel, "_Segments", segments);
            }

            BindField(sample);
            shader.SetBuffer(sample, "_SamplesOut", samples);
            shader.Dispatch(sample, (grid * grid * grid + 63) / 64, count, 1);
            int groups = (cells * cells * cells + 63) / 64;
            shader.SetBuffer(allocate, "_Samples", samples);
            shader.SetBuffer(allocate, "_OffsetsOut", offsets);
            shader.SetBuffer(allocate, "_Counts", counts);
            shader.Dispatch(allocate, groups, count, 1);

            // Only the two sizes are needed to allocate the output mesh.
            var request = await AsyncGPUReadback.RequestAsync(counts);
            token.ThrowIfCancellationRequested();
            if (request.hasError) { throw new InvalidOperationException("Clay count readback failed."); }
            int vertices = request.GetData<int>()[0], indices = request.GetData<int>()[1];
            // A fully removed solid still needs a published result to hide its sources.
            if (vertices == 0 && indices == 0 && input.hasCuts)
            {
                return new Mesh { name = "Carved away", hideFlags = HideFlags.HideAndDontSave };
            }
            if (vertices * 44L + indices * 4L > 128 * 1024 * 1024)
            {
                throw new GridLimit("Clay GPU output exceeds the mesh budget.");
            }
            if (vertices <= 0 || indices <= 0 || indices % 6 != 0)
            {
                throw new InvalidOperationException($"Invalid Clay GPU output size ({vertices}, {indices}).");
            }

            var mesh = new Mesh { name = "Clay GPU", hideFlags = HideFlags.HideAndDontSave };
            try
            {
                mesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
                mesh.indexBufferTarget |= GraphicsBuffer.Target.Raw;
                mesh.SetVertexBufferParams(vertices,
                    new VertexAttributeDescriptor(VertexAttribute.Position),
                    new VertexAttributeDescriptor(VertexAttribute.Normal),
                    new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4),
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 4));
                mesh.SetIndexBufferParams(indices, IndexFormat.UInt32);
                mesh.subMeshCount = 1;
                mesh.SetSubMesh(0, new SubMeshDescriptor(0, indices)
                {
                    bounds = input.bounds, vertexCount = vertices
                }, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
                mesh.bounds = input.bounds;
                mesh.UploadMeshData(true);
                using var vb = mesh.GetVertexBuffer(0);
                using var ib = mesh.GetIndexBuffer();
                BindField(emit);
                shader.SetBuffer(emit, "_Samples", samples);
                shader.SetBuffer(emit, "_Occluders", occluders);
                shader.SetFloat("_AoBucketSize", input.aoBucketSize);
                shader.SetInts("_AoOrigin", input.aoOrigin.x, input.aoOrigin.y, input.aoOrigin.z);
                shader.SetInts("_AoSize", input.aoSize.x, input.aoSize.y, input.aoSize.z);
                shader.SetBuffer(emit, "_Offsets", offsets);
                shader.SetBuffer(emit, "_Vertices", vb);
                shader.SetBuffer(emit, "_Indices", ib);
                shader.Dispatch(emit, groups, count, 1);

                // Use the completion readback to check the first triangle before
                // hiding source strokes. Allocation counts can be correct even if
                // every cell emitted to offset zero. Each face uses distinct cells.
                var completion = await AsyncGPUReadback.RequestAsync(ib, 3 * sizeof(uint), 0);
                token.ThrowIfCancellationRequested();
                if (completion.hasError) { throw new InvalidOperationException("Clay mesh write failed."); }
                var tri = completion.GetData<uint>();
                if (tri[0] >= vertices || tri[1] >= vertices || tri[2] >= vertices ||
                    tri[0] == tri[1] || tri[1] == tri[2] || tri[2] == tri[0])
                {
                    ClayFusion.ReleaseMesh(mesh);
                    return null;
                }
                return mesh;
            }
            catch
            {
                ClayFusion.ReleaseMesh(mesh);
                throw;
            }
        }
    }
}
