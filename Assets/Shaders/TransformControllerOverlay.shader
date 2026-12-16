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

Shader "Custom/TransformControllerOverlay" {
Properties {
  _Color ("Color", Color) = (0, 1, 1, 1)
  _BlackOutlineInflation ("Black Outline Inflation", Range (0, 1)) = 0.0
  _ColoredOutlineInflation ("Colored Outline Inflation", Range (0, 1)) = 0.0
  _BaseInflation ("Base Inflation", Float) = 0.01
}

Category {
  SubShader {
    Tags { "RenderPipeline"="UniversalPipeline" "Queue"="AlphaTest+20" }

  Pass {
      Tags { "LightMode"="SRPDefaultUnlit" }
      Cull Front
      ZWrite On

      HLSLPROGRAM
      #pragma vertex vert
      #pragma fragment frag
      #pragma multi_compile_instancing
      #pragma target 3.0

      #include "UnityCG.cginc"
      #include "Packages/com.icosa.open-brush-unity-tools/Runtime/Shaders/Include/Brush.cginc"
      #include "Packages/com.icosa.open-brush-unity-tools/Runtime/Shaders/Include/ColorSpace.cginc"

      uniform float _BlackOutlineInflation;
      uniform float _Intensity;

      struct appdata_t {
        float4 vertex : POSITION;
        fixed4 color : COLOR;
        float3 normal : NORMAL;

        UNITY_VERTEX_INPUT_INSTANCE_ID
      };

      struct v2f {
        float4 vertex : POSITION;

        UNITY_VERTEX_INPUT_INSTANCE_ID

        UNITY_VERTEX_OUTPUT_STEREO
      };

      v2f vert (appdata_t v) {
        v2f o;

        UNITY_SETUP_INSTANCE_ID(v);
        UNITY_INITIALIZE_OUTPUT(v2f, o);
        UNITY_TRANSFER_INSTANCE_ID(v, o);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

        o.vertex = UnityObjectToClipPos(v.vertex + float4(v.normal * _BlackOutlineInflation * _Intensity,0));
        return o;
      }

      fixed4 frag (v2f i) : COLOR {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
        return float4(0,0,0,1);
      }
      ENDHLSL
    }

  Pass {
      Tags { "LightMode"="UniversalForward" }
      Cull Front
      ZWrite On

      HLSLPROGRAM
      #pragma vertex vert
      #pragma fragment frag
      #pragma multi_compile_instancing
      #pragma target 3.0

      #include "UnityCG.cginc"
      #include "Packages/com.icosa.open-brush-unity-tools/Runtime/Shaders/Include/Brush.cginc"
      #include "Packages/com.icosa.open-brush-unity-tools/Runtime/Shaders/Include/ColorSpace.cginc"

      uniform float _ColoredOutlineInflation;
      uniform float _BaseInflation;

      struct appdata_t {
        float4 vertex : POSITION;
        fixed4 color : COLOR;
        float3 normal : NORMAL;

        UNITY_VERTEX_INPUT_INSTANCE_ID
      };

      struct v2f {
        float4 vertex : POSITION;

        UNITY_VERTEX_INPUT_INSTANCE_ID

        UNITY_VERTEX_OUTPUT_STEREO
      };

      uniform float4 _Color;
      uniform float _Intensity;

      v2f vert (appdata_t v) {
        v2f o;

        UNITY_SETUP_INSTANCE_ID(v);
        UNITY_INITIALIZE_OUTPUT(v2f, o);
        UNITY_TRANSFER_INSTANCE_ID(v, o);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

        _ColoredOutlineInflation += _BaseInflation * abs(sin(_Time.w*2));
        o.vertex = UnityObjectToClipPos(v.vertex + float4(v.normal * _ColoredOutlineInflation * _Intensity,0));
        return o;
      }

      fixed4 frag (v2f i) : COLOR {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
        _Color = GetAnimatedSelectionColor(_Color);
        return float4(_Color.xyz,1);
      }
      ENDHLSL
    }
  }
}
}


