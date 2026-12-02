// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using static TiltBrush.ExportUtils;

namespace TiltBrush
{
    internal static class ExportAssimpFbx
    {
        internal static bool Export(string path, bool binary)
        {
            if (App.UserConfig.Export.HasFbxVersionOverride)
                throw new NotSupportedException("The Assimp exporter currently writes FBX 7.5. Clear the FBX version override to use it.");
            var payload = ExportCollector.GetExportPayload(
                AxisConvention.kFbxAccordingToUnity, includeLocalMediaContent: true, preserveModelHierarchy: true);
            try { return ExportPayload(payload, path, binary); }
            finally { payload.Destroy(); }
        }

        internal static bool ExportPayload(SceneStatePayload payload, string path, bool binary)
        {
            using (var scene = AssimpNative.Scene.Create())
            {
                var groups = new Dictionary<uint, int> { { 0, 0 } };
                var materials = new Dictionary<IExportableMaterial, int>();
                var names = new HashSet<string>();
                var meshes = new Dictionary<(GeometryPool, IExportableMaterial), int>();
                int Group(uint id)
                {
                    if (!groups.TryGetValue(id, out int node))
                    {
                        node = scene.AddNode($"group_{id}", 0, -1, AssimpModelReader.ToRows(Matrix4x4.identity)); groups.Add(id, node);
                    }
                    return node;
                }
                int Material(BaseMeshPayload item)
                {
                    var material = item.exportableMaterial;
                    if (materials.TryGetValue(material, out int index)) return index;
                    string name = material is AssimpImportedMaterial importedName ? importedName.OriginalName : material is DynamicExportableMaterial dynamic
                        ? $"{dynamic.Parent.m_Guid:N}_{item.MeshNamespace}_{material.DurableName}"
                        : $"{material.UniqueName:N}_{item.MeshNamespace}_{material.DurableName}";
                    name = CreateUniqueName(name, names);
                    Color color = Color.white; float metallic = 0, roughness = 1;
                    if (material.SupportsDetailedMaterialInfo)
                    {
                        if (material.ColorParams.TryGetValue("BaseColorFactor", out Color factor)) color = factor;
                        if (material.FloatParams.TryGetValue("MetallicFactor", out float metal)) metallic = metal;
                        if (material.FloatParams.TryGetValue("RoughnessFactor", out float rough)) roughness = rough;
                    }
                    string texture = material is AssimpImportedMaterial ? "" : ExportTexture(material, path, names, "BaseColorTex");
                    string normalTexture = material is AssimpImportedMaterial ? "" : ExportTexture(material, path, names, "NormalTex");
                    float emission = material.EmissiveFactor;
                    Color emissionColor = material is AssimpImportedMaterial importedEmission ? importedEmission.Emission : new Color(emission, emission, emission);
                    index = scene.AddMaterial(name, new[] { color.r, color.g, color.b, color.a },
                        new[] { emissionColor.r, emissionColor.g, emissionColor.b }, metallic, roughness,
                        material.BlendMode == ExportableMaterialBlendMode.None ? "" : material.BlendMode.ToString(), texture, normalTexture);
                    if (material is AssimpImportedMaterial imported)
                    {
                        scene.SetMaterialDetails(index, imported.Details);
                        scene.SetMaterialExtensions(index, imported.Extensions);
                        foreach (var entry in imported.Textures)
                        {
                            int outputLayer = 0;
                            foreach (var source in entry.Value.All())
                            {
                                string copied = ExportTexture(material, path, names, AssimpMaterialReader.TextureKey(entry.Key, source.Layer));
                                if (!string.IsNullOrEmpty(copied)) scene.SetMaterialTexture(index, entry.Key, copied, source.Info, outputLayer++);
                            }
                        }
                    }
                    materials.Add(material, index); return index;
                }
                int Mesh(BaseMeshPayload item)
                {
                    var key = (item.geometry, item.exportableMaterial);
                    if (meshes.TryGetValue(key, out int index)) return index;
                    int material = Material(item);
                    var pool = item.geometry.Clone();
                    try
                    {
                        pool.EnsureGeometryResident(); FbxUtils.ApplyFbxTexcoordHack(pool);
                        int count = pool.m_Vertices.Count;
                        var uv = Demux(pool, !(item.exportableMaterial is AssimpImportedMaterial imported) || imported.PackedUvs);
                        float[] normals = pool.Layout.bUseNormals ? Flatten(pool.m_Normals) : null;
                        float[] tangents = pool.Layout.bUseTangents ? Flatten(pool.m_Tangents) : null;
                        // GeometryPool transforms tangent xyz but retains Unity's w.
                        // A reflection changes the sign used to reconstruct N x T.
                        if (tangents != null && payload.reverseWinding)
                            for (int i = 3; i < tangents.Length; i += 4) tangents[i] = -tangents[i];
                        var colors = pool.Layout.bUseColors ? ConvertToLinearColorspace(pool.m_Colors) : Enumerable.Repeat(Color.white, count).ToList();
                        index = scene.AddMesh(item.geometryName, material, Flatten(pool.m_Vertices), pool.m_Tris.ToArray(),
                            normals, tangents, Flatten(colors), uv[0], uv[1], uv[2], uv[3]);
                        if (item.exportableMaterial is AssimpImportedMaterial importedUvs) importedUvs.ExportExtraUvs(scene, index, item.geometry);
                        meshes.Add(key, index); return index;
                    }
                    finally { pool.Destroy(); }
                }
                void Node(BaseMeshPayload item, int parent, Matrix4x4 transform)
                {
                    scene.AddNode(item.nodeName, parent, Mesh(item), AssimpModelReader.ToRows(transform));
                }
                foreach (var group in payload.groups)
                    foreach (var mesh in group.brushMeshes) Node(mesh, Group(group.id), mesh.xform);
                foreach (var model in payload.modelMeshes.GroupBy(item => (item.model, item.modelId)))
                {
                    var first = model.First();
                    int parent = scene.AddNode($"model_{first.model.GetExportName()}_{first.modelId}", Group(first.group), -1, AssimpModelReader.ToRows(first.parentXform));
                    foreach (var mesh in model) Node(mesh, parent, mesh.localXform);
                }
                foreach (var image in payload.imageQuads) Node(image, Group(image.group), image.xform);
                foreach (var reference in payload.referenceThings)
                    scene.AddNode($"reference_{reference.name}", Group(reference.group), -1,
                        AssimpModelReader.ToRows(reference.xform));
                var animationNames = new HashSet<string>();
                for (int instance = 0; instance < payload.modelHierarchies.Count; ++instance)
                {
                    var hierarchy = payload.modelHierarchies[instance];
                    int parent = scene.AddNode($"animated_model_{instance}", Group(hierarchy.group), -1,
                        AssimpModelReader.ToRows(hierarchy.parentXform));
                    int meshSerial = 0;
                    int[] WriteMeshes(Renderer renderer, UnityEngine.Mesh mesh)
                    {
                        var unityMaterials = hierarchy.materials != null ? hierarchy.materials(renderer) : renderer.sharedMaterials;
                        if (unityMaterials.Length != mesh.subMeshCount) throw new InvalidDataException("Animated model material/submesh counts differ");
                        var exportable = unityMaterials.Select(hierarchy.model.GetExportableMaterial).ToArray();
                        if (exportable.Any(m => m == null)) throw new InvalidDataException("Animated model has a non-exportable material");
                        var layouts = exportable.Select(m => (GeometryPool.VertexLayout?)m.VertexLayout).ToArray();
                        var pools = GeometryPool.FromMesh(mesh, layouts, fallbackColor: Color.white, useFallbackTexcoord: true);
                        try
                        {
                            var result = new int[pools.Length];
                            for (int submesh = 0; submesh < pools.Length; ++submesh)
                            {
                                var pool = pools[submesh];
                                // FromMesh retains the original vertex array for every
                                // material split; skins and morphs keep their indices.
                                if (pool.NumVerts != mesh.vertexCount) throw new InvalidDataException("Animated export changed vertex mapping");
                                if (exportable[submesh] is AssimpImportedMaterial imported) imported.CaptureExtraUvs(pool, mesh);
                                ExportUtils.ConvertUnitsAndChangeBasis(pool, payload);
                                if (payload.reverseWinding) ExportUtils.ReverseTriangleWinding(pool, 1, 2);
                                result[submesh] = Mesh(new ModelMeshPayload(hierarchy.group)
                                {
                                    model = hierarchy.model, geometry = pool, exportableMaterial = exportable[submesh],
                                    geometryName = $"animated_{instance}_mesh_{meshSerial++}_{submesh}"
                                });
                            }
                            return result;
                        }
                        finally { foreach (var pool in pools) pool?.Destroy(); }
                    }
                    ExportAssimpAnimation.Write(scene, hierarchy.root, parent, $"animated_{instance}",
                        ExportUtils.GetFromUnity_Axes(payload), payload.exportUnitsFromAppUnits, WriteMeshes,
                        name => CreateUniqueName(name, animationNames));
                }
                scene.Write(path, binary); return true;
            }
        }

        static string ExportTexture(IExportableMaterial material, string output, HashSet<string> names, string role)
        {
            string source = null;
            if (role == "BaseColorTex" && material.HasExportTexture()) source = material.GetExportTextureFilename();
            else if (material.SupportsDetailedMaterialInfo && material.TextureUris.TryGetValue(role, out string uri))
            {
                if (!string.IsNullOrEmpty(material.UriBase) && !ExportFileReference.IsHttp(uri) && !uri.StartsWith(kBuiltInPrefix))
                    source = Path.Combine(material.UriBase, uri);
            }
            if (string.IsNullOrEmpty(source) || !File.Exists(source)) return "";
            string directory = Path.Combine(Path.GetDirectoryName(output), "Textures"); Directory.CreateDirectory(directory);
            string name = $"{CreateUniqueName(Path.GetFileNameWithoutExtension(source), names)}{Path.GetExtension(source)}";
            string destination = Path.Combine(directory, name);
            if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase)) File.Copy(source, destination, true);
            return $"Textures/{name}";
        }
        static float[] Flatten(IList<Vector3> items)
        {
            var result = new float[checked(items.Count * 3)];
            for (int i = 0; i < items.Count; ++i) { result[i * 3] = items[i].x; result[i * 3 + 1] = items[i].y; result[i * 3 + 2] = items[i].z; }
            return result;
        }
        static float[] Flatten(IList<Vector4> items)
        {
            var result = new float[checked(items.Count * 4)];
            for (int i = 0; i < items.Count; ++i) { result[i * 4] = items[i].x; result[i * 4 + 1] = items[i].y; result[i * 4 + 2] = items[i].z; result[i * 4 + 3] = items[i].w; }
            return result;
        }
        static float[] Flatten(IList<Color> items)
        {
            var result = new float[checked(items.Count * 4)];
            for (int i = 0; i < items.Count; ++i) { result[i * 4] = items[i].r; result[i * 4 + 1] = items[i].g; result[i * 4 + 2] = items[i].b; result[i * 4 + 3] = items[i].a; }
            return result;
        }
        static float[][] Demux(GeometryPool pool, bool packedUvs)
        {
            var result = new float[4][];
            void Split(int slot, GeometryPool.TexcoordData data, int size)
            {
                if (size == 0) return;
                var xy = new float[pool.NumVerts * 2];
                float[] zw = size > 2 ? new float[pool.NumVerts * 2] : null;
                for (int i = 0; i < pool.NumVerts; ++i)
                {
                    Vector4 value = size == 2 ? (Vector4)data.v2[i] : size == 3 ? (Vector4)data.v3[i] : data.v4[i];
                    xy[i * 2] = value.x; xy[i * 2 + 1] = value.y;
                    if (zw != null) { zw[i * 2] = value.z; zw[i * 2 + 1] = value.w; }
                }
                result[slot] = xy; result[slot + 1] = zw;
            }
            Split(0, pool.m_Texcoord0, pool.Layout.texcoord0.size); Split(packedUvs ? 2 : 1, pool.m_Texcoord1, pool.Layout.texcoord1.size);
            int last = Array.FindLastIndex(result, item => item != null);
            for (int i = 0; i < last; ++i) if (result[i] == null) result[i] = new float[pool.NumVerts * 2];
            return result;
        }
    }
}
