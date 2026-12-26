using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 初始页面（连接服务器 / 设置）与连接页（地址 → 准备）。
/// 全部 UI 运行时生成，不依赖场景或预制体。
/// </summary>
public sealed class MainMenu : MonoBehaviour
{
    public enum Page { Home, Settings, Connect }

    SessionClient session;
    ClientConfig config;
    readonly List<string> packNames = new List<string>();

    /// <summary>资源包条目：本地 Packs 目录（PackStore）+ 服务器列表，同一列表里用 label 标来源</summary>
    sealed class PackPick
    {
        public string id = "";
        public string label = "";
        public bool local;
        public string folder = "";
    }
    readonly List<PackPick> packChoices = new List<PackPick>();
    bool selectedIsLocal;

    Canvas canvas;
    RectTransform root;
    GameObject homePage, settingsPage, connectPage;
    Page page = Page.Home;

    // 设置页
    Text masterVal, musicVal, sfxVal, resVal, modeVal, remoteVal, packVal;
    int resIndex;

    // 连接页
    InputField nameInput;     // 昵称：连接前输入，服务器拒绝重名
    InputField hostInput;
    InputField dnsInput;      // 备用 IP：只给 DNS 出问题的环境用（校园网负缓存、hosts 缺失）
    Button connectBtn, readyBtn, loadPackBtn, applyPackBtn;
    Text connectBtnLabel, statusText, serverInfo, playersText, packStatus, countdownText;
    Image packBar;

    bool busy;
    bool ready;
    bool autoFlow;
    Coroutine autoRoutine;
    bool? pendingReady;
    bool rosterKnown;
    bool connectRejected;     // 服务器明确拒绝（如昵称重复）时保留提示，别让断开事件覆盖掉
    bool starting;            // 服务器已锁定开局、正在预加载 AI：禁止断开/取消准备
    float refreshTimer;
    string lastStatus = "未连接";

    public bool Visible => canvas != null && canvas.gameObject.activeSelf;

    /// <summary>
    /// 自动流程（验收/演示用）：`客户端.exe --server 127.0.0.1:7777 --autoready`
    /// 会自动连接 → 同步配置 → 加载资源包 → 准备，全程不用点鼠标。
    /// </summary>
    /// <summary>
    /// 主动「退出对局」时由 MatchFlow 置真：断开连接后停在首页，
    /// 不要把人踢到「连接服务器」页（他还想再玩会自己点连接）。
    /// 只生效一次，OnDisconnected 用完就清掉。
    /// </summary>
    public bool keepPageOnDisconnect;

    public void AutoConnect(string address)    {
        autoFlow = true;
        if (hostInput != null) hostInput.text = address;
        lastStatus = "自动连接 " + address;
        OnConnectClicked();
    }

    // ------------------------------------------------------------------ 初始化
    public void Init(SessionClient s)
    {
        session = s;
        RebuildPackChoices(true);
        Build();
        BindSession();
        if (PackRuntime.Instance != null) PackRuntime.Changed += OnPackRuntimeChanged;
        Show(Page.Home);
    }

    void Build()
    {
        canvas = UiKit.CreateCanvas("MainMenuCanvas", UiKit.UiLayer);
        canvas.transform.SetParent(transform, false);
        root = canvas.GetComponent<RectTransform>();

        // 全屏背景（挡住宅后面的游戏画面）
        var bg = UiKit.Flat(root, "Bg", new Color(0.030f, 0.042f, 0.085f, 1f), raycast: true);
        Stretch(bg.rectTransform);

        // 背景层次：上方一片冷色光晕 + 底部压暗 + 两条横向发光带，
        // 让菜单不再是一块纯色板（原来是「纯色 + 一层 0.35 的暗角」）。
        var glow = UiKit.Flat(root, "Glow", HudTheme.WithAlpha(HudTheme.Accent, 0.20f), raycast: false);
        glow.sprite = UiArt.Radial(256, 2.0f);
        var grt = glow.rectTransform;
        grt.anchorMin = new Vector2(0.5f, 0.62f);
        grt.anchorMax = new Vector2(0.5f, 0.62f);
        grt.pivot = new Vector2(0.5f, 0.5f);
        grt.anchoredPosition = Vector2.zero;
        grt.sizeDelta = new Vector2(1500f, 900f);

        var band = UiKit.Flat(root, "Band", HudTheme.WithAlpha(HudTheme.Accent, 0.10f), raycast: false);
        band.sprite = UiArt.VerticalGradient(8, 64, 0f, 1f, 1.2f);
        var brt = band.rectTransform;
        brt.anchorMin = new Vector2(0f, 0f);
        brt.anchorMax = new Vector2(1f, 0f);
        brt.pivot = new Vector2(0.5f, 0f);
        brt.offsetMin = new Vector2(0f, 0f);
        brt.offsetMax = new Vector2(0f, 260f);

        var vignette = UiKit.Flat(root, "Vignette", new Color(0f, 0f, 0f, 0.35f), raycast: false);
        vignette.sprite = UiArt.Radial(256, 2.2f, true);
        Stretch(vignette.rectTransform);

        BuildHome();
        BuildSettings();
        BuildConnect();
    }

    static void Stretch(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }

    // ------------------------------------------------------------------ 主页面
    void BuildHome()
    {
        homePage = new GameObject("HomePage", typeof(RectTransform));
        var rt = homePage.GetComponent<RectTransform>();
        rt.SetParent(root, false);
        Stretch(rt);

        var title = UiKit.Label(rt, "小球对战", 96, Color.white, TextAnchor.MiddleCenter, new Vector2(1000f, 130f));
        title.rectTransform.anchoredPosition = new Vector2(0f, 260f);

        // 标题下的一条发光分隔线：把标题和按钮区分开，也给首页一个视觉重心
        var rule = UiKit.Flat(rt, "TitleRule", HudTheme.WithAlpha(HudTheme.Accent, 0.75f), raycast: false);
        rule.sprite = UiArt.BarFill();
        var rrt = rule.rectTransform;
        rrt.anchorMin = new Vector2(0.5f, 0.5f);
        rrt.anchorMax = new Vector2(0.5f, 0.5f);
        rrt.pivot = new Vector2(0.5f, 0.5f);
        rrt.anchoredPosition = new Vector2(0f, 208f);
        rrt.sizeDelta = new Vector2(360f, 4f);

        var sub = UiKit.Label(rt, "Ball Arena · demo 客户端", 26, HudTheme.TextMuted,
                              TextAnchor.MiddleCenter, new Vector2(1000f, 50f));
        sub.rectTransform.anchoredPosition = new Vector2(0f, 172f);

        var col = new Vector2(420f, 76f);
        var b1 = UiKit.Button(rt, "连接服务器", col, () => Show(Page.Connect));
        b1.GetComponent<RectTransform>().anchoredPosition = new Vector2(0f, 40f);

        var b2 = UiKit.Button(rt, "设置", col, () => Show(Page.Settings));
        b2.GetComponent<RectTransform>().anchoredPosition = new Vector2(0f, -60f);

        var b3 = UiKit.Button(rt, "退出游戏", col, QuitGame, 26, new Color(0.30f, 0.13f, 0.16f, 1f));
        b3.GetComponent<RectTransform>().anchoredPosition = new Vector2(0f, -160f);

        var hint = UiKit.Label(rt, "ESC 返回 / 关闭    ·    对局中按 ESC 打开暂停菜单", 20,
                               HudTheme.TextDim, TextAnchor.MiddleCenter, new Vector2(1200f, 40f));
        hint.rectTransform.anchoredPosition = new Vector2(0f, -330f);
    }

    // ------------------------------------------------------------------ 设置页
    void BuildSettings()
    {
        settingsPage = new GameObject("SettingsPage", typeof(RectTransform));
        var rt = settingsPage.GetComponent<RectTransform>();
        rt.SetParent(root, false);
        Stretch(rt);

        var title = UiKit.Label(rt, "设置", 52);
        title.rectTransform.anchoredPosition = new Vector2(0f, 400f);

        float y = 300f;
        masterVal = UiKit.Spinner(rt, "主音量", Fmt(ClientSettings.MasterVolume),
            new Vector2(0f, y), () => ChangeMaster(-0.05f), () => ChangeMaster(0.05f), out _, out _);
        y -= 72f;
        musicVal = UiKit.Spinner(rt, "音乐音量", Fmt(ClientSettings.MusicVolume),
            new Vector2(0f, y), () => ChangeMusic(-0.05f), () => ChangeMusic(0.05f), out _, out _);
        y -= 72f;
        sfxVal = UiKit.Spinner(rt, "音效音量", Fmt(ClientSettings.SfxVolume),
            new Vector2(0f, y), () => ChangeSfx(-0.05f), () => ChangeSfx(0.05f), out _, out _);
        y -= 96f;

        var resList = ResolutionUtil.Available();
        resIndex = ClientSettings.ResWidth > 0
            ? ResolutionUtil.IndexOf(ClientSettings.ResWidth, ClientSettings.ResHeight)
            : ResolutionUtil.IndexOf(Display.main.systemWidth, Display.main.systemHeight);
        resIndex = Mathf.Clamp(resIndex, 0, resList.Count - 1);

        resVal = UiKit.Spinner(rt, "窗口大小", resList[resIndex].ToString(),
            new Vector2(0f, y), () => ChangeRes(-1), () => ChangeRes(1), out _, out _);
        y -= 72f;

        modeVal = UiKit.Spinner(rt, "显示模式", ResolutionUtil.ModeName(ClientSettings.FullscreenMode),
            new Vector2(0f, y), () => ChangeMode(-1), () => ChangeMode(1), out _, out _);
        y -= 88f;

        var apply = UiKit.Button(rt, "应用窗口设置", new Vector2(300f, 60f), () => ResolutionUtil.Apply());
        apply.GetComponent<RectTransform>().anchoredPosition = new Vector2(-170f, y);

        var reset = UiKit.Button(rt, "恢复默认", new Vector2(220f, 60f), ResetDisplay,
                                 26, new Color(0.24f, 0.28f, 0.36f, 1f));
        reset.GetComponent<RectTransform>().anchoredPosition = new Vector2(170f, y);
        y -= 96f;

        remoteVal = UiKit.Spinner(rt, "使用网络资源", ClientSettings.UseRemotePack ? "开" : "关",
            new Vector2(0f, y), () => ToggleRemote(), () => ToggleRemote(), out _, out _);
        y -= 72f;

        packVal = UiKit.Spinner(rt, "资源包", CurrentPackLabel(),
            new Vector2(0f, y), () => CyclePack(-1), () => CyclePack(1), out _, out _);
        applyPackBtn = UiKit.Button(rt, "应用材质包", new Vector2(220f, 52f), OnLoadPackClicked,
                                    22, new Color(0.20f, 0.34f, 0.42f, 1f));
        applyPackBtn.GetComponent<RectTransform>().anchoredPosition = new Vector2(500f, y);
        y -= 96f;

        var note = UiKit.Label(rt, "列表里的资源包标注了来源：「本地」来自 Packs 目录，不连服务器也能加载；\n" +
                                    "「服务器」需要连接后从服务器拉取。关掉「使用网络资源」只影响服务器包，\n" +
                                    "本地包照常可选、可加载；选好包后点旁边「应用材质包」生效。", 20,
                               new Color(0.60f, 0.68f, 0.80f, 1f));
        note.rectTransform.anchoredPosition = new Vector2(0f, y);
        note.rectTransform.sizeDelta = new Vector2(900f, 70f);

        var back = UiKit.Button(rt, "返回", new Vector2(220f, 60f), () => Show(Page.Home),
                                26, new Color(0.24f, 0.28f, 0.36f, 1f));
        back.GetComponent<RectTransform>().anchoredPosition = new Vector2(0f, -400f);
    }

    static string Fmt(float v) => Mathf.RoundToInt(v * 100f) + "%";

    void ChangeMaster(float d) { ClientSettings.MasterVolume += d; masterVal.text = Fmt(ClientSettings.MasterVolume); }
    void ChangeMusic(float d) { ClientSettings.MusicVolume += d; musicVal.text = Fmt(ClientSettings.MusicVolume); ClientSettings.ApplyAudio(); }
    void ChangeSfx(float d) { ClientSettings.SfxVolume += d; sfxVal.text = Fmt(ClientSettings.SfxVolume); ClientSettings.ApplyAudio(); }

    void ChangeRes(int dir)
    {
        var list = ResolutionUtil.Available();
        resIndex = (resIndex + dir + list.Count) % list.Count;
        var r = list[resIndex];
        ClientSettings.ResWidth = r.w;
        ClientSettings.ResHeight = r.h;
        resVal.text = r.ToString();
    }

    void ChangeMode(int dir)
    {
        int m = (ClientSettings.FullscreenMode + dir + 3) % 3;
        ClientSettings.FullscreenMode = m;
        modeVal.text = ResolutionUtil.ModeName(m);
    }

    void ResetDisplay()
    {
        ClientSettings.MasterVolume = 0.8f;
        ClientSettings.MusicVolume = 0.55f;
        ClientSettings.SfxVolume = 0.85f;
        masterVal.text = Fmt(ClientSettings.MasterVolume);
        musicVal.text = Fmt(ClientSettings.MusicVolume);
        sfxVal.text = Fmt(ClientSettings.SfxVolume);
        ResolutionUtil.ResetToDefault();
        resIndex = ResolutionUtil.IndexOf(Display.main.systemWidth, Display.main.systemHeight);
        resVal.text = ResolutionUtil.Available()[resIndex].ToString();
        modeVal.text = ResolutionUtil.ModeName(ClientSettings.FullscreenMode);
    }

    void ToggleRemote()
    {
        ClientSettings.UseRemotePack = !ClientSettings.UseRemotePack;
        remoteVal.text = ClientSettings.UseRemotePack ? "开" : "关";
        if (!ClientSettings.UseRemotePack && RemoteAssets.LoadedFromServer)
        {
            // 只卸掉从服务器拉下来的包；本地包不受「使用网络资源」开关影响
            RemoteAssets.Clear();
            ArenaArt.ResetTextureCache();
            VfxLibrary.ResetCache();
        }
        if (packVal != null) packVal.text = CurrentPackLabel();
        RefreshReadyButton();
    }

    // ------------------------------------------------------------------ 资源包列表（本地 + 服务器）
    bool HasLocalPack(string id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        foreach (var p in PackStore.Discover())
            if (string.Equals(p.id, id, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    string WantedPackId()
    {
        var rt = PackRuntime.Instance;
        if (rt != null) return (rt.DesiredId ?? "").Trim();
        return (ClientSettings.PackName ?? "").Trim();
    }

    /// <summary>重新合并本地包与服务器包。本地在前，label 里注明来源。</summary>
    void RebuildPackChoices(bool invalidate = false)
    {
        if (invalidate) PackStore.Invalidate();

        packChoices.Clear();
        foreach (var p in PackStore.Discover())
        {
            packChoices.Add(new PackPick
            {
                id = p.id,
                label = p.name + "（本地·" + p.source + "）",
                local = true,
                folder = p.folder
            });
        }
        foreach (var n in packNames)
        {
            packChoices.Add(new PackPick { id = n, label = n + "（服务器）", local = false });
        }
    }

    /// <summary>当前选中的条目；同 id 同时存在本地和服务器时按 selectedIsLocal 区分</summary>
    PackPick CurrentPick()
    {
        string id = WantedPackId();
        if (string.IsNullOrEmpty(id)) return null;

        PackPick localHit = null, serverHit = null;
        foreach (var c in packChoices)
        {
            if (!string.Equals(c.id, id, StringComparison.OrdinalIgnoreCase)) continue;
            if (c.local) { if (localHit == null) localHit = c; }
            else if (serverHit == null) serverHit = c;
        }

        if (selectedIsLocal) return localHit ?? serverHit;
        if (serverHit != null) return serverHit;
        if (localHit != null) { selectedIsLocal = true; return localHit; }   // 只有本地有 → 记住本地来源
        return null;
    }

    string CurrentPackLabel()
    {
        var pick = CurrentPick();
        if (pick != null) return pick.label;
        if (packChoices.Count == 0) return "（未连接服务器）";
        return "（未选择）";
    }

    void CyclePack(int dir)
    {
        if (packChoices.Count == 0) return;

        var cur = CurrentPick();
        int i = cur != null ? packChoices.IndexOf(cur) : -1;
        i = i < 0 ? (dir > 0 ? 0 : packChoices.Count - 1)
                  : (i + dir + packChoices.Count) % packChoices.Count;

        var pick = packChoices[i];
        ClientSettings.PackName = pick.id;
        selectedIsLocal = pick.local;
        if (PackRuntime.Instance != null) PackRuntime.Instance.ClearOverride();
        if (packVal != null) packVal.text = pick.label;

        if (!pick.local && session != null && session.state != SessionClient.State.Idle)
            session.SelectPack(pick.id);

        if (packStatus != null)
            packStatus.text = pick.local ? "已选本地资源包：" + pick.id + "，点「应用材质包」或「加载资源包」生效"
                                         : "资源包已切换，需要重新加载";
        Debug.Log("[MainMenu] 资源包选择 → " + pick.label + "（id=" + pick.id + "）");
    }

    void OnPackRuntimeChanged()
    {
        var rt = PackRuntime.Instance;
        if (rt == null || busy) return;
        if (packStatus != null)
            packStatus.text = rt.IsLoading
                ? rt.Status + "  " + Mathf.RoundToInt(rt.Progress * 100f) + "%"
                : rt.Status;
        if (packBar != null && rt.IsLoading) UiKit.SetWidthFraction(packBar, rt.Progress);
        if (packVal != null) packVal.text = CurrentPackLabel();
    }

    // ------------------------------------------------------------------ 连接页
    void BuildConnect()
    {
        connectPage = new GameObject("ConnectPage", typeof(RectTransform));
        var rt = connectPage.GetComponent<RectTransform>();
        rt.SetParent(root, false);
        Stretch(rt);

        var title = UiKit.Label(rt, "连接服务器", 52);
        title.rectTransform.anchoredPosition = new Vector2(0f, 450f);

        nameInput = UiKit.Input(rt, "昵称（连接前输入，服务器内不可重名）", new Vector2(640f, 64f),
                                ClientSettings.PlayerName);
        nameInput.GetComponent<RectTransform>().anchoredPosition = new Vector2(-120f, 370f);
        nameInput.characterLimit = 24;

        hostInput = UiKit.Input(rt, "服务器地址：127.0.0.1:7777 或 wss://game.qsblock.cloud", new Vector2(640f, 64f),
                                ClientSettings.LastHost);
        hostInput.GetComponent<RectTransform>().anchoredPosition = new Vector2(-120f, 300f);

        dnsInput = UiKit.Input(rt, "备用 IP（可留空；DNS 异常时填 104.21.25.230 这类地址）", new Vector2(640f, 48f),
                               PlayerPrefs.GetString("client.dnsOverride", ""));
        dnsInput.GetComponent<RectTransform>().anchoredPosition = new Vector2(-120f, 240f);
        connectBtn = UiKit.Button(rt, "连接", new Vector2(200f, 64f), OnConnectClicked);
        connectBtn.GetComponent<RectTransform>().anchoredPosition = new Vector2(340f, 300f);
        connectBtnLabel = connectBtn.GetComponentInChildren<Text>();

        statusText = UiKit.Label(rt, "未连接", 22, new Color(0.66f, 0.74f, 0.86f, 1f));
        statusText.rectTransform.anchoredPosition = new Vector2(0f, 190f);

        serverInfo = UiKit.Label(rt, "", 22, new Color(0.72f, 0.80f, 0.92f, 1f), TextAnchor.UpperLeft);
        serverInfo.rectTransform.anchoredPosition = new Vector2(-300f, 120f);
        serverInfo.rectTransform.sizeDelta = new Vector2(760f, 120f);

        playersText = UiKit.Label(rt, "", 22, new Color(0.72f, 0.80f, 0.92f, 1f), TextAnchor.UpperLeft);
        playersText.rectTransform.anchoredPosition = new Vector2(400f, 120f);
        playersText.rectTransform.sizeDelta = new Vector2(420f, 220f);

        packStatus = UiKit.Label(rt, "", 20, new Color(0.62f, 0.70f, 0.82f, 1f));
        packStatus.rectTransform.anchoredPosition = new Vector2(0f, -20f);

        packBar = UiKit.Bar(rt, new Vector2(760f, 12f), new Color(0.36f, 0.78f, 0.95f, 1f));
        packBar.transform.parent.GetComponent<RectTransform>().anchoredPosition = new Vector2(0f, -50f);
        UiKit.SetWidthFraction(packBar, 0f);

        loadPackBtn = UiKit.Button(rt, "加载资源包", new Vector2(260f, 60f), OnLoadPackClicked,
                                   24, new Color(0.20f, 0.34f, 0.42f, 1f));
        loadPackBtn.GetComponent<RectTransform>().anchoredPosition = new Vector2(-160f, -110f);

        readyBtn = UiKit.Button(rt, "准备", new Vector2(260f, 60f), OnReadyClicked,
                                26, new Color(0.18f, 0.42f, 0.30f, 1f));
        readyBtn.GetComponent<RectTransform>().anchoredPosition = new Vector2(160f, -110f);

        countdownText = UiKit.Label(rt, "", 40, new Color(1f, 0.86f, 0.46f, 1f));
        countdownText.rectTransform.anchoredPosition = new Vector2(0f, -190f);

        var back = UiKit.Button(rt, "返回", new Vector2(220f, 60f), () => Show(Page.Home),
                                26, new Color(0.24f, 0.28f, 0.36f, 1f));
        back.GetComponent<RectTransform>().anchoredPosition = new Vector2(0f, -330f);
    }

    // ------------------------------------------------------------------ 会话事件
    void BindSession()
    {
        if (session == null) return;

        session.OnConnected += () =>
        {
            lastStatus = "已连接，正在同步配置…";
            connectBtnLabel.text = "断开";
            RefreshConnectionUI();
        };

        session.OnConfigJson += json =>
        {
            try
            {
                config = JsonUtility.FromJson<ClientConfig>(json);
                if (config == null) throw new Exception("空配置");
            }
            catch (Exception e)
            {
                lastStatus = "配置解析失败：" + e.Message;
                return;
            }

            if (packNames.Count == 0 && config.packs != null && config.packs.names != null)
                packNames.AddRange(config.packs.names);

            if (string.IsNullOrEmpty(ClientSettings.PackName) && config.packs != null &&
                !string.IsNullOrEmpty(config.packs.defaultPack))
            {
                ClientSettings.PackName = config.packs.defaultPack;
            }

            lastStatus = "配置已同步";
            RebuildPackChoices();
            if (packVal != null) packVal.text = CurrentPackLabel();
            RefreshConnectionUI();
            if (autoFlow)
            {
                autoFlow = false;  // --autoready 仅用于启动时的连接
                if (session.state == SessionClient.State.Lobby && !starting)
                    autoRoutine = StartCoroutine(AutoFlowRoutine());
            }
        };

        session.OnPackList += names =>
        {
            packNames.Clear();
            packNames.AddRange(names);

            // 本地存的包名可能是上一台服务器的（或者带 .zip 后缀），列表到齐后重新校验一次。
            // 本地 Packs 目录里的包 id 也算有效选择（离线选中的本地包不能被服务器列表冲掉）。
            var preferred = config?.packs != null ? config.packs.defaultPack : "";
            bool currentOk = !string.IsNullOrEmpty(ClientSettings.PackName) &&
                             (names.Contains(ClientSettings.PackName) || HasLocalPack(ClientSettings.PackName));

            if (!currentOk)
            {
                bool choseLocal = false;
                if (!string.IsNullOrEmpty(preferred) && names.Contains(preferred))
                    ClientSettings.PackName = preferred;
                else if (HasLocalPack(ClientSettings.DefaultPackName))
                {
                    ClientSettings.PackName = ClientSettings.DefaultPackName;
                    choseLocal = true;
                }
                else if (names.Contains(ClientSettings.DefaultPackName))
                    ClientSettings.PackName = ClientSettings.DefaultPackName;
                else
                    ClientSettings.PackName = names.Count > 0 ? names[0] : "";
                selectedIsLocal = choseLocal;
                Debug.Log("[MainMenu] 资源包名已校正为：" + ClientSettings.PackName);
            }

            RebuildPackChoices();
            if (packVal != null) packVal.text = CurrentPackLabel();
        };

        session.OnPlayers += list =>
        {
            var me = list.Find(p => p.id == session.MyId);
            rosterKnown = me != null;
            ready = me != null && me.ready;
            if (pendingReady == ready || !rosterKnown) pendingReady = null;

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"玩家 {list.Count}/{session.MaxPlayers}（至少 {session.MinPlayers} 人开局）");
            foreach (var p in list)
                sb.AppendLine((p.id == session.MyId ? "▶ " : "   ") + p.name + (p.ready ? "  ✔ 已准备" : ""));
            if (playersText != null) playersText.text = sb.ToString();
            RefreshConnectionUI();
        };

        session.OnPhase += (phase, remain) =>
        {
            if (countdownText == null) return;
            switch (phase)
            {
                case "loading_ai":
                    starting = true;
                    if (page != Page.Connect) Show(Page.Connect);
                    countdownText.text = "正在加载 AI · " + Mathf.RoundToInt(Mathf.Clamp01(remain) * 100f) + "%";
                    break;
                case "countdown":
                    starting = true;
                    countdownText.text = "全部就绪 · " + Mathf.CeilToInt(remain) + " 秒后开始";
                    break;
                case "lobby":
                    starting = ready = false;
                    pendingReady = null;
                    countdownText.text = "";
                    if (config != null && !lastStatus.StartsWith("服务器结束了本局")) lastStatus = "已回到大厅";
                    break;
                case "playing":
                case "ended":
                    pendingReady = null;
                    starting = false;
                    countdownText.text = "";
                    break;
                default:
                    starting = false;
                    countdownText.text = "";
                    break;
            }
            RefreshConnectionUI();
        };

        session.OnStart += seed =>
        {
            starting = false;
            if (config == null)
            {
                lastStatus = "还没收到服务器配置，无法开局";
                return;
            }
            Show(false);
            MatchFlow.Instance.BeginMatch(seed, config, session);
        };

        session.OnEnd += (winner, secs) =>
        {
            if (MatchFlow.Instance?.Config != null) MatchFlow.Instance.HandleServerEnd(winner, secs);
        };
        session.OnExit += () => MatchFlow.Instance?.HandleServerExit();
        session.OnStop += reason =>
        {
            starting = false;
            ready = rosterKnown = false;
            pendingReady = null;
            MatchFlow.Instance?.AbortMatch(reason);
            Show(Page.Connect);
            lastStatus = "服务器结束了本局：" + reason;
        };

        session.OnDisconnected += reason =>
        {
            string status = connectRejected ? lastStatus : reason == "已主动断开" ? "已断开连接" : "已断开：" + reason;
            bool stayHome = keepPageOnDisconnect;
            keepPageOnDisconnect = false;
            MatchFlow.Instance?.AbortMatch("连接断开");
            ClearConnectionUI(status);
            Show(stayHome ? Page.Home : Page.Connect);
        };

        session.OnServerError += msg =>
        {
            if (!string.IsNullOrEmpty(msg) && msg.StartsWith(Msg.ErrorNameTaken, StringComparison.OrdinalIgnoreCase))
            {
                connectRejected = true;
                lastStatus = "连接失败：昵称重复，请更换昵称";
            }
            else if (!string.IsNullOrEmpty(msg) && msg.StartsWith(Msg.ErrorFull, StringComparison.OrdinalIgnoreCase))
            {
                connectRejected = true;
                lastStatus = "连接失败：服务器已满";
            }
            else if (!string.IsNullOrEmpty(msg) && msg.StartsWith(Msg.ErrorVersion, StringComparison.OrdinalIgnoreCase))
            {
                connectRejected = true;
                lastStatus = "连接失败：" + msg;
            }
            else
            {
                lastStatus = "服务器：" + msg;
            }
        };
    }

    void ClearConnectionUI(string status)
    {
        if (autoRoutine != null) StopCoroutine(autoRoutine);
        autoRoutine = null;
        autoFlow = false;
        StopPackLoading("");
        config = null;
        starting = ready = rosterKnown = connectRejected = false;
        pendingReady = null;
        packNames.Clear();
        PackRuntime.Instance?.ForgetServerPack();
        RebuildPackChoices();
        if (packVal != null) packVal.text = CurrentPackLabel();
        if (packStatus != null) packStatus.text = RemoteAssets.HasPack ? "已加载本地资源包 " + RemoteAssets.LoadedPack : "";
        playersText.text = countdownText.text = "";
        lastStatus = status;
        RefreshConnectionUI();
    }

    // ------------------------------------------------------------------ 交互
    void OnConnectClicked()
    {
        bool connected = session.state != SessionClient.State.Idle && session.state != SessionClient.State.Closed;

        // 断开：不受 busy 影响，并且要能把正在加载的资源包协程一起停掉
        // （之前的 bug：加载卡住时 busy=true，点断开直接被 return 掉，看起来"没反应"）
        if (connected)
        {
            if (starting)
            {
                lastStatus = "服务器正在加载 AI，请稍候…";
                RefreshReadyButton();
                return;
            }
            session.Disconnect();
            return;
        }

        if (busy) return;

        var nick = (nameInput != null ? nameInput.text : "").Trim();
        if (string.IsNullOrEmpty(nick))
        {
            lastStatus = "请先输入昵称";
            RefreshReadyButton();
            return;
        }
        if (nick.Length > 24) nick = nick.Substring(0, 24);
        if (nameInput != null && nameInput.text != nick) nameInput.text = nick;
        ClientSettings.PlayerName = nick;
        connectRejected = false;

        var addr = (hostInput.text ?? "").Trim();
        if (string.IsNullOrEmpty(addr)) addr = "127.0.0.1:7777";

        // 三种写法都接受：
        //   127.0.0.1:7777            裸 TCP（本机 / 局域网 / Tailscale）
        //   wss://game.qsblock.cloud  WebSocket + TLS，穿 Cloudflare 隧道，端口默认 443
        //   ws://127.0.0.1:7778       WebSocket 明文，本机调试 / 内网反代，端口默认 80
        bool useWs = false, tls = false;
        string rest = addr;
        if (rest.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)) { useWs = true; tls = true; rest = rest.Substring(6); }
        else if (rest.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)) { useWs = true; rest = rest.Substring(5); }
        else if (rest.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { useWs = true; tls = true; rest = rest.Substring(8); }
        else if (rest.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) { useWs = true; rest = rest.Substring(7); }

        // 路径一律忽略：WS 模式固定走 /play（入口是服务器定的）
        int slash = rest.IndexOf('/');
        if (slash >= 0) rest = rest.Substring(0, slash);

        int defPort = useWs ? (tls ? 443 : 80) : 7777;
        string host = rest;
        int port = defPort;
        int colon = rest.LastIndexOf(':');
        if (colon > 0)
        {
            host = rest.Substring(0, colon);
            int p;
            if (int.TryParse(rest.Substring(colon + 1), out p)) port = p;
        }

        ClientSettings.LastHost = addr;
        lastStatus = "连接中…";

        SessionClient.DnsOverride = (dnsInput != null ? (dnsInput.text ?? "").Trim() : "");
        PlayerPrefs.SetString("client.dnsOverride", SessionClient.DnsOverride);
        Debug.Log(string.Format("[Connect] 输入={0} → host={1} port={2} ws={3} tls={4} dns={5}",
                               addr, host, port, useWs, tls, SessionClient.DnsOverride));
        if (session.Connect(host, port, useWs, tls, out var error))
        {
            lastStatus = "正在等待服务器确认…";
        }
        else
        {
            Debug.LogWarning("[Connect] 失败：" + error);
            ClearConnectionUI("连接失败：" + error);
        }
        RefreshConnectionUI();
    }

    Coroutine packRoutine;

    void OnLoadPackClicked()
    {
        // 正在加载时按钮 = 取消
        if (busy)
        {
            StopPackLoading("已取消加载");
            return;
        }

        var pick = CurrentPick();
        if (pick != null && pick.local)
        {
            // 本地包：不依赖服务器连接 / session.HttpBase，也不看「使用网络资源」，离线也能加载
            packRoutine = StartCoroutine(LoadLocalPackRoutine(pick));
            return;
        }

        if (!ClientSettings.UseRemotePack)
        {
            packStatus.text = "这是服务器包，先把「使用网络资源」打开";
            return;
        }

        if (session.state == SessionClient.State.Idle || session.state == SessionClient.State.Closed)
        {
            packStatus.text = "先连接服务器";
            return;
        }
        if (packNames.Count == 0)
        {
            packStatus.text = "服务器上没有资源包";
            return;
        }

        var pack = pick != null ? pick.id
            : string.IsNullOrEmpty(ClientSettings.PackName) ? packNames[0] : ClientSettings.PackName;
        if (string.IsNullOrEmpty(ClientSettings.PackName)) ClientSettings.PackName = pack;
        packRoutine = StartCoroutine(LoadPackRoutine(pack));
    }

    void StopPackLoading(string message)
    {
        if (packRoutine != null)
        {
            StopCoroutine(packRoutine);
            packRoutine = null;
        }
        busy = false;
        SetPackButtonsLoading(false);
        if (packBar != null) UiKit.SetWidthFraction(packBar, 0f);
        if (packStatus != null && !string.IsNullOrEmpty(message)) packStatus.text = message;
    }

    void SetButtonLabel(Button btn, string text)
    {
        if (btn == null) return;
        var t = btn.GetComponentInChildren<Text>(true);
        if (t != null) t.text = text;
    }

    /// <summary>加载中：两个资源包按钮都变「取消加载」，结束后各自恢复</summary>
    void SetPackButtonsLoading(bool loading)
    {
        if (loadPackBtn != null)
        {
            loadPackBtn.interactable = true;
            SetButtonLabel(loadPackBtn, loading ? "取消加载" : "加载资源包");
        }
        if (applyPackBtn != null)
        {
            applyPackBtn.interactable = true;
            SetButtonLabel(applyPackBtn, loading ? "取消加载" : "应用材质包");
        }
    }

    /// <summary>自动流程：需要的话先加载资源包，然后直接准备（--autoready）</summary>
    IEnumerator AutoFlowRoutine()
    {
        while (!rosterKnown) yield return null;
        // 等服务器把包清单推过来（PACKS 可能比 CONFIG 晚一点点）
        float wait = 3f;
        while (packNames.Count == 0 && wait > 0f)
        {
            wait -= 0.1f;
            yield return new WaitForSecondsRealtime(0.1f);
        }

        // PackRuntime 可能正在按 --pack / 上次设置异步加载本地包，先等它落定，别并发加载两份
        var packRt = PackRuntime.Instance;
        if (packRt != null && packRt.IsLoading)
        {
            float waitLoad = PackRuntime.MaxWaitSeconds;
            while (packRt.IsLoading && waitLoad > 0f)
            {
                waitLoad -= 0.1f;
                yield return new WaitForSecondsRealtime(0.1f);
            }
        }

        if (!RemoteAssets.HasPack)
        {
            var pick = CurrentPick();
            if (pick != null && pick.local)
            {
                // 本地包：不管「使用网络资源」开关，没加载就补上
                yield return LoadLocalPackRoutine(pick);
            }
            else if (ClientSettings.UseRemotePack && packNames.Count > 0)
            {
                var pack = pick != null ? pick.id
                    : string.IsNullOrEmpty(ClientSettings.PackName) ? packNames[0] : ClientSettings.PackName;
                yield return LoadPackRoutine(pack);
            }
        }

        if (CanReady())
        {
            if (rosterKnown && !ready && pendingReady == null && session.state == SessionClient.State.Lobby && !starting)
                RequestReady(true);
        }
        else
        {
            lastStatus = "自动准备失败：资源包未加载成功";
            Debug.LogWarning("[MainMenu] " + lastStatus);
        }
    }

    IEnumerator LoadPackRoutine(string pack)
    {
        busy = true;
        SetPackButtonsLoading(true);
        packStatus.text = "正在加载 " + pack + " …";
        UiKit.SetWidthFraction(packBar, 0f);

        yield return RemoteAssets.LoadPack(session.HttpBase, pack,
            (t, file) =>
            {
                UiKit.SetWidthFraction(packBar, t);
                packStatus.text = Mathf.RoundToInt(t * 100f) + "%  " + file;
            },
            (ok, msg) =>
            {
                packStatus.text = (ok ? "✔ " : "✘ ") + msg;
                Debug.Log("[MainMenu] 资源包加载" + (ok ? "成功" : "失败") + "：" + msg);
                // 同步 PackRuntime 状态，并统一做贴图缓存作废 / 风格切换 / 音乐重建 / UiEvents
                if (ok) PackRuntime.Ensure().NotifyExternalLoaded(pack);
            });

        packRoutine = null;
        busy = false;
        SetPackButtonsLoading(false);
        RefreshReadyButton();
    }

    /// <summary>本地目录加载：不走 session.HttpBase / HTTP，离线即可用</summary>
    IEnumerator LoadLocalPackRoutine(PackPick pick)
    {
        ClientSettings.PackName = pick.id;      // 选本地包时设置里存包 id
        selectedIsLocal = true;

        busy = true;
        SetPackButtonsLoading(true);
        packStatus.text = "正在加载本地资源包 " + pick.id + " …";
        UiKit.SetWidthFraction(packBar, 0f);

        yield return RemoteAssets.LoadPackFromFolder(pick.folder,
            (t, file) =>
            {
                UiKit.SetWidthFraction(packBar, t);
                packStatus.text = Mathf.RoundToInt(t * 100f) + "%  " + file;
            },
            (ok, msg) =>
            {
                packStatus.text = (ok ? "✔ " : "✘ ") + msg;
                Debug.Log("[MainMenu] 本地资源包加载" + (ok ? "成功" : "失败") + "：" + msg);
                if (ok) PackRuntime.Ensure().NotifyExternalLoaded(pick.id);
            });

        packRoutine = null;
        busy = false;
        SetPackButtonsLoading(false);
        RefreshReadyButton();
    }

    void OnReadyClicked()
    {
        if (session.state != SessionClient.State.Lobby || starting || !rosterKnown || pendingReady != null) return;
        if (ready || CanReady()) RequestReady(!ready);
    }

    void RequestReady(bool value)
    {
        pendingReady = value;
        session.SetReady(value);
        RefreshReadyButton();
    }

    bool CanReady()
    {
        if (config == null) return false;
        if (config.packs != null && !config.packs.requireForReady) return true;
        var pick = CurrentPick();
        if (pick != null && pick.local) return RemoteAssets.HasPack;   // 本地包：不看「使用网络资源」
        if (!ClientSettings.UseRemotePack) return true;
        return RemoteAssets.HasPack;
    }

    void RefreshReadyButton()
    {
        if (readyBtn == null) return;

        bool connected = session.state != SessionClient.State.Idle && session.state != SessionClient.State.Closed;
        bool inLobby = session.state == SessionClient.State.Lobby;
        readyBtn.interactable = inLobby && !starting && rosterKnown && pendingReady == null && (ready || CanReady());
        if (!connected) SetReadyLabel("准备（未连接）");
        else if (starting) SetReadyLabel("正在加载 AI");
        else if (session.state == SessionClient.State.Playing) SetReadyLabel("对局进行中");
        else if (session.state == SessionClient.State.Ended) SetReadyLabel("结算中");
        else if (config == null || !rosterKnown) SetReadyLabel("正在同步…");
        else if (pendingReady != null) SetReadyLabel("等待确认…");
        else if (ready) SetReadyLabel("取消准备");
        else if (!CanReady()) SetReadyLabel("请先加载资源包");
        else SetReadyLabel("准备");

        UpdateReadyVisual();
    }

    void SetReadyLabel(string s)
    {
        var t = readyBtn.GetComponentInChildren<Text>(true);
        if (t != null) t.text = s;
    }

    void UpdateReadyVisual()
    {
        if (readyBtn == null) return;
        var img = readyBtn.GetComponent<Image>();
        if (img != null) img.color = ready ? new Color(0.52f, 0.30f, 0.22f, 1f) : new Color(0.18f, 0.42f, 0.30f, 1f);
    }

    // ------------------------------------------------------------------ 页面
    /// <summary>按名字打开某页（命令行 --page 调试用）</summary>
    public void OpenPage(string name)
    {
        if (string.IsNullOrEmpty(name)) return;
        if (name.Equals("settings", StringComparison.OrdinalIgnoreCase)) Show(Page.Settings);
        else if (name.Equals("connect", StringComparison.OrdinalIgnoreCase)) Show(Page.Connect);
        else Show(Page.Home);
    }

    public void Show(Page p)
    {
        page = p;
        homePage.SetActive(p == Page.Home);
        settingsPage.SetActive(p == Page.Settings);
        connectPage.SetActive(p == Page.Connect);

        if (p == Page.Settings)
        {
            resIndex = Mathf.Clamp(ResolutionUtil.IndexOf(ClientSettings.ResWidth > 0 ? ClientSettings.ResWidth : Display.main.systemWidth,
                                                          ClientSettings.ResHeight > 0 ? ClientSettings.ResHeight : Display.main.systemHeight),
                                   0, ResolutionUtil.Available().Count - 1);
            resVal.text = ResolutionUtil.Available()[resIndex].ToString();
            modeVal.text = ResolutionUtil.ModeName(ClientSettings.FullscreenMode);
            remoteVal.text = ClientSettings.UseRemotePack ? "开" : "关";
            RebuildPackChoices(true);
            packVal.text = CurrentPackLabel();
        }
        if (p == Page.Connect) RefreshConnectionUI();
    }

    public void Show(bool visible)
    {
        if (canvas == null) return;
        canvas.gameObject.SetActive(visible);
        if (visible)
        {
            Show(Page.Home);
            RefreshReadyButton();
        }
    }

    // ------------------------------------------------------------------ 循环
    void Update()
    {
        if (canvas == null || !canvas.gameObject.activeSelf) return;

        if (Input.GetKeyDown(KeyCode.Escape))
        {
            if (starting) return;             // AI 预加载中锁住页面，避免切页后看不到进度
            if (page == Page.Home) return;
            Show(Page.Home);
            return;
        }

        refreshTimer -= Time.unscaledDeltaTime;
        if (refreshTimer > 0f) return;
        refreshTimer = 0.25f;
        RefreshConnectionUI();
    }

    void RefreshConnectionUI()
    {
        bool offline = session.state == SessionClient.State.Idle || session.state == SessionClient.State.Closed;
        if (statusText != null)
        {
            string s = lastStatus;
            if (!offline && session.LastPingMs > 0)
                s += $"   延迟 {session.LastPingMs:F0} ms";
            statusText.text = s;
        }

        if (serverInfo != null)
        {
            if (offline) serverInfo.text = "";
            else if (config == null) serverInfo.text = "正在同步服务器配置…";
            else
            {
                serverInfo.text =
                    $"服务器：{config.serverName}\n" +
                    $"地图：{config.MapSummary()}\n" +
                    $"崩塌：{config.CollapseSummary()}\n" +
                    $"出生间距 {config.map.spawnMinDistance:F0} m · 满血 {config.ball.maxHealth:F0}";
            }
        }

        if (connectBtnLabel != null)
            connectBtnLabel.text = (session.state != SessionClient.State.Idle && session.state != SessionClient.State.Closed)
                ? (starting ? "正在加载 AI" : "断开") : "连接";
        if (connectBtn != null) connectBtn.interactable = !starting;

        if (nameInput != null)
            nameInput.interactable = offline;
        if (hostInput != null) hostInput.interactable = offline;
        if (dnsInput != null) dnsInput.interactable = offline;

        RefreshReadyButton();
    }

    void OnDestroy()
    {
        if (PackRuntime.Instance != null) PackRuntime.Changed -= OnPackRuntimeChanged;
        if (canvas != null) Destroy(canvas.gameObject);
    }

    static void QuitGame()
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }
}
