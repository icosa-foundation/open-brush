// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using UnityEngine;
using TiltBrushToolkit;
using UnityGLTF;
using Slot = TiltBrush.AssimpNative.MaterialSlot;
using TextureInfo = TiltBrush.AssimpNative.MaterialTextureInfo;
using UObject = UnityEngine.Object;

namespace TiltBrush
{
    // Uses the same runtime PBR shader as glTF without changing shared brush materials.
    internal sealed class AssimpMaterialReader
    {
        internal delegate Texture2D LoadTexture(string uri, bool linear, out string exportPath);
        internal sealed class Source
        {
            internal TextureInfo Info;
            internal string ExportPath;
            internal Texture2D Texture;
        }
        readonly List<string> m_Warnings;
        readonly List<UObject> m_Created;
        readonly LoadTexture m_Load;
        readonly bool m_PackedUvs;
        internal AssimpMaterialReader(List<string> warnings, List<UObject> created, LoadTexture load, bool packedUvs)
        {
            m_Warnings = warnings; m_Created = created; m_Load = load; m_PackedUvs = packedUvs;
        }
        internal Material Create(AssimpNative.Scene scene, int index, TbtSettings settings,
            ImportMaterialCollector collector, string directory, out AssimpImportedMaterial imported)
        {
            var info = scene.GetMaterial(index);
            string name = AssimpNative.Utf8(info.Name);
            var sources = new Dictionary<Slot, Source>();
            foreach (Slot slot in Enum.GetValues(typeof(Slot)))
            {
                var metadata = scene.GetMaterialTexture(index, slot);
                if (!metadata.HasValue) continue;
                var detail = metadata.Value;
                string uri = AssimpNative.Utf8(detail.Path);
                var texture = m_Load(uri, slot != Slot.BaseColor && slot != Slot.Emission && slot != Slot.Specular, out string path);
                detail.Path = IntPtr.Zero; // Never retain a borrowed native pointer.
                sources.Add(slot, new Source { Info = detail, Texture = texture, ExportPath = path });
                if (detail.Mapping != 0 || detail.UvChannel < 0 || detail.UvChannel > (m_PackedUvs ? 0 : 1))
                    Warn(name, $"{slot} uses an unsupported mapping or UV channel {detail.UvChannel}; preserved for export");
            }
            Source Get(Slot slot)
            {
                if (!sources.TryGetValue(slot, out var source) || source.Texture == null) return null;
                var t = source.Info;
                return t.Mapping == 0 && t.UvChannel >= 0 && t.UvChannel <= (m_PackedUvs ? 0 : 1) ? source : null;
            }
            bool transparent = info.AlphaMode == 2 || (info.AlphaMode < 0 &&
                (info.A < 1 || sources.ContainsKey(Slot.Opacity) || AssimpNative.Utf8(info.BlendMode) == "AdditiveBlend"));
            var pbr = transparent ? settings.m_PbrBlendDoubleSided : settings.m_PbrOpaqueDoubleSided;
            var map = new PBRGraphMap();
            var material = map.Material; material.name = name; m_Created.Add(material);
            map.DoubleSided = true; // Preserve the existing reference-model display convention.
            map.VertexColorsEnabled = true;
            map.AlphaMode = info.AlphaMode == 1 ? GLTF.Schema.AlphaMode.MASK : transparent ? GLTF.Schema.AlphaMode.BLEND : GLTF.Schema.AlphaMode.OPAQUE;
            map.AlphaCutoff = info.AlphaCutoff;
            map.BaseColorFactor = new Color(info.R, info.G, info.B, Mathf.Clamp01(info.A));
            map.MetallicFactor = Mathf.Clamp01(info.Metallic); map.RoughnessFactor = Mathf.Clamp01(info.Roughness);
            map.EmissiveFactor = new Color(info.EmissionR, info.EmissionG, info.EmissionB, 1);
            map.NormalTexScale = info.NormalScale; map.OcclusionTexStrength = info.OcclusionStrength;
            material.SetFloat("_NormalMapFormatXYZ", 1); // Runtime images are ordinary RGB normal maps.
            material.SetFloat("_QueueControl", 0); material.SetFloat("_BUILTIN_QueueControl", 0);
            Apply(material, "baseColorTexture", Get(Slot.BaseColor), name);
            Apply(material, "normalTexture", Get(Slot.Normal), name);
            Apply(material, "emissiveTexture", Get(Slot.Emission), name);
            Apply(material, "occlusionTexture", Get(Slot.Occlusion), name);
            var combined = Get(Slot.MetallicRoughness);
            if (combined != null) Apply(material, "metallicRoughnessTexture", combined, name);
            else
            {
                var metal = Get(Slot.Metallic); var rough = Get(Slot.Roughness);
                var packed = Pack(metal, rough, false, name);
                if (packed != null) Apply(material, "metallicRoughnessTexture", packed, name);
            }
            var opacity = Get(Slot.Opacity);
            if (opacity != null)
            {
                var packed = Pack(Get(Slot.BaseColor), opacity, true, name);
                if (packed != null) Apply(material, "baseColorTexture", packed, name);
            }
            if (sources.ContainsKey(Slot.Specular) || sources.ContainsKey(Slot.Shininess))
                Warn(name, "legacy specular/gloss maps are preserved for export; display uses the converted roughness factor");
            var exportable = new DynamicExportableMaterial(pbr.descriptor, name,
                collector.MakeDeterministicUniqueName(index, name), directory)
            {
                BaseColorFactor = map.BaseColorFactor, BaseColorTex = null,
                MetallicFactor = info.Metallic, RoughnessFactor = info.Roughness,
                EmissiveFactor = Mathf.Max(info.EmissionR, info.EmissionG, info.EmissionB)
            };
            foreach (var entry in sources)
                if (!string.IsNullOrEmpty(entry.Value.ExportPath)) exportable.TextureUris[TextureKey(entry.Key)] = entry.Value.ExportPath;
            var layout = pbr.descriptor.VertexLayout;
            layout.texcoord0.size = layout.texcoord1.size = 0;
            layout.texcoord0.semantic = layout.texcoord1.semantic = GeometryPool.Semantic.XyIsUv;
            if (m_PackedUvs && BrushCatalog.m_Instance != null && name.Length >= 32 && Guid.TryParseExact(name.Substring(0, 32), "N", out Guid brushId))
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
            layout.bUseColors = layout.bUseNormals = true;
            layout.bUseTangents |= Get(Slot.Normal) != null;
            layout.normalSemantic = GeometryPool.Semantic.UnitlessVector;
            info.Name = info.Texture = info.NormalTexture = info.BlendMode = IntPtr.Zero;
            string blend = AssimpNative.Utf8(scene.GetMaterial(index).BlendMode);
            imported = new AssimpImportedMaterial(exportable, name, map.EmissiveFactor,
                blend, layout)
            { Details = info, Textures = sources, PackedUvs = m_PackedUvs };
            collector.Add(material, imported);
            return material;
        }
        internal static string TextureKey(Slot slot) => slot == Slot.Normal ? "NormalTex" : $"{slot}Tex";
        void Warn(string name, string message) => m_Warnings.Add($"Material '{name}': {message}");
        void Apply(Material material, string property, Source source, string name)
        {
            if (source == null) return;
            var info = source.Info;
            material.SetTexture(property, source.Texture);
            material.SetFloat($"{property}TexCoord", info.UvChannel);
            source.Texture.wrapModeU = Wrap(info.WrapU); source.Texture.wrapModeV = Wrap(info.WrapV);
            // Assimp rotates around the texture centre. UnityGLTF rotates around the origin.
            if (Mathf.Abs(info.Rotation) > 1e-6f)
            {
                Warn(name, $"{property} rotation is preserved for export; display currently applies scale and offset only");
            }
            material.SetTextureScale(property, new Vector2(info.ScaleX, info.ScaleY));
            material.SetTextureOffset(property, new Vector2(info.OffsetX, info.OffsetY));
            if (info.ScaleX != 1 || info.ScaleY != 1 || info.OffsetX != 0 || info.OffsetY != 0)
                material.EnableKeyword("_TEXTURE_TRANSFORM");
            if ((info.Flags & 1) != 0 || info.Strength != 1 || info.WrapU == 3 || info.WrapV == 3)
                Warn(name, $"{property} has inversion, blending or decal settings outside the display mapping; preserved for export");
        }
        static TextureWrapMode Wrap(int mode) => mode == 1 || mode == 3 ? TextureWrapMode.Clamp : mode == 2 ? TextureWrapMode.Mirror : TextureWrapMode.Repeat;
        static bool SameCoordinates(TextureInfo a, TextureInfo b) => a.UvChannel == b.UvChannel && a.OffsetX == b.OffsetX &&
            a.OffsetY == b.OffsetY && a.ScaleX == b.ScaleX && a.ScaleY == b.ScaleY && a.Rotation == b.Rotation && a.WrapU == b.WrapU && a.WrapV == b.WrapV;
        Source Pack(Source first, Source second, bool opacity, string name)
        {
            if (first == null && second == null) return null;
            var reference = first ?? second;
            if (first != null && second != null && !SameCoordinates(first.Info, second.Info))
            {
                Warn(name, opacity ? "opacity and colour maps use different coordinates; opacity map preserved for export" :
                    "metallic and roughness maps use different coordinates; maps preserved for export");
                return null;
            }
            int width = Math.Max(first?.Texture.width ?? 1, second?.Texture.width ?? 1);
            int height = Math.Max(first?.Texture.height ?? 1, second?.Texture.height ?? 1);
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, true, !opacity);
            m_Created.Add(texture);
            var pixels = new Color[checked(width * height)];
            for (int y = 0; y < height; ++y) for (int x = 0; x < width; ++x)
            {
                float u = (x + 0.5f) / width, v = (y + 0.5f) / height;
                Color a = first?.Texture.GetPixelBilinear(u, v) ?? Color.white;
                Color b = second?.Texture.GetPixelBilinear(u, v) ?? Color.white;
                pixels[y * width + x] = opacity ? new Color(a.r, a.g, a.b, a.a * b.r) : new Color(1, b.r, a.r, 1);
            }
            texture.SetPixels(pixels); texture.Apply();
            return new Source { Texture = texture, Info = reference.Info };
        }
    }
}
