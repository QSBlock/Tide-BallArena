using UnityEngine;

/// <summary>
/// 客户端根节点：跨场景常驻，持有网络、主菜单、对局流程、暂停菜单。
/// 用 RuntimeInitializeOnLoadMethod 自动挂载 —— 这样不用改场景文件，
/// 场景重建/换场景都不会丢。
/// </summary>
public sealed class ClientRoot : MonoBehaviour
{
    public static ClientRoot Instance { get; private set; }

    public SessionClient Session { get; private set; }
    public MainMenu Menu { get; private set; }
    public MatchFlow Flow { get; private set; }

    float audioTimer;

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        DontDestroyOnLoad(gameObject);

        // 失焦时也要继续跑：否则开着另一个窗口的那个客户端 Update 停下 → 心跳断 → 被服务器踢
        Application.runInBackground = true;

        // 菜单阶段把游戏冻住：物理/计时全停，但音乐用 unscaled 时间仍在放
        Time.timeScale = 0f;

        ClientSettings.MigrateOnce();
        ClientSettings.ApplyAudio();
        ResolutionUtil.Apply();

        Session = gameObject.AddComponent<SessionClient>();
        Flow = gameObject.AddComponent<MatchFlow>();
        Menu = gameObject.AddComponent<MainMenu>();
        Menu.Init(Session);

        var pause = gameObject.AddComponent<PauseMenu>();
        pause.Init(Menu);

        TryAutoConnect();

        Debug.Log("[Client] 客户端根节点就绪（菜单态，游戏已冻结）");
    }

    /// <summary>
    /// 命令行：BallArena.exe --server 127.0.0.1:7777 --autoready [--pack clay-pack]
    /// 给验收脚本和"一键进游戏"用；没有参数就停在主菜单。
    /// --pack 由 PackRuntime 处理（本进程有效的临时覆盖，不写 PlayerPrefs）。
    /// </summary>
    void TryAutoConnect()
    {
        string server = null;
        string page = null;
        string pack = null;
        bool autoReady = false;
        var args = System.Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--server" && i + 1 < args.Length) server = args[i + 1];
            else if (args[i] == "--page" && i + 1 < args.Length) page = args[i + 1];
            else if (args[i] == "--pack" && i + 1 < args.Length) pack = args[i + 1];
            else if (args[i] == "--autoready") autoReady = true;
            else if (args[i] == "--dns" && i + 1 < args.Length) SessionClient.DnsOverride = args[i + 1];
            else if (args[i] == "--shakeDebug") CameraShake.DebugLog = true;
        }

        if (!string.IsNullOrEmpty(pack))
        {
            // 不写 ClientSettings：PackRuntime 自己读 --pack 并在本进程内加载（--pack builtin = 内置）
            Debug.Log("[Client] 指定资源包：" + pack + "（由 PackRuntime 处理）");
        }

        if (!string.IsNullOrEmpty(page)) Menu.OpenPage(page);

        if (string.IsNullOrEmpty(server)) return;
        if (!autoReady) return;

        Debug.Log("[Client] 自动连接：" + server);
        Menu.AutoConnect(server);
    }

    void Update()
    {
        // 场景里的 MusicDirector / Sfx 刚 Awake 时可能还没建好，定期把音量再套一次
        audioTimer -= Time.unscaledDeltaTime;
        if (audioTimer <= 0f)
        {
            audioTimer = 2f;
            ClientSettings.ApplyAudio();
        }
    }
}

public static class ClientBootstrap
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        if (Object.FindAnyObjectByType<ClientRoot>() != null) return;
        var go = new GameObject("ClientRoot");
        go.AddComponent<ClientRoot>();
    }
}
