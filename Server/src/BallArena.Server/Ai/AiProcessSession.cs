using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using BallArena.Sim;

namespace BallArena.Server;

/// <summary>
/// 一颗 AI 球的外部大脑会话：一个独立 Python 进程 + 有界 stdin/stderr 管道。
/// 模拟线程只读缓存动作；进程卡死或退出时由内置 BotThink 接管本局。
/// </summary>
internal sealed class AiProcessSession : IDisposable
{
    public readonly int BallId;
    public readonly string Brain;
    public int SentSeq;
    public int Decisions;
    public int LastSeq;
    public bool EverControlled;

    readonly Process _process;
    readonly Channel<string> _outbox;
    readonly CancellationTokenSource _cts = new();
    readonly Task _writeTask, _readTask, _errTask;
    readonly object _gate = new();
    readonly string _logName;
    readonly Stopwatch _clock = Stopwatch.StartNew();

    volatile bool _ready;
    volatile bool _failed;
    bool _disposed;
    bool _hasAction;
    bool _ttlExpiredLogged;
    bool _firstActionLogged;
    int _stderrLines;
    long _lastActionAt;
    float _moveX, _moveZ, _yaw;
    byte _pendingButtons;
    int _pendingPick = -1;

    public bool Ready => _ready;
    public bool Failed => _failed;

    AiProcessSession(Process process, int ballId, string brain)
    {
        _process = process;
        BallId = ballId;
        Brain = brain;
        _logName = $"AI#{ballId} {brain}";
        _outbox = Channel.CreateBounded<string>(new BoundedChannelOptions(8)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
        _writeTask = Task.Run(WriteLoopAsync);
        _readTask = Task.Run(ReadLoopAsync);
        _errTask = Task.Run(ReadErrorLoopAsync);
    }

    public static AiProcessSession Start(string python, string rootDir, string scriptPath, int ballId, string brain)
    {
        var psi = new ProcessStartInfo
        {
            FileName = python,
            WorkingDirectory = rootDir,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false)
        };
        psi.ArgumentList.Add("-u");
        psi.ArgumentList.Add(scriptPath);
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["PYTHONUTF8"] = "1";

        var process = Process.Start(psi);
        if (process == null) throw new InvalidOperationException("Process.Start 返回 null");
        return new AiProcessSession(process, ballId, brain);
    }

    public void SendRaw(string jsonLine)
    {
        if (_disposed || _failed) return;
        _outbox.Writer.TryWrite(jsonLine);
    }

    public void SendEnd()
    {
        if (_disposed) return;
        SendRaw("{\"v\":1,\"type\":\"end\"}");
    }

    public void Fail(string reason)
    {
        if (_failed) return;
        lock (_gate)
        {
            if (_failed) return;
            _failed = true;
        }
        Log.Warn($"{_logName} 失效：{reason}；本局后续使用内置 AI");
        try { _cts.Cancel(); } catch { }
        try { _process.StandardInput.Close(); } catch { }
    }

    async Task WriteLoopAsync()
    {
        try
        {
            await foreach (var line in _outbox.Reader.ReadAllAsync(_cts.Token))
            {
                await _process.StandardInput.WriteLineAsync(line.AsMemory(), _cts.Token);
                await _process.StandardInput.FlushAsync(_cts.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Fail("写入 stdin 失败：" + e.Message);
        }
    }

    async Task ReadLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var line = await _process.StandardOutput.ReadLineAsync(_cts.Token);
                if (line == null) break;
                if (line.Length == 0) continue;
                if (line.Length > 1_000_000)
                {
                    Log.Warn($"{_logName} stdout 行过长（{line.Length}），已忽略");
                    continue;
                }
                HandleLine(line);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (!_failed) Log.Warn($"{_logName} 读取 stdout 异常：{e.Message}");
        }
        finally
        {
            if (!_disposed && !_failed)
                Fail("stdout 已关闭或进程退出");
        }
    }

    async Task ReadErrorLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var line = await _process.StandardError.ReadLineAsync(_cts.Token);
                if (line == null) break;
                if (line.Length == 0) continue;
                if (Interlocked.Increment(ref _stderrLines) <= 20)
                    Log.Warn($"{_logName} stderr: {line}");
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    void HandleLine(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (!root.TryGetProperty("type", out var typeEl)) return;
            var type = typeEl.GetString();
            if (type == "ready")
            {
                lock (_gate)
                {
                    if (_failed) return;
                    _ready = true;
                }
                Log.Info($"{_logName} 已就绪");
                return;
            }
            if (type != "act") return;

            int seq = root.TryGetProperty("seq", out var seqEl) && seqEl.TryGetInt32(out var s) ? s : -1;
            if (seq < 0) return;

            float mx = 0f, mz = 0f;
            if (root.TryGetProperty("move", out var moveEl) && moveEl.ValueKind == JsonValueKind.Array && moveEl.GetArrayLength() >= 2)
            {
                if (moveEl[0].TryGetSingle(out var x) && moveEl[1].TryGetSingle(out var z)
                    && float.IsFinite(x) && float.IsFinite(z))
                {
                    float len = MathF.Sqrt(x * x + z * z);
                    if (len > 1e-4f)
                    {
                        if (len > 1f) { x /= len; z /= len; }
                        mx = x; mz = z;
                    }
                }
            }

            byte buttons = 0;
            if (root.TryGetProperty("press", out var pressEl) && pressEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in pressEl.EnumerateArray())
                {
                    if (p.ValueKind != JsonValueKind.String) continue;
                    var name = p.GetString();
                    if (string.Equals(name, "jump", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, "slam", StringComparison.OrdinalIgnoreCase))
                        buttons |= 1;
                    else if (string.Equals(name, "dash", StringComparison.OrdinalIgnoreCase))
                        buttons |= 2;
                    else if (string.Equals(name, "skill", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, "r", StringComparison.OrdinalIgnoreCase))
                        buttons |= 4;
                }
            }

            int pick = -1;
            if (root.TryGetProperty("pick", out var pickEl) && pickEl.ValueKind == JsonValueKind.Number
                && pickEl.TryGetInt32(out var pickValue) && pickValue >= 0)
                pick = pickValue;

            float yaw = mx * mx + mz * mz > 1e-6f ? MathF.Atan2(mx, mz) : 0f;
            if (root.TryGetProperty("yaw", out var yawEl) && yawEl.TryGetSingle(out var y) && float.IsFinite(y))
                yaw = y;

            lock (_gate)
            {
                if (_failed || !_ready) return;
                if (seq <= LastSeq || seq > SentSeq) return;
                LastSeq = seq;
                _moveX = mx; _moveZ = mz; _yaw = yaw;
                _pendingButtons |= buttons;
                if (pick >= 0) _pendingPick = pick;
                _hasAction = true;
                _lastActionAt = _clock.ElapsedTicks;
                _ttlExpiredLogged = false;
                Decisions++;
                if (!_firstActionLogged)
                {
                    _firstActionLogged = true;
                    EverControlled = true;
                    Log.Info($"{_logName} 开始控制（seq={seq}）");
                }
            }
        }
        catch (JsonException)
        {
            Log.Warn($"{_logName} 输出了非法 JSON，已忽略");
        }
        catch (Exception e)
        {
            Log.Warn($"{_logName} 动作解析异常：{e.Message}");
        }
    }

    public bool MaybeStarted(TimeSpan timeout, out string reason)
    {
        reason = "";
        if (_ready || _failed) return false;
        if (_clock.Elapsed > timeout)
        {
            reason = $"等待 ready 超过 {timeout.TotalMilliseconds:F0} ms";
            return true;
        }
        return false;
    }

    /// <summary>模拟线程每个 tick 调用：读取最新动作，一次性按下键在本 tick 消费。</summary>
    public bool TryTakeInput(int ttlMs, out InputState input)
    {
        input = default;
        lock (_gate)
        {
            if (_failed || !_ready || !_hasAction) return false;
            if ((double)(_clock.ElapsedTicks - _lastActionAt) / Stopwatch.Frequency * 1000.0 > ttlMs)
            {
                if (!_ttlExpiredLogged)
                {
                    _ttlExpiredLogged = true;
                    Log.Warn($"{_logName} 动作超时（>{ttlMs}ms），内置 AI 接管");
                }
                return false;
            }
            input = new InputState
            {
                MoveX = _moveX,
                MoveZ = _moveZ,
                Yaw = _yaw,
                Buttons = _pendingButtons
            };
            _pendingButtons = 0;
            return true;
        }
    }

    /// <summary>模拟线程取走一次选卡请求；没有请求返回 false。取走后立刻清空，避免重复应用。</summary>
    public bool TryTakePick(out int index)
    {
        index = -1;
        lock (_gate)
        {
            if (_failed || _pendingPick < 0) return false;
            index = _pendingPick;
            _pendingPick = -1;
            return true;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _ready = false;
        }
        if (!_failed && _firstActionLogged)
            Log.Info($"{_logName} 会话结束：决策={Decisions} 最后序号={LastSeq}");
        try { SendRaw("{\"v\":1,\"type\":\"end\"}"); } catch { }
        try { _outbox.Writer.TryComplete(); } catch { }
        try { _cts.Cancel(); } catch { }
        try { _process.StandardInput.Close(); } catch { }
        try
        {
            if (!_process.WaitForExit(300))
                _process.Kill(entireProcessTree: true);
        }
        catch { }
        try { _process.Dispose(); } catch { }
    }
}
