using System;
using UnityEngine;

/// <summary>
/// 血量组件，同时管理球的外观。
///
/// 外观有两种模式：
///   - tintByHealth = true：颜色表示血量（满血红 → 空血白）。旧的默认行为。
///   - tintByHealth = false：用 skinColor 作为球自己的皮肤色，血量只靠 BallFeedback 的裂纹表现。
/// 现在默认走第二种，这样每个球可以有独立 skin。
/// </summary>
public class Health : MonoBehaviour
{
    [Header("血量")]
    public float maxHealth = 60f;
    [Tooltip("勾选表示这是玩家")]
    public bool isPlayer = false;

    [Header("外观 skin")]
    [Tooltip("球的底色。tintByHealth 关闭时用它给球上色")]
    public Color skinColor = new Color(0.92f, 0.92f, 0.96f, 1f);
    [Tooltip("用 skinColor 覆盖材质底色")]
    public bool useSkinColor = true;

    [Header("颜色血量显示（默认关闭）")]
    [Tooltip("开启后颜色会覆盖 skinColor 用来表示血量")]
    public bool tintByHealth = false;
    [Tooltip("满血颜色")]
    public Color fullHealthColor = new Color(1f, 0.15f, 0.15f);
    [Tooltip("空血颜色")]
    public Color emptyHealthColor = Color.white;
    [Tooltip("死亡后延迟销毁（秒）")]
    public float destroyDelay = 0.5f;

    [Header("肉鸽：受伤 / 击杀来源")]
    [Tooltip("受到伤害的倍率（减伤强化会改它）。1 = 不减免")]
    public float damageTakenMul = 1f;

    [Tooltip("地形杀判定窗口（秒）：坠亡前这段时间内挨过打，击杀就算给打你的人")]
    public float killCreditWindow = 1.5f;

    public float currentHealth { get; private set; }

    /// <summary>最后一次对自己造成伤害的物体（击杀者）。经验夺取 40% 靠它</summary>
    public GameObject lastAttacker { get; private set; }

    /// <summary>上一次挨打的时间（Time.time），地形杀窗口判定用</summary>
    public float lastAttackerTime { get; private set; }

    /// <summary>最后一次伤害是不是环境伤害（掉虚空）。给经验结算打日志 / 区分离线被杀用</summary>
    public bool lastDamageWasEnvironmental { get; private set; }

    public event Action<float> OnHealthChanged;
    public event Action OnDeath;

    private Renderer rend;
    private Material mat;

    void Awake()
    {
        currentHealth = maxHealth;

        // 先取自身的渲染器：BallFeedback 会在子物体下挂一个特效外壳，
        // 用 GetComponentInChildren 有被外壳抢走的风险
        rend = GetComponent<Renderer>();
        if (rend == null) rend = GetComponentInChildren<Renderer>();
        if (rend != null) mat = rend.material; // 实例化材质以便单独改色

        ApplyLook();
    }

    /// <summary>
    /// 扣血。source = 造成伤害的物体（球的 GameObject）；不传就只算环境伤害（如掉虚空），
    /// 不会把击杀算给任何人，也就没有 40% 经验夺取。
    /// </summary>
    public void TakeDamage(float amount, GameObject source = null)
    {
        if (currentHealth <= 0f) return;

        lastDamageWasEnvironmental = source == null;

        // 击杀归属：
        //   球打人 → 记录攻击者与时间；
        //   环境伤害（掉虚空）→ 只有「坠亡前 killCreditWindow 秒内挨过打」才保留攻击者，
        //   这是需求里的「地形杀」判定；超时就算自己摔死，40% 经验无人继承。
        if (source != null && source != gameObject)
        {
            lastAttacker = source;
            lastAttackerTime = Time.time;
        }
        else if (lastAttacker != null && Time.time - lastAttackerTime > killCreditWindow)
        {
            lastAttacker = null;
        }

        amount *= Mathf.Max(0f, damageTakenMul);
        currentHealth = Mathf.Max(0f, currentHealth - amount);
        ApplyLook();
        OnHealthChanged?.Invoke(currentHealth);

        if (currentHealth <= 0f)
        {
            OnDeath?.Invoke();
            if (!isPlayer)
                Destroy(gameObject, destroyDelay);
        }
    }

    /// <summary>
    /// 改最大血量（强化用）。addToCurrent = true 时把新增的上限也补成当前血量，
    /// 这样加血不会变成"上限涨了但血还在原来位置"。
    /// </summary>
    public void SetMaxHealth(float value, bool addToCurrent)
    {
        float old = maxHealth;
        maxHealth = Mathf.Max(1f, value);

        if (addToCurrent && currentHealth > 0f)
            currentHealth = Mathf.Clamp(currentHealth + (maxHealth - old), 1f, maxHealth);
        else
            currentHealth = Mathf.Min(currentHealth, maxHealth);

        ApplyLook();
        OnHealthChanged?.Invoke(currentHealth);
    }

    void ApplyLook()
    {
        if (mat == null) return;

        if (tintByHealth)
        {
            float ratio = maxHealth > 0.0001f ? Mathf.Clamp01(currentHealth / maxHealth) : 0f;
            mat.color = Color.Lerp(emptyHealthColor, fullHealthColor, ratio);
        }
        else if (useSkinColor)
        {
            mat.color = skinColor;
        }
    }

    /// <summary>
    /// 网络模式：血量由服务器快照驱动（本地不判定死亡，死亡走服务器的 DIE 事件）。
    ///
    /// 注意：快照 20 Hz，如果每次都触发 OnHealthChanged，BallFeedback 会每帧闪白、
    /// DamageVignette 会一直泛红圈（实测就是「小球一直闪 + 屏幕一圈红」）。
    /// 所以只有数值真的变了才发事件。
    /// </summary>
    public void SetHealthFromServer(float value, float max)
    {
        float newMax = Mathf.Max(1f, max);
        float newHealth = Mathf.Clamp(value, 0f, newMax);

        bool changed = !Mathf.Approximately(maxHealth, newMax) || !Mathf.Approximately(currentHealth, newHealth);

        maxHealth = newMax;
        currentHealth = newHealth;

        if (!changed) return;

        ApplyLook();
        OnHealthChanged?.Invoke(currentHealth);
    }

    /// <summary>运行时换皮肤（给个性化外观留的接口）</summary>
    public void SetSkin(Color color)
    {
        useSkinColor = true;
        tintByHealth = false;
        skinColor = color;
        ApplyLook();
    }
}
