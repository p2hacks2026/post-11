// Sagyo/GhostHand : システム標準の手のような「半透明の白い手」(URP / VR Single Pass Instanced / SRP Batcher 対応)
//   ・中は薄い半透明、輪郭 (フレネル) は白くはっきり
//   ・先に深度だけ描いてから色を描くので、指が重なっても中の面が透けて二重に見えない
//   ・手首は頂点カラー G に沿ってフェードアウト (切り口を見せない)
Shader "Sagyo/GhostHand"
{
    Properties
    {
        _FillColor ("中の色 (A = 濃さ)", Color) = (0.93, 0.95, 0.98, 0.16)
        _EdgeColor ("ふちの色 (A = 濃さ)", Color) = (1, 1, 1, 0.95)
        _EdgePower ("ふちの鋭さ", Range(0.5, 8)) = 2.0
        _EdgeWidth ("ふちの広さ", Range(0, 1)) = 0.5
        _Opacity ("全体の濃さ", Range(0, 1)) = 1
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            half4 _FillColor;
            half4 _EdgeColor;
            half _EdgePower;
            half _EdgeWidth;
            half _Opacity;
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
            half3 normalWS : TEXCOORD0;
            float3 positionWS : TEXCOORD1;
            half fade : TEXCOORD2;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings vert(Attributes v)
        {
            Varyings o = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(v);
            UNITY_TRANSFER_INSTANCE_ID(v, o);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
            o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
            o.positionCS = TransformWorldToHClip(o.positionWS);
            o.normalWS = TransformObjectToWorldNormal(v.normalOS);
            o.fade = v.color.g;
            return o;
        }
        ENDHLSL

        // 1) 深度だけ先に書く (一番手前の面だけが色を持つようにする)
        Pass
        {
            Name "DepthPrime"
            Tags { "LightMode"="SRPDefaultUnlit" }
            ZWrite On
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                clip(i.fade * _Opacity - 0.02);
                return 0;
            }
            ENDHLSL
        }

        // 2) 色
        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half3 n = normalize(i.normalWS);
                half3 v = GetWorldSpaceNormalizeViewDir(i.positionWS);
                half fres = pow(1.0 - saturate(dot(n, v)), _EdgePower);
                half edge = smoothstep(0.0, 1.0, saturate(fres * (1.0 + 3.0 * _EdgeWidth)));
                half3 col = lerp(_FillColor.rgb, _EdgeColor.rgb, edge);
                half a = lerp(_FillColor.a, _EdgeColor.a, edge) * i.fade * _Opacity;
                return half4(col, a);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
