// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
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
        internal AssimpNative.MaterialExtensions Extensions;
        internal bool PackedUvs = true;
        sealed class ExtraUvs { internal readonly List<Vector4>[] Channels = { new List<Vector4>(), new List<Vector4>() }; }
        readonly ConditionalWeakTable<GeometryPool, ExtraUvs> m_ExtraUvs = new ConditionalWeakTable<GeometryPool, ExtraUvs>();
        internal void CaptureExtraUvs(GeometryPool geometry, Mesh mesh)
        {
            // Assimp meshes each contain one material/submesh, so FromMesh preserves vertex order.
            if (mesh.subMeshCount != 1 || geometry.NumVerts != mesh.vertexCount) throw new InvalidOperationException("Assimp UV export vertex mapping changed");
            var extra = new ExtraUvs();
            mesh.GetUVs(2, extra.Channels[0]); mesh.GetUVs(3, extra.Channels[1]);
            if (extra.Channels[0].Count == 0 && extra.Channels[1].Count == 0) return;
            m_ExtraUvs.Remove(geometry); m_ExtraUvs.Add(geometry, extra);
        }
        internal void ExportExtraUvs(AssimpNative.Scene scene, int mesh, GeometryPool geometry)
        {
            if (!m_ExtraUvs.TryGetValue(geometry, out var extra)) return;
            for (int packed = 0; packed < 2; packed++)
            {
                var values = extra.Channels[packed];
                if (values.Count == 0) continue;
                for (int part = 0; part < 2; part++)
                {
                    var uv = new float[checked(values.Count * 2)];
                    for (int v = 0; v < values.Count; v++)
                    {
                        uv[v * 2] = values[v][part * 2]; uv[v * 2 + 1] = values[v][part * 2 + 1];
                    }
                    scene.SetMeshUv(mesh, 4 + packed * 2 + part, uv);
                }
            }
        }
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
