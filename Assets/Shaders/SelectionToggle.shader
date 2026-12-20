// Copyright 2020 The Tilt Brush Authors
Shader "Custom/SelectionToggle" {
  Properties {
    _Color ("Color", Color) = (0,0,0,1)
    _EmissionColor ("Emission Color", Color) = (1,1,1,1)
    _MainTex ("Base (RGB) TransGloss (A)", 2D) = "white" {}
    [HideInInspector] _PaddedIcon ("Padded controller icon", Float) = 0
    _Shininess("Smoothness", Range(0.01,1)) = 0.13
  }
  SubShader {
    Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
    Pass {
      Tags { "LightMode"="UniversalForward" }
      HLSLPROGRAM
      #pragma vertex Vert
      #pragma fragment Frag
      #pragma multi_compile_instancing
      #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
      TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
      CBUFFER_START(UnityPerMaterial)
      half4 _Color; half4 _EmissionColor; float4 _MainTex_ST; float _PaddedIcon;
      CBUFFER_END
      struct A {float4 positionOS:POSITION; float2 uv:TEXCOORD0;
        UNITY_VERTEX_INPUT_INSTANCE_ID
      };
      struct V {float4 positionHCS:SV_POSITION; float2 uv:TEXCOORD0;
        UNITY_VERTEX_INPUT_INSTANCE_ID
        UNITY_VERTEX_OUTPUT_STEREO
      };
      V Vert(A i) {
        V o;
        UNITY_SETUP_INSTANCE_ID(i);
        UNITY_TRANSFER_INSTANCE_ID(i, o);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
        o.positionHCS = TransformObjectToHClip(i.positionOS.xyz);
        o.uv = TRANSFORM_TEX(i.uv, _MainTex);
        if (_PaddedIcon > 0.5) o.uv = (o.uv - 0.5) * 1.3 + 0.5;
        return o;
      }

      half4 Frag(V i):SV_Target {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
        // Blocks mode icons are grayscale. Some extend to the texture edge,
        // so keep the padding black instead of stretching the last texel.
        if (_PaddedIcon > 0.5) {
          half mask = SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, i.uv).r;
          if (any(abs(i.uv - 0.5) > 0.5)) mask = 0;
          return half4(mask * (_Color.rgb + _EmissionColor.rgb), 1.0h);
        }
        half duration = 4.0h;
        half t = fmod(_Time.w, duration);
        t = saturate(t - (duration - 1.0h));
        t = (sin(t + 1.0h)) / 2.0h;
        t = smoothstep(0.0h, 0.75h, t);
        float2 scrollUV = i.uv;
        half scale = lerp(1.5h, 0.8h, t);
        scrollUV = (scrollUV - 0.5h) * scale + 0.5h;
        half animated_tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, scrollUV).a;
        half3 static_tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv).rgb;
        half3 finalTex = animated_tex + static_tex;
        half3 emission = finalTex * _EmissionColor.rgb;
        half3 albedo = finalTex * _Color.rgb;
        return half4(albedo + emission, 1.0h);
      }
      ENDHLSL
    }
  }
  FallBack Off
}
