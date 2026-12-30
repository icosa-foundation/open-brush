Shader "Open Brush/Experimental/Clay"
{
    Properties
    {
        _Scale ("Impression scale", Range(0.25, 12)) = 3.2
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

            float3 Hash(float3 p)
            {
                p = frac(p * float3(.1031, .11369, .13787));
                p += dot(p, p.yzx + 19.19);
                return frac((p.xxy + p.yzz) * p.zyx);
            }

            // Overlapping shallow impressions. Compact support makes cell boundaries
            // continuous. Each stamp carries a warped, partial loop of skin ridges.
            float Relief(float3 p, float footprint, out float3 gradient)
            {
                float3 cell = floor(p - .5);
                float height = 0;
                gradient = 0;
                float fade = 1 - smoothstep(.009, .035, footprint);
                [unroll] for (int i = 0; i < 8; i++)
                {
                    float3 id = cell + float3(i & 1, (i >> 1) & 1, i >> 2);
                    float3 rnd = Hash(id);
                    float3 q = p - (id + .5 + (rnd - .5) * .46);
                    float w = saturate(1 - dot(q,q) * 1.72);
                    float3 axis = normalize(rnd - .5 + .001);
                    float3 d = q + .65 * axis * dot(axis,q);
                    float warp = 12 * q.x + 5 * q.z;
                    float ridge = length(d) + .028 * sin(warp);
                    float3 dr = (d + .65 * axis * dot(axis,d)) / max(length(d), .0001)
                              + .028 * cos(warp) * float3(12,0,5);
                    float ink = smoothstep(.48,.82,rnd.x) * fade * _Prints;
                    float angle = 94 * ridge;
                    float depth = -.047 + ink * .002 * sin(angle);
                    height += w*w * depth;
                    gradient += -6.88 * w * q * depth + w*w * ink * .188 * cos(angle) * dr;
                }
                return height;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 n = normalize(i.normal);
                float3 p = i.clay.xyz * _Scale;
                float3 dx = ddx(i.world), dy = ddy(i.world);
                float3 px = ddx(p), py = ddy(p);
                float stepSize = max(length(px), length(py));
                float3 gradient;
                float h = Relief(p, stepSize, gradient);
                // Screen derivatives give a seam-free surface gradient even on the caps.
                float3 r1 = cross(dy,n), r2 = cross(n,dx);
                float det = dot(dx,r1);
                float toWorld = length(dx) / max(length(px), 1e-7);
                float3 slope = (dot(gradient,px)*r1 + dot(gradient,py)*r2) * sign(det) * toWorld;
                n = normalize(n - _Detail * slope / max(abs(det), 1e-12));
                Light main = GetMainLight();
                float3 l = main.direction;
                half3 energy = main.color;
                float3 view = GetWorldSpaceNormalizeViewDir(i.world);
                half3 ambient = max(.12, SampleSH(n));
                if (_Studio > .5)
                {
                    l = normalize(float3(-.5,.78,-.53));
                    view = float3(0,0,-1);
                    energy = half3(1,.94,.86);
                    ambient = lerp(half3(.29,.21,.18), half3(.63,.67,.76), n.y * .5 + .5);
                }
                float nl = dot(n,l);
                float wrap = saturate((nl + .32) / 1.32);
                float edge = pow(1 - saturate(dot(view,n)), 3);
                float gloss = pow(saturate(dot(n, normalize(view + l))), 16);
                half3 pigment = i.tint * (1 + h * .95);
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
