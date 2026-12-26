Shader "BallArena/TideOrb"
{
    Properties
    {
        _Pearl ("Pearl", 2D) = "white" {}
        _Rare ("Solar", Float) = 0
        [PerRendererData] _Motion ("Phase and flight", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-20"
               "RenderType"="Transparent" "DisableBatching"="True" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            ZWrite Off
            Cull Off
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Rare;
            CBUFFER_END
            UNITY_INSTANCING_BUFFER_START(Pearls)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Motion)
            UNITY_INSTANCING_BUFFER_END(Pearls)
            TEXTURE2D(_Pearl);
            SAMPLER(sampler_Pearl);

            struct App {
                float4 pos : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Pixel {
                float4 pos : SV_POSITION;
                float3 coord : TEXCOORD0;
                float4 wave : TEXCOORD1;
            };

            Pixel vert(App v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                Pixel o;
                float4 motion = UNITY_ACCESS_INSTANCED_PROP(Pearls, _Motion);
                float t = _Time.y * 2.6 + motion.x;
                float flight = motion.y;
                float bob = sin(t) * (1-flight);
                float3 center = TransformObjectToWorld(float3(0,0,0));
                float diameter = length(mul((float3x3)unity_ObjectToWorld, float3(1,0,0)));
                float2 q = v.pos.xy;
                o.wave = float4(bob, cos(t*.82), sin(t*.82), flight);
                if(v.pos.z < 0) {
                    // One soft, ground-aligned contact patch. Spawn height is 0.55 m.
                    center.y -= .525;
                    center.xz += q * diameter * (.81 - bob*.05) * (1-flight);
                    o.pos = TransformWorldToHClip(center);
                    o.coord = float3(q, -1);
                } else {
                    center.y += bob * lerp(.056,.084,_Rare);
                    float3 view = TransformWorldToView(center);
                    float2 p = q * lerp(1.65,2.06,_Rare);
                    view.xy += p * diameter * .5 * (1+.035*bob);
                    o.pos = mul(UNITY_MATRIX_P,float4(view,1));
                    o.coord = float3(p,1);
                }
                return o;
            }

            // Smooth radial profiles maintain a legible edge even on distant pickups.
            float pulse(float x) { return exp2(-x*x); }

            half4 frag(Pixel i) : SV_Target
            {
                float2 p=i.coord.xy;
                float d2=dot(p,p);
                if (i.coord.z < 0) {
                    half shadow = saturate(1-d2);
                    shadow *= shadow * (.42-.06*i.wave.x);
                    return half4(half3(.023,.032,.063)*shadow,shadow);
                }
                float r=sqrt(d2);
                float aa=clamp(fwidth(r)*.52,.012,.24);
                float disc=1-smoothstep(1-aa,1+aa,r);
                half4 tex=SAMPLE_TEXTURE2D(_Pearl,sampler_Pearl,clamp(.5+p*.5,.015,.985));
                disc *= tex.a;
                float2 reflected = p - float2(.45*i.wave.y,.47+.14*i.wave.z);
                float glint = pulse(reflected.x*12)*pulse(reflected.y*3.8)
                            + pulse(reflected.x*4.2)*pulse(reflected.y*14);
                half3 pearl=tex.rgb * (1+.11*i.wave.x+.48*i.wave.w)
                           + glint * (.28+.23*i.wave.z);
                half3 tint=lerp(half3(.05,.83,1),half3(1,.54,.07),_Rare);
                float haze=saturate(1.63-r);
                float halo=haze*haze*(1-disc);
                half3 rgb=pearl*disc + halo*tint*(.56+.11*i.wave.x);
                float alpha=disc+halo*.32;

                if(_Rare>.5) {
                    // A tilted gold orbit: far arc behind the pearl, near arc in front.
                    float2 q=float2(.914*p.x-.406*p.y,.406*p.x+.914*p.y);
                    q.y*=2.14;
                    float orbit=length(q);
                    float band=abs(orbit-1.54);
                    float w=clamp(fwidth(orbit)*.55,.035,.24);
                    float front=lerp(1-disc,1,1-step(0,q.y));
                    float orbitLine=(1-smoothstep(.06,.11+w,band))*front;
                    float trim=(1-smoothstep(.14,.21+w,band))*front;
                    rgb=lerp(rgb,half3(.39,.114,.025),trim*.88);
                    rgb=lerp(rgb,half3(1.58,1.12,.32),orbitLine);
                    alpha=lerp(alpha,1,trim*.92);
                    float2 star=q-1.54*i.wave.yz;
                    star.y*=.47;
                    float spark=(pulse(star.x*13)*pulse(star.y*3.4)+pulse(star.x*3.4)*pulse(star.y*13))*front;
                    rgb+=half3(1.9,1.62,1.08)*spark;
                }
                return half4(rgb,saturate(alpha));
            }
            ENDHLSL
        }
    }
}
