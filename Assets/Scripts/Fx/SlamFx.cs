using UnityEngine;

/// <summary>
/// 下砸/落地冲击特效：贴地扩散环 + 裂纹贴花 + 尘环 + 火花 + 瞬时点光 + 镜头震动。
/// 判定和伤害完全在 Shockwave 里，这里只负责"看起来有重量"。
/// </summary>
public static class SlamFx
{
    /// <summary>落点特效。radius 用冲击波最大半径，strength01 用伤害归一</summary>
    public static void Play(Vector3 position, float radius, float strength01, Color color, Transform ignore = null)
    {
        strength01 = Mathf.Clamp01(strength01);
        radius = Mathf.Max(1f, radius);
        float s = strength01;
        Vector3 ground = GroundPoint(position, ignore);

        Color hot = Color.Lerp(color, Color.white, 0.25f);                          // 白热色（只带一点白，留住球色）
        Color warm = Color.Lerp(color, new Color(1f, 0.82f, 0.50f), 0.35f);         // 火花偏暖

        // ---- 1) 地面闪光：一瞬间把落点周围照亮，然后马上收掉
        // 强度压在 1.5 以下：落点中心同时叠着闪光/星芒/环/光柱，再高就整片过曝成白饼。
        var flashMat = Tinted(VfxLibrary.Glow, true, hot, 1.4f);
        var flash = VfxLibrary.CreateGroundDecal("FxSlamFlash", ground, 1f, flashMat);
        FxRunner.ExpandFade(flash.gameObject, radius * 0.5f, radius * 1.5f, 0.18f, 1.4f, 0f, 0.2f);

        // ---- 2) 主冲击环：细锐、带内侧拖尾，先快后慢地扩开
        // 原来用的是资源包里那张柔光圆环，放大 + Bloom 之后是一坨白饼；现在换成运行时算的锐环。
        var ringMat = Tinted(VfxLibrary.ShockRing, true, color, 2.4f);
        var ring = VfxLibrary.CreateGroundDecal("FxSlamRing", ground, 0.8f, ringMat);
        FxRunner.ExpandFade(ring.gameObject, 0.8f, radius * 2.2f, 0.40f + 0.10f * s, 2.4f, 0.5f, 0.45f);

        // ---- 3) 冲击环墙：竖着的波壁，把平面冲击波撑出体积感
        // 墙不能太高：俯视角下 2 米高的墙会糊成一圈粗白带，0.9~1.4 米刚好只露出波脚。
        var wallMat = Tinted(VfxLibrary.Wall, true, Color.Lerp(color, Color.white, 0.20f), 1.3f);
        var wall = VfxLibrary.CreateRingWall("FxSlamWall", ground, 1f, 1f, wallMat);
        FxRunner.RingWallFade(wall.gameObject, 0.32f + 0.06f * s, 1.3f,
                              0.9f, radius * 2.1f, 0.9f + 0.5f * s, 0.08f);

        // ---- 4) 回波环：晚几帧出来的第二道环，制造「双重冲击」的层次
        FxRunner.Delay(0.085f, () =>
        {
            var m = Tinted(VfxLibrary.ShockRing, true, Color.Lerp(color, Color.white, 0.4f), 1.6f);
            var r2 = VfxLibrary.CreateGroundDecal("FxSlamRing2", ground, radius * 0.7f, m);
            FxRunner.ExpandFade(r2.gameObject, radius * 0.7f, radius * 3.0f, 0.62f, 1.6f, 0f, 0.3f);
        });

        // ---- 5) 星芒：落点中心的放射爆闪，边扩边转
        var starMat = Tinted(VfxLibrary.Starburst, true, hot, 2.6f);
        var star = VfxLibrary.CreateGroundDecal("FxSlamStar", ground, radius, starMat);
        FxRunner.ExpandFade(star.gameObject, radius * 0.7f, radius * 1.5f, 0.26f, 2.6f, 0f, 0.3f, 45f);

        // ---- 6) 裂纹贴花：留在地上慢慢褪，让"这里被砸过"有记忆点。
        // 暗纹负责给对比度，发光纹让它读成「能量裂痕」而不是「地脏了」。
        if (VfxLibrary.Crack != null)
        {
            var crackMat = Tinted(VfxLibrary.Crack, false, new Color(0.02f, 0.02f, 0.05f, 0.6f), 1f);
            var crack = VfxLibrary.CreateGroundDecal("FxSlamCrack", ground, radius * 0.85f, crackMat);
            FxRunner.ExpandFade(crack.gameObject, radius * 0.85f, radius * 1.35f, 2.6f, 0.6f, 0f, 0.5f);

            var glowMat = Tinted(VfxLibrary.Crack, true, Color.Lerp(color, Color.white, 0.20f), 1.5f);
            var glow = VfxLibrary.CreateGroundDecal("FxSlamCrackGlow", ground, radius * 0.85f, glowMat);
            FxRunner.ExpandFade(glow.gameObject, radius * 0.85f, radius * 1.30f, 1.8f, 1.5f, 0f, 0.25f);
        }

        // ---- 7) 冲击光柱：外层彩色 + 内层白热芯
        var pillarMat = Tinted(VfxLibrary.Glow, true, Color.Lerp(color, Color.white, 0.20f), 1.8f);
        var pillar = VfxLibrary.CreatePillar("FxSlamPillar", ground, 1f, 1f, pillarMat);
        FxRunner.PillarFade(pillar.gameObject,
                            0.32f + 0.12f * s,
                            1.8f + 1.2f * s,
                            1.3f + radius * 0.30f, 0.22f,
                            0.6f, radius * 1.3f + 2.6f);

        var coreMat = Tinted(VfxLibrary.Glow, true, Color.white, 2.6f);
        var core = VfxLibrary.CreatePillar("FxSlamPillarCore", ground, 1f, 1f, coreMat);
        FxRunner.PillarFade(core.gameObject,
                            0.22f + 0.08f * s,
                            2.6f,
                            0.55f + radius * 0.10f, 0.06f,
                            0.4f, radius * 0.9f + 1.6f);

        // ---- 8) 粒子四层
        // a) 贴地放射火花：沿地面向四周高速拉开，拉伸成线
        VfxLibrary.EmitSpray(new VfxLibrary.Spray
        {
            position = ground + Vector3.up * 0.12f,
            texture = VfxLibrary.Spark,
            additive = true,
            count = Mathf.RoundToInt(40f + 40f * s),
            lifeMin = 0.22f,
            lifeMax = 0.60f,
            speedMin = 9f,
            speedMax = 22f + 8f * s,
            arcMin = 2f,
            arcMax = 22f,
            sizeMin = 0.12f,
            sizeMax = 0.28f,
            color = VfxLibrary.Hdr(warm, 2.2f),
            gravity = 0.6f,
            drag = 2.2f,
            spawnRadius = 0.35f,
            spawnHeight = 0.15f,
            grow = 0.3f,
            fadeStart = 0.35f,
            stretch = true,
            stretchLength = 0.055f
        });

        // b) 向上喷溅：抛物线，落下来有重量
        VfxLibrary.EmitSpray(new VfxLibrary.Spray
        {
            position = ground + Vector3.up * 0.15f,
            texture = VfxLibrary.Glow,
            additive = true,
            count = Mathf.RoundToInt(26f + 30f * s),
            lifeMin = 0.40f,
            lifeMax = 1.0f,
            speedMin = 5f,
            speedMax = 13f + 4f * s,
            arcMin = 35f,
            arcMax = 80f,
            sizeMin = 0.10f,
            sizeMax = 0.24f,
            color = VfxLibrary.Hdr(hot, 2.0f),
            gravity = 1.6f,
            drag = 0.6f,
            spawnRadius = 0.4f,
            spawnHeight = 0.2f,
            grow = 0.25f,
            fadeStart = 0.5f
        });

        // c) 余烬：慢悠悠往上飘，寿命长，冲击过后地上还亮着
        VfxLibrary.EmitSpray(new VfxLibrary.Spray
        {
            position = ground + Vector3.up * 0.2f,
            texture = VfxLibrary.Glow,
            additive = true,
            count = Mathf.RoundToInt(22f + 26f * s),
            lifeMin = 1.2f,
            lifeMax = 2.6f,
            speedMin = 0.8f,
            speedMax = 2.6f,
            arcMin = 60f,
            arcMax = 90f,
            sizeMin = 0.10f,
            sizeMax = 0.22f,
            color = VfxLibrary.Hdr(warm, 2.4f),
            gravity = -0.25f,
            drag = 1.2f,
            spawnRadius = radius * 0.6f,
            spawnHeight = 0.4f,
            grow = 1.1f,
            fadeStart = 0.6f
        });

        // c2) 二次迸发：晚 0.1 秒再炸一小圈，冲击就有了节奏而不是一次性
        FxRunner.Delay(0.10f, () =>
        {
            VfxLibrary.EmitSpray(new VfxLibrary.Spray
            {
                position = ground + Vector3.up * 0.15f,
                texture = VfxLibrary.Spark,
                additive = true,
                count = Mathf.RoundToInt(18f + 18f * s),
                lifeMin = 0.2f,
                lifeMax = 0.5f,
                speedMin = 6f,
                speedMax = 14f,
                arcMin = 10f,
                arcMax = 55f,
                sizeMin = 0.09f,
                sizeMax = 0.2f,
                color = VfxLibrary.Hdr(hot, 2.0f),
                gravity = 1.0f,
                drag = 1.6f,
                spawnRadius = radius * 0.45f,
                spawnHeight = 0.2f,
                grow = 0.3f,
                fadeStart = 0.35f,
                stretch = true,
                stretchLength = 0.06f
            });
        });

        // d) 尘环：贴地向外推，边走边胀
        VfxLibrary.EmitSpray(new VfxLibrary.Spray
        {
            position = ground + Vector3.up * 0.25f,
            texture = VfxLibrary.Smoke,
            additive = false,
            count = Mathf.RoundToInt(16f + 20f * s),
            lifeMin = 0.5f,
            lifeMax = 1.1f,
            speedMin = 2.5f,
            speedMax = 6f + 2f * s,
            arcMin = 0f,
            arcMax = 25f,
            sizeMin = 1.0f,
            sizeMax = 2.4f,
            color = new Color(0.55f, 0.62f, 0.75f, 0.5f),
            gravity = -0.03f,
            drag = 1.6f,
            spawnRadius = 0.5f,
            spawnHeight = 0.2f,
            grow = 1.6f,
            fadeStart = 0.3f
        });

        // ---- 9) 瞬时点光：地面被砸亮一下
        FxRunner.FlashLight(ground + Vector3.up * 0.6f, color, 3f + 6f * strength01, 0.20f, radius * 2.6f);

        // ---- 10) 镜头震动：只有玩家附近才震
        // 原来这里按「落点到相机」的直线距离衰减，而且最差也保留 20% 强度 ——
        // 相机恒定悬在玩家身后 12 米高，等于这个衰减根本不生效，
        // 地图另一头 AI 砸一下也会晃镜头。改走 ShakeAt：以镜头正在看的球为圆心量水平距离，
        // 冲击波越大传得越远，超出范围就完全不震。
        CameraShake.ShakeAt(ground,
                            0.10f + 0.42f * strength01,
                            0.26f + 0.12f * strength01,
                            4f + radius * 0.4f,          // 这个距离内满强度
                            14f + radius * 1.6f);        // 超出这个距离完全不震
    }

    /// <summary>空中起手下砸：向下的一小束冲刺气流</summary>
    public static void PlaySlamStart(Vector3 position, Color color)
    {
        VfxLibrary.Emit(new VfxLibrary.Burst
        {
            position = position + Vector3.up * 0.4f,
            texture = VfxLibrary.Spark,
            color = VfxLibrary.Hdr(color, 2.0f),
            count = 18,
            lifeMin = 0.12f,
            lifeMax = 0.28f,
            speedMin = 4f,
            speedMax = 8f,
            sizeMin = 0.10f,
            sizeMax = 0.20f,
            gravity = -0.6f,
            radius = 0.25f,
            spreadDeg = 28f,
            direction = Vector3.up,
            stretch = true,
            stretchLength = 0.05f,
            additive = true
        });

        // 起手时球身周围一圈向内收的聚能环：读得出「在蓄力」
        var ringMat = Tinted(VfxLibrary.ShockRing, true, Color.Lerp(color, Color.white, 0.25f), 1.8f);
        var ring = VfxLibrary.CreateGroundDecal("FxSlamCharge", position - Vector3.up * 0.45f, 3.2f, ringMat);
        FxRunner.ExpandFade(ring.gameObject, 3.2f, 0.7f, 0.20f, 1.8f, 0.3f, 0.6f);
    }

    static readonly RaycastHit[] hitBuffer = new RaycastHit[16];

    /// <summary>
    /// 射线找到落点正下方的地面。
    /// 关键点：射线从高处往下打，会先撞到球自己——必须用 ignore 把这颗球的碰撞体跳过，
    /// 否则贴花会贴在球顶而不是地上（踩过一次的坑）。
    /// </summary>
    public static Vector3 GroundPoint(Vector3 position, Transform ignore = null)
    {
        return TryGroundPoint(position, out Vector3 p, ignore) ? p : new Vector3(position.x, 0f, position.z);
    }

    public static bool TryGroundPoint(Vector3 position, out Vector3 point, Transform ignore = null)
    {
        if(MapGenerator.LiveHeight!=null) {
            float h=MapGenerator.LiveHeight(position);
            point=new Vector3(position.x,float.IsNaN(h)?0:h,position.z);
            return !float.IsNaN(h);
        }
        Vector3 origin = position + Vector3.up * 6f;
        int n = Physics.RaycastNonAlloc(origin, Vector3.down, hitBuffer, 40f, ~0, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        point = new Vector3(position.x, 0f, position.z);
        bool found = false;

        for (int i = 0; i < n; i++)
        {
            var hit = hitBuffer[i];
            if (hit.collider == null) continue;
            if (ignore != null && (hit.collider.transform == ignore || hit.collider.transform.IsChildOf(ignore))) continue;
            if (hit.distance >= best) continue;
            best = hit.distance;
            point = hit.point;
            found = true;
        }
        return found;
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
