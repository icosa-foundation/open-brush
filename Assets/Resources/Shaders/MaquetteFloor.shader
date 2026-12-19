// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

Shader "Hidden/OpenBrush/MaquetteFloor"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-10" "RenderType"="Transparent" }
        Pass
        {
            Cull Off
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha
            Offset -1, -1

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float3 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 metres : TEXCOORD0;
                half fog : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.metres = input.positionOS.xy * 30.0;
                output.fog = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            // Filter each axis independently to avoid shimmer at grazing angles.
            float grid(float2 p, float2 pixel, float width)
            {
                float2 d = abs(frac(p + 0.5) - 0.5);
                float2 coverage = saturate((width - d) / pixel + 0.5);
                coverage *= saturate(2.0 * width / pixel) * (1.0 - smoothstep(0.15, 0.5, pixel));
                return max(coverage.x, coverage.y);
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 p = input.metres;
                float2 pixel = max(fwidth(p), 0.00001);
                float major = grid(p, pixel, 0.003);
                float minor = grid(p * 4, pixel * 4, 0.008);
                float radius = length(p);
                float aa = max(fwidth(radius), 0.00001);
                float ring = saturate((0.005 - abs(radius - 0.159)) / aa + 0.5) * saturate(0.01 / aa);
                half opacity = max(max(major * 0.263, minor * 0.075), ring * 0.235);
                return half4(MixFog(half3(1, 1, 1), input.fog), opacity);
            }
            ENDHLSL
        }
    }
}
