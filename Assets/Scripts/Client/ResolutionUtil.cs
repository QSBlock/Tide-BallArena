using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 窗口 / 分辨率。
///
/// 几个实际会踩的点：
///   1) Screen.resolutions 在部分平台是空的（或全带同一个刷新率），要能兜底成常见列表；
///   2) 窗口化时分辨率不能超过桌面可用区域，否则窗口标题栏跑到屏幕外、拖不回来；
///   3) 无边框全屏（FullScreenWindow）必须用「屏幕分辨率」，用窗口尺寸会被拉伸；
///   4) 改完要立刻写回设置，下次启动按上次的来；
///   5) 提供「恢复默认」——玩家把窗口调到看不见标题栏时的救命按钮。
/// </summary>
public static class ResolutionUtil
{
    public struct Res
    {
        public int w, h;
        public int hz;
        public override string ToString() => w + " × " + h + (hz > 0 ? " @ " + hz + "Hz" : "");
    }

    static List<Res> _list;

    public static List<Res> Available()
    {
        if (_list != null && _list.Count > 0) return _list;

        var set = new HashSet<long>();
        _list = new List<Res>();

        try
        {
            foreach (var r in Screen.resolutions)
            {
                if (r.width < 1024 || r.height < 600) continue;
                long key = ((long)r.width << 32) | (uint)r.height;
                if (!set.Add(key)) continue;
                _list.Add(new Res { w = r.width, h = r.height, hz = r.refreshRateRatio.numerator > 0 ? Mathf.RoundToInt((float)r.refreshRateRatio.value) : 0 });
            }
        }
        catch { }

        if (_list.Count == 0)
        {
            // 兜底：常见 16:9 / 16:10 / 21:9
            int[][] common =
            {
                new[] { 1280, 720 }, new[] { 1366, 768 }, new[] { 1600, 900 },
                new[] { 1920, 1080 }, new[] { 2560, 1440 }, new[] { 3440, 1440 }, new[] { 3840, 2160 }
            };
            foreach (var c in common) _list.Add(new Res { w = c[0], h = c[1], hz = 0 });
        }

        _list.Sort((a, b) => (a.w * a.h).CompareTo(b.w * b.h));
        return _list;
    }

    /// <summary>当前生效的分辨率（用来在设置页显示）</summary>
    public static Res Current()
    {
        return new Res { w = Screen.width, h = Screen.height, hz = 0 };
    }

    public static string ModeName(int mode) => mode switch
    {
        0 => "窗口化",
        1 => "无边框全屏",
        2 => "独占全屏",
        _ => "无边框全屏"
    };

    public static FullScreenMode ToUnityMode(int mode) => mode switch
    {
        0 => FullScreenMode.Windowed,
        2 => FullScreenMode.ExclusiveFullScreen,
        _ => FullScreenMode.FullScreenWindow
    };

    /// <summary>应用设置里的分辨率 + 显示模式</summary>
    public static void Apply()
    {
        int w = ClientSettings.ResWidth;
        int h = ClientSettings.ResHeight;
        int mode = ClientSettings.FullscreenMode;

        if (w <= 0 || h <= 0)
        {
            // 没存过：用桌面分辨率 + 无边框全屏（和出厂一致）
            w = ClientSettings.ResWidth;
            h = ClientSettings.ResHeight;
            ClientSettings.ResWidth = w;
            ClientSettings.ResHeight = h;
        }

        Apply(w, h, mode, save: true);
    }

    /// <summary>应用指定分辨率</summary>
    public static void Apply(int w, int h, int mode, bool save)
    {
        if (w < 640) w = 640;
        if (h < 480) h = 480;

        // 窗口化不能超过桌面工作区，否则窗口跑到屏幕外
        if (mode == 0)
        {
            int maxW = Mathf.Max(640, Display.main.systemWidth);
            int maxH = Mathf.Max(480, Display.main.systemHeight);
            if (w > maxW || h > maxH)
            {
                float k = Mathf.Min(maxW / (float)w, maxH / (float)h) * 0.95f;
                w = Mathf.Max(640, Mathf.RoundToInt(w * k));
                h = Mathf.Max(480, Mathf.RoundToInt(h * k));
            }
        }

        var unityMode = ToUnityMode(mode);

        // 无边框全屏：直接用屏幕原生尺寸，避免非原生分辨率被拉伸
        if (unityMode == FullScreenMode.FullScreenWindow)
        {
            w = Display.main.systemWidth;
            h = Display.main.systemHeight;
        }

        try
        {
            Screen.SetResolution(w, h, unityMode);
        }
        catch (Exception e)
        {
            Debug.LogWarning("[Resolution] 设置分辨率失败：" + e.Message);
        }

        if (save)
        {
            ClientSettings.ResWidth = w;
            ClientSettings.ResHeight = h;
            ClientSettings.FullscreenMode = mode;
        }

        Debug.Log($"[Resolution] 已应用 {w}×{h} {ModeName(mode)}（Screen={Screen.width}×{Screen.height} system={Display.main.systemWidth}×{Display.main.systemHeight}）");
        // 画布跟随：CanvasScaler 是 ScaleWithScreenSize，改完分辨率下一帧会自动重排；
        // 这里额外广播一次，让需要重算的 UI 立刻跟上
        UiEvents.RaiseResolutionChanged();
    }

    /// <summary>恢复默认：桌面分辨率 + 无边框全屏</summary>
    public static void ResetToDefault()
    {
        Apply(Display.main.systemWidth, Display.main.systemHeight, 1, save: true);
    }

    /// <summary>在可用列表里找最接近的索引</summary>
    public static int IndexOf(int w, int h)
    {
        var list = Available();
        for (int i = 0; i < list.Count; i++)
            if (list[i].w == w && list[i].h == h) return i;

        // 找面积最接近的
        int best = 0;
        long target = (long)w * h, bestDelta = long.MaxValue;
        for (int i = 0; i < list.Count; i++)
        {
            long d = Math.Abs((long)list[i].w * list[i].h - target);
            if (d < bestDelta) { bestDelta = d; best = i; }
        }
        return best;
    }
}

/// <summary>全局小事件（分辨率变化 / 资源包加载完成）</summary>
public static class UiEvents
{
    public static event Action ResolutionChanged;
    public static event Action PackLoaded;

    public static void RaiseResolutionChanged() => ResolutionChanged?.Invoke();
    public static void RaisePackLoaded() => PackLoaded?.Invoke();
}
