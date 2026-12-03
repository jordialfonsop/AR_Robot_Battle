// Unlit, alpha-blended, vertex-coloured (LineRenderer colours) - for the arena outline, setup rectangle and tag
// outlines. Like ARRB/ToonVertexColor it fades out behind real-world objects when the Quest 3 Depth API enables
// HARD_/SOFT_OCCLUSION. URP, single-pass instanced / multiview safe.
Shader "ARRB/UnlitOccluded"
{
    Properties
    {
        _Color ("Colour", Color) = (1, 1, 1, 1)
        _OcclusionStrength ("Real-world occlusion (0 = always on top)", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "IgnoreProjector" = "True" }

        Pass
        {
            Name "UnlitOccluded"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            ZWrite Off
            // Premultiplied alpha (the colour is multiplied by alpha below).
            Blend One OneMinusSrcAlpha, One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ HARD_OCCLUSION SOFT_OCCLUSION

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "ARRBOcclusion.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _OcclusionStrength;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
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
                o.color = input.color * _Color;
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half a = input.color.a;
            #if defined(HARD_OCCLUSION) || defined(SOFT_OCCLUSION)
                a *= lerp(1.0, ARRB_EnvironmentVisibility(input.positionWS), _OcclusionStrength);
                clip(a - 0.005);
            #endif
                return half4(input.color.rgb * a, a);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
