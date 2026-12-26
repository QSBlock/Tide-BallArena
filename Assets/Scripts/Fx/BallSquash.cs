using UnityEngine;

/// <summary>
/// 球的「挤压弹出」形变。
///
/// 为什么要单独一个组件：球的 <c>transform.localScale</c> 本来已经被两处抢着写 ——
///   · <c>NetMatch</c> 每帧按服务器半径写（`radius * 2`）
///   · <c>UpgradeState</c>（单机）按强化倍率写
/// 挤压动画如果直接写 localScale，会被它们覆盖，或者和半径变化互相打架
/// （半径变大时形变被重置，形变时半径变化被吃掉）。
///
/// 所以这里做分层：
///   · 别的系统只写 <see cref="baseDiameter"/>（"这个球有多大"）
///   · 本组件在 <c>LateUpdate</c> 里写最终 localScale = baseDiameter × 形变系数
///     （LateUpdate 晚于所有 Update，保证不被覆盖）
///
/// **默认 enabled = false**：单机模式下本组件不接管，完全不影响原有行为；
/// 只有 PvP（`NetMatch.BuildViews`）会把它打开。
/// </summary>
public class BallSquash : MonoBehaviour
{
    /// <summary>球的基准直径（米）。由 NetMatch / 升级系统写。</summary>
    public float baseDiameter = 1f;

    [Tooltip("回弹刚度：越大弹回越快")]
    public float stiffness = 340f;

    [Tooltip("阻尼：越大越不弹，0.6×临界阻尼附近手感最好")]
    public float damping = 17f;

    /// <summary>Y 方向形变系数：1 = 原状，&lt;1 = 压扁，&gt;1 = 拉长</summary>
    float sy = 1f;
    float syVel;

    /// <summary>压扁一下（落地、受击、下砸蓄力）。amount 是形变幅度，0.1~0.3 比较自然。</summary>
    public void Punch(float amount)
    {
        sy = Mathf.Clamp(sy - Mathf.Abs(amount), 0.42f, 1.9f);
    }

    /// <summary>拉长一下（起跳、冲刺）</summary>
    public void Stretch(float amount)
    {
        sy = Mathf.Clamp(sy + Mathf.Abs(amount), 0.42f, 1.9f);
    }

    void LateUpdate()
    {
        float dt = Time.unscaledDeltaTime;
        if (dt <= 0f) return;

        // 弹簧回 1（临界阻尼略偏欠阻尼，回弹一次就停）
        float accel = (1f - sy) * stiffness - syVel * damping;
        syVel += accel * dt;
        sy += syVel * dt;

        if (sy < 0.35f) { sy = 0.35f; syVel = 0f; }
        else if (sy > 2.2f) { sy = 2.2f; syVel = 0f; }

        // 体积守恒：Y 压扁多少，XZ 就撑开多少
        float sxz = 1f / Mathf.Sqrt(Mathf.Max(0.05f, sy));
        float d = Mathf.Max(0.02f, baseDiameter);
        transform.localScale = new Vector3(d * sxz, d * sy, d * sxz);
    }
}
