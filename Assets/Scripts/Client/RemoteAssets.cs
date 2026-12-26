using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
/// <summary>
/// 远端资源层：资源包里的贴图/音频优先于本地 Resources。
///
/// 为什么要这一层：
///   原来 ArenaArt / MusicDirector / VfxLibrary 全部直接 Resources.Load("Art/xxx")，
///   只能读打进包里的东西。现在把这三处的加载都改成走这里 ——
///   先查资源包缓存，没有再退回 Resources（没联网/没开网络资源时行为完全不变）。
///
/// 两个入口：
///   LoadPack(baseUrl, ...)      ← HTTP 下载（老链路，服务器上的 /packs/xxx）
///   LoadPackFromFolder(folder)  ← 本地目录（exe 旁边的 Packs\xxx，离线可用）
/// 两者的「逐文件解码 + 提交」是同一段代码（DecodeEntry / Commit），不各写一份。
///
/// 下载为什么用 HttpClient 而不是 UnityWebRequest：
///   1) 本机开着系统代理（clash）时 UnityWebRequest 会把 http://127.0.0.1 的请求也丢给代理 → 502；
///   2) UnityWebRequest 拿不到下载中的字节进度，界面只能卡在 0%（实测就是这个问题）；
///   3) HttpClientHandler.UseProxy = false 能明确禁掉代理，还有整体超时。
/// 下载在后台线程跑，主线程每帧读进度 —— 不卡渲染、不卡心跳。
/// </summary>
public static class RemoteAssets
{
    /// <summary>当前已加载的资源包名（空 = 用本地）</summary>
    public static string LoadedPack { get; private set; } = "";
    public static string LoadedStyle { get; private set; } = "";
    /// <summary>当前包是不是从服务器 HTTP 拉的（false = 本地目录 / 内置）</summary>
    public static bool LoadedFromServer { get; private set; }
    public static bool HasPack => !string.IsNullOrEmpty(LoadedPack);

    static readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, AudioClip> clips = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);


    // ------------------------------------------------------------------ 查询（同步）
    /// <summary>贴图：资源包优先，其次本地 Resources/Art</summary>
    public static Texture2D Texture(string name)
    {
        if (!string.IsNullOrEmpty(name) && textures.TryGetValue(name, out var t) && t != null) return t;
        return Resources.Load<Texture2D>("Art/" + name);
    }

    /// <summary>音频：资源包优先，其次本地 Resources/Audio</summary>
    public static AudioClip Clip(string name)
    {
        if (!string.IsNullOrEmpty(name) && clips.TryGetValue(name, out var c) && c != null) return c;
        return Resources.Load<AudioClip>("Audio/" + name);
    }

    /// <summary>资源包里已加载的音频名（不含扩展名）。
    /// MusicDirector 用它判断该走「5 条 stem 叠层」还是「整曲轮播」。</summary>
    public static IEnumerable<string> ClipNames { get { return clips.Keys; } }

    /// <summary>资源包里已加载的贴图名（不含扩展名）</summary>
    public static IEnumerable<string> TextureNames { get { return textures.Keys; } }

    public static int TextureCount { get { return textures.Count; } }
    public static int ClipCount { get { return clips.Count; } }

    public static void Clear()
    {
        foreach (var kv in textures) if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
        foreach (var kv in clips) if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
        textures.Clear();
        clips.Clear();
        LoadedPack = "";
        LoadedStyle = "";
        LoadedFromServer = false;
    }

    // ------------------------------------------------------------------ 清单结构
    [Serializable]
    public class PackManifest
    {
        public string name;
        public string artStyle;
        public long bytes;
        public List<PackEntry> files = new List<PackEntry>();
    }

    [Serializable]
    public class PackEntry
    {
        public string path;
        public string kind;
        public string name;
        public long size;
        public string url;
    }

    // ------------------------------------------------------------------ 下载（后台线程 + 字节进度）
    sealed class Download
    {
        public bool finished;
        public bool success;
        public string error = "";
        public long read;
        public long total = -1;
        public float Percent => total > 0 ? Mathf.Clamp01(read / (float)total) : 0f;
    }

    /// <summary>
    /// 后台线程下载到本地文件，逐块累计字节进度。
    /// 用 HttpWebRequest 而不是 HttpClient：Unity 的 Mono 里 HttpClient 只实现了一半，
    /// HttpCompletionOption.ResponseHeadersRead 会直接抛 "The method or operation is not implemented"。
    /// Proxy = null 是为了绕开本机系统代理（clash 会把 127.0.0.1 也接管，返回 502）。
    /// </summary>
    static Download StartDownload(string url, string path)
    {
        var d = new Download();

        Task.Run(() =>
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Proxy = null;
                req.Timeout = 20000;
                req.ReadWriteTimeout = 20000;
                req.KeepAlive = false;
                req.UserAgent = "BallArena/1.0";

                using (var resp = req.GetResponse())
                using (var src = resp.GetResponseStream())
                using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
                {
                    d.total = resp.ContentLength;

                    var buf = new byte[81920];
                    int n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        fs.Write(buf, 0, n);
                        d.read += n;
                    }
                }
                d.success = true;
            }
            catch (WebException we)
            {
                d.error = we.Status + " / " + we.Message;
                Debug.LogError("[RemoteAssets] 下载失败 " + url + " : " + d.error);
            }
            catch (Exception e)
            {
                d.error = e.GetBaseException().Message;
                Debug.LogError("[RemoteAssets] 下载失败 " + url + " : " + d.error);
            }
            finally
            {
                d.finished = true;
            }
        });

        return d;
    }

    // ------------------------------------------------------------------ 解码 + 提交（两个入口共用）
    /// <summary>
    /// 一次加载的中间结果。只有全部文件都解码成功才 Commit，
    /// 中途失败整批丢掉（Destroy）—— 已加载的资源包不会被半途破坏。
    /// </summary>
    sealed class LoadBuffer
    {
        public readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, AudioClip> clips = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
        /// <summary>非空 = 这个文件失败了（全批作废）</summary>
        public string error = "";
    }

    /// <summary>
    /// 解码清单里的一个文件到 buffer。文件必须**已经就位**在 local
    /// （HTTP 版是刚下载完的，本地版就是 Packs\xxx 里的原件）。
    /// </summary>
    static IEnumerator DecodeEntry(PackEntry f, string local, LoadBuffer buf)
    {
        if (f.kind == "texture")
        {
            Texture2D tex = null;
            string err = "";
            try
            {
                var bytes = File.ReadAllBytes(local);
                tex = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                if (!tex.LoadImage(bytes, false)) err = "贴图解码失败：" + f.path;
                else
                {
                    tex.name = "pack:" + f.name;
                    tex.wrapMode = TextureWrapMode.Repeat;
                }
            }
            catch (Exception e)
            {
                Debug.LogError("[RemoteAssets] 贴图加载异常 " + f.path + " : " + e.Message);
                err = "贴图加载异常：" + f.path;
            }

            if (!string.IsNullOrEmpty(err))
            {
                if (tex != null) UnityEngine.Object.Destroy(tex);
                buf.error = err;
                yield break;
            }

            buf.textures[f.name] = tex;
            yield break;
        }

        // 清单里的 json 等其它类型：文件要在，但不参与解码
        if (f.kind != "audio") yield break;

        AudioType type = f.path.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) ? AudioType.OGGVORBIS
                       : f.path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? AudioType.MPEG
                       : AudioType.WAV;

        // 路径里可能有空格（"A try"）和中文，必须转成合法的 file URL
        var fileUrl = "file:///" + Uri.EscapeUriString(local.Replace('\\', '/'));
        using (var ar = UnityWebRequestMultimedia.GetAudioClip(fileUrl, type))
        {
            yield return ar.SendWebRequest();
            if (ar.result != UnityWebRequest.Result.Success)
            {
                buf.error = $"音频解码失败：{f.path} / {ar.error}";
                yield break;
            }
            var clip = DownloadHandlerAudioClip.GetContent(ar);
            if (clip != null)
            {
                clip.name = "pack:" + f.name;
                buf.clips[f.name] = clip;
            }
        }
    }

    /// <summary>丢弃一批没提交的中间结果（避免加载失败后贴图/音频泄漏在显存里）</summary>
    static void DiscardBuffer(LoadBuffer buf)
    {
        if (buf == null) return;
        foreach (var kv in buf.textures) if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
        foreach (var kv in buf.clips) if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
        buf.textures.Clear();
        buf.clips.Clear();
    }

    /// <summary>全成功才替换：先清掉旧包，再把新包塞进静态表并记下名字/风格</summary>
    static void Commit(PackManifest manifest, string fallbackName, LoadBuffer buf)
    {
        Clear();
        foreach (var kv in buf.textures) textures[kv.Key] = kv.Value;
        foreach (var kv in buf.clips) clips[kv.Key] = kv.Value;
        LoadedPack = string.IsNullOrEmpty(manifest.name) ? fallbackName : manifest.name;
        LoadedStyle = manifest.artStyle ?? "";
    }

    // ------------------------------------------------------------------ 入口 1：HTTP
    /// <summary>
    /// 下载并加载整个资源包。onProgress(0..1, 说明文字)，onDone(成功, 说明)。
    /// 任何一步失败都不破坏已有状态：要么全成功，要么保持未加载。
    /// </summary>
    public static IEnumerator LoadPack(string baseUrl, string packName, Action<float, string> onProgress, Action<bool, string> onDone)
    {
        baseUrl = (baseUrl ?? "").TrimEnd('/');
        if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(packName))
        {
            onDone?.Invoke(false, "服务器地址或资源包名为空");
            yield break;
        }

        string cacheDir = Path.Combine(Application.persistentDataPath, "pack_cache", Sanitize(packName));
        string manifestPath = Path.Combine(cacheDir, "_manifest.json");

        try { Directory.CreateDirectory(cacheDir); }
        catch (Exception e) { onDone?.Invoke(false, "无法创建缓存目录：" + e.Message); yield break; }

        // ---- 1) 清单 --------------------------------------------------------
        Debug.Log($"[RemoteAssets] 取清单 {baseUrl}/packs/{packName}");
        onProgress?.Invoke(0.01f, "连接服务器…");

        var md = StartDownload(baseUrl + "/packs/" + UnityWebRequest.EscapeURL(packName), manifestPath);
        while (!md.finished) { onProgress?.Invoke(0.02f, "读取清单…"); yield return null; }

        if (!md.success)
        {
            string msg = "取资源包清单失败：" + md.error;
            Debug.LogError("[RemoteAssets] " + msg);
            onDone?.Invoke(false, msg);
            yield break;
        }

        PackManifest manifest = null;
        try { manifest = JsonUtility.FromJson<PackManifest>(File.ReadAllText(manifestPath)); }
        catch (Exception e)
        {
            Debug.LogError("[RemoteAssets] 清单解析失败：" + e.Message);
            onDone?.Invoke(false, "清单解析失败：" + e.Message);
            yield break;
        }

        if (manifest == null || manifest.files == null || manifest.files.Count == 0)
        {
            onDone?.Invoke(false, "资源包是空的");
            yield break;
        }
        Debug.Log($"[RemoteAssets] 清单 OK：{manifest.name}，{manifest.files.Count} 个文件，style={manifest.artStyle}");

        // 总字节：按清单里的 size 累加，用来算总进度
        long totalBytes = 0;
        foreach (var f in manifest.files) if (f.size > 0) totalBytes += f.size;
        if (totalBytes <= 0) totalBytes = 1;

        // ---- 2) 逐个文件：下载 → 解码 ---------------------------------------
        var buf = new LoadBuffer();
        long doneBytes = 0;

        for (int i = 0; i < manifest.files.Count; i++)
        {
            var f = manifest.files[i];
            if (string.IsNullOrEmpty(f.url))
            {
                DiscardBuffer(buf);
                onDone?.Invoke(false, "清单里文件缺 url：" + f.path);
                yield break;
            }

            string local = Path.Combine(cacheDir, f.path.Replace('/', Path.DirectorySeparatorChar));
            try { Directory.CreateDirectory(Path.GetDirectoryName(local)); } catch { }

            Debug.Log($"[RemoteAssets] ({i + 1}/{manifest.files.Count}) {f.path}  {f.size / 1024} KB");

            var d = StartDownload(baseUrl + f.url, local);
            while (!d.finished)
            {
                float p = Mathf.Clamp01((doneBytes + Math.Max(0, d.read)) / (float)totalBytes);
                onProgress?.Invoke(p, $"{f.path}  {p * 100f:F0}%");
                yield return null;
            }

            if (!d.success)
            {
                DiscardBuffer(buf);
                onDone?.Invoke(false, $"下载失败：{f.path} / {d.error}");
                yield break;
            }
            doneBytes += Math.Max(f.size, d.read);

            yield return DecodeEntry(f, local, buf);
            if (!string.IsNullOrEmpty(buf.error))
            {
                DiscardBuffer(buf);
                onDone?.Invoke(false, buf.error);
                yield break;
            }

            float overall = Mathf.Clamp01(doneBytes / (float)totalBytes);
            onProgress?.Invoke(overall, f.path);
        }

        // ---- 3) 全成功才替换 -------------------------------------------------
        Commit(manifest, packName, buf);
        LoadedFromServer = true;

        onProgress?.Invoke(1f, "完成");
        onDone?.Invoke(true, $"已加载 {textures.Count} 张贴图 / {clips.Count} 条音频（{manifest.name}）");
    }

    // ------------------------------------------------------------------ 入口 2：本地目录
    /// <summary>
    /// 从**本地目录**加载资源包（exe 旁边的 Packs\&lt;包&gt;，或旧缓存 pack_cache\&lt;包&gt;）。
    ///
    /// 和 HTTP 版唯一的区别：不下载、不写缓存，清单里每个 path 直接读目录里的原文件。
    /// 解码 / 提交 / 失败回滚全部走同一段代码（DecodeEntry + Commit），所以行为完全一致：
    /// 缺文件、贴图坏一张，整包判定失败，已加载的资源包保持不变。
    ///
    /// 目录要求：&lt;folder&gt;/_manifest.json（必需），&lt;folder&gt;/pack.json（显示信息）。
    /// </summary>
    public static IEnumerator LoadPackFromFolder(string folder, Action<float, string> onProgress, Action<bool, string> onDone)
    {
        if (string.IsNullOrEmpty(folder))
        {
            onDone?.Invoke(false, "资源包目录为空");
            yield break;
        }

        string dir;
        try { dir = Path.GetFullPath(folder); }
        catch (Exception e) { onDone?.Invoke(false, "资源包目录非法：" + e.Message); yield break; }

        if (!Directory.Exists(dir))
        {
            onDone?.Invoke(false, "资源包目录不存在：" + dir);
            yield break;
        }

        string manifestPath = Path.Combine(dir, "_manifest.json");
        if (!File.Exists(manifestPath))
        {
            onDone?.Invoke(false, "资源包缺 _manifest.json：" + dir);
            yield break;
        }

        PackManifest manifest = null;
        try { manifest = JsonUtility.FromJson<PackManifest>(File.ReadAllText(manifestPath)); }
        catch (Exception e)
        {
            Debug.LogError("[RemoteAssets] 清单解析失败 " + manifestPath + " : " + e.Message);
            onDone?.Invoke(false, "清单解析失败：" + e.Message);
            yield break;
        }

        if (manifest == null || manifest.files == null || manifest.files.Count == 0)
        {
            onDone?.Invoke(false, "资源包是空的");
            yield break;
        }

        Debug.Log($"[RemoteAssets] 本地清单 OK：{manifest.name}，{manifest.files.Count} 个文件，style={manifest.artStyle}（{dir}）");

        long totalBytes = 0;
        foreach (var f in manifest.files) if (f.size > 0) totalBytes += f.size;
        if (totalBytes <= 0) totalBytes = 1;

        var buf = new LoadBuffer();
        long doneBytes = 0;

        for (int i = 0; i < manifest.files.Count; i++)
        {
            var f = manifest.files[i];
            if (string.IsNullOrEmpty(f.path))
            {
                DiscardBuffer(buf);
                onDone?.Invoke(false, "清单里有一项缺 path");
                yield break;
            }

            string local = Path.Combine(dir, f.path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(local))
            {
                DiscardBuffer(buf);
                onDone?.Invoke(false, "资源包缺文件：" + f.path);
                yield break;
            }

            onProgress?.Invoke(Mathf.Clamp01(doneBytes / (float)totalBytes), "读取 " + f.path);
            yield return null;   // 让出一帧：大包（几十 MB）也不会把开局那一帧卡死

            Debug.Log($"[RemoteAssets] 本地 ({i + 1}/{manifest.files.Count}) {f.path}");
            yield return DecodeEntry(f, local, buf);
            if (!string.IsNullOrEmpty(buf.error))
            {
                DiscardBuffer(buf);
                onDone?.Invoke(false, buf.error);
                yield break;
            }

            long real = f.size;
            if (real <= 0)
            {
                try { real = new FileInfo(local).Length; } catch { real = 0; }
            }
            doneBytes += Math.Max(0, real);
            onProgress?.Invoke(Mathf.Clamp01(doneBytes / (float)totalBytes), f.path);
        }

        Commit(manifest, new DirectoryInfo(dir).Name, buf);
        LoadedFromServer = false;

        onProgress?.Invoke(1f, "完成");
        onDone?.Invoke(true, $"已从本地加载 {textures.Count} 张贴图 / {clips.Count} 条音频（{LoadedPack}）");
    }

    static string Sanitize(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s;
    }
}
