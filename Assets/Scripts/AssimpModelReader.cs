// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using TiltBrushToolkit;
using UObject = UnityEngine.Object;

namespace TiltBrush
{
    internal sealed class AssimpModelReader
    {
        readonly string m_Path;
        readonly TbtSettings m_Settings;
        readonly bool m_FbxBrushMetadata;
        readonly List<string> m_Warnings = new List<string>();
        readonly List<UObject> m_Created = new List<UObject>();
        public AssimpModelReader(string path, TbtSettings settings = null)
        {
            m_Path = Path.GetFullPath(path); m_Settings = settings;
            m_FbxBrushMetadata = Path.GetExtension(m_Path).Equals(".fbx", StringComparison.OrdinalIgnoreCase);
        }

        public (GameObject, List<string>, ImportMaterialCollector) Import()
        {
            GameObject root = null;
            try
            {
                bool animated = m_FbxBrushMetadata;
                using (var scene = new AssimpImportScene(m_Path, animated))
                {
                    scene.Counts(out int meshCount, out int materialCount, out int nodeCount);
                    if (meshCount == 0) throw new InvalidDataException("The model contains no supported triangle meshes");
                    var settings = scene.GetSettings();
                    Matrix4x4 basis = ImportBasis(settings, m_FbxBrushMetadata);
                    float units = settings.UnitMeters * App.METERS_TO_UNITS;
                    if (!(units > 0) || float.IsInfinity(units)) throw new InvalidDataException("Invalid model units");
                    var collector = new ImportMaterialCollector(Path.GetDirectoryName(m_Path), m_Path);
                    var materials = new Material[materialCount];
                    var exportableMaterials = new AssimpImportedMaterial[materialCount];
                    var materialReader = new AssimpMaterialReader(m_Warnings, m_Created,
                        (string uri, bool linear, out string path) => ReadTexture(scene, uri, linear, out path),
                        m_FbxBrushMetadata, Path.GetExtension(m_Path).Equals(".stl", StringComparison.OrdinalIgnoreCase));
                    for (int i = 0; i < materialCount; ++i)
                        materials[i] = materialReader.Create(scene, i, m_Settings != null ? m_Settings : TbtSettings.Instance,
                            collector, Path.GetDirectoryName(m_Path), out exportableMaterials[i]);
                    foreach (var material in materials)
                    {
                        material.SetMatrix("_MappingToSource", basis.inverse);
                        material.SetFloat("_BumpUnitScale", units);
                    }
                    var sourceMeshes = new Assimp.Mesh[meshCount];
                    for (int i = 0; i < meshCount; ++i)
                    {
                        var info = sourceMeshes[i] = scene.Data.Meshes[i];
                        if (info.MaterialIndex < 0 || info.MaterialIndex >= materialCount) throw new InvalidDataException("Invalid model material reference");
                        var material = exportableMaterials[info.MaterialIndex];
                        var layout = material.Layout;
                        layout.texcoord0.size = Math.Max(layout.texcoord0.size, info.TextureCoordinateChannels[1].Count > 0 ? 4 : info.TextureCoordinateChannels[0].Count > 0 ? 2 : 0);
                        layout.texcoord1.size = Math.Max(layout.texcoord1.size, info.TextureCoordinateChannels[3].Count > 0 ? 4 : info.TextureCoordinateChannels[2].Count > 0 ? 2 : 0);
                        layout.bUseTangents |= info.Tangents.Count > 0 && info.BiTangents.Count > 0;
                        material.Layout = layout;
                    }
                    var meshes = new Mesh[meshCount];
                    var meshMaterials = new int[meshCount];
                    for (int i = 0; i < meshCount; ++i)
                    {
                        var info = sourceMeshes[i];
                        meshes[i] = MakeMesh(info, basis, units, exportableMaterials[info.MaterialIndex].VertexLayout);
                        meshMaterials[i] = info.MaterialIndex;
                    }
                    var nodes = new GameObject[nodeCount];
                    var sourceMatrices = new Matrix4x4[nodeCount];
                    var meshTargets = new Dictionary<int, List<GameObject>>();
                    for (int i = 0; i < nodeCount; ++i)
                    {
                        var info = scene.Nodes[i];
                        var go = new GameObject(info.Name);
                        m_Created.Add(go); nodes[i] = go;
                        if (i == 0) root = go;
                        else
                        {
                            if (scene.Parents[i] < 0 || scene.Parents[i] >= i) throw new InvalidDataException("Invalid model node hierarchy");
                            go.transform.SetParent(nodes[scene.Parents[i]].transform, false);
                        }
                        var matrix = FromRows(AssimpImportScene.Rows(info.Transform));
                        sourceMatrices[i] = matrix;
                        matrix = basis * matrix * basis.inverse;
                        matrix.m03 *= units; matrix.m13 *= units; matrix.m23 *= units;
                        SetTransform(go.transform, matrix);
                        var indices = info.MeshIndices.ToArray();
                        for (int j = 0; j < indices.Length; ++j)
                        {
                            int index = indices[j];
                            if (index < 0 || index >= meshes.Length) throw new InvalidDataException("Invalid model mesh reference");
                            GameObject target = go;
                            if (indices.Length > 1)
                            {
                                target = new GameObject($"{go.name}_mesh{j}");
                                target.transform.SetParent(go.transform, false); m_Created.Add(target);
                            }
                            target.AddComponent<MeshFilter>().sharedMesh = meshes[index];
                            if (!meshTargets.TryGetValue(index, out var targets))
                                meshTargets[index] = targets = new List<GameObject>();
                            targets.Add(target);
                            var collider = target.AddComponent<BoxCollider>();
                            collider.center = meshes[index].bounds.center;
                            collider.size = meshes[index].bounds.size;
                            var renderer = target.AddComponent<MeshRenderer>();
                            int material = meshMaterials[index];
                            if (material < 0 || material >= materials.Length) throw new InvalidDataException("Invalid model material reference");
                            renderer.sharedMaterial = materials[material];
                            if (exportableMaterials[material].Textures.Values.SelectMany(source => source.All()).Any(source => source.Info.Mapping != 0))
                            {
                                // Basis is an axis permutation/reflection, so its inverse preserves AABB extents.
                                var bounds = meshes[index].bounds;
                                var size = basis.inverse.MultiplyVector(bounds.size);
                                var properties = new MaterialPropertyBlock();
                                properties.SetVector("_MappingBoundsMin", basis.inverse.MultiplyPoint3x4(bounds.center) - new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z)) * 0.5f);
                                properties.SetVector("_MappingBoundsSize", new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z)));
                                renderer.SetPropertyBlock(properties);
                            }
                        }
                    }
                    // Model bounds and instances require an identity root. Preserve file-root
                    // transforms (including the 3DS axis/master-scale conversion) underneath it.
                    if (root != null && ((animated && scene.AnimationCount > 0) || Coords.AsGlobal[root.transform] != TrTransform.identity))
                    {
                        var modelRoot = new GameObject("ImportedAssimpRoot");
                        m_Created.Add(modelRoot);
                        root.transform.SetParent(modelRoot.transform, false);
                        root = modelRoot;
                    }
                    if (animated)
                    {
                        // EndCreatePrefab applies this same rule. Finalize paths
                        // before constructing curves so adoption cannot break them.
                        Model.GenerateUniqueNames(root.transform);
                        var deformations = new AssimpModelAnimation.Deformation[meshCount];
                        var skinned = new Dictionary<int, List<SkinnedMeshRenderer>>();
                        for (int i = 0; i < meshCount; ++i)
                        {
                            deformations[i] = AssimpModelAnimation.BuildDeformation(scene, i, meshes[i], basis, units);
                            if (deformations[i].MaxInfluences > (int)QualitySettings.skinWeights)
                                m_Warnings.Add($"Mesh '{deformations[i].MeshName}' has {deformations[i].MaxInfluences} bone influences per vertex; current Unity quality permits {(int)QualitySettings.skinWeights}");
                            if (!meshTargets.TryGetValue(i, out var targets)) continue;
                            foreach (var target in targets)
                            {
                                var renderer = AssimpModelAnimation.BindRenderer(target, meshes[i], deformations[i], nodes);
                                if (renderer == null) continue;
                                if (!skinned.TryGetValue(i, out var list)) skinned[i] = list = new List<SkinnedMeshRenderer>();
                                list.Add(renderer);
                            }
                        }
                        var data = new AssimpNative.AnimationData[scene.AnimationCount];
                        var clips = new AnimationClip[data.Length];
                        var names = new HashSet<string>();
                        for (int i = 0; i < data.Length; ++i)
                        {
                            data[i] = scene.CopyAnimation(i);
                            string name = string.IsNullOrEmpty(data[i].Name) ? $"animation_{i}" : data[i].Name;
                            if (!names.Add(name)) { name = $"{name}_{i}"; if (!names.Add(name)) throw new InvalidDataException("Duplicate FBX clip names"); }
                            clips[i] = AssimpAnimationClips.Build(data[i], name, root, nodes, sourceMatrices,
                                basis, units, skinned, deformations, m_Warnings);
                            m_Created.Add(clips[i]);
                        }
                        if (clips.Length > 0 || deformations.Any(d => d.Defaults.Length > 0))
                        {
                            var source = root.AddComponent<AssimpAnimationSource>();
                            source.Clips = data; source.Nodes = nodes.Select(n => n.transform).ToArray();
                            source.Basis = basis; source.Units = units; source.Meshes = meshes;
                            source.MeshNames = deformations.Select(d => d.MeshName).ToArray();
                            source.DefaultMorphWeights = deformations.Select(d =>
                                new AssimpAnimationSource.MorphDefaults { Weights = d.Defaults, Names = d.TargetNames }).ToArray();
                            if (clips.Length > 0) root.AddComponent<PlayGltfAnimationClip>().PlayAnimation(clips);
                        }
                    }
                    // Model adopts renderer-referenced textures. Release images of unsupported
                    // mappings while retaining their cached export paths.
                    var usedTextures = new HashSet<Texture>(materials.SelectMany(material =>
                        material.GetTexturePropertyNames().Select(material.GetTexture)));
                    for (int i = m_Created.Count - 1; i >= 0; --i)
                    {
                        if (m_Created[i] is Texture texture && !usedTextures.Contains(texture))
                        {
                            Destroy(texture); m_Created.RemoveAt(i);
                        }
                    }
                    root.AddComponent<AssimpModelResources>().Initialize(m_Created);
                    return (root, m_Warnings, collector);
                }
            }
            catch
            {
                // Objects have not been adopted by Model yet.
                for (int i = m_Created.Count - 1; i >= 0; --i) Destroy(m_Created[i]);
                throw;
            }
        }

        Texture2D ReadTexture(AssimpImportScene scene, string uri, bool linear, out string exportPath)
        {
            exportPath = null;
            if (string.IsNullOrEmpty(uri)) return null;
            Texture2D texture = null;
            try
            {
                var embedded = scene.Data.GetEmbeddedTexture(uri);
                bool hasEmbedded = embedded != null;
                bool uncompressed = hasEmbedded && !embedded.IsCompressed;
                byte[] bytes;
                if (hasEmbedded)
                {
                    bytes = uncompressed ? embedded.NonCompressedData.SelectMany(t => new[] { t.R, t.G, t.B, t.A }).ToArray() : embedded.CompressedData;
                }
                else
                {
                    exportPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(m_Path), uri.Replace('\\', Path.DirectorySeparatorChar)));
                    bytes = File.ReadAllBytes(exportPath);
                }
                texture = new Texture2D(Math.Max(1, uncompressed ? embedded.Width : 2),
                    Math.Max(1, uncompressed ? embedded.Height : 2), TextureFormat.RGBA32, true, linear);
                if (uncompressed)
                {
                    texture.LoadRawTextureData(bytes); texture.Apply();
                }
                else if (!texture.LoadImage(bytes) && !AssimpImageReader.TryLoad(texture, bytes, uri))
                    throw new InvalidDataException("Unsupported image data");
                m_Created.Add(texture);
                if (hasEmbedded)
                {
                    string directory = Path.Combine(Application.temporaryCachePath, "assimp-textures", Hash128.Compute(m_Path).ToString());
                    Directory.CreateDirectory(directory);
                    exportPath = Path.Combine(directory, $"{Hash128.Compute(uri)}.png");
                    File.WriteAllBytes(exportPath, texture.EncodeToPNG());
                }
                return texture;
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException ||
                                       ex is ArgumentException || ex is UnityException)
            {
                Destroy(texture); exportPath = null;
                m_Warnings.Add($"Could not load model texture '{uri}': {ex.Message}");
                return null;
            }
        }

        Mesh MakeMesh(Assimp.Mesh info, Matrix4x4 basis, float units, GeometryPool.VertexLayout layout)
        {
            if (info.VertexCount <= 0 || info.FaceCount == 0) throw new InvalidDataException("Invalid model mesh size");
            var mesh = new Mesh { name = "Imported Mesh", indexFormat = info.VertexCount > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            m_Created.Add(mesh);
            mesh.vertices = Vectors(info.Vertices, info.VertexCount, basis, units);
            var normals = Vectors(info.Normals, info.VertexCount, basis, 1);
            if (normals != null) mesh.normals = normals;
            if (info.VertexColorChannels[0].Count > 0)
            {
                var colors = new Color[info.VertexCount];
                for (int i = 0; i < colors.Length; ++i)
                {
                    var color = info.VertexColorChannels[0][i];
                    colors[i] = new Color(color.X, color.Y, color.Z, color.W);
                }
                ExportUtils.ConvertToSrgbColorspace(colors); mesh.colors = colors;
            }
            else mesh.colors = Enumerable.Repeat(Color.white, info.VertexCount).ToArray();
            var uvChannels = info.TextureCoordinateChannels;
            for (int channel = 0; channel < 4; ++channel)
            {
                var uvInfo = channel == 0 ? layout.texcoord0 : channel == 1 ? layout.texcoord1 : layout.texcoord0;
                if (channel > 1)
                {
                    uvInfo.size = uvChannels[channel * 2 + 1].Count > 0 ? 4 : uvChannels[channel * 2].Count > 0 ? 2 : 0;
                    uvInfo.semantic = GeometryPool.Semantic.XyIsUv;
                }
                if (uvInfo.size == 0) continue;
                var xy = uvChannels[channel * 2];
                var zw = uvChannels[channel * 2 + 1];
                var uv = new List<Vector4>(info.VertexCount);
                for (int i = 0; i < info.VertexCount; ++i)
                {
                    var value = new Vector4(xy.Count == 0 ? 0 : xy[i].X, xy.Count == 0 ? 0 : xy[i].Y,
                        zw.Count == 0 ? 0 : zw[i].X, zw.Count == 0 ? 0 : zw[i].Y);
                    if (uvInfo.semantic == GeometryPool.Semantic.Position || uvInfo.semantic == GeometryPool.Semantic.Vector || uvInfo.semantic == GeometryPool.Semantic.UnitlessVector)
                    {
                        Vector3 vector = basis.MultiplyVector(value);
                        if (uvInfo.semantic != GeometryPool.Semantic.UnitlessVector) vector *= units;
                        value = new Vector4(vector.x, vector.y, vector.z, value.w);
                    }
                    else if (uvInfo.semantic == GeometryPool.Semantic.XyIsUvZIsDistance) value.z *= units;
                    uv.Add(value);
                }
                if (uvInfo.size == 2) mesh.SetUVs(channel, uv.ConvertAll(v => (Vector2)v));
                else if (uvInfo.size == 3) mesh.SetUVs(channel, uv.ConvertAll(v => (Vector3)v));
                else mesh.SetUVs(channel, uv);
            }
            var triangles = info.Faces.SelectMany(f => f.Indices.Count == 3 ? f.Indices : throw new InvalidDataException("Assimp triangulation produced a non-triangle")).ToArray();
            if (basis.determinant < 0)
                for (int i = 0; i < triangles.Length; i += 3) { int temp = triangles[i + 1]; triangles[i + 1] = triangles[i + 2]; triangles[i + 2] = temp; }
            mesh.triangles = triangles;
            if (normals == null || Array.Exists(normals, value => value.sqrMagnitude < 1e-12f)) { mesh.RecalculateNormals(); normals = mesh.normals; }
            if (info.Tangents.Count > 0 && info.BiTangents.Count > 0)
            {
                var t = Vectors(info.Tangents, info.VertexCount, basis, 1); var b = Vectors(info.BiTangents, info.VertexCount, basis, 1);
                var tangents = new Vector4[info.VertexCount];
                for (int i = 0; i < tangents.Length; ++i) tangents[i] = new Vector4(t[i].x, t[i].y, t[i].z, Vector3.Dot(Vector3.Cross(normals[i], t[i]), b[i]) < 0 ? -1 : 1);
                mesh.tangents = tangents;
            }
            else if (layout.bUseTangents && info.TextureCoordinateChannels[0].Count > 0) mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        static Vector3[] Vectors(IList<System.Numerics.Vector3> data, int count, Matrix4x4 basis, float scale)
        {
            if (data == null || data.Count == 0) return null;
            if (data.Count != count) throw new InvalidDataException("Invalid Assimp vertex attribute count");
            var result = new Vector3[count];
            for (int i = 0; i < count; ++i) result[i] = basis.MultiplyVector(new Vector3(data[i].X, data[i].Y, data[i].Z)) * scale;
            return result;
        }
        static Matrix4x4 ImportBasis(AssimpNative.Settings s, bool fbxCoordinates)
        {
            if (s.RightAxis < 0 || s.RightAxis > 2 || s.UpAxis < 0 || s.UpAxis > 2 || s.FrontAxis < 0 || s.FrontAxis > 2 || s.RightAxis == s.UpAxis || s.RightAxis == s.FrontAxis || s.UpAxis == s.FrontAxis || Math.Abs(s.RightSign) != 1 || Math.Abs(s.UpSign) != 1 || Math.Abs(s.FrontSign) != 1)
                throw new InvalidDataException("Invalid model coordinate axes");
            var basis = Matrix4x4.zero; basis.m33 = 1;
            // FBX declares the signed right axis explicitly. Other Assimp formats use
            // the bridge's right-handed conventions and still need the X reflection.
            basis[0, s.RightAxis] = fbxCoordinates ? s.RightSign : -s.RightSign;
            basis[1, s.UpAxis] = s.UpSign; basis[2, s.FrontAxis] = -s.FrontSign;
            return basis;
        }
        internal static Matrix4x4 FromRows(float[] rows)
        {
            var result = new Matrix4x4(); for (int row = 0; row < 4; ++row) for (int col = 0; col < 4; ++col) result[row, col] = rows[row * 4 + col]; return result;
        }
        internal static float[] ToRows(Matrix4x4 matrix)
        {
            var result = new float[16]; for (int row = 0; row < 4; ++row) for (int col = 0; col < 4; ++col) result[row * 4 + col] = matrix[row, col]; return result;
        }
        static void SetTransform(Transform target, Matrix4x4 matrix)
        {
            Vector3 scale = new Vector3(matrix.GetColumn(0).magnitude, matrix.GetColumn(1).magnitude, matrix.GetColumn(2).magnitude);
            if (matrix.determinant < 0) scale.x = -scale.x;
            target.localPosition = matrix.GetColumn(3); target.localScale = scale;
            if (Mathf.Abs(scale.x * scale.y * scale.z) > 1e-10f)
                target.localRotation = Quaternion.LookRotation(matrix.GetColumn(2) / scale.z, matrix.GetColumn(1) / scale.y);
        }
        static void SetColor(Material m, string key, Color value) { if (m.HasProperty(key)) m.SetColor(key, value); }
        static void SetFloat(Material m, string key, float value) { if (m.HasProperty(key)) m.SetFloat(key, value); }
        static void SetTexture(Material m, string key, Texture value) { if (m.HasProperty(key)) m.SetTexture(key, value); }
        static void Destroy(UObject item) { if (item != null) { if (Application.isPlaying) UObject.Destroy(item); else UObject.DestroyImmediate(item); } }
    }
}
