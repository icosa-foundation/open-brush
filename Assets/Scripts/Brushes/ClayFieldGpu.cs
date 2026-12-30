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
            public int stroke, partition;
            public uint color;
        }

        sealed class GpuInput
        {
            public readonly List<GpuTile> tiles = new();
            public readonly List<GpuSegment> segments = new();
            public Bounds bounds;
            public float step, blend, reach;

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
                Append(field, field.m_Index[key], 0);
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
                        Append(field, field.m_Occluders[pair.Key], i);
                    }
                    Vector3Int p = pair.Key - aoOrigin;
                    occluders[p.x + aoSize.x * (p.y + aoSize.y * p.z)] = new Vector2Int(first, segments.Count);
                }
            }

            void Append(ClayField field, List<Capsule> bucket, int partition)
            {
                // Bound the duplicated input and avoid dispatching unbounded work on dense sketches.
                if (segments.Count + bucket.Count > 262144)
                {
                    throw new GridLimit("Clay GPU candidate budget exceeded.");
                }
                foreach (var cap in bucket)
                {
                    Color32 c = field.m_Strokes[cap.stroke].color;
                    segments.Add(new GpuSegment
                    {
                        a = cap.a, radius = cap.radius, axis = cap.axis, deltaRadius = cap.deltaRadius,
                        inverseLengthSquared = cap.inverseLengthSquared,
                        stroke = cap.stroke, partition = partition,
                        color = (uint)(c.r | c.g << 8 | c.b << 16 | c.a << 24)
                    });
                }
            }
        }

        internal static bool SupportsGpu =>
            SystemInfo.supportsComputeShaders && SystemInfo.supportsAsyncGPUReadback &&
            SystemInfo.supports32bitsIndexBuffer;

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
                foreach (var canvas in Index(mass.strokes, mass.Blend, mass.Reach, mass.Step, token, null))
                {
                    canvas.Pack(data);
                }
                return data;
            }, token);
            token.ThrowIfCancellationRequested();

            int count = input.tiles.Count - 1; // The final range boundary is never dispatched.
            if (count <= 0) { throw new InvalidOperationException("No clay tiles."); }
            const int grid = TileCells + 2, cells = TileCells + 1;
            const GraphicsBuffer.Target target = GraphicsBuffer.Target.Structured;
            using var tiles = new GraphicsBuffer(target, input.tiles.Count, 16);
            using var occluders = new GraphicsBuffer(target, input.occluders.Length, 8);
            using var segments = new GraphicsBuffer(target, input.segments.Count, 48);
            using var samples = new GraphicsBuffer(target, count * grid * grid * grid, 4);
            using var offsets = new GraphicsBuffer(target, count * cells * cells * cells, 8);
            using var counts = new GraphicsBuffer(target, 2, 4);
            tiles.SetData(input.tiles);
            occluders.SetData(input.occluders);
            segments.SetData(input.segments);
            counts.SetData(new uint[2]);

            // Each canvas can be waiting on a different readback. Bind all shared shader
            // state again before emitting, including the physical spacing of this bake.
            void BindField(int kernel)
            {
                shader.SetFloat("_Step", input.step);
                shader.SetVector("_Shape", new ClayShape(input.step).parameters);
                shader.SetFloat("_Blend", input.blend);
                shader.SetFloat("_Reach", input.reach);
                shader.SetBuffer(kernel, "_Tiles", tiles);
                shader.SetBuffer(kernel, "_Segments", segments);
                shader.SetBuffer(kernel, "_Samples", samples);
            }

            BindField(sample);
            shader.Dispatch(sample, (grid * grid * grid + 63) / 64, count, 1);
            int groups = (cells * cells * cells + 63) / 64;
            shader.SetBuffer(allocate, "_Samples", samples);
            shader.SetBuffer(allocate, "_Offsets", offsets);
            shader.SetBuffer(allocate, "_Counts", counts);
            shader.Dispatch(allocate, groups, count, 1);

            // Read just the two sizes. Positions, normals, colours, AO and indices stay on the GPU.
            var request = await AsyncGPUReadback.RequestAsync(counts);
            token.ThrowIfCancellationRequested();
            if (request.hasError) { throw new InvalidOperationException("Clay count readback failed."); }
            int vertices = request.GetData<int>()[0], indices = request.GetData<int>()[1];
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
                shader.SetBuffer(emit, "_Occluders", occluders);
                shader.SetFloat("_AoBucketSize", input.aoBucketSize);
                shader.SetInts("_AoOrigin", input.aoOrigin.x, input.aoOrigin.y, input.aoOrigin.z);
                shader.SetInts("_AoSize", input.aoSize.x, input.aoSize.y, input.aoSize.z);
                shader.SetBuffer(emit, "_Offsets", offsets);
                shader.SetBuffer(emit, "_Vertices", vb);
                shader.SetBuffer(emit, "_Indices", ib);
                shader.Dispatch(emit, groups, count, 1);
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
