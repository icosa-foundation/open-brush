// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TiltBrush
{
    // The C ABI exposes borrowed buffers; copy them before disposing their scene.
    internal static partial class AssimpNative
    {
#if UNITY_IOS && !UNITY_EDITOR
        const string Library = "__Internal";
#else
        const string Library = "OpenBrushAssimp";
#endif
        const CallingConvention Convention = CallingConvention.Cdecl;
        static bool? s_Available;
#if UNITY_EDITOR
        internal static void ResetAvailability() { s_Available = null; }
#endif
        internal static bool IsAvailable
        {
            get
            {
                if (!s_Available.HasValue)
                {
                    // ABI 8/9 add animation entry points without changing ABI 7's static layouts.
                    try { int abi = ob_fbx_abi(); s_Available = abi >= 7 && abi <= 9; }
                    catch (DllNotFoundException) { s_Available = false; }
                    catch (EntryPointNotFoundException) { s_Available = false; }
                    catch (BadImageFormatException) { s_Available = false; }
                }
                return s_Available.Value;
            }
        }

        internal static readonly string[] CandidateExtensions = { ".fbx", ".3ds", ".stl" };
        internal static bool SupportsExtension(string extension) => IsAvailable && ob_assimp_supports_extension(extension) == 1;

        [StructLayout(LayoutKind.Sequential)]
        internal struct MeshInfo
        {
            public int Vertices, Indices, Material;
            public IntPtr Positions, Normals, Tangents, Bitangents, Colors;
            public IntPtr Uv0, Uv1, Uv2, Uv3, Uv4, Uv5, Uv6, Uv7, Triangles;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct MaterialInfo
        {
            public float R, G, B, A, EmissionR, EmissionG, EmissionB, Metallic, Roughness;
            public IntPtr Name, Texture, NormalTexture, BlendMode;
            public float SpecularR, SpecularG, SpecularB, Shininess, NormalScale, OcclusionStrength, AlphaCutoff;
            public int TwoSided, AlphaMode;
            public float SpecularStrength;
            public float BumpScale;
            public int Properties;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct MaterialTextureInfo
        {
            public IntPtr Path;
            public int UvChannel, WrapU, WrapV, Mapping, Flags;
            public float OffsetX, OffsetY, ScaleX, ScaleY, Rotation, Strength;
            public int Operation, Layers;
            public float AxisX, AxisY, AxisZ;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct MaterialExtensions
        {
            public float Clearcoat, ClearcoatRoughness, ClearcoatNormalScale;
            public float SheenR, SheenG, SheenB, SheenRoughness, Transmission, Thickness;
            public float AttenuationR, AttenuationG, AttenuationB, AttenuationDistance, Ior, Anisotropy, AnisotropyRotation, SpecularWeight;
            public int Flags;
            internal static MaterialExtensions Default => new MaterialExtensions
            {
                ClearcoatNormalScale = 1, SheenRoughness = 1, AttenuationR = 1, AttenuationG = 1, AttenuationB = 1,
                AttenuationDistance = float.PositiveInfinity, Ior = 1.5f, SpecularWeight = 1
            };
        }
        internal enum MaterialSlot
        {
            BaseColor, Normal, Emission, Metallic, Roughness, Occlusion, Opacity,
            Specular, Shininess, MetallicRoughness, Height,
            Clearcoat, ClearcoatRoughness, ClearcoatNormal, SheenColor, SheenRoughness,
            Transmission, Thickness, Anisotropy, SpecularWeight
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct NodeInfo
        {
            public int Parent, MeshCount;
            public IntPtr Meshes, Matrix, Name;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Settings
        {
            public float UnitMeters;
            public int RightAxis, RightSign, UpAxis, UpSign, FrontAxis, FrontSign;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct TextureInfo
        {
            public int Width, Height, Bytes;
            public IntPtr Data;
        }

        internal sealed partial class Scene : SafeHandleZeroOrMinusOneIsInvalid
        {
            Scene(IntPtr value) : base(true) { SetHandle(value); }
            protected override bool ReleaseHandle() { ob_fbx_release(handle); return true; }
            internal static Scene Load(string path) => Wrap(ob_fbx_load(path));
            internal static Scene Create() => Wrap(ob_fbx_create());
            static Scene Wrap(IntPtr value)
            {
                if (value == IntPtr.Zero) throw Error();
                return new Scene(value);
            }
            internal void Counts(out int meshes, out int materials, out int nodes) => Check(ob_fbx_counts(this, out meshes, out materials, out nodes));
            internal Settings GetSettings() { Check(ob_fbx_settings(this, out var info)); return info; }
            internal MeshInfo GetMesh(int index) { Check(ob_fbx_mesh(this, index, out var info)); return info; }
            internal MaterialInfo GetMaterial(int index) { Check(ob_fbx_material(this, index, out var info)); return info; }
            internal MaterialTextureInfo? GetMaterialTexture(int material, MaterialSlot slot, int layer = 0)
            {
                return Check(ob_material_texture_layer(this, material, (int)slot, layer, out var info)) == 0 ? (MaterialTextureInfo?)null : info;
            }
            internal void SetMaterialTexture(int material, MaterialSlot slot, string path, MaterialTextureInfo info, int layer = 0)
            {
                IntPtr utf8 = Marshal.AllocCoTaskMem(Encoding.UTF8.GetByteCount(path) + 1);
                try { byte[] bytes = Encoding.UTF8.GetBytes($"{path}\0"); Marshal.Copy(bytes, 0, utf8, bytes.Length); info.Path = utf8; Check(ob_set_material_texture_layer(this, material, (int)slot, layer, ref info)); }
                finally { Marshal.FreeCoTaskMem(utf8); }
            }
            internal void SetMaterialDetails(int material, MaterialInfo info) => Check(ob_fbx_set_material_details(this, material, ref info));
            internal MaterialExtensions GetMaterialExtensions(int material) { Check(ob_material_extensions(this, material, out var info)); return info; }
            internal void SetMaterialExtensions(int material, MaterialExtensions info) => Check(ob_set_material_extensions(this, material, ref info));
            internal void SetMeshUv(int mesh, int channel, float[] uv)
            {
                if (uv == null || uv.Length % 2 != 0) throw new ArgumentException("UVs must contain xy values", nameof(uv));
                Check(ob_set_mesh_uv(this, mesh, channel, uv.Length / 2, uv));
            }
            internal NodeInfo GetNode(int index) { Check(ob_fbx_node(this, index, out var info)); return info; }
            internal TextureInfo GetTexture(string path) { Check(ob_fbx_texture(this, path, out var info)); return info; }
            internal int AddMaterial(string name, float[] color, float[] emission, float metallic,
                float roughness, string blend, string texture, string normalTexture = "")
            {
                Require(color, 4, nameof(color)); Require(emission, 3, nameof(emission));
                return Check(ob_fbx_add_material(this, name, color, emission, metallic, roughness, blend, texture, normalTexture));
            }
            internal int AddMesh(string name, int material, float[] positions, int[] triangles,
                float[] normals = null, float[] tangents = null, float[] colors = null,
                float[] uv0 = null, float[] uv1 = null, float[] uv2 = null, float[] uv3 = null)
            {
                if (positions == null || positions.Length == 0 || positions.Length % 3 != 0)
                    throw new ArgumentException("Positions must contain xyz values", nameof(positions));
                if (triangles == null || triangles.Length == 0 || triangles.Length % 3 != 0)
                    throw new ArgumentException("Indices must contain triangles", nameof(triangles));
                int count = positions.Length / 3;
                Optional(normals, checked(count * 3), nameof(normals));
                Optional(tangents, checked(count * 4), nameof(tangents));
                Optional(colors, checked(count * 4), nameof(colors));
                Optional(uv0, checked(count * 2), nameof(uv0)); Optional(uv1, checked(count * 2), nameof(uv1));
                Optional(uv2, checked(count * 2), nameof(uv2)); Optional(uv3, checked(count * 2), nameof(uv3));
                return Check(ob_fbx_add_mesh(this, name, material, count, triangles.Length, positions,
                    normals, tangents, colors, uv0, uv1, uv2, uv3, triangles));
            }
            internal int AddNode(string name, int parent, int mesh, float[] matrix)
            {
                Require(matrix, 16, nameof(matrix));
                return Check(ob_fbx_add_node(this, name, parent, mesh, matrix));
            }
            internal void Write(string path, bool binary) => Check(ob_fbx_write(this, path, binary ? 1 : 0));
        }

        static void Require(float[] values, int length, string name)
        {
            if (values == null || values.Length != length) throw new ArgumentException($"Expected {length} values", name);
        }
        static void Optional(float[] values, int length, string name)
        {
            if (values != null) Require(values, length, name);
        }
        static IOException Error() => new IOException($"Assimp: {Utf8(ob_fbx_error())}");
        static int Check(int result) { if (result < 0) throw Error(); return result; }
        internal static string Utf8(IntPtr pointer)
        {
            if (pointer == IntPtr.Zero) return "";
            int length = 0;
            while (length < 65536 && Marshal.ReadByte(pointer, length) != 0) ++length;
            if (length == 65536) throw new InvalidDataException("Native Assimp string exceeds its limit");
            var bytes = new byte[length]; Marshal.Copy(pointer, bytes, 0, length);
            return Encoding.UTF8.GetString(bytes);
        }
        internal static float[] Floats(IntPtr pointer, int count)
        {
            if (pointer == IntPtr.Zero) return null;
            var values = new float[count]; Marshal.Copy(pointer, values, 0, count); return values;
        }
        internal static int[] Integers(IntPtr pointer, int count)
        {
            if (pointer == IntPtr.Zero && count != 0) throw new InvalidDataException("Missing native Assimp index buffer");
            var values = new int[count]; if (count != 0) Marshal.Copy(pointer, values, 0, count); return values;
        }

        [DllImport(Library, CallingConvention = Convention)] static extern int ob_material_texture_layer(Scene scene, int material, int slot, int layer, out MaterialTextureInfo info);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_set_material_texture_layer(Scene scene, int material, int slot, int layer, ref MaterialTextureInfo info);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_set_mesh_uv(Scene scene, int mesh, int channel, int vertices, [In] float[] uv);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_material_extensions(Scene scene, int material, out MaterialExtensions info);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_set_material_extensions(Scene scene, int material, ref MaterialExtensions info);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_fbx_abi();
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_assimp_supports_extension([MarshalAs(UnmanagedType.LPUTF8Str)] string extension);
        [DllImport(Library, CallingConvention = Convention)] static extern IntPtr ob_fbx_error();
        [DllImport(Library, CallingConvention = Convention)] static extern IntPtr ob_fbx_load([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
        [DllImport(Library, CallingConvention = Convention)] static extern IntPtr ob_fbx_create();
        [DllImport(Library, CallingConvention = Convention)] static extern void ob_fbx_release(IntPtr scene);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_fbx_counts(Scene scene, out int meshes, out int materials, out int nodes);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_fbx_settings(Scene scene, out Settings settings);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_fbx_mesh(Scene scene, int index, out MeshInfo mesh);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_fbx_material(Scene scene, int index, out MaterialInfo material);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_fbx_material_texture(Scene scene, int material, int slot, out MaterialTextureInfo info);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_fbx_set_material_texture(Scene scene, int material, int slot, ref MaterialTextureInfo info);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_fbx_set_material_details(Scene scene, int material, ref MaterialInfo info);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_fbx_node(Scene scene, int index, out NodeInfo node);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_fbx_texture(Scene scene, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, out TextureInfo texture);
        [DllImport(Library, CallingConvention = Convention)]
        static extern int ob_fbx_add_material(Scene scene,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [In] float[] color, [In] float[] emission,
            float metallic, float roughness, [MarshalAs(UnmanagedType.LPUTF8Str)] string blend, [MarshalAs(UnmanagedType.LPUTF8Str)] string texture,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string normalTexture);
        [DllImport(Library, CallingConvention = Convention)]
        static extern int ob_fbx_add_mesh(Scene scene,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int material, int vertices, int indices,
            [In] float[] positions, [In] float[] normals, [In] float[] tangents, [In] float[] colors,
            [In] float[] uv0, [In] float[] uv1, [In] float[] uv2, [In] float[] uv3, [In] int[] triangles);
        [DllImport(Library, CallingConvention = Convention)]
        static extern int ob_fbx_add_node(Scene scene,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int parent, int mesh, [In] float[] matrix);
        [DllImport(Library, CallingConvention = Convention)]
        static extern int ob_fbx_write(Scene scene,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int binary);
    }
}
