// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using UnityEngine;

namespace TiltBrush
{
    internal static class AssimpPbrMaterial
    {
        internal static void Configure(Material material, AssimpNative.MaterialInfo core, AssimpNative.MaterialExtensions info)
        {
            material.SetFloat("clearcoatFactor", Mathf.Clamp01(info.Clearcoat));
            material.SetFloat("clearcoatRoughness", Mathf.Clamp01(info.ClearcoatRoughness));
            material.SetFloat("clearcoatNormalScale", info.ClearcoatNormalScale);
            material.SetColor("sheenColor", new Color(info.SheenR, info.SheenG, info.SheenB, 1));
            material.SetFloat("sheenRoughness", Mathf.Clamp01(info.SheenRoughness));
            material.SetFloat("transmissionFactor", Mathf.Clamp01(info.Transmission));
            material.SetFloat("_UseRefraction", 1);
            material.SetFloat("thicknessFactor", Mathf.Max(0, info.Thickness));
            material.SetColor("attenuationColor", new Color(info.AttenuationR, info.AttenuationG, info.AttenuationB, 1));
            material.SetFloat("attenuationDistance", info.AttenuationDistance > 0 && !float.IsInfinity(info.AttenuationDistance) ? info.AttenuationDistance : 1e30f);
            material.SetFloat("ior", Mathf.Max(.01f, info.Ior));
            material.SetFloat("anisotropyFactor", Mathf.Clamp01(info.Anisotropy));
            material.SetFloat("anisotropyRotation", info.AnisotropyRotation);
            material.SetFloat("specularWeight", Mathf.Clamp01(info.SpecularWeight));
            material.SetFloat("_Unlit", (info.Flags & 4) != 0 ? 1 : 0);
            bool physicalSpecular = (info.Flags & 4) == 0 && ((info.Flags & 2) != 0 || (info.Flags & 1) != 0 && (core.Properties & 8) == 0);
            material.SetFloat("_PhysicalSpecular", physicalSpecular ? 1 : 0);
            material.SetColor("physicalSpecularColor", (core.Properties & 1) != 0 ? new Color(core.SpecularR, core.SpecularG, core.SpecularB, 1) : Color.white);
            if (physicalSpecular) material.EnableKeyword("_SPECULAR_SETUP");
        }
        internal static void Preserve(DynamicExportableMaterial material, AssimpNative.MaterialExtensions info)
        {
            material.FloatParams["ClearcoatFactor"] = info.Clearcoat; material.FloatParams["ClearcoatRoughness"] = info.ClearcoatRoughness;
            material.FloatParams["ClearcoatNormalScale"] = info.ClearcoatNormalScale;
            material.FloatParams["SheenRoughness"] = info.SheenRoughness; material.FloatParams["TransmissionFactor"] = info.Transmission;
            material.FloatParams["ThicknessFactor"] = info.Thickness; material.FloatParams["AttenuationDistance"] = float.IsInfinity(info.AttenuationDistance) ? 1e30f : info.AttenuationDistance;
            material.FloatParams["Ior"] = info.Ior; material.FloatParams["Anisotropy"] = info.Anisotropy;
            material.FloatParams["AnisotropyRotation"] = info.AnisotropyRotation; material.FloatParams["SpecularWeight"] = info.SpecularWeight;
            material.ColorParams["SheenColor"] = new Color(info.SheenR, info.SheenG, info.SheenB, 1);
            material.ColorParams["AttenuationColor"] = new Color(info.AttenuationR, info.AttenuationG, info.AttenuationB, 1);
        }
    }
}
