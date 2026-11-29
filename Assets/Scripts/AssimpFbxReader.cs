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
    internal sealed class AssimpFbxReader
    {
        readonly string m_Path;
        readonly TbtSettings m_Settings;
        readonly List<string> m_Warnings = new List<string>();
        readonly List<UObject> m_Created = new List<UObject>();
        public AssimpFbxReader(string path, TbtSettings settings = null)
        {
            m_Path = Path.GetFullPath(path); m_Settings = settings;
        }

        public (GameObject, List<string>, ImportMaterialCollector) Import()
        {
            GameObject root = null;
            try
            {
                using (var scene = AssimpNative.Scene.Load(m_Path))
                {
                    scene.Counts(out int meshCount, out int materialCount, out int nodeCount);
                    if (meshCount == 0) throw new InvalidDataException("The FBX contains no supported triangle meshes");
                    var settings = scene.GetSettings();
                    Matrix4x4 basis = ImportBasis(settings);
                    float units = settings.UnitMeters * App.METERS_TO_UNITS;
                    if (!(units > 0) || float.IsInfinity(units)) throw new InvalidDataException("Invalid FBX units");
                    var collector = new ImportMaterialCollector(Path.GetDirectoryName(m_Path), m_Path);
                    var materials = new Material[materialCount];
                    var exportableMaterials = new AssimpImportedMaterial[materialCount];
                    for (int i = 0; i < materialCount; ++i) materials[i] = MakeMaterial(scene, scene.GetMaterial(i), collector, out exportableMaterials[i]);
                    var nativeMeshes = new AssimpNative.MeshInfo[meshCount];
                    for (int i = 0; i < meshCount; ++i)
                    {
                        var info = nativeMeshes[i] = scene.GetMesh(i);
                        if (info.Material < 0 || info.Material >= materialCount) throw new InvalidDataException("Invalid FBX material reference");
                        var material = exportableMaterials[info.Material];
                        var layout = material.Layout;
                        layout.texcoord0.size = Math.Max(layout.texcoord0.size, info.Uv1 != IntPtr.Zero ? 4 : info.Uv0 != IntPtr.Zero ? 2 : 0);
                        layout.texcoord1.size = Math.Max(layout.texcoord1.size, info.Uv3 != IntPtr.Zero ? 4 : info.Uv2 != IntPtr.Zero ? 2 : 0);
                        layout.bUseTangents |= info.Tangents != IntPtr.Zero && info.Bitangents != IntPtr.Zero;
                        material.Layout = layout;
                    }
                    var meshes = new Mesh[meshCount];
                    var meshMaterials = new int[meshCount];
                    for (int i = 0; i < meshCount; ++i)
                    {
                        var info = nativeMeshes[i];
                        meshes[i] = MakeMesh(info, basis, units, exportableMaterials[info.Material].VertexLayout);
                        meshMaterials[i] = info.Material;
                    }
                    var nodes = new GameObject[nodeCount];
                    for (int i = 0; i < nodeCount; ++i)
                    {
                        var info = scene.GetNode(i);
                        var go = new GameObject(AssimpNative.Utf8(info.Name));
                        m_Created.Add(go); nodes[i] = go;
                        if (i == 0) root = go;
                        else
                        {
                            if (info.Parent < 0 || info.Parent >= i) throw new InvalidDataException("Invalid FBX node hierarchy");
                            go.transform.SetParent(nodes[info.Parent].transform, false);
                        }
                        var matrix = FromRows(AssimpNative.Floats(info.Matrix, 16));
                        matrix = basis * matrix * basis.inverse;
                        matrix.m03 *= units; matrix.m13 *= units; matrix.m23 *= units;
                        SetTransform(go.transform, matrix);
                        var indices = AssimpNative.Integers(info.Meshes, info.MeshCount);
                        for (int j = 0; j < indices.Length; ++j)
                        {
                            int index = indices[j];
                            if (index < 0 || index >= meshes.Length) throw new InvalidDataException("Invalid FBX mesh reference");
                            GameObject target = go;
                            if (indices.Length > 1)
                            {
                                target = new GameObject($"{go.name}_mesh{j}");
                                target.transform.SetParent(go.transform, false); m_Created.Add(target);
                            }
                            target.AddComponent<MeshFilter>().sharedMesh = meshes[index];
                            var renderer = target.AddComponent<MeshRenderer>();
                            int material = meshMaterials[index];
                            if (material < 0 || material >= materials.Length) throw new InvalidDataException("Invalid FBX material reference");
                            renderer.sharedMaterial = materials[material];
                        }
                    }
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

        Material MakeMaterial(AssimpNative.Scene scene, AssimpNative.MaterialInfo info, ImportMaterialCollector collector,
            out AssimpImportedMaterial imported)
        {
            string name = AssimpNative.Utf8(info.Name);
            bool transparent = info.A < 1 || AssimpNative.Utf8(info.BlendMode) == "AdditiveBlend";
            var settings = m_Settings != null ? m_Settings : TbtSettings.Instance;
            var pbr = transparent ? settings.m_PbrBlendDoubleSided : settings.m_PbrOpaqueDoubleSided;
            var material = new Material(pbr.material) { name = name };
            m_Created.Add(material);
            Color color = new Color(info.R, info.G, info.B, Mathf.Clamp01(info.A));
            SetColor(material, "_BaseColorFactor", color); SetColor(material, "_Color", color); SetColor(material, "_BaseColor", color);
            SetFloat(material, "_MetallicFactor", info.Metallic); SetFloat(material, "_RoughnessFactor", info.Roughness);
            SetFloat(material, "_Metallic", info.Metallic); SetFloat(material, "_Smoothness", 1 - info.Roughness);
            Color emission = new Color(info.EmissionR, info.EmissionG, info.EmissionB, 1);
            SetColor(material, "_EmissionColor", emission);
            string sourceTexture = AssimpNative.Utf8(info.Texture);
            Texture2D texture = ReadTexture(scene, sourceTexture, false, out string exportedTexture);
            if (texture != null)
            {
                SetTexture(material, "_BaseColorTex", texture); SetTexture(material, "_MainTex", texture); SetTexture(material, "_BaseMap", texture);
            }
            Texture2D normal = ReadTexture(scene, AssimpNative.Utf8(info.NormalTexture), true, out string exportedNormal);
            if (normal != null) { SetTexture(material, "_BumpMap", normal); SetTexture(material, "_NormalTex", normal); material.EnableKeyword("_NORMALMAP"); }
            var exportable = new DynamicExportableMaterial(pbr.descriptor, name,
                collector.MakeDeterministicUniqueName(m_Created.Count, name), Path.GetDirectoryName(m_Path))
            {
                BaseColorFactor = color,
                BaseColorTex = exportedTexture,
                MetallicFactor = info.Metallic,
                RoughnessFactor = info.Roughness,
                EmissiveFactor = Mathf.Max(info.EmissionR, info.EmissionG, info.EmissionB)
            };
            if (!string.IsNullOrEmpty(exportedNormal)) exportable.TextureUris["NormalTex"] = exportedNormal;
            var layout = pbr.descriptor.VertexLayout;
            layout.texcoord0.size = 0; layout.texcoord1.size = 0;
            layout.texcoord0.semantic = layout.texcoord1.semantic = GeometryPool.Semantic.XyIsUv;
            if (BrushCatalog.m_Instance != null && name.Length >= 32 && Guid.TryParseExact(name.Substring(0, 32), "N", out Guid brushId))
            {
                var brush = BrushCatalog.m_Instance.GetBrush(brushId);
                if (brush != null)
                {
                    layout = brush.VertexLayout;
                    if (layout.bFbxExportNormalAsTexcoord1)
                    {
                        layout.texcoord1.size = 3; layout.texcoord1.semantic = layout.normalSemantic;
                    }
                }
            }
            layout.bFbxExportNormalAsTexcoord1 = false;
            layout.bUseColors = true; layout.bUseNormals = true; layout.normalSemantic = GeometryPool.Semantic.UnitlessVector;
            imported = new AssimpImportedMaterial(exportable, name, emission, AssimpNative.Utf8(info.BlendMode), layout);
            collector.Add(material, imported);
            return material;
        }

        Texture2D ReadTexture(AssimpNative.Scene scene, string uri, bool linear, out string exportPath)
        {
            exportPath = null;
            if (string.IsNullOrEmpty(uri)) return null;
            Texture2D texture = null;
            try
            {
                var embedded = scene.GetTexture(uri);
                byte[] bytes;
                if (embedded.Bytes > 0)
                {
                    bytes = new byte[embedded.Bytes]; System.Runtime.InteropServices.Marshal.Copy(embedded.Data, bytes, 0, bytes.Length);
                }
                else
                {
                    exportPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(m_Path), uri.Replace('\\', Path.DirectorySeparatorChar)));
                    bytes = File.ReadAllBytes(exportPath);
                }
                texture = new Texture2D(Math.Max(2, embedded.Height > 0 ? embedded.Width : 2),
                    Math.Max(2, embedded.Height), TextureFormat.RGBA32, true, linear);
                if (embedded.Height > 0)
                {
                    for (int i = 0; i < bytes.Length; i += 4) { byte b = bytes[i]; bytes[i] = bytes[i + 2]; bytes[i + 2] = b; }
                    texture.LoadRawTextureData(bytes); texture.Apply();
                }
                else if (!texture.LoadImage(bytes)) throw new InvalidDataException("Unsupported image data");
                m_Created.Add(texture);
                if (embedded.Bytes > 0)
                {
                    string directory = Path.Combine(Application.temporaryCachePath, "fbx-textures", Hash128.Compute(m_Path).ToString());
                    Directory.CreateDirectory(directory);
                    exportPath = Path.Combine(directory, $"{Hash128.Compute(uri)}.png");
                    File.WriteAllBytes(exportPath, texture.EncodeToPNG());
                }
                return texture;
            }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is UnityException)
            {
                Destroy(texture); exportPath = null;
                m_Warnings.Add($"Could not load FBX texture '{uri}': {ex.Message}");
                return null;
            }
        }

        Mesh MakeMesh(AssimpNative.MeshInfo info, Matrix4x4 basis, float units, GeometryPool.VertexLayout layout)
        {
            if (info.Vertices <= 0 || info.Indices < 0) throw new InvalidDataException("Invalid FBX mesh size");
            var mesh = new Mesh { name = "FBX Mesh", indexFormat = info.Vertices > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            m_Created.Add(mesh);
            mesh.vertices = Vectors(info.Positions, info.Vertices, basis, units);
            var normals = Vectors(info.Normals, info.Vertices, basis, 1);
            if (normals != null) mesh.normals = normals;
            if (info.Colors != IntPtr.Zero)
            {
                var raw = AssimpNative.Floats(info.Colors, checked(info.Vertices * 4));
                var colors = new Color[info.Vertices];
                for (int i = 0; i < colors.Length; ++i) colors[i] = new Color(raw[i * 4], raw[i * 4 + 1], raw[i * 4 + 2], raw[i * 4 + 3]);
                ExportUtils.ConvertToSrgbColorspace(colors); mesh.colors = colors;
            }
            else mesh.colors = Enumerable.Repeat(Color.white, info.Vertices).ToArray();
            var uvPointers = new[] { info.Uv0, info.Uv1, info.Uv2, info.Uv3 };
            for (int channel = 0; channel < 2; ++channel)
            {
                var uvInfo = channel == 0 ? layout.texcoord0 : layout.texcoord1;
                if (uvInfo.size == 0) continue;
                var xy = AssimpNative.Floats(uvPointers[channel * 2], checked(info.Vertices * 3));
                var zw = AssimpNative.Floats(uvPointers[channel * 2 + 1], checked(info.Vertices * 3));
                var uv = new List<Vector4>(info.Vertices);
                for (int i = 0; i < info.Vertices; ++i)
                {
                    var value = new Vector4(xy == null ? 0 : xy[i * 3], xy == null ? 0 : xy[i * 3 + 1],
                        zw == null ? 0 : zw[i * 3], zw == null ? 0 : zw[i * 3 + 1]);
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
            var triangles = AssimpNative.Integers(info.Triangles, info.Indices);
            if (basis.determinant < 0)
                for (int i = 0; i < triangles.Length; i += 3) { int temp = triangles[i + 1]; triangles[i + 1] = triangles[i + 2]; triangles[i + 2] = temp; }
            mesh.triangles = triangles;
            if (normals == null || Array.Exists(normals, value => value.sqrMagnitude < 1e-12f)) { mesh.RecalculateNormals(); normals = mesh.normals; }
            if (info.Tangents != IntPtr.Zero && info.Bitangents != IntPtr.Zero)
            {
                var t = Vectors(info.Tangents, info.Vertices, basis, 1); var b = Vectors(info.Bitangents, info.Vertices, basis, 1);
                var tangents = new Vector4[info.Vertices];
                for (int i = 0; i < tangents.Length; ++i) tangents[i] = new Vector4(t[i].x, t[i].y, t[i].z, Vector3.Dot(Vector3.Cross(normals[i], t[i]), b[i]) < 0 ? -1 : 1);
                mesh.tangents = tangents;
            }
            else if (layout.bUseTangents && info.Uv0 != IntPtr.Zero) mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        static Vector3[] Vectors(IntPtr data, int count, Matrix4x4 basis, float scale)
        {
            var raw = AssimpNative.Floats(data, checked(count * 3)); if (raw == null) return null;
            var result = new Vector3[count];
            for (int i = 0; i < count; ++i) result[i] = basis.MultiplyVector(new Vector3(raw[i * 3], raw[i * 3 + 1], raw[i * 3 + 2])) * scale;
            return result;
        }
        static Matrix4x4 ImportBasis(AssimpNative.Settings s)
        {
            if (s.RightAxis < 0 || s.RightAxis > 2 || s.UpAxis < 0 || s.UpAxis > 2 || s.FrontAxis < 0 || s.FrontAxis > 2 || s.RightAxis == s.UpAxis || s.RightAxis == s.FrontAxis || s.UpAxis == s.FrontAxis || Math.Abs(s.RightSign) != 1 || Math.Abs(s.UpSign) != 1 || Math.Abs(s.FrontSign) != 1)
                throw new InvalidDataException("Invalid FBX coordinate axes");
            var basis = Matrix4x4.zero; basis.m33 = 1;
            basis[0, s.RightAxis] = -s.RightSign; basis[1, s.UpAxis] = s.UpSign; basis[2, s.FrontAxis] = -s.FrontSign;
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
