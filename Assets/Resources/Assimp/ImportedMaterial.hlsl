// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
#ifndef OB_IMPORTED_MATERIAL_INCLUDED
#define OB_IMPORTED_MATERIAL_INCLUDED
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
float ObSquare(float value) {return value*value;}
float ObPow5(float value) {float square=value*value;return square*square*value;}
CBUFFER_START(UnityPerMaterial)
float4 baseColorFactor, emissiveFactor, specularFactor;
float metallicFactor, roughnessFactor, shininessFactor, normalScale, occlusionStrength, bumpScale, _BumpUnitScale;
float4 _MappingBoundsMin, _MappingBoundsSize;
float4x4 _MappingToSource;
float _HeightEnabled, _HeightUv, _HeightOperation;
float4 _HeightRow0, _HeightRow1, _HeightOptions;
float _AlphaMode, _Cutoff, _SrcBlend, _DstBlend, _ZWrite, _AssimpDebug;
float _BaseColorEnabled, _BaseColorUv, _BaseColorOperation;
float4 _BaseColorRow0, _BaseColorRow1, _BaseColorOptions;
float _NormalEnabled, _NormalUv, _NormalOperation;
float4 _NormalRow0, _NormalRow1, _NormalOptions;
float _EmissionEnabled, _EmissionUv, _EmissionOperation;
float4 _EmissionRow0, _EmissionRow1, _EmissionOptions;
float _MetallicEnabled, _MetallicUv, _MetallicOperation;
float4 _MetallicRow0, _MetallicRow1, _MetallicOptions;
float _RoughnessEnabled, _RoughnessUv, _RoughnessOperation;
float4 _RoughnessRow0, _RoughnessRow1, _RoughnessOptions;
float _OcclusionEnabled, _OcclusionUv, _OcclusionOperation;
float4 _OcclusionRow0, _OcclusionRow1, _OcclusionOptions;
float _OpacityEnabled, _OpacityUv, _OpacityOperation;
float4 _OpacityRow0, _OpacityRow1, _OpacityOptions;
float _SpecularEnabled, _SpecularUv, _SpecularOperation;
float4 _SpecularRow0, _SpecularRow1, _SpecularOptions;
float _ShininessEnabled, _ShininessUv, _ShininessOperation;
float4 _ShininessRow0, _ShininessRow1, _ShininessOptions;
float _MetallicRoughnessEnabled, _MetallicRoughnessUv, _MetallicRoughnessOperation;
float4 _MetallicRoughnessRow0, _MetallicRoughnessRow1, _MetallicRoughnessOptions;
float4 _BaseColorProjection;
float4 _NormalProjection;
float4 _EmissionProjection;
float4 _MetallicProjection;
float4 _RoughnessProjection;
float4 _OcclusionProjection;
float4 _OpacityProjection;
float4 _SpecularProjection;
float4 _ShininessProjection;
float4 _MetallicRoughnessProjection;
float4 _HeightProjection;
float _LayerMetadataWidth,_LayerTotal,_AdvancedLayerStart;
float _BaseColorLayerStart, _BaseColorLayerCount;
float _NormalLayerStart, _NormalLayerCount;
float _EmissionLayerStart, _EmissionLayerCount;
float _MetallicLayerStart, _MetallicLayerCount;
float _RoughnessLayerStart, _RoughnessLayerCount;
float _OcclusionLayerStart, _OcclusionLayerCount;
float _OpacityLayerStart, _OpacityLayerCount;
float _SpecularLayerStart, _SpecularLayerCount;
float _ShininessLayerStart, _ShininessLayerCount;
float _MetallicRoughnessLayerStart, _MetallicRoughnessLayerCount;
float _HeightLayerStart, _HeightLayerCount;
float clearcoatFactor,clearcoatRoughness,clearcoatNormalScale,sheenRoughness,transmissionFactor,thicknessFactor,attenuationDistance,ior,anisotropyFactor,anisotropyRotation,specularWeight,_PhysicalSpecular,_Unlit,_UseRefraction;
float4 sheenColor,attenuationColor,physicalSpecularColor;
float _ClearcoatLayerStart, _ClearcoatLayerCount;
float _ClearcoatRoughnessLayerStart, _ClearcoatRoughnessLayerCount;
float _ClearcoatNormalLayerStart, _ClearcoatNormalLayerCount;
float _SheenColorLayerStart, _SheenColorLayerCount;
float _SheenRoughnessLayerStart, _SheenRoughnessLayerCount;
float _TransmissionLayerStart, _TransmissionLayerCount;
float _ThicknessLayerStart, _ThicknessLayerCount;
float _AnisotropyLayerStart, _AnisotropyLayerCount;
float _SpecularWeightLayerStart, _SpecularWeightLayerCount;
CBUFFER_END
TEXTURE2D(baseColorTexture); SAMPLER(sampler_baseColorTexture);
TEXTURE2D(heightTexture); SAMPLER(sampler_heightTexture);
TEXTURE2D(normalTexture); SAMPLER(sampler_normalTexture);
TEXTURE2D(emissiveTexture); SAMPLER(sampler_emissiveTexture);
TEXTURE2D(metallicTexture); SAMPLER(sampler_metallicTexture);
TEXTURE2D(roughnessTexture); SAMPLER(sampler_roughnessTexture);
TEXTURE2D(occlusionTexture); SAMPLER(sampler_occlusionTexture);
TEXTURE2D(opacityTexture); SAMPLER(sampler_opacityTexture);
TEXTURE2D(specularTexture); SAMPLER(sampler_specularTexture);
TEXTURE2D(shininessTexture); SAMPLER(sampler_shininessTexture);
TEXTURE2D(metallicRoughnessTexture); SAMPLER(sampler_metallicRoughnessTexture);

struct Attributes {
    float4 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float4 tangentOS : TANGENT;
    float4 uv0 : TEXCOORD0;
    float4 uv1 : TEXCOORD1;
    float4 uv2 : TEXCOORD2;
    float4 uv3 : TEXCOORD3;
    half4 color : COLOR;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};
struct Varyings {
    float4 positionCS : SV_POSITION;
    float4 uv0 : TEXCOORD0;
    float4 uv1 : TEXCOORD1;
    float3 positionWS : TEXCOORD2;
    half3 normalWS : TEXCOORD3;
    half4 tangentWS : TEXCOORD4;
    half4 fogAndVertexLight : TEXCOORD5;
    float4 shadowCoord : TEXCOORD6;
    float4 uv2 : TEXCOORD7;
    float4 uv3 : TEXCOORD8;
    float3 sourcePosition : TEXCOORD9;
    half3 sourceNormal : TEXCOORD10;
    half4 color : COLOR;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};
Varyings Vert(Attributes input) {
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    VertexPositionInputs position = GetVertexPositionInputs(input.positionOS.xyz);
    VertexNormalInputs normal = GetVertexNormalInputs(input.normalOS, input.tangentOS);
    output.positionCS = position.positionCS; output.positionWS = position.positionWS;
    output.normalWS = normal.normalWS;
    output.tangentWS = half4(normal.tangentWS, input.tangentOS.w * GetOddNegativeScale());
    output.uv2 = input.uv2; output.uv3 = input.uv3;
    output.sourcePosition = mul(_MappingToSource, input.positionOS).xyz;
    output.sourceNormal = mul((float3x3)_MappingToSource,input.normalOS);
    output.uv0 = input.uv0; output.uv1 = input.uv1; output.color = input.color;
    output.fogAndVertexLight = half4(ComputeFogFactor(position.positionCS.z), VertexLighting(position.positionWS, normal.normalWS));
    output.shadowCoord = GetShadowCoord(position);
    return output;
}
float2 SourceUv(Varyings i, float channel) {
    if (channel < 0.5) return i.uv0.xy;
    if (channel < 1.5) return i.uv0.zw;
    if (channel < 2.5) return i.uv1.xy;
    if (channel < 3.5) return i.uv1.zw;
    if (channel < 4.5) return i.uv2.xy;
    if (channel < 5.5) return i.uv2.zw;
    if (channel < 6.5) return i.uv3.xy;
    return i.uv3.zw;
}
float2 ProjectionUv(Varyings i, float4 projection) {
    float3 axis = projection.yzw;
    axis = dot(axis,axis) < 0.0001 ? float3(0,1,0) : normalize(axis);
    float3 u = normalize(cross(axis, abs(axis.y) > 0.99 ? float3(0,0,1) : float3(0,1,0)));
    float3 v = cross(u,axis);
    float3 p = (i.sourcePosition - _MappingBoundsMin.xyz) / max(abs(_MappingBoundsSize.xyz),0.000001) - 0.5;
    float3 q = float3(dot(p,u),dot(p,axis),dot(p,v));
    if (projection.x < 1.5) return float2(atan2(q.z,q.x) / TWO_PI + 0.5, atan2(q.y,length(q.xz)) / PI + 0.5);
    if (projection.x < 2.5) return float2(atan2(q.z,q.x) / TWO_PI + 0.5, q.y + 0.5);
    if (projection.x < 3.5) {
        float3 n = abs(float3(dot(i.sourceNormal,u),dot(i.sourceNormal,axis),dot(i.sourceNormal,v)));
        return n.x > n.y && n.x > n.z ? q.zy + 0.5 : n.y > n.z ? q.xz + 0.5 : q.xy + 0.5;
    }
    return q.xz + 0.5;
}
float2 MapUv(Varyings i, float channel, float4 row0, float4 row1, float4 projection) {
    float2 source = projection.x < 0.5 ? SourceUv(i,channel) : ProjectionUv(i,projection);
    float3 uv = float3(source,1);
    return float2(dot(row0.xyz,uv),dot(row1.xyz,uv));
}
float4 Combine(float4 baseValue, float4 t, float weight, float operation) {
    float4 mixed = baseValue * t;
    if (operation > 0.5 && operation < 1.5) mixed = baseValue + t;
    else if (operation < 2.5 && operation > 1.5) mixed = baseValue - t;
    else if (operation < 3.5 && operation > 2.5) mixed = baseValue / max(abs(t), 0.0001);
    else if (operation < 4.5 && operation > 3.5) mixed = baseValue + t - baseValue * t;
    else if (operation > 4.5) mixed = baseValue + t - 0.5;
    return lerp(baseValue, mixed, weight);
}
#include "ImportedLayers.hlsl"
#define DECLARE_MAP(ROLE, TEX) \
float4 Read##ROLE(Varyings i, out float weight) { \
    float4 value = float4(1,1,1,1); weight = 0; \
    UNITY_BRANCH if (_##ROLE##Enabled > 0.5) { \
        float2 uv = MapUv(i, _##ROLE##Uv, _##ROLE##Row0, _##ROLE##Row1, _##ROLE##Projection); \
        bool outside = (_##ROLE##Options.x > 2.5 && (uv.x < 0 || uv.x > 1)) || \
            (_##ROLE##Options.y > 2.5 && (uv.y < 0 || uv.y > 1)); \
        value = SAMPLE_TEXTURE2D_GRAD(TEX, sampler_##TEX, uv, ddx(uv), ddy(uv)); \
        int flags = (int)_##ROLE##Options.z; \
        if ((flags & 1) != 0) value = 1 - value; \
        if ((flags & 4) != 0) value.a = 1; \
        weight = outside ? 0 : _##ROLE##Options.w; \
    } \
    return value; \
} \
float4 Apply##ROLE(float4 baseValue, Varyings i) { \
    float weight; float4 value = Read##ROLE(i, weight); \
    return ApplyLayers(Combine(baseValue, value, weight, _##ROLE##Operation), i, (int)_##ROLE##LayerStart, (int)_##ROLE##LayerCount, false); \
}
DECLARE_MAP(BaseColor, baseColorTexture)
DECLARE_MAP(Normal, normalTexture)
float4 ApplyHeight(float4 value,Varyings i) { return ApplyLayers(value,i,(int)_HeightLayerStart,(int)_HeightLayerCount,false); }
DECLARE_MAP(Emission, emissiveTexture)
DECLARE_MAP(Metallic, metallicTexture)
DECLARE_MAP(Roughness, roughnessTexture)
DECLARE_MAP(Occlusion, occlusionTexture)
DECLARE_MAP(Opacity, opacityTexture)
float4 ApplySpecular(float4 value,Varyings i) { return ApplyLayers(value,i,(int)_SpecularLayerStart,(int)_SpecularLayerCount,false); }
float4 ApplyShininess(float4 value,Varyings i) { return ApplyLayers(value,i,(int)_ShininessLayerStart,(int)_ShininessLayerCount,false); }
DECLARE_MAP(MetallicRoughness, metallicRoughnessTexture)
float4 ApplyClearcoat(float4 value,Varyings i) { return ApplyLayers(value,i,(int)_ClearcoatLayerStart,(int)_ClearcoatLayerCount,false); }
float4 ApplyClearcoatRoughness(float4 value,Varyings i) { return ApplyLayers(value,i,(int)_ClearcoatRoughnessLayerStart,(int)_ClearcoatRoughnessLayerCount,false); }
float4 ApplyClearcoatNormal(float4 value,Varyings i) { return ApplyLayers(value,i,(int)_ClearcoatNormalLayerStart,(int)_ClearcoatNormalLayerCount,false); }
float4 ApplySheenColor(float4 value,Varyings i) { return ApplyLayers(value,i,(int)_SheenColorLayerStart,(int)_SheenColorLayerCount,false); }
float4 ApplySheenRoughness(float4 value,Varyings i) { return ApplyLayers(value,i,(int)_SheenRoughnessLayerStart,(int)_SheenRoughnessLayerCount,false); }
float4 ApplyTransmission(float4 value,Varyings i) { return ApplyLayers(value,i,(int)_TransmissionLayerStart,(int)_TransmissionLayerCount,false); }
float4 ApplyThickness(float4 value,Varyings i) { return ApplyLayers(value,i,(int)_ThicknessLayerStart,(int)_ThicknessLayerCount,false); }
float4 ApplyAnisotropy(float4 value,Varyings i) { return ApplyLayers(value,i,(int)_AnisotropyLayerStart,(int)_AnisotropyLayerCount,false); }
float4 ApplySpecularWeight(float4 value,Varyings i) { return ApplyLayers(value,i,(int)_SpecularWeightLayerStart,(int)_SpecularWeightLayerCount,false); }
float4 BaseColor(Varyings i) {
    float weight;
    float4 textureColor = ReadBaseColor(i, weight);
    float4 color = Combine(baseColorFactor, textureColor, weight, _BaseColorOperation);
    // Colour-layer operations affect RGB; coverage remains multiplicative.
    color.a = baseColorFactor.a * lerp(1, textureColor.a, weight);
    return ApplyLayers(color,i,(int)_BaseColorLayerStart,(int)_BaseColorLayerCount,true);
}
SurfaceData ReadSurface(Varyings i) {
    SurfaceData surface = (SurfaceData)0;
    half4 color = BaseColor(i);
    half3 vertexColor = i.color.rgb;
#ifndef UNITY_COLORSPACE_GAMMA
    vertexColor = SRGBToLinear(vertexColor);
#endif
    color *= half4(vertexColor, i.color.a);
    color.a *= ApplyOpacity(1, i).r;
    if (_AlphaMode > 0.5 && _AlphaMode < 1.5) clip(color.a - _Cutoff);
    surface.albedo = max(0, color.rgb); surface.alpha = saturate(color.a);
    half metal = metallicFactor, rough = roughnessFactor;
    if (_MetallicRoughnessEnabled + _MetallicRoughnessLayerCount > 0.5) {
        half4 mr = ApplyMetallicRoughness(half4(1, rough, metal, 1), i);
        rough = mr.g; metal = mr.b;
    } else {
        metal = ApplyMetallic(metal.xxxx, i).r;
        rough = ApplyRoughness(rough.xxxx, i).r;
    }
    // Legacy Phong maps modulate the exponent, then use the same approximation as the scalar bridge.
    if (_ShininessLayerCount > 0.5 && _RoughnessEnabled + _RoughnessLayerCount < 0.5 && _MetallicRoughnessEnabled + _MetallicRoughnessLayerCount < 0.5) {
        half exponent = max(0, ApplyShininess(shininessFactor.xxxx, i).r);
        rough = sqrt(2.0 / (exponent + 2.0));
    }
    surface.metallic = saturate(metal); surface.smoothness = 1 - saturate(rough);
    surface.specular = saturate(ApplySpecular(specularFactor, i).rgb);
    if(_PhysicalSpecular>0.5) {
        float weight=ApplySpecularWeight(specularWeight.xxxx,i).a;
        float3 specularColor=saturate(ApplySpecular(physicalSpecularColor,i).rgb);
        float3 dielectric=ObSquare((ior-1)/(ior+1))*specularColor*saturate(weight);
        float3 reflectance=lerp(dielectric,surface.albedo,surface.metallic);
        float3 diffuse=surface.albedo*(1-surface.metallic)*(1-max(dielectric.r,max(dielectric.g,dielectric.b)));
        surface.albedo=diffuse/max(1-max(reflectance.r,max(reflectance.g,reflectance.b)),0.0001);
        surface.specular=reflectance;
    }
    surface.emission = max(0, ApplyEmission(emissiveFactor, i).rgb);
    surface.occlusion = lerp(1, saturate(ApplyOcclusion(1, i).r), saturate(occlusionStrength));
    float normalWeight;
    float4 normalMap = ReadNormal(i, normalWeight);
    half3 normal = Combine(1, normalMap, 1, _NormalOperation).xyz * 2 - 1;
    normal.xy *= normalScale;
    normal.z = sqrt(saturate(1 - dot(normal.xy, normal.xy))) * (normal.z < 0 ? -1 : 1);
    surface.normalTS = SafeNormalize(lerp(half3(0,0,1), normal, normalWeight));
    return surface;
}
half3 MappedWorldNormal(Varyings i, half3 normalTS, half faceSign, float2 uv, float4 options) {
    half3 n = NormalizeNormalPerPixel(i.normalWS);

    // A normal map can use any UV set or rotation; derive its tangent frame from that mapping.
    float2 dx = ddx(uv), dy = ddy(uv);
    if (options.x > 1.5 && options.x < 2.5) { float s = 1 - 2 * fmod(abs(floor(uv.x)), 2); dx.x *= s; dy.x *= s; }
    if (options.y > 1.5 && options.y < 2.5) { float s = 1 - 2 * fmod(abs(floor(uv.y)), 2); dx.y *= s; dy.y *= s; }
    float3 px = ddx(i.positionWS), py = ddy(i.positionWS);
    float det = dx.x * dy.y - dx.y * dy.x;
    float3 t, b;
    if (abs(det) > 0.000001) {
        t = (px * dy.y - py * dx.y) * sign(det);
        b = (py * dx.x - px * dy.x) * sign(det);
        t = normalize(t - n * dot(n,t)); b = normalize(b - n * dot(n,b));
    } else {
        t = i.tangentWS.xyz;
        if (dot(t,t) < 0.0001) t = cross(abs(n.y) < 0.99 ? float3(0,1,0) : float3(1,0,0), n);
        t = normalize(t); b = cross(n,t) * (i.tangentWS.w < 0 ? -1 : 1);
    }
    return NormalizeNormalPerPixel(t * normalTS.x + b * normalTS.y + n * normalTS.z) * faceSign;
}
float3 NormalLayers(Varyings i,float3 normal,float3 baseNormal,int start,int count,float scale,float faceSign) {
    [loop] for(int layer=0;layer<count;layer++) {
        int index=start+layer;
        float weight,operation;float4 color=ReadLayer(i,index,weight,operation);
        float3 ts=color.xyz*2-1;ts.xy*=scale;ts.z=sqrt(saturate(1-dot(ts.xy,ts.xy)))*(ts.z<0?-1:1);
        float3 mapped=MappedWorldNormal(i,SafeNormalize(ts),faceSign,LayerUv(i,index),LayerMeta(index,3));
        if(operation<0.5) {
            float3 axis=cross(baseNormal,normal);float c=dot(baseNormal,normal);
            mapped=mapped+cross(axis,mapped)+cross(axis,cross(axis,mapped))/max(1+c,0.0001);
            normal=normalize(lerp(normal,mapped,weight));
        } else normal=SafeNormalize(Combine(float4(normal*.5+.5,1),float4(mapped*.5+.5,1),weight,operation).xyz*2-1);
    }
    return normal;
}
half3 WorldNormal(Varyings i, half3 normalTS, half faceSign) {
    half3 baseNormal=NormalizeNormalPerPixel(i.normalWS)*faceSign;
    half3 normal=_NormalEnabled>0.5?MappedWorldNormal(i,normalTS,faceSign,MapUv(i,_NormalUv,_NormalRow0,_NormalRow1,_NormalProjection),_NormalOptions):baseNormal;
    normal=NormalLayers(i,normal,baseNormal,(int)_NormalLayerStart,(int)_NormalLayerCount,normalScale,faceSign);
    if (_HeightLayerCount < 0.5 || bumpScale == 0) return normal;
    float height = ApplyHeight(1,i).r * bumpScale * _BumpUnitScale;
    float3 px = ddx(i.positionWS), py = ddy(i.positionWS);
    float3 rx = cross(py,normal), ry = cross(normal,px);
    float det = dot(px,rx);
    if (abs(det) < 0.0000001) return normal;
    // Surface-gradient bump mapping composes with an independently mapped normal texture.
    float objectScale = length(mul((float3x3)unity_ObjectToWorld,float3(0,1,0)));
    return normalize(normal - objectScale * (ddx(height)*rx + ddy(height)*ry) / det);
}
#include "ImportedAdvanced.hlsl"
half4 Forward(Varyings i, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target {
    UNITY_SETUP_INSTANCE_ID(i); UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
    SurfaceData surface = ReadSurface(i);
    InputData input = (InputData)0;
    input.positionWS = i.positionWS; input.positionCS = i.positionCS;
    input.normalWS = WorldNormal(i, surface.normalTS, IS_FRONT_VFACE(facing, 1, -1));
    input.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
    input.shadowCoord = i.shadowCoord; input.vertexLighting = i.fogAndVertexLight.yzw;
    input.fogCoord = i.fogAndVertexLight.x; input.bakedGI = SampleSH(input.normalWS);
    input.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
    input.shadowMask = half4(1,1,1,1);
    float transmission;
    float3 vertexColor=i.color.rgb;
#ifndef UNITY_COLORSPACE_GAMMA
    vertexColor=SRGBToLinear(vertexColor);
#endif
    float3 baseColor=max(0,BaseColor(i).rgb*vertexColor);
    half4 color=half4(ShadeAdvanced(i,input,surface,baseColor,transmission),surface.alpha);
    if(transmission>0 && (_UseRefraction<0.5 || _CameraOpaqueTexture_TexelSize.z<=0)) {
        float fresnel=ObSquare((ior-1)/(ior+1));
        surface.alpha*=1-transmission*(1-fresnel);
    }
    color.rgb = MixFog(color.rgb, input.fogCoord);
    color.a = _AlphaMode > 1.5 ? surface.alpha : 1;
    return color;
}
half4 Depth(Varyings i) : SV_Target {
    UNITY_SETUP_INSTANCE_ID(i); UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
    if (_AlphaMode > 1.5) clip(-1);
    if (_AlphaMode > 0.5) {
        float alpha = BaseColor(i).a * i.color.a * ApplyOpacity(1, i).r;
        clip(alpha - _Cutoff);
    }
    return 0;
}
half4 DepthNormal(Varyings i, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target {
    UNITY_SETUP_INSTANCE_ID(i); UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
    if (_AlphaMode > 1.5) clip(-1);
    SurfaceData surface = ReadSurface(i);
    half3 normal = WorldNormal(i, surface.normalTS, IS_FRONT_VFACE(facing, 1, -1));
#ifdef _GBUFFER_NORMALS_OCT
    float2 oct = PackNormalOctQuadEncode(normal);
    return half4(PackFloat2To888(saturate(oct * 0.5 + 0.5)), 0);
#else
    return half4(normal, 0);
#endif
}
float3 _LightDirection, _LightPosition;
Varyings ShadowVert(Attributes i) {
    Varyings o = Vert(i);
    float3 lightDirection = _LightDirection;
#ifdef _CASTING_PUNCTUAL_LIGHT_SHADOW
    lightDirection = normalize(_LightPosition - o.positionWS);
#endif
    o.positionCS = TransformWorldToHClip(ApplyShadowBias(o.positionWS, o.normalWS, lightDirection));
#ifdef UNITY_REVERSED_Z
    o.positionCS.z = min(o.positionCS.z, o.positionCS.w * UNITY_NEAR_CLIP_VALUE);
#else
    o.positionCS.z = max(o.positionCS.z, o.positionCS.w * UNITY_NEAR_CLIP_VALUE);
#endif
    return o;
}
// Dedicated readback pass used by the Editor diagnostics; never selected by URP.
half4 MaterialData(Varyings i) : SV_Target {
    UNITY_SETUP_INSTANCE_ID(i); UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
    SurfaceData s = ReadSurface(i);
    if (_AssimpDebug < 1.5) return half4(s.albedo, s.alpha);
    if (_AssimpDebug < 2.5) return half4(s.metallic, 1-s.smoothness, s.occlusion, s.alpha);
    if (_AssimpDebug < 3.5) return half4(s.specular, s.smoothness);
    if(_AssimpDebug>5.5) {
        float coat,rough,sr,tr,th,an;float3 sh;float2 dir;
        AdvancedValues(i,coat,rough,sh,sr,tr,th,an,dir);
        if(_AssimpDebug<6.5) return float4(coat,rough,sh.r,tr);
        if(_AssimpDebug<7.5) return float4(sh,sr);
        if(_AssimpDebug<8.5) return float4(th,ior,an,_Unlit);
        return float4(Attenuation(th),1);
    }
    if (_AssimpDebug < 4.5) return half4(WorldNormal(i, s.normalTS, 1) * 0.5 + 0.5, 1);
    return half4(s.emission, s.alpha);
}
#endif
