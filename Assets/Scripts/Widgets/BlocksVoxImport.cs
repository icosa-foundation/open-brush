// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using com.google.apps.peltzer.client.serialization;
using UnityEngine;

namespace TiltBrush
{
    internal static class BlocksVoxImport
    {
        internal static IEnumerable<(MMesh Mesh, Matrix4x4 Pose)> Convert(RuntimeVoxDocument source,
            PeltzerFile destination, HashSet<int> reserved)
        {
            // A lifted region is missing from the live grid. Resolve it on a copy, as for VOX export.
            if (source.FloatingSelection.HasValue) source = source.CreateFinalizedCopy();

            var builder = new VoxMeshBuilder();
            var materials = new int[source.Palette.Length];
            Array.Fill(materials, -1);
            foreach (var (model, cells) in source.FaceConnectedRegions())
            {
                if (destination.meshes.Count >= SerializationConsts.MAX_MESHES_PER_FILE)
                    throw new InvalidOperationException("Too many disconnected pieces for a Blocks model.");

                var min = Vector3Int.one * int.MaxValue;
                var max = Vector3Int.one * int.MinValue;
                foreach (var cell in cells)
                {
                    min = Vector3Int.Min(min, cell.Key);
                    max = Vector3Int.Max(max, cell.Key);
                    int slot = cell.Value - 1;
                    if (materials[slot] < 0)
                        materials[slot] = MaterialId(source, cell.Value, destination, reserved);
                }

                var surface = new Surface();
                builder.VisitSurface(cells, min, max, source.Palette, materials, surface.AddQuad);
                yield return (surface.Build(), VoxMeshBuilder.GetModelTransform(model).ToMatrix4x4());
            }
        }

        private static int MaterialId(RuntimeVoxDocument source, byte index, PeltzerFile destination,
            HashSet<int> reserved)
        {
            Color32 color = source.Palette[index - 1];
            PeltzerFinish? finish = null;
            if (source.Materials.TryGetValue(index, out var material))
            {
                var values = VoxMaterialAdapter.Read(material);
                float opacity = values.Transparent ? values.Opacity * color.a / 255f : 1f;
                finish = new PeltzerFinish(false, values.Transparent, values.Metallic, values.Smoothness, opacity);
            }
            var paint = BlocksModelImporter.PaintMaterial(destination, color, reserved, finish: finish);
            if (reserved.Add(paint.materialId)) destination.materials.Add(paint);
            return paint.materialId;
        }

        private sealed class Surface
        {
            private readonly List<(Vector3Int Origin, Vector3Int U, Vector3Int V, int Material)> m_Quads = new();
            private readonly Dictionary<Vector3Int, int> m_Corners = new();
            private readonly List<Vector3> m_Vertices = new();
            private readonly List<List<int>> m_Faces = new();
            private readonly List<FaceProperties> m_Properties = new();

            internal void AddQuad(Vector3Int origin, int axis, int width, int height, bool positive, int material)
            {
                if (m_Quads.Count >= SerializationConsts.MAX_FACES_PER_MESH)
                    throw new InvalidOperationException("A voxel region has too many faces for a Blocks mesh.");

                var u = Vector3Int.zero;
                var v = Vector3Int.zero;
                u[(axis + 1) % 3] = width;
                v[(axis + 2) % 3] = height;
                if (!positive) (u, v) = (v, u);
                m_Quads.Add((origin, u, v, material));
                Corner(origin);
                Corner(origin + u);
                Corner(origin + u + v);
                Corner(origin + v);
            }

            private void Corner(Vector3Int point)
            {
                // The VOX renderer centres each cell on an integer position.
                if (m_Corners.TryAdd(point, m_Vertices.Count))
                    m_Vertices.Add((Vector3)point - Vector3.one * .5f);
            }

            private void Edge(List<int> loop, Vector3Int start, Vector3Int delta)
            {
                // A long rectangle can meet several short ones. Include their endpoints in
                // both loops so edits share actual edges without subdividing every voxel.
                int length = Math.Abs(delta.x + delta.y + delta.z);
                var step = delta / length;
                for (int i = 0; i < length; ++i, start += step)
                    if (m_Corners.TryGetValue(start, out int id)) loop.Add(id);
            }

            internal MMesh Build()
            {
                foreach (var (origin, u, v, material) in m_Quads)
                {
                    var loop = new List<int>(4);
                    Edge(loop, origin, u);
                    Edge(loop, origin + u, v);
                    Edge(loop, origin + u + v, -u);
                    Edge(loop, origin + v, -v);
                    var properties = new FaceProperties(material);
                    if (loop.Count <= SerializationConsts.MAX_VERTICES_PER_FACE)
                    {
                        m_Faces.Add(loop);
                        m_Properties.Add(properties);
                        continue;
                    }

                    // A long, highly segmented boundary may exceed the Blocks face limit.
                    // A centre fan retains every shared edge and avoids collinear triangles.
                    int center = m_Vertices.Count;
                    m_Vertices.Add(m_Vertices[loop[0]] + (Vector3)(u + v) * .5f);
                    for (int i = 0; i < loop.Count; ++i)
                    {
                        m_Faces.Add(new List<int> { center, loop[i], loop[(i + 1) % loop.Count] });
                        m_Properties.Add(properties);
                    }
                }
                return new MMesh(0, Vector3.zero, Quaternion.identity, m_Vertices, m_Faces, m_Properties);
            }
        }
    }
}
