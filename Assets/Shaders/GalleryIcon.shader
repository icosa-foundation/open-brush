// Copyright 2020 The Tilt Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

Shader "Custom/GalleryIcon" {
  Properties {
    _Color ("Main Color", Color) = (1,1,1,1)
    _MainTex ("Texture", 2D) = "white" {}
    [HideInInspector] _MpiLayers ("Depth layers", 2DArray) = "" {}
    _FadeIn("FadeIn", Range(0, 1)) = 1
    _Aspect("Aspect Ratio", Float) = 1
  }
  SubShader {
    Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
    LOD 100

    Pass {
      Name "ForwardUnlit"
      Tags { "LightMode"="UniversalForward" }
      HLSLPROGRAM
      #pragma vertex Vert
      #pragma fragment Frag
      #pragma multi_compile_instancing
      #pragma multi_compile_local _ _MPI_THUMBNAIL
      #pragma require 2darray : _MPI_THUMBNAIL
      #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

      TEXTURE2D(_MainTex);
      SAMPLER(sampler_MainTex);
      #if defined(_MPI_THUMBNAIL)
        TEXTURE2D_ARRAY(_MpiLayers);
        SAMPLER(sampler_MpiLayers);
      #endif

      CBUFFER_START(UnityPerMaterial)
      float _FadeIn;
      float _Aspect;
      half4 _Color;
      CBUFFER_END

      struct Attributes {
        float4 positionOS : POSITION;
        float2 uv : TEXCOORD0;

        UNITY_VERTEX_INPUT_INSTANCE_ID
      };

      struct Varyings {
        float4 positionHCS : SV_POSITION;
        float2 uv : TEXCOORD0;

        #if defined(_MPI_THUMBNAIL)
          float3 positionWS : TEXCOORD1;
        #endif
        UNITY_VERTEX_INPUT_INSTANCE_ID
        UNITY_VERTEX_OUTPUT_STEREO
      };

      Varyings Vert(Attributes IN) {
        Varyings OUT;
        UNITY_SETUP_INSTANCE_ID(IN);
        UNITY_TRANSFER_INSTANCE_ID(IN, OUT);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
        OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
        OUT.uv = IN.uv;
        #if defined(_MPI_THUMBNAIL)
          OUT.positionWS = TransformObjectToWorld(IN.positionOS.xyz);
        #endif
        return OUT;
      }

      #if defined(_MPI_THUMBNAIL)
      half4 SampleMultiplane(float2 uv, float3 positionWS) {
        // Recover the panel axes from the actual mesh UVs, including mirrored panels.
        float2 dx = ddx(uv), dy = ddy(uv);
        float3 px = ddx(positionWS), py = ddy(positionWS);
        float orientation = sign(dx.x * dy.y - dx.y * dy.x);
        // Keep the small derivative products in full precision on mobile.
        float3 u = px * dy.y - py * dx.y;
        float3 v = py * dx.x - px * dy.x;
        u *= orientation * rsqrt(max(dot(u, u), 1e-30));
        v *= orientation * rsqrt(max(dot(v, v), 1e-30));
        float3 ray = positionWS - GetCameraPositionWS();
        float distanceToPane = max(abs(dot(ray, cross(u, v))), 1e-5);
        float2 slope = float2(dot(ray, u), dot(ray, v)) / distanceToPane;

        // A virtual reference eye four thumbnail widths away. Inverse-depth
        // spacing makes the ray's UV step constant. Keep the central plane fixed.
        float2 delta = (slope - (uv - 0.5) * 0.25) * 0.12;
        delta *= rsqrt(1.0 + dot(delta, delta) / (0.069 * 0.069));
        float2 centre = (uv - 0.5) * 0.86 + 0.5;
        half3 colour = 0;
        [unroll] for (int i = 15; i >= 0; --i) {
          float2 sampleUV = centre + delta * (i * (2.0 / 15.0) - 1.0);
          half4 layer = SAMPLE_TEXTURE2D_ARRAY(_MpiLayers, sampler_MpiLayers, sampleUV, i);
          colour = layer.rgb + (1.0h - layer.a) * colour;
        }
        return half4(colour, 1.0h);
      }
      #endif

      half4 Frag(Varyings IN) : SV_Target {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
        float2 uv = IN.uv - 0.5;
        if (_Aspect > 1.0) {
          uv.x /= _Aspect;
        } else {
          uv.y *= _Aspect;
        }
        uv += 0.5;

        #if defined(_MPI_THUMBNAIL)
          half4 c = SampleMultiplane(uv, IN.positionWS);
        #else
          half4 c = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv);
        #endif
        float2 vignette2 = pow(abs(uv - 0.5) * 1.5, 2.0);
        float vignette = saturate(vignette2.x + vignette2.y);
        half3 emission = lerp(c.rgb, max(c.rgb, 0.15h), (half)vignette);

        float t = clamp(_FadeIn, 0.0, 1.0) * 0.5 + 0.5;
        emission = lerp(half3(0.5h, 0.5h, 0.5h), emission * _Color.rgb, (half)t);
        return half4(emission, c.a);
      }
      ENDHLSL
    }
  }
  FallBack Off
}
