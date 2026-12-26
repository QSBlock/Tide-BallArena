using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;

namespace BallArena.Probe;

/// <summary>
/// 大厅验收探针：起 N 个假客户端，走完「连接 → 同步配置 → 准备 → 开局 → 上报胜出 → 结算 → 退出」。
/// 用法：dotnet run --project src\BallArena.Probe -- [host] [port] [count] [--verbose]
/// </summary>
internal static class Program
{
    static readonly object Out = new();
    static bool _verbose;

    static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        var host = args.Length > 0 && !args[0].StartsWith("--") ? args[0] : "127.0.0.1";
        var port = args.Length > 1 && int.TryParse(args[1], out var p) ? p : 7777;
        var count = args.Length > 2 && int.TryParse(args[2], out var c) ? c : 2;
        _verbose = args.Contains("--verbose");

        Say($"探针启动：{host}:{port}，{count} 个假客户端");

        var clients = new List<BotClient>();
        for (int i = 1; i <= count; i++)
        {
            var bot = new BotClient($"探针{i}", sendWin: i == 1);
            clients.Add(bot);
            try
            {
                await bot.ConnectAsync(host, port);
            }
            catch (Exception e)
            {
                Say($"!! {bot.Name} 连接失败：{e.Message}");
                return 1;
            }
        }

        var deadline = DateTime.UtcNow.AddSeconds(90);
        var results = await Task.WhenAll(clients.Select(c => c.RunAsync(deadline)));

        Say("");
        Say("================ 结果 ================");
        int ok = 0;
        foreach (var r in results)
        {
            Say($"{(r.success ? "通过" : "失败")}  {r.name}  配置={(r.gotConfig ? "收到" : "无")} MATCH={(r.gotMatch ? "有" : "无")} 地图块={r.mapChunks} 快照={r.snapshots} 事件={r.events} " +
                $"seed={r.seed} END={(string.IsNullOrEmpty(r.endLine) ? "无" : r.endLine)} " +
                $"EXIT={(r.gotExit ? "收到" : "无")} 消息数={r.lines}" +
                (string.IsNullOrEmpty(r.error) ? "" : " 错误=" + r.error));
            if (r.success) ok++;
        }

        Say($"================ {ok}/{results.Length} 通过 ================");
        return ok == results.Length ? 0 : 1;
    }

    static void Say(string s)
    {
        lock (Out) Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {s}");
    }

    internal static void Verbose(string s)
    {
        if (_verbose) Say("   " + s);
    }
}

internal sealed class BotClient
{
    public readonly string Name;
    readonly bool _sendWin;
    readonly ConcurrentQueue<string> _inbox = new();
    TcpClient _tcp;
    StreamWriter _writer;
    Task _readerTask;
    volatile bool _closed;

    public BotClient(string name, bool sendWin)
    {
        Name = name;
        _sendWin = sendWin;
    }

    public async Task ConnectAsync(string host, int port)
    {
        _tcp = new TcpClient { NoDelay = true };
        await _tcp.ConnectAsync(host, port);
        var stream = _tcp.GetStream();

        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

        // 单线程持续读，绝不并发调用 ReadLineAsync（否则 StreamReader 会抛「上一个读操作还没结束」）
        var reader = new StreamReader(stream, new UTF8Encoding(false), false, 8192);
        _readerTask = Task.Run(async () =>
        {
            try
            {
                while (!_closed)
                {
                    var line = await reader.ReadLineAsync();
                    if (line == null) break;
                    _inbox.Enqueue(line);
                }
            }
            catch { }
        });

        Send($"HELLO {Proto.Version} {Uri.EscapeDataString(Name)}");
    }

    void Send(string line)
    {
        if (_closed) return;
        Program.Verbose($"{Name} → {line}");
        try { _writer.WriteLine(line); } catch { _closed = true; }
    }

    public async Task<Result> RunAsync(DateTime deadline)
    {
        var res = new Result { name = Name };
        var pingTimer = DateTime.UtcNow.AddSeconds(2);
        var inputTimer = DateTime.UtcNow;
        var rng = new Random(Name.GetHashCode());
        bool sentReady = false;
        bool playing = false;
        int ballId = -1;

        try
        {
            while (DateTime.UtcNow < deadline)
            {
                if (DateTime.UtcNow >= pingTimer)
                {
                    Send("PING");
                    pingTimer = DateTime.UtcNow.AddSeconds(2);
                }

                // 对局中：30 Hz 发输入（这里就是个到处乱走的假人）
                if (playing && DateTime.UtcNow >= inputTimer)
                {
                    inputTimer = DateTime.UtcNow.AddMilliseconds(33);
                    float mx = (float)(rng.NextDouble() * 2 - 1);
                    float mz = (float)(rng.NextDouble() * 2 - 1);
                    float len = MathF.Sqrt(mx * mx + mz * mz);
                    if (len > 0.01f) { mx /= len; mz /= len; }
                    int buttons = rng.NextDouble() < 0.02 ? 1 : 0;
                    Send(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "INPUT 0 {0:0.###} {1:0.###} {2:0.###} {3}", mx, mz, MathF.Atan2(mx, mz), buttons));
                }

                if (_inbox.TryDequeue(out var line))
                {
                    res.lines++;
                    Program.Verbose($"{Name} ← {(line.Length > 120 ? line.Substring(0, 120) + "…" : line)}");
                    var head = line.Split(' ')[0];

                    switch (head)
                    {
                        case "WELCOME":
                            Send("SYNC");
                            break;

                        case "CONFIG":
                            res.gotConfig = true;
                            if (!sentReady)
                            {
                                sentReady = true;
                                Send("READY 1");
                            }
                            break;

                        case "PHASE":
                            if (line.Contains("playing")) playing = true;
                            break;

                        case "START":
                        {
                            var parts = line.Split(' ');
                            res.seed = parts.Length > 1 ? parts[1] : "";
                            Send("PACK neon-pack");
                            break;
                        }

                        case "MATCH":
                            res.gotMatch = true;
                            break;

                        case "MAP":
                            res.mapChunks++;
                            break;

                        case "YOU":
                            if (line.Split(' ').Length > 1 && int.TryParse(line.Split(' ')[1], out var bid)) ballId = bid;
                            break;

                        case "SNAP":
                            res.snapshots++;
                            res.lastSnap = line;
                            break;

                        case "EVT":
                            res.events++;
                            if (line.Contains("END")) playing = false;
                            break;

                        case "END":
                            res.endLine = line;
                            break;

                        case "STOP":
                            res.endLine = "STOP " + line;
                            break;

                        case "EXIT":
                            res.gotExit = true;
                            res.success = res.gotConfig && res.endLine != null;
                            _closed = true;
                            return res;

                        case "ERROR":
                            res.error = line;
                            break;
                    }
                }
                else
                {
                    await Task.Delay(50);
                }
            }
        }
        catch (Exception e)
        {
            res.error = e.GetType().Name + ": " + e.Message;
        }

        _closed = true;
        res.success = res.gotConfig && res.gotExit && res.endLine != null;
        if (!res.gotExit && string.IsNullOrEmpty(res.error)) res.error = "超时未收到 EXIT";
        return res;
    }

    public sealed class Result
    {
        public string name;
        public bool gotConfig;
        public bool gotExit;
        public bool gotMatch;
        public bool success;
        public string seed = "";
        public string endLine = "";
        public string error = "";
        public string lastSnap = "";
        public int lines;
        public int mapChunks;
        public int snapshots;
        public int events;
    }
}
