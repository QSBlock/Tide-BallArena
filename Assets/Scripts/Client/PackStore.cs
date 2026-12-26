using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// <summary>
/// 一个「可用资源包」的描述（来自 pack.json + 目录名）。
/// </summary>
public class PackInfo
{
    /// <summary>包 ID = 目录名（clay-pack / neon-pack）。设置里存的就是它。</summary>
    public string id = "";
    /// <summary>显示名（pack.json 的 name；没写就用 id）</summary>
    public string name = "";
    /// <summary>包目录绝对路径</summary>
    public string folder = "";
    /// <summary>"toon" / "neon"，清单里没写就是空</summary>
    public string artStyle = "";
    public int version;
    public string author = "";
    public string desc = "";
    /// <summary>从哪扫到的："Packs"（exe 旁边）/"缓存"（persistentDataPath\pack_cache）</summary>
    public string source = "";

    public override string ToString() { return name + "（" + id + "）"; }
}

/// <summary>
/// 本地资源包发现（不加载，只列表）。
///
/// 搜索顺序（先找到先用，同名按目录名去重 —— 不是按显示名，显示名可以重）：
///   1) Packs\                 ← 主入口，随包分发；构建后在 exe 旁边，编辑器里在工程根
///   2) persistentDataPath\pack_cache\   ← 兼容旧缓存（以前从 HTTP 下过的包会在这）
///
/// 一个目录算一个包，条件：有 _manifest.json（必需，加载全靠它）。
/// pack.json 有就读显示名/风格/说明，没有就用目录名当显示名。
/// </summary>
public static class PackStore
{
    /// <summary>exe 旁边的 Packs（编辑器里是工程根的 Packs）</summary>
    public static string PacksRoot
    {
        get
        {
            try { return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Packs")); }
            catch { return Path.Combine(Application.dataPath, "..", "Packs"); }
        }
    }

    /// <summary>旧缓存目录（HTTP 下过的包）</summary>
    public static string CacheRoot
    {
        get { return Path.Combine(Application.persistentDataPath, "pack_cache"); }
    }

    static List<PackInfo> cached;
    static float cachedAt = -1f;

    /// <summary>
    /// 扫一遍可用包。设置面板每次打开都调它，所以带 2 秒缓存：
    /// 目录内容不会在 2 秒内变，避免每帧扫盘。
    /// </summary>
    public static List<PackInfo> Discover()
    {
        if (cached != null && Time.realtimeSinceStartup - cachedAt < 2f) return cached;

        var list = new List<PackInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        AddFrom(PacksRoot, "Packs", list, seen);
        AddFrom(CacheRoot, "缓存", list, seen);

        cached = list;
        cachedAt = Time.realtimeSinceStartup;

        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0) sb.Append("、");
            sb.Append(list[i].id).Append('[').Append(list[i].source).Append(']');
        }
        Debug.Log(string.Format("[PackStore] 发现 {0} 个资源包：{1}（Packs={2} 缓存={3}）",
            list.Count, list.Count > 0 ? sb.ToString() : "无", PacksRoot, CacheRoot));
        return list;
    }

    /// <summary>按 ID（目录名）或显示名找包；找不到返回 null</summary>
    public static PackInfo Find(string idOrName)
    {
        if (string.IsNullOrEmpty(idOrName)) return null;
        string key = idOrName.Trim();

        var list = Discover();
        foreach (var p in list)
            if (string.Equals(p.id, key, StringComparison.OrdinalIgnoreCase)) return p;
        foreach (var p in list)
            if (string.Equals(p.name, key, StringComparison.OrdinalIgnoreCase)) return p;
        return null;
    }

    /// <summary>显示名；id 为空 = 内置资源</summary>
    public static string DisplayName(string id)
    {
        if (string.IsNullOrEmpty(id)) return "内置（不用包）";
        var p = Find(id);
        return p != null ? p.name : id;
    }

    /// <summary>强制下次 Discover 重新扫盘（设置面板里手动刷新、或在外部丢了新包时用）</summary>
    public static void Invalidate()
    {
        cached = null;
        cachedAt = -1f;
    }

    // ------------------------------------------------------------------ 内部
    static void AddFrom(string root, string source, List<PackInfo> list, HashSet<string> seen)
    {
        try
        {
            if (!Directory.Exists(root)) return;

            foreach (var dir in Directory.GetDirectories(root))
            {
                string id = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(id)) continue;
                if (!seen.Add(id)) continue;                       // 同名（按目录名）：先找到的赢

                string manifest = Path.Combine(dir, "_manifest.json");
                if (!File.Exists(manifest))
                {
                    Debug.Log("[PackStore] 跳过（没有 _manifest.json）：" + dir);
                    continue;
                }

                var info = new PackInfo { id = id, name = id, folder = dir, source = source };
                ReadPackJson(info, Path.Combine(dir, "pack.json"));
                if (string.IsNullOrEmpty(info.artStyle)) info.artStyle = ReadManifestStyle(manifest);

                list.Add(info);
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[PackStore] 扫描失败 " + root + " : " + e.Message);
        }
    }

    [Serializable]
    class PackJson
    {
        public string name;
        public string artStyle;
        public int version;
        public string author;
        public string desc;
    }

    static void ReadPackJson(PackInfo info, string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            var pj = JsonUtility.FromJson<PackJson>(File.ReadAllText(path));
            if (pj == null) return;
            if (!string.IsNullOrEmpty(pj.name)) info.name = pj.name;
            info.artStyle = pj.artStyle ?? "";
            info.version = pj.version;
            info.author = pj.author ?? "";
            info.desc = pj.desc ?? "";
        }
        catch (Exception e)
        {
            Debug.LogWarning("[PackStore] pack.json 解析失败 " + path + " : " + e.Message);
        }
    }

    /// <summary>pack.json 缺失时，风格退到清单里的 artStyle</summary>
    static string ReadManifestStyle(string manifestPath)
    {
        try
        {
            var md = JsonUtility.FromJson<RemoteAssets.PackManifest>(File.ReadAllText(manifestPath));
            return md != null ? (md.artStyle ?? "") : "";
        }
        catch { return ""; }
    }
}
