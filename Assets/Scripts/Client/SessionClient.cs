using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

/// <summary>
/// 与大厅服务器的 TCP 连接（UTF-8 文本行协议，一行一条消息）。
///
/// 线程模型：后台线程只负责 ReadLine 塞队列，所有解析与 Unity API 都在主线程 Update 里做。
/// 断开/超时都会触发 OnDisconnected，UI 据此回到连接页。
/// </summary>
public sealed class SessionClient : MonoBehaviour
{
    public enum State { Idle, Connecting, Lobby, Playing, Ended, Closed }

    public State state = State.Idle;
    public int MyId { get; private set; }
    public string ServerName { get; private set; } = "";
    public int MinPlayers { get; private set; } = 1;
    public int MaxPlayers { get; private set; } = 8;
    public string Host { get; private set; } = "";
    public int Port { get; private set; }
    public float LastPingMs { get; private set; }

    /// <summary>资源包地址。裸 TCP：http://host:(port+1)；WebSocket：与游戏同一个域名端口。</summary>
    public string HttpBase { get; private set; } = "";

    /// <summary>本次连接是否走 WebSocket（穿隧道）；false = 裸 TCP</summary>
    public bool UseWebSocket { get; private set; }
    public bool WebSocketTls { get; private set; }

    public sealed class PlayerInfo
    {
        public int id;
        public string name;
        public bool ready;
        public string pack;
        public override string ToString() => name + (ready ? " ✔" : "");
    }

    public event Action OnConnected;
    public event Action<string> OnConfigJson;              // 原始 JSON
    public event Action<List<string>> OnPackList;
    public event Action<List<PlayerInfo>> OnPlayers;
    public event Action<string, float> OnPhase;            // lobby / countdown / playing / ended
    public event Action<int> OnStart;                      // seed
    public event Action<string, float> OnEnd;              // winner, 退出倒计时
    public event Action OnExit;
    public event Action<string> OnStop;
    public event Action<string> OnDisconnected;
    public event Action<string> OnServerError;

    // ---- 权威对局（PvP）----
    public event Action<int, int, int> OnMatchInfo;        // 球数, 地图区块数, 地图分块总数
    public event Action<byte[]> OnMapReady;                // 地图二进制（解好 base64）
    public event Action<int, string> OnYou;                // 自己的球 id, 名字
    public event Action<string> OnSnapshot;                // SNAP 原文
    public event Action<string> OnMatchEvent;              // EVT 原文
    public event Action<string> OnOrbs;                    // ORBS 原文（经验点位置，0.5 秒一次）

    public bool Authoritative { get; private set; }
    public int MyBallId { get; private set; } = -1;

    /// <summary>读取服务器下发的球名（NAMES）；没有记录时退回「N 号球」</summary>
    public string GetBallName(int ballId)
    {
        if (ballNames.TryGetValue(ballId, out var n) && !string.IsNullOrEmpty(n)) return n;
        return (ballId + 1) + " 号球";
    }

    /// <summary>最近一次 END 里的胜者球 id（-1 = 服务器没发）。用来判断「是不是我赢了」。</summary>
    public int LastWinnerId { get; private set; } = -1;
    public int BallCount { get; private set; }
    public int MapCols { get; private set; }

    readonly System.Collections.Generic.Dictionary<int, string> mapChunks = new();
    readonly System.Collections.Generic.Dictionary<int, string> ballNames = new();
    int mapChunkTotal;
    int inputCounter;

    TcpClient tcp;
    WsStream wsStream;
    StreamWriter writer;
    // 每个连接有独立接收队列。旧读线程即使在重连后退出，也无法向新连接投递关闭事件。
    ConcurrentQueue<string> inbox = new();
    float pingTimer;
    float lastReceivedAt;
    const float SilenceTimeoutSeconds = 30f;

    // ------------------------------------------------------------------ 连接
    /// <summary>强制把域名解析到这个 IP（等价 curl --resolve）。命令行 --dns 设置，空=正常 DNS。</summary>
    public static string DnsOverride = "";
    public bool Connect(string host, int port, out string error)
        => Connect(host, port, false, false, out error);

    /// <summary>
    /// 建连接。useWs = true 走 WebSocket（wss://域名 /play，穿 Cloudflare 隧道）；
    /// 否则是裸 TCP（本机 / 局域网 / Tailscale）。
    /// 两条路径的共同点：最终都只给出一个 Stream，之后的行文本协议一字不改。
    /// </summary>
    public bool Connect(string host, int port, bool useWs, bool tls, out string error)
    {
        error = "";
        DisconnectInternal();

        Host = host;
        Port = port;
        UseWebSocket = useWs;
        WebSocketTls = tls;
        state = State.Connecting;

        try
        {
            Stream stream;

            if (useWs)
            {
                var ws = wsStream = new WsStream();
                if (!ws.Connect(host, port, "/play", tls, 10000, out error, DnsOverride))
                {
                    DisconnectInternal();
                    state = State.Closed;
                    return false;
                }
                stream = ws;

                // 隧道模式：资源包（/packs）和游戏（/play）是同一个域名同一个端口
                bool defaultPort = (tls && port == 443) || (!tls && port == 80);
                HttpBase = (tls ? "https://" : "http://") + host + (defaultPort ? "" : ":" + port);
            }
            else
            {
                tcp = new TcpClient();
                var ar = tcp.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(4000))
                {
                    error = "连接超时（服务器没开或地址不对）";
                    tcp.Close();
                    DisconnectInternal();
                    state = State.Closed;
                    return false;
                }
                tcp.EndConnect(ar);
                tcp.NoDelay = true;
                stream = tcp.GetStream();

                // 约定：HTTP 端口 = 游戏端口 + 1
                HttpBase = "http://" + host + ":" + (port + 1);
            }

            var reader = new StreamReader(stream, new UTF8Encoding(false), false, 8192);
            writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

            var queue = inbox;
            var thread = new Thread(() => ReadLoop(reader, queue)) { IsBackground = true, Name = "lobby-read" };
            thread.Start();

            ClientSettings.PlayerName = (ClientSettings.PlayerName ?? "").Trim();
            Send(Msg.Hello + Proto.Sep + Proto.Version + Proto.Sep + Uri.EscapeDataString(SafePlayerName()));
            lastReceivedAt = Time.realtimeSinceStartup;
            pingTimer = 2f;
            return true;
        }
        catch (Exception e)
        {
            error = e.Message;
            DisconnectInternal();
            state = State.Closed;
            return false;
        }
    }

    public void Disconnect()
    {
        if (state == State.Idle || state == State.Closed) return;
        Send(Msg.Bye);
        DisconnectInternal();
        state = State.Idle;
        OnDisconnected?.Invoke("已主动断开");
    }

    void ClearMatch()
    {
        MyBallId = LastWinnerId = -1;
        BallCount = MapCols = mapChunkTotal = inputCounter = 0;
        mapChunks.Clear();
        ballNames.Clear();
    }

    void DisconnectInternal()
    {
        inbox = new ConcurrentQueue<string>();
        try { tcp?.Close(); } catch { }
        try { wsStream?.Dispose(); } catch { }
        try { writer?.Dispose(); } catch { }
        wsStream = null;
        writer = null;
        tcp = null;
        ClearMatch();
        MyId = Port = MinPlayers = MaxPlayers = 0;
        Host = ServerName = HttpBase = "";
        Authoritative = UseWebSocket = WebSocketTls = false;
        LastPingMs = PingSentAt = pingTimer = lastReceivedAt = 0;
    }

    static void ReadLoop(StreamReader reader, ConcurrentQueue<string> queue)
    {
        try
        {
            using (reader)
            {
                string line;
                while ((line = reader.ReadLine()) != null) queue.Enqueue(line);
            }
        }
        catch (Exception) { /* 主线程统一清理断开的连接 */ }
        finally { queue.Enqueue("__CLOSED__"); }
    }

    // ------------------------------------------------------------------ 发送
    public void Send(string line)
    {
        if (writer == null) return;
        try { lock (writer) writer.WriteLine(line); }
        catch (Exception) { inbox.Enqueue("__CLOSED__"); }
    }

    public void RequestSync() => Send(Msg.Sync);
    public void SetReady(bool on) => Send(Msg.Ready + Proto.Sep + (on ? "1" : "0"));
    public void SelectPack(string pack) => Send(Msg.Pack + Proto.Sep + (pack ?? ""));
    public void ReportWin() => Send(Msg.Result + " WIN");
    public void ReportLose() => Send(Msg.Result + " LOSE");

    /// <summary>选强化卡（服务器发 OFFER 后回这个，index 0 起）</summary>
    public void SendPick(int index) => Send(Msg.Pick + Proto.Sep + index);

    /// <summary>退出对局（回标题页）。不关客户端 —— 服务器只会把这个玩家的球拿走。</summary>
    public void SendLeave() => Send(Msg.Leave);

    /// <summary>
    /// 发输入（PvP）：方向是世界空间单位向量，buttons bit0 跳跃/下砸、bit1 冲刺、bit2 主动技能。
    /// 30 Hz 就够了 —— 服务器按 60 Hz 跑，输入在两帧之间保持不变。
    /// </summary>
    public void SendInput(Vector3 move, float yaw, byte buttons)
    {
        if (state != State.Playing) return;
        inputCounter++;
        var m = move.sqrMagnitude > 1f ? move.normalized : move;
        Send(string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "INPUT {0} {1:0.###} {2:0.###} {3:0.###} {4}",
            inputCounter, m.x, m.z, yaw, buttons));
    }

    // ------------------------------------------------------------------ 主线程
    void Update()
    {
        if (state == State.Idle || state == State.Closed) return;

        pingTimer -= Time.unscaledDeltaTime;
        if (pingTimer <= 0f)
        {
            pingTimer = 2f;
            Send(Msg.Ping);
            PingSentAt = Time.realtimeSinceStartup;
        }

        while (inbox.TryDequeue(out var line))
        {
            if (line == "__CLOSED__")
            {
                ConnectionLost("服务器连接已关闭");
                return;
            }
            lastReceivedAt = Time.realtimeSinceStartup;
            HandleLine(line);
        }

        // 网络中断时 TCP 可能暂时没有 EOF。每两秒发送的 PING 正常会收到 PONG。
        if (writer != null && Time.realtimeSinceStartup - lastReceivedAt >= SilenceTimeoutSeconds)
            ConnectionLost("服务器响应超时");
    }

    void ConnectionLost(string reason)
    {
        DisconnectInternal();
        state = State.Closed;
        OnDisconnected?.Invoke(reason);
    }

    float PingSentAt;

    void HandleLine(string line)
    {
        if (string.IsNullOrEmpty(line)) return;

        int sp = line.IndexOf(' ');
        string head = sp < 0 ? line : line.Substring(0, sp);
        string body = sp < 0 ? "" : line.Substring(sp + 1);

        switch (head)
        {
            case Msg.Welcome:
            {
                var p = body.Split(' ');
                if (p.Length >= 1 && int.TryParse(p[0], out var id)) MyId = id;
                if (p.Length >= 2) ServerName = Uri.UnescapeDataString(p[1]);
                if (p.Length >= 3 && int.TryParse(p[2], out var mn)) MinPlayers = mn;
                if (p.Length >= 4 && int.TryParse(p[3], out var mx)) MaxPlayers = mx;

                state = State.Lobby;
                OnConnected?.Invoke();
                RequestSync();
                break;
            }

            case Msg.Config:
                OnConfigJson?.Invoke(body);
                try
                {
                    var cfgHead = JsonUtility.FromJson<AuthFlag>(body);
                    if (cfgHead != null)
                    {
                        Authoritative = cfgHead.authoritative;
                        // 字段错位不会抛异常，只会让某个功能静默失效（血条读成经验条那种）。
                        // 服务器本该在 HELLO 就按版本拒绝，这里是第二道保险。
                        if (cfgHead.protocol != 0 && cfgHead.protocol != Proto.Version)
                            Debug.LogError($"[Session] 协议不符：服务器 v{cfgHead.protocol}，客户端 v{Proto.Version}" +
                                           " —— 请更新客户端或服务器，否则会出现「某功能没反应」的怪症");
                    }
                }
                catch { }
                break;

            case Msg.Match:
            {
                var p = body.Split(' ');
                if (p.Length >= 3)
                {
                    int.TryParse(p[0], out var balls);
                    int.TryParse(p[1], out var cols);
                    int.TryParse(p[2], out var chunks);
                    BallCount = balls;
                    MapCols = cols;
                    mapChunkTotal = chunks;
                    mapChunks.Clear();
                    ballNames.Clear();
                    Debug.Log($"[Session] MATCH：{balls} 个球，{cols}×{cols} 区块，地图 {chunks} 块");
                    OnMatchInfo?.Invoke(balls, cols, chunks);
                }
                break;
            }

            case Msg.Names:
            {
                // NAMES <count> <ballId>,<escapedName>|<...>
                var p = body.Split(' ');
                if (p.Length >= 2)
                {
                    ballNames.Clear();
                    var items = p[1].Split(Proto.ItemSep);
                    for (int i = 0; i < items.Length; i++)
                    {
                        var f = items[i].Split(Proto.ValueSep);
                        if (f.Length < 2 || !int.TryParse(f[0], out var bid)) continue;
                        ballNames[bid] = Uri.UnescapeDataString(f[1]);
                    }
                }
                break;
            }

            case Msg.Map:
            {
                int sp2 = body.IndexOf(' ');
                if (sp2 <= 0) break;
                if (!int.TryParse(body.Substring(0, sp2), out var idx)) break;

                mapChunks[idx] = body.Substring(sp2 + 1);
                if (mapChunkTotal > 0 && mapChunks.Count >= mapChunkTotal)
                {
                    var sb = new StringBuilder();
                    for (int i = 0; i < mapChunkTotal; i++)
                        if (mapChunks.TryGetValue(i, out var piece)) sb.Append(piece);

                    byte[] blob = null;
                    try { blob = Convert.FromBase64String(sb.ToString()); }
                    catch (Exception e) { Debug.LogError("[Session] 地图 base64 解码失败：" + e.Message); }

                    mapChunks.Clear();
                    if (blob != null)
                    {
                        Debug.Log($"[Session] 地图数据就绪：{blob.Length} 字节");
                        OnMapReady?.Invoke(blob);
                    }
                }
                break;
            }

            case Msg.You:
            {
                var p = body.Split(' ');
                if (p.Length >= 1 && int.TryParse(p[0], out var youId)) MyBallId = youId;
                var name = p.Length >= 2 ? Uri.UnescapeDataString(p[1]) : "";
                Debug.Log($"[Session] 我是 {MyBallId} 号球（{name}）");
                OnYou?.Invoke(MyBallId, name);
                break;
            }

            case Msg.Snap:
                OnSnapshot?.Invoke(body);
                break;

            case Msg.Orbs:
                OnOrbs?.Invoke(body);
                break;

            case Msg.Evt:
                OnMatchEvent?.Invoke(body);
                break;

            case Msg.Packs:
                OnPackList?.Invoke(new List<string>(body.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)));
                break;

            case Msg.Players:
                OnPlayers?.Invoke(ParsePlayers(body));
                break;

            case Msg.Phase:
            {
                var p = body.Split(' ');
                float remain = 0;
                if (p.Length >= 2) float.TryParse(p[1], System.Globalization.NumberStyles.Float,
                                                  System.Globalization.CultureInfo.InvariantCulture, out remain);
                var phase = p.Length >= 1 ? p[0] : "lobby";
                state = phase == Msg.StagePlaying ? State.Playing : (phase == Msg.StageEnded ? State.Ended : State.Lobby);
                if (phase == Msg.StageLobby) ClearMatch();
                OnPhase?.Invoke(phase, remain);
                break;
            }

            case Msg.Start:
            {
                int seed = 0;
                if (!int.TryParse(body.Trim(), out seed)) seed = 0;
                state = State.Playing;
                OnStart?.Invoke(seed);
                break;
            }

            case Msg.End:
            {
                var p = body.Split(' ');
                var winner = p.Length >= 1 ? Uri.UnescapeDataString(p[0]) : "";
                float secs = 10f;
                if (p.Length >= 2) float.TryParse(p[1], System.Globalization.NumberStyles.Float,
                                                  System.Globalization.CultureInfo.InvariantCulture, out secs);
                int winnerId = -1;
                if (p.Length >= 3) int.TryParse(p[2], out winnerId);
                LastWinnerId = winnerId;
                state = State.Ended;
                OnEnd?.Invoke(winner, secs);
                break;
            }

            case Msg.Exit:
                OnExit?.Invoke();
                break;

            case Msg.Stop:
                state = State.Lobby;
                ClearMatch();
                OnStop?.Invoke(body == "no_humans" ? "本局已无真人玩家" : Uri.UnescapeDataString(body));
                break;

            case Msg.Error:
                OnServerError?.Invoke(body);
                break;

            case Msg.Pong:
                LastPingMs = Mathf.Max(0f, (Time.realtimeSinceStartup - PingSentAt) * 1000f);
                break;
        }
    }

    static List<PlayerInfo> ParsePlayers(string body)
    {
        var res = new List<PlayerInfo>();
        var parts = body.Split(' ');
        int start = 0;
        int.TryParse(parts[0], out _);   // 人数，忽略

        for (int i = 1; i < parts.Length; i++)
        {
            var f = parts[i].Split(',');
            if (f.Length < 2) continue;
            var pi = new PlayerInfo
            {
                id = int.TryParse(f[0], out var id) ? id : 0,
                name = Uri.UnescapeDataString(f[1]),
                ready = f.Length > 2 && f[2] == "1",
                pack = f.Length > 3 ? Uri.UnescapeDataString(f[3]) : ""
            };
            res.Add(pi);
            start++;
        }
        return res;
    }

    void OnDestroy() => DisconnectInternal();

    static string SafePlayerName()
    {
        // 连接页输入的昵称优先；自动连接（命令行 --server）没填时退回设备名
        var n = (ClientSettings.PlayerName ?? "").Trim();
        if (string.IsNullOrEmpty(n)) n = SystemInfo.deviceName;
        if (string.IsNullOrEmpty(n)) n = "玩家";
        return n.Length > 24 ? n.Substring(0, 24) : n;
    }
}

/// <summary>
/// 协议版本（保留旧名字做兼容）。
///
/// 真身是 <see cref="Proto.Version"/> —— 那个常量和服务器编译的是**同一个文件**，
/// 不可能再出现「客户端写 2、服务器写 3」这种靠人记同步的事。
/// </summary>
public static class LobbyProtocol
{
    public const int Version = Proto.Version;
}

/// <summary>
/// 只用来读 CONFIG 里的两个头部标记：服务器是否权威、协议版本。
///
/// 用轻量类而不是整份 ClientConfig，是因为 CONFIG 有 90 多个字段，
/// 这里只关心握手的两个。JsonUtility 会忽略不认识的字段。
/// </summary>
[System.Serializable]
public class AuthFlag
{
    public bool authoritative;
    public int protocol;
}
