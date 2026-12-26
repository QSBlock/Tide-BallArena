using UnityEngine;

/// <summary>
/// 球的"存在感"三件套（纯表现，不参与任何判定）：
///   1. 拖尾（TrailRenderer）——速度越快越明显，颜色取皮肤色
///   2. 地面光晕盘——贴在球正下方的地面上，随高度变淡，替代接触阴影
///   3. 抬离地面时光晕拉大，落地时收紧，给滞空/下砸一点空间参照
///
/// 不碰材质自发光：BallFeedback 每帧都在写 _EmissionColor（受击闪白），
/// 两个组件抢同一个属性只会互相打架，所以速度感完全交给拖尾和光晕表达。
/// </summary>
[DisallowMultipleComponent]
public class BallLook : MonoBehaviour
{
    [Header("颜色")]
    [Tooltip("留空则用 Health.skinColor")]
    public Color tint = Color.white;
    public bool autoTintFromHealth = true;

    [Header("拖尾")]
    public float trailTime = 0.32f;
    public float trailWidth = 0.62f;
    [Tooltip("低于这个速度不拖尾，避免静止时球脚下一团光")]
    public float trailMinSpeed = 2.4f;
    public float trailIntensity = 1.8f;

    [Header("地面光晕")]
    public float haloSize = 3.2f;
    public float haloIntensity = 1.1f;
    public float haloSpin = 24f;
    [Tooltip("球离地超过这个高度光晕完全消失")]
    public float haloFadeHeight = 9f;

    Rigidbody rb;
    Health health;
    TrailRenderer trail;
    Transform halo;
    Material haloMat;
    Transform marker;
    Material markerMat;
    float haloPhase;
    float speedSmoothed;
    Vector3 prevPos;
    bool hasPrev;
    static bool loggedTrailShader;

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        health = GetComponent<Health>();
        BuildTrail();
        BuildHalo();
        BuildMarker();
    }

    void Start()
    {
        if (autoTintFromHealth && health != null) tint = health.skinColor;
        ApplyTint();

        prevPos = transform.position;
        hasPrev = true;

        // 打包后拖尾消失的排查点：材质到底用了哪个 shader（建包里 Shader.Find 可能拿不到）
        if (!loggedTrailShader && trail != null)
        {
            loggedTrailShader = true;
            Debug.Log("[BallLook] 拖尾材质 shader=" + (trail.sharedMaterial != null && trail.sharedMaterial.shader != null
                ? trail.sharedMaterial.shader.name : "NULL")
                + " glowTex=" + (VfxLibrary.Glow != null ? VfxLibrary.Glow.name : "NULL"));
        }
    }

    /// <summary>
    /// 球的速度。物理驱动的球直接读刚体；
    /// PvP 里球是 kinematic、被快照逐帧写 transform，刚体速度恒为 0
    /// ——这正是打包后拖尾完全不出现的原因，所以这里改用位移反算。
    /// </summary>
    float MeasureSpeed()
    {
        if (rb != null && !rb.isKinematic) return rb.linearVelocity.magnitude;

        Vector3 p = transform.position;
        if (!hasPrev) { hasPrev = true; prevPos = p; return 0f; }

        float dt = Mathf.Max(1e-4f, Time.deltaTime);
        float d = (p - prevPos).magnitude;
        prevPos = p;
        return d / dt;
    }

    void OnDisable()
    {
        if(halo)halo.gameObject.SetActive(false);
        if(marker)marker.gameObject.SetActive(false);
    }
    void OnEnable()
    {
        if(halo)halo.gameObject.SetActive(true);
        if(marker)marker.gameObject.SetActive(true);
    }
    void OnDestroy()
    {
        if (halo != null) Destroy(halo.gameObject);
        if (haloMat != null) Destroy(haloMat);
        if (marker != null) Destroy(marker.gameObject);
        if (markerMat != null) Destroy(markerMat);
        if (trail != null && trail.material != null) Destroy(trail.material);
    }

    /// <summary>
    /// 玩家自己的球脚下一圈常驻光环：混战里一眼找得到自己。
    /// 只给 isPlayer 的球建（AI 球不需要，多 7 个面片也只是噪声）。
    /// </summary>
    void BuildMarker()
    {
        if (health == null || !health.isPlayer) return;
        if (VfxLibrary.Ring == null) return;

        markerMat = new Material(VfxLibrary.Additive(VfxLibrary.Ring));
        markerMat.SetFloat("_Intensity", 1.6f);
        markerMat.SetColor("_Color", Color.white);

        var mr = VfxLibrary.CreateGroundDecal("BallMarker", transform.position, 1.8f, markerMat);
        marker = mr.transform;
        marker.SetParent(null, true);
    }

    void BuildTrail()
    {
        var go = new GameObject("BallTrail");
        go.transform.SetParent(transform, false);
        go.transform.localPosition = Vector3.zero;

        trail = go.AddComponent<TrailRenderer>();
        trail.time = trailTime;
        trail.minVertexDistance = 0.12f;
        trail.numCapVertices = 2;
        trail.numCornerVertices = 2;
        trail.widthMultiplier = trailWidth;
        trail.widthCurve = new AnimationCurve(
            new Keyframe(0f, 1f), new Keyframe(1f, 0.08f));
        trail.textureMode = LineTextureMode.Stretch;
        trail.alignment = LineAlignment.View;
        trail.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        trail.receiveShadows = false;

        var mat = new Material(VfxLibrary.Additive(VfxLibrary.Glow));
        mat.SetFloat("_Intensity", trailIntensity);
        mat.SetColor("_Color", Color.white);
        trail.material = mat;
        trail.emitting = false;
    }

    void BuildHalo()
    {
        var mat = new Material(VfxLibrary.Additive(VfxLibrary.Glow));
        mat.SetFloat("_Intensity", haloIntensity);
        haloMat = mat;

        var mr = VfxLibrary.CreateGroundDecal("BallHalo", transform.position, haloSize, mat);
        halo = mr.transform;
        halo.SetParent(null, true);
    }

    void ApplyTint()
    {
        if (trail != null)
        {
            var g = new Gradient();
            g.SetKeys(
                new[]
                {
                    new GradientColorKey(tint, 0f),
                    new GradientColorKey(Color.Lerp(tint, Color.white, 0.6f), 0.35f),
                    new GradientColorKey(Color.white, 1f)
                },
                new[]
                {
                    new GradientAlphaKey(0.85f, 0f),
                    new GradientAlphaKey(0.35f, 0.55f),
                    new GradientAlphaKey(0f, 1f)
                });
            trail.colorGradient = g;
        }
        if (haloMat != null) haloMat.SetColor("_Color", tint);
    }

    void Update()
    {
        if (halo == null) return;

        Vector3 pos = transform.position;
        // 跳过自己的碰撞体：否则射线下打先撞到球顶，光晕会飘在半空
        bool onGround = SlamFx.TryGroundPoint(pos, out Vector3 ground, transform);
        float height = onGround ? Mathf.Max(0f, pos.y - ground.y) : 99f;

        float speed = MeasureSpeed();
        speedSmoothed = Mathf.Lerp(speedSmoothed, speed, 1f - Mathf.Exp(-8f * Time.deltaTime));

        // 拖尾：速度够了才开
        if (trail != null)
        {
            trail.emitting = speedSmoothed > trailMinSpeed;
            trail.widthMultiplier = trailWidth * Mathf.Clamp01(speedSmoothed / 10f) + 0.1f;
        }

        // 光晕：贴地、按高度淡出、随速度轻微呼吸
        halo.position = ground + Vector3.up * 0.03f;
        float heightK = Mathf.Clamp01(1f - height / Mathf.Max(0.1f, haloFadeHeight));
        haloPhase += Time.deltaTime * (haloSpin + speedSmoothed * 4f);
        halo.rotation = Quaternion.Euler(0f, haloPhase, 0f);

        float pulse = 1f + 0.08f * Mathf.Sin(Time.time * 3.1f + haloPhase * 0.05f);
        float size = haloSize * (0.72f + 0.30f * heightK) * pulse;
        halo.localScale = new Vector3(size, 1f, size);

        if (haloMat != null)
        {
            float inten = haloIntensity * heightK * (0.55f + 0.45f * Mathf.Clamp01(speedSmoothed / 9f));
            haloMat.SetFloat("_Intensity", inten);
        }

        // 自己的光环：贴地、缓慢反向旋转、离地越高越淡（球飞起来时不该还留个圈在地上）
        if (marker != null)
        {
            marker.position = ground + Vector3.up * 0.04f;
            marker.rotation = Quaternion.Euler(0f, -haloPhase * 0.6f, 0f);
            float ms = 1.9f + 0.12f * Mathf.Sin(Time.time * 4.2f);
            marker.localScale = new Vector3(ms, 1f, ms);
            if (markerMat != null) markerMat.SetFloat("_Intensity", 1.6f * Mathf.Clamp01(0.35f + 0.65f * heightK));
        }
    }
}
