using UnityEngine;

/// <summary>
/// 下砸落点崩飞的**地块碎片**。
///
/// 用户的原话是「下砸也许可以使地面上产生一些'崩飞的地块'」。
/// 这里复用的是阵亡碎裂那套碎片（`BallShard`：纯视觉、自己积分、无碰撞体、有地面反弹），
/// 所以不会推动场上的球，也不受物理层设置影响。
///
/// 三个注意点：
///   1. **贴地高度**：碎片必须在落点所在的平面上弹，而不是固定 y=0
///      （高台上下砸时，固定 0 会让碎片整个穿下去）。所以先打一条射线求地面。
///   2. **颜色**：取当前风格的地表色再提亮，不然深色地板色做出来的碎片在深色地里看不见。
///   3. **数量**：原来 6~14 块、又大又白，像撒了一地方块；现在改成「更多、更小、更快」，
///      再叠一层发光的能量碎屑，读起来是「砸穿了」而不是「掉了几个箱子」。
/// </summary>
public static class DebrisFx
{
    public static void Slam(Vector3 position, float slamRadius, float strength01)
    {
        float s = Mathf.Clamp01(strength01);

        // 落点所在的平面（高台上下砸就弹在高台上）
        Vector3 ground = SlamFx.GroundPoint(position, null);

        int count = Mathf.RoundToInt(Mathf.Lerp(12f, 26f, s));
        // 碎片半径按冲击半径的 1/12 左右；下限兜住，免得"小小小"卡时碎成灰
        float fragRadius = Mathf.Max(0.14f, slamRadius * 0.085f);

        Color c = TerrainColor();

        BallShatter.SpawnFragments(
            ground + Vector3.up * 0.15f,
            fragRadius,
            c,
            count: count,
            sizeRatio: 0.75f,
            speedMin: 2.4f,
            speedMax: Mathf.Lerp(4.5f, 8.5f, s),
            lifetime: 0.95f,
            shrinkStart: 0.6f,
            colorJitter: 0.16f,
            groundY: ground.y + 0.02f);

        // 发光能量碎屑：和地块一起崩出去，但会拉成短线并且很快熄灭
        VfxLibrary.EmitSpray(new VfxLibrary.Spray
        {
            position = ground + Vector3.up * 0.2f,
            texture = VfxLibrary.Spark,
            additive = true,
            count = Mathf.RoundToInt(Mathf.Lerp(14f, 30f, s)),
            lifeMin = 0.25f,
            lifeMax = 0.6f,
            speedMin = 5f,
            speedMax = Mathf.Lerp(10f, 17f, s),
            arcMin = 15f,
            arcMax = 65f,
            sizeMin = 0.07f,
            sizeMax = 0.17f,
            color = VfxLibrary.Hdr(Color.Lerp(c, new Color(1f, 0.85f, 0.55f), 0.5f), 2.0f),
            gravity = 1.8f,
            drag = 0.8f,
            spawnRadius = slamRadius * 0.35f,
            spawnHeight = 0.25f,
            grow = 0.3f,
            fadeStart = 0.4f,
            stretch = true,
            stretchLength = 0.07f
        });
    }

    /// <summary>当前风格的地表色，稍微提亮（深色地板色做碎片会看不见）</summary>
    static Color TerrainColor()
    {
        Color baseColor = ArenaArt.ZoneTint('B');
        // 霓虹风格地带走板缝的冷青，卡通风格带一块分区色，两者都能从底色推出来
        return Color.Lerp(baseColor, Color.white, 0.35f);
    }
}
