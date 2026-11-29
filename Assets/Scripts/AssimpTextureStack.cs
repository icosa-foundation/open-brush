// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Slot = TiltBrush.AssimpNative.MaterialSlot;
using Source = TiltBrush.AssimpMaterialReader.Source;

namespace TiltBrush
{
    // Additional layers share two image arrays and a metadata texture, keeping GLES sampler use bounded.
    internal static class AssimpTextureStack
    {
        internal static bool UsesDirectTexture(Slot slot) => (int)slot < 7 || slot == Slot.MetallicRoughness;
        internal static bool Supported(Source source) => source.Texture != null && source.Info.Mapping >= 0 && source.Info.Mapping <= 4 &&
            (source.Info.Mapping != 0 || source.Info.UvChannel >= 0 && source.Info.UvChannel < 8);
        internal static void Bind(Material material, Dictionary<Slot, Source> sources)
        {
            var records = new List<(Source source, int slice, bool srgb, int role)>();
            var color = new List<Source>(); var data = new List<Source>();
            foreach (var entry in sources.OrderBy(entry => (int)entry.Key))
            {
                int start = records.Count;
                foreach (var source in entry.Value.All().Skip(UsesDirectTexture(entry.Key) ? 1 : 0))
                {
                    if (!Supported(source)) continue;
                    bool srgb = source.Texture.isDataSRGB;
                    var images = srgb ? color : data;
                    records.Add((source, images.Count, srgb, (int)entry.Key)); images.Add(source);
                }
                material.SetFloat($"_{entry.Key}LayerStart", start);
                material.SetFloat($"_{entry.Key}LayerCount", records.Count - start);
            }
            if (records.Count == 0) return;
            var created = new List<Texture>();
            try
            {
                var colorArray = Images(color, true); if (colorArray != null) { created.Add(colorArray); material.SetTexture("_ColorLayerImages", colorArray); }
                var dataArray = Images(data, false); if (dataArray != null) { created.Add(dataArray); material.SetTexture("_DataLayerImages", dataArray); }
                int pixels = checked(records.Count * 6), limit = Math.Max(1, SystemInfo.maxTextureSize);
                int width = Math.Min(limit, pixels), height = (pixels + width - 1) / width;
                if (height > limit) throw new InvalidOperationException("Material texture metadata exceeds the GPU texture-size limit");
                var values = new Color[checked(width * height)];
                for (int i = 0; i < records.Count; i++)
                {
                    var record = records[i]; var t = record.source.Info;
                    AssimpMaterialReader.UvRows(t, out var a, out var b);
                    values[i * 6] = new Color(a.x, a.y, a.z, t.UvChannel);
                    values[i * 6 + 1] = new Color(b.x, b.y, b.z, t.Mapping);
                    values[i * 6 + 2] = new Color(t.AxisX, t.AxisY, t.AxisZ, t.Flags);
                    values[i * 6 + 3] = new Color(t.WrapU, t.WrapV, Mathf.Clamp01(t.Strength), t.Operation);
                    values[i * 6 + 4] = new Color(record.slice, record.srgb ? 1 : 0, (int)record.source.Texture.filterMode, record.source.Texture.mipmapCount > 1 ? 1 : 0);
                    values[i * 6 + 5] = new Color(record.role, 0, 0, 0);
                }
                material.SetFloat("_LayerTotal", records.Count);
                int advancedStart = records.FindIndex(record => record.role >= 11);
                material.SetFloat("_AdvancedLayerStart", advancedStart >= 0 ? advancedStart : records.Count);
                var metadata = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true) { name = "Assimp layer metadata", filterMode = FilterMode.Point };
                created.Add(metadata); metadata.SetPixels(values); metadata.Apply(false, true);
                material.SetTexture("_LayerMetadata", metadata); material.SetFloat("_LayerMetadataWidth", width);
            }
            catch { foreach (var texture in created) Destroy(texture); throw; }
        }
        static Texture2DArray Images(List<Source> sources, bool srgb)
        {
            if (sources.Count == 0) return null;
            int limit = SystemInfo.maxTextureArraySlices;
            if (limit > 0 && sources.Count > limit) throw new InvalidOperationException($"Material requires {sources.Count} texture layers; GPU supports {limit} array slices");
            int width = sources.Max(s => s.Texture.width), height = sources.Max(s => s.Texture.height);
            bool highPrecision = sources.Any(s => s.Texture.format == TextureFormat.RGBAFloat || s.Texture.format == TextureFormat.RGBAHalf || s.Texture.format == TextureFormat.RFloat || s.Texture.format == TextureFormat.RHalf);
            var image = new Texture2DArray(width, height, sources.Count, highPrecision ? TextureFormat.RGBAHalf : TextureFormat.RGBA32, true, !srgb) { name = srgb ? "Assimp colour layers" : "Assimp data layers" };
            try
            {
                for (int layer = 0; layer < sources.Count; layer++)
                {
                    var source = sources[layer].Texture;
                    Color[] pixels;
                    if (source.width == width && source.height == height && !highPrecision)
                    {
                        image.SetPixels32(source.GetPixels32(), layer); continue;
                    }
                    if (source.width == width && source.height == height) pixels = source.GetPixels();
                    else
                    {
                        pixels = new Color[checked(width * height)];
                        var original = source.GetPixels();
                        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
                        {
                            float u = (x + .5f) * source.width / width - .5f, v = (y + .5f) * source.height / height - .5f;
                            int x0 = Mathf.FloorToInt(u), y0 = Mathf.FloorToInt(v);
                            Color Read(int px, int py)
                            {
                                px = Mathf.Clamp(px, 0, source.width - 1); py = Mathf.Clamp(py, 0, source.height - 1);
                                var c = original[py * source.width + px]; return srgb && QualitySettings.activeColorSpace == ColorSpace.Linear ? c.linear : c;
                            }
                            var a = Color.LerpUnclamped(Read(x0, y0), Read(x0 + 1, y0), u - x0);
                            var b = Color.LerpUnclamped(Read(x0, y0 + 1), Read(x0 + 1, y0 + 1), u - x0);
                            var c = Color.LerpUnclamped(a, b, v - y0);
                            pixels[y * width + x] = srgb && QualitySettings.activeColorSpace == ColorSpace.Linear ? c.gamma : c;
                        }
                    }
                    image.SetPixels(pixels, layer);
                }
                image.Apply(true, true); return image;
            }
            catch { Destroy(image); throw; }
        }
        static void Destroy(UnityEngine.Object obj) { if (Application.isPlaying) UnityEngine.Object.Destroy(obj); else UnityEngine.Object.DestroyImmediate(obj); }
    }
}
