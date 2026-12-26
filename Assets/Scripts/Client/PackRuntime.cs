using System;
using System.Collections;
using UnityEngine;

/// <summary>
/// 本地资源包的运行时状态机（Packs\ 那一套）。
///
/// 职责只有三件：
///   1) 启动时按 ClientSettings.PackName 把包加载起来（进程内只有一个实例，跨场景存活）；
///   2) 提供「换包」的唯一入口 <see cref="Switch(string,bool)"/>，并区分大厅 / 房间；
///   3) 进房建世界之前 <see cref="PrepareForWorld"/> 把状态补齐（有在飞的加载就等它）。
///
/// 为什么不在房间里热换：
///   材质是建世界时一次性建好的（地形分块、球、特效各一套）。中途换包只能换掉
///   「之后新建的东西」，已经在场上的那一批保持旧贴图 —— 就是半新半旧。所以房间里
///   只记录选择、提示「下一局生效」，等 Restart / 重新进房建世界时统一应用。
///
/// 为什么不用 Time.timeScale 做任何事：这个工程历史上吃过「开面板把物理冻住」的坑。
///
/// 命令行：`--pack clay-pack` 临时指定（本进程有效，不写 PlayerPrefs）；
///         `--pack builtin` 表示本次用内置资源。验收 / 截图用。
/// </summary>
public class PackRuntime : MonoBehaviour
{
    public static PackRuntime Instance { get; private set; }

    /// <summary>状态变了（设置面板订阅它刷文案）；静态事件，跨场景安全</summary>
    public static event Action Changed;

    /// <summary>正在加载</summary>
    public bool IsLoading { get; private set; }
    /// <summary>当前真正加载成功的包 ID（空 = 内置）</summary>
    public string LoadedId { get; private set; } = "";
    /// <summary>最近一条状态文字（设置面板直接显示）</summary>
    public string Status { get; private set; } = "内置资源";
    public float Progress { get; private set; }

    /// <summary>等加载最多等多久（秒）。超时就不等、直接建世界，不拿对局去换一个包。</summary>
    public const float MaxWaitSeconds = 15f;

    string overrideId;      // --pack 的一次性覆盖
    string failedId = "";   // 本进程内加载失败的包，不再每局重试
    int token;
    Coroutine running;

    // ------------------------------------------------------------------ 创建 / 启动

    public static PackRuntime Ensure()
    {
        if (Instance != null) return Instance;
        var go = new GameObject("PackRuntime");
        var rt = go.AddComponent<PackRuntime>();
        DontDestroyOnLoad(go);
        return rt;
    }

    /// <summary>
    /// 不论进的是 PhotonArena 还是 --single 的 SampleScene，先把这个宿主建出来：
    /// 它就是「客户端启动时加载资源包」的落点，且不依赖任何场景里的物体。
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Boot()
    {
        Ensure();
    }

    void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
        DontDestroyOnLoad(gameObject);

        string arg = ArgValue("--pack");
        if (arg != null)
        {
            arg = arg.Trim();
            overrideId = (arg.Length == 0 || arg.Equals("builtin", StringComparison.OrdinalIgnoreCase) ||
                          arg.Equals("none", StringComparison.OrdinalIgnoreCase))
                ? "" : arg;
            Debug.Log("[PackRuntime] 命令行 --pack → " + (overrideId.Length == 0 ? "内置资源" : overrideId));
        }
    }

    void Start()
    {
        string want = DesiredId;
        if (string.IsNullOrEmpty(want))
        {
            Status = "内置资源";
            Raise();
            return;
        }
        BeginLoad(want);
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    // ------------------------------------------------------------------ 对外状态

    /// <summary>期望的包（--pack 优先，其次设置里存的那个；空 = 内置）</summary>
    public string DesiredId
    {
        get { return overrideId != null ? overrideId : (ClientSettings.PackName ?? "").Trim(); }
    }

    /// <summary>
    /// 进房 / 重开建世界之前要不要先动包：
    /// 有加载在飞 → 是；期望的包和已加载的不一致 → 是（刚失败过的不再重试）。
    /// 都是「否」时调用方零开销直接建世界。
    /// </summary>
    public bool NeedsWorldPrepare
    {
        get
        {
            if (IsLoading) return true;
            string want = DesiredId;
            if (want.Length > 0 && want == failedId) return false;
            return !string.Equals(want, LoadedId ?? "", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// 换包的唯一入口。返回给界面显示的提示文字。
    /// inRoom = true 时只记录（下一局生效），不加载、不碰任何已建好的材质。
    /// </summary>
    public string Switch(string packId, bool inRoom)
    {
        packId = (packId ?? "").Trim();
        if (overrideId != null) overrideId = null;      // 玩家手动选了，命令行覆盖失效

        if (inRoom)
        {
            ClientSettings.PackName = packId;
            failedId = "";
            Status = "已选择「" + PackStore.DisplayName(packId) + "」（房间里不热换，下一局生效）";
            Debug.Log("[PackRuntime] 房间里换包 → " + (packId.Length == 0 ? "内置资源" : packId) + "，下一局生效");
            Raise();
            return Status;
        }

        ClientSettings.PackName = packId;
        BeginLoad(packId);
        return Status;
    }

    /// <summary>
    /// 进世界之前调用：有加载在飞就等（最多 <see cref="MaxWaitSeconds"/> 秒），
    /// 期望的包还没上就现加载。协程返回时状态一定已经落定（成功或失败回退）。
    /// </summary>
    public IEnumerator PrepareForWorld()
    {
        float t = 0f;
        while (IsLoading && t < MaxWaitSeconds)
        {
            t += Time.unscaledDeltaTime;
            yield return null;
        }
        if (IsLoading)
        {
            Debug.LogWarning("[PackRuntime] 加载超时 " + MaxWaitSeconds.ToString("F0") + "s，先建世界（下一局再试）");
            yield break;
        }

        if (!NeedsWorldPrepare) yield break;

        Debug.Log("[PackRuntime] 建世界前补加载资源包 → " + (DesiredId.Length == 0 ? "内置资源" : DesiredId));
        BeginLoad(DesiredId);

        t = 0f;
        while (IsLoading && t < MaxWaitSeconds)
        {
            t += Time.unscaledDeltaTime;
            yield return null;
        }
    }

    // ------------------------------------------------------------------ 加载

    void BeginLoad(string packId)
    {
        if (running != null) StopCoroutine(running);
        token++;
        running = StartCoroutine(LoadRoutine(packId, token));
    }

    IEnumerator LoadRoutine(string packId, int myToken)
    {
        IsLoading = true;
        Progress = 0f;
        failedId = "";

        if (string.IsNullOrEmpty(packId))
        {
            // 回到内置：只有真的卸了一个包才需要动作
            if (RemoteAssets.HasPack || LoadedId.Length > 0)
            {
                ApplyBuiltin();
                Status = "已切回内置资源";
                Debug.Log("[PackRuntime] 已卸载资源包，回到内置资源");
            }
            else
            {
                Status = "内置资源";
            }
            Finish();
            yield break;
        }

        var info = PackStore.Find(packId);
        if (info == null)
        {
            Debug.LogWarning("[PackRuntime] 找不到资源包「" + packId + "」，回退内置资源");
            ApplyBuiltin();
            Status = "找不到资源包「" + packId + "」，已回退内置";
            Finish();
            yield break;
        }

        Status = "正在加载 " + info.name + "…";
        Debug.Log(string.Format("[PackRuntime] 从本地加载资源包 {0} → {1}（来源 {2}）", info.id, info.folder, info.source));
        Raise();

        bool ok = false;
        string msg = "";
        yield return RemoteAssets.LoadPackFromFolder(info.folder,
            (p, m) =>
            {
                if (myToken != token) return;
                Progress = p;
                Status = m;
                Raise();
            },
            (s, m) => { ok = s; msg = m; });

        if (myToken != token) yield break;      // 期间又被切走了：这次结果丢掉

        if (!ok)
        {
            Debug.LogError("[PackRuntime] 资源包加载失败：" + msg + "（回退内置资源）");
            failedId = info.id;
            ApplyBuiltin();
            Status = "资源包加载失败：" + msg;
            Finish();
            yield break;
        }

        LoadedId = info.id;
        Progress = 1f;
        ApplyLoadedEffects();

        Status = "已加载 " + info.name;
        Debug.Log(string.Format("[PackRuntime] 资源包就绪：{0} style={1} 贴图={2} 音频={3}（{4}）",
            LoadedId, RemoteAssets.LoadedStyle, RemoteAssets.TextureCount, RemoteAssets.ClipCount, msg));
        Finish();
    }

    /// <summary>
    /// 菜单里直接加载（本地目录 / HTTP）成功后调用：同步状态，并把 ArenaArt 贴图缓存、
    /// 风格、音乐和 UiEvents 都切到新包。否则状态机会以为还是旧包，建世界前再去覆盖。
    /// </summary>
    public void NotifyExternalLoaded(string packId)
    {
        if (running != null) { StopCoroutine(running); running = null; }
        token++;
        overrideId = null;
        IsLoading = false;
        LoadedId = packId ?? "";
        failedId = "";
        Progress = 1f;
        Status = "已加载 " + PackStore.DisplayName(LoadedId);
        ApplyLoadedEffects();
        Debug.Log(string.Format("[PackRuntime] 资源包就绪（菜单加载）：{0} style={1} 贴图={2} 音频={3}",
            LoadedId, RemoteAssets.LoadedStyle, RemoteAssets.TextureCount, RemoteAssets.ClipCount));
        Raise();
    }

    /// <summary>玩家在菜单里手动改选资源包时调用：命令行 --pack 的一次性覆盖失效。</summary>
    public void ClearOverride() { overrideId = null; }

    /// <summary>换包之后统一刷新：作废贴图/特效缓存 → 定风格 → 重建音乐 → 广播</summary>
    void ApplyLoadedEffects()
    {
        // 换了贴图源：先作废 ArenaArt 的贴图缓存，再定风格 ——
        // 之后建世界（地形/球/特效材质）读到的才是包里的贴图。
        ArenaArt.ResetTextureCache();
        VfxLibrary.ResetCache();
        ApplyPackStyle();

        var music = MusicDirector.Instance;
        if (music != null) music.ReloadFromPack();

        UiEvents.RaisePackLoaded();
    }

    void Finish()
    {
        IsLoading = false;
        running = null;
        Raise();
    }

    void ApplyPackStyle()
    {
        string style = RemoteAssets.LoadedStyle;
        if (string.IsNullOrEmpty(style)) return;      // 清单没声名风格：保持现状
        ArenaArt.SetStyle(style.Equals("neon", StringComparison.OrdinalIgnoreCase)
            ? ArenaArt.ArenaStyle.Neon
            : ArenaArt.ArenaStyle.Toon);
    }

    /// <summary>回内置：清掉包、贴图缓存作废、风格回到场景声明的那套、音乐重建</summary>
    public void ForgetServerPack()
    {
        if (!RemoteAssets.LoadedFromServer) return;
        Progress = 0f;
        Status = "内置资源";
        VfxLibrary.ResetCache();
        ApplyBuiltin();
        Raise();
    }

    void ApplyBuiltin()
    {
        RemoteAssets.Clear();
        LoadedId = "";
        ArenaArt.ResetTextureCache();
        ArenaArt.SetStyle(ResolveBuiltinStyle());

        var music = MusicDirector.Instance;
        if (music != null) music.ReloadFromPack();

        UiEvents.RaisePackLoaded();
    }

    /// <summary>
    /// 「内置」时该用什么风格 —— 直接读场景里 PresentationSetup 声明的 style 字段。
    /// 不能读 ArenaArt.Style：那时候它可能已经是上一个包留下的值了。
    /// </summary>
    static ArenaArt.ArenaStyle ResolveBuiltinStyle()
    {
        var ps = UnityEngine.Object.FindAnyObjectByType<PresentationSetup>();
        if (ps != null) return ps.style;
        return ArenaArt.ArenaStyle.Neon;
    }

    static void Raise()
    {
        var h = Changed;
        if (h != null) h();
    }

    // ------------------------------------------------------------------ 命令行
    static string ArgValue(string flag)
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (!string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase)) continue;
            if (i + 1 < args.Length) return args[i + 1];
            return "";
        }
        return null;
    }
}
