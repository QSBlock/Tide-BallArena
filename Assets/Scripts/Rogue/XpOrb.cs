using UnityEngine;

/// <summary>
/// 经验点：地图上随机刷新的小光球。任何挂了 <see cref="XpPool"/> 的球碰到就吸收。
///
/// 不用物理：没有 Collider/Rigidbody，靠每帧算距离 —— 经验点最多几十个、
/// 球只有 5 个，一帧几百次距离比较比一套触发器便宜，也不会被击退推飞。
///
/// 三种行为：
///   1. 待机：轻微浮动、珠光和投影
///   2. 吸附：最近的球进入 magnetRange 后加速飞过去
///   3. 吸收：进入球的 pickupRadius 就吃掉、播特效音效、销毁
/// </summary>
public class XpOrb : MonoBehaviour
{
    public static readonly System.Collections.Generic.List<XpOrb> All =
        new System.Collections.Generic.List<XpOrb>();

    [Header("数值")]
    public float xpValue = 1f;
    [Tooltip("大经验点（金色）")]
    public bool isBig = false;

    [Header("行为")]
    [Tooltip("球进入这个半径就开始飞向它")]
    public float magnetRange = 5f;
    [Tooltip("多久没被吃掉就消失（秒）")]
    public float lifetime = 32f;
    [Tooltip("吸附加速度上限（米/秒）")]
    public float magnetSpeed = 26f;

    MeshRenderer surface;
    Transform visual;
    bool flying;
    float phase;
    float age;
    bool absorbed;

    void OnEnable()
    {
        if (!All.Contains(this)) All.Add(this);
    }

    void OnDisable()
    {
        All.Remove(this);
    }

    /// <summary>由 Spawner 调用：给经验值并建外观</summary>
    public void Init(float xp, bool big)
    {
        xpValue = Mathf.Max(0.1f, xp);
        isBig = big;

        if (big) magnetRange = 6.5f;
        phase = Random.Range(0f, Mathf.PI * 2f);
        BuildVisual();
    }

    void BuildVisual()
    {
        if (visual != null) return;

        var go = new GameObject("OrbVisual");
        go.transform.SetParent(transform, false);
        go.transform.localScale = Vector3.one * .001f;
        surface = ExperienceArt.Attach(go, isBig, phase);
        visual = go.transform;
    }

    void Update()
    {
        if (absorbed) return;

        float dt = Time.deltaTime;
        age += dt;

        if (age > lifetime)
        {
            Destroy(gameObject);
            return;
        }

        if (visual != null)
        {
            float u = Mathf.Clamp01(age / .3f) - 1f;
            float pop = 1f + u * u * (2.4f * u + 1.4f);
            float left = lifetime - age;
            float pulse = left < 4f ? 1f - .28f * Mathf.Abs(Mathf.Sin(Time.time * 9f)) : 1f;
            visual.localScale = Vector3.one * (ExperienceArt.Diameter(isBig) * pop * pulse * Mathf.Clamp01(left / .2f));
        }

        XpPool target = FindCollector();
        if (target == null)
        {
            SetFlight(false);
            return;
        }

        Vector3 tp = target.transform.position;
        float dist = Vector3.Distance(transform.position, tp);

        if (dist <= Mathf.Max(0.35f, target.pickupRadius))
        {
            Absorb(target);
            return;
        }

        // 进入吸附范围就加速飞过去（越近越快）。
        // 上限取 min(magnetRange, 吸取半径×3)：AI 的 pickupRadius 小，所以只有贴近才会捡，
        // 玩家捡「吸吸吸」之后吸取半径变大，吸附范围跟着变宽 —— 一条强化两处收益。
        float reach = Mathf.Min(magnetRange, Mathf.Max(0.6f, target.pickupRadius * 3f));
        SetFlight(dist <= reach);
        if (dist <= reach)
        {
            float k = 1f - Mathf.Clamp01(dist / reach);
            float speed = Mathf.Lerp(3.5f, magnetSpeed, k * k);
            transform.position = Vector3.MoveTowards(transform.position, tp, speed * dt);
        }
    }

    /// <summary>最近的可吸收球（活着的、带 XpPool 的）</summary>
    XpPool FindCollector()
    {
        XpPool best = null;
        float bestSqr = float.MaxValue;
        Vector3 me = transform.position;

        var all = XpPool.All;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (p == null || !p.IsAlive) continue;

            float sqr = (p.transform.position - me).sqrMagnitude;
            if (sqr < bestSqr)
            {
                bestSqr = sqr;
                best = p;
            }
        }
        return best;
    }

    void Absorb(XpPool pool)
    {
        if (absorbed) return;
        absorbed = true;

        pool.AddXp(xpValue);

        Sfx.PlayPickup(transform.position, isBig ? 1f : 0.55f);
        ExperienceArt.Collect(pool.transform.position + Vector3.up * .42f, isBig);
        Destroy(gameObject);
    }

    void SetFlight(bool active)
    {
        if (active == flying || !surface) return;
        flying = active;
        ExperienceArt.SetFlight(surface, phase, active);
    }
}
