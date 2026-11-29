// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace TiltBrush
{
    // Preserve the file identity and layout while using the imported-model PBR material.
    internal sealed class AssimpImportedMaterial : IExportableMaterial
    {
        internal readonly string OriginalName;
        internal readonly Color Emission;
        readonly DynamicExportableMaterial m_Material;
        readonly ExportableMaterialBlendMode m_Blend;
        internal GeometryPool.VertexLayout Layout;
        internal AssimpNative.MaterialInfo Details;
        internal bool PackedUvs = true;
        internal Dictionary<AssimpNative.MaterialSlot, AssimpMaterialReader.Source> Textures;
        internal AssimpImportedMaterial(DynamicExportableMaterial material, string name, Color emission,
            string blend, GeometryPool.VertexLayout layout)
        {
            m_Material = material; OriginalName = name; Emission = emission; Layout = layout;
            m_Blend = Enum.TryParse(blend, out ExportableMaterialBlendMode parsed) ? parsed : material.BlendMode;
        }
        public Guid UniqueName => m_Material.UniqueName;
        public string DurableName => m_Material.DurableName;
        public ExportableMaterialBlendMode BlendMode => m_Blend;
        public float EmissiveFactor => m_Material.EmissiveFactor;
        public GeometryPool.VertexLayout VertexLayout => Layout;
        public bool HasExportTexture() => false;
        public string GetExportTextureFilename() => null;
        public bool SupportsDetailedMaterialInfo => true;
        public string VertShaderUri => m_Material.VertShaderUri;
        public string FragShaderUri => m_Material.FragShaderUri;
        public bool EnableCull => m_Material.EnableCull;
        public string UriBase => m_Material.UriBase;
        public Dictionary<string, string> TextureUris => m_Material.TextureUris;
        public Dictionary<string, Vector2> TextureSizes => m_Material.TextureSizes;
        public Dictionary<string, float> FloatParams => m_Material.FloatParams;
        public Dictionary<string, Vector3> VectorParams => m_Material.VectorParams;
        public Dictionary<string, Color> ColorParams => m_Material.ColorParams;
    }
}
