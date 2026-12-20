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
    // Like 3D Shapes' CreateEditableGeometry, rebuild polygons from triangle meshes.
    // Keep submesh boundaries and fall back to triangles for regions with holes.
    internal static class BlocksPolygonImport
    {
        internal static MMesh Convert(Mesh mesh, Material[] materials, PeltzerFile document,
            HashSet<int> reserved)
        {
            return Convert(mesh.vertices, Submeshes(mesh, materials, document, reserved))
                ?? throw new InvalidOperationException("The mesh has no usable triangles.");
        }

        private static IEnumerable<(int[], int)> Submeshes(Mesh mesh, Material[] materials,
            PeltzerFile document, HashSet<int> reserved)
        {
            for (int slot = 0; slot < mesh.subMeshCount; ++slot)
            {
                if (mesh.GetIndexCount(slot) == 0) continue;
                var material = slot < materials.Length ? materials[slot] : null;
                var color = Color.white;
                if (material != null)
                {
                    if (material.HasProperty("_BaseColor")) color = material.GetColor("_BaseColor");
                    else if (material.HasProperty("_Color")) color = material.GetColor("_Color");
                    else if (material.HasProperty("baseColorFactor")) color = material.GetColor("baseColorFactor");
                }
                var paint = BlocksModelImporter.PaintMaterial(document, color, reserved);
                if (reserved.Add(paint.materialId)) document.materials.Add(paint);
                yield return (mesh.GetTriangles(slot), paint.materialId);
            }
        }

        // Each input provides its own indices, which are remapped in place during welding.
        internal static MMesh Convert(IReadOnlyList<Vector3> points,
            IEnumerable<(int[] Triangles, int Material)> parts, bool removeBackfaces = false)
        {
            var welded = new Dictionary<Vector3, int>();
            for (int i = 0; i < points.Count; ++i) welded.TryAdd(points[i], i);

            var vertices = new List<Vector3>();
            var indices = new Dictionary<int, int>();
            var faces = new List<List<int>>();
            var properties = new List<FaceProperties>();
            var seen = removeBackfaces ? new HashSet<(int, int, int)>() : null;
            foreach (var (triangles, material) in parts)
            {
                for (int i = 0; i < triangles.Length; ++i) triangles[i] = welded[points[triangles[i]]];
                foreach (var loop in Polygons(points, triangles, seen))
                {
                    // Compact after merging so vertices inside a flat patch disappear.
                    for (int i = 0; i < loop.Count; ++i)
                    {
                        int source = loop[i];
                        if (!indices.TryGetValue(source, out int index))
                        {
                            index = vertices.Count;
                            indices.Add(source, index);
                            vertices.Add(points[source]);
                        }
                        loop[i] = index;
                    }
                    faces.Add(loop);
                    properties.Add(new FaceProperties(material));
                }
            }
            if (faces.Count == 0) return null;
            return new MMesh(0, Vector3.zero, Quaternion.identity, vertices, faces, properties);
        }

        private static IEnumerable<List<int>> Polygons(IReadOnlyList<Vector3> points, int[] triangles,
            HashSet<(int, int, int)> seen)
        {
            int count = triangles.Length / 3;
            var normals = new Vector3[count];
            var edges = new Dictionary<(int, int), int>();
            var region = new int[count];
            int At(int face, int corner) => triangles[3 * face + corner % 3];

            for (int i = 0; i < count; ++i)
            {
                // Several brushes emit the reverse of every triangle for rendering.
                // Compare welded IDs so hard normals and duplicated UV seams do not matter.
                if (seen != null)
                {
                    int x = At(i, 0), y = At(i, 1), z = At(i, 2);
                    if (x > y) (x, y) = (y, x);
                    if (y > z) (y, z) = (z, y);
                    if (x > y) (x, y) = (y, x);
                    if (!seen.Add((x, y, z))) { region[i] = -1; continue; }
                }
                var a = points[At(i, 0)];
                var cross = Vector3.Cross(points[At(i, 1)] - a, points[At(i, 2)] - a);
                float area = cross.magnitude;
                if (area == 0) { region[i] = -1; continue; }
                normals[i] = cross / area;
                for (int j = 0; j < 3; ++j)
                {
                    var edge = (At(i, j), At(i, j + 1));
                    if (!edges.TryAdd(edge, i)) edges[edge] = -1; // ambiguous adjacency
                }
            }

            bool Coplanar(int seed, int other)
            {
                var normal = normals[seed];
                if (Vector3.Dot(normal, normals[other]) < 0.999999f) return false;
                var origin = points[At(seed, 0)];
                for (int i = 0; i < 3; ++i)
                {
                    var delta = points[At(other, i)] - origin;
                    if (Mathf.Abs(Vector3.Dot(normal, delta)) > delta.magnitude * 0.00001f) return false;
                }
                return true;
            }

            var patch = new List<int>();
            var boundary = new Dictionary<int, int>();
            for (int seed = 0; seed < count; ++seed)
            {
                if (region[seed] != 0) continue;
                patch.Clear();
                boundary.Clear();
                patch.Add(seed);
                region[seed] = seed + 1;
                bool simple = true;
                int start = -1;
                for (int k = 0; k < patch.Count; ++k)
                {
                    int face = patch[k];
                    for (int j = 0; j < 3; ++j)
                    {
                        int a = At(face, j), b = At(face, j + 1);
                        if (edges[(a, b)] == face && edges.TryGetValue((b, a), out int other) &&
                            other >= 0 && (region[other] == seed + 1 ||
                            (region[other] == 0 && Coplanar(seed, other))))
                        {
                            if (region[other] == 0) { region[other] = seed + 1; patch.Add(other); }
                            continue;
                        }
                        start = a;
                        if (!boundary.TryAdd(a, b)) simple = false;
                    }
                }

                if (simple && patch.Count > 1 && boundary.Count >= 3 &&
                    boundary.Count <= SerializationConsts.MAX_VERTICES_PER_FACE)
                {
                    var loop = new List<int>(boundary.Count);
                    int current = start;
                    while (boundary.Remove(current, out int next))
                    {
                        loop.Add(current);
                        current = next;
                    }
                    if (current == start && boundary.Count == 0)
                    {
                        yield return loop;
                        continue;
                    }
                }
                foreach (int face in patch)
                    yield return new List<int> { At(face, 0), At(face, 1), At(face, 2) };
            }
        }
    }
}
