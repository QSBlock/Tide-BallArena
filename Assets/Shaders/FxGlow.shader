// 通用特效材质：一张贴图 + 顶点色 + 颜色 + 强度，混合方式由材质上的 _SrcBlend/_DstBlend 决定。
//   加法（发光、火花、冲击环）：_SrcBlend=5(SrcAlpha)  _DstBlend=1(One)
//   透明（烟尘、弹坑贴花）    ：_SrcBlend=5(SrcAlpha)  _DstBlend=10(OneMinusSrcAlpha)
// 代码里不用各建一个 shader，VfxLibrary 两个预设都从这里派生。
//
// 走 CG 而不是 URP HLSL：没有 LightMode 标记的 Pass 在 URP 里按 SRPDefaultUnlit 渲染，
// 不需要 include URP 的路径，也就不会因为包路径变化变成粉色。
Shader "BallArena/FxGlow"
{
    Properties
    {
        _MainTex ("贴图", 2D) = "white" {}
        _Color ("颜色", Color) = (1, 1, 1, 1)
        _Intensity ("强度", Float) = 1
        _SrcBlend ("SrcBlend", Float) = 5
        _DstBlend ("DstBlend", Float) = 1
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" }
        Blend [_SrcBlend] [_DstBlend]
        ZWrite Off
        Cull Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color;
            float _Intensity;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.color = v.color;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 t = tex2D(_MainTex, i.uv);
                fixed4 c;
                c.rgb = t.rgb * _Color.rgb * i.color.rgb * _Intensity;
                c.a = t.a * _Color.a * i.color.a;
                return c;
            }
            ENDCG
        }
    }

    Fallback "Sprites/Default"
}
