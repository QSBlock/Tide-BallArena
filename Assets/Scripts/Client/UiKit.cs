using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// 极简运行时 UI 工具（不依赖场景里的预制体/资源）：
/// 画布、文本、圆角面板、按钮、输入框、进度条，全部代码生成。
///
/// 为什么不用 Dropdown/Slider：uGUI 的 Dropdown 需要一整套 template 层级，运行时手搓容易崩；
/// 这里统一用「◀ 值 ▶」按钮组，鼠标点得动、键盘也不冲突，代码量还少一半。
/// </summary>
public static class UiKit
{
    public const int UiLayer = 500;

    static Font _font;
    public static Font Font
    {
        get
        {
            if (_font == null) _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            return _font;
        }
    }

    // 颜色统一走 HudTheme（按当前美术风格给值），不再在这里各写一套。
    // 注意必须是属性而不是 static readonly：风格是运行时可变的，字段会在类型初始化时就被定死。
    static Color PanelColor { get { return HudTheme.PanelSolid; } }
    static Color ButtonColor { get { return IsToon ? new Color(0.22f, 0.34f, 0.52f, 1f) : new Color(0.10f, 0.16f, 0.28f, 1f); } }
    static Color ButtonHover { get { return IsToon ? new Color(0.30f, 0.44f, 0.64f, 1f) : new Color(0.15f, 0.24f, 0.40f, 1f); } }
    static Color TextColor { get { return HudTheme.TextMain; } }
    static Color MutedColor { get { return HudTheme.TextMuted; } }
    static Color AccentColor { get { return HudTheme.Accent; } }

    static bool IsToon { get { return ArenaArt.IsToon; } }

    // ------------------------------------------------------------------ 画布
    public static Canvas CreateCanvas(string name, int sortingOrder = UiLayer)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = go.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = sortingOrder;

        var scaler = go.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;

        EnsureEventSystem();
        return canvas;
    }

    /// <summary>
    /// 场景里没有 EventSystem 时补一个（Demo 场景本来就没有），并且让它跨场景存活。
    ///
    /// 必须 DontDestroyOnLoad：PvP 每局开始时 MatchFlow 会 LoadScene 重载场景复血复位，
    /// EventSystem 原本建在场景根上，会跟着一起被销毁 —— 而主菜单/暂停菜单的 Canvas
    /// 挂在 ClientRoot（DontDestroyOnLoad）下还活着，于是「界面在、但点不动」。
    /// 症状：对局中按 ESC 能弹出暂停菜单，三个按钮点了全没反应。
    /// </summary>
    public static void EnsureEventSystem()
    {
        var es = UnityEngine.Object.FindAnyObjectByType<EventSystem>();

        if (es == null)
        {
            var go = new GameObject("EventSystem", typeof(EventSystem));
            es = go.GetComponent<EventSystem>();
        }

        // 跨场景存活（只对根对象有效；已经是别人的子对象就不动它）
        if (es.transform.parent == null) UnityEngine.Object.DontDestroyOnLoad(es.gameObject);

        // 已经有输入模块就不重复加。注意要查 BaseInputModule，不能只看 EventSystem ——
        // EventSystem 存在但没有 InputModule 时，界面上一切点击都不会触发。
        if (es.GetComponent<BaseInputModule>() != null) return;

        // activeInputHandler = Both（工程现状）：旧版模块最稳，而且项目里所有输入
        // 都是 Input.GetKeyDown / GetAxisRaw 这一套。
#if ENABLE_LEGACY_INPUT_MANAGER
        es.gameObject.AddComponent<StandaloneInputModule>();
#else
        var inputSystemModule = Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem");
        if (inputSystemModule != null) es.gameObject.AddComponent(inputSystemModule);
        else es.gameObject.AddComponent<StandaloneInputModule>();
#endif
    }

    // ------------------------------------------------------------------ 基础件
    public static RectTransform Rect(Transform parent, string name)
    {
        var go = new GameObject(name, typeof(RectTransform));
        var rt = go.GetComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchorMin = new Vector2(0.5f, 0.5f);
        rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = Vector2.zero;
        return rt;
    }

    public static Image Panel(Transform parent, string name, Color? color = null, bool rounded = true)
    {
        var rt = Rect(parent, name);
        var img = rt.gameObject.AddComponent<Image>();
        if (rounded)
        {
            img.sprite = UiArt.Panel(64, 14);
            img.type = Image.Type.Sliced;
        }
        img.color = color ?? PanelColor;
        img.raycastTarget = true;
        return img;
    }

    public static Image Flat(Transform parent, string name, Color color, bool raycast = false)
    {
        var rt = Rect(parent, name);
        var img = rt.gameObject.AddComponent<Image>();
        img.color = color;
        img.raycastTarget = raycast;
        return img;
    }

    public static Text Label(Transform parent, string text, int size = 26, Color? color = null,
                             TextAnchor anchor = TextAnchor.MiddleCenter, Vector2? sizeOverride = null)
    {
        var rt = Rect(parent, "Text");
        // 必须给宽度：Unity 默认新建 RectTransform 是 100×100，96 号字只能塞一个字，
        // 结果就是「小 球 对 战」竖着排、还和别的文本叠在一起（实测过）。
        rt.sizeDelta = sizeOverride ?? new Vector2(1400f, 90f);

        var t = rt.gameObject.AddComponent<Text>();
        t.font = Font;
        t.fontSize = size;
        t.color = color ?? TextColor;
        t.alignment = anchor;
        t.text = text;
        t.raycastTarget = false;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;   // 不换行，宁可出框也别竖排
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.supportRichText = false;
        HudTheme.OutlineText(t, size >= 40 ? 2.4f : 1.6f);
        return t;
    }

    public static Button Button(Transform parent, string caption, Vector2 size, Action onClick,
                                int fontSize = 26, Color? bg = null)
    {
        var img = Panel(parent, "Btn_" + caption, bg ?? ButtonColor, rounded: true);
        img.rectTransform.sizeDelta = size;

        // 按钮描边：和 HUD 面板同一套语言（发光边 + 深色底）
        HudTheme.AddFrame(img.transform, "BtnFrame", 0f, HudTheme.WithAlpha(HudTheme.Frame, 0.65f), 14, 2);

        var btn = img.gameObject.AddComponent<Button>();
        var colors = btn.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1.22f, 1.26f, 1.34f, 1f);
        colors.pressedColor = new Color(0.78f, 0.80f, 0.86f, 1f);
        colors.selectedColor = Color.white;
        colors.fadeDuration = 0.08f;
        btn.colors = colors;

        if (onClick != null) btn.onClick.AddListener(() => onClick());

        var label = Label(img.transform, caption, fontSize);
        var lrt = label.rectTransform;
        lrt.anchorMin = Vector2.zero;
        lrt.anchorMax = Vector2.one;
        lrt.offsetMin = new Vector2(8f, 2f);
        lrt.offsetMax = new Vector2(-8f, -2f);

        return btn;
    }

    /// <summary>「◀ 值 ▶」选择器：返回中间那个文本，调用方自己更新它</summary>
    public static Text Spinner(Transform parent, string caption, string value, Vector2 pos,
                               Action prev, Action next, out Button left, out Button right, float width = 720f)
    {
        var row = Rect(parent, "Row_" + caption);
        row.sizeDelta = new Vector2(width, 56f);
        row.anchoredPosition = pos;

        // 左：标签（占 0–40%）
        var cap = Label(row, caption, 24, MutedColor, TextAnchor.MiddleLeft, new Vector2(0f, 0f));
        var crt = cap.rectTransform;
        crt.anchorMin = new Vector2(0f, 0f);
        crt.anchorMax = new Vector2(0.40f, 1f);
        crt.offsetMin = new Vector2(10f, 0f);
        crt.offsetMax = Vector2.zero;

        // ◀ 在 42%
        left = Button(row, "◀", new Vector2(48f, 44f), prev, 22);
        var lrt = left.GetComponent<RectTransform>();
        lrt.anchorMin = new Vector2(0.42f, 0.5f);
        lrt.anchorMax = new Vector2(0.42f, 0.5f);
        lrt.anchoredPosition = new Vector2(24f, 0f);

        // 值在 46–88%
        var val = Label(row, value, 24, TextColor, TextAnchor.MiddleCenter, new Vector2(0f, 0f));
        var vrt = val.rectTransform;
        vrt.anchorMin = new Vector2(0.46f, 0f);
        vrt.anchorMax = new Vector2(0.88f, 1f);
        vrt.offsetMin = Vector2.zero;
        vrt.offsetMax = Vector2.zero;

        // ▶ 在 92%
        right = Button(row, "▶", new Vector2(48f, 44f), next, 22);
        var rrt = right.GetComponent<RectTransform>();
        rrt.anchorMin = new Vector2(0.92f, 0.5f);
        rrt.anchorMax = new Vector2(0.92f, 0.5f);
        rrt.anchoredPosition = Vector2.zero;

        return val;
    }

    public static InputField Input(Transform parent, string placeholder, Vector2 size, string initial = "")
    {
        var bg = Panel(parent, "Input", new Color(0.07f, 0.09f, 0.13f, 1f));
        bg.rectTransform.sizeDelta = size;

        var field = bg.gameObject.AddComponent<InputField>();

        var textRt = Rect(bg.transform, "Text");
        var text = textRt.gameObject.AddComponent<Text>();
        text.font = Font;
        text.fontSize = 24;
        text.color = TextColor;
        text.alignment = TextAnchor.MiddleLeft;
        text.supportRichText = false;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        textRt.anchorMin = Vector2.zero;
        textRt.anchorMax = Vector2.one;
        textRt.offsetMin = new Vector2(16f, 4f);
        textRt.offsetMax = new Vector2(-16f, -4f);

        var phRt = Rect(bg.transform, "Placeholder");
        var ph = phRt.gameObject.AddComponent<Text>();
        ph.font = Font;
        ph.fontSize = 24;
        ph.color = new Color(0.5f, 0.55f, 0.65f, 1f);
        ph.alignment = TextAnchor.MiddleLeft;
        ph.supportRichText = false;
        ph.text = placeholder;
        phRt.anchorMin = Vector2.zero;
        phRt.anchorMax = Vector2.one;
        phRt.offsetMin = new Vector2(16f, 4f);
        phRt.offsetMax = new Vector2(-16f, -4f);

        field.textComponent = text;
        field.placeholder = ph;
        field.targetGraphic = bg;
        field.lineType = InputField.LineType.SingleLine;
        field.text = initial ?? "";

        return field;
    }

    public static Image Bar(Transform parent, Vector2 size, Color fillColor)
    {
        var bg = Flat(parent, "BarBg", new Color(0f, 0f, 0f, 0.45f), raycast: false);
        bg.rectTransform.sizeDelta = size;

        var fill = Flat(bg.transform, "BarFill", fillColor, raycast: false);
        var frt = fill.rectTransform;
        frt.anchorMin = new Vector2(0f, 0f);
        frt.anchorMax = new Vector2(0f, 1f);
        frt.pivot = new Vector2(0f, 0.5f);
        frt.offsetMin = new Vector2(2f, 2f);
        frt.offsetMax = new Vector2(2f, -2f);
        frt.sizeDelta = new Vector2(0f, -4f);

        return fill;
    }

    public static void SetWidthFraction(Image fill, float t01)
    {
        if (fill == null) return;
        var rt = fill.rectTransform;
        var parent = rt.parent as RectTransform;
        float full = parent != null ? parent.rect.width : 100f;
        rt.sizeDelta = new Vector2(Mathf.Clamp01(t01) * Mathf.Max(0f, full - 4f), rt.sizeDelta.y);
    }

    public static void SetActive(Component c, bool on)
    {
        if (c != null && c.gameObject.activeSelf != on) c.gameObject.SetActive(on);
    }
}
