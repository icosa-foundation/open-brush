// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using Assimp;
using Slot = TiltBrush.AssimpData.MaterialSlot;

namespace TiltBrush
{
    internal sealed partial class AssimpImportScene
    {
        static MaterialProperty Property(Material m, string key, TextureType type = TextureType.None, int index = 0) => m.GetProperty(key, type, index);
        static float Number(Material m, string key, float fallback = 0, TextureType type = TextureType.None, int index = 0)
        {
            var property = Property(m, key, type, index);
            if (property == null) return fallback;
            switch (property.PropertyType)
            {
                case PropertyType.Float: return property.GetFloatValue();
                case PropertyType.Double: return (float)property.GetDoubleValue();
                case PropertyType.Integer: return property.GetIntegerValue();
                default: return fallback;
            }
        }
        static string Text(Material m, string key) => Property(m, key)?.GetStringValue() ?? "";
        static System.Numerics.Vector4 Color(Material m, string key, System.Numerics.Vector4 fallback) => Property(m, key)?.GetVector4Value() ?? fallback;
        internal string MaterialName(int index) => Data.Materials[index].Name;
        internal string MaterialBlend(int index) => Text(Data.Materials[index], "$raw.BlendMode");

        internal AssimpData.MaterialInfo GetMaterial(int index)
        {
            var m = Data.Materials[index];
            var color = Color(m, "$clr.base", Color(m, "$clr.diffuse", System.Numerics.Vector4.One));
            color.W = Number(m, "$mat.opacity", color.W);
            var emission = Color(m, "$clr.emissive", System.Numerics.Vector4.Zero) * Number(m, "$mat.emissiveIntensity", 1);
            var specular = Color(m, "$clr.specular", m.GetMaterialTextureCount(TextureType.Specular) > 0 ? System.Numerics.Vector4.One : System.Numerics.Vector4.Zero);
            float shininess = Number(m, "$mat.shininess");
            float roughness = Number(m, "$mat.roughnessFactor", 1);
            if (Property(m, "$mat.roughnessFactor") == null && m.GetMaterialTextureCount(TextureType.Roughness) == 0 && m.GetMaterialTextureCount(TextureType.GltfMetallicRoughness) == 0)
                roughness = (float)Math.Sqrt(2 / (Math.Max(0, shininess) + 2));
            string alpha = Text(m, "$mat.gltf.alphaMode");
            return new AssimpData.MaterialInfo
            {
                R = color.X, G = color.Y, B = color.Z, A = color.W, EmissionR = emission.X, EmissionG = emission.Y, EmissionB = emission.Z,
                Metallic = Number(m, "$mat.metallicFactor"), Roughness = roughness, Shininess = shininess,
                SpecularR = specular.X, SpecularG = specular.Y, SpecularB = specular.Z,
                SpecularStrength = Number(m, "$mat.shinpercent", 1), BumpScale = Number(m, "$mat.bumpscaling", 1),
                TwoSided = Property(m, "$mat.twosided")?.GetIntegerValue() ?? 0,
                NormalScale = Number(m, "$tex.scale", 1, TextureType.Normals), OcclusionStrength = Number(m, "$tex.strength", 1, TextureType.Lightmap),
                AlphaCutoff = Number(m, "$mat.gltf.alphaCutoff", .5f), AlphaMode = Property(m, "$mat.gltf.alphaMode") == null ? -1 : alpha == "MASK" ? 1 : alpha == "BLEND" ? 2 : 0,
                Properties = (Property(m, "$clr.specular") != null ? 1 : 0) | (Property(m, "$mat.metallicFactor") != null ? 2 : 0) |
                    (Property(m, "$mat.roughnessFactor") != null ? 4 : 0) | (Property(m, "$mat.shininess") != null ? 8 : 0)
            };
        }

        internal AssimpData.MaterialExtensions GetMaterialExtensions(int index)
        {
            var m = Data.Materials[index];
            var info = AssimpData.MaterialExtensions.Default;
            info.Clearcoat = Number(m, "$mat.clearcoat.factor"); info.ClearcoatRoughness = Number(m, "$mat.clearcoat.roughnessFactor");
            info.ClearcoatNormalScale = Number(m, "$tex.scale", 1, TextureType.Clearcoat, 2);
            var sheen = Color(m, "$clr.sheen.factor", System.Numerics.Vector4.Zero);
            info.SheenR = sheen.X; info.SheenG = sheen.Y; info.SheenB = sheen.Z;
            info.SheenRoughness = Number(m, "$mat.sheen.roughnessFactor", 1);
            info.Transmission = Number(m, "$mat.transmission.factor"); info.Thickness = Number(m, "$mat.volume.thicknessFactor");
            var attenuation = Color(m, "$mat.volume.attenuationColor", System.Numerics.Vector4.One);
            info.AttenuationR = attenuation.X; info.AttenuationG = attenuation.Y; info.AttenuationB = attenuation.Z;
            info.AttenuationDistance = Number(m, "$mat.volume.attenuationDistance", float.PositiveInfinity);
            info.Ior = Number(m, "$mat.refracti", 1.5f); info.Anisotropy = Number(m, "$mat.anisotropyFactor");
            info.AnisotropyRotation = Number(m, "$mat.anisotropyRotation"); info.SpecularWeight = Number(m, "$mat.specularFactor", 1);
            info.Flags = (Property(m, "$mat.refracti") != null ? 1 : 0) | (Property(m, "$mat.specularFactor") != null ? 2 : 0) |
                ((Property(m, "$mat.shadingm")?.GetIntegerValue() ?? 3) == (int)ShadingMode.NoShading ? 4 : 0);
            return info;
        }

        internal (string Path, AssimpData.MaterialTextureInfo Info)? GetMaterialTexture(int material, Slot slot, int layer = 0)
        {
            if (layer < 0) throw new ArgumentOutOfRangeException(nameof(layer));
            var m = Data.Materials[material];
            bool specular = Property(m, "$mat.specularFactor") != null;
            TextureType type;
            switch (slot)
            {
                case Slot.BaseColor: type = TextureType.BaseColor; break;
                case Slot.Normal: type = TextureType.Normals; break;
                case Slot.Emission: type = TextureType.EmissionColor; break;
                case Slot.Metallic: type = TextureType.Metalness; break;
                case Slot.Roughness: type = (TextureType)16; break;
                case Slot.Occlusion: type = TextureType.AmbientOcclusion; break;
                case Slot.Opacity: type = TextureType.Opacity; break;
                case Slot.Specular: case Slot.SpecularWeight: type = TextureType.Specular; break;
                case Slot.Shininess: type = TextureType.Shininess; break;
                case Slot.MetallicRoughness: type = TextureType.GltfMetallicRoughness; break;
                case Slot.Height: type = TextureType.Height; break;
                case Slot.Clearcoat: case Slot.ClearcoatRoughness: case Slot.ClearcoatNormal: type = TextureType.Clearcoat; break;
                case Slot.SheenColor: case Slot.SheenRoughness: type = TextureType.Sheen; break;
                case Slot.Transmission: case Slot.Thickness: type = TextureType.Transmission; break;
                case Slot.Anisotropy: type = TextureType.Anisotropy; break;
                default: throw new ArgumentOutOfRangeException(nameof(slot));
            }
            if (m.GetMaterialTextureCount(type) == 0)
            {
                if (slot == Slot.BaseColor) type = m.GetMaterialTextureCount(TextureType.Diffuse) > 0 ? TextureType.Diffuse : TextureType.MayaBase;
                if (slot == Slot.Emission) type = TextureType.Emissive;
                if (slot == Slot.Occlusion) type = TextureType.Lightmap;
                if (slot == Slot.Specular && !specular) type = TextureType.MayaSpecularColor;
                if (slot == Slot.Roughness) type = TextureType.MayaSpecularRoughness;
            }
            int offset = slot == Slot.ClearcoatNormal ? 2 : slot == Slot.ClearcoatRoughness || slot == Slot.SheenRoughness || slot == Slot.Thickness || slot == Slot.Specular && specular ? 1 : 0;
            bool layered = slot <= Slot.Height && !(slot == Slot.Specular && specular) || slot == Slot.Anisotropy;
            int count = m.GetMaterialTextureCount(type);
            if (slot == Slot.SpecularWeight && !specular) count = 0;
            if (!layered) count = count > offset ? 1 : 0;
            if (layer >= count || !m.GetMaterialTexture(type, offset + layer, out var texture) || string.IsNullOrEmpty(texture.FilePath)) return null;
            var transform = Property(m, "$tex.uvtrafo", type, offset + layer)?.GetFloatArrayValue();
            var axis = Property(m, "$tex.mapaxis", type, offset + layer)?.GetVector3Value() ?? System.Numerics.Vector3.UnitY;
            return (texture.FilePath, new AssimpData.MaterialTextureInfo
            {
                UvChannel = texture.UVIndex, WrapU = (int)texture.WrapModeU, WrapV = (int)texture.WrapModeV, Mapping = (int)texture.Mapping,
                Flags = texture.Flags, Operation = (int)texture.Operation, Layers = count, Strength = Number(m, "$tex.blend", 1, type, offset + layer),
                OffsetX = transform?[0] ?? 0, OffsetY = transform?[1] ?? 0, ScaleX = transform?[2] ?? 1, ScaleY = transform?[3] ?? 1,
                Rotation = transform?[4] ?? 0, AxisX = axis.X, AxisY = axis.Y, AxisZ = axis.Z
            });
        }
    }
}
