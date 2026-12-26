// 竞技场天空盒：天顶→地平线渐变 + 地平线辉光 + 星点。
// 不用任何贴图，参数全在材质上，重建场景时按分区氛围调色。
// 用 CG（内置管线语法）而不是 URP 的 HLSL：天空盒在 URP 里仍走内置 DrawSkybox，
// 这套写法在 URP 下能正常出图，也不依赖 URP 的 include 路径。
Shader "BallArena/Sky"
{
    Properties
    {
        _TopColor ("天顶色", Color) = (0.02, 0.03, 0.08, 1)
        _HorizonColor ("地平线色", Color) = (0.10, 0.14, 0.26, 1)
        _BottomColor ("底景色", Color) = (0.01, 0.01, 0.03, 1)
        _GlowColor ("地平线辉光", Color) = (0.45, 0.22, 0.85, 1)
        _GlowPower ("辉光强度", Float) = 1.0
        _StarStrength ("星点强度", Range(0, 3)) = 0.9
        _HazePower ("底部雾气", Range(0, 1)) = 0.55
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off
        ZWrite Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _TopColor;
            fixed4 _HorizonColor;
            fixed4 _BottomColor;
            fixed4 _GlowColor;
            float _GlowPower;
            float _StarStrength;
            float _HazePower;

            struct appdata
            {
                float4 vertex : POSITION;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 dir : TEXCOORD0;
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.dir = v.vertex.xyz;
                return o;
            }

            float hash31(float3 p)
            {
                p = frac(p * 0.3183099 + 0.1);
                p *= 17.0;
                return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float3 d = normalize(i.dir);
                float h = d.y;

                float3 col = lerp(_BottomColor.rgb, _HorizonColor.rgb, smoothstep(-0.45, -0.02, h));
                col = lerp(col, _TopColor.rgb, smoothstep(-0.02, 0.55, h));

                // 贴地平线的一圈冷光，给远处一个"城市光污染"的感觉
                float band = pow(saturate(1.0 - abs(h) * 3.2), 3.0);
                col += _GlowColor.rgb * band * _GlowPower * 0.35;

                // 星点：方向量化成格子后稀疏点亮，只在地平线以上
                float3 cell = floor(d * 220.0);
                float rnd = hash31(cell);
                float star = step(0.9955, rnd) * saturate(h * 2.5);
                float twinkle = 0.6 + 0.4 * sin(_Time.y * 1.7 + rnd * 40.0);
                col += star * twinkle * _StarStrength * float3(0.85, 0.92, 1.0);

                // 底部压暗，远处地形收进雾里
                col = lerp(col, _BottomColor.rgb * 1.2, saturate(-h * 1.6) * _HazePower);

                return fixed4(col, 1.0);
            }
            ENDCG
        }
    }
    Fallback Off
}
