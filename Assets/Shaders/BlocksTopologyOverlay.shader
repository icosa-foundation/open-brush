// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

Shader "Hidden/OpenBrush/BlocksTopologyOverlay"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+10" }
        Pass
        {
            Cull Off
            ZTest LEqual
            ZWrite Off
            Offset -1, -1
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            StructuredBuffer<float4> _Positions;
            StructuredBuffer<int2> _Elements;
            float3 _Tip;
            float _Radius, _Dots, _ContextOpacity, _Rejected;

            struct Attributes
            {
                float4 corner : POSITION;
                uint instanceID : SV_InstanceID;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 world : TEXCOORD0;
                float2 corner : TEXCOORD1;
                nointerpolation float highlighted : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings o = (Varyings)0;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                uint id = input.instanceID;
                #if UNITY_ANY_INSTANCING_ENABLED
                    id = unity_InstanceID;
                #endif
                int2 element = _Elements[id];
                o.highlighted = element.x < 0;
                int first = element.x < 0 ? ~element.x : element.x;
                float3 a = _Positions[first].xyz;
                float3 b = _Positions[element.y].xyz;
                // Clip the centreline before perspective division, including in orthographic views.
                float da = -TransformWorldToView(a).z - _ProjectionParams.y;
                float db = -TransformWorldToView(b).z - _ProjectionParams.y;
                if (max(da, db) < 0)
                {
                    o.positionCS = float4(2, 2, 0, 1);
                    return o;
                }
                if (da < 0) a = lerp(a, b, da / (da - db));
                else if (db < 0) b = lerp(b, a, db / (db - da));

                float4 ca = TransformWorldToHClip(a);
                float4 cb = TransformWorldToHClip(b);
                float along = input.corner.x * 0.5 + 0.5;
                o.positionCS = lerp(ca, cb, along);
                o.world = lerp(a, b, along);
                o.corner = input.corner.xy;
                float2 size = GetScaledScreenParams().xy;
                float2 offset;
                if (_Dots > 0.5)
                {
                    offset = input.corner.xy * lerp(3.5, 6.0, o.highlighted);
                }
                else
                {
                    float2 dir = (cb.xy / cb.w - ca.xy / ca.w) * size;
                    float2 normal = float2(-dir.y, dir.x) * rsqrt(max(dot(dir, dir), 1e-8));
                    offset = normal * input.corner.y * lerp(1.35, 2.5, o.highlighted);
                }
                o.positionCS.xy += offset * (2.0 / size) * o.positionCS.w;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float d = _Dots > 0.5 ? length(i.corner) : abs(i.corner.y);
                float aa = max(fwidth(d), 0.001);
                float coverage = saturate((1 - d) / aa);
                float fade = 1 - smoothstep(0.45, 1, distance(i.world, _Tip) / _Radius);
                // A dark rim keeps the marks visible on pale faces.
                float rim = smoothstep(0.55 - aa * 0.5, 0.55 + aa * 0.5, d);
                half3 accent = lerp(half3(0.05, 1, 1), half3(1, 0.08, 0.03), _Rejected);
                half3 color = lerp(half3(0.72, 0.87, 0.92), accent, i.highlighted);
                return half4(lerp(color, half3(0.04, 0.08, 0.10), rim),
                    coverage * lerp(_ContextOpacity * fade, 1, i.highlighted));
            }
            ENDHLSL
        }
    }
}
