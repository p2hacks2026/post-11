// Mac の画面(H.264 をデコードした YUV)を RawImage に映す。
// _MainTex = Y 面(R8)、_UVTex = UV 面(RG)。BT.709 のビデオレンジ(16-235)を RGB にする。
Shader "KomariAR/MacDisplay"
{
    Properties
    {
        [PerRendererData] _MainTex ("Y", 2D) = "black" {}
        _UVTex ("UV", 2D) = "gray" {}
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            TEXTURE2D(_UVTex);
            SAMPLER(sampler_UVTex);

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.color = input.color;
                output.uv = input.uv;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half y = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).r;
                half2 uv = SAMPLE_TEXTURE2D(_UVTex, sampler_UVTex, input.uv).rg;

                y = (y - 16.0 / 255.0) * (255.0 / 219.0);
                half cb = (uv.x - 128.0 / 255.0) * (255.0 / 224.0);
                half cr = (uv.y - 128.0 / 255.0) * (255.0 / 224.0);

                half3 rgb = saturate(half3(
                    y + 1.5748 * cr,
                    y - 0.1873 * cb - 0.4681 * cr,
                    y + 1.8556 * cb));

                // 映像は sRGB の値。リニア色空間のプロジェクトでは、ここでリニアに直す。
                #ifndef UNITY_COLORSPACE_GAMMA
                rgb = SRGBToLinear(rgb);
                #endif

                return half4(rgb, 1.0) * input.color;
            }
            ENDHLSL
        }
    }
}
