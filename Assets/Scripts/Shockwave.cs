using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 下砸落地产生的冲击波：波前从落点向外扩散，扫到目标时才结算伤害，
/// 伤害随距圆心距离衰减。默认形状是圆，继承并覆盖 RadiusScaleAtAngle
/// 可以改成扇形、十字、螺旋等形状（判定与描边会一起跟着变）。
/// </summary>
public class Shockwave : MonoBehaviour
{
    [Header("扩散")]
    [Tooltip("最大半径（米）")]
    public float maxRadius = 8f;
    [Tooltip("波前扩散速度（米/秒），越大扩散越快")]
    public float expandSpeed = 22f;

    [Header("衰减")]
    [Tooltip("半径满处保留的伤害比例：0 = 边缘零伤害，1 = 不衰减")]
    [Range(0f, 1f)] public float edgeDamageMultiplier = 0.3f;
    [Tooltip("衰减曲线指数：越大中心区越厚（衰减慢），越小衰减越快")]
    public float falloffExponent = 1f;

    [Header("伤害")]
    public float baseDamage = 35f;
    public float knockbackForce = 12f;
    [Tooltip("垂直容差（米）：目标球心高于落点超过这个值就躲过冲击波。\n" +
             "1 = 起跳就能躲（球高约 1m），2m 高台上的球完全免疫")]
    public float heightTolerance = 1f;

    [Header("视觉")]
    public Color ringColor = new Color(1f, 0.12f, 0.12f, 1f);
    public float ringWidth = 0.15f;
    public int ringSegments = 72;
    [Tooltip("扩散到最大半径后的淡出时间（秒）")]
    public float fadeOutTime = 0.18f;

    private float currentRadius;
    private float fadeTimer = -1f;
    private LineRenderer ring;
    private Transform ignoreRoot;

    // 纯表现：跟着判定半径走的发光波前（判定仍在 ApplyHits 里，这里只是画）
    private MeshRenderer front;
    private Material frontMat;
    private MaterialPropertyBlock frontMpb;

    /// <summary>场上所有存活中的冲击波，供 AI 查询威胁</summary>
    public static readonly List<Shockwave> Active = new List<Shockwave>();

    public Vector3 Center => transform.position;
    public float CurrentRadius => currentRadius;
    public float MaxRadius => maxRadius;

    private readonly List<Health> targets = new List<Health>();
    private readonly List<float> targetDist = new List<float>();
    private readonly HashSet<Health> alreadyHit = new HashSet<Health>();

    /// <summary>
    /// 生成一个冲击波。center 为落点，ignoreRoot 为不受影响的对象（通常是施放者）。
    /// </summary>
    public static Shockwave Spawn(Vector3 center, Transform ignoreRoot, float baseDamage,
        float maxRadius, float expandSpeed, float edgeDamageMultiplier, float falloffExponent,
        float knockbackForce, float heightTolerance)
    {
        var go = new GameObject("Shockwave");
        go.transform.position = new Vector3(center.x, center.y + 0.05f, center.z);

        var sw = go.AddComponent<Shockwave>();
        sw.ignoreRoot = ignoreRoot;
        sw.baseDamage = baseDamage;
        sw.maxRadius = maxRadius;
        sw.expandSpeed = expandSpeed;
        sw.edgeDamageMultiplier = edgeDamageMultiplier;
        sw.falloffExponent = falloffExponent;
        sw.knockbackForce = knockbackForce;
        sw.heightTolerance = heightTolerance;
        sw.Init();
        return sw;
    }

    void Init()
    {
        CollectTargets();
        SetupRing();
        SetupFront();
        DrawRing(0f);
        UpdateFront();

        // 落地闷响：冲击波生成即落地那一刻，强度按基础伤害归一
        float strength = Mathf.InverseLerp(0f, 35f, baseDamage);
        Sfx.PlaySlam(transform.position, strength);

        // 视觉：贴地扩散环 + 裂纹 + 尘环 + 火花 + 点光 + 镜头震动（判定仍由本类负责）
        SlamFx.Play(transform.position, maxRadius, strength, ringColor, ignoreRoot);
        MusicDirector.Pulse(0.25f + 0.45f * strength);
    }

    void OnEnable() { Active.Add(this); }
    void OnDisable() { Active.Remove(this); }

    void CollectTargets()
    {
        Vector3 c = transform.position;
        Collider[] hits = Physics.OverlapSphere(c, maxRadius);
        foreach (Collider col in hits)
        {
            if (col == null) continue;
            if (ignoreRoot != null && (col.transform == ignoreRoot || col.transform.IsChildOf(ignoreRoot))) continue;

            Health h = col.GetComponentInParent<Health>();
            if (h == null) continue;   // 玩家也是目标：施放者由 ignoreRoot 排除
            if (alreadyHit.Contains(h)) continue;

            Vector3 d = h.transform.position - c;
            d.y = 0f;
            targets.Add(h);
            targetDist.Add(d.magnitude);
        }
    }

    void SetupRing()
    {
        ring = GetComponent<LineRenderer>();
        if (ring == null) ring = gameObject.AddComponent<LineRenderer>();

        ring.useWorldSpace = false;
        ring.loop = true;
        ring.positionCount = Mathf.Max(8, ringSegments);
        ring.startWidth = ringWidth;
        ring.endWidth = ringWidth;
        ring.numCapVertices = 0;

        // URP 优先；找不到再退回内置管线的 shader，避免描边变粉色
        Shader sh = Shader.Find("Universal Render Pipeline/Unlit");
        if (sh == null) sh = Shader.Find("Sprites/Default");
        if (sh == null) sh = Shader.Find("Unlit/Color");
        ring.material = new Material(sh);

        ring.startColor = ringColor;
        ring.endColor = ringColor;
        ring.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        ring.receiveShadows = false;
    }

    /// <summary>
    /// 发光波前：一圈贴着判定半径走的锐利亮环，让玩家一眼看出「波扫到哪了」。
    /// 只有圆形冲击波才画 —— 子类覆盖 RadiusScaleAtAngle 之后，圆形贴花和判定形状对不上。
    /// </summary>
    void SetupFront()
    {
        if (GetType() != typeof(Shockwave)) return;

        frontMat = new Material(VfxLibrary.Additive(VfxLibrary.ShockRing));
        frontMat.SetColor("_Color", ringColor);
        frontMat.SetFloat("_Intensity", 2.2f);
        front = VfxLibrary.CreateGroundDecal("ShockFront", transform.position, 0.5f, frontMat);
        frontMpb = new MaterialPropertyBlock();
    }

    void UpdateFront()
    {
        if (front == null) return;

        // 贴图里环心在半径的 0.90 处，所以边长要除回去，亮环才正好压在判定半径上
        float r = Mathf.Max(0.05f, currentRadius);
        float size = r * 2f / VfxLibrary.ShockRingCenter;
        front.transform.localScale = new Vector3(size, 1f, size);

        float a = fadeTimer < 0f ? 1f : Mathf.Clamp01(1f - fadeTimer / Mathf.Max(0.01f, fadeOutTime));
        float spread = Mathf.Clamp01(currentRadius / Mathf.Max(0.1f, maxRadius));
        float inten = 2.2f * a * Mathf.Lerp(1f, 0.55f, spread);     // 越扩越淡，能量守恒的感觉

        front.GetPropertyBlock(frontMpb);
        frontMpb.SetFloat("_Intensity", inten);
        front.SetPropertyBlock(frontMpb);
    }

    void Update()
    {
        float dt = Time.deltaTime;

        if (fadeTimer < 0f)
        {
            currentRadius += expandSpeed * dt;
            if (currentRadius >= maxRadius)
            {
                currentRadius = maxRadius;
                fadeTimer = 0f;
            }
            ApplyHits();
        }
        else
        {
            fadeTimer += dt;
            float a = Mathf.Clamp01(1f - fadeTimer / Mathf.Max(0.01f, fadeOutTime));
            Color c = ringColor;
            c.a *= a;
            ring.startColor = c;
            ring.endColor = c;
            if (fadeTimer >= fadeOutTime)
            {
                Destroy(gameObject);
                return;
            }
        }

        DrawRing(currentRadius);
        UpdateFront();
    }

    void ApplyHits()
    {
        Vector3 center = transform.position;

        for (int i = 0; i < targets.Count; i++)
        {
            Health h = targets[i];
            if (h == null) continue;                 // 波前到达前已被销毁
            if (alreadyHit.Contains(h)) continue;    // 每个目标只吃一次

            Vector3 d = h.transform.position - center;
            d.y = 0f;

            float ang = Mathf.Atan2(d.z, d.x) * Mathf.Rad2Deg;
            float allowed = currentRadius * RadiusScaleAtAngle(ang);
            if (targetDist[i] > allowed) continue;   // 波前还没扫到这里

            // 波已扫过：无论命中与否都记账，避免落地后再被补一刀
            alreadyHit.Add(h);

            // 垂直容差：跳得够高就从波顶上方过去了
            float dy = Mathf.Abs(h.transform.position.y - center.y);
            if (dy > heightTolerance) continue;

            float t = maxRadius > 0.0001f ? Mathf.Clamp01(targetDist[i] / maxRadius) : 0f;
            float mult = Mathf.Lerp(1f, edgeDamageMultiplier, Mathf.Pow(t, falloffExponent));
            float dmg = baseDamage * mult;

            // 把施放者当攻击者传下去：击杀经验夺取 40% 要靠它认人
            h.TakeDamage(dmg, ignoreRoot != null ? ignoreRoot.gameObject : gameObject);

            // 打断 AI 的追击
            EnemyAI ai = h.GetComponent<EnemyAI>();
            if (ai != null) ai.ApplyStun(0.35f);

            Rigidbody rb = h.GetComponentInParent<Rigidbody>();
            if (rb != null)
            {
                Vector3 dir = d.sqrMagnitude < 0.0001f ? Vector3.forward : d.normalized;
                dir.y = 0.4f;
                rb.AddForce(dir.normalized * knockbackForce, ForceMode.Impulse);
            }
        }
    }

    void DrawRing(float r)
    {
        if (ring == null) return;

        int seg = ring.positionCount;
        for (int i = 0; i < seg; i++)
        {
            float ang = (float)i / seg * 360f;
            float rad = ang * Mathf.Deg2Rad;
            float rr = r * RadiusScaleAtAngle(ang);
            ring.SetPosition(i, new Vector3(Mathf.Cos(rad) * rr, 0f, Mathf.Sin(rad) * rr));
        }
    }

    /// <summary>
    /// 该角度方向上的半径倍率，圆返回 1。
    /// 想做成扇形/十字/螺旋：继承本类覆盖此方法，判定与描边会同时生效。
    /// </summary>
    protected virtual float RadiusScaleAtAngle(float angleDeg) => 1f;

    void OnDestroy()
    {
        if (ring != null && ring.material != null) Destroy(ring.material);
        if (front != null) Destroy(front.gameObject);
        if (frontMat != null) Destroy(frontMat);
    }
}
