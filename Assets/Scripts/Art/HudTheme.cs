using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// HUD / 菜单的统一视觉主题（表现层，不参与任何判定）。
///
/// 背景：项目里 UI 是三批人写的 —— 场景烘焙的 PlayerHUD、运行时自建的 RogueHUD、
/// 客户端的 UiKit，三边各用一套颜色，凑出来就是「默认 Arial + 纯色矩形」。
/// 这次把所有颜色收进这一个文件，按 ArenaArt 当前风格（霓虹 / 卡通）给值，
/// 各处只调这里的接口，不再各自写死 Color。
///
/// 约定：
///   · 面板一律「深色半透明底 + 一圈发光描边」，不用实心灰块；
///   · 文字统一带一层深色描边，压在亮色地形上也能读；
///   · 强调色只用两个：冷色（Accent，状态/进度）和暖色（AccentWarm，树卡/提示）。
/// </summary>
public static class HudTheme
{
    public static bool IsToon { get { return ArenaArt.IsToon; } }

    // ------------------------------------------------------------------ 面板 / 底槽
    public static Color Panel
    {
        get { return IsToon ? new Color(0.10f, 0.15f, 0.24f, 0.80f) : new Color(0.030f, 0.045f, 0.095f, 0.82f); }
    }

    public static Color PanelSolid
    {
        get { return IsToon ? new Color(0.13f, 0.19f, 0.30f, 0.96f) : new Color(0.045f, 0.065f, 0.130f, 0.96f); }
    }

    /// <summary>面板描边：霓虹是冷青，卡通是亮天蓝</summary>
    public static Color Frame
    {
        get { return IsToon ? new Color(0.58f, 0.86f, 1.00f, 0.90f) : new Color(0.30f, 0.78f, 1.00f, 0.80f); }
    }

    /// <summary>进度条底槽：比面板更暗，让填充色跳出来</summary>
    public static Color Track
    {
        get { return IsToon ? new Color(0.05f, 0.08f, 0.14f, 0.92f) : new Color(0.012f, 0.018f, 0.042f, 0.94f); }
    }

    // ------------------------------------------------------------------ 文字
    public static Color TextMain { get { return new Color(0.95f, 0.98f, 1f, 1f); } }
    public static Color TextMuted { get { return new Color(0.66f, 0.76f, 0.90f, 1f); } }
    public static Color TextDim { get { return new Color(0.48f, 0.57f, 0.70f, 1f); } }

    // ------------------------------------------------------------------ 强调色
    public static Color Accent { get { return IsToon ? new Color(0.45f, 0.86f, 1f, 1f) : new Color(0.36f, 0.88f, 1f, 1f); } }
    public static Color AccentWarm { get { return new Color(1f, 0.78f, 0.36f, 1f); } }
    public static Color Warn { get { return new Color(1f, 0.42f, 0.30f, 1f); } }
    public static Color Good { get { return new Color(0.42f, 1f, 0.62f, 1f); } }

    // ------------------------------------------------------------------ 进度条
    public static Color HealthFill { get { return IsToon ? new Color(1f, 0.40f, 0.38f, 1f) : new Color(1f, 0.30f, 0.36f, 1f); } }
    public static Color HealthGhost { get { return new Color(1f, 0.92f, 0.78f, 0.88f); } }
    public static Color DashFill { get { return IsToon ? new Color(0.42f, 0.96f, 0.62f, 1f) : new Color(0.30f, 0.96f, 0.72f, 1f); } }
    public static Color DashCooling { get { return new Color(0.50f, 0.58f, 0.70f, 1f); } }
    public static Color XpFill { get { return IsToon ? new Color(0.46f, 0.90f, 1f, 1f) : new Color(0.38f, 0.93f, 1f, 1f); } }

    // ------------------------------------------------------------------ 工具
    public static Color WithAlpha(Color c, float a)
    {
        return new Color(c.r, c.g, c.b, a);
    }

    /// <summary>给文字加深色描边 + 一点投影：亮色地形上不描边基本读不出来</summary>
    public static void OutlineText(Text t, float distance = 1.6f, float alpha = 0.85f)
    {
        if (t == null) return;

        var o = t.GetComponent<Outline>();
        if (o == null) o = t.gameObject.AddComponent<Outline>();
        o.effectColor = new Color(0.01f, 0.02f, 0.05f, alpha);
        o.effectDistance = new Vector2(distance, -distance);
        o.useGraphicAlpha = true;
    }

    /// <summary>统一字体 + 颜色 + 描边。size 传 0 表示不改字号</summary>
    public static void StyleText(Text t, Color color, int size = 0, float outlineDistance = 1.6f)
    {
        if (t == null) return;
        if (t.font == null) t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (size > 0) t.fontSize = size;
        t.color = color;
        OutlineText(t, outlineDistance);
    }

    /// <summary>
    /// 在 parent 下加一圈圆角发光描边（中间全透明，不挡底下的条）。
    /// expand = 相对父级向外扩多少像素。
    /// </summary>
    public static Image AddFrame(Transform parent, string name, float expand, Color color,
                                  int radius = 10, int thickness = 2)
    {
        if (parent == null) return null;

        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(parent, false);

        var img = go.GetComponent<Image>();
        var sprite = UiArt.Frame(64, radius, thickness);
        if (sprite != null)
        {
            img.sprite = sprite;
            img.type = Image.Type.Sliced;
        }
        img.color = color;
        img.raycastTarget = false;

        var rt = img.rectTransform;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.offsetMin = new Vector2(-expand, -expand);
        rt.offsetMax = new Vector2(expand, expand);
        return img;
    }

    /// <summary>在 parent 下加一块圆角底板（半透明深色），用来把零散的条/字收成一组</summary>
    public static Image AddBackdrop(Transform parent, string name, Vector2 size, Vector2 anchoredPos,
                                     Vector2 anchor, Color color, int radius = 14)
    {
        if (parent == null) return null;

        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(parent, false);

        var img = go.GetComponent<Image>();
        var sprite = UiArt.Panel(64, radius);
        if (sprite != null)
        {
            img.sprite = sprite;
            img.type = Image.Type.Sliced;
        }
        img.color = color;
        img.raycastTarget = false;

        var rt = img.rectTransform;
        rt.anchorMin = anchor;
        rt.anchorMax = anchor;
        rt.pivot = anchor;
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;
        return img;
    }

    /// <summary>在 parent 下加一条进度条刻度层（等分竖线），让血量/经验读得出「还差多少」</summary>
    public static Image AddTicks(Transform parent, string name, float width, float height, int count,
                                  Color color)
    {
        if (parent == null || count < 2) return null;

        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(parent, false);

        var img = go.GetComponent<Image>();
        img.sprite = UiArt.Ticks(Mathf.RoundToInt(width), Mathf.RoundToInt(height), count);
        img.type = Image.Type.Simple;
        img.color = color;
        img.raycastTarget = false;

        var rt = img.rectTransform;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        return img;
    }
}
