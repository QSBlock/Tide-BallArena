using System.Diagnostics;
using System.Text.Json;
using BallArena.Sim;

namespace BallArena.Server;

/// <summary>
/// AI 外部大脑的总管：
///   1) 开局按 ai.brain 权重给每颗 AI 球抽一个大脑；
///   2) 每颗外部大脑启动一个独立 Python 进程；
///   3) 每帧把最新动作写回 Ball.Input，进程失效时交回内置 BotThink；
///   4) 定期推送 init/obs，进程在下一局重新抽取和启动。
/// </summary>
public sealed class AiBrainHost : IDisposable
{
    readonly ServerConfig _cfg;
    readonly string _rootDir;
    readonly List<AiProcessSession> _sessions = new();
    readonly Dictionary<int, AiProcessSession> _byBall = new();
    readonly List<string> _recentEvents = new();
    readonly string _mapB64;
    readonly int _decisionHz;
    readonly int _obsEveryTicks;
    readonly int _ttlMs;
    int _eventSeen;
    int _lastObsTick = -999;
    bool _disposed;
    readonly bool _diag = Environment.GetEnvironmentVariable("BALLARENA_AI_DIAG") == "1";
    long _lastObsSentAt;
    int _diagObsRounds;

    public AiBrainHost(ServerConfig cfg, string rootDir, World world)
    {
        _cfg = cfg;
        _rootDir = rootDir;
        _decisionHz = cfg.ai.decisionHz;
        _obsEveryTicks = Math.Max(1, (int)Math.Round(60.0 / Math.Max(1, _decisionHz)));
        _ttlMs = cfg.ai.actionTtlMs;
        _mapB64 = Convert.ToBase64String(world.Map.Serialize());
        ChooseAndStart(world);
    }

    /// <summary>外部大脑需要加载的进程数（0 = 全部 builtin，可立即开局）。</summary>
    public int TotalSessions => _sessions.Count;

    /// <summary>对局开始前轮询：把等待 ready 超时的会话标记为失败，返回当前加载进度。</summary>
    public bool GetProgress(TimeSpan readyTimeout, out int ready, out int failed)
    {
        ready = 0;
        failed = 0;
        foreach (var s in _sessions)
        {
            if (!s.Ready && !s.Failed && s.MaybeStarted(readyTimeout, out var reason))
                s.Fail(reason);
            if (s.Ready) ready++;
            else if (s.Failed) failed++;
        }
        return ready + failed >= _sessions.Count;
    }

    void ChooseAndStart(World world)
    {
        var table = new List<(string name, double weight)>();
        double total = 0;
        if (_cfg.ai.brain != null)
        {
            foreach (var kv in _cfg.ai.brain)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || !double.IsFinite(kv.Value) || kv.Value <= 0) continue;
                table.Add((kv.Key.Trim(), kv.Value));
                total += kv.Value;
            }
        }

        bool needExternal = table.Any(kv => !string.Equals(kv.name, "builtin", StringComparison.OrdinalIgnoreCase));
        string python = null;
        if (needExternal)
        {
            // Redirected process pipes on Windows occupy pool workers while waiting for data.
            if (OperatingSystem.IsWindows()) {
                ThreadPool.GetMinThreads(out int workers,out int io);
                ThreadPool.SetMinThreads(Math.Max(workers,world.Balls.Count*3+8),io);
            }
            if (AiRuntime.TryResolvePython(_rootDir, _cfg.ai.python, out python, out var pythonVersion,
                    out var bundled, out var usedFallback))
            {
                string origin = bundled ? "，发布包内置" : "";
                if (!bundled && usedFallback)
                    Log.Warn($"AI 外部大脑：ai.python=\"{_cfg.ai.python}\" 不可用，本局自动改用 {python}（{pythonVersion}）");
                else
                    Log.Info($"AI 外部大脑：Python = {python}（{pythonVersion}{origin}）");
            }
            else
            {
                python = null;
                Log.Error($"AI 外部大脑：找不到可用的 Python 3.10+（ai.python=\"{_cfg.ai.python}\"，已尝试发布包内置 runtime/python 与系统 python / python3 / py），" +
                          "本局全部回退内置 BotThink；Windows 请使用带 runtime 的新发布包，Linux 请安装 Python 3 或把 ai.python 设为 python3 / 绝对路径");
            }
        }

        // 独立随机数：只影响大脑抽签，不扰动地图/玩法的 Rng 序列。
        var rng = new Random(unchecked(world.Seed * 31 + 0x51ED27));
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int botIndex = 0;

        foreach (var ball in world.Balls)
        {
            if (!ball.IsBot) continue;

            string picked = "builtin";
            if (table.Count > 0 && total > 0)
            {
                double roll = rng.NextDouble() * total;
                foreach (var (name, weight) in table)
                {
                    roll -= weight;
                    if (roll < 0)
                    {
                        picked = name;
                        break;
                    }
                }
            }

            string actual = picked;
            if (picked != "builtin")
            {
                if (!IsValidBrainName(picked))
                {
                    Log.Warn($"AI 抽签：botIndex={botIndex} ball=#{ball.Id} 的 brain 名不合法（{picked}），改用 builtin");
                    actual = "builtin";
                }
                else
                {
                    string script = Path.Combine(_rootDir, "ai", "brains", picked + ".py");
                    if (!File.Exists(script))
                    {
                        Log.Warn($"AI 抽签：botIndex={botIndex} ball=#{ball.Id} 抽到 {picked}，但脚本不存在：{script}；改用 builtin");
                        actual = "builtin";
                    }
                    else if (python == null)
                    {
                        actual = "builtin";
                    }
                    else
                    {
                        try
                        {
                            var session = AiProcessSession.Start(
                                python, _rootDir, script, ball.Id, picked);
                            _sessions.Add(session);
                            _byBall[ball.Id] = session;
                            session.SendRaw(BuildInitJson(world, ball, picked, botIndex));
                        }
                        catch (Exception e)
                        {
                            Log.Error($"AI 启动失败（ball=#{ball.Id} brain={picked}）：{e.Message}；改用 builtin");
                            actual = "builtin";
                        }
                    }
                }
            }

            Count(counts, actual);
            Log.Info($"AI 大脑抽签：botIndex={botIndex} ball=#{ball.Id} -> {actual}");
            botIndex++;
        }

        string countDesc = counts.Count == 0
            ? "全部 builtin"
            : string.Join("，", counts.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}×{kv.Value}"));
        Log.Info($"AI 大脑启动：外部进程 {_sessions.Count} 个；抽取结果 {countDesc}；决策 {_decisionHz}Hz，动作 TTL {_ttlMs}ms");
    }

    static void Count(Dictionary<string, int> counts, string name)
    {
        counts.TryGetValue(name, out var n);
        counts[name] = n + 1;
    }

    static bool IsValidBrainName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 64) return false;
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-') continue;
            return false;
        }
        return true;
    }

    string BuildInitJson(World world, Ball self, string brain, int botIndex)
    {
        var cfg = world.Cfg;
        var msg = new
        {
            v = 1,
            type = "init",
            brain,
            bot_index = botIndex,
            ball_id = self.Id,
            match = new
            {
                seed = world.Seed,
                tick_rate = 60,
                decision_hz = _decisionHz
            },
            rules = new
            {
                actions = new[]
                {
                    new { id = "jump", kind = "press" },
                    new { id = "slam", kind = "press" },
                    new { id = "dash", kind = "press" },
                    new { id = "skill", kind = "press" },
                    new { id = "pick", kind = "choice" }
                },
                ball = new
                {
                    radius = R(cfg.Radius),
                    max_speed = R(cfg.MaxSpeed),
                    move_force = R(cfg.MoveForce),
                    jump_force = R(cfg.JumpForce),
                    hover_duration = R(cfg.HoverDuration),
                    hover_gravity_scale = R(cfg.HoverGravityScale),
                    slam_speed = R(cfg.SlamSpeed),
                    slam_radius = R(cfg.SlamRadius),
                    slam_expand_speed = R(cfg.SlamExpandSpeed),
                    slam_height_tolerance = R(cfg.SlamHeightTolerance),
                    slam_max_damage = R(cfg.SlamMaxDamage),
                    dash_speed = R(cfg.DashSpeed),
                    dash_duration = R(cfg.DashDuration),
                    dash_cooldown = R(cfg.DashCooldown),
                    contact_cooldown = R(cfg.ContactCooldown),
                    stagger_time = R(cfg.StaggerTime),
                    kill_y = R(cfg.KillY)
                },
                skill = new
                {
                    cooldown = R(cfg.SkillCooldown),
                    radius = R(cfg.SkillRadius),
                    damage = R(cfg.SkillDamage),
                    knockback_force = R(cfg.SkillKnockback)
                },
                xp = new
                {
                    enabled = cfg.XpEnabled,
                    orb_magnet_range = R(cfg.OrbMagnetRange),
                    orb_pickup_radius_bot = R(cfg.OrbPickupRadiusBot),
                    kill_transfer_ratio = R(cfg.KillTransferRatio),
                    level_xp_table = cfg.LevelXpTable,
                    overflow_step = cfg.OverflowStep,
                    overflow_growth = cfg.OverflowGrowth
                },
                collapse = new
                {
                    enabled = cfg.CollapseEnabled,
                    start_delay = R(cfg.CollapseStartDelay),
                    interval = R(cfg.CollapseInterval),
                    warn = R(cfg.CollapseWarn),
                    waves = cfg.CollapseWaves
                },
                map = new
                {
                    cols = world.Map.Cols,
                    cells = world.Map.Cells,
                    cells_per_chunk = MapData.CellsPerChunk,
                    chunk_count = world.Map.ChunkCount,
                    format = "MapBlob/1",
                    b64 = _mapB64
                }
            }
        };
        return JsonSerializer.Serialize(msg);
    }

    /// <summary>每个模拟 tick 之后调用：收集本 tick 新增的事件，供下一次 obs 使用。</summary>
    public void AfterStep(World world)
    {
        if (_disposed) return;
        var ev = world.Events;
        int count = ev.Count;
        if (count < _eventSeen) _eventSeen = 0;
        for (int i = _eventSeen; i < count; i++)
        {
            _recentEvents.Add(ev[i]);
            if (_recentEvents.Count > 80) _recentEvents.RemoveAt(0);
        }
        _eventSeen = count;
    }

    /// <summary>模拟线程在每个 tick 开始前把动作写入各 Ball.Input；没有新鲜动作就交回 BotThink。</summary>
    public void ApplyInputs(World world)
    {
        if (_disposed) return;
        foreach (var session in _sessions)
        {
            var ball = world.GetBall(session.BallId);
            if (ball == null || !ball.Alive) continue;

            bool fresh = session.TryTakeInput(_ttlMs, out var input);
            if (fresh)
            {
                if (!ball.ExternalControlled) ball.PrevButtons = 0;
                ball.ExternalControlled = true;
                ball.Input = input;
            }
            else
            {
                if (ball.ExternalControlled) ball.PrevButtons = 0;
                ball.ExternalControlled = false;
            }

            // pick 不放进 InputState（默认 0 会误触发），而是在这里一次性消费。
            if (session.TryTakePick(out var pickIndex) && ball.PendingOffer != null && ball.PendingOffer.Count > 0)
                world.PickCard(ball.Id, pickIndex);
        }
    }

    /// <summary>由 SimLoop 每帧调用；按 decisionHz 节流后为每个外部大脑构造 obs 并推入管道。</summary>
    public void SendObservations(World world)
    {
        if (_disposed || _sessions.Count == 0) return;
        if (_lastObsTick >= 0 && world.Tick - _lastObsTick < _obsEveryTicks) return;
        _lastObsTick = world.Tick;

        var diagSw = _diag ? Stopwatch.StartNew() : null;
        if (_diag && _lastObsSentAt != 0)
        {
            double gapMs = Stopwatch.GetElapsedTime(_lastObsSentAt).TotalMilliseconds;
            if (gapMs > 220)
                Log.Warn($"AI OBS 间隔异常：{gapMs:F0}ms（tick={world.Tick}）");
        }
        _lastObsSentAt = Stopwatch.GetTimestamp();

        foreach (var session in _sessions)
        {
            if (session.Failed) continue;
            if (!session.Ready)
            {
                if (session.MaybeStarted(TimeSpan.FromMilliseconds(_cfg.ai.readyTimeoutMs), out var reason))
                    session.Fail(reason);
                continue;
            }

            var ball = world.GetBall(session.BallId);
            if (ball == null || !ball.Alive) continue;

            session.SentSeq++;
            var obs = BuildObs(world, ball, session);
            obs["seq"] = session.SentSeq;
            session.SendRaw(JsonSerializer.Serialize(obs));
        }

        _recentEvents.Clear();
        if (_diag)
        {
            _diagObsRounds++;
            if (_diagObsRounds <= 20 || _diagObsRounds % 100 == 0)
                Log.Info($"AI OBS 诊断：round={_diagObsRounds} tick={world.Tick} 本轮耗时={diagSw.Elapsed.TotalMilliseconds:F1}ms");
        }
    }

    Dictionary<string, object> BuildObs(World world, Ball self, AiProcessSession session)
    {
        var cfg = world.Cfg;
        var selfObj = new Dictionary<string, object>
        {
            ["id"] = self.Id,
            ["x"] = R(self.Pos.X), ["y"] = R(self.Pos.Y), ["z"] = R(self.Pos.Z),
            ["vx"] = R(self.Vel.X), ["vy"] = R(self.Vel.Y), ["vz"] = R(self.Vel.Z),
            ["yaw"] = R(self.Yaw),
            ["radius"] = R(self.Radius),
            ["hp"] = R(self.Health), ["max_hp"] = R(self.MaxHealth),
            ["alive"] = self.Alive,
            ["level"] = self.Level,
            ["xp"] = R(self.Xp),
            ["xp_into"] = R(world.XpIntoLevel(self)),
            ["xp_need"] = R(world.XpNeedForLevel(self.Level)),
            ["grounded"] = self.Grounded,
            ["hovering"] = self.Hovering,
            ["hover_timer"] = R(self.HoverTimer),
            ["slamming"] = self.Slamming,
            ["dashing"] = self.Dashing,
            ["slam_armed"] = self.SlamArmed,
            ["recover"] = R(self.RecoverTimer),
            ["stagger"] = R(self.StaggerTimer),
            ["dash_cd"] = R(self.DashCd),
            ["contact_cd"] = R(self.ContactCd),
            ["extra_jumps"] = self.ExtraJumps,
            ["air_jumps_left"] = self.AirJumpsLeft,
            ["skill_unlocked"] = self.SkillUnlocked,
            ["skill_cd"] = R(self.SkillCd),
            ["lifesteal"] = R(self.Lifesteal),
            ["heal_on_pickup_chance"] = R(self.HealOnPickupChance),
            ["heal_on_pickup_amount"] = R(self.HealOnPickupAmount),
            ["stacks"] = self.Stacks,
            ["stats"] = new Dictionary<string, object>
            {
                ["max_speed"] = R(cfg.MaxSpeed * self.MaxSpeedMul),
                ["move_force"] = R(cfg.MoveForce * self.MoveForceMul),
                ["drag"] = R(self.Drag),
                ["jump_force"] = R(cfg.JumpForce * self.JumpMul),
                ["hover_duration"] = R(cfg.HoverDuration * self.HoverMul),
                ["slam_radius"] = R(cfg.SlamRadius * self.SlamRadiusMul),
                ["slam_expand_speed"] = R(cfg.SlamExpandSpeed * self.SlamExpandMul),
                ["slam_height_tolerance"] = R(cfg.SlamHeightTolerance + self.ToleranceAdd),
                ["dash_speed"] = R(cfg.DashSpeed * self.DashSpeedMul),
                ["dash_cooldown"] = R(cfg.DashCooldown * self.DashCdMul),
                ["pickup_radius"] = R(cfg.OrbPickupRadiusBot * self.PickupMul),
                ["magnet_range"] = R(cfg.OrbMagnetRange * self.PickupMul),
                ["skill_radius"] = R(cfg.SkillRadius * self.SlamRadiusMul),
                ["skill_damage"] = R(cfg.SkillDamage * self.DamageMul),
                ["skill_cooldown"] = R(cfg.SkillCooldown)
            }
        };

        var balls = new List<Dictionary<string, object>>(world.Balls.Count);
        foreach (var o in world.Balls)
        {
            if (o.Id == self.Id) continue;
            balls.Add(new Dictionary<string, object>
            {
                ["id"] = o.Id,
                ["x"] = R(o.Pos.X), ["y"] = R(o.Pos.Y), ["z"] = R(o.Pos.Z),
                ["vx"] = R(o.Vel.X), ["vy"] = R(o.Vel.Y), ["vz"] = R(o.Vel.Z),
                ["hp"] = R(o.Health), ["max_hp"] = R(o.MaxHealth),
                ["radius"] = R(o.Radius),
                ["alive"] = o.Alive,
                ["grounded"] = o.Grounded,
                ["hovering"] = o.Hovering,
                ["slamming"] = o.Slamming,
                ["dashing"] = o.Dashing,
                ["slam_armed"] = o.SlamArmed,
                ["recover"] = R(o.RecoverTimer),
                ["level"] = o.Level
            });
        }

        var orbs = new List<(Orb orb, float d2)>();
        float r2 = _cfg.ai.orbSenseRadius * _cfg.ai.orbSenseRadius;
        foreach (var orb in world.Orbs)
        {
            float dx = orb.Pos.X - self.Pos.X, dz = orb.Pos.Z - self.Pos.Z;
            float d2 = dx * dx + dz * dz;
            if (d2 <= r2) orbs.Add((orb, d2));
        }
        orbs.Sort((a, b) => a.d2.CompareTo(b.d2));
        int maxOrbs = Math.Min(_cfg.ai.maxObservedOrbs, orbs.Count);
        var orbList = new List<Dictionary<string, object>>(maxOrbs);
        for (int i = 0; i < maxOrbs; i++)
        {
            var (o, _) = orbs[i];
            orbList.Add(new Dictionary<string, object>
            {
                ["id"] = o.Id,
                ["x"] = R(o.Pos.X), ["y"] = R(o.Pos.Y), ["z"] = R(o.Pos.Z),
                ["xp"] = R(o.Xp),
                ["big"] = o.Big,
                ["ttl"] = R((float)Math.Max(0, o.ExpireAt - world.Time))
            });
        }

        var waves = new List<Dictionary<string, object>>(world.Waves.Count);
        foreach (var w in world.Waves)
        {
            waves.Add(new Dictionary<string, object>
            {
                ["owner_id"] = w.OwnerId,
                ["x"] = R(w.Center.X), ["y"] = R(w.Center.Y), ["z"] = R(w.Center.Z),
                ["radius"] = R(w.Radius),
                ["max_radius"] = R(w.MaxRadius),
                ["speed"] = R(w.Speed),
                ["tolerance"] = R(w.Tolerance),
                ["damage"] = R(w.Damage)
            });
        }

        var global = new Dictionary<string, object>
        {
            ["tick"] = world.Tick,
            ["time"] = R((float)world.Time),
            ["alive"] = world.AliveCount(),
            ["collapsing"] = world.CollapseRunning,
            ["next_wave_in"] = R((float)Math.Max(0, world.NextWaveAt - world.Time)),
            ["warn_remaining"] = R((float)Math.Max(0, world.WarnUntil - world.Time)),
            ["warn_chunks"] = world.WarnChunks.Count
        };

        var offers = new List<Dictionary<string, object>>();
        if (self.PendingOffer != null)
        {
            foreach (var card in self.PendingOffer)
            {
                var effects = new List<Dictionary<string, object>>(card.Effects.Count);
                foreach (var (stat, value) in card.Effects)
                    effects.Add(new Dictionary<string, object> { ["stat"] = stat, ["value"] = R(value) });
                offers.Add(new Dictionary<string, object>
                {
                    ["id"] = card.Id,
                    ["name"] = card.Name,
                    ["desc"] = card.Desc,
                    ["tree"] = card.Tree,
                    ["requires"] = card.Requires,
                    ["color"] = card.Color.ToString().ToLowerInvariant(),
                    ["effects"] = effects
                });
            }
        }

        var obs = new Dictionary<string, object>
        {
            ["v"] = 1,
            ["type"] = "obs",
            ["ttl_ms"] = _ttlMs,
            ["self"] = selfObj,
            ["shrines"] = world.Shrines.Where(s=>s.Ready<=world.Time && !world.Map.ChunkWarn[s.Chunk] && !world.Map.ChunkDead[s.Chunk])
                .Select(s=>new {x=s.X,z=s.Z,sun=s.Kind=='S',holder=s.Holder}).ToArray(),
            ["balls"] = balls,
            ["orbs"] = orbList,
            ["waves"] = waves,
            ["hazards"] = new Dictionary<string, object>
            {
                ["warn_mask"] = MaskB64(world.Map.ChunkWarn),
                ["dead_mask"] = MaskB64(world.Map.ChunkDead)
            },
            ["global"] = global,
            ["events"] = _recentEvents.Count == 0 ? Array.Empty<string>() : _recentEvents.ToArray(),
            ["offers"] = offers,
            ["offer_remaining"] = R((float)Math.Max(0, self.OfferDeadline - world.Time))
        };
        return obs;
    }

    static string MaskB64(bool[] mask)
    {
        if (mask == null || mask.Length == 0) return "";
        int n = (mask.Length + 7) / 8;
        var bytes = new byte[n];
        for (int i = 0; i < mask.Length; i++)
            if (mask[i]) bytes[i >> 3] |= (byte)(1 << (i & 7));
        return Convert.ToBase64String(bytes);
    }

    static float R(float v)
    {
        if (!float.IsFinite(v)) return 0f;
        return MathF.Round(v, 3);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var s in _sessions)
        {
            try { s.Dispose(); } catch { }
        }
        _sessions.Clear();
        _byBall.Clear();
    }
}
