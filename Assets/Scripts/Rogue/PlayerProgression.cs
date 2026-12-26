using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 玩家成长：累计经验 → 等级 → 待选卡次数 → 三选一 → 写进 UpgradeState。
///
/// 经验不消耗：等级永远由 UpgradeDatabase.LevelForXp(累计经验) 反查，
/// 所以"每级所需经验"是一张可随便改的阈值表，不用维护"当前级剩余经验"这种状态。
/// 每跨过一级就攒下一次选卡机会（pendingChoices）。
///
/// 选卡时默认 Time.timeScale = 0 暂停：单机 Demo 里选卡被偷袭只会骂人，不会好玩。
/// 暂停用 scaled time，所以物理、崩塌、经验点刷新都会一起停，回来时节奏接得上。
/// </summary>
public class PlayerProgression : MonoBehaviour
{
    [Header("引用（留空自动找）")]
    public XpPool pool;
    public UpgradeState upgrades;
    public RogueHUD hud;

    [Header("规则")]
    [Tooltip("每次升级给几张卡选")]
    public int cardsPerLevel = 3;
    [Tooltip("选卡时是否暂停游戏。默认关：边跑边选，键盘不被占用")]
    public bool pauseWhileChoosing = false;

    [Tooltip("PvP：卡牌由服务器自动抽取，客户端不弹三选一面板（只保留经验条与等级显示）")]
    public bool autoPickCards = false;

    [Header("PvP：经验与等级由服务器下发（NetMatch 每帧写）")]
    [Tooltip("开启后本地不再自己算等级，经验条完全照服务器快照显示")]
    public bool serverDriven;
    public int serverLevel = 1;
    [Tooltip("PvP：本级升到下一级要多少经验（服务器按 levelXpTable 下发，逐级递增）")]
    public float serverXpNeed = 25f;

    [Tooltip("写 Logs/rogue_log.txt")]
    public bool debugLog = true;

    [Header("状态（只读）")]
    public int level = 1;
    public int pendingChoices;
    public int picksMade;

    System.Random rng;
    float prevTimeScale = 1f;
    bool pausedByUs;
    List<UpgradeDef> offer;
    // Keep the slots until CARD confirms the result, including server-side timeout picks.
    List<UpgradeDef> submitted;

    public void ConfirmServerCard(string id, Transform ball)
    {
        var choices = submitted ?? offer;
        submitted = null;
        if (choices == null) return;
        int index = choices.FindIndex(c => c.id == id);
        if (index < 0) return;
        if (offer == choices)
        {
            offer = null;
            if (hud) hud.HideOffer();
            OnOfferClosed?.Invoke();
        }
        if (hud) hud.PlayCardFlight(index, choices[index], ball);
    }

    public bool IsChoosing => offer != null;
    public IReadOnlyList<UpgradeDef> CurrentOffer => offer;
    public float Xp => pool != null ? pool.xp : 0f;

    /// <summary>HUD 显示用的经验值（PvP 下就是服务器快照里的 xp）</summary>
    public float DisplayXp => Xp;

    /// <summary>HUD 显示用的等级（PvP 下是服务器算的等级）</summary>
    public int DisplayLevel => serverDriven ? Mathf.Max(1, serverLevel) : level;

    /// <summary>选卡面板需要的数据：卡列表 + 回调</summary>
    public System.Action<List<UpgradeDef>> OnOfferShown;
    public System.Action OnOfferClosed;

    /// <summary>PvP：玩家选了第几张，由 NetMatch 订阅后发 PICK 给服务器</summary>
    public System.Action<int> OnServerPick;

    /// <summary>
    /// PvP：服务器抽好三张卡发过来（EVT OFFER），这里只负责展示。
    /// 本地的随机抽卡和升级判定都不参与 —— 数值以服务器为准。
    /// </summary>
    public void ShowServerOffer(List<UpgradeDef> cards)
    {
        if (cards == null || cards.Count == 0) return;

        submitted = null;
        offer = cards;
        if (hud != null) hud.ShowOffer(offer);
        OnOfferShown?.Invoke(offer);
        Log("服务器给卡：" + DescribeOffer());
    }

    void Awake()
    {
        if (pool == null) pool = GetComponent<XpPool>();
        if (upgrades == null) upgrades = GetComponent<UpgradeState>();
        // 用 Guid 做种子：GetInstanceID 在 Unity 6 已标记过时（CS0619 直接报错）
        rng = new System.Random(System.Guid.NewGuid().GetHashCode());
    }

    /// <summary>RogueHUD 里会调，双向绑定的另一半</summary>
    public void Bind(RogueHUD ui)
    {
        hud = ui;
    }

    void Start()
    {
        level = Mathf.Max(1, UpgradeDatabase.LevelForXp(Xp));
        if (hud == null) hud = Object.FindAnyObjectByType<RogueHUD>();
        if (hud != null) hud.Bind(this);
    }

    void Update()
    {
        // 玩家阵亡：收起面板（死了不该还挂着待选）
        if (pool != null && !pool.IsAlive)
        {
            if (offer != null) CloseOfferOnDeath();
            return;
        }

        SyncLevel();

        // 暂停是我们设的就由我们恢复（防止 HUD 缺失时把游戏永久冻住）
        if (!IsChoosing && pausedByUs && Time.timeScale <= 0.0001f)
        {
            Time.timeScale = prevTimeScale > 0.0001f ? prevTimeScale : 1f;
            pausedByUs = false;
        }

        // 一次只弹一张：上一张选完 offer 归 null，下一帧自动弹下一次
        // （选卡不暂停时，玩家可能在面板开着的时候又升一级 —— pendingChoices 会累加）
        // PvP 下卡由服务器抽（GrantRandomCard），本地不弹面板
        if (!serverDriven && !autoPickCards && pendingChoices > 0 && offer == null && hud != null)
            BeginOffer();
    }

    public void CloseOfferOnDeath()
    {
        submitted = null;
        offer = null;
        int leftover = pendingChoices;
        pendingChoices = 0;

        if (hud != null) hud.HideOffer();
        if (pausedByUs)
        {
            Time.timeScale = prevTimeScale > 0.0001f ? prevTimeScale : 1f;
            pausedByUs = false;
        }
        Log("玩家阵亡，丢弃剩余 " + leftover + " 次待选");
    }

    void SyncLevel()
    {
        // PvP：等级和经验都由服务器算，本地不去猜（否则本地表和服务器的公式一对不上就飘）
        if (serverDriven) return;

        int target = UpgradeDatabase.LevelForXp(Xp);
        if (target <= level) return;

        int gained = target - level;
        level = target;
        pendingChoices += gained;

        FloatingText.Spawn(transform.position + Vector3.up * 1.2f,
                           "Lv " + level, new Color(0.42f, 0.98f, 1f), 1.1f);
        Sfx.PlayLevelUp(level);
        Log(string.Format("升级 Lv{0}（累计经验 {1:F0}），待选卡 {2}", level, Xp, pendingChoices));
    }

    void BeginOffer()
    {
        offer = UpgradeDatabase.DrawCards(upgrades != null ? upgrades.Stacks : null, cardsPerLevel, rng);
        if (offer == null || offer.Count == 0)
        {
            // 卡池抽干（都叠满了）：直接消耗掉这次机会，不卡住流程
            pendingChoices = 0;
            offer = null;
            Log("卡池已空（所有强化都叠满或都被前置锁住），跳过本次升级");
            return;
        }

        if (pauseWhileChoosing)
        {
            prevTimeScale = Time.timeScale > 0.0001f ? Time.timeScale : 1f;
            Time.timeScale = 0f;
            pausedByUs = true;
        }

        if (hud != null) hud.ShowOffer(offer);
        OnOfferShown?.Invoke(offer);
        Log("提供卡：" + DescribeOffer());
    }

    /// <summary>HUD 调：选第 index 张（0 起）</summary>
    public void Pick(int index)
    {
        if (offer == null) return;
        if (index < 0 || index >= offer.Count) return;

        // PvP：本地不叠层、不改数值 —— 只把选择报给服务器，等服务器应用后同步回来
        if (serverDriven)
        {
            var chosenName = offer[index].name;
            submitted = offer;
            offer = null;
            if (hud != null) hud.HideOffer();
            OnOfferClosed?.Invoke();
            OnServerPick?.Invoke(index);
            Log($"上报选卡：第 {index + 1} 张「{chosenName}」");
            return;
        }

        UpgradeDef def = offer[index];
        if (hud) hud.PlayCardFlight(index,def,transform);
        int stacks = upgrades != null ? upgrades.Add(def.id) : 0;

        pendingChoices = Mathf.Max(0, pendingChoices - 1);
        picksMade++;
        offer = null;

        if (pauseWhileChoosing)
        {
            Time.timeScale = prevTimeScale > 0.0001f ? prevTimeScale : 1f;
            pausedByUs = false;
        }

        if (hud != null) hud.HideOffer();
        OnOfferClosed?.Invoke();

        Sfx.PlayCardPick();
        Log(string.Format("选择「{0}」→ 第 {1} 层，剩余待选 {2}", def.name, stacks, pendingChoices));
    }

    string DescribeOffer()
    {
        if (offer == null) return "";
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < offer.Count; i++)
        {
            if (i > 0) sb.Append(" / ");
            sb.Append(i + 1).Append('.').Append(offer[i].name);
        }
        return sb.ToString();
    }

    void Log(string msg)
    {
        if (!debugLog) return;
        try
        {
            string dir = System.IO.Path.Combine(Application.dataPath, "..", "Logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "rogue_log.txt"),
                System.DateTime.Now.ToString("HH:mm:ss") + "  [Progression] " + msg + "\n");
        }
        catch { }
    }
}
