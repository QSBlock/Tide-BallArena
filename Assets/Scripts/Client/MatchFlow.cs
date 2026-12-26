using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// 一局的流程：收到服务器 START(seed) → 重载场景 → 按 seed 重建地图 → 应用配置 → 摆球 → 开打
///   → 本地判定胜出并上报 → 服务器 END（10 秒）→ 自动退出客户端。
///
/// 为什么重载场景：场景里的球/经验点/HUD 是烘焙好的状态，重载能把血量、冷却、经验、碎片全部复位，
/// 比写一堆 Revive() 干净。地图则在重载后按 seed 重建（烘焙的那张只是占位）。
/// </summary>
public sealed class MatchFlow : MonoBehaviour
{
    public static MatchFlow Instance { get; private set; }

    public bool InMatch { get; private set; }
    public ClientConfig Config { get; private set; }

    SessionClient session;
    int pendingSeed;
    bool reloadPending;
    bool reported;
    float exitTimer = -1f;
    float localFallback = -1f;
    Canvas overlay;
    Text overlayText;
    Image overlayDim;
    bool endedAsWinner;
    string lastWinnerName = "";
    float deathHintTimer = -1f;

    // PvP（服务器权威）
    bool pvpMode;
    byte[] mapBlob;
    float pvpWaitTimer;

    void Awake()
    {
        Instance = this;
        BuildOverlay();
    }

    // ------------------------------------------------------------------ 开局
    public void BeginMatch(int seed, ClientConfig cfg, SessionClient s)
    {
        Config = cfg;
        session = s;
        pendingSeed = seed == 0 ? System.Environment.TickCount : seed;
        reported = false;
        exitTimer = -1f;
        localFallback = -1f;

        Log($"服务器开局：seed={pendingSeed} 地图={cfg.MapSummary()} 崩塌={cfg.CollapseSummary()}");

        // 服务器权威模式：等它把地图发过来，再按服务器数据建图
        if (s != null && s.Authoritative)
        {
            pvpMode = true;
            mapBlob = null;
            pvpWaitTimer = 6f;
            session.OnMapReady -= HandleMapReady;
            session.OnMapReady += HandleMapReady;
            ShowOverlay("正在接收服务器地图…", 0f);
            Log("PvP：等待服务器地图数据");
            return;
        }

        pvpMode = false;
        Time.timeScale = 0f;
        reloadPending = true;
        SceneManager.sceneLoaded -= HandleSceneLoaded;
        SceneManager.sceneLoaded += HandleSceneLoaded;
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
    }

    void HandleMapReady(byte[] blob)
    {
        session.OnMapReady -= HandleMapReady;
        mapBlob = blob;
        Log($"PvP：地图数据就绪 {blob.Length} 字节");
        StartCoroutine(PvpBootRoutine());
    }

    IEnumerator PvpBootRoutine()
    {
        Time.timeScale = 0f;
        reloadPending = true;
        SceneManager.sceneLoaded -= HandlePvpSceneLoaded;
        SceneManager.sceneLoaded += HandlePvpSceneLoaded;
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
        yield break;
    }

    void HandlePvpSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        SceneManager.sceneLoaded -= HandlePvpSceneLoaded;
        StartCoroutine(PvpSceneRoutine());
    }

    IEnumerator PvpSceneRoutine()
    {
        Time.timeScale = 0f;
        yield return null;

        // 本地资源包可能还在异步加载 / 玩家刚在菜单里换了包：建世界前先补齐
        var packRt = PackRuntime.Instance;
        if (packRt != null) yield return packRt.PrepareForWorld();

        ApplyRemoteArtStyle();
        ApplyPresentation(Config);

        try
        {
            var old = GameObject.Find("Map_Root");
            if (old != null) DestroyImmediate(old);

            var chunks = MapGenerator.BuildFromData(mapBlob, null);
            Log($"PvP 建图：{chunks?.Count ?? 0} 区块（服务器数据）");

            var mini = Object.FindAnyObjectByType<Minimap>();
            if (mini != null) mini.Rebind();
        }
        catch (System.Exception e)
        {
            Log("PvP 建图异常：" + e);
        }

        // 接管：球位置由快照驱动
        var net = gameObject.GetComponent<NetMatch>();
        if (net == null) net = gameObject.AddComponent<NetMatch>();
        net.Begin(session, session.MyBallId, session.BallCount);

        HideOverlay();
        Time.timeScale = 1f;
        InMatch = true;
        Log("PvP 对局开始");
    }

    void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        SceneManager.sceneLoaded -= HandleSceneLoaded;
        if (!reloadPending) return;
        StartCoroutine(BootMatchRoutine());
    }

    IEnumerator BootMatchRoutine()
    {
        Time.timeScale = 0f;
        yield return null;          // 等一帧，让场景里的 Start 跑完

        // 本地资源包可能还在异步加载 / 玩家刚在菜单里换了包：建世界前先补齐
        var packRt = PackRuntime.Instance;
        if (packRt != null) yield return packRt.PrepareForWorld();

        // 资源包里的 pack.json 可以指定风格：重建地图前切过去，材质才会按新风格生成
        ApplyRemoteArtStyle();

        ApplyConfig(Config);

        // ---- 按 seed 重建地图 -------------------------------------------------
        bool mapOk = false;
        try
        {
            var old = GameObject.Find("Map_Root");
            if (old != null) DestroyImmediate(old);

            MapGenerator.SetSize(Config.map.cols);

            var rng = new System.Random(pendingSeed);
            var chunks = MapGenerator.Build(pendingSeed, null);
            mapOk = chunks != null && chunks.Count > 0;
            Log($"地图重建{(mapOk ? "成功" : "失败")}：{chunks?.Count ?? 0} 区块，seed={pendingSeed}");

            var collapse = Object.FindAnyObjectByType<MapCollapse>();
            if (collapse != null)
            {
                ApplyCollapse(collapse);
                collapse.Restart();
            }

            var mini = Object.FindAnyObjectByType<Minimap>();
            if (mini != null) mini.Rebind();
        }
        catch (System.Exception e)
        {
            Log("地图重建异常：" + e);
        }

        // ---- 摆球（重建失败就沿用原位置）--------------------------------------
        try { LayoutBalls(); }
        catch (System.Exception e) { Log("摆球异常：" + e.Message); }

        // ---- 经验点重撒 -------------------------------------------------------
        try
        {
            var spawner = Object.FindAnyObjectByType<XpOrbSpawner>();
            if (spawner != null && Config.xp != null && Config.xp.enabled) spawner.ResetAndSeed();
        }
        catch (System.Exception e) { Log("经验点重置异常：" + e.Message); }

        // ---- 相机 / 环境 ------------------------------------------------------
        ApplyCamera();

        Time.timeScale = 1f;
        InMatch = true;
        localFallback = -1f;
        Log("对局开始");
    }

    // ------------------------------------------------------------------ 配置应用
    /// <summary>
    /// 资源包指定了 artStyle 就切过去（toon / neon）。
    /// 材质是重建地图时按 ArenaArt.Style 烘出来的，所以必须在 MapGenerator.Build 之前切。
    /// </summary>
    void ApplyRemoteArtStyle()
    {
        var style = RemoteAssets.HasPack ? RemoteAssets.LoadedStyle : "";
        if (string.IsNullOrEmpty(style)) return;

        var target = style.Equals("neon", System.StringComparison.OrdinalIgnoreCase)
            ? ArenaArt.ArenaStyle.Neon
            : ArenaArt.ArenaStyle.Toon;

        if (ArenaArt.Style != target)
        {
            // 走 SetStyle 而不是直接写字段：它会清 VfxLibrary 缓存并广播，
            // 已建好的天空盒/雾/后处理才跟着换，否则就又是「一半新一半旧」的混搭。
            ArenaArt.SetStyle(target);
            Log($"美术风格切换为 {target}（资源包 {RemoteAssets.LoadedPack}）");
        }
    }

    void ApplyConfig(ClientConfig c)
    {
        if (c == null) return;

        ClientSettings.MasterVolume = Mathf.Clamp01(c.presentation.masterVolume);
        ClientSettings.MusicVolume = Mathf.Clamp01(c.presentation.musicVolume);
        ClientSettings.SfxVolume = Mathf.Clamp01(c.presentation.sfxVolume);
        ClientSettings.ApplyAudio();

        // 球
        var cfgB = c.ball;
        foreach (var pc in Object.FindObjectsByType<PlayerController>(FindObjectsSortMode.None))
        {
            if (pc == null) continue;
            pc.moveForce = cfgB.moveForce;
            pc.maxSpeed = cfgB.maxSpeed;
            pc.moveDrag = cfgB.moveDrag;
            pc.jumpForce = cfgB.jumpForce;
            pc.hoverDuration = cfgB.hoverDuration;
            pc.hoverGravityScale = cfgB.hoverGravityScale;
            pc.slamSpeed = cfgB.slamSpeed;
            pc.slamGravityScale = cfgB.slamGravityScale;
            pc.slamMaxDamage = cfgB.slamMaxDamage;
            pc.slamMaxFallHeight = cfgB.slamMaxFallHeight;
            pc.damageExponent = cfgB.damageExponent;
            pc.slamRecovery = cfgB.slamRecovery;
            pc.slamRadius = cfgB.slamRadius;
            pc.slamExpandSpeed = cfgB.slamExpandSpeed;
            pc.slamEdgeDamage = cfgB.slamEdgeDamage;
            pc.slamFalloffExponent = cfgB.slamFalloffExponent;
            pc.knockbackForce = cfgB.knockbackForce;
            pc.slamHeightTolerance = cfgB.slamHeightTolerance;
            pc.dashSpeed = cfgB.dashSpeed;
            pc.dashDuration = cfgB.dashDuration;
            pc.dashCooldown = cfgB.dashCooldown;
        }

        // 血 / 击杀归属窗口
        foreach (var h in Object.FindObjectsByType<Health>(FindObjectsSortMode.None))
        {
            if (h == null) continue;
            h.maxHealth = cfgB.maxHealth;
            h.killCreditWindow = c.xp.terrainKillWindowSeconds;
            h.SetMaxHealth(cfgB.maxHealth, true);
        }

        // 碰撞攻击
        var ct = c.contact;
        foreach (var ca in Object.FindObjectsByType<ContactAttack>(FindObjectsSortMode.None))
        {
            if (ca == null) continue;
            ca.minContactDamage = ct.minDamage;
            ca.maxContactDamage = ct.maxDamage;
            ca.minSpeed = ct.minSpeed;
            ca.fullSpeed = ct.fullSpeed;
            ca.cooldown = ct.cooldown;
            ca.minKnockbackDistance = ct.minKnockback;
            ca.maxKnockbackDistance = ct.maxKnockback;
            ca.staggerTime = ct.staggerTime;
        }

        // AI
        var ai = c.ai;
        foreach (var e in Object.FindObjectsByType<EnemyAI>(FindObjectsSortMode.None))
        {
            if (e == null) continue;
            e.moveForce = ai.moveForce;
            e.maxSpeed = ai.maxSpeed;
            e.moveDrag = ai.moveDrag;
            e.attackRange = ai.attackRange;
            e.attackCooldown = ai.attackCooldown;
            e.jumpForce = ai.jumpForce;
            e.slamSpeed = ai.slamSpeed;
            e.slamDamage = ai.slamDamage;
            e.threatRadius = ai.threatRadius;
            e.dodgeSpeedMul = ai.dodgeSpeedMul;
            e.avoidVoid = ai.avoidVoid;
            e.jumpOverWalls = ai.jumpOverWalls;
        }

        // 经验
        var xp = c.xp;

        // 经验点的表现层要复刻服务器的磁吸运动（ORBS 0.5 秒才一帧，位置流太粗），
        // 参数从配置来，保证两端用的是同一组数字。
        NetMatch.OrbMagnetRange = xp.magnetRange;
        NetMatch.OrbPickupRadius = xp.pickupRadius;
        foreach (var p in Object.FindObjectsByType<XpPool>(FindObjectsSortMode.None))
        {
            if (p == null) continue;
            p.pickupRadius = p.gameObject.name == "Player" ? xp.pickupRadius : xp.pickupRadiusBot;
            p.killTransferRatio = xp.killTransferRatio;
        }
        var spawner = Object.FindAnyObjectByType<XpOrbSpawner>();
        if (spawner != null)
        {
            spawner.interval = xp.spawnIntervalSeconds;
            spawner.countPerSpawn = xp.spawnPerTick;
            spawner.maxOrbs = xp.maxOrbs;
            spawner.initialBurst = xp.initialBurst;
            spawner.orbLifetime = xp.lifetimeSeconds;
            spawner.magnetRange = xp.magnetRange;
            spawner.normalXpMin = xp.normalXpMin;
            spawner.normalXpMax = xp.normalXpMax;
            spawner.bigChance = xp.bigChance;
            spawner.bigXpMin = xp.bigXpMin;
            spawner.bigXpMax = xp.bigXpMax;
            spawner.enabled = xp.enabled;
        }

        // 升级表 / 增益卡
        if (c.upgrades != null && c.upgrades.cards != null && c.upgrades.cards.Length > 0)
        {
            UpgradeDatabase.ApplyOverrides(c.upgrades.cards, xp.levelXpTable,
                                           xp.overflowStep, xp.overflowGrowth,
                                           c.upgrades.cardColorWeights);
        }
        var progression = Object.FindAnyObjectByType<PlayerProgression>();
        if (progression != null && c.upgrades != null)
            progression.cardsPerLevel = c.upgrades.cardsPerLevel;

        // 崩塌参数（Restart 时才真正生效）
        var collapse = Object.FindAnyObjectByType<MapCollapse>();
        if (collapse != null) ApplyCollapse(collapse);

        Log("配置已应用");
    }

    void ApplyCollapse(MapCollapse collapse)
    {
        var cc = Config.collapse;
        collapse.startDelay = cc.startDelaySeconds;
        collapse.autoWaveCount = cc.waves;
        collapse.autoChunksPerWave = cc.chunksPerWave;
        collapse.autoInterval = cc.intervalSeconds;
        collapse.autoWarnTime = cc.warnSeconds;
        collapse.killY = cc.killY;
        collapse.order = cc.order == "random" ? MapCollapse.Order.Random : MapCollapse.Order.EdgesInward;
        collapse.enabled = cc.enabled;

        // 逐批块数列表：服务器可选下发 waveChunks（如 40,30,20,10…）。
        // 有列表就按列表重建 waves；没有则保持空列表，由 MapCollapse 按 auto* 自动生成。
        if (cc.waveChunks != null && cc.waveChunks.Length > 0)
        {
            collapse.waves.Clear();
            for (int i = 0; i < cc.waveChunks.Length; i++)
            {
                collapse.waves.Add(new MapCollapse.WaveStep
                {
                    delayBefore = cc.intervalSeconds,
                    chunkCount = Mathf.Max(1, cc.waveChunks[i]),
                    warnTime = cc.warnSeconds
                });
            }
        }
        else
        {
            // 没有逐批列表：清空旧列表，Restart 时会按本次下发的 auto* 重新生成，
            // 否则会沿用场景里上一次（默认 13×20）的 waves，配置改了也不生效。
            collapse.waves.Clear();
        }
    }

    void ApplyCamera()
    {
        var cam = Camera.main;
        if (cam == null) return;
        cam.farClipPlane = Config.presentation.cameraFar;

        var follow = Object.FindAnyObjectByType<CameraFollow>();
        if (follow != null)
            follow.offset = new Vector3(Config.presentation.cameraOffsetX,
                                        Config.presentation.cameraOffsetY,
                                        Config.presentation.cameraOffsetZ);

        var ambient = Object.FindAnyObjectByType<AmbientFx>();
        if (ambient != null) ambient.area = MapGenerator.MapSize + 4f;
    }

    /// <summary>PvP 用：只应用表现层（音量/相机/环境），物理一律不碰 —— 物理在服务器</summary>
    void ApplyPresentation(ClientConfig c)
    {
        if (c == null) return;

        // 联机只同步表现参数。吸附动画使用当前房间的半径。
        if (c.xp != null)
        {
            NetMatch.OrbMagnetRange = c.xp.magnetRange;
            NetMatch.OrbPickupRadius = c.xp.pickupRadius;
        }

        ClientSettings.MasterVolume = Mathf.Clamp01(c.presentation.masterVolume);
        ClientSettings.MusicVolume = Mathf.Clamp01(c.presentation.musicVolume);
        ClientSettings.SfxVolume = Mathf.Clamp01(c.presentation.sfxVolume);
        ClientSettings.ApplyAudio();

        ApplyCamera();

        // PvP 也不会再走 ApplyConfig 的完整流程，但卡池颜色/前置名称仍依赖服务端 CONFIG：
        // 不在这里覆盖，UpgradeDatabase 会停留在客户端内置卡表，服务端的新卡会被误判成金色。
        if (c.upgrades != null && c.upgrades.cards != null && c.upgrades.cards.Length > 0)
        {
            var xp = c.xp ?? new XpCfg();
            UpgradeDatabase.ApplyOverrides(c.upgrades.cards, xp.levelXpTable,
                                           xp.overflowStep, xp.overflowGrowth,
                                           c.upgrades.cardColorWeights);
        }

        Log("表现层配置已应用（PvP）");
    }

    // ------------------------------------------------------------------ 摆球
    void LayoutBalls()
    {
        var rng = new System.Random(pendingSeed ^ 0x2F6B5C1D);
        var used = new List<Vector3>();
        float minDist = Mathf.Clamp(Config.map.spawnMinDistance, 8f, MapGenerator.MapSize * 0.5f);

        // 玩家先摆，AI 后摆，保证玩家不会和 AI 重叠
        var list = new List<Health>(Object.FindObjectsByType<Health>(FindObjectsSortMode.None));
        list.Sort((a, b) => (b.isPlayer ? 1 : 0).CompareTo(a.isPlayer ? 1 : 0));

        int placed = 0;
        foreach (var h in list)
        {
            if (h == null) continue;
            if (!MapGenerator.TryRandomSpawn(rng, used, minDist, out var p))
            {
                Log($"摆球失败：候选点不足（已摆 {placed}）");
                break;
            }
            p.y += 1.0f;

            var rb = h.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.position = p;
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            h.transform.position = p;
            used.Add(p);
            placed++;
        }
        Log($"摆球完成：{placed} 个球，最小间距 {minDist:F0} m");
    }

    // ------------------------------------------------------------------ 结算
    void Update()
    {
        // PvP：等地图的超时兜底（兼容不支持地图下发的旧服务器）
        if (pvpMode && !InMatch && mapBlob == null && pvpWaitTimer > 0f)
        {
            pvpWaitTimer -= Time.unscaledDeltaTime;
            if (pvpWaitTimer <= 0f)
            {
                Log("PvP：等不到服务器地图，回退本地 seed 建图");
                pvpMode = false;
                HideOverlay();
                Time.timeScale = 0f;
                reloadPending = true;
                SceneManager.sceneLoaded -= HandleSceneLoaded;
                SceneManager.sceneLoaded += HandleSceneLoaded;
                SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
            }
        }

        // 本地判定：GameManager 一旦结算就上报（只有真的赢了才报 WIN）
        if (InMatch && !reported)
        {
            var gm = Object.FindAnyObjectByType<GameManager>();
            if (gm != null && gm.matchOver)
            {
                reported = true;
                localFallback = 20f;

                if (gm.playerWon)
                {
                    Log("本地判定：玩家胜出，上报服务器");
                    session?.ReportWin();
                    ShowOverlay("胜出！等待服务器结算…", 9999f);
                }
                else
                {
                    Log($"本地判定：第 {gm.playerPlace} 名，冠军={gm.championName}");
                    session?.ReportLose();
                    ShowOverlay("本局结束 · 等待服务器结算…", 9999f);
                }
            }
        }

        // 服务器一直没回 END 的兜底
        if (localFallback > 0f)
        {
            localFallback -= Time.unscaledDeltaTime;
            if (localFallback <= 0f && InMatch)
            {
                Log("等不到服务器结算，回标题页");
                LeaveMatch();
            }
        }

        // 阵亡提示只管 2.4 秒，之后交给观战条（结算横幅走 exitTimer，不受影响）
        if (deathHintTimer > 0f)
        {
            deathHintTimer -= Time.unscaledDeltaTime;
            if (deathHintTimer <= 0f)
            {
                deathHintTimer = -1f;
                if (exitTimer <= 0f) HideOverlay();
            }
        }

        // 服务器 END 之后的倒计时：这期间玩家仍然可以自由移动（不冻 timeScale）
        if (exitTimer > 0f)
        {
            exitTimer -= Time.unscaledDeltaTime;
            RefreshResultBanner();
            if (exitTimer <= 0f) HandleServerExit();
        }
    }

    public void HandleServerEnd(string winner, float seconds)
    {
        if (!InMatch) return;

        int winnerId = session != null ? session.LastWinnerId : -1;
        bool iWon = session != null && winnerId >= 0 && winnerId == session.MyBallId;

        lastWinnerName = winner;
        endedAsWinner = iWon;

        Log($"服务器结算：胜者={winner}（#{winnerId}），我{(iWon ? "赢了" : "没赢")}，{seconds:F0} 秒后回标题页");

        exitTimer = Mathf.Max(1f, seconds);
        localFallback = -1f;
        deathHintTimer = -1f;

        // 结算了就收掉观战条，屏幕留给结果横幅
        if (NetMatch.Instance != null) NetMatch.Instance.HideSpectateHud();

        // 关键：结算这 10 秒玩家还能自由移动，绝对不能冻 timeScale
        Time.timeScale = 1f;

        ShowOverlay("", exitTimer, dim: false);
        RefreshResultBanner();
    }

    /// <summary>结算横幅：赢了大字金色，输了常规白字；都带剩余秒数</summary>
    void RefreshResultBanner()
    {
        if (overlayText == null) return;

        int left = Mathf.CeilToInt(Mathf.Max(0f, exitTimer));
        if (endedAsWinner)
        {
            overlayText.fontSize = 78;
            overlayText.color = new Color(1f, 0.86f, 0.28f, 1f);
            overlayText.text = "你赢了！\n将在 " + left + " 秒后回到标题页";
        }
        else
        {
            overlayText.fontSize = 52;
            overlayText.color = new Color(0.92f, 0.95f, 1f, 1f);
            overlayText.text = "本局结束 · 胜者：" + lastWinnerName +
                               "\n将在 " + left + " 秒后回到标题页";
        }
    }

    public void HandleServerExit()
    {
        // 对局结束不再杀进程：回标题页（玩家可以重新连服务器再来一局）
        Log("结算结束 → 回标题页");
        CloseSessionToTitle();
    }

    /// <summary>回标题页：停掉对局、解冻场景、把主菜单切回首页</summary>
    public void ReturnToTitle()
    {
        StopAllCoroutines();
        if (session != null) session.OnMapReady -= HandleMapReady;
        Config = null;
        pvpWaitTimer = 0f;
        deathHintTimer = -1f;
        lastWinnerName = "";
        GetComponent<PauseMenu>()?.ClosePanel();
        InMatch = false;
        exitTimer = -1f;
        localFallback = -1f;
        reported = false;
        endedAsWinner = false;
        pvpMode = false;
        mapBlob = null;
        reloadPending = false;
        SceneManager.sceneLoaded -= HandleSceneLoaded;
        SceneManager.sceneLoaded -= HandlePvpSceneLoaded;

        HideOverlay();
        Time.timeScale = 0f;

        // 停掉对局渲染：否则回标题页后 NetMatch 还在收快照、还在改球的位置，
        // 而且下一局 Begin 会重复订阅事件（每次快照被处理多遍）。
        var net = GetComponent<NetMatch>();
        if (net != null) net.Stop();

        // 注意必须用 Show(bool) —— Show(Page) 只切换首页/设置/连接三个子页，
        // 不会把主菜单整块画布 SetActive(true)。进对局时 Show(false) 关掉了画布，
        // 这里若只调 Show(Page.Home)，画布仍是隐藏的，画面停在游戏里。
        var root = ClientRoot.Instance;
        if (root != null && root.Menu != null) root.Menu.Show(true);
    }

    /// <summary>
    /// 退出对局 → 回标题页。**不是**关客户端。
    /// 会给服务器发 LEAVE，让它把这个玩家的球从场上拿走（否则会留一个不动的僵尸球）。
    /// </summary>
    public void LeaveMatch()
    {
        if (InMatch) session?.SendLeave();
        CloseSessionToTitle();
    }

    // SendLeave 使用 AutoFlush，服务端也会处理断线。不要用延时协程关闭可能已经重连的新会话。
    void CloseSessionToTitle()
    {
        ReturnToTitle();
        if (session == null || session.state == SessionClient.State.Idle || session.state == SessionClient.State.Closed) return;
        var menu = ClientRoot.Instance?.Menu;
        if (menu != null) menu.keepPageOnDisconnect = true;
        session.Disconnect();
    }

    /// <summary>
    /// 阵亡提示（PvP 里本地没有 GameManager，死亡全靠服务器 DIE 事件）。
    ///
    /// 以前是常驻的全屏压暗 + 居中大字，把观战画面挡死了。现在改成 2.4 秒的轻提示，
    /// 之后交给 NetMatch 的观战条（相机已经切到被观战者身上了）。
    /// </summary>
    public void ShowDeathHint(string text)
    {
        ShowOverlay(text, 0f, dim: false);
        if (overlayText != null)
        {
            overlayText.fontSize = 40;
            overlayText.color = new Color(1f, 0.86f, 0.38f, 1f);
            overlayText.alignment = TextAnchor.MiddleCenter;
        }
        deathHintTimer = 2.4f;
    }

    public void AbortMatch(string reason)
    {
        if (!InMatch && !pvpMode && !reloadPending && Config == null) return;
        Log("中止对局：" + reason);
        ReturnToTitle();
    }

    // ------------------------------------------------------------------ 覆盖层
    void BuildOverlay()
    {
        overlay = UiKit.CreateCanvas("MatchOverlay", UiKit.UiLayer + 10);
        overlay.transform.SetParent(transform, false);
        var rt = overlay.GetComponent<RectTransform>();
        rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;

        var bg = UiKit.Flat(rt, "Dim", new Color(0f, 0f, 0f, 0.55f), raycast: false);
        bg.rectTransform.anchorMin = Vector2.zero; bg.rectTransform.anchorMax = Vector2.one;
        bg.rectTransform.offsetMin = Vector2.zero; bg.rectTransform.offsetMax = Vector2.zero;
        overlayDim = bg;

        overlayText = UiKit.Label(rt, "", 44, Color.white);
        var trt = overlayText.rectTransform;
        trt.anchorMin = new Vector2(0.5f, 0.5f);
        trt.anchorMax = new Vector2(0.5f, 0.5f);
        trt.pivot = new Vector2(0.5f, 0.5f);
        trt.anchoredPosition = Vector2.zero;
        trt.sizeDelta = new Vector2(1400f, 320f);
        overlay.gameObject.SetActive(false);
    }

    GameObject Overlay() => overlay.gameObject;

    /// <summary>
    /// 显示全屏信息。dim = false 用于「结算那 10 秒」—— 那时玩家还要能看清场面自由移动，
    /// 只留一层很淡的压暗，不能像「等待地图」那样盖死画面。
    /// </summary>
    void ShowOverlay(string text, float remain, bool dim = true)
    {
        if (overlay == null) return;
        overlay.gameObject.SetActive(true);

        if (overlayDim != null)
        {
            var c = overlayDim.color;
            c.a = dim ? 0.55f : 0.08f;
            overlayDim.color = c;
        }

        if (overlayText != null) overlayText.text = text;
    }

    void HideOverlay()
    {
        if (overlay != null) overlay.gameObject.SetActive(false);
    }

    static void Log(string msg)
    {
        try
        {
            string dir = System.IO.Path.Combine(Application.dataPath, "..", "Logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "client_log.txt"),
                System.DateTime.Now.ToString("HH:mm:ss") + "  " + msg + "\n");
        }
        catch { }
        Debug.Log("[MatchFlow] " + msg);
    }
}
