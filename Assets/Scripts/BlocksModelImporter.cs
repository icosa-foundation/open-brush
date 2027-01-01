// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System;
using System.IO;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using com.google.apps.peltzer.client.model.render;
using com.google.apps.peltzer.client.serialization;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace TiltBrush
{
    // Values match the three built-in mesh renderer slots.
    internal enum BlocksMaterialChoice { Color = 0, Glass = 1, Gem = 2 }

    internal static class BlocksModelImporter
    {
        internal const string ObjCoordinateRoot = "Blocks OBJ coordinates";
        // Native material IDs and RGB values from Open Blocks MaterialRegistry.rawColors.
        // Slots 0..2 are shared native shaders. Higher slots are document-local
        // finish IDs. Plain RGB paints still batch together in slot zero.
        internal static int MaterialSlot(int id, Dictionary<int, PeltzerMaterial> palette)
        {
            if (id == PeltzerMaterial.PaletteSize) return 1;
            if (id == PeltzerMaterial.PaletteSize + 1) return 2;
            return id >= 32 && palette.TryGetValue(id, out var entry) && entry.finish.HasValue ? id : 0;
        }

        internal static bool NeedsShell(PeltzerFinish? finish) =>
            finish is { } value && value.Transparent && value.TwoSided && value.Opacity < 1f;

        private static bool NeedsShell(int slot, Dictionary<int, PeltzerMaterial> palette) =>
            slot >= 32 && palette.TryGetValue(slot, out var entry) && NeedsShell(entry.finish);

        internal static void UpdateShell(BlocksMeshPart part, int[] slots, Dictionary<int, PeltzerMaterial> palette)
        {
            bool[] translucent = null;
            for (int i = 0; i < slots.Length; ++i)
            {
                if (!NeedsShell(slots[i], palette)) continue;
                translucent ??= new bool[slots.Length];
                translucent[i] = true;
            }
            TransparentShell.Set(part.GetComponent<MeshFilter>(), translucent != null, translucent);
        }

        // Open Blocks' OBJ dissolve factor for renderers without the additive Glass and Gem shaders.
        internal const float NativeTranslucentOpacity = 0.4f;

        internal static EditableModelMaterialData Settings(PeltzerFinish finish) => new()
        {
            Unlit = finish.Unlit, Transparent = finish.Transparent, TwoSided = finish.TwoSided, Opacity = finish.Opacity,
            Metallic = finish.Metallic, Smoothness = finish.Smoothness
        };

        internal static Material ResolveMaterial(int slot, Dictionary<int, PeltzerMaterial> palette, Model owner)
        {
            if (slot < 32) return SlotMaterial(slot);
            var entry = palette[slot];
            var finish = entry.finish.Value;
            var key = (entry.color, finish);
            var cache = owner.BlocksFinishes ??= new();
            if (cache.TryGetValue(key, out var material)) return material;
            var settings = Settings(finish);
            material = MeshEditing.EditableModelMaterialRenderer.Create(settings, VertexColor(slot, entry.color));
            material.name = $"Blocks finish {slot}";
            owner.TakeGeneratedMaterialOwnership(material);
            cache.Add(key, material);
            return material;
        }

        internal static bool IsNativeMaterial(int id) => (uint)id < PeltzerMaterial.PaletteSize + 2;

        private static int FaceRgb(int id, int customRgb) => (uint)id < PeltzerMaterial.PaletteSize ? PeltzerMaterial.PaletteRgb(id) :
            IsNativeMaterial(id) ? 0xffffff : customRgb;

        internal static Color32 FaceColor(PeltzerFile document, Face face)
        {
            int id = face.properties.materialId;
            return VertexColor(id, document.materials.Find(m => m.materialId == id)?.color ?? 0xffffff);
        }

        private static Color32 VertexColor(int id, int customRgb)
        {
            int rgb = FaceRgb(id, customRgb);
            return new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
        }

        internal static HashSet<int> ReservedMaterialIds(PeltzerFile document)
        {
            var ids = new HashSet<int>(document.materials.Select(m => m.materialId));
            foreach (var mesh in document.meshes)
                foreach (var face in mesh.GetFaces()) ids.Add(face.properties.materialId);
            return ids;
        }

        // While editing an imported mesh, previews need a collision-free ID in
        // that mesh's table. Restore the exact layer entry on adoption, even when
        // several swatches have identical values.
        private sealed class ImportedPaint : PeltzerMaterial
        {
            internal readonly PeltzerMaterial LayerEntry;

            internal ImportedPaint(int id, PeltzerMaterial entry) : base(id, entry.color, entry.finish)
            {
                LayerEntry = entry;
            }
        }

        // Import entries in table order. Distinct materials can have identical values.
        // A custom default only takes over a slot in a new, empty destination.
        internal static Func<Face, int> MaterialMap(PeltzerFile source, PeltzerFile destination,
            HashSet<int> reserved)
        {
            var mapped = new Dictionary<int, int>();
            bool empty = destination.meshes.Count == 0 && destination.materials.Count == 0;
            foreach (var entry in source.materials)
            {
                if (entry.materialId < 32) continue;
                int id = entry.materialId;
                if (entry is ImportedPaint paint && destination.materials.Contains(paint.LayerEntry))
                    id = paint.LayerEntry.materialId;
                else if (!destination.materials.Contains(entry))
                {
                    if (reserved.Contains(id)) id = NextMaterialId(reserved);
                    destination.materials.Add(new PeltzerMaterial(id, entry.color, entry.finish)
                    {
                        replacesSwatch = empty ? entry.replacesSwatch : null
                    });
                    reserved.Add(id);
                }
                mapped.Add(entry.materialId, id);
            }
            return face =>
            {
                int old = face.properties.materialId;
                if (mapped.TryGetValue(old, out int id)) return id;
                var material = IsNativeMaterial(old) && !destination.materials.Exists(m => m.replacesSwatch == old)
                    ? source.materials.Find(m => m.materialId == old) ?? new PeltzerMaterial(old, FaceRgb(old, 0xffffff))
                    : PaintMaterial(destination, FaceColor(source, face), reserved);
                id = material.materialId;
                if (!destination.materials.Exists(m => m.materialId == id)) destination.materials.Add(material);
                reserved.Add(id);
                mapped.Add(old, id);
                return id;
            };
        }

        // Imported colours have no layer identity. Only imports and colour-shifted
        // copies resolve materials by value instead of painting the selected ID.
        internal static PeltzerMaterial PaintMaterial(PeltzerFile document, Color32 color,
            HashSet<int> reserved = null, PeltzerFinish? finish = null) =>
            ResolveColor(document, color, ref reserved, finish);

        internal static PeltzerMaterial PaintMaterial(PeltzerFile document, Color32 color,
            ref HashSet<int> reserved, PeltzerMaterial selected)
        {
            if (selected == null) return ResolveColor(document, color, ref reserved, null);
            int id = selected.materialId;
            if (id == PeltzerMaterial.PaletteSize || id == PeltzerMaterial.PaletteSize + 1)
                return selected;
            // Opacity belongs to the finish. The pointer tint's alpha is irrelevant.
            if (selected.color != ((color.r << 16) | (color.g << 8) | color.b) ||
                (id < 32 && document.materials.Exists(m => m.replacesSwatch == id)))
                return ResolveColor(document, color, ref reserved, selected.finish);

            if (id < 32 || document.materials.Contains(selected)) return selected;
            var local = document.materials.Find(m => m is ImportedPaint p && p.LayerEntry == selected);
            if (local != null) return local;
            reserved ??= ReservedMaterialIds(document);
            return new ImportedPaint(NextMaterialId(reserved), selected);
        }

        private static PeltzerMaterial ResolveColor(PeltzerFile document, Color32 color,
            ref HashSet<int> reserved, PeltzerFinish? finish)
        {
            int rgb = (color.r << 16) | (color.g << 8) | color.b;
            int id = finish.HasValue ? -1 : PeltzerMaterial.PaletteId(rgb);
            if (id >= 0 && !document.materials.Exists(m => m.replacesSwatch == id)) return document.materials.Find(m => m.materialId == id) ?? new PeltzerMaterial(id, rgb);
            // Reserve the native palette and special materials. Store arbitrary Open Brush RGB
            // colors in the native file's material table, which travels with the sketch.
            var existing = document.materials.Find(m => m.materialId >= 32 && m.color == rgb && m.finish.Equals(finish));
            if (existing != null) return existing;
            reserved ??= ReservedMaterialIds(document);
            return new PeltzerMaterial(NextMaterialId(reserved), rgb, finish);
        }

        internal static int NextMaterialId(HashSet<int> reserved)
        {
            int id = 32;
            while (reserved.Contains(id)) ++id;
            return id;
        }

        // Allocate from a snapshot of the destination, including erased slots.
        // Normally IDs can just follow the maximum. Imported IDs can be as high
        // as int.MaxValue, so leave room for an entire document before doing so.
        internal static IdAllocator MeshIds(PeltzerFile document) => new IdAllocator(document, m => m.id);
        internal static IdAllocator GroupIds(PeltzerFile document) => new IdAllocator(document, m => m.groupId);

        internal sealed class IdAllocator
        {
            private readonly HashSet<int> m_Reserved;
            private int m_Next = 1;

            internal IdAllocator(PeltzerFile document, Func<MMesh, int> id)
            {
                int max = 0;
                foreach (var mesh in document.meshes) max = Math.Max(max, id(mesh));
                if (max < int.MaxValue - SerializationConsts.MAX_MESHES_PER_FILE)
                    m_Next = max + 1;
                else
                    m_Reserved = new HashSet<int>(document.meshes.Select(id));
            }

            internal int Next()
            {
                while (m_Reserved != null && m_Reserved.Contains(m_Next)) m_Next++;
                return m_Next++;
            }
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

        internal static GameObject Import(PeltzerFile document, string name, Model owner, bool matchObjCoordinates = false)
        {
            var colors = document.materials.ToDictionary(m => m.materialId);
            if (document.meshes.Count == 0) throw new InvalidDataException("The Blocks model is empty.");

            var origin = document.GetModelOrigin();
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
                var buffers = new MeshBuffers();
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
                    var slots = FillMesh(mesh, source, colors, buffers: buffers);
                    partInfo.MaterialSlots = slots;
                    part.AddComponent<MeshRenderer>().sharedMaterials = slots.Select(i => ResolveMaterial(i, colors, owner)).ToArray();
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

        // Unity copies the uploaded data. One builder can serve every part of a
        // document or every sample of a gesture without sharing state across tools.
        internal sealed class MeshBuffers
        {
            internal readonly List<Vector3> Positions = new();
            internal readonly List<Vector3> Normals = new();
            internal readonly List<Color32> Colors = new();
            internal readonly List<int> Empty = new();
            internal readonly Dictionary<int, List<int>> Triangles = new() { [0] = new() };
            internal readonly Dictionary<int, int> Indices = new();
            internal readonly List<Vertex> Border = new();
            internal readonly List<Triangle> FaceTriangles = new();
        }

        // FillMesh emits one contiguous vertex range per face. Glass and gem
        // transitions need new submesh indices and go through the normal rebuild.
        internal static bool TryRepaint(Mesh mesh, MMesh before, MMesh after, PeltzerFile previous, PeltzerFile document)
        {
            var palette = document.materials.ToDictionary(m => m.materialId);
            var oldPalette = previous.materials == document.materials ? palette :
                previous.materials.ToDictionary(m => m.materialId);
            using var pooled = UnityEngine.Pool.ListPool<Color32>.Get(out var colors);
            var oldFaces = before.GetFaces().GetEnumerator();
            foreach (var face in after.GetFaces())
            {
                int id = face.properties.materialId;
                // Changing colors in the source alone would leave the display copy stale.
                int slot = MaterialSlot(id, palette);
                if (NeedsShell(slot, palette) || !oldFaces.MoveNext() || oldFaces.Current.vertexIds != face.vertexIds ||
                    !oldFaces.Current.normal.Equals(face.normal) ||
                    MaterialSlot(oldFaces.Current.properties.materialId, oldPalette) != slot) return false;
                var color = slot >= 32 ? new Color32(255, 255, 255, 255)
                    : VertexColor(id, palette.GetValueOrDefault(id)?.color ?? 0xffffff);
                for (int i = 0; i < face.vertexIds.Count; i++) colors.Add(color);
            }
            if (colors.Count != mesh.vertexCount) return false;
            mesh.SetColors(colors);
            return true;
        }

        // Each polygon owns its render vertices so adjacent faces can have distinct colors and normals.
        internal static int[] FillMesh(Mesh mesh, MMesh source, Dictionary<int, PeltzerMaterial> colors, int[] slots = null,
            MeshBuffers buffers = null, HashSet<int> faceIds = null, bool exclude = false,
            bool preview = false, bool translucentPlacement = false)
        {
            buffers ??= new MeshBuffers();
            var positions = buffers.Positions;
            var normals = buffers.Normals;
            var vertexColors = buffers.Colors;
            var triangles = buffers.Triangles;
            var indices = buffers.Indices;
            var border = buffers.Border;
            border.Clear();
            positions.Clear();
            normals.Clear();
            vertexColors.Clear();
            foreach (var list in triangles.Values) list.Clear();
            // A local preview can upload just the changed IDs without walking
            // the full mesh. Deleted faces disappear from the patch on a weld.
            var all = source.GetFaces().GetEnumerator();
            var selected = faceIds?.GetEnumerator() ?? default;
            bool subset = faceIds != null && !exclude;
            while (subset ? selected.MoveNext() : all.MoveNext())
            {
                Face face;
                if (subset)
                {
                    if (!source.TryGetFace(selected.Current, out face)) continue;
                }
                else
                {
                    face = all.Current;
                    if (exclude && faceIds?.Contains(face.id) == true) continue;
                }
                int id = face.properties.materialId;
                int slot = MaterialSlot(id, colors);
                if (!triangles.TryGetValue(slot, out var output)) triangles[slot] = output = new();
                var color = slot >= 32 ? new Color32(255, 255, 255, 255)
                    : VertexColor(id, colors.GetValueOrDefault(id)?.color ?? 0xffffff);
                int start = positions.Count;
                var loop = face.vertexIds;
                indices.Clear();
                for (int i = 0; i < loop.Count; ++i)
                {
                    var vertex = source.GetVertex(loop[i]);
                    if (loop.Count != 3)
                    {
                        indices[loop[i]] = positions.Count;
                        border.Add(vertex);
                    }
                    positions.Add(vertex.loc * App.METERS_TO_UNITS);
                    normals.Add(face.normal);
                    vertexColors.Add(color);
                }
                if (loop.Count == 3)
                {
                    output.Add(start + 2);
                    output.Add(start);
                    output.Add(start + 1);
                    continue;
                }
                FaceTriangulator.Triangulate(border, buffers.FaceTriangles);
                border.Clear();
                foreach (var triangle in buffers.FaceTriangles)
                {
                    output.Add(indices[triangle.vertId0]);
                    output.Add(indices[triangle.vertId1]);
                    output.Add(indices[triangle.vertId2]);
                }
            }

            if (subset && positions.Count == 0)
            {
                mesh.Clear();
                return slots;
            }
            if (!triangles.Values.Any(t => t.Count > 0)) throw new InvalidDataException($"Mesh {source.id} contains no triangles.");
            // Paint can turn a glass or gem face opaque. Keep the renderer's slot indices stable.
            slots ??= triangles.Keys.Where(i => i == 0 || triangles[i].Count > 0).OrderBy(i => i).ToArray();
            // Tool previews are transient. Reuse their working buffers instead of copying a mesh per frame.
            if (preview)
            {
                indices.Clear();
                foreach (int slot in slots)
                {
                    if ((translucentPlacement || NeedsShell(slot, colors)) && triangles.TryGetValue(slot, out var faces))
                        TransparentShell.AddInterior(faces, positions, normals, vertexColors, indices);
                }
            }
            mesh.indexFormat = positions.Count > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(positions);
            mesh.SetNormals(normals);
            mesh.SetColors(vertexColors);
            mesh.subMeshCount = slots.Length;
            for (int i = 0; i < slots.Length; ++i) mesh.SetTriangles(
                triangles.TryGetValue(slots[i], out var indicesForSlot) ? indicesForSlot : buffers.Empty, i, false);
            mesh.RecalculateBounds();
            return slots;
        }
    }
}
