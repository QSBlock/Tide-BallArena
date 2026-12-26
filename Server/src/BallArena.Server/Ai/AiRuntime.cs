using System.Diagnostics;
using System.Globalization;

namespace BallArena.Server;

/// <summary>
/// 外部 AI 的运行环境检查：找 Python 3、核对 ai/brains 脚本，并在服务端启动时把状态写清楚。
/// 目的：ai.brain 配了外部大脑，却因为发布包缺少 ai/、老配置没有 ai.brain、
/// 或者服务器只有 python3 没有 python 而静默回退内置 BotThink 时，能一眼从日志看出来。
/// </summary>
internal static class AiRuntime
{
    const string Builtin = "builtin";

    /// <summary>
    /// 解析可用的 Python 3：发布包内置的 runtime/python 优先于系统 PATH。
    /// 显式把 ai.python 写成路径或 python3 等非默认命令时，先尊重配置；失败后再用内置运行时兜底。
    /// </summary>
    public static bool TryResolvePython(string rootDir, string configured, out string executable, out string version,
        out bool bundled, out bool usedFallback)
    {
        executable = "";
        version = "";
        bundled = false;
        usedFallback = false;

        string configuredTrimmed = configured?.Trim() ?? "";
        bool windows = OperatingSystem.IsWindows();
        bool configuredIsDefault = configuredTrimmed.Length == 0
            || string.Equals(configuredTrimmed, "python", windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        var candidates = new List<(string Path, bool Bundled)>();
        void Add(string value, bool isBundled)
        {
            value = value?.Trim();
            if (string.IsNullOrEmpty(value)) return;
            foreach (var c in candidates)
                if (string.Equals(c.Path, value, windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    return;
            candidates.Add((value, isBundled));
        }

        // 用户明确指定了系统解释器 / 绝对路径时，先试配置值。
        if (!configuredIsDefault) Add(configuredTrimmed, false);

        // 发布包自带的 Windows 嵌入版 Python（打包脚本解压到 runtime\python）。
        if (!string.IsNullOrWhiteSpace(rootDir))
        {
            if (windows)
            {
                Add(Path.Combine(rootDir, "runtime", "python", "python.exe"), true);
            }
            else
            {
                Add(Path.Combine(rootDir, "runtime", "python", "bin", "python3"), true);
                Add(Path.Combine(rootDir, "runtime", "python", "python3"), true);
            }
        }

        // 默认配置 "python" 先走内置运行时；没有内置包时再找系统 Python。
        if (configuredIsDefault) Add(configuredTrimmed, false);

        if (windows)
        {
            Add("python", false);
            Add("python3", false);
            Add("py", false);
        }
        else
        {
            // 多数 Linux 只带 python3；配置默认值仍写 python，这里自动兜底。
            Add("python3", false);
            Add("python", false);
        }

        foreach (var candidate in candidates)
        {
            if (!ProbePython(candidate.Path, out var text)) continue;
            executable = candidate.Path;
            version = text;
            bundled = candidate.Bundled;
            usedFallback = !candidate.Bundled
                && !string.Equals(candidate.Path, configuredTrimmed,
                    windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            return true;
        }
        return false;
    }

    static bool ProbePython(string candidate, out string version)
    {
        version = "";
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = candidate,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--version");
            using var process = Process.Start(psi);
            if (process == null) return false;

            // 先等退出再读：--version 输出很小，不会填满管道；先 ReadToEnd 会被卡死的解释器拖住。
            if (!process.WaitForExit(3000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return false;
            }
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            if (process.ExitCode != 0) return false;

            string text = (string.IsNullOrWhiteSpace(stdout) ? stderr : stdout).Trim();
            // 随包大脑使用 dataclass(slots=True) 和 X | None，旧解释器会在导入时失败。
            var parts = text.Split(new[] { ' ', '.', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 || !parts[0].Equals("Python", StringComparison.OrdinalIgnoreCase)
                || parts[1] != "3" || !int.TryParse(parts[2], out var minor) || minor < 10) return false;

            int nl = text.IndexOfAny(new[] { '\r', '\n' });
            version = nl >= 0 ? text[..nl].Trim() : text;
            return true;
        }
        catch
        {
            return false;
        }
    }

    static List<(string Name, double Weight)> ExternalBrains(ServerConfig cfg)
    {
        var list = new List<(string Name, double Weight)>();
        if (cfg.ai.brain == null) return list;
        foreach (var kv in cfg.ai.brain)
        {
            if (string.IsNullOrWhiteSpace(kv.Key) || !double.IsFinite(kv.Value) || kv.Value <= 0) continue;
            string name = kv.Key.Trim();
            if (string.Equals(name, Builtin, StringComparison.OrdinalIgnoreCase)) continue;
            list.Add((name, kv.Value));
        }
        return list;
    }

    /// <summary>启动时调用：把外部 AI 是启用、被配置关掉，还是缺依赖，明确写进控制台和 Logs/server.log。</summary>
    public static void LogStartup(ServerConfig cfg, string rootDir)
    {
        if (!cfg.match.aiEnabled)
        {
            Log.Info("AI：match.aiEnabled=false，对局内只会生成真人球");
            return;
        }

        var brains = ExternalBrains(cfg);
        if (brains.Count == 0)
        {
            Log.Warn("外部 AI：未启用（ai.brain 里没有非 builtin 的正权重项），全部 AI 使用内置 BotThink；" +
                     "从旧版升级时请用新 config/server.json，至少保留 ai.brain / ai.python 等字段");
            return;
        }

        bool missing = false;
        var desc = new List<string>();
        foreach (var (name, weight) in brains)
        {
            desc.Add($"{name}={weight.ToString("0.###", CultureInfo.InvariantCulture)}");
            string script = Path.Combine(rootDir, "ai", "brains", name + ".py");
            if (!File.Exists(script))
            {
                missing = true;
                Log.Error($"外部 AI：缺少大脑脚本 {script}（ai.brain.{name}）；抽到它的球本局会回退内置 AI");
            }
        }

        if (TryResolvePython(rootDir, cfg.ai.python, out var python, out var version,
                out var bundled, out var usedFallback))
        {
            string origin = bundled ? "，发布包内置" : "";
            string fallback = !bundled && usedFallback
                ? $"；当前配置 ai.python=\"{cfg.ai.python}\" 不可用，已自动回退"
                : "";
            Log.Info($"外部 AI：已启用；Python = {python}（{version}{origin}）{fallback}；权重 {string.Join("，", desc)}");
        }
        else
        {
            Log.Error($"外部 AI：找不到可用的 Python 3.10+（ai.python=\"{cfg.ai.python}\"，已尝试发布包内置 runtime/python 与系统 python / python3 / py）。" +
                      "Windows 请使用带 runtime/python 的新发布包；Linux 请安装 Python 3，或把 ai.python 改成 python3 或绝对路径（如 /usr/bin/python3）。" +
                      "本局所有 AI 会回退内置 BotThink");
        }

        if (missing)
            Log.Error("外部 AI：发布包不完整，缺少 ai/brains 下的脚本；请解压带 ai/ 目录的完整发布包，而不是只覆盖可执行文件");
    }
}
