using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 对局中的 ESC 暂停菜单：继续 / 返回主菜单 / 退出游戏。
/// 只在「对局进行中且主菜单不可见」时响应 ESC，避免和菜单页的 ESC 返回打架。
/// </summary>
public sealed class PauseMenu : MonoBehaviour
{
    MainMenu menu;
    Canvas canvas;
    GameObject panel;
    bool paused;

    public void Init(MainMenu mainMenu)
    {
        menu = mainMenu;

        canvas = UiKit.CreateCanvas("PauseCanvas", UiKit.UiLayer + 20);
        canvas.transform.SetParent(transform, false);
        var root = canvas.GetComponent<RectTransform>();

        var dim = UiKit.Flat(root, "Dim", new Color(0f, 0f, 0f, 0.72f), raycast: true);
        dim.rectTransform.anchorMin = Vector2.zero;
        dim.rectTransform.anchorMax = Vector2.one;
        dim.rectTransform.offsetMin = Vector2.zero;
        dim.rectTransform.offsetMax = Vector2.zero;

        var box = UiKit.Panel(dim.transform, "Box", HudTheme.PanelSolid);
        box.rectTransform.sizeDelta = new Vector2(560f, 460f);
        HudTheme.AddFrame(box.transform, "BoxFrame", 0f, HudTheme.Frame, 14, 2);

        var title = UiKit.Label(box.transform, "暂停", 46);
        title.rectTransform.anchoredPosition = new Vector2(0f, 160f);

        // 标题下的分隔线，和主菜单首页同一套
        var rule = UiKit.Flat(box.transform, "Rule", HudTheme.WithAlpha(HudTheme.Accent, 0.7f), raycast: false);
        rule.sprite = UiArt.BarFill();
        var rrt = rule.rectTransform;
        rrt.anchorMin = new Vector2(0.5f, 0.5f);
        rrt.anchorMax = new Vector2(0.5f, 0.5f);
        rrt.pivot = new Vector2(0.5f, 0.5f);
        rrt.anchoredPosition = new Vector2(0f, 118f);
        rrt.sizeDelta = new Vector2(240f, 3f);

        var resume = UiKit.Button(box.transform, "继续游戏", new Vector2(360f, 68f), Toggle);
        resume.GetComponent<RectTransform>().anchoredPosition = new Vector2(0f, 50f);

        // 「退出对局」= 回标题页，不是关客户端。
        // 客户端会发 LEAVE 让服务器把自己的球拿走；真正关程序在标题页的「退出游戏」。
        var leave = UiKit.Button(box.transform, "退出对局", new Vector2(360f, 68f),
                                 ExitMatch, 26, new Color(0.30f, 0.13f, 0.16f, 1f));
        leave.GetComponent<RectTransform>().anchoredPosition = new Vector2(0f, -40f);

        var hint = UiKit.Label(box.transform, "ESC 继续  ·  Q 退出对局（回到标题页）", 18,
                               HudTheme.TextMuted);
        hint.rectTransform.anchoredPosition = new Vector2(0f, -120f);

        panel = dim.gameObject;
        panel.SetActive(false);
    }

    void Update()
    {
        if (MatchFlow.Instance == null || !MatchFlow.Instance.InMatch) return;

        // 主菜单盖在前面时不处理（那时 ESC 归主菜单管）
        if (menu != null && menu.Visible) return;

        if (Input.GetKeyDown(KeyCode.Escape)) Toggle();

        // 键盘兜底：菜单开着时按 Q 直接退出对局。
        // 鼠标点击万一出问题（EventSystem/输入模块那些坑），至少还有一条路能走。
        if (paused && Input.GetKeyDown(KeyCode.Q)) ExitMatch();
    }

    public void ClosePanel()
    {
        paused = false;
        if (panel != null) panel.SetActive(false);
    }

    void Toggle()
    {
        paused = !paused;
        if (panel != null) panel.SetActive(paused);
        Time.timeScale = paused ? 0f : 1f;
    }

    /// <summary>退出对局：回标题页，客户端继续运行（服务器会把球拿走）</summary>
    void ExitMatch()
    {
        ClosePanel();

        if (MatchFlow.Instance != null) MatchFlow.Instance.LeaveMatch();
        else if (menu != null) menu.Show(true);
    }
}
