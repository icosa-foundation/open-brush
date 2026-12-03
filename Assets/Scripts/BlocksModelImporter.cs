// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.IO;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using com.google.apps.peltzer.client.serialization;
using UnityEngine;
using UnityEngine.Rendering;

namespace TiltBrush
{
    internal static class BlocksModelImporter
    {
        // Native material IDs and RGB values from Open Blocks MaterialRegistry.rawColors.
        private static readonly int[] Palette = {
            0xba68c8, 0x9c27b0, 0x673ab7, 0x80deea, 0x00bcd4, 0x039be5,
            0xf8bbd0, 0xf06292, 0xf44336, 0x8bc34a, 0x4caf50, 0x009688,
            0xffeb3b, 0xff9800, 0xff5722, 0xcfd8dc, 0x78909c, 0x455a64,
            0xffcc88, 0xdd9944, 0x795548, 0xffffff, 0x9e9e9e, 0x1a1a1a
        };

        internal static PeltzerFile Read(byte[] bytes)
        {
            var reader = new PolySerializer();
            reader.SetupForReading(bytes, 0, bytes.Length);
            return new PeltzerFile(reader);
        }

        internal static byte[] Write(PeltzerFile document)
        {
            var writer = new PolySerializer();
            writer.SetupForWriting(document.GetSerializedSizeEstimate());
            document.Serialize(writer, includeDisplayRotation: true);
            writer.FinishWriting();
            return writer.ToByteArray();
        }

        internal static GameObject Import(PeltzerFile document, string name)
        {
            var colors = document.materials.ToDictionary(m => m.materialId, m => m.color);
            if (document.meshes.Count == 0) throw new InvalidDataException("The Blocks model is empty.");

            // Blocks centers model.obj on the mean mesh offset. Match that origin at import.
            var origin = Vector3.zero;
            foreach (var mesh in document.meshes) origin += mesh.offset;
            origin /= document.meshes.Count;
            var basic = ModelCatalog.m_Instance.m_VoxLoaderStandardMaterial;
            var materials = new[] { basic, FindMaterial("BlocksGlass", basic), FindMaterial("BlocksGem", basic) };
            var root = new GameObject(name);
            try
            {
                for (int i = 0; i < document.meshes.Count; ++i)
                {
                    var source = document.meshes[i];
                    if (source.faceCount == 0) continue;
                    var part = new GameObject($"Mesh {source.id}");
                    part.transform.SetParent(root.transform, false);
                    part.transform.localPosition = (source.offset - origin) * App.METERS_TO_UNITS;
                    part.transform.localRotation = source.rotation;
                    var filter = part.AddComponent<MeshFilter>();
                    var mesh = new Mesh { name = part.name };
                    filter.sharedMesh = mesh;
                    var partInfo = part.AddComponent<BlocksMeshPart>();
                    partInfo.DocumentIndex = i;
                    partInfo.OriginalMesh = mesh;
                    var slots = FillMesh(mesh, source, colors);
                    part.AddComponent<MeshRenderer>().sharedMaterials = slots.Select(i => materials[i]).ToArray();
                    var collider = part.AddComponent<BoxCollider>();
                    collider.center = mesh.bounds.center;
                    collider.size = mesh.bounds.size;
                }
                if (root.transform.childCount == 0) throw new InvalidDataException("The Blocks model has no faces.");
                return root;
            }
            catch
            {
                foreach (var filter in root.GetComponentsInChildren<MeshFilter>())
                    Object.Destroy(filter.sharedMesh);
                Object.Destroy(root);
                throw;
            }
        }

        private static Material FindMaterial(string name, Material fallback)
        {
            foreach (var entry in BrushCatalog.m_Instance.m_BlocksMaterials)
            {
                if (entry.brushDescriptor.m_DurableName == name) return entry.brushDescriptor.Material;
            }
            return fallback;
        }

        // Each polygon owns its render vertices so adjacent faces can have distinct colors and normals.
        internal static int[] FillMesh(Mesh mesh, MMesh source, Dictionary<int, int> colors)
        {
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var vertexColors = new List<Color32>();
            var triangles = new[] { new List<int>(), new List<int>(), new List<int>() };
            var indices = new Dictionary<int, int>();
            foreach (var face in source.GetFaces())
            {
                int id = face.properties.materialId;
                int slot = id == Palette.Length ? 1 : id == Palette.Length + 1 ? 2 : 0;
                int rgb = (uint)id < Palette.Length ? Palette[id] : colors.GetValueOrDefault(id, 0xffffff);
                if (slot != 0) rgb = 0xffffff;
                var color = new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
                indices.Clear();
                foreach (int vertex in face.vertexIds)
                {
                    indices[vertex] = positions.Count;
                    positions.Add(source.VertexPositionInMeshCoords(vertex) * App.METERS_TO_UNITS);
                    normals.Add(face.normal);
                    vertexColors.Add(color);
                }
                foreach (var triangle in face.GetTriangulation(source))
                {
                    triangles[slot].Add(indices[triangle.vertId0]);
                    triangles[slot].Add(indices[triangle.vertId1]);
                    triangles[slot].Add(indices[triangle.vertId2]);
                }
            }

            int[] slots = Enumerable.Range(0, triangles.Length).Where(i => triangles[i].Count > 0).ToArray();
            if (slots.Length == 0) throw new InvalidDataException($"Mesh {source.id} contains no triangles.");
            mesh.indexFormat = positions.Count > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(positions);
            mesh.SetNormals(normals);
            mesh.SetColors(vertexColors);
            mesh.subMeshCount = slots.Length;
            for (int i = 0; i < slots.Length; ++i) mesh.SetTriangles(triangles[slots[i]], i, false);
            mesh.RecalculateBounds();
            return slots;
        }
    }
}
