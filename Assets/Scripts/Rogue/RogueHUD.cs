using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// 肉鸽 HUD：屏幕上方中央的经验条（左边等级）+ 升级时的三选一卡牌面板。
///
/// 和 PlayerHUD / GameManager 一样走「运行时自建 UI」：场景里不存这些对象，
/// Start 时按名字往 HUD 画布上搭，引用丢了也不会白屏。
/// 经验条宽度沿用全项目唯一可靠的进度条做法：改 RectTransform.anchorMax.x（不用 fillAmount）。
///
/// 选卡操作：键盘 1 / 2 / 3（小键盘也算）**或直接点卡片**。
/// 鼠标点击走 uGUI Button（依赖 EventSystem + Canvas 上的 GraphicRaycaster，
/// 这两个都由 UiKit.EnsureEventSystem / RogueBootstrap.HudCanvas 保证存在）；
/// 只有卡片背景（Bg）开了 raycastTarget，文字不挡点击。
/// </summary>
public class RogueHUD : MonoBehaviour
{
    [Header("引用（留空自动找）")]
    public PlayerProgression progression;

    [Header("配色")]
    public Color xpFillColor = new Color(0.38f, 0.93f, 1f, 1f);
    public Color xpTrackColor = new Color(0.012f, 0.018f, 0.042f, 0.94f);
    public Color levelColor = new Color(0.72f, 0.96f, 1f, 1f);
    public Color cardBg = new Color(0.045f, 0.065f, 0.130f, 0.96f);
    public Color cardName = new Color(0.96f, 0.98f, 1f, 1f);
    public Color cardDesc = new Color(0.78f, 0.84f, 0.92f, 1f);
    public Color genericTagColor = new Color(0.55f, 0.72f, 0.95f, 1f);
    [Header("卡牌三色：通用蓝 / 树节点紫 / 树最终节点金")]
    public Color treeCardBg = new Color(0.11f, 0.060f, 0.175f, 0.97f);
    public Color finalCardBg = new Color(0.165f, 0.115f, 0.045f, 0.97f);
    public Color treeFrameColor = new Color(0.72f, 0.45f, 1.00f, 0.96f);
    public Color finalFrameColor = new Color(1.00f, 0.78f, 0.32f, 1.00f);
    public Color treeHeaderColor = new Color(0.58f, 0.28f, 0.95f, 0.30f);
    public Color finalHeaderColor = new Color(1.00f, 0.66f, 0.20f, 0.30f);
    public Color treeTagColor = new Color(0.84f, 0.68f, 1.00f, 1f);
    public Color finalTagColor = new Color(1.00f, 0.85f, 0.48f, 1f);

    RectTransform xpFill;
    Text levelText;
    Text xpText;

    GameObject cardRoot;
    Text cardTitle;
    Text ownedText;
    readonly List<CardWidget> cards = new List<CardWidget>();

    float pollTimer;
    int shownPending = -1;

    class CardWidget
    {
        public RectTransform root;
        public Image bg;
        public Image frame;
        public Image header;
        public Text index;
        public Text name;
        public Text tag;
        public Text desc;
        public Text stack;
        public Button button;
    }

    /// <summary>
    /// HUD 内容的父级：直接用 Canvas 根，不经过 RogueHUD 自己这个空对象。
    ///
    /// 原因是实测踩过：RogueHUD 自身被拉伸成「全屏」（anchor 0/1 + offset 0）之后，
    /// 它的 rect 仍然可能是 0×0 —— 子对象 anchorMin/Max=(0.5,1) 锚到一条零高度的线，
    /// 经验条就落在屏幕正中。Canvas 根的 RectTransform 由 Canvas 组件驱动，
    /// 尺寸永远是屏幕大小，直接挂上去最可靠。
    /// </summary>
    Transform UiRoot()
    {
        var c = GetComponentInParent<Canvas>();
        return c != null ? c.transform : transform;
    }

    void Start()
    {
        EnsureUnderCanvas();

        if (progression == null) progression = Object.FindAnyObjectByType<PlayerProgression>();
        if (progression != null) progression.Bind(this);

        BuildXpBar();
        BuildCardPanel();
        HideOffer();

        // 诊断：位置不对时先看 Logs\rogue_hud.txt（Unity 的 Debug.Log 有缓冲，游戏中途看不到）
        DumpLayout();
    }

    /// <summary>
    /// 自己必须挂在「全屏」RectTransform 上，否则 new 出来的 RectTransform UI 不渲染，
    /// 或者「锚到顶部中央」算到屏幕中间去了（父级只有 100×100 时就会那样）。
    /// RogueBootstrap 已经安排好，这里再兜一次：换场景、被手滑挂到球上的情况都能救回来。
    /// </summary>
    void EnsureUnderCanvas()
    {
        var target = RogueBootstrap.HudCanvas();
        if (transform.parent != target) transform.SetParent(target, false);

        var rt = GetComponent<RectTransform>();
        if (rt != null)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.localScale = Vector3.one;
        }
    }

    /// <summary>PlayerProgression.Start 里会调，保证两边引用不多不少</summary>
    public void Bind(PlayerProgression p)
    {
        progression = p;
    }

    void Update()
    {
        if (progression == null)
        {
            progression = Object.FindAnyObjectByType<PlayerProgression>();
            if (progression == null) return;
            progression.Bind(this);
        }

        pollTimer -= Time.unscaledDeltaTime;
        if (pollTimer <= 0f)
        {
            pollTimer = 0.05f;
            RefreshXpBar();
        }

        if (cardRoot != null && cardRoot.activeSelf)
        {
            // 面板开着的时候玩家可能又升一级，待选次数会变 —— 标题跟着刷新
            RefreshTitle();
            HandleCardInput();
        }
    }

    /// <summary>标题显示「还有 N 次待选」，只在次数变化时改文本</summary>
    void RefreshTitle()
    {
        if (cardTitle == null || progression == null) return;

        int pending = Mathf.Max(1, progression.pendingChoices);
        if (pending == shownPending) return;
        shownPending = pending;

        cardTitle.text = pending > 1
            ? "升级！选一张强化（还有 " + pending + " 次待选）"
            : "升级！选一张强化";
    }

    // ------------------------------------------------------------------ 经验条
    void RefreshXpBar()
    {
        if (progression == null || xpFill == null) return;

        // PvP：完全照服务器快照显示。
        // 服务器现在发的是「本级已攒经验」+「本级需求」，升级曲线逐级递增，客户端不用再自己反推 base。
        if (progression.serverDriven)
        {
            int lv = progression.DisplayLevel;
            float needSrv = Mathf.Max(1f, progression.serverXpNeed);
            float into = Mathf.Clamp(progression.DisplayXp, 0f, needSrv);

            SetBar(xpFill, into / needSrv);
            if (levelText != null) { levelText.text = "Lv " + lv; levelText.color = levelColor; }
            if (xpText != null) xpText.text = Mathf.FloorToInt(into) + " / " + Mathf.FloorToInt(needSrv);
            return;
        }

        float xp = progression.Xp;
        UpgradeDatabase.LevelProgress(xp, out float t, out int level, out int need);
        SetBar(xpFill, t);

        if (levelText != null)
        {
            levelText.text = "Lv " + level;
            levelText.color = levelColor;
        }

        if (xpText != null)
        {
            int into = Mathf.Clamp(Mathf.FloorToInt(xp - UpgradeDatabase.XpToReach(level)), 0, need);
            xpText.text = into + " / " + need;
        }
    }

    static void SetBar(RectTransform rt, float t01)
    {
        if (rt == null) return;
        t01 = Mathf.Clamp01(t01);
        Vector2 max = rt.anchorMax;
        max.x = t01;
        rt.anchorMax = max;
        Vector2 off = rt.offsetMax;
        off.x = 0f;
        rt.offsetMax = off;
        rt.gameObject.SetActive(t01 > 0.002f);
    }

    /// <summary>
    /// 把 HUD 的真实布局参数写进 Logs\rogue_hud.txt。
    /// 「经验条位置不对」这种问题光看代码会一直猜错，直接看数值最快。
    /// </summary>
    void DumpLayout()
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("=== RogueHUD 布局诊断 " + System.DateTime.Now.ToString("HH:mm:ss") + " ===");
            sb.AppendLine("Screen = " + Screen.width + " x " + Screen.height);

            var canvas = GetComponentInParent<Canvas>();
            if (canvas != null)
            {
                var crt = canvas.transform as RectTransform;
                sb.AppendLine($"Canvas '{canvas.name}' mode={canvas.renderMode} scaleFactor={canvas.scaleFactor} " +
                              $"rect={(crt != null ? crt.rect.ToString() : "?")} " +
                              $"sizeDelta={(crt != null ? crt.sizeDelta.ToString() : "?")}");
            }
            else sb.AppendLine("Canvas 没找到");

            var self = GetComponent<RectTransform>();
            sb.AppendLine(self != null
                ? $"RogueHUD self rect={self.rect} anchor={self.anchorMin}..{self.anchorMax}"
                : "RogueHUD self 无 RectTransform");

            var bar = GameObject.Find("XpBar");
            var barRt = bar != null ? bar.transform as RectTransform : null;
            if (barRt != null)
            {
                sb.AppendLine($"XpBar anchorMin={barRt.anchorMin} anchorMax={barRt.anchorMax} " +
                              $"pivot={barRt.pivot} anchoredPos={barRt.anchoredPosition} " +
                              $"sizeDelta={barRt.sizeDelta} rect={barRt.rect} " +
                              $"worldPos={barRt.position} parent={barRt.parent.name}");
            }
            else sb.AppendLine("XpBar 没找到");

            string dir = System.IO.Path.Combine(Application.dataPath, "..", "Logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "rogue_hud.txt"), sb.ToString());
        }
        catch { }
    }

    void BuildXpBar()
    {
        // 容器：顶部中央
        var root = new GameObject("XpBar", typeof(RectTransform));
        root.transform.SetParent(UiRoot(), false);
        var rt = root.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 1f);
        rt.anchorMax = new Vector2(0.5f, 1f);
        rt.pivot = new Vector2(0.5f, 1f);
        rt.anchoredPosition = new Vector2(0f, -16f);
        rt.sizeDelta = new Vector2(620f, 22f);

        // 底板：比条本身外扩一圈，把经验条和两端的文字收成一组
        var backdrop = NewImage("XpBackdrop", rt, HudTheme.Panel, UiArt.Panel(64, 14), Image.Type.Sliced);
        Expand(backdrop.rectTransform, 8f);
        backdrop.rectTransform.offsetMin = new Vector2(-8f, -34f);
        backdrop.rectTransform.offsetMax = new Vector2(8f, 8f);
        HudTheme.AddFrame(backdrop.transform, "XpBackdropFrame", 0f, HudTheme.Frame, 14, 2);

        var track = NewImage("XpTrack", rt, xpTrackColor, UiArt.Panel(64, 6), Image.Type.Sliced);
        Stretch(track.rectTransform);

        var fill = NewImage("XpFill", track.rectTransform, xpFillColor, UiArt.BarFill(), Image.Type.Simple);
        var fillRt = fill.rectTransform;
        fillRt.anchorMin = new Vector2(0f, 0f);
        fillRt.anchorMax = new Vector2(1f, 1f);
        fillRt.pivot = new Vector2(0f, 0.5f);
        fillRt.offsetMin = Vector2.zero;
        fillRt.offsetMax = Vector2.zero;
        xpFill = fillRt;

        // 刻度：每级经验按 10 段显示，进度读起来有「还差几格」的实感
        HudTheme.AddTicks(track.transform, "XpTicks", 620f, 22f, 10, new Color(0f, 0f, 0f, 0.5f));

        // 等级：条左边
        levelText = NewText("XPLevel", UiRoot(), 30, levelColor, TextAnchor.MiddleRight);
        var lrt = levelText.rectTransform;
        lrt.anchorMin = new Vector2(0.5f, 1f);
        lrt.anchorMax = new Vector2(0.5f, 1f);
        lrt.pivot = new Vector2(1f, 1f);
        lrt.anchoredPosition = new Vector2(-330f, -12f);
        lrt.sizeDelta = new Vector2(120f, 32f);
        levelText.text = "Lv 1";
        HudTheme.OutlineText(levelText, 2f);

        // 经验数字：条右边
        xpText = NewText("XPText", UiRoot(), 19, new Color(0.72f, 0.80f, 0.90f, 0.92f), TextAnchor.MiddleLeft);
        var xrt = xpText.rectTransform;
        xrt.anchorMin = new Vector2(0.5f, 1f);
        xrt.anchorMax = new Vector2(0.5f, 1f);
        xrt.pivot = new Vector2(0f, 1f);
        xrt.anchoredPosition = new Vector2(330f, -13f);
        xrt.sizeDelta = new Vector2(180f, 26f);
        xpText.text = "0 / 25";
        HudTheme.OutlineText(xpText, 1.6f);
    }

    // ------------------------------------------------------------------ 卡牌面板
    void BuildCardPanel()
    {
        cardRoot = new GameObject("UpgradeCards", typeof(RectTransform));
        cardRoot.transform.SetParent(UiRoot(), false);
        var rootRt = cardRoot.GetComponent<RectTransform>();
        Stretch(rootRt);

        // 全屏压暗（选卡不暂停，所以压暗要轻：0.80 → 0.30，保证还能看清场面）
        var dim = NewImage("CardDim", rootRt, new Color(0.01f, 0.02f, 0.04f, 0.30f), null, Image.Type.Simple);
        Stretch(dim.rectTransform);

        cardTitle = NewText("CardTitle", cardRoot.transform, 38, new Color(0.95f, 0.98f, 1f), TextAnchor.MiddleCenter);
        var trt = cardTitle.rectTransform;
        trt.anchorMin = new Vector2(0.5f, 0f);
        trt.anchorMax = new Vector2(0.5f, 0f);
        trt.pivot = new Vector2(0.5f, 0f);
        trt.anchoredPosition = new Vector2(0f, 418f);
        trt.sizeDelta = new Vector2(1000f, 52f);
        HudTheme.OutlineText(cardTitle, 2.4f);

        // 提示条：19 号字压在亮色地形上几乎看不见（实测过），所以垫一条半透明深色底
        var hintBg = NewImage("CardHintBg", cardRoot.transform, HudTheme.Panel, UiArt.Panel(48, 16), Image.Type.Sliced);
        var hbrt = hintBg.rectTransform;
        hbrt.anchorMin = new Vector2(0.5f, 0f);
        hbrt.anchorMax = new Vector2(0.5f, 0f);
        hbrt.pivot = new Vector2(0.5f, 0f);
        hbrt.anchoredPosition = new Vector2(0f, 384f);
        hbrt.sizeDelta = new Vector2(780f, 32f);
        HudTheme.AddFrame(hintBg.transform, "CardHintFrame", 0f, HudTheme.WithAlpha(HudTheme.Frame, 0.55f), 16, 1);

        var hint = NewText("CardHint", cardRoot.transform, 19, new Color(0.86f, 0.92f, 1f), TextAnchor.MiddleCenter);
        var hrt = hint.rectTransform;
        hrt.anchorMin = new Vector2(0.5f, 0f);
        hrt.anchorMax = new Vector2(0.5f, 0f);
        hrt.pivot = new Vector2(0.5f, 0f);
        hrt.anchoredPosition = new Vector2(0f, 388f);
        hrt.sizeDelta = new Vector2(1000f, 26f);
        hint.text = "鼠标点击卡片 或 按 1 / 2 / 3 选择  ·  选卡不暂停，WASD 照常能走";

        for (int i = 0; i < 3; i++)
        {
            float x = (i - 1) * 330f;
            cards.Add(BuildCard(cardRoot.transform, i, x));
        }

        ownedText = NewText("OwnedText", cardRoot.transform, 17, new Color(0.62f, 0.72f, 0.86f, 0.9f), TextAnchor.MiddleCenter);
        var ort = ownedText.rectTransform;
        ort.anchorMin = new Vector2(0.5f, 0f);
        ort.anchorMax = new Vector2(0.5f, 0f);
        ort.pivot = new Vector2(0.5f, 0f);
        ort.anchoredPosition = new Vector2(0f, 44f);
        ort.sizeDelta = new Vector2(1600f, 26f);
        ownedText.text = "";
    }

    /// <summary>
    /// 卡牌放在屏幕下三分之一：球在屏幕中间，选卡时仍然看得见自己在往哪跑。
    /// 卡尺寸 300×296，三张并排。
    /// </summary>
    CardWidget BuildCard(Transform parent, int index, float x)
    {
        var w = new CardWidget();

        var go = new GameObject("Card_" + (index + 1), typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 0f);
        rt.anchorMax = new Vector2(0.5f, 0f);
        rt.pivot = new Vector2(0.5f, 0f);
        rt.sizeDelta = new Vector2(300f, 296f);
        rt.anchoredPosition = new Vector2(x, 84f);
        w.root = rt;

        w.bg = NewImage("Bg", rt, cardBg, UiArt.Panel(64, 16), Image.Type.Sliced);
        Stretch(w.bg.rectTransform);

        // 卡头：顶部一条上亮下暗的渐变带，名字落在上面更醒目
        w.header = NewImage("Header", rt, HudTheme.WithAlpha(HudTheme.Accent, 0.22f),
                            UiArt.VerticalGradient(8, 64, 1f, 0f, 1.4f), Image.Type.Simple);
        var hrt = w.header.rectTransform;
        hrt.anchorMin = new Vector2(0f, 1f);
        hrt.anchorMax = new Vector2(1f, 1f);
        hrt.pivot = new Vector2(0.5f, 1f);
        hrt.offsetMin = new Vector2(0f, -96f);
        hrt.offsetMax = Vector2.zero;

        // 发光描边：颜色由 ShowOffer 按三色分级（通用蓝 / 树节点紫 / 最终节点金）改
        w.frame = HudTheme.AddFrame(rt, "Frame", 0f, HudTheme.Frame, 16, 2);

        // 鼠标点击：Button 挂在卡片根上，只有背景开 raycastTarget（文字不挡）。
        // 颜色过渡用 ColorTint —— 它改的是 CanvasRenderer 的颜色乘数，不会覆盖 ShowOffer 里
        // 按卡牌分级设的 bg.color（蓝/紫/金三种底色都还在）。
        w.bg.raycastTarget = true;

        w.button = go.AddComponent<Button>();
        w.button.targetGraphic = w.bg;
        w.button.transition = Selectable.Transition.ColorTint;
        var tintColors = w.button.colors;
        tintColors.normalColor = Color.white;
        tintColors.highlightedColor = new Color(1.35f, 1.45f, 1.70f, 1f);   // 悬停：整体提亮
        tintColors.pressedColor = new Color(0.72f, 0.78f, 0.95f, 1f);
        tintColors.selectedColor = Color.white;
        tintColors.disabledColor = new Color(0.5f, 0.5f, 0.5f, 1f);
        tintColors.fadeDuration = 0.08f;
        w.button.colors = tintColors;
        w.button.navigation = new Navigation { mode = Navigation.Mode.None };

        int cardIndex = index;                       // 闭包必须捕获副本，否则三张卡都是 3
        w.button.onClick.AddListener(() => PickByMouse(cardIndex));

        // 悬停时整张卡轻微放大，鼠标用户一眼能看出"这张可以点"
        var hover = go.AddComponent<CardHover>();
        hover.target = rt;

        w.index = NewText("Index", rt, 24, new Color(0.5f, 0.66f, 0.86f), TextAnchor.MiddleLeft);
        Place(w.index.rectTransform, new Vector2(0f, 1f), new Vector2(16f, -12f), new Vector2(60f, 28f), new Vector2(0f, 1f));
        w.index.text = (index + 1).ToString();
        HudTheme.OutlineText(w.index, 1.4f);

        w.name = NewText("Name", rt, 28, cardName, TextAnchor.MiddleCenter);
        Place(w.name.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -64f), new Vector2(272f, 38f), new Vector2(0.5f, 1f));
        HudTheme.OutlineText(w.name, 1.8f);

        w.tag = NewText("Tag", rt, 15, genericTagColor, TextAnchor.MiddleCenter);
        Place(w.tag.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -102f), new Vector2(276f, 22f), new Vector2(0.5f, 1f));
        HudTheme.OutlineText(w.tag, 1.2f);

        w.desc = NewText("Desc", rt, 18, cardDesc, TextAnchor.UpperCenter);
        var drt = w.desc.rectTransform;
        Place(drt, new Vector2(0.5f, 1f), new Vector2(0f, -136f), new Vector2(264f, 118f), new Vector2(0.5f, 1f));
        w.desc.horizontalOverflow = HorizontalWrapMode.Wrap;
        w.desc.verticalOverflow = VerticalWrapMode.Overflow;
        w.desc.lineSpacing = 1.12f;
        HudTheme.OutlineText(w.desc, 1.2f);

        w.stack = NewText("Stack", rt, 15, new Color(0.6f, 0.7f, 0.84f), TextAnchor.MiddleCenter);
        Place(w.stack.rectTransform, new Vector2(0.5f, 0f), new Vector2(0f, 14f), new Vector2(272f, 22f), new Vector2(0.5f, 0f));
        HudTheme.OutlineText(w.stack, 1.2f);

        return w;
    }

    /// <summary>HUD 调：展示三张卡（progression 传入，选完回调 progression.Pick）</summary>
    public void ShowOffer(List<UpgradeDef> offer)
    {
        if (cardRoot == null) return;
        if (offer == null || offer.Count == 0) return;

        for (int i = 0; i < cards.Count; i++)
        {
            bool used = i < offer.Count;
            cards[i].root.gameObject.SetActive(used);
            if (!used) continue;

            var def = offer[i];
            int have = progression != null && progression.upgrades != null ? progression.upgrades.StacksOf(def.id) : 0;

            cards[i].name.text = def.name;
            cards[i].desc.text = def.desc;

            CardColor color = UpgradeDatabase.ColorOf(def);
            if (color == CardColor.Gold)
            {
                cards[i].tag.text = "★ 最终强化 · 【" + UpgradeDatabase.TreeName(def.tree) + "树】";
                cards[i].tag.color = finalTagColor;
                cards[i].bg.color = finalCardBg;
                cards[i].name.color = finalTagColor;
                if (cards[i].frame != null) cards[i].frame.color = finalFrameColor;
                if (cards[i].header != null) cards[i].header.color = finalHeaderColor;
            }
            else if (color == CardColor.Purple)
            {
                string reqText = string.IsNullOrEmpty(def.requires) ? "起始节点" : "前置 " + RequiresName(def);
                cards[i].tag.text = "【" + UpgradeDatabase.TreeName(def.tree) + "树】" + reqText;
                cards[i].tag.color = treeTagColor;
                cards[i].bg.color = treeCardBg;
                cards[i].name.color = cardName;
                if (cards[i].frame != null) cards[i].frame.color = treeFrameColor;
                if (cards[i].header != null) cards[i].header.color = treeHeaderColor;
            }
            else
            {
                cards[i].tag.text = "通用强化";
                cards[i].tag.color = genericTagColor;
                cards[i].bg.color = cardBg;
                cards[i].name.color = cardName;
                if (cards[i].frame != null) cards[i].frame.color = HudTheme.Frame;
                if (cards[i].header != null) cards[i].header.color = HudTheme.WithAlpha(HudTheme.Accent, 0.22f);
            }

            cards[i].stack.text = "第 " + (have + 1) + " 层 / 最多 " + def.maxStacks + " 层";
        }

        if (cardTitle != null)
        {
            shownPending = -1;
            RefreshTitle();
        }

        if (ownedText != null)
            ownedText.text = progression != null && progression.upgrades != null
                ? "已获得：" + progression.upgrades.DescribeOwned()
                : "";

        cardRoot.SetActive(true);
    }

    static string RequiresName(UpgradeDef def)
    {
        var req = UpgradeDatabase.ById(def.requires);
        return req != null ? req.name : def.requires;
    }

    CardFlight latestFlight;

    public void PlayCardFlight(int index, UpgradeDef def, Transform player)
    {
        if (index < 0 || index >= cards.Count || !player || def == null) return;
        var rarity = UpgradeDatabase.ColorOf(def);
        Color tint = rarity == CardColor.Gold ? new Color(1f,.71f,.08f)
                   : rarity == CardColor.Purple ? new Color(.72f,.35f,1f)
                   : new Color(.08f,.80f,1f);
        if (latestFlight) latestFlight.HideLabel();
        var go = new GameObject("CardFlight",typeof(RectTransform),typeof(CanvasRenderer),typeof(CardFlight));
        go.transform.SetParent(UiRoot(),false);
        Stretch((RectTransform)go.transform);
        var title = NewText("SelectedCard",go.transform,30,Color.white,TextAnchor.MiddleCenter);
        title.text = def.name;
        HudTheme.OutlineText(title,2f);
        latestFlight = go.GetComponent<CardFlight>();
        latestFlight.Play(cards[index].root,player,tint,title);
    }

    public void HideOffer()
    {
        if (cardRoot != null) cardRoot.SetActive(false);
    }

    /// <summary>鼠标点第 index 张卡：和键盘 1/2/3 走完全同一条路（progression.Pick）</summary>
    void PickByMouse(int index)
    {
        if (progression == null) return;

        var offer = progression.CurrentOffer;
        if (offer == null || index < 0 || index >= offer.Count) return;

        progression.Pick(index);
    }

    void HandleCardInput()
    {
        if (progression == null || progression.CurrentOffer == null) return;

        int pick = -1;
        if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Keypad1)) pick = 0;
        else if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.Keypad2)) pick = 1;
        else if (Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.Keypad3)) pick = 2;

        if (pick < 0) return;
        if (pick >= progression.CurrentOffer.Count) return;

        progression.Pick(pick);
    }

    // ------------------------------------------------------------------ 小工具
    static Image NewImage(string name, Transform parent, Color color, Sprite sprite, Image.Type type)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(parent, false);

        var img = go.GetComponent<Image>();
        img.color = color;
        img.raycastTarget = false;
        if (sprite != null)
        {
            img.sprite = sprite;
            img.type = type;
        }

        var rt = img.rectTransform;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        return img;
    }

    static Text NewText(string name, Transform parent, int size, Color color, TextAnchor anchor)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        go.transform.SetParent(parent, false);

        var t = go.GetComponent<Text>();
        t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        t.fontSize = size;
        t.color = color;
        t.alignment = anchor;
        t.raycastTarget = false;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        return t;
    }

    static void Place(RectTransform rt, Vector2 anchor, Vector2 pos, Vector2 size, Vector2 pivot)
    {
        rt.anchorMin = anchor;
        rt.anchorMax = anchor;
        rt.pivot = pivot;
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
    }

    static void Stretch(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }

    static void Expand(RectTransform rt, float amount)
    {
        Stretch(rt);
        rt.offsetMin = new Vector2(-amount, -amount);
        rt.offsetMax = new Vector2(amount, amount);
    }
}

/// <summary>
/// 卡片的鼠标悬停反馈：整张卡轻微放大。
/// 只做"看得见能点"这件事，不参与任何判定 —— 点击本身走 Button.onClick。
/// </summary>
public class CardHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    public RectTransform target;
    public float hoverScale = 1.035f;

    public void OnPointerEnter(PointerEventData eventData)
    {
        if (target != null) target.localScale = Vector3.one * hoverScale;
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        if (target != null) target.localScale = Vector3.one;
    }

    void OnDisable()
    {
        // 面板收起时复位，否则下次弹出来还是放大的
        if (target != null) target.localScale = Vector3.one;
    }
}
