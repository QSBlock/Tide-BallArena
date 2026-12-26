using UnityEngine;

/// <summary>
/// 球体的"滚动感"：按位移反算旋转，让球看起来是滚过去的，而不是整体平移。
///
/// 为什么需要：单机模式下球是真的刚体，物理引擎自己会把它滚起来。
/// PvP 下刚体被设成 kinematic、位置由服务器快照逐帧写 transform，
/// 物理不参与 → 球只剩平移，手感一下子"塑料"了（bug ⑯ 第一条）。
///
/// 所以这里补一个纯表现层的滚动：
///   位移 d（忽略 y）→ 转轴 = up × d，角度 = |d| / 半径。
///   不做无滑动校正、不看速度大小，纯按走过的弧长转 —— 停就停、滑就转。
///
/// 只在 kinematic（即位置被别人写）时生效；物理驱动的球一律放过，
/// 否则会和 PhysX 的角速度打架，滚起来会打滑/抽搐。
/// </summary>
[DisallowMultipleComponent]
public class BallRoll : MonoBehaviour
{
    [Tooltip("球半径（米）。球是 1 单位直径的球体，所以 0.5")]
    public float radius = 0.5f;

    [Tooltip("单帧位移上限（米）。超过这个值当成瞬移（重生/纠正），不转，只重置参考点")]
    public float teleportThreshold = 3f;

    Rigidbody rb;
    Vector3 prevPos;
    bool hasPrev;

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        prevPos = transform.position;
        hasPrev = true;
    }

    void LateUpdate()
    {
        Vector3 p = transform.position;

        // 物理自己会滚的（单机）不动它
        if (rb != null && !rb.isKinematic)
        {
            prevPos = p;
            return;
        }

        if (!hasPrev)
        {
            hasPrev = true;
            prevPos = p;
            return;
        }

        Vector3 d = p - prevPos;
        prevPos = p;
        d.y = 0f;

        float dist = d.magnitude;
        if (dist < 1e-5f) return;

        // 快照跳变 / 重生：不要拧着球飞一圈
        if (dist > teleportThreshold) return;

        Vector3 axis = Vector3.Cross(Vector3.up, d / dist);
        float deg = dist / Mathf.Max(0.05f, radius) * Mathf.Rad2Deg;
        transform.Rotate(axis, deg, Space.World);
    }
}
