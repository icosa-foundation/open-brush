// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System;
using System.IO;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using com.google.apps.peltzer.client.serialization;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace TiltBrush
{
    internal static class BlocksModelImporter
    {
        internal const string ObjCoordinateRoot = "Blocks OBJ coordinates";
        // Native material IDs and RGB values from Open Blocks MaterialRegistry.rawColors.
        private static readonly int[] Palette = {
            0xba68c8, 0x9c27b0, 0x673ab7, 0x80deea, 0x00bcd4, 0x039be5,
            0xf8bbd0, 0xf06292, 0xf44336, 0x8bc34a, 0x4caf50, 0x009688,
            0xffeb3b, 0xff9800, 0xff5722, 0xcfd8dc, 0x78909c, 0x455a64,
            0xffcc88, 0xdd9944, 0x795548, 0xffffff, 0x9e9e9e, 0x1a1a1a
        };

        internal static int MaterialSlot(int id) => id == Palette.Length ? 1 : id == Palette.Length + 1 ? 2 : 0;

        internal static bool IsNativeMaterial(int id) => (uint)id < Palette.Length + 2;

        private static int FaceRgb(int id, int customRgb) => (uint)id < Palette.Length ? Palette[id] :
            MaterialSlot(id) == 0 ? customRgb : 0xffffff;

        internal static Color32 FaceColor(PeltzerFile document, Face face)
        {
            int id = face.properties.materialId;
            int rgb = FaceRgb(id, document.materials.Find(m => m.materialId == id)?.color ?? 0xffffff);
            return new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
        }

        internal static PeltzerMaterial PaintMaterial(PeltzerFile document, Color32 color)
        {
            int rgb = (color.r << 16) | (color.g << 8) | color.b;
            int id = Array.IndexOf(Palette, rgb);
            if (id >= 0) return document.materials.Find(m => m.materialId == id) ?? new PeltzerMaterial(id, rgb);
            // Reserve the native palette and special materials. Store arbitrary Open Brush RGB
            // colors in the native file's material table, which travels with the sketch.
            var existing = document.materials.Find(m => m.materialId >= 32 && m.color == rgb);
            if (existing != null) return existing;
            var used = new HashSet<int>(document.materials.Select(m => m.materialId));
            foreach (var mesh in document.meshes)
                foreach (var face in mesh.GetFaces()) used.Add(face.properties.materialId);
            id = 32;
            while (used.Contains(id)) ++id;
            return new PeltzerMaterial(id, rgb);
        }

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

        internal static GameObject Import(PeltzerFile document, string name, bool matchObjCoordinates = false)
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
                var parts = root.transform;
                if (matchObjCoordinates)
                {
                    // Blocks reflects X when writing the legacy OBJ. Keep that placement
                    // while retaining the original vertices, normals and winding in the document.
                    parts = new GameObject(ObjCoordinateRoot).transform;
                    parts.SetParent(root.transform, false);
                    parts.localScale = new Vector3(-1, 1, 1);
                }
                bool imported = false;
                for (int i = 0; i < document.meshes.Count; ++i)
                {
                    var source = document.meshes[i];
                    if (source.faceCount == 0) continue;
                    var part = new GameObject($"Mesh {source.id}");
                    part.transform.SetParent(parts, false);
                    part.transform.localPosition = (source.offset - origin) * App.METERS_TO_UNITS;
                    part.transform.localRotation = source.rotation;
                    var filter = part.AddComponent<MeshFilter>();
                    var mesh = new Mesh { name = part.name };
                    filter.sharedMesh = mesh;
                    var partInfo = part.AddComponent<BlocksMeshPart>();
                    partInfo.DocumentIndex = i;
                    partInfo.OriginalMesh = mesh;
                    var slots = FillMesh(mesh, source, colors);
                    partInfo.MaterialSlots = slots;
                    part.AddComponent<MeshRenderer>().sharedMaterials = slots.Select(i => materials[i]).ToArray();
                    var collider = part.AddComponent<BoxCollider>();
                    collider.center = mesh.bounds.center;
                    collider.size = mesh.bounds.size;
                    imported = true;
                }
                if (!imported) throw new InvalidDataException("The Blocks model has no faces.");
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

        internal static Material SlotMaterial(int slot)
        {
            var basic = ModelCatalog.m_Instance.m_VoxLoaderStandardMaterial;
            return slot == 1 ? FindMaterial("BlocksGlass", basic) :
                slot == 2 ? FindMaterial("BlocksGem", basic) : basic;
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
        internal static int[] FillMesh(Mesh mesh, MMesh source, Dictionary<int, int> colors, int[] slots = null)
        {
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var vertexColors = new List<Color32>();
            var triangles = new[] { new List<int>(), new List<int>(), new List<int>() };
            var indices = new Dictionary<int, int>();
            foreach (var face in source.GetFaces())
            {
                int id = face.properties.materialId;
                int slot = MaterialSlot(id);
                int rgb = FaceRgb(id, colors.GetValueOrDefault(id, 0xffffff));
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

            if (!triangles.Any(t => t.Count > 0)) throw new InvalidDataException($"Mesh {source.id} contains no triangles.");
            // Paint can turn a glass or gem face opaque. Keep the renderer's slot indices stable.
            slots ??= Enumerable.Range(0, triangles.Length).Where(i => i == 0 || triangles[i].Count > 0).ToArray();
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
