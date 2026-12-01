// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using TiltBrushToolkit;
using Slot = TiltBrush.AssimpNative.MaterialSlot;
using TextureInfo = TiltBrush.AssimpNative.MaterialTextureInfo;
using UObject = UnityEngine.Object;

namespace TiltBrush
{
    // Independent map sampling avoids baking away differing UV sets and transforms.
    internal sealed class AssimpMaterialReader
    {
        internal const string ShaderName = "OpenBrush/ImportedModel";
        internal delegate Texture2D LoadTexture(string uri, bool linear, out string exportPath);
        internal sealed class Source
        {
            internal TextureInfo Info;
            internal string ExportPath;
            internal Texture2D Texture;
            internal int Layer;
            internal readonly List<Source> Additional = new List<Source>();
            internal IEnumerable<Source> All() { yield return this; foreach (var source in Additional) yield return source; }
        }
        readonly List<string> m_Warnings;
        readonly List<UObject> m_Created;
        readonly LoadTexture m_Load;
        readonly bool m_FbxBrushMetadata;
        readonly bool m_StlMaterial;
        internal AssimpMaterialReader(List<string> warnings, List<UObject> created, LoadTexture load,
            bool fbxBrushMetadata, bool stlMaterial = false)
        {
            m_Warnings = warnings; m_Created = created; m_Load = load; m_FbxBrushMetadata = fbxBrushMetadata;
            m_StlMaterial = stlMaterial;
        }
        internal Material Create(AssimpNative.Scene scene, int index, TbtSettings settings,
            ImportMaterialCollector collector, string directory, out AssimpImportedMaterial imported)
        {
            var info = scene.GetMaterial(index);
            if (m_StlMaterial)
            {
                // STL has no authored specular material. Assimp's synthetic white
                // specular would remove all diffuse colour in URP's specular workflow.
                info.SpecularR = info.SpecularG = info.SpecularB = 0.04f;
                info.SpecularStrength = 1;
                info.Metallic = 0; info.Roughness = 1;
                info.Properties |= 2 | 4; // Explicit neutral metallic/roughness defaults.
            }
            var extensions = scene.GetMaterialExtensions(index);
            string name = AssimpNative.Utf8(info.Name), blend = AssimpNative.Utf8(info.BlendMode);
            var sources = new Dictionary<Slot, Source>();
            foreach (Slot slot in Enum.GetValues(typeof(Slot)))
            {
                var first = scene.GetMaterialTexture(index, slot);
                if (!first.HasValue) continue;
                for (int layer = 0; layer < first.Value.Layers; layer++)
                {
                    var metadata = layer == 0 ? first : scene.GetMaterialTexture(index, slot, layer);
                    if (!metadata.HasValue) continue;
                    var detail = metadata.Value;
                    string uri = AssimpNative.Utf8(detail.Path);
                    var texture = m_Load(uri, slot != Slot.BaseColor && slot != Slot.Emission && slot != Slot.Specular && slot != Slot.SheenColor, out string path);
                    detail.Path = IntPtr.Zero;
                    var source = new Source { Info = detail, Texture = texture, ExportPath = path, Layer = layer };
                    if (layer == 0) sources.Add(slot, source); else sources[slot].Additional.Add(source);
                    if (detail.Mapping < 0 || detail.Mapping > 4 || detail.Mapping == 0 && (detail.UvChannel < 0 || detail.UvChannel > 7))
                        Warn(name, $"{slot} layer {layer} uses a custom procedural mapping or invalid UV channel; preserved for export");
                }
            }
            var material = MakeDisplayMaterial(info, sources, blend, extensions);
            material.name = name; m_Created.Add(material);
            foreach (string property in material.GetTexturePropertyNames())
            {
                var texture = material.GetTexture(property);
                if (texture is Texture2DArray || texture != null && texture.name == "Assimp layer metadata") m_Created.Add(texture);
            }
            bool transparent = material.GetFloat("_AlphaMode") == 2;
            var pbr = transparent ? settings.m_PbrBlendDoubleSided : settings.m_PbrOpaqueDoubleSided;
            var emission = new Color(info.EmissionR, info.EmissionG, info.EmissionB, 1);
            var exportable = new DynamicExportableMaterial(pbr.descriptor, name,
                collector.MakeDeterministicUniqueName(index, name), directory)
            {
                BaseColorFactor = new Color(info.R, info.G, info.B, Mathf.Clamp01(info.A)), BaseColorTex = null,
                MetallicFactor = info.Metallic, RoughnessFactor = info.Roughness,
                EmissiveFactor = Mathf.Max(info.EmissionR, info.EmissionG, info.EmissionB)
            };
            AssimpPbrMaterial.Preserve(exportable, extensions);
            foreach (var entry in sources) foreach (var source in entry.Value.All())
                if (!string.IsNullOrEmpty(source.ExportPath)) exportable.TextureUris[TextureKey(entry.Key, source.Layer)] = source.ExportPath;
            var layout = pbr.descriptor.VertexLayout;
            layout.texcoord0.size = layout.texcoord1.size = 0;
            layout.texcoord0.semantic = layout.texcoord1.semantic = GeometryPool.Semantic.XyIsUv;
            if (m_FbxBrushMetadata && BrushCatalog.m_Instance != null && name.Length >= 32 && Guid.TryParseExact(name.Substring(0, 32), "N", out Guid brushId))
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
            layout.bUseTangents |= sources.ContainsKey(Slot.Normal) || sources.ContainsKey(Slot.Height);
            layout.normalSemantic = GeometryPool.Semantic.UnitlessVector;
            info.Name = info.Texture = info.NormalTexture = info.BlendMode = IntPtr.Zero;
            imported = new AssimpImportedMaterial(exportable, name, emission, blend, layout)
            { Details = info, Extensions = extensions, Textures = sources, PackedUvs = true };
            collector.Add(material, imported);
            return material;
        }
        internal static Material MakeDisplayMaterial(AssimpNative.MaterialInfo info, Dictionary<Slot, Source> sources, string blend = "", AssimpNative.MaterialExtensions? extensions = null)
        {
            var shader = Resources.Load<Shader>("Assimp/ImportedModel");
            if (shader == null) throw new InvalidOperationException("The Assimp imported-model shader is missing");
            var material = new Material(shader);
            var extensionInfo = extensions ?? AssimpNative.MaterialExtensions.Default;
            bool useAlpha = sources.TryGetValue(Slot.BaseColor, out var albedo) && albedo.All().Any(source => (source.Info.Flags & 2) != 0 && (source.Info.Flags & 4) == 0);
            int alphaMode = info.AlphaMode >= 0 ? info.AlphaMode :
                info.A < 1 || sources.ContainsKey(Slot.Opacity) || useAlpha || blend == "AdditiveBlend" ? 2 : 0;
            if (extensionInfo.Transmission > 0) alphaMode = 2;
            material.SetFloat("_AlphaMode", alphaMode); material.SetFloat("_Cutoff", info.AlphaCutoff);
            material.SetFloat("_SrcBlend", (float)(alphaMode == 2 ? BlendMode.SrcAlpha : BlendMode.One));
            material.SetFloat("_DstBlend", (float)(alphaMode != 2 ? BlendMode.Zero : blend == "AdditiveBlend" ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            material.SetFloat("_ZWrite", alphaMode == 2 ? 0 : 1);
            material.renderQueue = (int)(alphaMode == 2 ? RenderQueue.Transparent : alphaMode == 1 ? RenderQueue.AlphaTest : RenderQueue.Geometry);
            material.SetOverrideTag("RenderType", alphaMode == 2 ? "Transparent" : alphaMode == 1 ? "TransparentCutout" : "Opaque");
            material.SetShaderPassEnabled("ShadowCaster", alphaMode != 2);
            material.SetShaderPassEnabled("DepthOnly", alphaMode != 2);
            material.SetShaderPassEnabled("DepthNormals", alphaMode != 2);
            material.SetColor("baseColorFactor", new Color(info.R, info.G, info.B, Mathf.Clamp01(info.A)));
            material.SetFloat("metallicFactor", Mathf.Clamp01(info.Metallic)); material.SetFloat("roughnessFactor", Mathf.Clamp01(info.Roughness));
            material.SetColor("emissiveFactor", new Color(info.EmissionR, info.EmissionG, info.EmissionB, 1));
            material.SetMatrix("_MappingToSource", Matrix4x4.identity);
            material.SetFloat("bumpScale", info.BumpScale);
            material.SetFloat("normalScale", info.NormalScale); material.SetFloat("occlusionStrength", info.OcclusionStrength);
            bool legacy = (info.Properties & 2) == 0 && !sources.ContainsKey(Slot.Metallic) && !sources.ContainsKey(Slot.MetallicRoughness) &&
                ((info.Properties & 9) != 0 || sources.ContainsKey(Slot.Specular) || sources.ContainsKey(Slot.Shininess));
            if (legacy) material.EnableKeyword("_SPECULAR_SETUP");
            var specular = (info.Properties & 1) != 0 || sources.ContainsKey(Slot.Specular)
                ? new Color(info.SpecularR, info.SpecularG, info.SpecularB, 1) : new Color(0.04f, 0.04f, 0.04f, 1);
            material.SetColor("specularFactor", specular * info.SpecularStrength);
            material.SetFloat("shininessFactor", (info.Properties & 8) != 0 ? Mathf.Max(0, info.Shininess) : 1);
            AssimpPbrMaterial.Configure(material, info, extensionInfo);
            foreach (var entry in sources) BindTexture(material, entry.Key, entry.Value);
            try { AssimpTextureStack.Bind(material, sources); }
            catch
            {
                if (Application.isPlaying) UObject.Destroy(material); else UObject.DestroyImmediate(material);
                throw;
            }
            return material;
        }
        internal static string TextureKey(Slot slot, int layer = 0) => $"{(slot == Slot.Normal ? "NormalTex" : $"{slot}Tex")}{(layer == 0 ? "" : $"Layer{layer}")}";
        internal static string TextureProperty(Slot slot) => slot == Slot.Emission ? "emissiveTexture" : $"{char.ToLowerInvariant(slot.ToString()[0])}{slot.ToString().Substring(1)}Texture";
        void Warn(string name, string message) => m_Warnings.Add($"Material '{name}': {message}");
        internal static void BindTexture(Material material, Slot slot, Source source)
        {
            var t = source.Info;
            if (source.Texture == null || t.Mapping < 0 || t.Mapping > 4 || (t.Mapping == 0 && (t.UvChannel < 0 || t.UvChannel > 7))) return;
            source.Texture.wrapModeU = Wrap(t.WrapU); source.Texture.wrapModeV = Wrap(t.WrapV);
            string prefix = $"_{slot}";
            if (AssimpTextureStack.UsesDirectTexture(slot)) material.SetTexture(TextureProperty(slot), source.Texture);
            material.SetFloat($"{prefix}Enabled", 1); material.SetFloat($"{prefix}Uv", t.UvChannel);
            UvRows(t, out var row0, out var row1);
            material.SetVector($"{prefix}Row0", row0); material.SetVector($"{prefix}Row1", row1);
            material.SetVector($"{prefix}Options", new Vector4(t.WrapU, t.WrapV, t.Flags, Mathf.Clamp01(t.Strength)));
            material.SetFloat($"{prefix}Operation", t.Operation);
            material.SetVector($"{prefix}Projection", new Vector4(t.Mapping, t.AxisX, t.AxisY, t.AxisZ));
        }
        static TextureWrapMode Wrap(int mode) => mode == 1 || mode == 3 ? TextureWrapMode.Clamp : mode == 2 ? TextureWrapMode.Mirror : TextureWrapMode.Repeat;
        internal static void UvRows(TextureInfo t, out Vector4 row0, out Vector4 row1)
        {
            // Assimp TextureTransform.cpp: centre * scale * rotation * -centre * translation.
            float c = Mathf.Cos(t.Rotation), s = Mathf.Sin(t.Rotation);
            row0 = new Vector4(t.ScaleX * c, -t.ScaleX * s,
                0.5f + t.ScaleX * (c * (t.OffsetX - 0.5f) - s * (t.OffsetY - 0.5f)), 0);
            row1 = new Vector4(t.ScaleY * s, t.ScaleY * c,
                0.5f + t.ScaleY * (s * (t.OffsetX - 0.5f) + c * (t.OffsetY - 0.5f)), 0);
        }
    }
}
