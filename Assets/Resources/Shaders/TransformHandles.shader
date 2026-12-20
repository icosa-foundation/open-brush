Shader "Hidden/OpenBrush/TransformHandles"
{
    SubShader
    {
        Tags { "Queue"="Overlay" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            // A pivot inside a solid model must still be visible and reachable.
            ZWrite Off
            ZTest Always
            Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float3 positionOS : POSITION;
                half4 color : COLOR;
                float2 handle : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            float _LastHandle;
            float _Hover;
            float _OtherHover;
            float4 _ScaleAxes;
            float4 _RingRight, _RingUp;

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                float id = input.handle.x;
                float3 position = input.positionOS;
                if (input.handle.y == 4)
                {
                    position = position.x * _RingRight.xyz + position.y * _RingUp.xyz;
                }
                else
                {
                    position *= _ScaleAxes[(int)input.handle.y];
                }
                if (id > _LastHandle) position = 0;
                output.positionCS = TransformObjectToHClip(position);
                output.color = id == _Hover || id == _OtherHover ? half4(1, .78, .1, 1) : input.color;
                return output;
            }
            half4 frag(Varyings input) : SV_Target { return input.color; }
            ENDHLSL
        }
    }
}
