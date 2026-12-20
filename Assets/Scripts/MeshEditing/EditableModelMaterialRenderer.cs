// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0. See LICENSE for details.

using System;
using System.Linq;
using UnityEngine;

namespace TiltBrush.MeshEditing
{
    public static class EditableModelMaterialRenderer
    {
        public static EditableModelMaterialData Capture(Material material, Color color) => new EditableModelMaterialData
        {
            Unlit = material.shader.name.IndexOf("unlit", StringComparison.OrdinalIgnoreCase) >= 0,
            Transparent = color.a < 1f,
            Metallic = material.HasProperty("_Metallic") ? Mathf.Clamp01(material.GetFloat("_Metallic")) : 0f,
            Smoothness = material.HasProperty("_Glossiness") ? Mathf.Clamp01(material.GetFloat("_Glossiness"))
                : material.HasProperty("_Smoothness") ? Mathf.Clamp01(material.GetFloat("_Smoothness")) : .5f,
            Opacity = Mathf.Clamp01(color.a)
        };

        internal static bool NeedsBlending(EditableModelMaterialData settings) =>
            settings != null && settings.Transparent && settings.Opacity < 1f;

        internal static bool NeedsShell(EditableModelMaterialData settings) =>
            NeedsBlending(settings) && settings.TwoSided;

        private static Material Template(EditableModelMaterialData settings)
        {
            // Keep the opacity control enabled at 100%, but let the depth buffer resolve solid faces.
            bool blend = NeedsBlending(settings);
            return Resources.Load<Material>($"ShapeMaterials/{(settings.Unlit ? "Unlit" : "Lit")}{(blend ? "Transparent" : "Opaque")}")
                ?? throw new InvalidOperationException("Missing procedural material template");
        }

        internal static Material Create(EditableModelMaterialData settings, Color color)
        {
            settings.Validate();
            var material = new Material(Template(settings));
            PbrMaterialProperties.Apply(material, settings, color);
            return material;
        }

        public static void Apply(Material material, EditableModelMaterialData settings, Color color, Material fallback = null)
        {
            settings?.Validate();
            var template = settings == null ? fallback : Template(settings);
            if (template == null) throw new InvalidOperationException("Missing procedural material template");
            string[] keywords = material.shaderKeywords;
            material.shader = template.shader;
            material.CopyPropertiesFromMaterial(template);
            material.shaderKeywords = material.shaderKeywords.Union(keywords).ToArray();
            if (settings != null) PbrMaterialProperties.Apply(material, settings, color);
            else PbrMaterialProperties.ApplyColor(material, color);
        }
    }
}
