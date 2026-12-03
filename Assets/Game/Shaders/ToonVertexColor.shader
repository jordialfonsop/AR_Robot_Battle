// Cartoony low-poly look for the procedural meshes (robots, arena decor).
// Colour comes from vertex colours (one material for everything); lighting is the URP main light,
// quantised into a few bands, plus a soft rim. _Tint / _Desaturate are set per robot (e.g. grey when lost).
// URP, single-pass instanced / multiview safe (Quest).
// Real-world occlusion (Quest 3 Depth API): when EnvironmentDepthManager enables HARD_/SOFT_OCCLUSION, pixels behind
// real objects (hands, furniture, people) fade out to passthrough. Fully hidden pixels are discarded (no depth write).
// See ARRBOcclusion.hlsl: the arena surface and the real robots never hide anything. _OcclusionStrength 0 = on top.
Shader "ARRB/ToonVertexColor"
{
    Properties
    {
        _Tint ("Tint", Color) = (1, 1, 1, 1)
        _Desaturate ("Desaturate", Range(0, 1)) = 0
        _Bands ("Light bands", Range(1, 6)) = 3
        _Ambient ("Ambient", Color) = (0.55, 0.55, 0.62, 1)
        _LightStrength ("Light strength", Range(0, 2)) = 0.7
        _RimColor ("Rim colour (alpha = strength)", Color) = (1, 1, 1, 0.35)
        _RimPower ("Rim power", Range(0.5, 8)) = 3
        _OcclusionStrength ("Real-world occlusion (0 = always on top)", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        Pass
        {
            Name "ToonForward"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On
            // Premultiplied: opaque when visible (alpha 1), fades into passthrough where real objects cover it.
            Blend One OneMinusSrcAlpha, One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ HARD_OCCLUSION SOFT_OCCLUSION

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "ARRBOcclusion.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                half _Desaturate;
                half _Bands;
                half4 _Ambient;
                half _LightStrength;
                half4 _RimColor;
                half _RimPower;
                float _OcclusionStrength;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                VertexPositionInputs p = GetVertexPositionInputs(input.positionOS.xyz);
                o.positionCS = p.positionCS;
                o.positionWS = p.positionWS;
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.color = input.color;
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                Light mainLight = GetMainLight();
                float3 n = normalize(input.normalWS);
                half ndl = saturate(dot(n, mainLight.direction));
                half bands = max(1.0h, _Bands);
                half toon = floor(ndl * bands + 0.5h) / bands;          // hard light bands

                half3 baseCol = input.color.rgb * _Tint.rgb;
                half3 col = baseCol * (_Ambient.rgb + mainLight.color * toon * _LightStrength);

                float3 v = normalize(GetWorldSpaceViewDir(input.positionWS));
                half rim = pow(1.0h - saturate(dot(n, v)), _RimPower);
                col += _RimColor.rgb * rim * _RimColor.a;

                half grey = dot(col, half3(0.299h, 0.587h, 0.114h));
                col = lerp(col, grey.xxx, _Desaturate);

            #if defined(HARD_OCCLUSION) || defined(SOFT_OCCLUSION)
                float visible = lerp(1.0, ARRB_EnvironmentVisibility(input.positionWS), _OcclusionStrength);
                clip(visible - 0.01);
                return half4(col * visible, visible);
            #else
                return half4(col, 1.0h);
            #endif
            }
            ENDHLSL
        }
    }
    FallBack Off
}
