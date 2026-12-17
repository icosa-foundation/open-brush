// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
Shader "OpenBrush/ImportedModel" {
    Properties {
        baseColorFactor ("Base colour", Color) = (1,1,1,1)
        metallicFactor ("Metallic", Range(0,1)) = 0
        roughnessFactor ("Roughness", Range(0,1)) = 1
        specularFactor ("Specular", Color) = (0.04,0.04,0.04,1)
        shininessFactor ("Phong exponent", Float) = 1
        [HDR] emissiveFactor ("Emission", Color) = (0,0,0,1)
        bumpScale ("Bump height scale", Float) = 1
        [HideInInspector] _BumpUnitScale ("Bump units", Float) = 1
        [HideInInspector] _MappingBoundsMin ("Projection minimum", Vector) = (0,0,0,0)
        [HideInInspector] _MappingBoundsSize ("Projection size", Vector) = (1,1,1,0)
        normalScale ("Normal scale", Float) = 1
        occlusionStrength ("Occlusion strength", Range(0,1)) = 1
        [HideInInspector] _AlphaMode ("Alpha mode", Float) = 0
        [HideInInspector] _Cutoff ("Alpha cutoff", Float) = 0.5
        [HideInInspector] _SrcBlend ("Source blend", Float) = 1
        [HideInInspector] _DstBlend ("Destination blend", Float) = 0
        [HideInInspector] _ZWrite ("Depth write", Float) = 1
        [HideInInspector] _AssimpDebug ("Material diagnostic output", Float) = 0
        baseColorTexture ("BaseColor", 2D) = "white" {}
        [HideInInspector] _BaseColorEnabled ("BaseColor enabled", Float) = 0
        [HideInInspector] _BaseColorUv ("BaseColor UV", Float) = 0
        [HideInInspector] _BaseColorRow0 ("BaseColor UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _BaseColorRow1 ("BaseColor UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _BaseColorOptions ("BaseColor wrapping/flags/strength", Vector) = (0,0,0,1)
        [HideInInspector] _BaseColorOperation ("BaseColor operation", Float) = 0
        normalTexture ("Normal", 2D) = "white" {}
        [HideInInspector] _NormalEnabled ("Normal enabled", Float) = 0
        [HideInInspector] _NormalUv ("Normal UV", Float) = 0
        [HideInInspector] _NormalRow0 ("Normal UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _NormalRow1 ("Normal UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _NormalOptions ("Normal wrapping/flags/strength", Vector) = (0,0,0,1)
        [HideInInspector] _NormalOperation ("Normal operation", Float) = 0
        heightTexture ("Height", 2D) = "white" {}
        [HideInInspector] _HeightEnabled ("Height enabled", Float) = 0
        [HideInInspector] _HeightUv ("Height UV", Float) = 0
        [HideInInspector] _HeightRow0 ("Height UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _HeightRow1 ("Height UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _HeightOptions ("Height wrapping/flags/strength", Vector) = (0,0,0,1)
        [HideInInspector] _HeightOperation ("Height operation", Float) = 0
        emissiveTexture ("Emission", 2D) = "white" {}
        [HideInInspector] _EmissionEnabled ("Emission enabled", Float) = 0
        [HideInInspector] _EmissionUv ("Emission UV", Float) = 0
        [HideInInspector] _EmissionRow0 ("Emission UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _EmissionRow1 ("Emission UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _EmissionOptions ("Emission wrapping/flags/strength", Vector) = (0,0,0,1)
        [HideInInspector] _EmissionOperation ("Emission operation", Float) = 0
        metallicTexture ("Metallic", 2D) = "white" {}
        [HideInInspector] _MetallicEnabled ("Metallic enabled", Float) = 0
        [HideInInspector] _MetallicUv ("Metallic UV", Float) = 0
        [HideInInspector] _MetallicRow0 ("Metallic UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _MetallicRow1 ("Metallic UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _MetallicOptions ("Metallic wrapping/flags/strength", Vector) = (0,0,0,1)
        [HideInInspector] _MetallicOperation ("Metallic operation", Float) = 0
        roughnessTexture ("Roughness", 2D) = "white" {}
        [HideInInspector] _RoughnessEnabled ("Roughness enabled", Float) = 0
        [HideInInspector] _RoughnessUv ("Roughness UV", Float) = 0
        [HideInInspector] _RoughnessRow0 ("Roughness UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _RoughnessRow1 ("Roughness UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _RoughnessOptions ("Roughness wrapping/flags/strength", Vector) = (0,0,0,1)
        [HideInInspector] _RoughnessOperation ("Roughness operation", Float) = 0
        occlusionTexture ("Occlusion", 2D) = "white" {}
        [HideInInspector] _OcclusionEnabled ("Occlusion enabled", Float) = 0
        [HideInInspector] _OcclusionUv ("Occlusion UV", Float) = 0
        [HideInInspector] _OcclusionRow0 ("Occlusion UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _OcclusionRow1 ("Occlusion UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _OcclusionOptions ("Occlusion wrapping/flags/strength", Vector) = (0,0,0,1)
        [HideInInspector] _OcclusionOperation ("Occlusion operation", Float) = 0
        opacityTexture ("Opacity", 2D) = "white" {}
        [HideInInspector] _OpacityEnabled ("Opacity enabled", Float) = 0
        [HideInInspector] _OpacityUv ("Opacity UV", Float) = 0
        [HideInInspector] _OpacityRow0 ("Opacity UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _OpacityRow1 ("Opacity UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _OpacityOptions ("Opacity wrapping/flags/strength", Vector) = (0,0,0,1)
        [HideInInspector] _OpacityOperation ("Opacity operation", Float) = 0
        specularTexture ("Specular", 2D) = "white" {}
        [HideInInspector] _SpecularEnabled ("Specular enabled", Float) = 0
        [HideInInspector] _SpecularUv ("Specular UV", Float) = 0
        [HideInInspector] _SpecularRow0 ("Specular UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _SpecularRow1 ("Specular UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _SpecularOptions ("Specular wrapping/flags/strength", Vector) = (0,0,0,1)
        [HideInInspector] _SpecularOperation ("Specular operation", Float) = 0
        shininessTexture ("Shininess", 2D) = "white" {}
        [HideInInspector] _ShininessEnabled ("Shininess enabled", Float) = 0
        [HideInInspector] _ShininessUv ("Shininess UV", Float) = 0
        [HideInInspector] _ShininessRow0 ("Shininess UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _ShininessRow1 ("Shininess UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _ShininessOptions ("Shininess wrapping/flags/strength", Vector) = (0,0,0,1)
        [HideInInspector] _ShininessOperation ("Shininess operation", Float) = 0
        metallicRoughnessTexture ("MetallicRoughness", 2D) = "white" {}
        [HideInInspector] _MetallicRoughnessEnabled ("MetallicRoughness enabled", Float) = 0
        [HideInInspector] _MetallicRoughnessUv ("MetallicRoughness UV", Float) = 0
        [HideInInspector] _MetallicRoughnessRow0 ("MetallicRoughness UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _MetallicRoughnessRow1 ("MetallicRoughness UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _MetallicRoughnessOptions ("MetallicRoughness wrapping/flags/strength", Vector) = (0,0,0,1)
        [HideInInspector] _MetallicRoughnessOperation ("MetallicRoughness operation", Float) = 0
        [HideInInspector] _BaseColorProjection ("BaseColor projection", Vector) = (0,0,1,0)
        [HideInInspector] _NormalProjection ("Normal projection", Vector) = (0,0,1,0)
        [HideInInspector] _EmissionProjection ("Emission projection", Vector) = (0,0,1,0)
        [HideInInspector] _MetallicProjection ("Metallic projection", Vector) = (0,0,1,0)
        [HideInInspector] _RoughnessProjection ("Roughness projection", Vector) = (0,0,1,0)
        [HideInInspector] _OcclusionProjection ("Occlusion projection", Vector) = (0,0,1,0)
        [HideInInspector] _OpacityProjection ("Opacity projection", Vector) = (0,0,1,0)
        [HideInInspector] _SpecularProjection ("Specular projection", Vector) = (0,0,1,0)
        [HideInInspector] _ShininessProjection ("Shininess projection", Vector) = (0,0,1,0)
        [HideInInspector] _MetallicRoughnessProjection ("MetallicRoughness projection", Vector) = (0,0,1,0)
        [HideInInspector] _HeightProjection ("Height projection", Vector) = (0,0,1,0)
        [HideInInspector] _ColorLayerImages ("Colour layers", 2DArray) = "" {}
        [HideInInspector] _DataLayerImages ("Data layers", 2DArray) = "" {}
        [HideInInspector] _LayerMetadata ("Layer metadata", 2D) = "black" {}
        [HideInInspector] _LayerMetadataWidth ("Metadata width", Float) = 1
        [HideInInspector] _BaseColorLayerStart ("BaseColor layer start", Float) = 0
        [HideInInspector] _BaseColorLayerCount ("BaseColor layer count", Float) = 0
        [HideInInspector] _NormalLayerStart ("Normal layer start", Float) = 0
        [HideInInspector] _NormalLayerCount ("Normal layer count", Float) = 0
        [HideInInspector] _EmissionLayerStart ("Emission layer start", Float) = 0
        [HideInInspector] _EmissionLayerCount ("Emission layer count", Float) = 0
        [HideInInspector] _MetallicLayerStart ("Metallic layer start", Float) = 0
        [HideInInspector] _MetallicLayerCount ("Metallic layer count", Float) = 0
        [HideInInspector] _RoughnessLayerStart ("Roughness layer start", Float) = 0
        [HideInInspector] _RoughnessLayerCount ("Roughness layer count", Float) = 0
        [HideInInspector] _OcclusionLayerStart ("Occlusion layer start", Float) = 0
        [HideInInspector] _OcclusionLayerCount ("Occlusion layer count", Float) = 0
        [HideInInspector] _OpacityLayerStart ("Opacity layer start", Float) = 0
        [HideInInspector] _OpacityLayerCount ("Opacity layer count", Float) = 0
        [HideInInspector] _SpecularLayerStart ("Specular layer start", Float) = 0
        [HideInInspector] _SpecularLayerCount ("Specular layer count", Float) = 0
        [HideInInspector] _ShininessLayerStart ("Shininess layer start", Float) = 0
        [HideInInspector] _ShininessLayerCount ("Shininess layer count", Float) = 0
        [HideInInspector] _MetallicRoughnessLayerStart ("MetallicRoughness layer start", Float) = 0
        [HideInInspector] _MetallicRoughnessLayerCount ("MetallicRoughness layer count", Float) = 0
        [HideInInspector] _HeightLayerStart ("Height layer start", Float) = 0
        [HideInInspector] _HeightLayerCount ("Height layer count", Float) = 0
        [HideInInspector] _LayerTotal ("Layer total", Float) = 0
        [HideInInspector] _AdvancedLayerStart ("Advanced layer start", Float) = 0
        clearcoatFactor ("Clearcoat", Range(0,1)) = 0
        clearcoatRoughness ("Clearcoat roughness", Range(0,1)) = 0
        clearcoatNormalScale ("Clearcoat normal scale", Float) = 1
        sheenColor ("Sheen colour", Color) = (0,0,0,1)
        sheenRoughness ("Sheen roughness", Range(0,1)) = 1
        transmissionFactor ("Transmission", Range(0,1)) = 0
        thicknessFactor ("Volume thickness", Float) = 0
        attenuationColor ("Volume attenuation", Color) = (1,1,1,1)
        attenuationDistance ("Attenuation distance", Float) = 1000000
        ior ("Index of refraction", Float) = 1.5
        anisotropyFactor ("Anisotropy", Range(0,1)) = 0
        anisotropyRotation ("Anisotropy rotation", Float) = 0
        specularWeight ("Specular weight", Range(0,1)) = 1
        physicalSpecularColor ("Physical specular colour", Color) = (1,1,1,1)
        [HideInInspector] _PhysicalSpecular ("Physical specular workflow", Float) = 0
        [HideInInspector] _Unlit ("Unlit", Float) = 0
        [HideInInspector] _UseRefraction ("Use available scene colour", Float) = 0
        [HideInInspector] _ClearcoatEnabled ("Clearcoat enabled", Float) = 0
        [HideInInspector] _ClearcoatUv ("Clearcoat UV", Float) = 0
        [HideInInspector] _ClearcoatRow0 ("Clearcoat UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _ClearcoatRow1 ("Clearcoat UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _ClearcoatOptions ("Clearcoat options", Vector) = (0,0,0,1)
        [HideInInspector] _ClearcoatOperation ("Clearcoat operation", Float) = 0
        [HideInInspector] _ClearcoatProjection ("Clearcoat projection", Vector) = (0,0,1,0)
        [HideInInspector] _ClearcoatLayerStart ("Clearcoat layer start", Float) = 0
        [HideInInspector] _ClearcoatLayerCount ("Clearcoat layer count", Float) = 0
        [HideInInspector] _ClearcoatRoughnessEnabled ("ClearcoatRoughness enabled", Float) = 0
        [HideInInspector] _ClearcoatRoughnessUv ("ClearcoatRoughness UV", Float) = 0
        [HideInInspector] _ClearcoatRoughnessRow0 ("ClearcoatRoughness UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _ClearcoatRoughnessRow1 ("ClearcoatRoughness UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _ClearcoatRoughnessOptions ("ClearcoatRoughness options", Vector) = (0,0,0,1)
        [HideInInspector] _ClearcoatRoughnessOperation ("ClearcoatRoughness operation", Float) = 0
        [HideInInspector] _ClearcoatRoughnessProjection ("ClearcoatRoughness projection", Vector) = (0,0,1,0)
        [HideInInspector] _ClearcoatRoughnessLayerStart ("ClearcoatRoughness layer start", Float) = 0
        [HideInInspector] _ClearcoatRoughnessLayerCount ("ClearcoatRoughness layer count", Float) = 0
        [HideInInspector] _ClearcoatNormalEnabled ("ClearcoatNormal enabled", Float) = 0
        [HideInInspector] _ClearcoatNormalUv ("ClearcoatNormal UV", Float) = 0
        [HideInInspector] _ClearcoatNormalRow0 ("ClearcoatNormal UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _ClearcoatNormalRow1 ("ClearcoatNormal UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _ClearcoatNormalOptions ("ClearcoatNormal options", Vector) = (0,0,0,1)
        [HideInInspector] _ClearcoatNormalOperation ("ClearcoatNormal operation", Float) = 0
        [HideInInspector] _ClearcoatNormalProjection ("ClearcoatNormal projection", Vector) = (0,0,1,0)
        [HideInInspector] _ClearcoatNormalLayerStart ("ClearcoatNormal layer start", Float) = 0
        [HideInInspector] _ClearcoatNormalLayerCount ("ClearcoatNormal layer count", Float) = 0
        [HideInInspector] _SheenColorEnabled ("SheenColor enabled", Float) = 0
        [HideInInspector] _SheenColorUv ("SheenColor UV", Float) = 0
        [HideInInspector] _SheenColorRow0 ("SheenColor UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _SheenColorRow1 ("SheenColor UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _SheenColorOptions ("SheenColor options", Vector) = (0,0,0,1)
        [HideInInspector] _SheenColorOperation ("SheenColor operation", Float) = 0
        [HideInInspector] _SheenColorProjection ("SheenColor projection", Vector) = (0,0,1,0)
        [HideInInspector] _SheenColorLayerStart ("SheenColor layer start", Float) = 0
        [HideInInspector] _SheenColorLayerCount ("SheenColor layer count", Float) = 0
        [HideInInspector] _SheenRoughnessEnabled ("SheenRoughness enabled", Float) = 0
        [HideInInspector] _SheenRoughnessUv ("SheenRoughness UV", Float) = 0
        [HideInInspector] _SheenRoughnessRow0 ("SheenRoughness UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _SheenRoughnessRow1 ("SheenRoughness UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _SheenRoughnessOptions ("SheenRoughness options", Vector) = (0,0,0,1)
        [HideInInspector] _SheenRoughnessOperation ("SheenRoughness operation", Float) = 0
        [HideInInspector] _SheenRoughnessProjection ("SheenRoughness projection", Vector) = (0,0,1,0)
        [HideInInspector] _SheenRoughnessLayerStart ("SheenRoughness layer start", Float) = 0
        [HideInInspector] _SheenRoughnessLayerCount ("SheenRoughness layer count", Float) = 0
        [HideInInspector] _TransmissionEnabled ("Transmission enabled", Float) = 0
        [HideInInspector] _TransmissionUv ("Transmission UV", Float) = 0
        [HideInInspector] _TransmissionRow0 ("Transmission UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _TransmissionRow1 ("Transmission UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _TransmissionOptions ("Transmission options", Vector) = (0,0,0,1)
        [HideInInspector] _TransmissionOperation ("Transmission operation", Float) = 0
        [HideInInspector] _TransmissionProjection ("Transmission projection", Vector) = (0,0,1,0)
        [HideInInspector] _TransmissionLayerStart ("Transmission layer start", Float) = 0
        [HideInInspector] _TransmissionLayerCount ("Transmission layer count", Float) = 0
        [HideInInspector] _ThicknessEnabled ("Thickness enabled", Float) = 0
        [HideInInspector] _ThicknessUv ("Thickness UV", Float) = 0
        [HideInInspector] _ThicknessRow0 ("Thickness UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _ThicknessRow1 ("Thickness UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _ThicknessOptions ("Thickness options", Vector) = (0,0,0,1)
        [HideInInspector] _ThicknessOperation ("Thickness operation", Float) = 0
        [HideInInspector] _ThicknessProjection ("Thickness projection", Vector) = (0,0,1,0)
        [HideInInspector] _ThicknessLayerStart ("Thickness layer start", Float) = 0
        [HideInInspector] _ThicknessLayerCount ("Thickness layer count", Float) = 0
        [HideInInspector] _AnisotropyEnabled ("Anisotropy enabled", Float) = 0
        [HideInInspector] _AnisotropyUv ("Anisotropy UV", Float) = 0
        [HideInInspector] _AnisotropyRow0 ("Anisotropy UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _AnisotropyRow1 ("Anisotropy UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _AnisotropyOptions ("Anisotropy options", Vector) = (0,0,0,1)
        [HideInInspector] _AnisotropyOperation ("Anisotropy operation", Float) = 0
        [HideInInspector] _AnisotropyProjection ("Anisotropy projection", Vector) = (0,0,1,0)
        [HideInInspector] _AnisotropyLayerStart ("Anisotropy layer start", Float) = 0
        [HideInInspector] _AnisotropyLayerCount ("Anisotropy layer count", Float) = 0
        [HideInInspector] _SpecularWeightEnabled ("SpecularWeight enabled", Float) = 0
        [HideInInspector] _SpecularWeightUv ("SpecularWeight UV", Float) = 0
        [HideInInspector] _SpecularWeightRow0 ("SpecularWeight UV row 0", Vector) = (1,0,0,0)
        [HideInInspector] _SpecularWeightRow1 ("SpecularWeight UV row 1", Vector) = (0,1,0,0)
        [HideInInspector] _SpecularWeightOptions ("SpecularWeight options", Vector) = (0,0,0,1)
        [HideInInspector] _SpecularWeightOperation ("SpecularWeight operation", Float) = 0
        [HideInInspector] _SpecularWeightProjection ("SpecularWeight projection", Vector) = (0,0,1,0)
        [HideInInspector] _SpecularWeightLayerStart ("SpecularWeight layer start", Float) = 0
        [HideInInspector] _SpecularWeightLayerCount ("SpecularWeight layer count", Float) = 0
    }
    SubShader {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Cull Off
        HLSLINCLUDE
        #include "ImportedMaterial.hlsl"
        ENDHLSL
        Pass {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForwardOnly" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Forward
            #pragma multi_compile_local_fragment _ _SPECULAR_SETUP
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            ENDHLSL
        }
        Pass {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowVert
            #pragma fragment Depth
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            ENDHLSL
        }
        Pass {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Depth
            #pragma multi_compile_instancing
            ENDHLSL
        }
        Pass {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormalsOnly" }
            ZWrite On
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment DepthNormal
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            ENDHLSL
        }
        Pass {
            Name "MaterialData"
            Tags { "LightMode"="AssimpMaterialData" }
            Blend One Zero ZWrite Off ZTest Always
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment MaterialData
            #pragma multi_compile_instancing
            ENDHLSL
        }
    }
}
