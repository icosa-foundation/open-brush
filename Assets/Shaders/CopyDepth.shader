// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

Shader "Hidden/Open Brush/CopyDepth"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "CopyDepth"
            ZTest Always
            ZWrite[_ZWrite]
            ColorMask R
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag
            #pragma multi_compile _ _DEPTH_MSAA_2 _DEPTH_MSAA_4 _DEPTH_MSAA_8
            #pragma multi_compile _ _OUTPUT_DEPTH

            // Keep URP's stereo setup and MSAA resolve. Its fragment shader reads
            // positionCS directly, losing the Y-flip supplied by the copy pass.
            // See Unity UUM-146437.
            #define frag UrpCopyDepthFragment
            #include "Packages/com.unity.render-pipelines.universal/Shaders/Utils/CopyDepthPass.hlsl"
            #undef frag

            #if defined(_OUTPUT_DEPTH)
            float frag(Varyings input) : SV_Depth
            #else
            float frag(Varyings input) : SV_Target
            #endif
            {
                if (_BlitScaleBias.y < 0.0)
                {
                    // texcoord already includes the requested scale and flip.
                    input.positionCS.y = input.texcoord.y * _BlitTexture_TexelSize.w;
                }
                return UrpCopyDepthFragment(input);
            }
            ENDHLSL
        }
    }
}
