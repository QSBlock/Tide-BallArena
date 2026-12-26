using UnityEngine;

/// <summary>
/// 相机震动：全局静态通道。冲击波、重击、崩塌都会往里塞能量，
/// CameraFollow 在 LateUpdate 里把 Offset 加到自己算出来的位置上。
/// 用 unscaledTime 推进，暂停/慢动作也能收干净。
///
/// ── 位置感知（重要）────────────────────────────────────────────
/// 对局里有十几个 AI 在满地图乱砸，如果每一发都往震屏里塞能量，
/// 镜头会从开局晃到结束，玩家完全没法操作。
/// 所以带位置的震动一律走 <see cref="ShakeAt"/>：以「镜头正在看的那颗球」
/// （= 玩家球；阵亡后是观战目标）为圆心量水平距离，
/// 近处满强度、越远越弱、出了 farDist 就完全不震。
/// <see cref="Shake"/> 保留给本来就该全局震的事件（自己阵亡、界面反馈）。
/// </summary>
public static class CameraShake
{
    static float amplitude;
    static float duration;
    static float timer;
    static float seedX, seedY, seedZ;
    static Vector3 offset;

    /// <summary>镜头跟随目标。由 CameraFollow 每帧上报，单机/联机/观战都自动对。</summary>
    static Transform listener;

    /// <summary>
    /// 调试开关：启动参数带 -shakeDebug 时，每次 ShakeAt 都打印距离和衰减系数。
    /// 震屏在截图里看不出来，排查「到底该不该震」只能靠日志。
    /// </summary>
    public static bool DebugLog;

    public static Vector3 Offset { get { return offset; } }
    public static bool Active { get { return timer > 0f; } }

    /// <summary>CameraFollow 上报当前跟随目标（null = 还没有目标）</summary>
    public static void SetListener(Transform t) { listener = t; }

    /// <summary>
    /// 叠加一次震动；amp 单位是米（0.1 ≈ 轻微，0.5 ≈ 重击）。
    /// 无位置版本：任何时候都震，只留给「与玩家直接相关」的事件。
    /// </summary>
    public static void Shake(float amp, float dur = 0.28f)
    {
        if (amp <= 0f || dur <= 0f) return;
        Push(amp, dur);
    }

    /// <summary>
    /// 带位置的震动：只有事件发生在镜头关注点附近才震。
    /// 距离按水平面（XZ）算 —— 落点比玩家高几米还是低几米，不该影响震感。
    /// </summary>
    /// <param name="worldPos">事件位置（下砸落点 / 撞击点 / 崩塌区块中心）</param>
    /// <param name="amp">贴近时的满强度（米）</param>
    /// <param name="dur">时长（秒）</param>
    /// <param name="nearDist">这个距离内不衰减</param>
    /// <param name="farDist">超出这个距离完全不震</param>
    public static void ShakeAt(Vector3 worldPos, float amp, float dur = 0.28f,
                               float nearDist = 5f, float farDist = 18f)
    {
        if (amp <= 0f || dur <= 0f) return;

        float k = Attenuation(worldPos, nearDist, farDist);

        if (DebugLog)
        {
            Vector3 f;
            TryGetFocus(out f);
            float d = Mathf.Sqrt((worldPos.x - f.x) * (worldPos.x - f.x) + (worldPos.z - f.z) * (worldPos.z - f.z));
            Debug.Log(string.Format("[Shake] 事件距玩家 {0:F1}m（近 {1:F0} / 远 {2:F0}）→ 衰减 {3:F2}，{4}",
                                    d, nearDist, farDist, k, k > 0.001f ? "震" : "不震"));
        }

        if (k <= 0.001f) return;                       // 太远：这一下跟玩家无关，镜头不该动
        Push(amp * k, dur);
    }

    /// <summary>位置 → 衰减系数 0~1。抽出来方便调试和复用。</summary>
    public static float Attenuation(Vector3 worldPos, float nearDist, float farDist)
    {
        Vector3 focus;
        if (!TryGetFocus(out focus)) return 1f;        // 拿不到关注点：退回旧行为，至少不静默丢反馈

        float dx = worldPos.x - focus.x;
        float dz = worldPos.z - focus.z;
        float d = Mathf.Sqrt(dx * dx + dz * dz);

        if (d <= nearDist) return 1f;
        if (d >= farDist) return 0f;

        // smoothstep：近处掉得快、远处拖得长，听感上像「余波传到」而不是「突然没了」
        float t = (d - nearDist) / Mathf.Max(0.01f, farDist - nearDist);
        return 1f - t * t * (3f - 2f * t);
    }

    /// <summary>
    /// 镜头关注点：优先用 CameraFollow 报的跟随目标；
    /// 还没人上报（开局第一帧、脱离对局的场景）就退回主相机位置，行为同旧版。
    /// </summary>
    static bool TryGetFocus(out Vector3 focus)
    {
        if (listener != null)
        {
            focus = listener.position;
            return true;
        }

        var cam = Camera.main;
        if (cam != null)
        {
            focus = cam.transform.position;
            return true;
        }

        focus = Vector3.zero;
        return false;
    }

    static void Push(float amp, float dur)
    {
        // 取较强的一次，而不是累加：连续受击不会把镜头晃吐
        amplitude = Mathf.Max(amplitude, amp);
        duration = Mathf.Max(duration, dur);
        timer = Mathf.Max(timer, dur);

        seedX = Random.value * 10f;
        seedY = Random.value * 10f;
        seedZ = Random.value * 10f;
    }

    internal static void Tick(float dt)
    {
        if (timer <= 0f)
        {
            offset = Vector3.zero;
            amplitude = 0f;
            return;
        }

        timer -= dt;
        float k = Mathf.Clamp01(timer / Mathf.Max(0.01f, duration));
        float fade = k * k;                       // 尾巴收得快
        float t = Time.unscaledTime;

        // 三个频率不同的正弦叠加，看起来像手抖而不是机械抖动
        float x = (Mathf.Sin(t * 47f + seedX) * 0.6f + Mathf.Sin(t * 91f + seedY) * 0.4f);
        float y = (Mathf.Sin(t * 53f + seedY) * 0.6f + Mathf.Sin(t * 103f + seedZ) * 0.4f);
        float z = (Mathf.Sin(t * 61f + seedZ) * 0.5f + Mathf.Sin(t * 83f + seedX) * 0.5f);

        offset = new Vector3(x, y, z) * (amplitude * fade);
    }

    public static void Reset()
    {
        amplitude = 0f;
        duration = 0f;
        timer = 0f;
        offset = Vector3.zero;
        listener = null;
    }
}
