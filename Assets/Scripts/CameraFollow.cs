using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 相机跟随：平滑跟随目标，保持配置的视角。
/// 玩家阵亡后可以进入观战模式，在场上还活着的球之间切换。
/// </summary>
[DefaultExecutionOrder(-50)] // 名牌、选卡流光等屏幕投影之前更新镜头
public class CameraFollow : MonoBehaviour
{
    public Transform target;
    public Vector3 offset = new Vector3(0f, 12f, -10f);
    public float smoothSpeed = 5f;

    [Tooltip("观战时排除的对象，一般填玩家自己（阵亡后不该再被跟）")]
    public Transform spectateExclude;

    public bool IsSpectating { get; private set; }

    readonly List<Transform> alive = new List<Transform>();
    int cursor = -1;

    // 只平滑跟随中心，震屏是本帧的显示偏移，不参与下一帧的跟随计算。
    Vector3 focus;
    bool initialized;

    void LateUpdate()
    {
        if (IsSpectating && !IsTargetUsable(target))
            NextSpectateTarget();

        CameraShake.SetListener(target);
        if (!target) { initialized = false; return; }

        // 固定俯角与朝向，避免 LookAt 原始球位置导致镜头摆动和 WASD 方向漂移。
        // 按实际帧间隔计算权重，默认半衰期约 38 ms。
        // 联机对局在 ESC 菜单打开时仍持续收包，镜头与网络球使用同一时钟。
        float dt = NetMatch.Instance && NetMatch.Instance.Running ? Time.unscaledDeltaTime : Time.deltaTime;
        float weight = 1f - Mathf.Exp(-3.6f * smoothSpeed * dt);
        focus = initialized ? Vector3.Lerp(focus, target.position, weight) : target.position;
        initialized = true;
        ApplyPose(CameraShake.Offset);
    }

    void ApplyPose(Vector3 shake)
    {
        transform.position = focus + offset + shake;
        if (offset.sqrMagnitude > .0001f)
            transform.rotation = Quaternion.LookRotation(-offset, Vector3.up);
    }

    /// <summary>
    /// 换跟随目标。snap = true 时立刻把相机放到位（观战切换用）——
    /// 否则相机要横穿整张图飞过去，中间那段什么都看不清。
    /// </summary>
    public void Follow(Transform next, bool snap)
    {
        target = next;
        if (!snap || next == null) return;
        focus = next.position;
        initialized = true;
        CameraShake.Reset();
        CameraShake.SetListener(next);
        ApplyPose(Vector3.zero);
    }

    public void StartSpectate(Transform exclude = null)
    {
        if (exclude != null) spectateExclude = exclude;
        IsSpectating = true;
        cursor = -1;
        NextSpectateTarget();
    }

    public void StopSpectate(Transform back)
    {
        IsSpectating = false;
        if (back != null) target = back;
    }

    /// <summary>切到下一个还活着的球，返回是否切换成功（没人活着就是 false）</summary>
    public bool NextSpectateTarget()
    {
        RefreshAlive();
        if (alive.Count == 0) return false;

        cursor = (cursor + 1) % alive.Count;
        Follow(alive[cursor], true);
        return true;
    }

    public int AliveCount
    {
        get { RefreshAlive(); return alive.Count; }
    }

    bool IsTargetUsable(Transform t)
    {
        if (t == null) return false;
        var h = t.GetComponent<Health>();
        return h == null || h.currentHealth > 0f;
    }

    void RefreshAlive()
    {
        alive.Clear();

        var all = Object.FindObjectsByType<Health>(FindObjectsSortMode.None);
        foreach (var h in all)
        {
            if (h == null) continue;
            if (h.currentHealth <= 0f) continue;
            if (spectateExclude != null && h.transform == spectateExclude) continue;
            alive.Add(h.transform);
        }

        Vector3 from = transform.position;
        alive.Sort((a, b) =>
            Vector3.SqrMagnitude(a.position - from).CompareTo(Vector3.SqrMagnitude(b.position - from)));
    }
}
