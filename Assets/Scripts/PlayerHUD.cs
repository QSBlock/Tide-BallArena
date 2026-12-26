using UnityEngine;
using UnityEngine.UI;
using UnityEngine.SceneManagement;

/// <summary>
/// 玩家屏幕 HUD：进度条式血条 + 数字 + 阵亡提示 + 观战 + R 重开。
///
/// 血条不用 Image.fillAmount（那要求 Image 有 sprite，Unity 6 里内置 UISprite 取不到时
/// 会退化成整块不动的红方块）。改成直接改 RectTransform 的 anchorMax.x——宽度就是血量比例，
/// 不依赖任何贴图资源。另加一条"残影条"，掉血时慢一拍追上来，掉血更容易被察觉。
/// </summary>
public class PlayerHUD : MonoBehaviour
{
    public Health playerHealth;

    [Header("血条（进度条：改 RectTransform 宽度）")]
    [Tooltip("主血条，anchorMin.x=0、anchorMax.x=血量比例")]
    public RectTransform fillRect;
    [Tooltip("残影条，掉血时延迟跟随，用来表现刚掉了多少血")]
    public RectTransform ghostRect;
    [Tooltip("残影条每秒追上的比例，越大越快")]
    public float ghostLagSpeed = 1.6f;
    [Tooltip("可选：兼容旧的 Image.fillAmount 用法，留空即可")]
    public Image fillImage;

    [Header("文本")]
    public Text healthText;
    public Text deathText;
    public Text spectateText;

    [Header("冲刺冷却")]
    public PlayerController player;
    public RectTransform dashFillRect;
    public Text dashText;
    public Color dashReadyColor = new Color(0.35f, 0.85f, 0.58f);
    public Color dashCoolingColor = new Color(0.55f, 0.58f, 0.66f);

    [Header("PvP：数据由服务器快照驱动")]
    [Tooltip("PvP 下 PlayerController 被禁用，本地冷却计时器永远不动 → 冲刺条会一直满格。开启后改用 serverDashRemain。")]
    public bool serverDriven;
    [Tooltip("服务器下发的冲刺冷却剩余比例（1 = 刚用完，0 = 就绪）")]
    [Range(0f, 1f)] public float serverDashRemain;

    [Header("崩塌倒计时")]
    public MapCollapse collapse;
    public Text collapseText;
    public Color collapseWarnColor = new Color(1f, 0.45f, 0.35f);

    [Header("相机")]
    public CameraFollow cameraFollow;

    bool dead = false;
    bool spectating = false;
    float targetRatio = 1f;
    float ghostRatio = 1f;

    void Start()
    {
        if (playerHealth != null)
        {
            playerHealth.OnHealthChanged += Refresh;
            playerHealth.OnDeath += OnPlayerDeath;
            Refresh(playerHealth.currentHealth);
        }
        ghostRatio = targetRatio;

        if (deathText != null) deathText.gameObject.SetActive(false);
        if (spectateText != null) spectateText.gameObject.SetActive(false);

        if (cameraFollow == null) cameraFollow = Object.FindAnyObjectByType<CameraFollow>();
        if (cameraFollow != null && playerHealth != null)
            cameraFollow.spectateExclude = playerHealth.transform;
    }

    /// <summary>
    /// PvP：球由 BallFactory 重建后，把 HUD 重新绑到新的那颗上。
    /// 旧球销毁时 playerHealth 会变成 Unity 的「假 null」，事件订阅一起失效，
    /// 血条会永远停在上一次的数值。Rebind 负责退订旧的、订阅新的并立刻刷一次。
    /// </summary>
    public void Rebind(Health h)
    {
        if (playerHealth != null)
        {
            playerHealth.OnHealthChanged -= Refresh;
            playerHealth.OnDeath -= OnPlayerDeath;
        }

        playerHealth = h;
        player = null;      // PvP 下没有本地 PlayerController，冲刺条改由服务器快照驱动
        dead = false;

        if (deathText != null) deathText.gameObject.SetActive(false);
        if (spectateText != null) spectateText.gameObject.SetActive(false);

        if (playerHealth != null)
        {
            playerHealth.OnHealthChanged += Refresh;
            playerHealth.OnDeath += OnPlayerDeath;
            Refresh(playerHealth.currentHealth);
            targetRatio = Mathf.Clamp01(playerHealth.currentHealth / Mathf.Max(0.0001f, playerHealth.maxHealth));
            ghostRatio = targetRatio;
        }
    }

    void OnDestroy()
    {
        if (playerHealth != null)
        {
            playerHealth.OnHealthChanged -= Refresh;
            playerHealth.OnDeath -= OnPlayerDeath;
        }
    }

    void Update()
    {
        TickGhost();
        TickStatus();

        // M 静音（音效是运行时合成的，没有 mixer，直接切 Sfx 总开关）
        if (Input.GetKeyDown(KeyCode.M))
        {
            Sfx.muted = !Sfx.muted;
            Debug.Log("[Sfx] 音效" + (Sfx.muted ? "已静音（再按 M 恢复）" : "已开启"));
        }

        if (!dead) return;

        if (Input.GetKeyDown(KeyCode.R))
        {
            Restart();
            return;
        }

        if (Input.GetKeyDown(KeyCode.C))
        {
            ToggleSpectate();
            return;
        }

        if (spectating && Input.GetKeyDown(KeyCode.Tab))
        {
            if (cameraFollow != null && !cameraFollow.NextSpectateTarget())
                SetSpectateHint(false, "场上已没有活着的球");
            else
                SetSpectateHint(true);
        }
    }

    /// <summary>冲刺冷却条 + 崩塌倒计时</summary>
    void TickStatus()
    {
        if (dashFillRect != null && (serverDriven || player != null))
        {
            // 1 = 刚用完（条空），0 = 就绪（条满）
            float remain = serverDriven ? Mathf.Clamp01(serverDashRemain) : player.DashCooldownNormalized;
            SetBar(dashFillRect, 1f - remain, false);

            if (dashText != null)
            {
                if (remain <= 0.001f)
                {
                    dashText.text = "冲刺 就绪";
                    dashText.color = dashReadyColor;
                }
                else
                {
                    dashText.text = "冲刺 " + (remain * DashCooldownSeconds).ToString("F1") + "s";
                    dashText.color = dashCoolingColor;
                }
            }
        }

        if (collapse != null && collapseText != null)
        {
            if (!collapse.running)
            {
                collapseText.text = "";
            }
            else if (collapse.warning)
            {
                collapseText.text = "地块崩塌 " + collapse.TimeToNextWave.ToString("F1") + "s";
                collapseText.color = collapseWarnColor;
            }
            else
            {
                collapseText.text = "下次崩塌 " + collapse.TimeToNextWave.ToString("F1") + "s";
                collapseText.color = new Color(0.85f, 0.88f, 0.95f);
            }
        }
    }

    /// <summary>冲刺冷却总时长，用于显示秒数（从玩家控制器上读不到私有字段，这里留个可调值）</summary>
    public float DashCooldownSeconds = 1f;

    void TickGhost()
    {
        if (ghostRect == null) return;
        if (Mathf.Approximately(ghostRatio, targetRatio)) return;

        ghostRatio = Mathf.MoveTowards(ghostRatio, targetRatio, ghostLagSpeed * Time.deltaTime);
        SetBar(ghostRect, ghostRatio);
    }

    void Refresh(float current)
    {
        float max = playerHealth != null ? Mathf.Max(0.0001f, playerHealth.maxHealth) : 1f;
        targetRatio = Mathf.Clamp01(current / max);

        if (fillRect != null) SetBar(fillRect, targetRatio);
        if (fillImage != null) fillImage.fillAmount = targetRatio;

        if (healthText != null && playerHealth != null)
            healthText.text = Mathf.CeilToInt(current) + " / " + Mathf.CeilToInt(playerHealth.maxHealth);
    }

    static void SetBar(RectTransform rt, float t, bool hideWhenEmpty = true)
    {
        t = Mathf.Clamp01(t);
        Vector2 max = rt.anchorMax;
        max.x = t;
        rt.anchorMax = max;
        Vector2 offMax = rt.offsetMax;
        offMax.x = 0f;
        rt.offsetMax = offMax;
        if (hideWhenEmpty && rt.gameObject.activeSelf != t > 0.001f)
            rt.gameObject.SetActive(t > 0.001f);
    }

    void OnPlayerDeath()
    {
        dead = true;

        if (deathText != null)
        {
            deathText.gameObject.SetActive(true);
            deathText.text = "阵亡" + System.Environment.NewLine + "按 R 重开";
        }

        if (healthText != null)
            healthText.text = "0 / " + Mathf.CeilToInt(playerHealth != null ? playerHealth.maxHealth : 0f);

        SetSpectateHint(false);
    }

    void ToggleSpectate()
    {
        spectating = !spectating;

        if (cameraFollow == null) cameraFollow = Object.FindAnyObjectByType<CameraFollow>();

        if (spectating)
        {
            if (cameraFollow != null)
                cameraFollow.StartSpectate(playerHealth != null ? playerHealth.transform : null);

            if (cameraFollow != null && cameraFollow.AliveCount == 0)
            {
                spectating = false;
                SetSpectateHint(false, "场上已没有活着的球");
                return;
            }
            SetSpectateHint(true);
        }
        else
        {
            if (cameraFollow != null)
                cameraFollow.StopSpectate(playerHealth != null ? playerHealth.transform : null);
            SetSpectateHint(false);
        }
    }

    void SetSpectateHint(bool on, string overrideText = null)
    {
        if (spectateText == null) return;

        spectateText.gameObject.SetActive(true);
        if (overrideText != null)
        {
            spectateText.text = overrideText;
            return;
        }

        spectateText.text = on
            ? "观战中：Tab 切换视角 · C 退出观战 · R 重开"
            : "按 C 观战 · 按 R 重开";
    }

    void Restart()
    {
        Scene scene = SceneManager.GetActiveScene();
        if (scene.buildIndex >= 0)
        {
            SceneManager.LoadScene(scene.buildIndex);
        }
        else
        {
            Debug.LogWarning("当前场景不在 Build Settings 里，无法用 buildIndex 重开；把场景加进去再试。");
        }
    }
}
