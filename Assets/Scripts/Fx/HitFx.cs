using UnityEngine;

/// <summary>
/// 球撞球的命中反馈。**只做表现，不参与任何判定。**
///
/// 改之前：`EVT HIT` 到了只播一个音效 + 0.04 震屏，画面上什么都没有 ——
/// 这是「战斗反馈差」最直接的原因（球撞在一起，看不见的力）。
///
/// 现在这一下由五层叠出来：
///   1. 星芒爆闪（朝向相机，半空也能看）
///   2. 沿撞击方向喷射的火花 + 反向回溅
///   3. 贴在命中点**正下方地面**上的锐利冲击环
///   4. 贴地环形飞溅 + 慢速上浮的余烬
///   5. 一下极短的点光
///
/// 强度用 0~1 归一化后驱动数量/尺寸/寿命，重击和轻碰要能一眼看出来。
/// </summary>
public static class HitFx
{
    /// <summary>
    /// <param name="position">命中点（服务器给的是被撞球的位置）</param>
    /// <param name="direction">撞击方向（从撞击者指向被撞者），决定火花喷射方向</param>
    /// <param name="color">撞击者皮肤色，让火花带上球的颜色</param>
    /// <param name="strength01">0~1，重击接近 1</param>
    /// </summary>
    public static void Play(Vector3 position, Vector3 direction, Color color, float strength01)
    {
        float s = Mathf.Clamp01(strength01);
        Vector3 dir = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector3.up;
        Color hot = Color.Lerp(color, Color.white, 0.3f);
        Color warm = Color.Lerp(color, new Color(1f, 0.82f, 0.5f), 0.35f);

        // ---- 1) 星芒爆闪：朝向相机，所以球在半空撞也看得见
        float starInten = 2.4f + 1.2f * s;
        var starMat = Tinted(VfxLibrary.Starburst, true, hot, starInten);
        var star = VfxLibrary.CreateBillboard("FxHitStar", position, 1f, starMat);
        if (star != null)
        {
            FxRunner.FlashBillboard(star.gameObject,
                                    0.7f + 0.9f * s, 1.5f + 1.9f * s,
                                    0.17f + 0.06f * s,
                                    starInten, 0f, 0.3f, 55f);
        }

        // ---- 2) 沿撞击方向的火花（拉伸成条）
        VfxLibrary.Emit(new VfxLibrary.Burst
        {
            position = position,
            direction = dir,
            texture = VfxLibrary.Spark,
            color = VfxLibrary.Hdr(Color.Lerp(color, Color.white, 0.40f), 2.2f),
            count = Mathf.RoundToInt(Mathf.Lerp(10f, 34f, s)),
            lifeMin = 0.12f,
            lifeMax = Mathf.Lerp(0.24f, 0.46f, s),
            speedMin = Mathf.Lerp(3f, 7f, s),
            speedMax = Mathf.Lerp(8f, 18f, s),
            sizeMin = Mathf.Lerp(0.06f, 0.10f, s),
            sizeMax = Mathf.Lerp(0.14f, 0.26f, s),
            gravity = 9f,
            radius = 0.05f,
            spreadDeg = Mathf.Lerp(35f, 70f, s),
            stretch = true,
            stretchLength = 2.2f,
            additive = true,
            drag = 1.2f
        });

        // 反向回溅：被打的一方也会往外崩一点，撞击才不是单向的
        VfxLibrary.Emit(new VfxLibrary.Burst
        {
            position = position,
            direction = -dir,
            texture = VfxLibrary.Spark,
            color = VfxLibrary.Hdr(warm, 1.8f),
            count = Mathf.RoundToInt(Mathf.Lerp(4f, 14f, s)),
            lifeMin = 0.10f,
            lifeMax = Mathf.Lerp(0.20f, 0.36f, s),
            speedMin = Mathf.Lerp(2f, 5f, s),
            speedMax = Mathf.Lerp(6f, 12f, s),
            sizeMin = 0.05f,
            sizeMax = Mathf.Lerp(0.12f, 0.20f, s),
            gravity = 9f,
            radius = 0.05f,
            spreadDeg = Mathf.Lerp(30f, 55f, s),
            stretch = true,
            stretchLength = 1.8f,
            additive = true,
            drag = 1.4f
        });

        // ---- 3) 冲击环：贴在命中点正下方的地面上。
        // 以前直接贴在球的高度，球一跳起来环就飘在半空 —— 这是「撞击特效有问题」里最明显的一条。
        Vector3 ground = SlamFx.GroundPoint(position);
        var ringMat = Tinted(VfxLibrary.ShockRing, true, color, 2.2f);
        var ring = VfxLibrary.CreateGroundDecal("FxHitRing", ground, 0.6f, ringMat);
        if (ring != null)
        {
            FxRunner.ExpandFade(ring.gameObject, 0.6f, Mathf.Lerp(2.2f, 4.6f, s),
                                0.30f, 2.2f, 0.2f, 0.35f);
        }

        // ---- 4) 贴地环形飞溅
        VfxLibrary.EmitSpray(new VfxLibrary.Spray
        {
            position = ground + Vector3.up * 0.15f,
            texture = VfxLibrary.Spark,
            additive = true,
            count = Mathf.RoundToInt(Mathf.Lerp(10f, 26f, s)),
            lifeMin = 0.16f,
            lifeMax = 0.36f,
            speedMin = 5f,
            speedMax = Mathf.Lerp(9f, 15f, s),
            arcMin = 5f,
            arcMax = 35f,
            sizeMin = 0.07f,
            sizeMax = 0.18f,
            color = VfxLibrary.Hdr(warm, 2.0f),
            gravity = 1.2f,
            drag = 2.0f,
            spawnRadius = 0.3f,
            spawnHeight = 0.2f,
            grow = 0.3f,
            fadeStart = 0.35f,
            stretch = true,
            stretchLength = 0.06f
        });

        // 余烬：撞完还飘一会儿
        VfxLibrary.EmitSpray(new VfxLibrary.Spray
        {
            position = position,
            texture = VfxLibrary.Glow,
            additive = true,
            count = Mathf.RoundToInt(Mathf.Lerp(8f, 18f, s)),
            lifeMin = 0.6f,
            lifeMax = 1.4f,
            speedMin = 0.5f,
            speedMax = 1.8f,
            arcMin = 50f,
            arcMax = 90f,
            sizeMin = 0.08f,
            sizeMax = 0.18f,
            color = VfxLibrary.Hdr(warm, 1.6f),
            gravity = -0.2f,
            drag = 1.2f,
            spawnRadius = 0.35f,
            spawnHeight = 0.3f,
            grow = 1.1f,
            fadeStart = 0.6f
        });

        // ---- 5) 点光：短、近、不抢戏
        FxRunner.FlashLight(position,
                            hot,
                            Mathf.Lerp(2.2f, 5.5f, s),
                            0.14f,
                            Mathf.Lerp(3.0f, 5.5f, s));
    }

    static Material Tinted(Texture2D tex, bool additive, Color color, float intensity)
    {
        var src = additive ? VfxLibrary.Additive(tex) : VfxLibrary.AlphaBlend(tex);
        var m = new Material(src);
        m.SetColor("_Color", color);
        m.SetFloat("_Intensity", intensity);
        return m;
    }
}
