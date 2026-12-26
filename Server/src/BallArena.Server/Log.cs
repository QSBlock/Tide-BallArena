using System.Text;

namespace BallArena.Server;

/// <summary>控制台 + 文件双写日志（Logs/server.log，UTF-8 追加）。</summary>
public static class Log
{
    static readonly object Gate = new();
    static string _file = "";
    static bool _quiet;

    public static void Init(string logPath, bool quiet = false)
    {
        _file = logPath;
        _quiet = quiet;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch { }
    }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg) => Write("ERR ", msg);
    public static void Raw(string msg)
    {
        if (_quiet) return;
        Console.WriteLine(msg);
    }

    static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:HH:mm:ss} [{level}] {msg}";
        if (!_quiet) Console.WriteLine(line);
        if (string.IsNullOrEmpty(_file)) return;

        try
        {
            lock (Gate) File.AppendAllText(_file, line + Environment.NewLine, Encoding.UTF8);
        }
        catch { }
    }
}
