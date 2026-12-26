using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 每个球的经验池。玩家靠它升级；AI 也有一个 —— AI 吃到的经验会在被击杀时
/// 按 <see cref="killTransferRatio"/>（默认 40%）转给击杀者，这就是"击杀吸收经验"的落点。
///
/// 经验是**累计值、升级不消耗**：等级由 UpgradeDatabase.LevelForXp(累计经验) 反查。
/// 这样"每级所需经验"就只是一张阈值表，改表不会让老存档算错。
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Health))]
public class XpPool : MonoBehaviour
{
    [Header("经验")]
    [Tooltip("当前累计经验")]
    public float xp;

    [Tooltip("被击杀时，击杀者能夺走死者经验的这个比例")]
    [Range(0f, 1f)] public float killTransferRatio = 0.4f;

    [Tooltip("吸取经验点的半径（米）；「吸吸吸」强化会放大它")]
    public float pickupRadius = 1.0f;

    [Tooltip("获得经验的倍率（玩家强化会改）")]
    public float xpGainMul = 1f;

    [Tooltip("写 Logs/rogue_log.txt")]
    public bool debugLog = true;

    /// <summary>场上所有经验池（经验点每帧找最近的目标用）</summary>
    public static readonly List<XpPool> All = new List<XpPool>();

    /// <summary>经验变化（参数 = 本次净变化量，可能为负或 0）</summary>
    public event System.Action<float> OnXpChanged;

    Health health;

    public bool IsAlive => health == null || health.currentHealth > 0f;

    void Awake()
    {
        health = GetComponent<Health>();
    }

    void OnEnable()
    {
        if (!All.Contains(this)) All.Add(this);
    }

    void OnDisable()
    {
        All.Remove(this);
    }

    void Start()
    {
        if (health != null) health.OnDeath += HandleDeath;
    }

    void OnDestroy()
    {
        if (health != null) health.OnDeath -= HandleDeath;
        All.Remove(this);
    }

    /// <summary>加经验。applyGainMul = false 用于"转移过来的经验不吃自己倍率"的场合</summary>
    public void AddXp(float amount, bool applyGainMul = true)
    {
        if (amount <= 0f) return;

        float gain = applyGainMul ? amount * Mathf.Max(0f, xpGainMul) : amount;
        xp += gain;
        OnXpChanged?.Invoke(gain);
    }

    /// <summary>被击杀：把 40% 经验转给击杀者，自己清零</summary>
    void HandleDeath()
    {
        float stolen = xp * Mathf.Clamp01(killTransferRatio);
        GameObject src = health != null ? health.lastAttacker : null;

        if (stolen > 0.01f && src != null && src != gameObject)
        {
            XpPool other = src.GetComponent<XpPool>();
            if (other == null) other = src.GetComponentInParent<XpPool>();

            if (other != null && other != this)
            {
                other.AddXp(stolen);

                bool terrainKill = health != null && health.lastDamageWasEnvironmental;
                Log(string.Format("{0}{1} 被 {2} 击杀：转移经验 {3:F1}，击杀者累计 {4:F1}",
                    terrainKill ? "【地形杀·坠亡前 " + health.killCreditWindow.ToString("F1") + "s 内被打过】" : "",
                    gameObject.name, other.gameObject.name, stolen, other.xp));
            }
        }

        if (xp > 0f)
        {
            Log(string.Format("{0} 阵亡，自身经验 {1:F1} 清空（无人继承）", gameObject.name, xp));
            xp = 0f;
            OnXpChanged?.Invoke(0f);
        }
    }

    void Log(string msg)
    {
        if (!debugLog) return;
        try
        {
            string dir = System.IO.Path.Combine(Application.dataPath, "..", "Logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "rogue_log.txt"),
                System.DateTime.Now.ToString("HH:mm:ss") + "  " + msg + "\n");
        }
        catch { }
    }
}
