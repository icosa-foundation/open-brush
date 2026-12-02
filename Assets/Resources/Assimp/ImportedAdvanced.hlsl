// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
void AdvancedValues(Varyings i,out float coat,out float coatRough,out float3 sheen,out float sheenRough,out float transmission,out float thickness,out float anisotropy,out float2 anisotropyDirection) {
    coat=clearcoatFactor;coatRough=clearcoatRoughness;sheen=sheenColor.rgb;sheenRough=sheenRoughness;
    transmission=transmissionFactor;thickness=thicknessFactor;float4 a=1;
    // One indexed read loop avoids cloning the full layer sampler for every advanced parameter.
    [loop] for(int layer=(int)_AdvancedLayerStart;layer<(int)_LayerTotal;layer++) {
        int role=(int)LayerMeta(layer,5).x;
        if(role==13 || role==19) continue; // Normal/specular weighting have their own evaluations.
        float weight,operation;float4 color=ReadLayer(i,layer,weight,operation);
        if(role==11) coat=Combine(coat.xxxx,color,weight,operation).r;
        else if(role==12) coatRough=Combine(coatRough.xxxx,color,weight,operation).g;
        else if(role==14) sheen=Combine(float4(sheen,1),color,weight,operation).rgb;
        else if(role==15) sheenRough=Combine(sheenRough.xxxx,color,weight,operation).a;
        else if(role==16) transmission=Combine(transmission.xxxx,color,weight,operation).r;
        else if(role==17) thickness=Combine(thickness.xxxx,color,weight,operation).g;
        else if(role==18) a=Combine(a,color,weight,operation);
    }
    coat=saturate(coat);coatRough=saturate(coatRough);sheen=saturate(sheen);sheenRough=clamp(sheenRough,0.07,1);
    transmission=saturate(transmission);thickness=max(0,thickness);
    anisotropy=saturate(anisotropyFactor*a.b);
    float2 direction=_AnisotropyLayerCount>0.5?a.xy*2-1:float2(1,0);
    if(dot(direction,direction)<0.00001) direction=float2(1,0);
    direction=normalize(direction);
    float s=sin(anisotropyRotation),c=cos(anisotropyRotation);
    anisotropyDirection=float2(c*direction.x-s*direction.y,s*direction.x+c*direction.y);
}
float3 Attenuation(float distance) {
    return pow(clamp(attenuationColor.rgb,0.00001,1),max(0,distance)/max(attenuationDistance,0.00001));
}
void TangentFrame(Varyings i,float3 n,float2 direction,out float3 t,out float3 b) {
    t=i.tangentWS.xyz;
    if(dot(t,t)<0.00001) t=cross(abs(n.y)<0.99?float3(0,1,0):float3(1,0,0),n);
    t=normalize(t-n*dot(t,n));b=cross(n,t)*(i.tangentWS.w<0?-1:1);
    float3 rotated=t*direction.x+b*direction.y;
    b=-t*direction.y+b*direction.x;t=rotated;
}
float3 ExtraLight(Light light,BRDFData brdf,float3 n,float3 view,float3 t,float3 b,float amount,float3 sheen,float sheenRough) {
    float nl=saturate(dot(n,light.direction)),nv=max(0.001,saturate(dot(n,view)));
    if(nl<=0) return 0;
    float3 h=SafeNormalize(view+light.direction);float nh=saturate(dot(n,h));
    float3 result=0;
    if(amount>0.0001) {
        float rough=max(0.02,brdf.perceptualRoughness*brdf.perceptualRoughness);
        float aspect=sqrt(1-0.9*amount),ax=rough/aspect,ay=rough*aspect;
        float denominator=ObSquare(dot(h,t)/ax)+ObSquare(dot(h,b)/ay)+ObSquare(nh);
        float distribution=rcp(max(PI*ax*ay*denominator*denominator,0.00001));
        float lv=(sqrt(1+(ObSquare(ax*dot(view,t))+ObSquare(ay*dot(view,b)))/ObSquare(nv))-1)*0.5;
        float ll=(sqrt(1+(ObSquare(ax*dot(light.direction,t))+ObSquare(ay*dot(light.direction,b)))/max(ObSquare(nl),0.00001))-1)*0.5;
        float visibility=rcp(max(4*nl*nv*(1+lv+ll),0.00001));
        float3 fresnel=brdf.specular+(1-brdf.specular)*ObPow5(1-saturate(dot(view,h)));
        float3 anisotropic=fresnel*distribution*visibility;
        float3 isotropic=brdf.specular*DirectBRDFSpecular(brdf,n,light.direction,view);
        result+=anisotropic-isotropic;
    }
    if(any(sheen>0)) {
        float inverseRough=rcp(sheenRough*sheenRough);
        float distribution=(2+inverseRough)*pow(max(0,1-nh*nh),inverseRough*0.5)/(2*PI);
        float visibility=rcp(max(4*(nl+nv-nl*nv),0.0001));
        result+=sheen*distribution*visibility;
    }
    return result*light.color*(nl*light.distanceAttenuation*light.shadowAttenuation);
}
float3 ShadeAdvanced(Varyings i,InputData input,SurfaceData surface,float3 baseColor,out float transmission) {
    float coat,coatRough,sheenRough,thickness,anisotropy;float3 sheen;float2 direction;
    AdvancedValues(i,coat,coatRough,sheen,sheenRough,transmission,thickness,anisotropy,direction);
    transmission*=1-surface.metallic;
    if(_Unlit>0.5) return surface.albedo+surface.emission;
    float3 color=UniversalFragmentPBR(input,surface).rgb;
    if(anisotropy>0.0001 || any(sheen>0)) {
        BRDFData brdf;InitializeBRDFData(surface,brdf);
        float3 t,b;TangentFrame(i,input.normalWS,direction,t,b);
        Light main=GetMainLight(input.shadowCoord,input.positionWS,input.shadowMask);
        color+=ExtraLight(main,brdf,input.normalWS,input.viewDirectionWS,t,b,anisotropy,sheen,sheenRough);
#ifdef _ADDITIONAL_LIGHTS
        InputData inputData=input;
        uint lightCount=GetAdditionalLightsCount();
#if USE_CLUSTER_LIGHT_LOOP
        UNITY_LOOP for(uint lightIndex=0;lightIndex<min(URP_FP_DIRECTIONAL_LIGHTS_COUNT,MAX_VISIBLE_LIGHTS);lightIndex++) {
            Light light=GetAdditionalLight(lightIndex,input.positionWS,input.shadowMask);
            color+=ExtraLight(light,brdf,input.normalWS,input.viewDirectionWS,t,b,anisotropy,sheen,sheenRough);
        }
#endif
        LIGHT_LOOP_BEGIN(lightCount)
            Light light=GetAdditionalLight(lightIndex,input.positionWS,input.shadowMask);
            color+=ExtraLight(light,brdf,input.normalWS,input.viewDirectionWS,t,b,anisotropy,sheen,sheenRough);
        LIGHT_LOOP_END
#endif
        color+=sheen*input.bakedGI*ObPow5(1-saturate(dot(input.normalWS,input.viewDirectionWS)))*surface.occlusion;
    }
    if(coat>0) {
        InputData coating=input;
        float3 geometric=NormalizeNormalPerPixel(i.normalWS);
        geometric*=dot(geometric,input.normalWS)<0?-1:1;
        coating.normalWS=NormalLayers(i,geometric,geometric,(int)_ClearcoatNormalLayerStart,(int)_ClearcoatNormalLayerCount,clearcoatNormalScale,dot(geometric,i.normalWS)<0?-1:1);
        coating.bakedGI=SampleSH(coating.normalWS);
        SurfaceData layer=(SurfaceData)0;layer.specular=0.04;layer.smoothness=1-coatRough;layer.occlusion=surface.occlusion;layer.alpha=1;
        float fresnel=0.04+0.96*ObPow5(1-saturate(dot(coating.normalWS,coating.viewDirectionWS)));
        color=color*(1-coat*fresnel)+UniversalFragmentPBR(coating,layer).rgb*coat;
    }
    if(transmission>0 && _UseRefraction>0.5 && _CameraOpaqueTexture_TexelSize.z>0) {
        float nv=max(0.001,abs(dot(input.normalWS,input.viewDirectionWS)));
        float3 ray=refract(-input.viewDirectionWS,input.normalWS,rcp(max(ior,0.01)));
        float distance=thickness/max(0.001,abs(dot(ray,input.normalWS)));
        float objectScale=length(mul((float3x3)unity_ObjectToWorld,float3(0,1,0)));
        float4 clip=TransformWorldToHClip(input.positionWS+ray*(distance*_BumpUnitScale*objectScale));
        float4 screen=ComputeScreenPos(clip);float2 uv=screen.xy/max(screen.w,0.00001);
        float mip=ObSquare(1-surface.smoothness)*log2(max(_CameraOpaqueTexture_TexelSize.z,_CameraOpaqueTexture_TexelSize.w));
        float3 scene=SAMPLE_TEXTURE2D_X_LOD(_CameraOpaqueTexture,sampler_CameraOpaqueTexture,UnityStereoTransformScreenSpaceTex(uv),mip).rgb;
        SurfaceData reflection=surface;reflection.albedo=0;reflection.emission=0;
        float f0=ObSquare((ior-1)/(ior+1)),fresnel=f0+(1-f0)*ObPow5(1-nv);
        float3 through=scene*baseColor*Attenuation(distance)*(1-fresnel)+UniversalFragmentPBR(input,reflection).rgb;
        color=lerp(color,through,transmission);
    }
    return max(0,color);
}
