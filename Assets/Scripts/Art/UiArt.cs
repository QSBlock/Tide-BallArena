using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 运行时生成 UI 贴图（圆角面板、进度条渐变、光晕、暗角、圆点）。
///
/// 为什么不放进 Assets：UI 贴图必须在导入时被识别成 Sprite 才能给 Image 用，
/// 而「生成 PNG + 写 .meta + 依赖导入设置」在每次重建场景时都可能翻车；
/// 运行时用 Texture2D→Sprite.Create 生成，一次生成全局缓存，零导入风险。
/// </summary>
public static class UiArt
{
    static readonly Dictionary<string, Sprite> cache = new Dictionary<string, Sprite>();

    public static Sprite Panel(int size = 64, int radius = 14)
    {
        string key = "panel" + size + "_" + radius;
        if (cache.TryGetValue(key, out var s) && s != null) return s;

        var tex = NewTex(size, size);
        var px = new Color32[size * size];
        float r = radius;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = Mathf.Max(0f, Mathf.Max(r - (x + 0.5f), (x + 0.5f) - (size - r)));
                float dy = Mathf.Max(0f, Mathf.Max(r - (y + 0.5f), (y + 0.5f) - (size - r)));
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Clamp01(r - d + 0.5f);
                // 边缘 1px 提亮，给面板一点厚度
                float edge = Mathf.Clamp01(1.2f - Mathf.Abs(d - (r - 1.5f)) * 0.9f);
                float v = 0.55f + 0.45f * edge;
                px[y * size + x] = new Color32((byte)(v * 255f), (byte)(v * 255f), (byte)(v * 255f), (byte)(a * 255f));
            }
        }
        tex.SetPixels32(px);
        tex.Apply();
        s = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0,
                          SpriteMeshType.FullRect, new Vector4(radius, radius, radius, radius));
        s.name = key;
        s.hideFlags = HideFlags.DontSave;
        cache[key] = s;
        return s;
    }

    /// <summary>进度条填充：竖向渐变 + 顶部高光，横向拉伸用</summary>
    public static Sprite BarFill(int w = 64, int h = 16)
    {
        string key = "bar" + w + "x" + h;
        if (cache.TryGetValue(key, out var s) && s != null) return s;

        var tex = NewTex(w, h);
        var px = new Color32[w * h];
        for (int y = 0; y < h; y++)
        {
            float t = (y + 0.5f) / h;                 // 0 = 底
            float v = Mathf.Lerp(0.62f, 1.0f, t);
            v = Mathf.Lerp(v, 1.0f, Mathf.Pow(t, 8f) * 0.9f);   // 顶部高光线
            for (int x = 0; x < w; x++)
            {
                // 左右两端略暗，避免拉伸后边缘发虚
                float e = Mathf.Min(1f, Mathf.Min(x + 1, w - x) / 2f);
                float a = Mathf.Clamp01(e) * 0.55f + 0.45f;
                px[y * w + x] = new Color32((byte)(v * 255f), (byte)(v * 255f), (byte)(v * 255f), (byte)(a * 255f));
            }
        }
        tex.SetPixels32(px);
        tex.Apply();
        s = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f);
        s.name = key;
        s.hideFlags = HideFlags.DontSave;
        cache[key] = s;
        return s;
    }

    /// <summary>径向光晕（加法叠在 UI 上或做暗角都用它）</summary>
    public static Sprite Radial(int size = 256, float power = 2.2f, bool invert = false)
    {
        string key = "radial" + size + "_" + power.ToString("F1") + (invert ? "_i" : "");
        if (cache.TryGetValue(key, out var s) && s != null) return s;

        var tex = NewTex(size, size);
        var px = new Color32[size * size];
        float half = size * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f - half) / half;
                float dy = (y + 0.5f - half) / half;
                float r = Mathf.Clamp01(Mathf.Sqrt(dx * dx + dy * dy));
                float a = Mathf.Pow(1f - r, power);
                if (invert) a = Mathf.Pow(r, power);
                px[y * size + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(a) * 255f));
            }
        }
        tex.SetPixels32(px);
        tex.Apply();
        s = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        s.name = key;
        s.hideFlags = HideFlags.DontSave;
        cache[key] = s;
        return s;
    }

    /// <summary>实心圆点（小地图 / 准星 / 指示器）</summary>
    public static Sprite Dot(int size = 32)
    {
        string key = "dot" + size;
        if (cache.TryGetValue(key, out var s) && s != null) return s;

        var tex = NewTex(size, size);
        var px = new Color32[size * size];
        float half = size * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f - half) / half;
                float dy = (y + 0.5f - half) / half;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Clamp01((1f - r) * 6f);
                px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }
        tex.SetPixels32(px);
        tex.Apply();
        s = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        s.name = key;
        s.hideFlags = HideFlags.DontSave;
        cache[key] = s;
        return s;
    }

    /// <summary>
    /// 圆角发光描边：只有边线那一圈有像素，中间全透明（盖在面板上不会挡住底下的内容）。
    ///
    /// 做法和 Panel 共用同一个「到内缩矩形边界的距离 d」：Panel 在 d &lt; r 内全不透明，
    /// 这里只保留 d ∈ [r - thickness, r] 那一圈，边线正好贴着面板外沿。
    /// </summary>
    public static Sprite Frame(int size = 64, int radius = 12, int thickness = 2)
    {
        string key = "frame" + size + "_" + radius + "_" + thickness;
        if (cache.TryGetValue(key, out var s) && s != null) return s;

        var tex = NewTex(size, size);
        var px = new Color32[size * size];
        float r = radius;
        float t = Mathf.Max(1f, thickness);
        float center = r - t * 0.5f;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = Mathf.Max(0f, Mathf.Max(r - (x + 0.5f), (x + 0.5f) - (size - r)));
                float dy = Mathf.Max(0f, Mathf.Max(r - (y + 0.5f), (y + 0.5f) - (size - r)));
                float d = Mathf.Sqrt(dx * dx + dy * dy);

                float a = Mathf.Clamp01(t * 0.5f - Mathf.Abs(d - center) + 0.5f);
                // 外沿稍亮、内沿稍暗：给描边一点「发光管」的体积感
                float v = Mathf.Lerp(0.78f, 1f, Mathf.Clamp01((d - (r - t)) / t));
                px[y * size + x] = new Color32((byte)(v * 255f), (byte)(v * 255f), (byte)(v * 255f), (byte)(a * 255f));
            }
        }

        tex.SetPixels32(px);
        tex.Apply();
        s = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0,
                          SpriteMeshType.FullRect, new Vector4(radius, radius, radius, radius));
        s.name = key;
        s.hideFlags = HideFlags.DontSave;
        cache[key] = s;
        return s;
    }

    /// <summary>
    /// 进度条刻度层：把一条长条等分成 count 段，段与段之间留一道细缝。
    /// 宽度按目标像素生成（不拉伸），这样缝的粗细在任何分辨率下都一样。
    /// </summary>
    public static Sprite Ticks(int w = 256, int h = 16, int count = 8)
    {
        w = Mathf.Clamp(w, 16, 2048);
        h = Mathf.Clamp(h, 4, 128);
        count = Mathf.Clamp(count, 2, 64);

        string key = "ticks" + w + "x" + h + "_" + count;
        if (cache.TryGetValue(key, out var s) && s != null) return s;

        var tex = NewTex(w, h);
        var px = new Color32[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                // 缝放在每一段的边界上（第 0 段左端和最后一段右端不画）
                float u = (x + 0.5f) / w * count;
                float frac = u - Mathf.Floor(u);
                float distToEdge = Mathf.Min(frac, 1f - frac) * (w / (float)count);
                float a = distToEdge < 0.75f ? 1f : 0f;
                px[y * w + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }

        tex.SetPixels32(px);
        tex.Apply();
        s = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f);
        s.name = key;
        s.hideFlags = HideFlags.DontSave;
        cache[key] = s;
        return s;
    }

    /// <summary>空心圆环（小地图玩家标记 / 准星用）</summary>
    public static Sprite Ring(int size = 64, float thickness = 0.16f)
    {
        string key = "ring" + size + "_" + thickness.ToString("F2");
        if (cache.TryGetValue(key, out var s) && s != null) return s;

        var tex = NewTex(size, size);
        var px = new Color32[size * size];
        float half = size * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f - half) / half;
                float dy = (y + 0.5f - half) / half;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Clamp01((1f - Mathf.Abs(r - (1f - thickness)) / thickness) * 1.6f);
                px[y * size + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(a) * 255f));
            }
        }

        tex.SetPixels32(px);
        tex.Apply();
        s = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        s.name = key;
        s.hideFlags = HideFlags.DontSave;
        cache[key] = s;
        return s;
    }

    /// <summary>竖向渐变（上亮下暗），给标题栏 / 卡头做「发光带」</summary>
    public static Sprite VerticalGradient(int w = 8, int h = 64, float top = 1f, float bottom = 0f, float power = 1f)
    {
        string key = "vgrad" + w + "x" + h + "_" + top.ToString("F2") + "_" + bottom.ToString("F2") + "_" + power.ToString("F2");
        if (cache.TryGetValue(key, out var s) && s != null) return s;

        var tex = NewTex(w, h);
        var px = new Color32[w * h];
        for (int y = 0; y < h; y++)
        {
            float t = (y + 0.5f) / h;                       // 0 = 底
            float v = Mathf.Lerp(bottom, top, Mathf.Pow(t, power));
            for (int x = 0; x < w; x++)
                px[y * w + x] = new Color32((byte)(v * 255f), (byte)(v * 255f), (byte)(v * 255f), 255);
        }

        tex.SetPixels32(px);
        tex.Apply();
        s = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f);
        s.name = key;
        s.hideFlags = HideFlags.DontSave;
        cache[key] = s;
        return s;
    }

    static Texture2D NewTex(int w, int h)
    {
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;
        tex.hideFlags = HideFlags.DontSave;
        return tex;
    }
}
