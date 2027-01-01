// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
Shader "Open Brush/Experimental/Clay Carve"
{
    Properties
    {
        [HideInInspector] _ClayBakedVertices ("Hidden source vertices", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" }
        Cull Back
        Pass
        {
            Tags { "LightMode"="UniversalForwardOnly" }
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _ClayBakedVertices;
            CBUFFER_END

            struct Inputs
            {
                float3 vertex : POSITION;
                float3 normal : NORMAL;
                float4 clay : TEXCOORD0;
                uint vertexID : SV_VertexID;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 pos : SV_POSITION;
                float3 world : TEXCOORD0;
                half3 normal : TEXCOORD1;
                float phase : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Inputs v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.world = TransformObjectToWorld(v.vertex);
                o.normal = TransformObjectToWorldNormal(v.normal);
                o.phase = v.clay.w;
                // All batched cutters are hidden. Picking uses the original mesh
                // with an override shader, so the tool is still editable.
                o.pos = v.vertexID < (uint)_ClayBakedVertices
                    ? float4(0, 0, 0, 1) : TransformWorldToHClip(o.world);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half3 n = normalize(i.normal);
                half facing = saturate(dot(n, GetWorldSpaceNormalizeViewDir(i.world)));
                half rim = 1 - smoothstep(.12h, .51h, facing);

                // Filter the rings down to their average coverage at a distance.
                float width = max(fwidth(i.phase), .001);
                float d = abs(frac(i.phase) - .5);
                half band = 1 - smoothstep(.14 - .5 * width, .14 + .5 * width, d);
                band = lerp(band, .28h, smoothstep(.25, .65, width));

                half light = .7h + .3h * n.y;
                half3 cyan = half3(.012h, .83h, 1.h) * light;
                half3 tint = lerp(cyan, half3(.005h, .025h, .055h), band);
                tint = lerp(tint, half3(.55h, 1.h, 1.h), rim);
                return half4(tint, lerp(lerp(.62h, .93h, band), 1.h, rim));
            }
            ENDHLSL
        }
    }
}
