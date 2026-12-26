using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// PvP 对局渲染器：服务器 60 Hz 算物理，这里只做三件事 ——
///   1) 把快照里的位置/血量/体型套到场景里的球上（带插值，20 Hz 快照也不抖）
///   2) 采集键盘输入，30 Hz 发给服务器
///   3) 把服务器事件（震屏、冲击波、崩塌、阵亡）翻译成现有特效
///
/// 本地物理全部关掉（PlayerController / EnemyAI / ContactAttack / MapCollapse / GameManager），
/// 否则客户端会和服务器各算一套，位置打架。
/// </summary>
public sealed class NetMatch : MonoBehaviour
{
    public static NetMatch Instance { get; private set; }

    sealed class View
    {
        public int id;
        public Transform t;
        public Health health;
        public Rigidbody rb;
        // SNAP 可能同帧抵达多份。保留各自的模拟时间，不覆盖尚未播放的路段。
        readonly Vector3[] points = new Vector3[8];
        readonly int[] ticks = new int[8];
        int newest, count;
        public Vector3 Latest => points[newest];

        public void Record(int tick, Vector3 position)
        {
            newest = (newest + 1) % points.Length;
            points[newest] = position;
            ticks[newest] = tick;
            if (count < points.Length) count++;
        }

        public Vector3 Sample(double at)
        {
            if (at >= ticks[newest]) return Latest;
            int b = newest;
            for (int i = 1; i < count; i++)
            {
                int a = (b + points.Length - 1) % points.Length;
                if (at >= ticks[a])
                {
                    float u = (float)((at - ticks[a]) / (ticks[b] - ticks[a]));
                    return Vector3.LerpUnclamped(points[a], points[b], u);
                }
                b = a;
            }
            return points[b];
        }
        public float healthValue, maxHealth, xp;
        public int level;
        public float radius;
        public float dashRemain, dashFactor=1;
        public float toastUntil;
        public string toast;
        public float xpNeed;
        public float skillRemain;
        public bool skillUnlocked;
        public byte flags;
        public bool alive = true;
        public bool hasState;
        /// <summary>服务器 PickupRadius 卡累计倍率（1 = 未加成）；只用于本地复刻吸取动画</summary>
        public float pickupMul = 1f;
        /// <summary>挤压形变组件。PvP 下由快照驱动；单机下 enabled=false 不接管缩放。</summary>
        public BallSquash squash;
        public TideCore core;
        /// <summary>上一帧快照的垂直速度。落地那帧服务器已经把 vy 清零，要用落地前的值算冲击力。</summary>
        public float lastVy;
    }

    readonly List<View> views = new List<View>();
    readonly Dictionary<int, Chunk> chunks = new Dictionary<int, Chunk>();

    SessionClient session;
    MapCollapse networkClock;
    float nextChange;
    int dropCount, waveCount;
    bool warning, clockActive, firstFrame;
    int myBallId = -1;
    bool running;
    // 60 Hz 模拟通常每 3~5 tick 下发一帧。按真实 tick 采样，留少量余量吸收收包波动。
    const double TickRate = 60, BufferTicks = 5;
    int latestTick, clockTick;
    double playbackTick, playbackRate;

    void AdvancePlayback()
    {
        if (latestTick < 0) return;
        double step = Time.unscaledDeltaTime * TickRate;
        if (clockTick < 0 || step > 15 || latestTick - playbackTick > 15)
        {
            // 首帧、切后台或长时间卡顿后丢弃积压，避免快进穿过整张地图。
            playbackTick = clockTick < 0 ? latestTick - BufferTicks
                : System.Math.Max(playbackTick, latestTick - BufferTicks);
            playbackRate = 1;
        }
        else
        {
            playbackTick += step * playbackRate;
            if (latestTick != clockTick)
            {
                // 仅轻调播放速度，绝不因单个包早到或晚到而重启或倒退。
                double error = latestTick - playbackTick - BufferTicks;
                double rate = 1 + System.Math.Clamp(error * .035, -.05, .08);
                playbackRate += (rate - playbackRate) * .25;
            }
            playbackTick = System.Math.Min(playbackTick, latestTick);
        }
        clockTick = latestTick;
    }
    float inputTimer;
    Vector3 lastMove;
    float lastYaw;
    float camShakeBudget;
    readonly Dictionary<Vector3, int> orbStacks = new Dictionary<Vector3, int>();
    readonly Dictionary<int, OrbView> orbViews = new Dictionary<int, OrbView>();
    Minimap minimap;
    readonly Dictionary<int, Text> nameTags = new Dictionary<int, Text>();
    readonly List<GameObject> nameTagObjects = new List<GameObject>();
    RectTransform nameTagCanvasRect;
    readonly List<Transform> minimapTargets = new List<Transform>();
    readonly List<Color> minimapColors = new List<Color>();
    int mapCols = 16;

    /// <summary>经验点用的球位置缓存（每帧由 StepOrbs 填一次，避免每个点各自遍历）</summary>
    readonly List<Vector3> orbBallPositions = new List<Vector3>(16);
    readonly List<float> orbBallPickupMuls = new List<float>(16);

    /// <summary>服务器磁吸参数（MatchFlow.ApplyConfig 写入）。客户端复刻磁吸运动要用。</summary>
    public static float OrbMagnetRange = 5f;
    public static float OrbPickupRadius = 1f;
    /// <summary>最近一次 ORBS 里本地可见范围内的点数，用来和客户端实际持有的数量核对（查「假经验球」）</summary>
    int lastServerOrbCount;
    float orbLogTimer;
    int snapCount;
    int snapLogCount;
    public int serverLevel { get; private set; } = 1;
    float logTimer;
    PlayerProgression progression;
    PlayerHUD playerHud;
    Text aliveText;
    CombatFeed feed;
    Text skillText;
    Image skillBackdrop;
    float baseDashSeconds=1;
    float skillCooldownSeconds = 8f;
    float lastLoggedXp = -1f;

    // ---- 观战（自己阵亡后）----
    public bool IsSpectating { get; private set; }
    int spectateId = -1;
    RectTransform spectateRoot;
    Text spectateTitle;
    Text spectateHint;

    public bool Running => running;

    // ------------------------------------------------------------------ 开始
    public void Begin(SessionClient s, int myId, int ballCount)
    {
        Instance = this;
        session = s;
        myBallId = myId;
        running = true;
        firstFrame=true;
        warning=false;
        waveCount=dropCount=0;
        clockActive=MatchFlow.Instance?.Config?.collapse?.enabled ?? false;
        nextChange=MatchFlow.Instance?.Config?.collapse?.startDelaySeconds ?? 30;
        latestTick = clockTick = -1;
        snapCount = snapLogCount = 0;
        logTimer = 0f;

        DisableLocalSimulation();
        BuildViews(ballCount);

        // 肉鸽层：经验/等级/抽卡都在服务器，客户端只显示经验条（不弹三选一面板）。
        // 必须在这里重新 Ensure 一次 —— MatchFlow 每局都 LoadScene 重载场景，
        // 重载后 RuntimeInitializeOnLoadMethod 不会再跑，不重新装配的话
        // XpPool / PlayerProgression / RogueHUD 全是销毁后的空引用，经验条一行都不会出现。
        RogueBootstrap.Ensure();
        BuildNameTags();
        progression = Object.FindAnyObjectByType<PlayerProgression>();
        if (progression != null)
        {
            progression.autoPickCards = true;
            progression.serverDriven = true;
            progression.serverXpNeed = 25f;
            // 玩家在卡面板按 1/2/3 → 上报服务器（数值以服务器为准）
            progression.OnServerPick = i => { if(!IsSpectating) session?.SendPick(i); };
        }
        else
        {
            Debug.LogError("[NetMatch] 肉鸽层装配失败：找不到 PlayerProgression");
        }

        // HUD 数据源切换：PvP 下 PlayerController 被禁用，本地冷却计时器永远不动，
        // 冲刺条会一直满格。改成由快照里的 dashCd 驱动。
        playerHud = Object.FindAnyObjectByType<PlayerHUD>();
        if (playerHud != null)
        {
            playerHud.serverDriven = true;

            // 冷却秒数用服务器配置里的值（本地 PlayerController 的字段在 PvP 下不会被应用）
            var cfg = MatchFlow.Instance != null ? MatchFlow.Instance.Config : null;
            if (cfg != null && cfg.ball != null && cfg.ball.dashCooldown > 0.01f)
                baseDashSeconds = playerHud.DashCooldownSeconds = cfg.ball.dashCooldown;
            if (cfg != null && cfg.skill != null && cfg.skill.cooldownSeconds > 0.01f)
                skillCooldownSeconds = cfg.skill.cooldownSeconds;
        }

        CollectChunks();
        BuildAliveHud();
        if (feed) Destroy(feed.gameObject);
        feed = CombatFeed.Create(RogueBootstrap.HudCanvas());
        BuildSkillHud();

        // 相机 / 小地图跟自己的球
        if (myBallId < 0) myBallId = 0;
        var me = GetView(myBallId);
        if (me != null && me.t != null)
        {
            var cam = Object.FindAnyObjectByType<CameraFollow>();
            if (cam != null) cam.target = me.t;
            var mini = Object.FindAnyObjectByType<Minimap>();
            if (mini != null) mini.player = me.t;
        }

        minimap = Object.FindAnyObjectByType<Minimap>();
        RefreshSpectateMinimap();
        mapCols = Mathf.Max(1, session.MapCols);

        session.OnSnapshot -= HandleSnapshot;
        session.OnMatchEvent -= HandleEvent;
        session.OnMatchInfo -= HandleMatchInfo;
        session.OnOrbs -= HandleOrbs;

        session.OnSnapshot += HandleSnapshot;
        session.OnMatchEvent += HandleEvent;
        session.OnMatchInfo += HandleMatchInfo;
        session.OnOrbs += HandleOrbs;

        Debug.Log($"[NetMatch] 接管对局：{views.Count} 个球，我是 {myBallId} 号");
    }

    /// <summary>
    /// 退出对局：停止渲染并退订所有事件。
    /// NetMatch 挂在 ClientRoot（DontDestroyOnLoad）上，不会随场景销毁，
    /// 所以必须显式停 —— 否则下一局重复订阅，一条快照会被处理多遍。
    /// </summary>
    public void Stop()
    {
        running = false;

        if (feed) Destroy(feed.gameObject);
        feed = null;
        ExitSpectate();
        ClearNameTags();

        if (session != null)
        {
            session.OnSnapshot -= HandleSnapshot;
            session.OnMatchEvent -= HandleEvent;
            session.OnMatchInfo -= HandleMatchInfo;
            session.OnOrbs -= HandleOrbs;
        }

        foreach (var kv in orbViews)
            if (kv.Value != null) Destroy(kv.Value.gameObject);
        orbViews.Clear();
    }

    void OnDestroy()
    {
        if (session == null) return;
        session.OnSnapshot -= HandleSnapshot;
        session.OnMatchEvent -= HandleEvent;
        session.OnMatchInfo -= HandleMatchInfo;
        session.OnOrbs -= HandleOrbs;
    }

    void DisableLocalSimulation()
    {
        foreach (var pc in Object.FindObjectsByType<PlayerController>(FindObjectsSortMode.None))
            if (pc != null) pc.enabled = false;

        foreach (var ai in Object.FindObjectsByType<EnemyAI>(FindObjectsSortMode.None))
            if (ai != null) ai.enabled = false;

        foreach (var ca in Object.FindObjectsByType<ContactAttack>(FindObjectsSortMode.None))
            if (ca != null) { ca.enabled = false; ca.debugLog = false; }

        foreach (var sw in Object.FindObjectsByType<Shockwave>(FindObjectsSortMode.None))
            if (sw != null) Destroy(sw.gameObject);

        var collapse = Object.FindAnyObjectByType<MapCollapse>();
        networkClock=collapse;
        if(collapse) {
            collapse.StopAllCoroutines();
            collapse.enabled=false;
            collapse.SyncClock(clockActive,false,nextChange);
        }

        var spawner = Object.FindAnyObjectByType<XpOrbSpawner>();
        if (spawner != null) spawner.enabled = false;

        var gm = Object.FindAnyObjectByType<GameManager>();
        if (gm != null)
        {
            gm.enabled = false;
            // 它的「存活 N / M」在 PvP 下不再更新，留着会显示过期数字，先藏掉。
            // 存活数改由 NetMatch.BuildAliveHud 负责。
            if (gm.statusText != null) gm.statusText.gameObject.SetActive(false);
        }

        foreach (var orb in Object.FindObjectsByType<XpOrb>(FindObjectsSortMode.None))
            if (orb != null) Destroy(orb.gameObject);

        // 球体刚体全部冻结：位置由快照写
        // （不再写 linearVelocity：kinematic 刚体不支持，只会每帧刷一条 warning）
        foreach (var rb in Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
        {
            if (rb == null) continue;
            rb.isKinematic = true;
        }
    }

    /// <summary>
    /// 建对局里的所有球。
    ///
    /// 场景里烘焙的 Player + Enemy_1..4 一共只有 5 个，而服务端球数由「最大玩家数 − 真人」决定，
    /// 可能更多也可能更少。以前是「场景 5 个 + 运行时补几个」，两批球的初始化路径不一样
    /// （补出来的没有 BallLook / BallFeedback / 材质，渲染成纯粉色空壳）。
    ///
    /// 现在：**把场景球全部清掉，再由 BallFactory 按实际数量一次性生成** ——
    /// 球只有一个生成入口，数量和外观都由这里决定。
    /// </summary>
    void BuildViews(int ballCount)
    {
        views.Clear();
        ClearNameTags();

        // 1) 清掉场景烘焙的球（连同挂在它们身上的 XpPool / PlayerProgression 等）
        var legacy = Object.FindObjectsByType<Health>(FindObjectsSortMode.None);
        for (int i = legacy.Length - 1; i >= 0; i--)
            if (legacy[i] != null) DestroyImmediate(legacy[i].gameObject);

        // 2) 一次性生成
        var root = new GameObject("Balls").transform;

        for (int i = 0; i < ballCount; i++)
        {
            bool mine = i == myBallId;
            // 颜色只按球 id 决定，所有客户端看到同一颗球是同一个颜色（以前「自己」被特判成白色，
            // 导致每个人客户端里自己的球白、别人眼里是彩色）
            Color skin = BallFactory.ColorFor(i);

            var go = BallFactory.Create("Ball_" + i, mine, skin);
            go.transform.SetParent(root, false);

            var h = go.GetComponent<Health>();
            var rb = go.GetComponent<Rigidbody>();
            if (rb != null)
            {
                // Transform 由网络时间轴独占，不能再由 FixedUpdate 插值一次。
                rb.interpolation = RigidbodyInterpolation.None;
                rb.isKinematic = true;
            }

            // PvP 下伤害一律由服务器算，本地接触攻击必须关掉
            var ca = go.GetComponent<ContactAttack>();
            if (ca != null) { ca.enabled = false; ca.debugLog = false; }

            // 挤压形变：PvP 下由这里接管 localScale（每帧写 baseDiameter，形变系数在 LateUpdate 里乘）
            var squash = go.GetComponent<BallSquash>();
            if (squash == null) squash = go.AddComponent<BallSquash>();
            squash.enabled = true;
            squash.baseDiameter = go.transform.localScale.x;

            var core=go.AddComponent<TideCore>();
            core.Init(i,skin);
            views.Add(new View
            {
                id = i,
                t = go.transform,
                health = h,
                rb = rb,
                core=core,
                squash = squash,
                healthValue = h != null ? h.maxHealth : 60f,
                maxHealth = h != null ? h.maxHealth : 60f,
                radius = 0.5f
            });
        }

        // 3) HUD 重新绑到自己那颗新球上（旧球已销毁，原引用失效，血条会不动）
        if (playerHud == null) playerHud = Object.FindAnyObjectByType<PlayerHUD>();
        var me = GetView(myBallId);
        if (playerHud != null && me != null) playerHud.Rebind(me.health);
    }

    // ------------------------------------------------------------------ 玩家名
    void ClearNameTags()
    {
        for (int i = 0; i < nameTagObjects.Count; i++)
            if (nameTagObjects[i] != null) Destroy(nameTagObjects[i]);
        nameTagObjects.Clear();
        nameTags.Clear();
        nameTagCanvasRect = null;
    }

    void BuildNameTags()
    {
        ClearNameTags();
        var canvas = RogueBootstrap.HudCanvas();
        if (canvas == null) return;
        nameTagCanvasRect = canvas as RectTransform;
        if (nameTagCanvasRect == null) nameTagCanvasRect = canvas.GetComponent<RectTransform>();

        for (int i = 0; i < views.Count; i++)
        {
            var v = views[i];
            string nm = session != null ? session.GetBallName(v.id) : ((v.id + 1) + " 号球");
            var tag = UiKit.Label(canvas, nm, 22, Color.white, TextAnchor.MiddleCenter, new Vector2(320f, 30f));
            tag.gameObject.name = "NameTag_" + v.id;
            var trt = tag.rectTransform;
            trt.anchorMin = new Vector2(0.5f, 0.5f);
            trt.anchorMax = new Vector2(0.5f, 0.5f);
            trt.pivot = new Vector2(0.5f, 0.5f);
            trt.anchoredPosition = new Vector2(0f, -9999f);
            tag.raycastTarget = false;
            tag.gameObject.SetActive(false);
            nameTags[v.id] = tag;
            nameTagObjects.Add(tag.gameObject);
        }
    }

    /// <summary>
    /// 对局内「存活 N / 总球数」。GameManager 的同类文字在 PvP 下被禁用后不再更新，
    /// 这里用自己的，挂在同一个 RogueCanvas 上，位置放在血条/冲刺条下面。
    /// </summary>
    void BuildAliveHud()
    {
        if (aliveText != null) return;

        var canvas = RogueBootstrap.HudCanvas();

        // 底板 + 发光描边：和左上角的血条/冲刺条同一套语言，不再是一行裸文字
        var back = HudTheme.AddBackdrop(canvas, "AliveBackdrop", new Vector2(196f, 38f),
                                        new Vector2(14f, -112f), new Vector2(0f, 1f), HudTheme.Panel, 12);
        if (back != null) HudTheme.AddFrame(back.transform, "AliveFrame", 0f, HudTheme.Frame, 12, 2);

        aliveText = UiKit.Label(canvas, "", 24, HudTheme.TextMain);
        var rt = aliveText.rectTransform;
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = new Vector2(28f, -118f);
        rt.sizeDelta = new Vector2(180f, 30f);
        aliveText.alignment = TextAnchor.MiddleLeft;
        HudTheme.OutlineText(aliveText, 1.6f);
        UpdateAliveHud();
    }

    void UpdateAliveHud()
    {
        if (aliveText == null) return;

        int alive = 0;
        for (int i = 0; i < views.Count; i++) if (views[i].alive) alive++;
        aliveText.text = "存活 " + alive + " / " + views.Count;

        // 只剩最后两个球时把数字染成警示色，残局一眼看得出来
        aliveText.color = alive <= 2 ? HudTheme.Warn : HudTheme.TextMain;
    }

    /// <summary>R 键主动技能状态条：解锁后才出现，显示就绪/剩余冷却。</summary>
    void BuildSkillHud()
    {
        if (skillText != null) return;
        var canvas = RogueBootstrap.HudCanvas();
        skillBackdrop = HudTheme.AddBackdrop(canvas, "SkillBackdrop", new Vector2(236f, 38f),
                                             new Vector2(14f, -156f), new Vector2(0f, 1f), HudTheme.Panel, 12);
        if (skillBackdrop != null) HudTheme.AddFrame(skillBackdrop.transform, "SkillFrame", 0f, HudTheme.Frame, 12, 2);
        skillText = UiKit.Label(canvas, "", 22, HudTheme.TextMain, TextAnchor.MiddleLeft, new Vector2(224f, 30f));
        var rt = skillText.rectTransform;
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = new Vector2(28f, -162f);
        HudTheme.OutlineText(skillText, 1.6f);
        if (skillBackdrop != null) skillBackdrop.gameObject.SetActive(false);
        skillText.gameObject.SetActive(false);
    }

    void CollectChunks()
    {
        chunks.Clear();
        foreach (var c in Object.FindObjectsByType<Chunk>(FindObjectsSortMode.None))
        {
            if (c == null) continue;
            int cols = MapGenerator.Cols;
            chunks[c.row * cols + c.col] = c;
        }
    }

    void HandleMatchInfo(int balls, int cols, int chunkTotal)
    {
        // 地图可能换了尺寸：重收 chunk
        CollectChunks();
    }

    // ------------------------------------------------------------------ 快照
    void HandleSnapshot(string body)
    {
        // body: "<tick> <count> <ball>|<ball>|..."
        // 每个球的字段顺序由 SnapCodec 决定（Unity 和服务器编译的是同一份 Protocol.cs），
        // 这里只按名字取值，不再写 f[7] / f[14] 这种位置数字 —— 服务端加字段时不会读串。
        var parts = body.Split(Proto.Sep);
        if (parts.Length < 3) return;

        if (!Proto.TryInt(parts[0], out int tick) || tick <= latestTick) return;
        latestTick = tick;
        snapCount++;
        if(networkClock && clockActive) {
            float now=tick/60f;
            var cfg=MatchFlow.Instance.Config.collapse;
            if(nextChange<0) nextChange=now+(warning?cfg.warnSeconds:cfg.intervalSeconds);
            if(dropCount>=mapCols*mapCols || (!warning && cfg.waves>0 && waveCount>=cfg.waves)) clockActive=false;
            networkClock.SyncClock(clockActive,warning,nextChange-now);
        }
        var balls = body.Substring(parts[0].Length + parts[1].Length + 2);
        var entries = balls.Split(Proto.ItemSep);
        bool aliveChanged = false;

        foreach (var e in entries)
        {
            var f = e.Split(Proto.ValueSep);
            if (!SnapCodec.TryRead(f, out var s)) continue;

            int id = s.id;
            float x = s.x, y = s.y, z = s.z;
            float hp = s.hp, maxHp = s.maxHp;
            int level = s.level;
            float xp = s.xpInto;
            float radius = s.radius;
            byte flags = s.flags;
            float dashRemain = s.dashCd;
            float skillRemain = s.skillCd;
            // 经验条分母：旧服务端没这个字段时给个兜底，免得出现 0/0
            float xpNeed = s.xpNeed > 0.01f ? s.xpNeed : 25f;


            var v = GetView(id);
            if (v == null) continue;

            v.Record(tick, new Vector3(x, y, z));
            if(!v.hasState) {
                if(v.t)v.t.position=v.Latest;
                if(id==myBallId && firstFrame) {
                    var follow=Object.FindAnyObjectByType<CameraFollow>();
                    if(follow) follow.Follow(v.t,true);
                    firstFrame=false;
                }
            }
            v.healthValue = hp;
            v.maxHealth = maxHp;
            v.level = level;
            v.xp = xp;
            v.radius = radius;
            v.dashRemain = dashRemain;
            v.xpNeed = xpNeed;
            v.skillRemain = skillRemain;
            v.skillUnlocked = (flags & SnapCodec.FlagSkillUnlocked) != 0;
            // 形变要用 flags 的跳变驱动，必须在 v.flags 被覆盖之前调用（它读旧值）
            if (v.squash != null) DriveSquash(v, flags, s.vy);
            v.flags = flags;

            bool alive = (flags & 1) != 0;
            if (v.alive != alive) aliveChanged = true;
            if (v.alive && !alive)
            {
                // 死亡：直接隐藏（碎片特效走 EVT DIE）
                if (v.t != null) v.t.gameObject.SetActive(false);
            }
            else if (!v.alive && alive)
            {
                if (v.t != null) v.t.gameObject.SetActive(true);
            }
            v.alive = alive;
            v.hasState = true;

            if (v.health != null) v.health.SetHealthFromServer(hp, maxHp);

            // 观战中：被观战的人死了就自动跳到下一个活球（不然相机会挂在尸体上不打转）
            if (IsSpectating && !alive && id == spectateId) CycleSpectate(1);
            else if (IsSpectating && alive && id == spectateId) { ApplyXpHud(v); RefreshSpectateHud(); }

            // 自己那颗：把服务器算的经验/等级写回本地经验池 → 肉鸽 HUD 的经验条与等级会跟着走
            if (id == myBallId && !IsSpectating)
            {
                var pool = v.health != null ? v.health.GetComponent<XpPool>() : null;
                // xp 现在是「本级已攒」，不是累计值（服务端逐级递增的曲线，累计值客户端反推不出来）
                if (pool != null && !Mathf.Approximately(pool.xp, xp)) pool.xp = xp;
                serverLevel = level;

                if (progression == null) progression = Object.FindAnyObjectByType<PlayerProgression>();
                if (progression != null)
                {
                    progression.serverDriven = true;
                    progression.serverLevel = level;
                    progression.serverXpNeed = Mathf.Max(1f, xpNeed);
                }

                // 经验变化时打一条（别每帧打：20 Hz 快照会把日志刷爆）
                if (Mathf.Abs(xp - lastLoggedXp) >= 1f)
                {
                    lastLoggedXp = xp;
                    Debug.Log($"[NetMatch] XP={xp:F0} Lv{level}");
                }
            }

            // 半径交给 BallSquash 的 baseDiameter，最终 localScale 由它的 LateUpdate 决定。
            // 直接写 localScale 会把挤压形变打断（形变 = 基准直径 × 系数，两者必须分层）。
            if (v.squash != null)
            {
                v.squash.baseDiameter = radius * 2f;
            }
            else if (v.t != null && Mathf.Abs(v.t.localScale.x - radius * 2f) > 0.02f)
            {
                float scale = radius * 2f;
                v.t.localScale = new Vector3(scale, scale, scale);
            }
        }

        UpdateAliveHud();
        var self=GetView(myBallId);
        if(!IsSpectating && self!=null && self.hasState && !self.alive) EnterSpectate(self);
        if(IsSpectating && aliveChanged) {
            if(GetView(spectateId)?.alive != true) CycleSpectate(1);
            RefreshSpectateMinimap();
        }
    }

    View GetView(int id)
    {
        for (int i = 0; i < views.Count; i++) if (views[i].id == id) return views[i];
        return null;
    }

    /// <summary>
    /// 用快照 flags 的跳变驱动球的形变。
    ///
    /// PvP 下客户端没有跳跃/冲刺/落地的本地回调（`PlayerController` 被禁用、球是 kinematic），
    /// 所以只能从 flags 的跳变推断动作：
    ///   Grounded 0→1 = 落地（按下落速度压扁）
    ///   Grounded 1→0 = 起跳（拉长）
    ///   Dashing 0→1  = 冲刺（拉长）
    ///   Slamming 0→1 = 下砸开始（先压一下蓄力）
    ///
    /// 第一次收到快照时只记状态不播动画，否则开局 8 个球会一起弹一下。
    /// </summary>
    static void DriveSquash(View v, byte newFlags, float vy)
    {
        bool wasGrounded = (v.flags & SnapCodec.FlagGrounded) != 0;
        bool nowGrounded = (newFlags & SnapCodec.FlagGrounded) != 0;
        bool wasDash = (v.flags & SnapCodec.FlagDashing) != 0;
        bool nowDash = (newFlags & SnapCodec.FlagDashing) != 0;
        bool wasSlam = (v.flags & SnapCodec.FlagSlamming) != 0;
        bool nowSlam = (newFlags & SnapCodec.FlagSlamming) != 0;

        bool first = !v.hasState;

        if (!first)
        {
            if (!wasGrounded && nowGrounded)
            {
                // 落地那一帧服务器已经把 vy 清零了，所以用上一帧的垂直速度算冲击力
                float impact = Mathf.Clamp01(Mathf.Abs(v.lastVy) / 14f);
                v.squash.Punch(0.10f + 0.24f * impact);
            }
            else if (wasGrounded && !nowGrounded)
            {
                v.squash.Stretch(0.14f);
            }

            if (!wasDash && nowDash) {
                v.squash.Stretch(.24f);
                v.core.Flash();
                Sfx.PlayDash(v.t.position);
            }
            if(wasGrounded && !nowGrounded && vy>1) Sfx.PlayJump(v.t.position);
            if(!wasSlam && nowSlam) v.core.Flash();
            if (!wasSlam && nowSlam) v.squash.Punch(0.16f);
        }

        v.lastVy = vy;
    }

    // ------------------------------------------------------------------ 事件 → 特效
    string FeedName(int id)
    {
        if (id == myBallId) return "你";
        string name = session.GetBallName(id).Replace('\n',' ').Replace('\r',' ').Trim();
        if (name.Length <= 9) return name;
        return name.Substring(0, char.IsHighSurrogate(name[7]) ? 7 : 8) + "…";
    }

    void HandleEvent(string evt)
    {
        // 事件名与参数位置全部来自共享的 Evt 定义（Unity 与服务器编译同一份 Protocol.cs），
        // 以前这里是 p[1]/p[2]... 加 case "SLAM" 字面量，服务端一改顺序客户端就静默读错。
        var p = evt.Split(Proto.Sep);
        if (p.Length == 0) return;

        switch (p[0])
        {
            case Evt.Shrine:
            {
                if (p.Length < Evt.ShrineF.MinLen || !Proto.TryInt(p[Evt.ShrineF.Chunk],out int index)
                    || !Proto.TryInt(p[Evt.ShrineF.Owner],out int winner)
                    || !Proto.TryInt(p[Evt.ShrineF.Seconds],out int seconds)
                    || !chunks.TryGetValue(index,out var ch) || !ch) break;
                if(minimap) minimap.Claim(index,seconds);
                var pos=ch.transform.position;
                var sun=ch.zone=='S';
                var ring=VfxLibrary.CreateGroundDecal("Spring",pos+Vector3.up*.08f,2,new Material(VfxLibrary.Additive(VfxLibrary.Ring)));
                FxRunner.ExpandFade(ring.gameObject,1,10,.62f,2,0,.25f,90);
                if(winner==(IsSpectating?spectateId:myBallId)) {
                    Sfx.PlayLevelUp();
                    string message = sun ? "日曜台 · 冷却刷新" : "月泉 · 占领";
                    if (p.Length > Evt.ShrineF.Heal)
                    {
                        if (Proto.TryNum(p[Evt.ShrineF.Xp], out float gained) && gained > 0)
                            message += "  经验 +" + Proto.Num(gained);
                        if (Proto.TryNum(p[Evt.ShrineF.Heal], out float restored) && restored > 0)
                            message += "  生命 +" + Proto.Num(restored);
                    }
                    FloatingText.Spawn(pos+Vector3.up*2,message,sun?Color.yellow:Color.cyan,1.8f);
                }
                break;
            }
            case Evt.Slam:
            {
                if (p.Length < Evt.SlamF.MinLen) break;
                Proto.TryInt(p[Evt.SlamF.Id], out var id);
                Proto.TryNum(p[Evt.SlamF.X], out var x);
                Proto.TryNum(p[Evt.SlamF.Y], out var y);
                Proto.TryNum(p[Evt.SlamF.Z], out var z);
                Proto.TryNum(p[Evt.SlamF.Radius], out var radius);
                Proto.TryNum(p[Evt.SlamF.Power], out var strength);

                var pos = new Vector3(x, y, z);
                var color = Color.white;
                var v = GetView(id);
                if (v != null && v.health != null) color = v.health.skinColor;

                if(v!=null && v.core) v.core.Flash();
                if(RemoteAssets.Texture("TideArc")) {
                    var arc=VfxLibrary.CreateGroundDecal("Tide",SlamFx.GroundPoint(pos)+Vector3.up*.1f,1,new Material(VfxLibrary.Additive(RemoteAssets.Texture("TideArc"))));
                    FxRunner.ExpandFade(arc.gameObject,.5f,radius*2.4f,.4f,1.8f,0,.36f,125);
                }
                SlamFx.Play(pos, radius, Mathf.Clamp01(strength), color, null);

                // 崩飞的地块：落点附近撒一圈地形色碎片（纯视觉，无碰撞体）
                DebrisFx.Slam(pos, radius, Mathf.Clamp01(strength));
                Sfx.PlaySlam(pos, Mathf.Clamp01(strength));
                // 这里原来还有一行无条件 CameraShake.Shake(...)：服务端每广播一次 SLAM 就震一次，
                // 完全不看距离 —— 远处 AI 互砸也会晃玩家镜头，是「多远都在震」的直接原因。
                // 震屏已统一由 SlamFx.Play 里的 CameraShake.ShakeAt 按玩家距离处理，这里不再重复。
                MusicDirector.Pulse(0.25f + 0.45f * Mathf.Clamp01(strength));
                break;
            }

            case Evt.Hit:
            {
                if (p.Length < Evt.HitF.MinLen) break;
                Proto.TryInt(p[Evt.HitF.A], out var hitterId);
                Proto.TryNum(p[Evt.HitF.Dmg], out var hitDmg);
                Proto.TryNum(p[Evt.HitF.X], out var x);
                Proto.TryNum(p[Evt.HitF.Y], out var y);
                Proto.TryNum(p[Evt.HitF.Z], out var z);

                var pos = new Vector3(x, y, z);

                // 颜色取撞击者皮肤，方向从撞击者指向命中点
                var hitter = GetView(hitterId);
                Color hitColor = hitter != null && hitter.health != null ? hitter.health.skinColor : Color.white;
                Vector3 dir = hitter != null && hitter.t != null ? (pos - hitter.t.position) : Vector3.up;

                // ContactMaxDamage 默认 10，用它归一化成 0~1 的"这一下有多重"
                HitFx.Play(pos, dir, hitColor, Mathf.Clamp01(hitDmg / 10f));

                Sfx.PlayImpact(pos, 0.7f);
                // 撞击同样只在玩家附近才震：两个人在地图另一头撞，不该晃镜头
                CameraShake.ShakeAt(pos, 0.04f + 0.03f * Mathf.Clamp01(hitDmg / 10f), 0.12f, 4f, 13f);
                MusicDirector.Pulse(0.2f);
                break;
            }

            case Evt.Wave:
            {
                // WAVE 没有坐标（只有 攻方/受方/伤害）。以前它和 HIT 共用同一段解析，
                // 把 p[3]（伤害）当成 x 读 —— 所有冲击波命中都震在原点。这里拆开。
                MusicDirector.Pulse(0.2f);
                break;
            }

            case Evt.Die:
            {
                if (p.Length < Evt.DieF.MinLen) break;
                if (!Proto.TryInt(p[Evt.DieF.Victim], out var id) ||
                    !Proto.TryInt(p[Evt.DieF.Killer], out var killer)) break;
                bool credited = killer >= 0 && killer != id && GetView(killer) != null;
                bool terrain = p.Length > Evt.DieF.Cause && p[Evt.DieF.Cause] == Evt.DieF.Terrain;
                float reward = 0;
                if (p.Length > Evt.DieF.Reward) Proto.TryNum(p[Evt.DieF.Reward],out reward);
                if (feed && GetView(id) != null)
                    feed.Report(FeedName(id),credited ? FeedName(killer) : null,terrain,
                                credited && killer == myBallId,id == myBallId,reward);
                var v = GetView(id);
                if (v != null)
                {
                    if (v.t != null)
                    {
                        Sfx.PlayShatter(v.t.position, 1f);
                        // 自己阵亡是「与我直接相关」的事件，无条件震；别人阵亡只在近处才震
                        if (id == myBallId) CameraShake.Shake(0.10f, 0.25f);
                        else CameraShake.ShakeAt(v.t.position, 0.10f, 0.25f, 5f, 16f);
                        v.t.gameObject.SetActive(false);
                    }
                    v.alive = false;

                    if (id == myBallId)
                    {
                        EnterSpectate(v);
                    }
                }
                break;
            }

            case Evt.Lvl:
            {
                if (p.Length < Evt.LvlF.MinLen) break;
                Proto.TryInt(p[Evt.LvlF.Ball], out var id);
                Proto.TryInt(p[Evt.LvlF.Level], out var lv);
                var v = GetView(id);
                if (v != null && v.t != null)
                {
                    Sfx.PlayLevelUp(v.level);
                    if (id == myBallId) FloatingText.Spawn(v.t.position + Vector3.up * 2f, "Lv " + lv, new Color(0.4f, 1f, 0.9f));
                }
                break;
            }

            case Evt.Offer:
            {
                // OFFER <球> <id|名字|描述|树|前置> <...> <...>
                if (IsSpectating || p.Length < Evt.OfferF.MinLen) break;
                if (!Proto.TryInt(p[Evt.OfferF.Ball], out var bid) || bid != myBallId) break;

                var list = new List<UpgradeDef>();
                for (int i = Evt.OfferF.FirstCard; i < p.Length; i++)
                {
                    var f = p[i].Split(Proto.ItemSep);
                    if (f.Length < Evt.OfferF.CardFieldCount) continue;
                    list.Add(new UpgradeDef
                    {
                        id = f[Evt.OfferF.CardId],
                        name = Proto.Unesc(f[Evt.OfferF.CardName]),
                        desc = Proto.Unesc(f[Evt.OfferF.CardDesc]),
                        tree = Proto.Unesc(f[Evt.OfferF.CardTree]),
                        requires = Proto.Unesc(f[Evt.OfferF.CardRequires]),
                        weight = 10,
                        maxStacks = 99
                    });
                }

                if (progression == null) progression = Object.FindAnyObjectByType<PlayerProgression>();
                if (progression != null && list.Count > 0)
                {
                    progression.ShowServerOffer(list);
                    Debug.Log($"[NetMatch] 收到 {list.Count} 张强化卡，等玩家按 1/2/3");
                }
                break;
            }

            case Evt.Card:
            {
                // CARD <球> <层数> <卡 id> <名字（空格用 + 替）>
                if (p.Length < Evt.CardF.MinLen) break;
                Proto.TryInt(p[Evt.CardF.Ball], out var ballId);
                Proto.TryInt(p[Evt.CardF.Stack], out var stack);
                string cardId = p[Evt.CardF.CardId];

                // 所有球都要记吸取半径倍率（包括 AI/其他玩家），本地吸附动画才能和服务端一致。
                var cv = GetView(ballId);
                if (cv != null)
                {
                    var cfg = MatchFlow.Instance != null ? MatchFlow.Instance.Config : null;
                    if (cfg != null && cfg.upgrades != null && cfg.upgrades.cards != null)
                    {
                        for (int ci = 0; ci < cfg.upgrades.cards.Length; ci++)
                        {
                            var card = cfg.upgrades.cards[ci];
                            if (card == null || card.id != cardId || card.effects == null) continue;
                            for (int ei = 0; ei < card.effects.Length; ei++)
                            {
                                var ef = card.effects[ei];
                                if(ef!=null && ef.stat=="DashCooldown") cv.dashFactor+=ef.value;
                                if (ef != null && ef.stat == "PickupRadius") cv.pickupMul += ef.value;
                            }
                            break;
                        }
                    }
                }

                string name = Proto.Unesc(p[Evt.CardF.Name]);
                if(cv!=null) {
                    cv.toast="获得  "+name+"   ×"+stack;
                    cv.toastUntil=Time.unscaledTime+3.2f;
                }
                if(IsSpectating || ballId!=myBallId) break;
                if (progression != null && cv != null)
                    progression.ConfirmServerCard(cardId, cv.t);
                Sfx.PlayCardPick();
                Debug.Log($"[NetMatch] 服务器抽卡：{name} 第 {stack} 层");
                break;
            }

            case Evt.Pend:
            {
                // PEND <球> <还剩几次待选>
                if (IsSpectating || p.Length < Evt.PendF.MinLen) break;
                if (!Proto.TryInt(p[Evt.PendF.Ball], out var bid) || bid != myBallId) break;
                Proto.TryInt(p[Evt.PendF.Count], out var pend);
                if (progression == null) progression = Object.FindAnyObjectByType<PlayerProgression>();
                if (progression != null) progression.pendingChoices = Mathf.Max(0, pend);
                break;
            }

            case Evt.Orb:
            {
                if (p.Length < Evt.OrbF.MinLen) break;
                Proto.TryInt(p[Evt.OrbF.Ball], out var eaterId);
                Proto.TryInt(p[Evt.OrbF.OrbId], out var eatenOrbId);

                var eater = GetView(eaterId);
                Vector3 to = eater != null && eater.t != null
                    ? eater.t.position + Vector3.up * 0.45f
                    : Vector3.zero;

                Proto.TryNum(p[Evt.OrbF.Xp], out var value);
                bool big = value >= (MatchFlow.Instance?.Config?.xp?.bigXpMin ?? 4f);
                if (orbViews.TryGetValue(eatenOrbId, out var ov) && ov != null)
                {
                    big = ov.big;
                    ov.Absorb(eater?.t, to);
                }
                else if (eater != null && eater.t != null)
                {
                    // 两次快照之间刷出又被吃掉的珠子也有反馈。
                    ExperienceArt.Collect(to, big);
                }
                if (eaterId == myBallId) Sfx.PlayPickup(to, big ? 1f : .6f);
                break;
            }

            case Evt.Warn:
            {
                if (p.Length < Evt.WarnF.MinLen) break;
                if(!warning){warning=true;nextChange=-1;waveCount++;}
                if (Proto.TryInt(p[Evt.WarnF.Chunk], out var ci) && chunks.TryGetValue(ci, out var ch) && ch != null)
                    ch.Warn(MatchFlow.Instance?.Config?.collapse?.warnSeconds ?? 3f);
                break;
            }

            case Evt.Drop:
            {
                if (p.Length < Evt.DropF.MinLen) break;
                if (Proto.TryInt(p[Evt.DropF.Chunk], out var ci))
                {
                    dropCount++;
                    if(warning){warning=false;nextChange=-1;}
                    if (chunks.TryGetValue(ci, out var ch) && ch != null)
                    {
                        ch.Collapse(3.5f, 4f);
                        if(ch.surface) Sfx.PlayWarn(ch.transform.position);
                    }
                    if (minimap != null) minimap.MarkCollapsed(ci % mapCols, ci / mapCols);
                }
                break;
            }

            case Evt.Left:
            {
                if (p.Length < Evt.LeftF.MinLen) break;
                if (Proto.TryInt(p[Evt.LeftF.Ball], out var leftId))
                {
                    var v = GetView(leftId);
                    if (v != null && v.t != null) v.t.gameObject.SetActive(false);
                    if (v != null) v.alive = false;
                    if(IsSpectating && spectateId==leftId) CycleSpectate(1);
                }
                break;
            }

            case Evt.End:
            {
                if (p.Length >= Evt.EndF.MinLen)
                {
                    var winner = Proto.Unesc(p[Evt.EndF.Winner]);
                    FloatingText.Spawn(Vector3.zero, "胜者：" + winner, Color.white);
                }
                break;
            }
        }
    }

    /// <summary>
    /// 自己阵亡 → 进入观战：相机切到最近的活球，底部出现观战条，
    /// 血条/冲刺条改为显示「被观战者」的数据（PlayerHUD.Rebind）。
    /// </summary>
    void EnterSpectate(View dead)
    {
        if (IsSpectating) return;
        IsSpectating = true;
        if(progression != null) progression.CloseOfferOnDeath();
        var rogue=Object.FindAnyObjectByType<RogueHUD>(FindObjectsInactive.Include);
        if(rogue) rogue.HideOffer();
        spectateId = -1;

        // 优先观战离尸体最近的那个（观战的第一眼和自己死的位置有关，更好认）
        View best = null;
        float bestD = float.MaxValue;
        Vector3 from = dead != null && dead.t != null ? dead.t.position : Vector3.zero;
        foreach (var v in views)
        {
            if (v == dead || !v.alive || v.t == null) continue;
            float d = Vector3.Distance(from, v.t.position);
            if (d < bestD) { bestD = d; best = v; }
        }

        BuildSpectateHud();
        if (best != null) SetSpectateTarget(best, snap: true);
        else RefreshSpectateHud();

        Debug.Log("[NetMatch] 阵亡 → 观战" + (best != null ? " " + (best.id + 1) + " 号球" : "（场上没活球了）"));
    }

    void SetSpectateTarget(View v, bool snap)
    {
        if (v == null) return;
        spectateId = v.id;

        var cam = Object.FindAnyObjectByType<CameraFollow>();
        if (cam != null) cam.Follow(v.t, snap);

        // 血条 / 冲刺条跟着换人：观战时看到的是被观战者的血量，而不是自己的 0/60
        if (playerHud == null) playerHud = Object.FindAnyObjectByType<PlayerHUD>();
        if (playerHud != null && v.health != null) playerHud.Rebind(v.health);

        ApplyXpHud(v);
        RefreshSpectateHud();
        RefreshSpectateMinimap();
    }

    /// <summary>
    /// 观战时小地图主圆点跟被观战者走（以前一直指着自己阵亡位置），
    /// 其余存活玩家用更小的彩色图标标出来；退出观战后恢复成自己的球。
    /// </summary>
    void RefreshSpectateMinimap()
    {
        if (minimap == null) minimap = Object.FindAnyObjectByType<Minimap>();
        if (minimap == null) return;

        if (!IsSpectating)
        {
            var me = GetView(myBallId);
            if (me != null && me.t != null) minimap.player = me.t;
            minimap.SetOtherMarkers(null, null);
            return;
        }

        var target = GetView(spectateId);
        if (target != null && target.t != null) minimap.player = target.t;

        minimapTargets.Clear();
        minimapColors.Clear();
        for (int i = 0; i < views.Count; i++)
        {
            var v = views[i];
            if (v == null || !v.alive || v.t == null || v.id == spectateId) continue;
            minimapTargets.Add(v.t);
            minimapColors.Add(v.health != null ? v.health.skinColor : Color.white);
        }
        minimap.SetOtherMarkers(minimapTargets, minimapColors);
    }

    /// <summary>
    /// 观战时经验条也换成被观战者的（否则屏幕上挂着一个「自己已经死了」的 Lv1 0/25，纯粹是干扰）。
    /// 只借本地经验池对象当显示容器，数值全部来自快照；退出观战后下一个快照会把我自己的值写回来。
    /// </summary>
    void ApplyXpHud(View v)
    {
        if (v == null) return;
        if (progression == null) progression = Object.FindAnyObjectByType<PlayerProgression>();
        if (progression == null) return;

        progression.serverDriven = true;
        progression.serverLevel = v.level;
        progression.serverXpNeed = Mathf.Max(1f, v.xpNeed);
        if (progression.pool != null) progression.pool.xp = v.xp;
    }

    /// <summary>在所有活球之间循环（dir = +1 下一个 / -1 上一个）</summary>
    void CycleSpectate(int dir)
    {
        var live = new List<View>();
        for (int i = 0; i < views.Count; i++)
            if (views[i].alive && views[i].t != null) live.Add(views[i]);

        if (live.Count == 0) return;

        int idx = live.FindIndex(x => x.id == spectateId);
        idx = idx < 0 ? 0 : (idx + dir + live.Count) % live.Count;
        SetSpectateTarget(live[idx], snap: true);
    }

    /// <summary>观战目标死了 / 换人后刷新底部文字</summary>
    void RefreshSpectateHud()
    {
        if (spectateRoot == null) return;

        var v = GetView(spectateId);
        if (v == null || !v.alive)
        {
            spectateTitle.text = "观战中";
            spectateTitle.color = new Color(0.85f, 0.9f, 1f, 1f);
            return;
        }

        string nm = session != null ? session.GetBallName(v.id) : ((v.id + 1) + " 号球");
        spectateTitle.text = "观战中 · " + nm;
        if(spectateHint!=null) {
            bool fresh=Time.unscaledTime<v.toastUntil;
            spectateHint.text=fresh ? v.toast+"      ← → 切换" : "← →  或  A / D   切换观战目标        ESC   退出对局";
            spectateHint.color=fresh ? new Color(1,.8f,.34f) : HudTheme.TextMuted;
        }
        spectateTitle.color = v.health != null
            ? Color.Lerp(v.health.skinColor, Color.white, 0.45f)
            : new Color(0.85f, 0.9f, 1f, 1f);
    }

    /// <summary>底部观战条：一行「观战中 · N 号球」+ 一行键位提示</summary>
    void BuildSpectateHud()
    {
        if (spectateRoot != null)
        {
            spectateRoot.gameObject.SetActive(true);
            RefreshSpectateHud();
            return;
        }

        var canvas = RogueBootstrap.HudCanvas();
        if (canvas == null) return;

        var go = new GameObject("SpectateHud", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(canvas.transform, false);

        spectateRoot = go.GetComponent<RectTransform>();
        spectateRoot.anchorMin = new Vector2(0.5f, 0f);
        spectateRoot.anchorMax = new Vector2(0.5f, 0f);
        spectateRoot.pivot = new Vector2(0.5f, 0f);
        spectateRoot.anchoredPosition = new Vector2(0f, 54f);
        spectateRoot.sizeDelta = new Vector2(640f, 96f);

        var img = go.GetComponent<Image>();
        var sprite = UiArt.Panel(64, 16);
        if (sprite != null) { img.sprite = sprite; img.type = Image.Type.Sliced; }
        img.color = HudTheme.Panel;
        img.raycastTarget = false;

        HudTheme.AddFrame(go.transform, "SpectateFrame", 0f, HudTheme.Frame, 16, 2);

        spectateTitle = UiKit.Label(spectateRoot, "观战中", 30, Color.white);
        var trt = spectateTitle.rectTransform;
        trt.anchorMin = new Vector2(0f, 1f);
        trt.anchorMax = new Vector2(0f, 1f);
        trt.pivot = new Vector2(0f, 1f);
        trt.anchoredPosition = new Vector2(24f, -12f);
        trt.sizeDelta = new Vector2(600f, 40f);
        spectateTitle.alignment = TextAnchor.MiddleLeft;
        HudTheme.OutlineText(spectateTitle, 2f);

        spectateHint = UiKit.Label(spectateRoot, "← →（或 A / D）切换观战目标   ·   ESC 退出对局", 18,
                                   HudTheme.TextMuted);
        var hrt = spectateHint.rectTransform;
        hrt.anchorMin = new Vector2(0f, 0f);
        hrt.anchorMax = new Vector2(0f, 0f);
        hrt.pivot = new Vector2(0f, 0f);
        hrt.anchoredPosition = new Vector2(24f, 12f);
        hrt.sizeDelta = new Vector2(600f, 26f);
        spectateHint.alignment = TextAnchor.MiddleLeft;
        HudTheme.OutlineText(spectateHint, 1.4f);

        RefreshSpectateHud();
    }

    /// <summary>结算 / 回标题页时收起观战条</summary>
    public void HideSpectateHud()
    {
        if (spectateRoot != null) spectateRoot.gameObject.SetActive(false);
    }

    void ExitSpectate()
    {
        IsSpectating = false;
        spectateId = -1;
        HideSpectateHud();

        var me = GetView(myBallId);
        if (playerHud != null && me != null && me.health != null) playerHud.Rebind(me.health);
        var cam = Object.FindAnyObjectByType<CameraFollow>();
        if (cam != null && me != null) cam.target = me.t;
        RefreshSpectateMinimap();
    }

    // ------------------------------------------------------------------ 经验点
    void HandleOrbs(string body)
    {
        // body: "<count> <id,x,y,z,big>|<...>"
        int sp = body.IndexOf(' ');
        if (sp <= 0) return;

        var alive = new HashSet<int>();
        orbStacks.Clear();
        var focus = GetView(IsSpectating ? spectateId : myBallId);
        var parts = body.Substring(sp + 1).Split(Proto.ItemSep);

        for (int i = 0; i < parts.Length; i++)
        {
            // 经验点的字段顺序同样由共享的 OrbSnapCodec 决定，客户端不再手写 f[0..4]
            if (!OrbSnapCodec.TryRead(parts[i].Split(Proto.ValueSep), out var o)) continue;

            var pos = new Vector3(o.x, o.y, o.z);
            // Keep the authoritative list on the server. Only animate local pickups.
            if(focus!=null && focus.hasState && (focus.Latest-pos).sqrMagnitude>42*42)continue;
            alive.Add(o.id);

            if (!orbViews.TryGetValue(o.id, out var v) || v == null)
                orbViews[o.id] = v = OrbView.Spawn(transform, o.id, o.big, pos);

            orbStacks.TryGetValue(pos, out int slot);
            orbStacks[pos] = slot + 1;
            v.SetServerPos(pos, slot);
        }

        foreach (int id in alive)
        {
            var v = orbViews[id];
            v.Arrange(orbStacks[v.ServerPos]);
        }
        lastServerOrbCount = alive.Count;

        // 服务器那边已经没了：这个 id 不会再回来（服务器 NextOrbId 单调递增），收尾交给 OrbView 自己播。
        //
        // 【第 43 轮修】这里原来有个 `if (orbViews.Count > alive.Count)` —— 数量相等或更少时
        // 整段差集**直接跳过**。场上一直在增减，一旦"删了几个又加回来几个"把数量打平，
        // 被服务器删掉的球就永远留在客户端、再也吸不动 —— 就是玩家看到的「假经验球」。
        // 差集是 O(n) 且 0.5 秒才跑一次，没必要省这个判断。
        {
            var dead = new List<int>();
            foreach (var kv in orbViews) if (!alive.Contains(kv.Key)) dead.Add(kv.Key);
            foreach (var id in dead)
            {
                if (orbViews.TryGetValue(id, out var v) && v != null) v.Expire();
                orbViews.Remove(id);   // 摘掉引用；Expire 的动画由 OrbView 自己的 Update 播完并自毁
            }
        }
    }

    /// <summary>
    /// 每帧推进经验点：一次遍历找出所有活球位置，交给每个 OrbView 自己算磁吸。
    /// 放在这里而不是塞进每个 OrbView 的 Update，是因为「最近的那个球」要统一找，
    /// 260 个点各自遍历一遍球列表没必要。
    /// </summary>
    void StepOrbs(float dt)
    {
        if (orbViews.Count == 0) return;

        orbBallPositions.Clear();
        orbBallPickupMuls.Clear();
        for (int i = 0; i < views.Count; i++)
        {
            var v = views[i];
            if (v == null || !v.alive || v.t == null) continue;
            orbBallPositions.Add(v.t.position);
            orbBallPickupMuls.Add(v.pickupMul);
        }

        List<int> gone = null;
        foreach (var kv in orbViews)
        {
            var v = kv.Value;
            if (v == null)
            {
                if (gone == null) gone = new List<int>();
                gone.Add(kv.Key);
                continue;
            }
            v.Step(dt, orbBallPositions, orbBallPickupMuls, OrbMagnetRange, OrbPickupRadius);
        }
        if (gone != null) foreach (var id in gone) orbViews.Remove(id);
    }

    /// <summary>服务器用 + 代空格、- 代空串，这里还原</summary>
    static string Unescape(string s)
    {
        if (string.IsNullOrEmpty(s) || s == "-") return "";
        return s.Replace('+', ' ');
    }

    // ------------------------------------------------------------------ 每帧
    void Update()
    {
        if (!running) return;

        // 观战：左右键（或 A/D，人已经死了不冲突）切换被观战者
        if (IsSpectating)
        {
            if (Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.D)) CycleSpectate(1);
            else if (Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.A)) CycleSpectate(-1);
        }

        // 所有球共用一条播放时间轴，切换观战目标时不重新缓冲。
        AdvancePlayback();
        for (int i = 0; i < views.Count; i++)
        {
            var v = views[i];
            if (v.t && v.hasState) v.t.position = v.Sample(playbackTick);
        }

        // 经验点：磁吸推进 + 冒出/吸收动画。位置流 0.5 秒一次，连续感全靠这一层补。
        StepOrbs(Time.unscaledDeltaTime);

        // 经验点数量核对：客户端实际持有 vs 本地可见范围内。
        // 两者持续不一致 = 有「假经验球」残留（第 43 轮那个差集被跳过的 bug 就是这么暴露的）。
        // 10 秒一条，正常对局日志量可以忽略。
        orbLogTimer += Time.unscaledDeltaTime;
        if (orbLogTimer >= 10f)
        {
            orbLogTimer = 0f;
            if (orbViews.Count != lastServerOrbCount)
                Debug.LogWarning($"[NetMatch] 经验点数量不一致：客户端 {orbViews.Count}，服务器 {lastServerOrbCount}（差 {orbViews.Count - lastServerOrbCount}）");
            else
                Debug.Log($"[NetMatch] 经验点 {orbViews.Count} 个（本地可见范围）");
        }
        // 冲刺条：把自己那颗的冷却写进 HUD（本地控制器在 PvP 下是停的）
        if (playerHud != null)
        {
            var mine = GetView(IsSpectating ? spectateId : myBallId);
            playerHud.DashCooldownSeconds=baseDashSeconds*Mathf.Max(.35f,mine!=null?mine.dashFactor:1f);
            playerHud.serverDashRemain = mine != null ? mine.dashRemain : 0f;
        }
        if (skillText != null)
        {
            var mine = GetView(IsSpectating ? spectateId : myBallId);
            bool show = running && mine != null && mine.skillUnlocked && mine.alive;
            if (skillBackdrop != null && skillBackdrop.gameObject.activeSelf != show)
                skillBackdrop.gameObject.SetActive(show);
            if (skillText.gameObject.activeSelf != show) skillText.gameObject.SetActive(show);
            if (show)
            {
                if (mine.skillRemain <= 0.001f)
                {
                    skillText.text = "R 震地冲击 · 就绪";
                    skillText.color = HudTheme.Good;
                }
                else
                {
                    skillText.text = "R 震地冲击 · " + (mine.skillRemain * skillCooldownSeconds).ToString("F1") + "s";
                    skillText.color = HudTheme.TextMuted;
                }
            }
        }

        logTimer += Time.unscaledDeltaTime;        if (logTimer >= 5f && snapLogCount < 3)
        {
            logTimer = 0f;
            var me2 = GetView(myBallId);
            snapLogCount++;
            Debug.Log($"[NetMatch] 已收 {snapCount} 帧快照，我是 {myBallId} 号，位置 {(me2 != null && me2.t != null ? me2.t.position.ToString("F1") : "?")}");
        }

        // 2) 输入 30 Hz
        inputTimer -= Time.unscaledDeltaTime;
        if (!IsSpectating && inputTimer <= 0f)
        {
            inputTimer = 1f / 30f;

            float h = Input.GetAxisRaw("Horizontal");
            float vv = Input.GetAxisRaw("Vertical");

            var cam = Camera.main;
            Vector3 forward = Vector3.forward, right = Vector3.right;
            if (cam != null)
            {
                forward = cam.transform.forward; forward.y = 0f; forward.Normalize();
                right = cam.transform.right; right.y = 0f; right.Normalize();
            }

            var move = forward * vv + right * h;
            if (move.sqrMagnitude > 1f) move.Normalize();
            lastMove = move;
            lastYaw = Mathf.Atan2(move.x, move.z);

            byte buttons = 0;
            if (Input.GetKey(KeyCode.Space)) buttons |= 1;
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) buttons |= 2;
            if (Input.GetKey(KeyCode.R)) buttons |= 4;   // R：主动技能（需终局卡解锁）

            session?.SendInput(lastMove, lastYaw, buttons);
        }
    }

    /// <summary>把每个球名牌投影到屏幕空间（世界坐标 → 屏幕 → Canvas 局部坐标）</summary>
    void LateUpdate()
    {
        if (!running || nameTagCanvasRect == null || nameTags.Count == 0) return;
        var cam = Camera.main;
        if (cam == null) return;

        for (int i = 0; i < views.Count; i++)
        {
            var v = views[i];
            if (v == null || !nameTags.TryGetValue(v.id, out var tag) || tag == null) continue;

            bool show = v.alive && v.t != null && v.t.gameObject.activeInHierarchy;
            if (show)
            {
                Vector3 world = v.t.position + Vector3.up * (1.2f + v.radius * 1.6f);
                Vector3 sp = cam.WorldToScreenPoint(world);
                if (sp.z <= 0.01f) show = false;
                else
                {
                    if (RectTransformUtility.ScreenPointToLocalPointInRectangle(nameTagCanvasRect, sp, null, out var lp))
                        tag.rectTransform.anchoredPosition = lp;
                    else show = false;
                }
            }
            if (tag.gameObject.activeSelf != show) tag.gameObject.SetActive(show);
        }
    }
}
