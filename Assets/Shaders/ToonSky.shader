// 卡通天空盒：三段平涂渐变 + 太阳圆盘 + 棉花糖云。
// 和 ArenaSky（霓虹版）并存，由 ArenaArt 按风格挑一个。
// 走内置 CG 天空盒语法：URP 的 DrawSkybox 仍然走内置路径，这套写法在 URP 下可用。
Shader "BallArena/ToonSky"
{
    Properties
    {
        _TopColor ("天顶色", Color) = (0.30, 0.62, 0.98, 1)
        _HorizonColor ("地平线色", Color) = (0.72, 0.90, 1.00, 1)
        _BottomColor ("底景色", Color) = (0.52, 0.80, 0.98, 1)
        _CloudColor ("云色", Color) = (1, 1, 1, 1)
        _CloudCover ("云量", Range(0, 1)) = 0.42
        _CloudScale ("云尺寸", Float) = 2.6
        _CloudSpeed ("云的移动速度", Float) = 0.02
        _SunColor ("太阳色", Color) = (1, 0.96, 0.82, 1)
        _SunSize ("太阳大小", Range(0.005, 0.2)) = 0.055
        _SunDir ("太阳方向", Vector) = (0.38, 0.45, 0.55, 0)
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
            fixed4 _CloudColor;
            fixed4 _SunColor;
            float _CloudCover;
            float _CloudScale;
            float _CloudSpeed;
            float _SunSize;
            float4 _SunDir;

            struct appdata { float4 vertex : POSITION; };
            struct v2f { float4 pos : SV_POSITION; float3 dir : TEXCOORD0; };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.dir = v.vertex.xyz;
                return o;
            }

            float hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float vnoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = hash21(i);
                float b = hash21(i + float2(1, 0));
                float c = hash21(i + float2(0, 1));
                float d = hash21(i + float2(1, 1));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            float fbm(float2 p)
            {
                float s = 0.0;
                float a = 0.5;
                for (int k = 0; k < 4; k++)
                {
                    s += vnoise(p) * a;
                    p *= 2.05;
                    a *= 0.5;
                }
                return s;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float3 d = normalize(i.dir);
                float h = d.y;

                // 三段平涂：底部 → 地平线 → 天顶（台阶用窄 smoothstep，保持卡通硬边感）
                float3 col = lerp(_BottomColor.rgb, _HorizonColor.rgb, smoothstep(-0.35, -0.02, h));
                col = lerp(col, _TopColor.rgb, smoothstep(0.0, 0.55, h));

                // 太阳：圆盘 + 一圈淡淡的晕
                float3 sunDir = normalize(_SunDir.xyz);
                float sd = dot(d, sunDir);
                float sunDisc = step(1.0 - _SunSize, sd);
                float sunHalo = smoothstep(1.0 - _SunSize * 2.6, 1.0 - _SunSize, sd) * 0.35;
                col = lerp(col, _SunColor.rgb, saturate(sunDisc + sunHalo));

                // 云：把方向投影到一个"天穹平面"上做 fbm，阈值化出棉花糖块
                float y = max(h, 0.06);
                float2 uv = d.xz / y * _CloudScale + float2(_Time.y * _CloudSpeed, _Time.y * _CloudSpeed * 0.4);
                float n = fbm(uv);
                float cover = smoothstep(1.0 - _CloudCover, 1.0 - _CloudCover + 0.06, n) * smoothstep(0.02, 0.22, h);
                // 云底稍微暗一点，做出体积
                float shade = 0.86 + 0.14 * smoothstep(0.35, 0.6, n);
                col = lerp(col, _CloudColor.rgb * shade, saturate(cover));

                // Soft reflected strata below the islands, visible through the gaps.
                float veil = fbm(d.xz*3.1+float2(_Time.y*.012,0));
                col=lerp(col,_CloudColor.rgb,smoothstep(.38,.84,veil)*saturate(-h*1.6)*.43);
                return fixed4(col, 1.0);
            }
            ENDCG
        }
    }

    Fallback Off
}
