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
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float _Scale, _Detail, _Prints, _Wax, _Studio, _ClayBakedVertices;
        CBUFFER_END

        // Published strokes remain available to the intersection override shader.
        // Hide them in both visible and shadow passes, leaving new strokes live.
        float4 VisiblePosition(float4 positionCS, uint vertexID)
        {
            return vertexID < (uint)_ClayBakedVertices ? float4(0, 0, 0, 1) : positionCS;
        }
        ENDHLSL

        Pass
        {
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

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
                o.pos = VisiblePosition(TransformWorldToHClip(o.world), v.vertexID);
                o.normal = TransformObjectToWorldNormal(v.normal);
                o.clay = v.clay;
                o.tint = ClayPigment(v.color.rgb);
                return o;
            }

            #include "ClayRelief.hlsl"

            // The gamma-space pigment approximates linear reflectance when squared.
            // Dark channels scatter less light around a curved surface.
            void IlluminateClay(float3 n, float3 view, float3 l, half3 energy, half3 wrap,
                                float glossPower, inout half3 diffuse, inout half3 gloss)
            {
                float nl = dot(n, l);
                diffuse += energy * (.66 * saturate((nl + wrap) / (1 + wrap)));
                float nh = saturate(dot(n, SafeNormalize(view + l)));
                gloss += energy * (.09 * pow(nh, glossPower) * saturate(4 * nl));
            }

            half ClayShadow(float3 world)
            {
                #if !defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                    return 1;
                #else
                    float4 coord = TransformWorldToShadowCoord(world);
                    #if !defined(SHADER_API_MOBILE) && !defined(_MAIN_LIGHT_SHADOWS_SCREEN) && !defined(_SHADOWS_SOFT) && !defined(_SHADOWS_SOFT_LOW) && !defined(_SHADOWS_SOFT_MEDIUM) && !defined(_SHADOWS_SOFT_HIGH)
                        // Open Brush sets the environment key to Hard. Soften only
                        // the Clay receiver. URP omits tap offsets on hard profiles.
                        if (BEYOND_SHADOW_FAR(coord)) { return 1; }
                        uint width, height;
                        _MainLightShadowmapTexture.GetDimensions(width, height);
                        float2 tap = .5 / float2(width, height);
                        ShadowSamplingData data = GetMainLightShadowSamplingData();
                        data.shadowOffset0 = float4(-tap.x, -tap.y, tap.x, -tap.y);
                        data.shadowOffset1 = float4(-tap.x, tap.y, tap.x, tap.y);
                        half visibility = SampleShadowmapFilteredLowQuality(
                            TEXTURE2D_SHADOW_ARGS(_MainLightShadowmapTexture, sampler_LinearClampCompare), coord, data);
                        half shadow = LerpWhiteTo(visibility, GetMainLightShadowParams().x);
                    #else
                        half shadow = MainLightRealtimeShadow(coord);
                    #endif
                    return lerp(shadow, 1, GetMainLightShadowFade(world));
                #endif
            }

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 view = GetWorldSpaceNormalizeViewDir(i.world);
                if (_Studio > .5) { view = float3(0, 0, -1); }
                float3 n = ClayBump(i.clay.xyz, i.world, normalize(i.normal), view);

                // Handled areas vary in both pigment and roughness. Keep these
                // variations independent of the small ridges in the normal.
                float3 p = i.clay.xyz * _Scale;
                float mottling = .65 * ClayNoise(p * .6 + 4) + .35 * ClayNoise(p * 1.23 + 11);
                float worked = ClayNoise(p * .7 + 1.3);
                float smear = smoothstep(.3, .85, worked) * smoothstep(.0, .6, mottling);
                half3 pigment = lerp(i.tint * (1 + .04 * mottling), half3(.97, .95, .90), .08 * smear);
                float glossPower = 14 + 7 * worked;
                half3 wrap = .05 + .3 * pigment * pigment;
                half3 ambient = max(.12, SampleSH(n));
                half3 diffuse = 0, gloss = 0;
                if (_Studio > .5)
                {
                    ambient = lerp(half3(.29,.21,.18), half3(.63,.67,.76), n.y * .5 + .5);
                    IlluminateClay(n, view, normalize(float3(-.5,.78,-.53)), half3(1,.94,.86),
                                   wrap, glossPower, diffuse, gloss);
                }
                else
                {
                    Light main = GetMainLight();
                    half3 key = main.color * (main.distanceAttenuation * ClayShadow(i.world));
                    IlluminateClay(n, view, main.direction, key,
                                   wrap, glossPower, diffuse, gloss);
                    #if defined(_ADDITIONAL_LIGHTS)
                    // The second environment light is the artist's fill light.
                    uint lightCount = GetAdditionalLightsCount();
                    LIGHT_LOOP_BEGIN(lightCount)
                        Light light = GetAdditionalLight(lightIndex, i.world);
                        IlluminateClay(n, view, light.direction, light.color * light.distanceAttenuation,
                                       wrap, glossPower, diffuse, gloss);
                    LIGHT_LOOP_END
                    #endif
                }

                float facing = saturate(dot(view, n));
                float edge = (1 - facing) * (1 - facing);
                half3 sheenTint = lerp(pigment, 1, .55);
                half3 sheen = _Wax * (gloss * smoothstep(0, .3, facing) +
                    edge * ambient * (.12 * sheenTint + .075 * pigment * pigment));

                // ClayField stores AO in [0.25, 1]. Soften it in gamma space and keep the wax highlights.
                half cavity = saturate((1 - i.clay.w) / .75);
                half3 occlusion = lerp(half3(1, 1, 1), half3(.60, .57, .55), cavity);
                return half4(pigment * (ambient + diffuse) * occlusion + sheen, 1);
            }
            ENDHLSL
        }
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection, _LightPosition;
            struct ShadowInput
            {
                float3 vertex : POSITION;
                float3 normal : NORMAL;
                uint vertexID : SV_VertexID;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            float4 ShadowVert(ShadowInput v) : SV_POSITION
            {
                UNITY_SETUP_INSTANCE_ID(v);
                float3 world = TransformObjectToWorld(v.vertex);
                float3 normal = TransformObjectToWorldNormal(v.normal);
                #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                    float3 light = normalize(_LightPosition - world);
                #else
                    float3 light = _LightDirection;
                #endif
                float4 clip = TransformWorldToHClip(ApplyShadowBias(world, normal, light));
                return VisiblePosition(ApplyShadowClamping(clip), v.vertexID);
            }

            half4 ShadowFrag() : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
