// 卡通（Toon / 赛璐璐）材质：两段明暗 + 硬高光 + 边缘光 + 反向外扩描边。
//
// 三个 Pass：
//   Outline       Cull Front，把背面沿法线外扩后画成深色 → 屏幕上的描边
//   Forward       UniversalForward，主光按 smoothstep 压成两级台阶（cel shading）
//   ShadowCaster  投射阴影（不写这个 Pass，物体就完全不投影，球会"飘"）
//
// 描边宽度用**世界空间米**，不是物体空间：地形区块是 8×0.5×8 的拉伸 Cube，
// 用物体空间外扩会被缩放放大成巨大的黑边（踩过的坑）。
Shader "BallArena/Toon"
{
    Properties
    {
        _Tide("Luminous core",Float)=0
        [MainColor] _BaseColor ("底色", Color) = (1, 1, 1, 1)
        [MainTexture] _BaseMap ("贴图", 2D) = "white" {}
        _ShadowTint ("阴影色（乘算）", Color) = (0.68, 0.74, 0.92, 1)
        _ShadowThreshold ("明暗分界", Range(-1, 1)) = 0.1
        _ShadowSoftness ("分界柔和度", Range(0.001, 0.8)) = 0.05
        _ShadowDepth ("暗部压深", Range(0, 1)) = 0.0
        _RimColor ("边缘光色", Color) = (1, 1, 1, 1)
        _RimPower ("边缘范围", Range(0.5, 8)) = 3.4
        _RimIntensity ("边缘强度", Range(0, 2)) = 0.30
        _SpecIntensity ("高光强度", Range(0, 3)) = 0.40
        _SpecPower ("高光锐度", Range(2, 160)) = 42
        _AmbientBoost ("环境光增益", Range(0, 2)) = 0.65
        _OutlineColor ("描边色", Color) = (0.10, 0.11, 0.16, 1)
        _OutlineWidth ("描边宽度（米）", Range(0, 0.15)) = 0.025
        // 世界 UV 的缩放（单位：次/米）。默认 1/10 = 10 米一个平铺周期。
        // 给默认值是关键：旧场景里烘好的材质不会写这个属性，若默认 0 或 1 会变成
        // "每米铺一整张贴图"的密集格子。
        _TexWorldScale ("世界 UV 缩放（次/米）", Float) = 0.1
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        // ---------------------------------------------------------- 描边
        Pass
        {
            Name "Outline"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Front
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float _Tide;
                half4 _BaseColor;
                half4 _ShadowTint;
                float _ShadowThreshold;
                float _ShadowSoftness;
                float _ShadowDepth;
                half4 _RimColor;
                float _RimPower;
                float _RimIntensity;
                float _SpecIntensity;
                float _SpecPower;
                float _AmbientBoost;
                half4 _OutlineColor;
                float _OutlineWidth;
                float _TexWorldScale;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings { float4 positionCS : SV_POSITION; };
            Varyings vert (Attributes v)
            {
                Varyings o;
                float3 positionWS = TransformObjectToWorld(v.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.positionCS = TransformWorldToHClip(positionWS + normalWS * _OutlineWidth);
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                return half4(_OutlineColor.rgb, 1.0);
            }
            ENDHLSL
        }

        // ---------------------------------------------------------- 主 Pass
        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_instancing
            // 地形走世界空间投影：地图是逐格 Cube 拼的，用模型 UV 的话每一格都会
            // 重新铺一遍完整贴图 → 屏幕上出现密集格子（踩过的坑）。球体不启用这个关键字。
            #pragma shader_feature_local _WORLD_UV
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float _Tide;
                half4 _BaseColor;
                half4 _ShadowTint;
                float _ShadowThreshold;
                float _ShadowSoftness;
                float _ShadowDepth;
                half4 _RimColor;
                float _RimPower;
                float _RimIntensity;
                float _SpecIntensity;
                float _SpecPower;
                float _AmbientBoost;
                half4 _OutlineColor;
                float _OutlineWidth;
                float _TexWorldScale;
            CBUFFER_END

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 positionWS : TEXCOORD2;
                float fogFactor : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert (Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);

                VertexPositionInputs pos = GetVertexPositionInputs(v.positionOS.xyz);
                o.positionCS = pos.positionCS;
                o.positionWS = pos.positionWS;
                float3 normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.normalWS = normalWS;

                #if defined(_WORLD_UV)
                    // 按主导轴把世界坐标投到平面：顶/底面看 XZ，侧墙看 ZY / XY。
                    // 这样贴图在整个地图上连续铺开，不会在每个 Cube 上重新开始。
                    float3 an = abs(normalWS);
                    float3 p = pos.positionWS;
                    float2 wuv = (an.y >= an.x && an.y >= an.z) ? p.xz
                               : ((an.x >= an.z) ? float2(p.z, p.y) : float2(p.x, p.y));
                    o.uv = wuv * _TexWorldScale;
                #else
                    o.uv = TRANSFORM_TEX(v.uv, _BaseMap);
                #endif

                o.fogFactor = ComputeFogFactor(pos.positionCS.z);
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);

                half4 tex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv);
                half3 baseCol = tex.rgb * _BaseColor.rgb;

                float3 N = SafeNormalize(i.normalWS);
                float3 V = SafeNormalize(GetWorldSpaceViewDir(i.positionWS));

                Light mainLight = GetMainLight();

                // 两段台阶：明暗分界用 smoothstep 做出极窄的过渡（保留一点点柔度，避免锯齿）
                float ndl = saturate(dot(N, mainLight.direction));
                float ramp = smoothstep(_ShadowThreshold - _ShadowSoftness,
                                        _ShadowThreshold + _ShadowSoftness, ndl);

                half3 lit = baseCol * mainLight.color * lerp(_ShadowTint.rgb, half3(1, 1, 1), ramp);
                half3 ambient = SampleSH(N) * _AmbientBoost * baseCol;

                // 硬高光：只在亮部出现的一块
                float3 H = SafeNormalize(mainLight.direction + V);
                float spec = pow(saturate(dot(N, H)), _SpecPower) * _SpecIntensity * step(0.5, ramp);

                // 边缘光：让球在暗背景里也有轮廓
                float rim = pow(1.0 - saturate(dot(N, V)), _RimPower) * _RimIntensity;

                half3 col = lit + ambient + spec + rim * _RimColor.rgb;
                if (_Tide > 0.5) {
                    float f = saturate(dot(N,V));
                    float angle = 6.283185 * i.uv.x;
                    float strand = sin(13*i.uv.y+1.7*sin(angle*3+_Time.y)+_Time.y*1.65);
                    float band = pow(saturate(1-abs(strand)),7);
                    float pulse = .8+.2*sin(_Time.y*3.25);
                    half3 glow = lerp(_BaseColor.rgb,half3(1,1,1),.34);
                    col = col*.36 + glow*(pulse*band*.7 + 1.5*pow(1-f,2.6) + .25*pow(f,6));
                }
                col = MixFog(col, i.fogFactor);
                return half4(col, 1.0);
            }
            ENDHLSL
        }

        // ---------------------------------------------------------- 阴影
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings vert (Attributes v)
            {
                Varyings o;
                float3 positionWS = TransformObjectToWorld(v.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(v.normalOS);

                #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                    float3 lightDirectionWS = normalize(_LightPosition - positionWS);
                #else
                    float3 lightDirectionWS = _LightDirection;
                #endif

                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS));

                #if UNITY_REVERSED_Z
                    positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif

                o.positionCS = positionCS;
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }
    }

    Fallback "Universal Render Pipeline/Lit"
}
