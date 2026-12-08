// Sagyo/AvatarHand : VRChat アバター風の手用トゥーンシェーダー (URP / VR Single Pass Instanced / SRP Batcher 対応)
// lilToon の肌設定の考え方に合わせている:
//   ・影は「メインカラーに影色を乗算」+ 範囲(Border) と ぼかし(Blur)
//   ・リムライト (フレネル)
//   ・輪郭線は背面法 (法線方向に押し出した裏面)。幅は mm 指定。0 で無し
//   ・爪は頂点カラー R をマスクにして色を乗せる
Shader "Sagyo/AvatarHand"
{
    Properties
    {
        [Header(Main)]
        _BaseColor ("肌の色", Color) = (1, 0.89, 0.84, 1)
        _BaseMap ("テクスチャ", 2D) = "white" {}

        [Header(Shadow)]
        _ShadeColor ("影色 (乗算)", Color) = (1, 0.78, 0.76, 1)
        _ShadeBorder ("影の範囲", Range(0, 1)) = 0.48
        _ShadeBlur ("影のぼかし", Range(0.001, 0.5)) = 0.12
        _Shade2Color ("2影色 (乗算)", Color) = (0.93, 0.70, 0.72, 1)
        _Shade2Border ("2影の範囲", Range(0, 1)) = 0.22
        _Shade2Blur ("2影のぼかし", Range(0.001, 0.5)) = 0.15

        [Header(Rim Light)]
        _RimColor ("リムライト色", Color) = (1, 0.96, 0.92, 1)
        _RimStrength ("リムライト強さ", Range(0, 1)) = 0.25
        _RimPower ("リムライト鋭さ", Range(0.5, 8)) = 3.5

        [Header(Nail)]
        _NailColor ("爪の色", Color) = (1, 0.80, 0.80, 1)
        _NailStrength ("爪の強さ", Range(0, 1)) = 0.6

        [Header(Outline)]
        _OutlineColor ("輪郭線の色", Color) = (0.42, 0.24, 0.22, 1)
        _OutlineWidth ("輪郭線の幅 (mm)", Range(0, 4)) = 0.8

        [Header(Light)]
        _LightDir ("固定ライト方向 (world, 光源へ向かう向き)", Vector) = (-0.4, 0.8, -0.45, 0)
        [Toggle] _UseSceneLight ("シーンのメインライトの向きを使う", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor;
            half4 _ShadeColor;
            half4 _Shade2Color;
            half4 _RimColor;
            half4 _NailColor;
            half4 _OutlineColor;
            float4 _LightDir;
            half _ShadeBorder;
            half _ShadeBlur;
            half _Shade2Border;
            half _Shade2Blur;
            half _RimStrength;
            half _RimPower;
            half _NailStrength;
            float _OutlineWidth;
            half _UseSceneLight;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                float4 positionWSFog : TEXCOORD2;
                half nail : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 ws = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(ws);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.uv = TRANSFORM_TEX(v.uv, _BaseMap);
                o.positionWSFog = float4(ws, ComputeFogFactor(o.positionCS.z));
                o.nail = v.color.r;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half3 n = normalize(i.normalWS);
                half3 l = normalize(lerp(normalize(_LightDir.xyz), GetMainLight().direction, _UseSceneLight));
                half h = dot(n, l) * 0.5 + 0.5;

                half3 col = _BaseColor.rgb * SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb;
                col = lerp(col, col * _NailColor.rgb, smoothstep(0.35, 0.65, i.nail) * _NailStrength);

                half lit1 = smoothstep(_ShadeBorder - _ShadeBlur, _ShadeBorder + _ShadeBlur, h);
                half lit2 = smoothstep(_Shade2Border - _Shade2Blur, _Shade2Border + _Shade2Blur, h);
                half3 shade = lerp(_Shade2Color.rgb, _ShadeColor.rgb, lit2);
                col *= lerp(shade, half3(1, 1, 1), lit1);

                half3 v = GetWorldSpaceNormalizeViewDir(i.positionWSFog.xyz);
                half fres = pow(1.0 - saturate(dot(n, v)), _RimPower);
                col = lerp(col, _RimColor.rgb, fres * _RimStrength * lerp(0.35, 1.0, lit1));

                col = MixFog(col, i.positionWSFog.w);
                return half4(col, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Outline"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Front

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half fogFactor : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 ws = TransformObjectToWorld(v.positionOS.xyz);
                float3 nws = TransformObjectToWorldNormal(v.normalOS);
                ws += nws * (_OutlineWidth * 0.001);
                o.positionCS = TransformWorldToHClip(ws);
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }
            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                return half4(MixFog(_OutlineColor.rgb, i.fogFactor), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                return o;
            }
            half frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                return i.positionCS.z;
            }
            ENDHLSL
        }
    }
    Fallback "Universal Render Pipeline/Unlit"
}
