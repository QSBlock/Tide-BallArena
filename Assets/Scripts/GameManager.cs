using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 对局管理 + 结算。
///
/// 之前一直缺这块：场上球全部清空后什么都不会发生，玩家也不知道自己算第几名。
/// 现在做三件事：
///   1) 存活计数：实时显示「存活 N / M」
///   2) 名次：玩家阵亡那一刻，场上还剩几个活球 → 名次 = 剩余 + 1
///   3) 结算：只剩 1 个球时对局结束，给出「胜利 / 你是第 X 名（共 Y 名）· 冠军：XXX」
///
/// UI 走运行时兜底：Inspector 里没挂 text 就自己在 HUD 画布上建，
/// 所以老场景（没重建过）直接 Play 也能看到结算，不必先跑一遍生成菜单。
/// </summary>
public class GameManager : MonoBehaviour
{
    [Header("引用（留空会自动找玩家）")]
    public Health playerHealth;

    [Header("结算 UI（留空会在运行时自动建）")]
    public Text statusText;
    public Text resultText;

    [Header("参数")]
    [Tooltip("轮询间隔（秒），越小名次判定越精确也越耗性能")]
    public float pollInterval = 0.15f;
    [Tooltip("写 Logs/match_log.txt 记录名次与结算")]
    public bool debugLog = true;

    public int totalParticipants { get; private set; }
    public int aliveCount { get; private set; }
    public bool matchOver { get; private set; }
    public bool playerWon { get; private set; }
    /// <summary>1 = 第一名；0 = 还没判定</summary>
    public int playerPlace { get; private set; }
    public string championName { get; private set; } = "";

    float pollTimer;
    bool placeLocked;

    public Color winColor = new Color(0.45f, 1f, 0.55f);
    public Color loseColor = new Color(1f, 0.62f, 0.45f);
    public Color statusColor = new Color(0.86f, 0.90f, 0.98f);

    void Start()
    {
        if (playerHealth == null) playerHealth = FindPlayerHealth();

        totalParticipants = CountAlive();
        aliveCount = totalParticipants;

        EnsureUi();
        Refresh();
        Log(string.Format("Start: 参赛 {0} 个球，玩家={1}",
            totalParticipants, playerHealth != null ? playerHealth.gameObject.name : "未找到"));
    }

    void Update()
    {
        pollTimer -= Time.deltaTime;
        if (pollTimer > 0f) return;
        pollTimer = pollInterval;
        Refresh();
    }

    // ------------------------------------------------------------------ 判定
    void Refresh()
    {
        aliveCount = CountAlive();

        bool playerDead = playerHealth == null || playerHealth.currentHealth <= 0f;

        // 玩家阵亡瞬间：场上还活着几个，就说明自己排在这几个后面
        if (playerDead && !placeLocked)
        {
            playerPlace = Mathf.Clamp(aliveCount + 1, 1, Mathf.Max(1, totalParticipants));
            placeLocked = true;
            Log(string.Format("玩家阵亡：剩余活球 {0} → 名次 第 {1} / {2}",
                aliveCount, playerPlace, totalParticipants));
        }

        if (!matchOver)
        {
            if (aliveCount <= 1)
            {
                matchOver = true;
                championName = FindChampionName();

                if (!playerDead)
                {
                    playerWon = true;
                    playerPlace = 1;
                    placeLocked = true;
                }
                ShowResult(playerDead);
                Log(string.Format("对局结束：冠军={0} 玩家名次={1} 玩家胜={2}",
                    championName, playerPlace, playerWon));
            }
        }

        UpdateStatusText(playerDead);
    }

    int CountAlive()
    {
        var all = Object.FindObjectsByType<Health>(FindObjectsSortMode.None);
        int n = 0;
        foreach (var h in all)
            if (h != null && h.currentHealth > 0f) n++;
        return n;
    }

    Health FindPlayerHealth()
    {
        var all = Object.FindObjectsByType<Health>(FindObjectsSortMode.None);
        Health fallback = null;
        foreach (var h in all)
        {
            if (h == null) continue;
            if (h.isPlayer) return h;
            if (fallback == null) fallback = h;
        }
        return fallback;
    }

    string FindChampionName()
    {
        if (playerHealth != null && playerHealth.currentHealth > 0f) return "你";

        var all = Object.FindObjectsByType<Health>(FindObjectsSortMode.None);
        foreach (var h in all)
            if (h != null && h.currentHealth > 0f) return h.gameObject.name;

        return "无";
    }

    // ------------------------------------------------------------------ 显示
    void UpdateStatusText(bool playerDead)
    {
        if (statusText == null) return;

        if (matchOver)
        {
            statusText.text = "对局结束 · 共 " + totalParticipants + " 名";
            return;
        }

        string s = "存活 " + aliveCount + " / " + totalParticipants;
        if (placeLocked && playerDead) s += "  ·  你的名次 第 " + playerPlace;
        statusText.text = s;
        statusText.color = statusColor;
    }

    void ShowResult(bool playerDead)
    {
        if (resultText == null) return;

        resultText.gameObject.SetActive(true);

        if (!playerDead)
        {
            resultText.text = "胜利！" + System.Environment.NewLine +
                              "你活到了最后  ·  第 1 名 / 共 " + totalParticipants + " 名";
            resultText.color = winColor;
        }
        else
        {
            resultText.text = "第 " + Mathf.Max(1, playerPlace) + " 名 / 共 " + totalParticipants + " 名" +
                              System.Environment.NewLine +
                              "冠军：" + championName;
            resultText.color = loseColor;
        }
    }

    void EnsureUi()
    {
        if (statusText != null && resultText != null) return;

        Transform canvas = null;
        var hud = Object.FindAnyObjectByType<PlayerHUD>();
        if (hud != null) canvas = hud.transform;
        if (canvas == null)
        {
            var c = Object.FindAnyObjectByType<Canvas>();
            if (c != null) canvas = c.transform;
        }
        if (canvas == null) return;   // 没有 HUD 画布就不硬造，只算数据

        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        if (statusText == null)
        {
            var go = new GameObject("AliveText", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
            go.transform.SetParent(canvas, false);

            var t = go.GetComponent<Text>();
            t.font = font;
            t.fontSize = 20;
            t.color = statusColor;
            t.alignment = TextAnchor.MiddleLeft;
            t.raycastTarget = false;

            var rt = t.rectTransform;
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(28f, -98f);   // 冲刺条（-68）下面
            rt.sizeDelta = new Vector2(420f, 26f);

            statusText = t;
        }

        if (resultText == null)
        {
            var go = new GameObject("ResultText", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
            go.transform.SetParent(canvas, false);

            var t = go.GetComponent<Text>();
            t.font = font;
            t.fontSize = 40;
            t.color = loseColor;
            t.alignment = TextAnchor.MiddleCenter;
            t.raycastTarget = false;

            var rt = t.rectTransform;
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(0f, 96f);     // 压不到中央的「阵亡 / 按 R 重开」
            rt.sizeDelta = new Vector2(1000f, 120f);

            go.SetActive(false);
            resultText = t;
        }
    }

    // ------------------------------------------------------------------ 兜底
    /// <summary>
    /// 老场景里没有 GameManager 这个物体（只有重建过场景才有）。
    /// 这里在场景加载后自己补一个，省掉"必须重跑生成菜单"这一步。
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void AutoCreate()
    {
        if (Object.FindAnyObjectByType<GameManager>() != null) return;
        if (Object.FindAnyObjectByType<PlayerHUD>() == null) return;   // 不是 Demo 场景就别插手

        var go = new GameObject("GameManager");
        go.AddComponent<GameManager>();
    }

    void Log(string msg)
    {
        if (!debugLog) return;
        try
        {
            string dir = System.IO.Path.Combine(Application.dataPath, "..", "Logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "match_log.txt"),
                System.DateTime.Now.ToString("HH:mm:ss") + "  " + msg + "\n");
        }
        catch { }
    }
}
