// 背景をくり抜いて、そこだけ現実(パススルーの映像)が見えるようにする面。
// すでに描かれた色とアルファを 0 に近づける。PICO は画面のアルファが 0 の部分に現実の映像を合成する。
// スカイボックスの後・ウィンドウ(UI)の前に描くので、手前にあるウィンドウはくり抜かれずに残る。
Shader "KomariAR/PassthroughCutout"
{
    Properties
    {
        _Strength ("Strength", Range(0, 1)) = 1
        _Feather ("Edge softness (UV)", Vector) = (0.06, 0.12, 0, 0)
    }

    SubShader
    {
        Tags { "Queue" = "Transparent-100" "RenderType" = "Transparent" "IgnoreProjector" = "True" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest LEqual
        Blend Zero OneMinusSrcAlpha

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half _Strength;
                float4 _Feather;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                // 縁に向かってなめらかに消す。
                float2 edge = min(input.uv, 1.0 - input.uv) / max(_Feather.xy, 1e-4);
                half hole = smoothstep(0.0, 1.0, saturate(min(edge.x, edge.y))) * _Strength;
                return half4(0, 0, 0, hole);
            }
            ENDHLSL
        }
    }
}
