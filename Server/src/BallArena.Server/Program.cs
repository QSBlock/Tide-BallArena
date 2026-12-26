using System.Text;
using System.Text.Json;

namespace BallArena.Server;

/// <summary>
/// 服务器入口。
///
///   dotnet run --project src/BallArena.Server              （在 Server 目录）
///   BallArena.Server.exe --config config\server.json
///
/// 控制台命令：
///   list        看当前连接与准备状态
///   start       强制开始（autoStart=false 时用）
///   stop        强制结束当前对局，回到大厅
///   seed 12345  下一局用固定 seed
///   random      下一局改回随机 seed
///   reload      重新读配置并推送给所有客户端
///   packs       重扫资源包目录
///   quit        关掉服务器
/// </summary>
internal static class Program
{
    static ServerConfig _cfg;
    static PackStore _packs;
    static Lobby _lobby;
    static string _configPath;

    static async Task<int> Main(string[] args)
    {
        var baseDir = ArgValue(args, "--root") ?? AppContext.BaseDirectory;
        baseDir = Path.GetFullPath(baseDir);
        _configPath = ArgValue(args, "--config") ?? Path.Combine(baseDir, "config", "server.json");
        var quiet = args.Contains("--quiet");

        Console.OutputEncoding = Encoding.UTF8;
        Log.Init(Path.Combine(baseDir, "Logs", "server.log"), quiet);

        Log.Raw("=====================================================");
        Log.Raw("  小球对战 Demo —— 大厅服务器");
        Log.Raw("=====================================================");

        if (!File.Exists(_configPath))
        {
            Log.Error("找不到配置文件：" + _configPath);
            Log.Raw("把 config/server.json 放到服务器目录，或用 --config 指定路径。");
            return 2;
        }

        try
        {
            _cfg = ServerConfig.Load(_configPath);
        }
        catch (Exception e)
        {
            Log.Error($"配置错误：{e.Message}");
            return 2;
        }

        Log.Info($"配置：{_configPath}");
        string collapseDesc = _cfg.collapse.waveChunks != null && _cfg.collapse.waveChunks.Length > 0
            ? $"逐批 {_cfg.collapse.waveChunks.Length} 批 + 之后每批 {_cfg.collapse.chunksPerWave} 块"
            : $"{_cfg.EffectiveWaves} 批 × {_cfg.collapse.chunksPerWave} 块";
        Log.Info($"地图 {_cfg.map.cols}×{_cfg.map.rows} 区块 = {_cfg.map.cols * _cfg.map.chunkSize}×{_cfg.map.rows * _cfg.map.chunkSize} m，" +
                 $"崩塌 {collapseDesc}，" +
                 $"开局等 {_cfg.collapse.startDelaySeconds:F0}s，每批 {_cfg.collapse.intervalSeconds:F0}s + 预警 {_cfg.collapse.warnSeconds:F0}s");
        Log.Info($"最少玩家 {_cfg.server.minPlayers} 人，最多 {_cfg.server.maxPlayers} 人，" +
                 $"自动开局 {(_cfg.server.autoStart ? "开" : "关")}，胜出后 {_cfg.match.postMatchSeconds:F0}s 退出");
        Log.Info($"无人自动停局 {(_cfg.match.autoStopWhenNoHumans ? "开" : "关")}（参赛者观战期间保留对局）");
        AiRuntime.LogStartup(_cfg, baseDir);

        _packs = new PackStore(baseDir, _cfg.packs.directory);
        var packCount = _packs.Rescan();
        Log.Info($"资源包目录：{_packs.PackDirectory}（{packCount} 个包）");

        _lobby = new Lobby(_cfg, _packs, baseDir);

        using var cts = new CancellationTokenSource();
        var tasks = new List<Task>
        {
            Task.Run(() => _lobby.RunAsync(cts.Token)),
            Task.Run(() => PackHttp.RunAsync(_cfg, _packs, _lobby, cts.Token, cts.Cancel))
        };

        // 主循环：100 ms 一次状态机（开局/倒计时/结算/超时都靠它）
        var tickTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try { _lobby.Tick(); } catch (Exception e) { Log.Error("Tick 异常：" + e.Message); }
                await Task.Delay(100, CancellationToken.None);
            }
        });

        _ = Task.Run(() => ConsoleLoop(cts));

        try
        {
            // 任一监听失败，或 Kestrel 收到 SIGTERM，两个端口必须一起退出。
            await Task.WhenAny(tasks);
            cts.Cancel();
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Log.Error("服务异常退出：" + e.Message);
            return 1;
        }

        finally
        {
            cts.Cancel();
            await tickTask;
            await _lobby.ShutdownAsync();
        }
        return 0;
    }

    // ------------------------------------------------------------------ 控制台
    static void ConsoleLoop(CancellationTokenSource cts)
    {
        PrintHelp();
        while (!cts.IsCancellationRequested)
        {
            string line;
            try { line = Console.ReadLine(); }
            catch { return; }

            if (line == null) return;      // 没有标准输入（后台启动）就安静待着
            line = line.Trim();
            if (line.Length == 0) continue;

            var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            var cmd = parts[0].ToLowerInvariant();
            var rest = parts.Length > 1 ? parts[1].Trim() : "";

            switch (cmd)
            {
                case "help":
                case "?":
                    PrintHelp();
                    break;

                case "list":
                    Log.Raw($"阶段={_lobby.Phase}  连接={_lobby.PlayerCount}  胜者={(string.IsNullOrEmpty(_lobby.Winner) ? "-" : _lobby.Winner)}");
                    break;

                case "start":
                    _lobby.ForceStart();
                    break;

                case "stop":
                    _lobby.StopMatch("控制台 stop");
                    break;

                case "seed":
                    if (int.TryParse(rest, out var s) && s > 0)
                    {
                        _cfg.match.seed = s;
                        _cfg.Validate();
                        _lobby.PushConfig();
                        Log.Raw("下一局固定 seed = " + s);
                    }
                    else Log.Raw("用法：seed 12345");
                    break;

                case "random":
                    _cfg.match.seed = 0;
                    _lobby.PushConfig();
                    Log.Raw("下一局随机 seed");
                    break;

                case "reload":
                    try
                    {
                        _cfg = ServerConfig.Load(_configPath);
                        _lobby.SetAutoStopWhenNoHumans(_cfg.match.autoStopWhenNoHumans);
                        _packs.Rescan();
                        _lobby.PushConfig();
                        Log.Raw("配置已重载并推送");
                    }
                    catch (Exception e)
                    {
                        Log.Error("重载失败：" + e.Message);
                    }
                    break;

                case "packs":
                    var n = _packs.Rescan();
                    Log.Raw($"重扫完成，{n} 个包：" + string.Join(", ", _packs.All.Select(p => p.name)));
                    _lobby.PushConfig();
                    break;

                case "quit":
                case "exit":
                    Log.Raw("正在关闭服务器…");
                    cts.Cancel();
                    return;

                default:
                    Log.Raw("未知命令：" + cmd + "（help 看命令表）");
                    break;
            }
        }
    }

    static void PrintHelp()
    {
        Log.Raw("-----------------------------------------------------");
        Log.Raw(" 命令：list | start | stop | seed <n> | random | reload | packs | quit");
        Log.Raw("-----------------------------------------------------");
    }

    static string ArgValue(string[] args, string key)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }
}
