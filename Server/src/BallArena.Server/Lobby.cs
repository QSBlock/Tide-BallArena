using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using BallArena.Sim;

namespace BallArena.Server;

public enum Phase { Lobby, LoadingAI, Playing, Ended }

public sealed class Player
{
    public int Id;
    public string Name = "";
    /// <summary>已通过 HELLO 设置了昵称（只在 Named 的玩家之间判重，占位名不算）</summary>
    public bool Named;
    public string Endpoint = "";
    public TcpClient Tcp;                          // 裸 TCP 连接（WebSocket 接入时为 null）
    /// <summary>关闭这条连接。裸 TCP 是 tcp.Close()，WebSocket 是 ws.Abort() —— 由接入层给。</summary>
    public Action Close;
    public StreamReader Reader;
    public StreamWriter Writer;
    public bool Ready;
    public bool Synced;
    public string Pack = "";
    public int BallId = -1;
    public DateTime LastSeenUtc = DateTime.UtcNow;
    public string Result = "";
  /// <summary>置 true 时读循环会断开这条连接（协议版本不符等硬错误）</summary>
  public bool Kick;
    public readonly object WriteGate = new();
}

/// <summary>
/// 大厅 + 权威对局。
///
/// 大厅：UTF-8 文本行（HELLO/SYNC/READY…）。
/// 对局：服务器按 60 Hz 跑 <see cref="World"/>，20 Hz 下发快照 SNAP + 事件 EVT；
///       客户端只发 INPUT（方向/跳跃/冲刺），位置与伤害全由服务器算。
/// 地图在开局时一次性下发（MAP 分块 base64），客户端据此建图，保证物理与视觉同一张图。
/// </summary>
public sealed class Lobby
{
    // 协议版本只有一个来源：Assets/Scripts/Net/Protocol.cs 的 Proto.Version（两端编译同一份）。
    public static int ProtocolVersion => Proto.Version;

    readonly ServerConfig _cfg;
    readonly PackStore _packs;
    readonly List<Player> _players = new();
    readonly object _gate = new();
    readonly object _simGate = new();

    TcpListener _listener;
    int _nextId = 1;

    Phase _phase = Phase.Lobby;
    DateTime _phaseUntilUtc = DateTime.MaxValue;
    int _seed;
    string _winner = "";

    volatile World _world;
    Task _simulation = Task.CompletedTask;
    // 预加载阶段先建好世界并启动外部 AI 进程，全部就绪后才正式进入 Playing。
    World _preloadWorld;
    AiBrainHost _preloadBrainHost;
    List<Player> _preloadOrdered;
    int[] _preloadPlayerIds = Array.Empty<int>();
    int _lastLoadingPercent = -1;
    InputState[] _pendingInput = new InputState[64];
    bool[] _hasInput = new bool[64];

    readonly string _rootDir;

    public Lobby(ServerConfig cfg, PackStore packs, string rootDir = null)
    {
        _cfg = cfg;
        _packs = packs;
        _rootDir = string.IsNullOrWhiteSpace(rootDir)
            ? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."))
            : Path.GetFullPath(rootDir);
    }

    public Phase Phase { get { lock (_gate) return _phase; } }
    public int Seed { get { lock (_gate) return _seed; } }
    public string Winner { get { lock (_gate) return _winner; } }
    public int PlayerCount { get { lock (_gate) return _players.Count; } }

    // ------------------------------------------------------------------ 启动
    public async Task RunAsync(CancellationToken ct)
    {
        var bindAddr = IPAddress.Parse(_cfg.server.bindAddress);
        _listener = new TcpListener(bindAddr, _cfg.server.port);
        _listener.Start();
        Log.Info($"游戏端口 TCP {bindAddr}:{_cfg.server.port} 已监听（协议 v{ProtocolVersion}，服务端权威模拟）");

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var tcp = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClient(tcp, ct), ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        finally { _listener.Stop(); }
    }

    async Task HandleClient(TcpClient tcp, CancellationToken ct)
    {
        var ep = tcp.Client.RemoteEndPoint?.ToString() ?? "?";
        try { tcp.NoDelay = true; } catch { }
        await HandleStream(tcp.GetStream(), ep,
                           () => { try { return tcp.Connected; } catch { return false; } },
                           () => { try { tcp.Close(); } catch { } },
                           ct);
    }

    /// <summary>
    /// 一条已建立的连接上跑完整的大厅/对局协议。
    /// 裸 TCP（7777）与 WebSocket（经 Cloudflare 隧道走 443）都进这里 —— 协议代码只有一份。
    /// </summary>
    public async Task HandleStream(Stream stream, string ep, Func<bool> isAlive, Action close, CancellationToken ct)
    {
        Player p = null;

        try
        {
            var reader = new StreamReader(stream, new UTF8Encoding(false), false, 8192);
            var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

            p = new Player { Reader = reader, Writer = writer, Endpoint = ep, Close = close };
            lock (_gate)
            {
                if (_players.Count >= _cfg.server.maxPlayers)
                {
                    TrySend(p, $"{Msg.Error} {Msg.ErrorFull} 服务器人满");
                    close();
                    return;
                }
                p.Id = _nextId++;
                p.Name = "玩家" + p.Id;
                _players.Add(p);
            }

            Log.Info($"#{p.Id} 连接：{ep}");
            TrySend(p, $"{Msg.Welcome} {p.Id} {Uri.EscapeDataString(_cfg.server.serverName)} {_cfg.server.minPlayers} {_cfg.server.maxPlayers}");
            BroadcastPlayers();

            while (!ct.IsCancellationRequested && isAlive())
            {
                var line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                p.LastSeenUtc = DateTime.UtcNow;
                OnLine(p, line.Trim());
                // 协议版本不符 / 人满之类需要立刻断开的情况，OnLine 里置 Kick 标记，这里统一退循环
                if (p.Kick) break;
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (Exception e)
        {
            Log.Warn($"#{p?.Id} 连接异常：{e.Message}");
        }
        finally
        {
            if (p != null)
            {
                lock (_gate)
                {
                    // 超时清理可能已经移除了这条连接，不能让迟到的 finally 影响下一局。
                    if (_players.Remove(p)) DetachParticipantLocked(p);
                }
                Log.Info($"#{p.Id} 断开：{ep}");
                try { close(); } catch { }
                BroadcastPlayers();
            }
        }
    }

    // ------------------------------------------------------------------ 命令行协议
    void OnLine(Player p, string line)
    {
        if (string.IsNullOrEmpty(line)) return;

        var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        var cmd = parts[0].ToUpperInvariant();

        switch (cmd)
        {
            case Msg.Hello:
            {
                var ver = parts.Length > 1 ? parts[1] : "1";
                if (ver != ProtocolVersion.ToString())
                {
                    // 版本不匹配必须**断开**：以前只发一条 ERROR 然后继续走，
                    // 客户端照样进大厅、照样开局，然后被错位的字段静默搞坏。
                    TrySend(p, $"{Msg.Error} {Msg.ErrorVersion} 服务器协议 v{ProtocolVersion}，客户端 v{ver}");
                    Log.Warn($"#{p.Id} 协议版本不符：服务器 v{ProtocolVersion}，客户端 v{ver}，已断开");
                    p.Kick = true;
                    break;
                }
                if (parts.Length > 2)
                {
                    var name = Uri.UnescapeDataString(parts[2]).Trim();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        name = Trim(name, 24);
                        bool dup = false;
                        lock (_gate)
                        {
                            foreach (var q in _players)
                            {
                                if (q == p || !q.Named) continue;
                                if (string.Equals(q.Name, name, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                            }
                            if (!dup) { p.Name = name; p.Named = true; }
                        }
                        if (dup)
                        {
                            // 重名直接拒绝连接：客户端收到 ERROR NAMETAKEN 后断开并提示「昵称重复」
                            TrySend(p, $"{Msg.Error} {Msg.ErrorNameTaken} 昵称重复");
                            Log.Warn($"#{p.Id} 昵称重复：{name}，已拒绝连接");
                            p.Kick = true;
                            break;
                        }
                    }
                }
                BroadcastPlayers();
                break;
            }

            case Msg.Sync:
                lock (_gate)
                {
                    p.Synced = true;
                    // 新连接可能在其他人比赛中进入。先同步阶段，再允许客户端尝试准备。
                    string stage = _phase switch
                    {
                        Phase.LoadingAI => Msg.StageLoadingAI,
                        Phase.Playing => Msg.StagePlaying,
                        Phase.Ended => Msg.StageEnded,
                        _ => Msg.StageLobby
                    };
                    TrySend(p, $"{Msg.Phase} {stage} 0");
                    TrySend(p, Msg.Config + " " + BuildConfigJson());
                    TrySend(p, Msg.Packs + " " + string.Join(",", _packs.All.Select(x => x.name)));
                    BroadcastPlayers();
                    Log.Info($"#{p.Id} {p.Name} 已同步配置");
                }
                break;

            case Msg.Ready:
                lock (_gate)
                {
                    if (_phase == Phase.Lobby && p.Synced && _players.Contains(p))
                    {
                        p.Ready = parts.Length > 1 && (parts[1] == "1" || parts[1].Equals("true", StringComparison.OrdinalIgnoreCase));
                        Log.Info($"#{p.Id} {p.Name} 准备 = {p.Ready}");
                    }
                    BroadcastPlayers();
                    TryAutoStart();
                }
                break;

            case Msg.Pack:
                p.Pack = parts.Length > 1 ? parts[1] : "";
                break;

            // 输入：INPUT <tick> <mx> <mz> <yaw> <buttons>
            case Msg.Input:
            {
                // 结算后的 10 秒也要收输入：那时玩家还能自由移动
                if ((_phase != Phase.Playing && _phase != Phase.Ended) || p.BallId < 0) break;
                var f = line.Split(' ');
                if (f.Length < 6) break;

                if (!int.TryParse(f[1], out _)) break;
                float.TryParse(f[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mx);
                float.TryParse(f[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mz);
                float.TryParse(f[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var yaw);
                byte.TryParse(f[5], out var buttons);

                lock (_simGate)
                {
                    int id = p.BallId;
                    if (id < 0 || id >= _pendingInput.Length) break;
                    _pendingInput[id] = new InputState { MoveX = mx, MoveZ = mz, Yaw = yaw, Buttons = buttons };
                    _hasInput[id] = true;
                }
                break;
            }

            // 选卡：PICK <index>（0 起）。服务器发 EVT OFFER 后客户端才回这个。
            case Msg.Pick:
            {
                if (_phase != Phase.Playing || p.BallId < 0) break;
                if (!int.TryParse(parts.Length > 1 ? parts[1] : "0", out var pickIndex)) break;
                lock (_simGate)
                {
                    if (_world != null && _world.PickCard(p.BallId, pickIndex))
                        Log.Info($"#{p.Id} {p.Name} 选卡 #{pickIndex}");
                }
                break;
            }

            case Msg.Leave:
                // LEAVE 与断开可能相隔数帧，收到 LEAVE 即撤销参赛席位。
                lock (_gate)
                {
                    if (_phase == Phase.LoadingAI && _preloadPlayerIds.Contains(p.Id))
                    {
                        Log.Info("预加载中玩家离开，取消开局");
                        ResetLobby();
                    }
                    else DetachParticipantLocked(p);
                }
                break;

            case Msg.Result:
                p.Result = parts.Length > 1 ? parts[1].ToUpperInvariant() : "";
                break;

            case Msg.Ping:
                TrySend(p, Msg.Pong);
                break;

            case Msg.Bye:
                try { p.Close?.Invoke(); } catch { }
                break;

            default:
                break;
        }
    }

    // 以下席位操作由 _gate 串行化。只有开局分配了球的真人算在本局内。
    // 阵亡不释放席位，观战者可以继续看完。中途连进大厅的玩家没有 BallId。
    void DetachParticipantLocked(Player p)
    {
        if (p.BallId < 0 || _phase != Phase.Playing) return;
        lock (_simGate)
        {
            int id = p.BallId;
            p.BallId = -1;
            p.Ready = false;
            _hasInput[id] = false;
            _world.LeaveMatch(id);
        }
        Log.Info($"#{p.Id} {p.Name} 已离开本局");
        StopIfEmptyLocked();
        if (_phase == Phase.Playing && _players.Contains(p)) BroadcastPlayers();
    }

    void StopIfEmptyLocked()
    {
        if (_phase != Phase.Playing || !_cfg.match.autoStopWhenNoHumans) return;
        if (_players.Any(p => p.BallId >= 0)) return;
        Log.Info("本局已无真人玩家，自动停止对局并回到大厅");
        ResetLobby("no_humans");
    }

    public void SetAutoStopWhenNoHumans(bool enabled)
    {
        lock (_gate)
        {
            _cfg.match.autoStopWhenNoHumans = enabled;
            Log.Info($"无人自动停局 {(enabled ? "开" : "关")}");
            StopIfEmptyLocked();
        }
    }

    // ------------------------------------------------------------------ 状态机
    public void Tick()
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            var timeout = TimeSpan.FromSeconds(_cfg.server.playerTimeoutSeconds);
            for (int i = _players.Count - 1; i >= 0; i--)
            {
                var p = _players[i];
                if (now - p.LastSeenUtc > timeout)
                {
                    Log.Warn($"#{p.Id} {p.Name} 心跳超时，断开");
                    try { p.Close?.Invoke(); } catch { }
                    _players.RemoveAt(i);
                    DetachParticipantLocked(p);
                    BroadcastPlayers();
                }
            }

            switch (_phase)
            {
                case Phase.LoadingAI:
                {
                    // 预加载阶段人数/组成已经锁定；有玩家掉线就取消本次开局并回收 AI 进程。
                    bool playerLeft = false;
                    foreach (int id in _preloadPlayerIds)
                        if (!_players.Any(p => p.Id == id)) { playerLeft = true; break; }
                    if (playerLeft)
                    {
                        Log.Warn("AI 预加载中玩家掉线，取消本次开局并回到大厅");
                        ResetLobby();
                        break;
                    }

                    if (_preloadBrainHost == null || _preloadWorld == null)
                    {
                        ResetLobby();
                        break;
                    }

                    bool allReady = _preloadBrainHost.GetProgress(
                        TimeSpan.FromMilliseconds(_cfg.ai.readyTimeoutMs), out int ready, out int failed);
                    int total = _preloadBrainHost.TotalSessions;
                    int percent = total > 0 ? (int)Math.Round((ready + failed) * 100.0 / total) : 100;
                    if (percent != _lastLoadingPercent || allReady)
                    {
                        _lastLoadingPercent = percent;
                        float progress = total > 0 ? (ready + failed) / (float)total : 1f;
                        Broadcast($"{Msg.Phase} {Msg.StageLoadingAI} {progress:F3}");
                    }
                    if (allReady)
                    {
                        Log.Info($"AI 预加载完成：就绪 {ready}/{total}，失败/回退 {failed}");
                        StartMatchFromPreload();
                    }
                    break;
                }

                case Phase.Playing:
                    if (now >= _phaseUntilUtc)
                    {
                        Log.Warn("对局超时，强制结算");
                        EnterEnded("无（超时）");
                    }
                    break;

                case Phase.Ended:
                    if (now >= _phaseUntilUtc)
                    {
                        Broadcast(Msg.Exit);
                        Log.Info("结算结束，通知客户端退出");
                        foreach (var p in _players.ToList())
                        {
                            try { p.Close?.Invoke(); } catch { }
                        }
                        _players.Clear();
                        ResetLobby();
                    }
                    break;
            }
        }
    }

    void TryAutoStart()
    {
        lock (_gate)
        {
            if (_phase != Phase.Lobby) return;
            if (!_cfg.server.autoStart) return;
            if (_players.Count < _cfg.server.minPlayers) return;
            if (_players.Any(p => !p.Ready || !p.Synced)) return;
            BeginPreload();
        }
    }

    public void ForceStart()
    {
        lock (_gate)
        {
            if (_phase != Phase.Lobby) return;
            if (_players.Count == 0) { Log.Warn("没有玩家，无法开局"); return; }
            BeginPreload();
        }
    }

    /// <summary>
    /// 全员就绪后不再读秒：先锁定人数和地图/球数，启动外部 AI 进程并等待全部 ready。
    /// 加载期间只下发 PHASE loading_ai 进度，真正的 START/MATCH/MAP 在全部完成后才发。
    /// </summary>
    void BeginPreload()
    {
        _seed = _cfg.match.seed != 0 ? _cfg.match.seed : Random.Shared.Next(1000, 999_999_999);
        _winner = "";
        _phase = Phase.LoadingAI;
        _phaseUntilUtc = DateTime.MaxValue;
        _lastLoadingPercent = -1;

        var ordered = _players.OrderBy(p => p.Id).ToList();

        // 场上总球数：playerCount > 0 就按它，否则跟随「最大玩家数」。
        // AI 数 = 总球数 − 真人玩家数 —— 对局内不留空位。
        int totalBalls = _cfg.match.playerCount > 0 ? _cfg.match.playerCount : _cfg.server.maxPlayers;
        int humans = Math.Min(ordered.Count, totalBalls);
        int bots = Math.Max(0, totalBalls - humans);
        if (!_cfg.match.aiEnabled) bots = 0;

        var world = new World
        {
            Cfg = BuildSimSettings(),
            Cards = BuildCards()
        };
        world.Build(_seed, _cfg.map.cols, humans, bots);

        for (int i = 0; i < ordered.Count; i++)
            ordered[i].BallId = i < humans ? i : -1;

        // 把玩家昵称写进对局球名（世界默认是「玩家N」占位名）
        for (int i = 0; i < humans && i < ordered.Count; i++)
        {
            var b = world.GetBall(i);
            if (b == null) continue;
            var pn = (ordered[i].Name ?? "").Trim();
            if (!string.IsNullOrEmpty(pn)) b.Name = pn;
        }

        _preloadWorld = world;
        _preloadOrdered = ordered;
        _preloadPlayerIds = ordered.Select(p => p.Id).ToArray();

        Log.Info($"全部就绪（{ordered.Count} 人，AI={bots}）→ 预加载 AI（无读秒）");
        Broadcast($"{Msg.Phase} {Msg.StageLoadingAI} 0");
        BroadcastPlayers();

        try
        {
            _preloadBrainHost = new AiBrainHost(_cfg, _rootDir, world);
        }
        catch (Exception e)
        {
            Log.Error("AI 大脑初始化失败，全部使用内置 AI：" + e.Message);
            _preloadBrainHost = null;
        }

        if (_preloadBrainHost == null || _preloadBrainHost.TotalSessions == 0)
        {
            // 全是内置 AI（或外部大脑初始化失败）：没有 Python 要等，直接开局。
            StartMatchFromPreload();
            return;
        }

        Log.Info($"AI 预加载开始：外部进程 {_preloadBrainHost.TotalSessions} 个，等待全部 ready");
    }

    /// <summary>预加载完成（或没有外部 AI）后真正下发 START/MATCH/MAP 并启动模拟。</summary>
    void StartMatchFromPreload()
    {
        var world = _preloadWorld;
        var ordered = _preloadOrdered;
        var brainHost = _preloadBrainHost;
        if (world == null || ordered == null)
        {
            Log.Warn("预加载状态丢失，取消开局");
            ResetLobby();
            return;
        }

        _preloadWorld = null;
        _preloadOrdered = null;
        _preloadBrainHost = null;
        _preloadPlayerIds = Array.Empty<int>();
        _lastLoadingPercent = -1;

        _phase = Phase.Playing;
        _phaseUntilUtc = DateTime.UtcNow.AddSeconds(_cfg.match.maxMatchSeconds);
        _world = world;

        int humans = world.Balls.Count(b => !b.IsBot);
        int bots = world.Balls.Count(b => b.IsBot);
        string collapseDesc = _cfg.collapse.waveChunks != null && _cfg.collapse.waveChunks.Length > 0
            ? $"逐批 {_cfg.collapse.waveChunks.Length} 批 + 之后每批 {_cfg.collapse.chunksPerWave} 块"
            : $"{_cfg.EffectiveWaves} 批×{_cfg.collapse.chunksPerWave} 块";
        Log.Info($"开局：seed={_seed} 玩家={humans} AI={bots} 地图={_cfg.map.cols}×{_cfg.map.cols} 区块 崩塌={collapseDesc}");

        // 地图（一次性下发，客户端建图用）
        var blob = world.Map.Serialize();
        var b64 = Convert.ToBase64String(blob);
        const int chunk = 6000;
        int total = (b64.Length + chunk - 1) / chunk;

        // 先告诉客户端开局（seed），再发 MATCH/MAP —— 客户端按 START 触发"进入对局"
        void SendToParticipants(string line)
        {
            foreach (var p in ordered)
                if (p.BallId >= 0) TrySend(p, line);
        }
        SendToParticipants($"{Msg.Start} {_seed}");
        SendToParticipants($"{Msg.Match} {world.Balls.Count} {world.Map.Cols} {total}");
        SendToParticipants(BuildNamesLine(world));
        for (int i = 0; i < total; i++)
        {
            int len = Math.Min(chunk, b64.Length - i * chunk);
            SendToParticipants($"{Msg.Map} {i} {b64.Substring(i * chunk, len)}");
        }
        Log.Info($"地图已下发：{blob.Length} 字节 → base64 {b64.Length} 字符 / {total} 块");

        foreach (var p in ordered)
        {
            if (p.BallId < 0) continue;
            var b = world.GetBall(p.BallId);
            TrySend(p, $"{Msg.You} {p.BallId} {Uri.EscapeDataString(b?.Name ?? "玩家")}");
        }

        Broadcast($"{Msg.Phase} {Msg.StagePlaying} 0");
        BroadcastPlayers();

        _simulation = Task.Run(() => SimLoopAsync(world, brainHost));
    }

    /// <summary>60 Hz 权威模拟；每 3 tick（20 Hz）下发一次快照</summary>
    async Task SimLoopAsync(World world, AiBrainHost brainHost)
    {
        const double dt = 1.0 / 60;
        var sw = Stopwatch.StartNew();
        double last = 0, acc = 0;
        int snapCounter = 0, orbCounter = 0;

        try
        {
            // 正常结算期间继续移动。停局时 ResetLobby 会解绑世界，旧任务不得向新一局发包或结算。
            while (ReferenceEquals(_world, world))
            {
                await Task.Delay(3);
                double now = sw.Elapsed.TotalSeconds;
                acc = Math.Min(.25, acc + now - last);
                last = now;
                if (acc < dt) continue;

                while (acc >= dt)
                {
                    lock (_simGate)
                    {
                        if (!ReferenceEquals(_world, world)) return;
                        for (int i = 0; i < world.Balls.Count && i < _pendingInput.Length; i++)
                            if (_hasInput[i]) world.Balls[i].Input = _pendingInput[i];
                        brainHost?.ApplyInputs(world);
                        world.Step();
                        brainHost?.AfterStep(world);
                    }
                    acc -= dt;
                    snapCounter++;
                }

                lock (_simGate)
                {
                    if (!ReferenceEquals(_world, world)) return;
                    brainHost?.SendObservations(world);
                }
                if (snapCounter >= 3)
                {
                    snapCounter = 0;
                    bool withOrbs = ++orbCounter >= 10;
                    if (withOrbs) orbCounter = 0;
                    BroadcastSnapshot(world, withOrbs);
                }

                if (world.MatchOver)
                {
                    lock (_gate)
                    {
                        if (!ReferenceEquals(_world, world)) return;
                        if (_phase == Phase.Playing)
                        {
                            _winner = world.Winner;
                            Log.Info($"模拟结算：胜者={world.Winner}（#{world.WinnerId}）");
                            EnterEnded(world.Winner, world.WinnerId);
                        }
                    }
                }
            }
        }
        finally
        {
            try { brainHost?.Dispose(); } catch { }
        }
    }

    void BroadcastSnapshot(World world, bool withOrbs)
    {
        var events = new List<string>();
        string snapshot;
        lock (_simGate)
        {
            if (!ReferenceEquals(_world, world)) return;
            world.DrainEvents(events);
            snapshot = world.SnapshotLine();
        }
        string orbs = withOrbs ? world.OrbsLine() : null;
        Player[] recipients;
        lock (_gate)
        {
            if (!ReferenceEquals(_world, world)) return;
            recipients = _players.ToArray();
        }

        foreach (var e in events) LogKillEvent(world, e);
        // 网络写入不占用大厅或模拟锁。取得写锁后再次检查，避免 STOP 后夹入旧帧。
        foreach (var p in recipients)
        {
            lock (p.WriteGate)
            {
                if (!ReferenceEquals(_world, world)) return;
                foreach (var e in events) TrySend(p, e);
                TrySend(p, snapshot);
                if (orbs != null) TrySend(p, orbs);
            }
        }
    }

    /// <summary>把 EVT DIE 翻成命令行里的击杀播报（只记击杀，不刷状态大块日志）</summary>
    void LogKillEvent(World world, string e)
    {
        if (string.IsNullOrEmpty(e) || !e.StartsWith("EVT " + Evt.Die + " ", StringComparison.Ordinal)) return;
        var f = e.Split(' ');
        if (f.Length < 4 || !int.TryParse(f[2], out var victim) || !int.TryParse(f[3], out var killer)) return;

        var vb = world.GetBall(victim);
        string vn = vb != null && !string.IsNullOrEmpty(vb.Name) ? vb.Name : "球" + victim;
        if (killer >= 0 && killer != victim)
        {
            var kb = world.GetBall(killer);
            string kn = kb != null && !string.IsNullOrEmpty(kb.Name) ? kb.Name : "球" + killer;
            string cause = f.Length > 4 && f[4] == Evt.DieF.Terrain ? "地形杀" : "击杀";
            string reward = f.Length > 5 ? $"  经验 +{f[5]}" : "";
            Log.Info($"{cause}  {kn} → {vn}{reward}");
        }
        else
        {
            Log.Info($"{vn} 坠落阵亡");
        }
    }

    /// <summary>NAMES &lt;count&gt; &lt;ballId&gt;,&lt;escapedName&gt;|… —— 开局时把每个球的名字发给所有客户端</summary>
    string BuildNamesLine(World world)
    {
        var sb = new StringBuilder(Msg.Names).Append(Proto.Sep).Append(world.Balls.Count).Append(Proto.Sep);
        for (int i = 0; i < world.Balls.Count; i++)
        {
            var b = world.Balls[i];
            if (i > 0) sb.Append(Proto.ItemSep);
            sb.Append(b.Id).Append(Proto.ValueSep)
              .Append(Uri.EscapeDataString(string.IsNullOrEmpty(b.Name) ? ("球" + b.Id) : b.Name));
        }
        return sb.ToString();
    }

    void EnterEnded(string winner, int winnerId = -1)
    {
        _phase = Phase.Ended;
        _phaseUntilUtc = DateTime.UtcNow.AddSeconds(_cfg.match.postMatchSeconds);
        Log.Info($"对局结束：胜者={winner}（#{winnerId}），{_cfg.match.postMatchSeconds:F0} 秒后回大厅");
        Broadcast($"{Msg.End} {Uri.EscapeDataString(winner)} {_cfg.match.postMatchSeconds:F1} {winnerId}");
        Broadcast($"{Msg.Phase} {Msg.StageEnded} {_cfg.match.postMatchSeconds:F1}");
    }

    /// <summary>控制台 stop：立刻结束当前对局并回到大厅</summary>
    // 停服时 Tick 已停止，等模拟循环的 finally 回收外部 AI。
    public Task ShutdownAsync()
    {
        lock (_gate)
        {
            if (_phase != Phase.Lobby) ResetLobby("shutdown");
            return _simulation;
        }
    }

    public void StopMatch(string reason)
    {
        lock (_gate)
        {
            if (_phase == Phase.Lobby) { Log.Info("当前在大厅，无需结束"); return; }

            Log.Info($"控制台强制结束：{reason}");
            ResetLobby(reason);
        }
    }

    void ResetLobby(string stopReason = null)
    {
        // 预加载中取消/超时/玩家掉线：回收已经启动的 Python 进程，回到大厅重新准备。
        try { _preloadBrainHost?.Dispose(); } catch { }
        _preloadBrainHost = null;
        _preloadWorld = null;
        _preloadOrdered = null;
        _preloadPlayerIds = Array.Empty<int>();
        _lastLoadingPercent = -1;

        _phase = Phase.Lobby;
        _phaseUntilUtc = DateTime.MaxValue;
        _winner = "";
        lock (_simGate)
        {
            _world = null;
            Array.Clear(_hasInput);
            Array.Clear(_pendingInput);
            foreach (var p in _players)
            {
                p.Ready = false;
                p.Result = "";
                p.BallId = -1;
            }
        }
        if (stopReason != null) Broadcast($"{Msg.Stop} {Uri.EscapeDataString(stopReason)}");
        Broadcast($"{Msg.Phase} {Msg.StageLobby} 0");
        BroadcastPlayers();
    }

    // ------------------------------------------------------------------ 配置 → 模拟
    SimSettings BuildSimSettings()
    {
        var b = _cfg.ball;
        var c = _cfg.contact;

        return new SimSettings
        {
            ChunkCols = _cfg.map.cols,
            BigWeight = _cfg.map.zoneWeightBig, ParkourWeight = _cfg.map.zoneWeightParkour,
            MazeWeight = _cfg.map.zoneWeightMaze, VerticalWeight = _cfg.map.zoneWeightVertical,
            ChunkSize = _cfg.map.chunkSize,

            MaxHealth = b.maxHealth,
            Radius = b.radius,
            MoveForce = b.moveForce,
            MaxSpeed = b.maxSpeed,
            MoveDrag = b.moveDrag,
            JumpForce = b.jumpForce,
            HoverDuration = b.hoverDuration,
            HoverGravityScale = b.hoverGravityScale,
            SlamSpeed = b.slamSpeed,
            SlamGravityScale = b.slamGravityScale,
            SlamMaxDamage = b.slamMaxDamage,
            SlamMaxFallHeight = b.slamMaxFallHeight,
            DamageExponent = b.damageExponent,
            SlamRecovery = b.slamRecovery,
            SlamRadius = b.slamRadius,
            SlamExpandSpeed = b.slamExpandSpeed,
            SlamEdgeDamage = b.slamEdgeDamage,
            SlamFalloffExponent = b.slamFalloffExponent,
            SlamHeightTolerance = b.slamHeightTolerance,
            KnockbackForce = b.knockbackForce,
            DashSpeed = b.dashSpeed,
            DashDuration = b.dashDuration,
            DashCooldown = b.dashCooldown,

            MinContactDamage = c.minDamage,
            MaxContactDamage = c.maxDamage,
            MinContactSpeed = c.minSpeed,
            FullContactSpeed = c.fullSpeed,
            ContactCooldown = c.cooldown,
            MinKnockback = c.minKnockback,
            MaxKnockback = c.maxKnockback,
            StaggerTime = c.staggerTime,

            CollapseEnabled = _cfg.collapse.enabled,
            CollapseStartDelay = (float)_cfg.collapse.startDelaySeconds,
            CollapseChunksPerWave = _cfg.collapse.chunksPerWave,
            CollapseWaves = _cfg.EffectiveWaves,
            CollapseWaveChunks = _cfg.collapse.waveChunks,
            CollapseInterval = (float)_cfg.collapse.intervalSeconds,
            CollapseWarn = (float)_cfg.collapse.warnSeconds,
            CollapseRandomOrder = _cfg.collapse.order == "random",
            KillY = _cfg.collapse.killY,

            Shrines = _cfg.shrines,
            XpEnabled = _cfg.xp.enabled && _cfg.match.xpEnabled,
            OrbInterval = _cfg.xp.spawnIntervalSeconds,
            OrbPerSpawn = _cfg.xp.spawnPerTick,
            OrbMax = _cfg.xp.maxOrbs,
            OrbLifetime = _cfg.xp.lifetimeSeconds,
            OrbMagnetRange = _cfg.xp.magnetRange,
            OrbPickupRadius = _cfg.xp.pickupRadius,
            OrbPickupRadiusBot = _cfg.xp.pickupRadiusBot,
            OrbNormalMin = _cfg.xp.normalXpMin,
            OrbNormalMax = _cfg.xp.normalXpMax,
            OrbBigChance = _cfg.xp.bigChance,
            OrbBigMin = _cfg.xp.bigXpMin,
            OrbBigMax = _cfg.xp.bigXpMax,
            KillTransferRatio = _cfg.xp.killTransferRatio,
            TerrainKillTransferRatio = _cfg.xp.terrainKillTransferRatio,
            KillCreditWindow = _cfg.xp.terrainKillWindowSeconds,
            LevelXpTable = _cfg.xp.levelXpTable,
            OverflowStep = _cfg.xp.overflowStep,
            OverflowGrowth = _cfg.xp.overflowGrowth,

            CardBlueWeight = _cfg.upgrades.cardColorWeights.blue,
            CardPurpleWeight = _cfg.upgrades.cardColorWeights.purple,
            CardGoldWeight = _cfg.upgrades.cardColorWeights.gold,

            SkillCooldown = _cfg.skill.cooldownSeconds,
            SkillRadius = _cfg.skill.radius,
            SkillDamage = _cfg.skill.damage,
            SkillKnockback = _cfg.skill.knockbackForce,

            AiEnabled = _cfg.match.aiEnabled,
            AiMoveForce = _cfg.ai.moveForce,
            AiMaxSpeed = _cfg.ai.maxSpeed,
            AiDrag = _cfg.ai.moveDrag,
            AiAttackRange = _cfg.ai.attackRange,
            AiAttackCooldown = _cfg.ai.attackCooldown,
            AiSlamDamage = _cfg.ai.slamDamage,
            AiThreatRadius = _cfg.ai.threatRadius,

            Tick = 1f / 60f
        };
    }

    List<CardDef> BuildCards()
    {
        var list = new List<CardDef>();
        if (_cfg.upgrades?.cards == null) return list;

        foreach (var c in _cfg.upgrades.cards)
        {
            if (c == null || string.IsNullOrEmpty(c.id)) continue;
            var def = new CardDef
            {
                Id = c.id,
                Name = c.name,
                Desc = c.desc,
                Tree = c.tree,
                Requires = c.requires,
                Weight = c.weight,
                MaxStacks = Math.Max(1, c.maxStacks)
            };
            if (c.effects != null)
                foreach (var e in c.effects)
                    if (e != null && !string.IsNullOrEmpty(e.stat))
                        def.Effects.Add((e.stat, e.value));
            list.Add(def);
        }

        // 颜色不写在 JSON 里：由树归属 + 是否有后继推导。
        CardRules.AssignColors(list);
        return list;
    }

    // ------------------------------------------------------------------ 下行
    public void Broadcast(string line)
    {
        List<Player> snapshot;
        lock (_gate) snapshot = _players.ToList();
        foreach (var p in snapshot) TrySend(p, line);
    }

    public void BroadcastPlayers()
    {
        var sb = new StringBuilder(Msg.Players).Append(Proto.Sep);
        lock (_gate)
        {
            sb.Append(_players.Count);
            foreach (var p in _players)
            {
                sb.Append(' ')
                  .Append(p.Id).Append(',')
                  .Append(Uri.EscapeDataString(p.Name)).Append(',')
                  .Append(p.Ready ? '1' : '0').Append(',')
                  .Append(Uri.EscapeDataString(p.Pack ?? ""));
            }
            Broadcast(sb.ToString());
        }
    }

    public void PushConfig()
    {
        try
        {
            Broadcast("CONFIG " + BuildConfigJson());
            Broadcast("PACKS " + string.Join(",", _packs.All.Select(x => x.name)));
            Log.Info("配置已重新推送给所有客户端");
        }
        catch (Exception e)
        {
            Log.Error("推送配置失败：" + e.Message);
        }
    }

    /// <summary>
    /// CONFIG 的 JSON 选项。
    ///
    /// 客户端用 Unity 的 <c>JsonUtility</c> 反序列化，它**只认 public 字段、不认属性**，
    /// 所以 DTO 是字段式的；System.Text.Json 默认只序列化属性，这里必须打开 IncludeFields，
    /// 否则序列化出来是 `{}` 空对象（这个坑在 2026-12-13 第 40 轮踩过）。
    /// </summary>
    static readonly JsonSerializerOptions ConfigJsonOptions = new JsonSerializerOptions
    {
        IncludeFields = true
    };

    /// <summary>
    /// 把服务端配置映射成**客户端那份 DTO**（同一个物理文件，见 BallArena.Server.csproj 的 Compile Include）。
    ///
    /// 以前这里是匿名对象手写字段名，客户端是手抄 DTO —— 一端加字段，另一端毫无感知，
    /// 唯一的表现是「某个功能静默失效」（例如 authoritative / protocol 这两个字段服务器一直在发，
    /// 而客户端 DTO 里压根没有，读出来永远是 0）。
    /// 现在字段名和类型由编译器保证；漏赋值最多是默认值，不会再出现「发了但客户端读不到」。
    /// </summary>
    ClientConfig BuildConfigDto()
    {
        var dto = new ClientConfig
        {
            serverName = _cfg.server.serverName,
            minPlayers = _cfg.server.minPlayers,
            maxPlayers = _cfg.server.maxPlayers,
            authoritative = true,
            protocol = Proto.Version
        };

        dto.match.seed = _cfg.match.seed;
        dto.match.playerCount = _cfg.match.playerCount;
        dto.match.countdownSeconds = (float)_cfg.match.countdownSeconds;
        dto.match.postMatchSeconds = (float)_cfg.match.postMatchSeconds;
        dto.match.xpEnabled = _cfg.match.xpEnabled;
        dto.match.upgradeEnabled = _cfg.match.upgradeEnabled;
        dto.match.aiEnabled = _cfg.match.aiEnabled;
        dto.match.aiCount = _cfg.match.aiCount;
        dto.match.maxMatchSeconds = (float)_cfg.match.maxMatchSeconds;

        dto.map.cols = _cfg.map.cols;
        dto.map.rows = _cfg.map.rows;
        dto.map.chunkSize = _cfg.map.chunkSize;
        dto.map.zoneWeightBig = _cfg.map.zoneWeightBig;
        dto.map.zoneWeightParkour = _cfg.map.zoneWeightParkour;
        dto.map.zoneWeightMaze = _cfg.map.zoneWeightMaze;
        dto.map.zoneWeightVertical = _cfg.map.zoneWeightVertical;
        dto.map.mazeWallHeight = _cfg.map.mazeWallHeight;
        dto.map.verticalStepHeight = _cfg.map.verticalStepHeight;
        dto.map.spawnMinDistance = _cfg.map.spawnMinDistance;
        dto.map.boundaryWallHeight = _cfg.map.boundaryWallHeight;
        dto.map.platformHeights = _cfg.map.platformHeights;

        dto.collapse.enabled = _cfg.collapse.enabled;
        dto.collapse.startDelaySeconds = (float)_cfg.collapse.startDelaySeconds;
        dto.collapse.waves = _cfg.EffectiveWaves;
        dto.collapse.chunksPerWave = _cfg.collapse.chunksPerWave;
        dto.collapse.waveChunks = _cfg.collapse.waveChunks ?? new int[0];
        dto.collapse.intervalSeconds = (float)_cfg.collapse.intervalSeconds;
        dto.collapse.warnSeconds = (float)_cfg.collapse.warnSeconds;
        dto.collapse.order = _cfg.collapse.order;
        dto.collapse.killY = _cfg.collapse.killY;
        dto.collapse.chunkCount = _cfg.ChunkCount;

        var b = _cfg.ball;
        dto.ball.maxHealth = b.maxHealth;
        dto.ball.radius = b.radius;
        dto.ball.moveForce = b.moveForce;
        dto.ball.maxSpeed = b.maxSpeed;
        dto.ball.moveDrag = b.moveDrag;
        dto.ball.jumpForce = b.jumpForce;
        dto.ball.hoverDuration = b.hoverDuration;
        dto.ball.hoverGravityScale = b.hoverGravityScale;
        dto.ball.slamSpeed = b.slamSpeed;
        dto.ball.slamGravityScale = b.slamGravityScale;
        dto.ball.slamMaxDamage = b.slamMaxDamage;
        dto.ball.slamMaxFallHeight = b.slamMaxFallHeight;
        dto.ball.damageExponent = b.damageExponent;
        dto.ball.slamRecovery = b.slamRecovery;
        dto.ball.slamRadius = b.slamRadius;
        dto.ball.slamExpandSpeed = b.slamExpandSpeed;
        dto.ball.slamEdgeDamage = b.slamEdgeDamage;
        dto.ball.slamFalloffExponent = b.slamFalloffExponent;
        dto.ball.slamHeightTolerance = b.slamHeightTolerance;
        dto.ball.knockbackForce = b.knockbackForce;
        dto.ball.dashSpeed = b.dashSpeed;
        dto.ball.dashDuration = b.dashDuration;
        dto.ball.dashCooldown = b.dashCooldown;

        var c = _cfg.contact;
        dto.contact.minDamage = c.minDamage;
        dto.contact.maxDamage = c.maxDamage;
        dto.contact.minSpeed = c.minSpeed;
        dto.contact.fullSpeed = c.fullSpeed;
        dto.contact.cooldown = c.cooldown;
        dto.contact.minKnockback = c.minKnockback;
        dto.contact.maxKnockback = c.maxKnockback;
        dto.contact.staggerTime = c.staggerTime;

        var a = _cfg.ai;
        dto.ai.moveForce = a.moveForce;
        dto.ai.maxSpeed = a.maxSpeed;
        dto.ai.moveDrag = a.moveDrag;
        dto.ai.attackRange = a.attackRange;
        dto.ai.attackCooldown = a.attackCooldown;
        dto.ai.jumpForce = a.jumpForce;
        dto.ai.slamSpeed = a.slamSpeed;
        dto.ai.slamDamage = a.slamDamage;
        dto.ai.threatRadius = a.threatRadius;
        dto.ai.dodgeSpeedMul = a.dodgeSpeedMul;
        dto.ai.avoidVoid = a.avoidVoid;
        dto.ai.jumpOverWalls = a.jumpOverWalls;

        dto.shrines = _cfg.shrines;
        var x = _cfg.xp;
        dto.xp.enabled = x.enabled;
        dto.xp.spawnIntervalSeconds = x.spawnIntervalSeconds;
        dto.xp.spawnPerTick = x.spawnPerTick;
        dto.xp.maxOrbs = x.maxOrbs;
        dto.xp.initialBurst = x.initialBurst;
        dto.xp.lifetimeSeconds = x.lifetimeSeconds;
        dto.xp.magnetRange = x.magnetRange;
        dto.xp.pickupRadius = x.pickupRadius;
        dto.xp.pickupRadiusBot = x.pickupRadiusBot;
        dto.xp.normalXpMin = x.normalXpMin;
        dto.xp.normalXpMax = x.normalXpMax;
        dto.xp.bigChance = x.bigChance;
        dto.xp.bigXpMin = x.bigXpMin;
        dto.xp.bigXpMax = x.bigXpMax;
        dto.xp.killTransferRatio = x.killTransferRatio;
        dto.xp.terrainKillWindowSeconds = x.terrainKillWindowSeconds;
        dto.xp.levelXpTable = x.levelXpTable;
        dto.xp.overflowStep = x.overflowStep;
        dto.xp.overflowGrowth = x.overflowGrowth;

        dto.upgrades.enabled = _cfg.upgrades.enabled;
        dto.upgrades.cardsPerLevel = _cfg.upgrades.cardsPerLevel;
        dto.upgrades.cardColorWeights.blue = (float)_cfg.upgrades.cardColorWeights.blue;
        dto.upgrades.cardColorWeights.purple = (float)_cfg.upgrades.cardColorWeights.purple;
        dto.upgrades.cardColorWeights.gold = (float)_cfg.upgrades.cardColorWeights.gold;
        var cards = _cfg.upgrades.cards ?? Array.Empty<CardDto>();
        dto.upgrades.cards = new CardCfg[cards.Length];
        for (int i = 0; i < cards.Length; i++)
        {
            var sc = cards[i];
            var dc = new CardCfg
            {
                id = sc.id,
                name = sc.name,
                desc = sc.desc,
                tree = sc.tree,
                requires = sc.requires,
                weight = sc.weight,
                maxStacks = sc.maxStacks
            };
            var eff = sc.effects ?? Array.Empty<EffectDto>();
            dc.effects = new EffectCfg[eff.Length];
            for (int j = 0; j < eff.Length; j++)
                dc.effects[j] = new EffectCfg { stat = eff[j].stat, value = eff[j].value };
            dto.upgrades.cards[i] = dc;
        }

        dto.skill.cooldownSeconds = _cfg.skill.cooldownSeconds;
        dto.skill.radius = _cfg.skill.radius;
        dto.skill.damage = _cfg.skill.damage;
        dto.skill.knockbackForce = _cfg.skill.knockbackForce;

        var p = _cfg.presentation;
        dto.presentation.artStyle = p.artStyle;
        dto.presentation.masterVolume = p.masterVolume;
        dto.presentation.musicVolume = p.musicVolume;
        dto.presentation.sfxVolume = p.sfxVolume;
        dto.presentation.cameraOffsetX = p.cameraOffsetX;
        dto.presentation.cameraOffsetY = p.cameraOffsetY;
        dto.presentation.cameraOffsetZ = p.cameraOffsetZ;
        dto.presentation.cameraFar = p.cameraFar;
        dto.presentation.musicMode = p.musicMode;

        dto.packs.enabled = _cfg.packs.enabled;
        dto.packs.defaultPack = _cfg.packs.defaultPack;
        dto.packs.requireForReady = _cfg.packs.requireForReady;
        dto.packs.names = _packs.All.Select(q => q.name).ToArray();

        return dto;
    }

    string BuildConfigJson()
    {
        return JsonSerializer.Serialize(BuildConfigDto(), ConfigJsonOptions);
    }


    static bool TrySend(Player p, string line)
    {
        if (p?.Writer == null) return false;
        try
        {
            lock (p.WriteGate) p.Writer.WriteLine(line);
            return true;
        }
        catch
        {
            return false;
        }
    }

    static string Trim(string s, int max) => s.Length <= max ? s : s.Substring(0, max);
}
