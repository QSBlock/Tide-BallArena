using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// 球体视觉反馈：血量 → 暗色裂纹；受击 → 瞬时描边 + 球体自发光 + 外壳弹一下。
///
/// 实现方式：在球下面挂一个略大的"外壳"球（默认 1.06 倍），用 BallArena/BallEffect
/// 画两样东西——暗色裂纹（alpha 混合）和菲涅尔描边（加法）。参数归零时完全不可见，
/// 所以不跟球本身的外观（颜色/将来换的皮肤）冲突。
///
/// 注意（踩过的坑）：裂纹曾经是"橙色加法叠加"，叠在红色敌人球上对比度接近 0，
/// 看起来像只对白球（玩家）生效。现在裂纹统一走暗色 alpha 混合，且描边颜色按球的底色
/// 自动选对比色，红色/白色/深色球都能看见。
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Health))]
public class BallFeedback : MonoBehaviour
{
    [Header("命中描边（瞬时）")]
    [Tooltip("描边颜色；勾选 autoContrastColor 时自动按球底色覆盖")]
    public Color flashColor = Color.white;
    [Tooltip("描边最亮强度，加法叠加，2 以上开始过曝")]
    [Range(0f, 6f)] public float flashIntensity = 3f;
    [Tooltip("一次闪光持续多久（秒）")]
    public float flashDuration = 0.22f;
    [Tooltip("越大描边越贴边越细")]
    [Range(0.5f, 8f)] public float rimPower = 2.2f;
    [Tooltip("受击时球体自身发光（URP Lit 材质的 _EmissionColor），远距离也能看见")]
    [Range(0f, 8f)] public float emissionIntensity = 2.2f;

    [Header("受击顿感")]
    [Tooltip("受击瞬间外壳弹大的幅度，0 = 关闭；纯视觉，不影响物理")]
    [Range(0f, 0.4f)] public float punchScale = 0.12f;

    [Header("血量裂纹")]
    [Tooltip("裂纹遮罩贴图（取 R 通道），留空则没有裂纹")]
    public Texture crackTexture;
    [Tooltip("浅色球用的暗色裂纹；勾选 autoContrastColor 时自动判断深球换亮色")]
    public Color crackColor = new Color(0.02f, 0.015f, 0.015f, 1f);
    [Tooltip("深色球用的亮色裂纹")]
    public Color crackColorOnDarkBall = new Color(1f, 0.9f, 0.7f, 1f);
    [Tooltip("满血时的裂纹强度，0 = 满血完全看不出裂纹")]
    public float crackAmountAtFullHealth = 0f;
    [Tooltip("血量归零时的裂纹强度")]
    public float crackAmountAtZeroHealth = 2f;
    [Tooltip("曲线指数：1 = 线性，>1 = 前期几乎没裂纹、残血时暴涨，<1 = 一受伤就明显")]
    public float crackCurvePower = 0.9f;
    [Tooltip("按球底色自动选对比色（暗球配亮裂纹、浅球配暗裂纹；描边同理）")]
    public bool autoContrastColor = true;

    [Header("外壳")]
    [Tooltip("外壳相对球体的缩放，1.06 大约够避免 z-fighting")]
    public float shellScale = 1.06f;
    public string shaderName = "BallArena/BallEffect";

    [Header("诊断")]
    [Tooltip("把每个球的挂载情况写进 Logs/ball_wiring.txt，排查用，稳定后可关")]
    public bool debugWiring = true;

    Health health;
    MeshRenderer shellRenderer;
    Material shellMat;
    Renderer baseRenderer;
    Material baseMat;
    bool baseHasEmission;
    float flashTimer;
    bool fallbackShader;

    void Awake()
    {
        health = GetComponent<Health>();
        BuildShell();
    }

    void Start()
    {
        CaptureBaseLook();

        // 兼容：如果 crackTexture 是在 AddComponent（Awake 里的 BuildShell）之后才赋值的，
        // 这里补一次绑定，保证 Start 之后外壳材质上一定有 _CrackTex。
        if (crackTexture != null) ApplyCrackTexture();

        if (health != null)
        {
            health.OnHealthChanged += OnHealthChanged;
            health.OnDeath += OnDeath;
        }

        WriteWiringDiagnostic();
    }

    void OnDestroy()
    {
        if (health != null)
        {
            health.OnHealthChanged -= OnHealthChanged;
            health.OnDeath -= OnDeath;
        }
        if (shellMat != null) Destroy(shellMat);
        SetEmission(Color.black);
    }

    void BuildShell()
    {
        Shader sh = Shader.Find(shaderName);
        if (sh == null)
        {
            // 只有资源被删了才走到这里；退回内置 Additive，避免整颗球变粉
            Debug.LogWarning("[BallFeedback] 找不到 shader " + shaderName + "，退回内置 Additive。");
            sh = Shader.Find("Legacy Shaders/Particles/Additive");
            if (sh == null) sh = Shader.Find("Sprites/Default");
            fallbackShader = true;
        }
        if (sh == null) return;

        GameObject shell = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        shell.name = "EffectShell";

        // 立刻让碰撞体失效：否则会被 Physics.OverlapSphere 扫到、和球重复计伤。
        // 禁用后已经不会参与物理查询，销毁用延迟的 Destroy 即可
        //（DestroyImmediate 在物理回调里是禁止的，虽然这里是 Awake，也没必要冒这个险）
        Collider col = shell.GetComponent<Collider>();
        if (col != null)
        {
            col.enabled = false;
            Destroy(col);
        }

        shell.transform.SetParent(transform, false);
        shell.transform.localPosition = Vector3.zero;
        shell.transform.localRotation = Quaternion.identity;
        shell.transform.localScale = Vector3.one * shellScale;

        shellRenderer = shell.GetComponent<MeshRenderer>();
        shellRenderer.shadowCastingMode = ShadowCastingMode.Off;
        shellRenderer.receiveShadows = false;

        shellMat = new Material(sh);
        shellMat.name = sh.name + " (BallEffect)";

        ApplyCrackTexture();
        shellRenderer.sharedMaterial = shellMat;
    }

    /// <summary>外部设置裂纹贴图（AddComponent 触发 Awake 之后再赋值时用这个，立刻补绑到外壳材质）</summary>
    public void SetCrackTexture(Texture tex)
    {
        crackTexture = tex;
        ApplyCrackTexture();
    }

    /// <summary>把当前 crackTexture 写进外壳材质（shellMat 还没建好时静默跳过）</summary>
    void ApplyCrackTexture()
    {
        if (shellMat == null || crackTexture == null) return;
        if (shellMat.HasProperty("_CrackTex")) shellMat.SetTexture("_CrackTex", crackTexture);
        else if (shellMat.HasProperty("_MainTex")) shellMat.SetTexture("_MainTex", crackTexture);
    }

    void CaptureBaseLook()
    {
        baseRenderer = GetComponent<Renderer>();                       // 只取自身，别被外壳抢走
        if (baseRenderer == null) baseRenderer = GetComponentInChildren<Renderer>();
        if (baseRenderer != null) baseMat = baseRenderer.material;
        baseHasEmission = baseMat != null && baseMat.HasProperty("_EmissionColor");

        if (autoContrastColor && baseMat != null)
        {
            Color c = baseMat.color;

            // 描边取球的"对侧色"：色相转 180°。白/灰球没有色相，直接配橙色。
            // 白描边叠在白球上会被吃掉，红描边叠在红球上也一样——所以必须按底色算。
            float h, s, v;
            Color.RGBToHSV(c, out h, out s, out v);
            flashColor = s < 0.15f ? new Color(1f, 0.55f, 0.15f)
                                   : Color.HSVToRGB((h + 0.5f) % 1f, 0.55f, 1f);

            // 暗球配亮裂纹、浅球配暗裂纹
            float lum = 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;
            bool darkBall = lum < 0.45f;
            crackColor = darkBall ? crackColorOnDarkBall : crackColor;
        }
    }

    void OnHealthChanged(float current)
    {
        flashTimer = flashDuration;
    }

    void OnDeath()
    {
        flashTimer = Mathf.Max(flashTimer, flashDuration * 2f);
    }

    void Update()
    {
        if (health == null) return;

        float ratio = health.maxHealth > 0.0001f
            ? Mathf.Clamp01(health.currentHealth / health.maxHealth)
            : 0f;
        float severity = Mathf.Pow(1f - ratio, Mathf.Max(0.01f, crackCurvePower));
        float crackAmount = Mathf.Lerp(crackAmountAtFullHealth, crackAmountAtZeroHealth, severity);

        float k = 0f;
        if (flashTimer > 0f)
        {
            flashTimer -= Time.deltaTime;
            k = Mathf.Clamp01(flashTimer / Mathf.Max(0.01f, flashDuration));
            k *= k; // 二次衰减：前段亮、收得快
        }

        ApplyShell(crackAmount, k);
        SetEmission(flashColor * (emissionIntensity * k));
        PunchShell(k);
    }

    void ApplyShell(float crackAmount, float flashK)
    {
        if (shellMat == null) return;

        if (fallbackShader)
        {
            // 退回分支没有裂纹/描边属性，只能整颗外壳染色近似表现
            Color c = crackColor * crackAmount + flashColor * (flashK * 2f);
            c.a = 1f;
            shellMat.color = c;
            return;
        }

        shellMat.SetColor("_CrackColor", crackColor);
        shellMat.SetFloat("_CrackAmount", crackAmount);
        shellMat.SetColor("_RimColor", flashColor);
        shellMat.SetFloat("_RimIntensity", flashIntensity * flashK);
        shellMat.SetFloat("_RimPower", rimPower);
    }

    void PunchShell(float k)
    {
        if (shellRenderer == null || punchScale <= 0f) return;
        float s = shellScale * (1f + punchScale * k);
        shellRenderer.transform.localScale = Vector3.one * s;
    }

    void SetEmission(Color c)
    {
        if (!baseHasEmission || baseMat == null) return;
        baseMat.EnableKeyword("_EMISSION");
        baseMat.SetColor("_EmissionColor", c);
    }

    /// <summary>外部想主动闪一下（比如被格挡、完美闪避）时调这个</summary>
    public void Flash(float intensity = -1f, float duration = -1f)
    {
        if (intensity > 0f) flashIntensity = intensity;
        flashTimer = duration > 0f ? duration : flashDuration;
    }

    void WriteWiringDiagnostic()
    {
        if (!debugWiring) return;
        try
        {
            string dir = Path.Combine(Application.dataPath, "..", "Logs");
            Directory.CreateDirectory(dir);
            bool crackBound = shellMat != null && shellMat.GetTexture("_CrackTex") != null;
            string line = string.Format(
                "{0:HH:mm:ss} {1,-10} shell={2} shellShader={3,-28} baseShader={4,-40} rim=({5:F2},{6:F2},{7:F2}) crack=({8:F2},{9:F2},{10:F2}) tex={11} _CrackTex={12}\n",
                System.DateTime.Now, gameObject.name,
                shellMat != null, shellMat != null ? shellMat.shader.name : "NULL",
                baseMat != null ? baseMat.shader.name : "NULL",
                flashColor.r, flashColor.g, flashColor.b,
                crackColor.r, crackColor.g, crackColor.b,
                crackTexture != null ? crackTexture.name : "NONE", crackBound);
            File.AppendAllText(Path.Combine(dir, "ball_wiring.txt"), line);
            Debug.Log(string.Format("[BallFeedback] {0} tex={1} shellMat._CrackTex={2}",
                gameObject.name, crackTexture != null ? crackTexture.name : "NONE", crackBound));
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[BallFeedback] 写诊断文件失败：" + e.Message);
        }
    }
}
