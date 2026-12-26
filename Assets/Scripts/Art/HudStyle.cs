using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// HUD 皮肤：运行时把场景里烘焙好的血条 / 冲刺条 / 小地图 / 文字全部重套一遍。
///
/// 为什么不在编辑器里直接塞 sprite：UiArt 生成的 Sprite/Texture 带 HideFlags.DontSave，
/// 场景重载后引用会丢（游戏里就退回纯色矩形）。所以统一在 Start 里按名字重新套一遍，
/// 场景里存不存都无所谓 —— 也正因为是「按名字重套」，改这里的代码不需要重建场景。
///
/// 2026-12-13 这次重做：原来只是换 sprite + 颜色，现在是完整的一套视觉 ——
///   · 左上角血条/冲刺条收进一块半透明底板，加发光描边，血条加刻度段；
///   · 所有文字加深色描边（压在亮色地形上原来几乎读不出来）；
///   · 小地图换成深色底 + 发光边框，玩家点带一圈脉冲光环；
///   · 颜色全部走 HudTheme，跟着 ArenaArt 的风格（霓虹 / 卡通）走，不再各写各的。
/// </summary>
public class HudStyle : MonoBehaviour
{
    [Header("血条")]
    public Color healthFill = new Color(1f, 0.30f, 0.36f, 1f);
    public Color healthGhost = new Color(1f, 0.92f, 0.78f, 0.88f);
    public Color trackColor = new Color(0.012f, 0.018f, 0.042f, 0.94f);

    [Header("冲刺条")]
    public Color dashFill = new Color(0.30f, 0.96f, 0.72f, 1f);

    [Header("细节")]
    [Tooltip("血条分成几段（刻度缝），0 = 不画")]
    public int healthSegments = 10;
    [Tooltip("是否给左上角的血条/冲刺条加一块底板")]
    public bool clusterBackdrop = true;

    bool styled;

    void Start()
    {
        Apply();
    }

    /// <summary>重套整套皮肤。幂等：同一个对象上重复调用不会叠两层面板。</summary>
    public void Apply()
    {
        if (styled) return;
        styled = true;

        StyleCluster();
        StyleTexts();
        StyleMinimap();
    }

    // ------------------------------------------------------------------ 左上角：血条 + 冲刺条
    void StyleCluster()
    {
        var healthBar = FindRect("HealthBar");
        var dashBar = FindRect("DashBar");

        // 底板：把血条 / 冲刺条 / 文字收成一组，不再是散在屏幕上的三块
        if (clusterBackdrop && healthBar != null)
        {
            var parent = healthBar.parent;
            if (parent != null)
            {
                var back = HudTheme.AddBackdrop(parent, "HudClusterBackdrop",
                                                new Vector2(452f, 92f), new Vector2(14f, -14f),
                                                new Vector2(0f, 1f), HudTheme.Panel, 16);
                if (back != null)
                {
                    // 底板必须排在所有条的前面（先画），否则会把血条盖住
                    back.transform.SetAsFirstSibling();
                    HudTheme.AddFrame(back.transform, "HudClusterFrame", 0f, HudTheme.Frame, 16, 2);
                }
            }
        }

        StyleBar(healthBar, "BarBorder", "BarTrack", "BarGhost", "BarFill",
                 healthFill, healthGhost, healthSegments, 26f);

        StyleBar(dashBar, "DashBorder", "DashTrack", null, "DashFill",
                 dashFill, dashFill, 0, 14f);
    }

    /// <summary>重套一条进度条：底槽 / 残影 / 填充 / 描边 / 刻度</summary>
    void StyleBar(RectTransform root, string borderName, string trackName, string ghostName,
                  string fillName, Color fill, Color ghost, int segments, float height)
    {
        if (root == null) return;

        // 外框：原来是「比底槽外扩 3px 的实心深色块」，现在换成发光描边
        var border = FindImage(root, borderName);
        if (border != null)
        {
            border.sprite = UiArt.Frame(64, 8, 2);
            border.type = Image.Type.Sliced;
            border.color = HudTheme.Frame;
        }

        var track = FindImage(root, trackName);
        if (track != null)
        {
            track.sprite = UiArt.Panel(64, 8);
            track.type = Image.Type.Sliced;
            track.color = trackColor;
        }

        var fillImg = FindImage(root, fillName);
        if (fillImg != null)
        {
            fillImg.sprite = UiArt.BarFill();
            fillImg.type = Image.Type.Simple;
            fillImg.color = fill;
        }

        if (!string.IsNullOrEmpty(ghostName))
        {
            var ghostImg = FindImage(root, ghostName);
            if (ghostImg != null)
            {
                ghostImg.sprite = UiArt.BarFill();
                ghostImg.type = Image.Type.Simple;
                ghostImg.color = ghost;
            }
        }

        // 刻度层：盖在填充上面（后建 = 后画），让「还剩几格」一眼可读
        if (segments >= 2 && track != null)
        {
            HudTheme.AddTicks(track.transform, "BarTicks", root.rect.width, height, segments,
                              new Color(0f, 0f, 0f, 0.55f));
        }
    }

    // ------------------------------------------------------------------ 文字
    void StyleTexts()
    {
        var texts = GetComponentsInChildren<Text>(true);
        for (int i = 0; i < texts.Length; i++)
        {
            var t = texts[i];
            if (t == null) continue;

            switch (t.gameObject.name)
            {
                case "HealthText":
                    HudTheme.StyleText(t, HudTheme.TextMain, 22);
                    break;
                case "DashText":
                    HudTheme.StyleText(t, HudTheme.TextMuted, 18);
                    break;
                case "CollapseText":
                    HudTheme.StyleText(t, HudTheme.TextMain, 24, 2f);
                    break;
                case "DeathText":
                    HudTheme.StyleText(t, HudTheme.Warn, 64, 3f);
                    break;
                case "SpectateText":
                    HudTheme.StyleText(t, HudTheme.TextMain, 26, 2f);
                    break;
                default:
                    HudTheme.OutlineText(t);
                    break;
            }
        }
    }

    // ------------------------------------------------------------------ 小地图
    void StyleMinimap()
    {
        var border = FindImage(transform, "MiniBorder");
        if (border != null)
        {
            border.sprite = UiArt.Panel(64, 10);
            border.type = Image.Type.Sliced;
            border.color = HudTheme.PanelSolid;

            // 边框：外扩 3px 的一圈发光描边
            HudTheme.AddFrame(border.transform, "MiniFrame", 3f, HudTheme.Frame, 10, 2);
        }

        var dot = FindImage(transform, "PlayerDot");
        if (dot != null)
        {
            dot.sprite = UiArt.Dot(32);
            dot.type = Image.Type.Simple;
            dot.color = Color.white;

            // 玩家标记外圈再套一个脉冲环：在一堆色块里更容易找到自己
            var ringGo = new GameObject("PlayerDotRing", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            ringGo.transform.SetParent(dot.transform, false);
            var ring = ringGo.GetComponent<Image>();
            ring.sprite = UiArt.Ring(64, 0.22f);
            ring.type = Image.Type.Simple;
            ring.color = HudTheme.Accent;
            ring.raycastTarget = false;
            var rrt = ring.rectTransform;
            rrt.anchorMin = new Vector2(0.5f, 0.5f);
            rrt.anchorMax = new Vector2(0.5f, 0.5f);
            rrt.pivot = new Vector2(0.5f, 0.5f);
            rrt.anchoredPosition = Vector2.zero;
            rrt.sizeDelta = new Vector2(22f, 22f);

            var pulse = ringGo.AddComponent<HudPulse>();
            pulse.target = rrt;
            pulse.baseSize = 22f;
            pulse.amplitude = 5f;
            pulse.speed = 2.6f;
        }
    }

    // ------------------------------------------------------------------ 查找
    RectTransform FindRect(string objectName)
    {
        var all = GetComponentsInChildren<RectTransform>(true);
        for (int i = 0; i < all.Length; i++)
            if (all[i] != null && all[i].gameObject.name == objectName) return all[i];
        return null;
    }

    Image FindImage(Transform scope, string objectName)
    {
        if (scope == null) return null;
        var all = scope.GetComponentsInChildren<Image>(true);
        for (int i = 0; i < all.Length; i++)
            if (all[i] != null && all[i].gameObject.name == objectName) return all[i];
        return null;
    }
}

/// <summary>
/// 小地图玩家标记的脉冲环：尺寸在 baseSize 附近来回呼吸。
/// 纯表现，不碰任何判定。
/// </summary>
public class HudPulse : MonoBehaviour
{
    public RectTransform target;
    public float baseSize = 22f;
    public float amplitude = 5f;
    public float speed = 2.6f;

    void Update()
    {
        if (target == null) return;
        float s = baseSize + amplitude * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * speed));
        target.sizeDelta = new Vector2(s, s);
    }
}
