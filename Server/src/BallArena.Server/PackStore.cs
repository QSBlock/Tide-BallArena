using System.IO.Compression;
using System.Text.Json;

namespace BallArena.Server;

/// <summary>
/// 资源包仓库：扫 packs/*.zip，解压到 packs/_cache/&lt;包名&gt;/，对外提供清单与文件。
/// 客户端不需要自己解压 zip —— 服务器解好之后按文件逐个 HTTP 下发，
/// 这样 Unity 侧只要 UnityWebRequest 拉 png/wav 就能用，不用带 zip 库。
/// </summary>
public sealed class PackStore
{
    public sealed class PackFile
    {
        public string relPath;      // 相对包根的路径（统一 / 分隔）
        public string kind;         // texture | audio | json | other
        public string resName;      // 去掉扩展名的文件名，对应 Unity 的 Resources 名
        public long size;
    }

    public sealed class Pack
    {
        public string name;         // 不含 .zip
        public string zipPath;
        public string cacheDir;
        public string artStyle = "";
        public List<PackFile> files = new();
        public long totalBytes => files.Sum(f => f.size);

        public PackFile Find(string relPath) =>
            files.FirstOrDefault(f => string.Equals(f.relPath, relPath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase));
    }

    readonly string _root;
    readonly string _packDir;
    readonly Dictionary<string, Pack> _packs = new(StringComparer.OrdinalIgnoreCase);
    readonly object _lock = new();

    public PackStore(string baseDir, string packDirName)
    {
        _root = Path.GetFullPath(baseDir);
        _packDir = Path.GetFullPath(Path.Combine(_root, packDirName));
        Directory.CreateDirectory(_packDir);
    }

    public string PackDirectory => _packDir;

    public IReadOnlyCollection<Pack> All
    {
        get { lock (_lock) return _packs.Values.ToList(); }
    }

    public Pack Get(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        lock (_lock) return _packs.TryGetValue(name, out var p) ? p : null;
    }

    public JsonElement? GetPackJson(string packName)
    {
        var p = Get(packName);
        if (p == null) return null;
        var json = p.files.FirstOrDefault(f => f.relPath.Equals("pack.json", StringComparison.OrdinalIgnoreCase));
        if (json == null) return null;
        try
        {
            var path = Path.Combine(p.cacheDir, json.relPath);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.Clone();
        }
        catch { return null; }
    }

    /// <summary>重扫目录：新丢进来的 zip 直接生效</summary>
    public int Rescan()
    {
        var found = new Dictionary<string, Pack>(StringComparer.OrdinalIgnoreCase);
        foreach (var zip in Directory.GetFiles(_packDir, "*.zip", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var pack = LoadOne(zip);
                if (pack != null) found[pack.name] = pack;
            }
            catch (Exception e)
            {
                Log.Warn($"资源包 {Path.GetFileName(zip)} 解压失败：{e.Message}");
            }
        }

        lock (_lock)
        {
            _packs.Clear();
            foreach (var kv in found) _packs[kv.Key] = kv.Value;
            return _packs.Count;
        }
    }

    Pack LoadOne(string zipPath)
    {
        var name = Path.GetFileNameWithoutExtension(zipPath);
        var cacheDir = Path.Combine(_packDir, "_cache", name);

        var pack = new Pack { name = name, zipPath = zipPath, cacheDir = cacheDir };

        // 每次都重新解压：包不大（几十 MB 以内），确认一致性比省那点时间重要
        if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true);
        Directory.CreateDirectory(cacheDir);

        using (var archive = ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;   // 目录项

                var rel = entry.FullName.Replace('\\', '/');
                var target = Path.GetFullPath(Path.Combine(cacheDir, rel));
                if (!target.StartsWith(Path.GetFullPath(cacheDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue;   // 防 zip slip

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, true);
            }
        }

        foreach (var path in Directory.GetFiles(cacheDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(cacheDir, path).Replace('\\', '/');
            var ext = Path.GetExtension(path).ToLowerInvariant();
            pack.files.Add(new PackFile
            {
                relPath = rel,
                kind = Classify(ext),
                resName = Path.GetFileNameWithoutExtension(path),
                size = new FileInfo(path).Length
            });
        }
        pack.files.Sort((a, b) => string.CompareOrdinal(a.relPath, b.relPath));

        // pack.json 里的 artStyle 会覆盖服务器默认表现风格
        var pj = pack.files.FirstOrDefault(f => f.relPath.Equals("pack.json", StringComparison.OrdinalIgnoreCase));
        if (pj != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(cacheDir, pj.relPath)));
                if (doc.RootElement.TryGetProperty("artStyle", out var style))
                    pack.artStyle = style.GetString() ?? "";
            }
            catch { }
        }

        Log.Info($"资源包 {name}：{pack.files.Count} 个文件，{pack.totalBytes / 1024 / 1024.0:F1} MB" +
                 (string.IsNullOrEmpty(pack.artStyle) ? "" : $"，风格 {pack.artStyle}"));
        return pack;
    }

    static string Classify(string ext) => ext switch
    {
        ".png" or ".jpg" or ".jpeg" or ".tga" => "texture",
        ".wav" or ".ogg" or ".mp3" => "audio",
        ".json" => "json",
        _ => "other"
    };

    /// <summary>取某个文件的绝对路径（已做目录穿越校验）</summary>
    public bool TryResolveFile(string packName, string relPath, out string fullPath)
    {
        fullPath = null;
        var pack = Get(packName);
        if (pack == null || string.IsNullOrEmpty(relPath)) return false;

        var file = pack.Find(relPath);
        if (file == null) return false;

        var candidate = Path.GetFullPath(Path.Combine(pack.cacheDir, file.relPath));
        if (!candidate.StartsWith(Path.GetFullPath(pack.cacheDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return false;

        fullPath = candidate;
        return File.Exists(candidate);
    }
}
