using UnityEngine;

/// <summary>
/// 地图崩塌的表现：整块下坠时的尘柱 + 余烬 + 地面闪一下。
/// 一批 20 块同时塌，所以这里做了节流——每 0.06 秒最多出一处，
/// 否则 20 柱粒子同时喷会把帧数吃掉，看起来也糊成一团。
/// </summary>
public static class CollapseFx
{
    static float lastEmitTime = -99f;
    const float MinInterval = 0.06f;

    public static void ChunkFalling(Vector3 chunkCenter, Color zoneGlow)
    {
        if (Time.time - lastEmitTime < MinInterval) return;
        lastEmitTime = Time.time;

        Vector3 p = new Vector3(chunkCenter.x, Mathf.Max(0f, chunkCenter.y), chunkCenter.z);

        // 尘柱：慢慢上升、向外散
        VfxLibrary.Emit(new VfxLibrary.Burst
        {
            position = p + Vector3.up * 0.5f,
            texture = VfxLibrary.Smoke,
            color = new Color(0.5f, 0.55f, 0.68f, 0.5f),
            count = 26,
            lifeMin = 1.4f,
            lifeMax = 2.8f,
            speedMin = 0.7f,
            speedMax = 2.4f,
            sizeMin = 2.0f,
            sizeMax = 4.6f,
            gravity = -0.04f,
            radius = 2.4f,
            spreadDeg = 55f,
            direction = Vector3.up,
            drag = 1.1f,
            additive = false
        });

        // 余烬：区块特有的分区色，从裂缝里往上飘
        VfxLibrary.Emit(new VfxLibrary.Burst
        {
            position = p + Vector3.up * 0.3f,
            texture = VfxLibrary.Glow,
            color = VfxLibrary.Hdr(zoneGlow, 2.4f),
            count = 22,
            lifeMin = 0.7f,
            lifeMax = 1.8f,
            speedMin = 1.2f,
            speedMax = 3.6f,
            sizeMin = 0.08f,
            sizeMax = 0.22f,
            gravity = -0.25f,
            radius = 2.2f,
            spreadDeg = 60f,
            direction = Vector3.up,
            additive = true
        });

        FxRunner.FlashLight(p + Vector3.up * 1.2f, zoneGlow, 3.2f, 0.45f, 14f);

        // 只有玩家在附近才震，远处 20 块一起震会晕。
        // 原来按「区块到相机」的直线距离判断，但相机恒定悬在玩家身后 12 米高，
        // 这个距离几乎总是落在阈值内 —— 改用 CameraShake.ShakeAt 按玩家球的水平距离算。
        CameraShake.ShakeAt(p, 0.12f, 0.35f, 8f, 26f);
    }

    /// <summary>区块进入预警：一圈慢速红环，提示"这块要没了"</summary>
    public static void WarnPulse(Vector3 chunkCenter, Color color)
    {
        Vector3 p = SlamFx.GroundPoint(chunkCenter);
        var mat = new Material(VfxLibrary.Additive(VfxLibrary.Ring));
        mat.SetColor("_Color", color);
        mat.SetFloat("_Intensity", 1.4f);
        var ring = VfxLibrary.CreateGroundDecal("FxWarnRing", p, 1.5f, mat);
        FxRunner.ExpandFade(ring.gameObject, 1.5f, 8f, 1.1f, 1.4f, 0f, 0.2f);
    }
}
