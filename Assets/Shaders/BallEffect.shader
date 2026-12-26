// 球体特效外壳：暗色裂纹（alpha 混合）+ 受击瞬时描边（菲涅尔加法）。
// 用法：给球加一个略大的子球体，挂本 shader 的材质，由 BallFeedback.cs 驱动参数。
//
// 为什么要两遍 Pass：
//   裂纹要"变暗"（alpha 混合），描边要"变亮"（加法），两种混合模式不能在同一个 Pass 里做。
//   之前的版本把裂纹做成橙色加法，叠在红色敌人球上对比度几乎为零，等于只对白球有效——那是 bug。
Shader "BallArena/BallEffect"
{
    Properties
    {
        [Header(Cracks)]
        _CrackTex ("裂纹遮罩 (取 R 通道)", 2D) = "black" {}
        _CrackColor ("裂纹颜色 (暗色)", Color) = (0.04, 0.03, 0.03, 1.0)
        _CrackAmount ("裂纹强度", Range(0, 2)) = 0.0

        [Header(Hit Flash)]
        _RimColor ("描边颜色", Color) = (1.0, 1.0, 1.0, 1.0)
        _RimIntensity ("描边强度", Range(0, 6)) = 0.0
        _RimPower ("描边锐度 (越大越贴边)", Range(0.5, 8)) = 2.5
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        ZWrite Off
        Cull Back

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_CrackTex);
        SAMPLER(sampler_CrackTex);

        float4 _CrackColor;
        float  _CrackAmount;
        float4 _RimColor;
        float  _RimIntensity;
        float  _RimPower;

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS   : NORMAL;
            float2 uv         : TEXCOORD0;
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float2 uv         : TEXCOORD0;
            float3 normalWS   : TEXCOORD1;
            float3 positionWS : TEXCOORD2;
        };

        Varyings vert(Attributes v)
        {
            Varyings o;
            VertexPositionInputs p = GetVertexPositionInputs(v.positionOS.xyz);
            o.positionCS = p.positionCS;
            o.positionWS = p.positionWS;
            o.normalWS = TransformObjectToWorldNormal(v.normalOS);
            o.uv = v.uv;
            return o;
        }

        float CrackMask(Varyings i)
        {
            return SAMPLE_TEXTURE2D(_CrackTex, sampler_CrackTex, i.uv).r;
        }

        float FresnelRim(Varyings i)
        {
            float3 n = normalize(i.normalWS);
            float3 viewDir = normalize(_WorldSpaceCameraPos - i.positionWS);
            float ndv = saturate(dot(n, viewDir));
            return pow(1.0 - ndv, _RimPower) * _RimIntensity;
        }
        ENDHLSL

        // ---- 1) 暗色裂纹：alpha 混合，任何底色上都能看出"变暗的裂缝" ----
        Pass
        {
            Name "Cracks"
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment fragCracks

            half4 fragCracks(Varyings i) : SV_Target
            {
                float a = saturate(CrackMask(i) * _CrackAmount);
                return half4(_CrackColor.rgb, a);
            }
            ENDHLSL
        }

        // ---- 2) 受击描边：加法叠加，贴边一圈亮环 ----
        Pass
        {
            Name "RimFlash"
            Blend One One

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment fragRim

            half4 fragRim(Varyings i) : SV_Target
            {
                float rim = FresnelRim(i);
                return half4(_RimColor.rgb * rim, 1.0);
            }
            ENDHLSL
        }
    }

    FallBack "Unlit/Transparent"
}
