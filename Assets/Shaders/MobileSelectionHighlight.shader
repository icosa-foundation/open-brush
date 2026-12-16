Shader "Open Brush/Mobile Selection Highlight"
{
    Properties
    {
        _HighlightTex ("Base Texture", 2D) = "white" {}
        _HighlightTint ("Base Color", Color) = (1, 1, 1, 1)
        _HighlightUV ("Rotation Cos/Sin and UV Set", Vector) = (1, 0, 0, 0)
        _HighlightModel ("Use Model Appearance", Float) = 0
        _HighlightVertexColors ("Use Vertex Colors", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _HighlightCull ("Culling", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull [_HighlightCull]
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            // The same animated selection color drives every highlighted submesh.
            half4 _MobileHighlightColor;
            TEXTURE2D(_HighlightTex);
            SAMPLER(sampler_HighlightTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _HighlightTex_ST;
                float4 _HighlightUV;
                half4 _HighlightTint;
                half _HighlightModel;
                half _HighlightVertexColors;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                float2 uv1 : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half3 shadedColor : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output = (Varyings)0;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS);
                if (_HighlightModel > 0)
                {
                    float2 uv = _HighlightUV.z == 1 ? input.uv1 : input.uv;
                    uv *= _HighlightTex_ST.xy;
                    output.uv = float2(dot(uv, float2(_HighlightUV.x, -_HighlightUV.y)),
                                       dot(uv, _HighlightUV.yx)) + _HighlightTex_ST.zw;

                    // A soft light above the viewer keeps shape readable even in dark scenes.
                    float3 normalWS = TransformObjectToWorldNormal(input.normalOS, false);
                    float3 normalVS = TransformWorldToViewDir(normalWS);
                    half light = 0.65h + 0.35h * dot(SafeNormalize(normalVS), half3(-0.4h, 0.6h, 0.69h));
                    half3 vertexColor = _HighlightVertexColors > 0 ? input.color.rgb : half3(1, 1, 1);
                    output.shadedColor = _HighlightTint.rgb * vertexColor * light;
                }
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                if (_HighlightModel == 0)
                {
                    return half4(_MobileHighlightColor.rgb, 1);
                }
                half3 surface = SAMPLE_TEXTURE2D(_HighlightTex, sampler_HighlightTex, input.uv).rgb;
                return half4(lerp(surface * input.shadedColor, _MobileHighlightColor.rgb, 0.3h), 1);
            }
            ENDHLSL
        }
    }
}
