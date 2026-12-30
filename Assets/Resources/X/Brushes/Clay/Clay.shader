Shader "Open Brush/Experimental/Clay"
{
    Properties
    {
        _Scale ("Impression density", Range(0.25, 12)) = 4
        _Detail ("Thumb pressure", Range(0, 2)) = 1
        _Prints ("Fingerprint ridges", Range(0, 2)) = 0.8
        _Wax ("Wax sheen", Range(0, 2)) = 1
        [HideInInspector] _Studio ("Preview", Float) = 0
        [HideInInspector] _ClayBakedVertices ("Baked vertices", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Scale, _Detail, _Prints, _Wax, _Studio, _ClayBakedVertices;
            CBUFFER_END

            struct Inputs
            {
                float4 vertex : POSITION;
                uint vertexID : SV_VertexID;
                float3 normal : NORMAL;
                float4 clay : TEXCOORD0;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 pos : SV_POSITION;
                float3 world : TEXCOORD0;
                float3 normal : TEXCOORD1;
                float4 clay : TEXCOORD2;
                half3 tint : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // Match Clay.asset for saved strokes and colours carried over from another brush.
            // Scale the distance from grey to limit HSL saturation without changing hue.
            float3 ClayPigment(float3 rgb)
            {
                float lo = min(rgb.r, min(rgb.g, rgb.b));
                float hi = max(rgb.r, max(rgb.g, rgb.b));
                float lightness = (hi + lo) * .5;
                float lifted = max(lightness, .15);
                float range = min(lightness, 1 - lightness);
                float newRange = min(lifted, 1 - lifted);
                float chroma = (hi - lo) * .5;
                float scale = newRange / max(1e-5, max(range, chroma / .85));
                return lifted + (rgb - lightness) * scale;
            }

            Varyings Vert(Inputs v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.world = TransformObjectToWorld(v.vertex.xyz);
                o.pos = TransformWorldToHClip(o.world);
                // Preserve source geometry for the intersection override shader.
                // New strokes appended after publication still draw immediately.
                if (v.vertexID < (uint)_ClayBakedVertices) { o.pos = float4(0, 0, 0, 1); }
                o.normal = TransformObjectToWorldNormal(v.normal);
                o.clay = v.clay;
                o.tint = ClayPigment(v.color.rgb);
                return o;
            }

            #include "ClayRelief.hlsl"

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 view = GetWorldSpaceNormalizeViewDir(i.world);
                if (_Studio > .5) { view = float3(0, 0, -1); }
                float3 n = ClayBump(i.clay.xyz, i.world, normalize(i.normal), view);
                Light main = GetMainLight();
                float3 l = main.direction;
                half3 energy = main.color;
                half3 ambient = max(.12, SampleSH(n));
                if (_Studio > .5)
                {
                    l = normalize(float3(-.5,.78,-.53));
                    energy = half3(1,.94,.86);
                    ambient = lerp(half3(.29,.21,.18), half3(.63,.67,.76), n.y * .5 + .5);
                }
                float nl = dot(n,l);
                float wrap = saturate((nl + .32) / 1.32);
                float edge = pow(1 - saturate(dot(view,n)), 3);
                float gloss = pow(saturate(dot(n, normalize(view + l))), 16);
                half3 pigment = i.tint;
                half3 diffuse = ambient + energy * (wrap * .63 + half3(.11,.035,.012) * (1-abs(nl)));
                half3 sheen = _Wax * (.095 * gloss * energy + .14 * edge * ambient);
                // ClayField stores AO in [0.25, 1]. Soften it in gamma space and keep the wax highlights.
                half cavity = saturate((1 - i.clay.w) / .75);
                half3 occlusion = lerp(half3(1, 1, 1), half3(.60, .57, .55), cavity);
                return half4(pigment * diffuse * occlusion + sheen, 1);
            }
            ENDHLSL
        }
    }
}
