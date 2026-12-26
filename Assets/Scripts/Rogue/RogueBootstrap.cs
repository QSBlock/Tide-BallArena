using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// 肉鸽层的运行时装配（经验池 → 强化状态 → 成长 → HUD）。
///
/// 正规路径是 DemoSB 重建场景时把组件挂好；但老场景（没重建过）也要能玩，
/// 所以这里在每次场景加载后检查一遍：缺什么补什么。
///
/// **必须挂在 sceneLoaded 上，不能用 RuntimeInitializeOnLoadMethod 单独兜底。**
/// PvP 每局开始时 MatchFlow 会 LoadScene 重载场景把血量/经验/冷却复位，
/// 重载后 RuntimeInitializeOnLoadMethod(AfterSceneLoad) 不会再跑 ——
/// 补好的 XpPool / PlayerProgression / RogueHUD 全被销毁，肉鸽层就整片消失。
/// 这是「肉鸽系统做完就没了」的真正原因。
/// </summary>
public static class RogueBootstrap
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
        Ensure();
    }

    static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => Ensure();

    /// <summary>
    /// 检查并补齐肉鸽层。可以在任何时候重复调用（幂等）。
    /// 顺序很重要：先给每个球补 XpPool（UpgradeState.Awake 要读它的 pickupRadius 当基准），
    /// 再补 UpgradeState → PlayerProgression → RogueHUD。
    /// </summary>
    public static void Ensure()
    {
        // 每次场景加载都确认一次 EventSystem 还在。
        // PvP 每局 LoadScene 会把建在场景根上的 EventSystem 一起销毁，
        // 之后主菜单/暂停菜单的按钮就全点不动了（界面在、无输入模块）。
        UiKit.EnsureEventSystem();

        // 门禁用 Health 而不是 PlayerController：
        // PvP 场景里 PlayerController 被禁用了照样存在，但更早的流程里可能还没生成。
        // 只要有球就是这个场景该管。
        var healths = Object.FindObjectsByType<Health>(FindObjectsSortMode.None);
        if (healths == null || healths.Length == 0) return;

        // 1) 所有球都有经验池
        Health playerHealth = null;
        for (int i = 0; i < healths.Length; i++)
        {
            var h = healths[i];
            if (h == null) continue;

            var p = h.GetComponent<XpPool>();
            if (p == null) p = h.gameObject.AddComponent<XpPool>();

            if (h.isPlayer)
            {
                playerHealth = h;
            }
            else if (p != null && Mathf.Approximately(p.pickupRadius, 1.0f))
            {
                p.pickupRadius = 0.85f;      // AI 吸得窄一点，经验点主要留给玩家
            }
        }

        // 2) 经验点刷新器（PvP 下由 NetMatch 关掉，经验点走服务器广播，这里只保证单机可用）
        if (Object.FindAnyObjectByType<XpOrbSpawner>() == null)
            new GameObject("XpOrbSpawner").AddComponent<XpOrbSpawner>();

        // 3) 玩家侧的强化状态 / 成长
        GameObject playerGo = playerHealth != null ? playerHealth.gameObject : healths[0].gameObject;

        var upgrades = playerGo.GetComponent<UpgradeState>();
        if (upgrades == null) upgrades = playerGo.AddComponent<UpgradeState>();

        var progression = playerGo.GetComponent<PlayerProgression>();
        if (progression == null) progression = playerGo.AddComponent<PlayerProgression>();

        // 4) HUD —— 必须挂在一个带 **RectTransform** 且「全屏」的对象上。
        //
        //    坑就在这儿：`new GameObject("RogueHUD").AddComponent<RogueHUD>()` 建出来的是
        //    普通 Transform，没有 RectTransform。于是：
        //      · GetComponent<RectTransform>() == null → 拉伸代码直接 return
        //      · 经验条用 anchorMin/Max=(0.5,1) 锚到「父级顶部中央」，父级不是 RectTransform
        //        就没有 rect 可锚 → 位置按世界坐标算，结果跑到屏幕下方偏右
        //    Unity 不允许给已有 Transform 的对象补 RectTransform，只能重建对象。
        var hudGo = GameObject.Find("RogueHUD");
        if (hudGo != null && hudGo.GetComponent<RectTransform>() == null)
        {
            Debug.Log("[Rogue] RogueHUD 之前建在普通 Transform 上（经验条位置会错），重建");
            Object.Destroy(hudGo);
            hudGo = null;
        }
        if (hudGo == null) hudGo = new GameObject("RogueHUD", typeof(RectTransform));

        var hud = hudGo.GetComponent<RogueHUD>();
        if (hud == null) hud = hudGo.AddComponent<RogueHUD>();

        hud.transform.SetParent(HudCanvas(), false);
        StretchFull(hud.GetComponent<RectTransform>());

        hud.Bind(progression);

        progression.pool = playerGo.GetComponent<XpPool>();
        progression.upgrades = upgrades;
        progression.hud = hud;

        // 5) 记一笔，方便排查"为什么看不到经验条"
        Debug.Log($"[Rogue] 肉鸽层就绪：玩家={playerGo.name} 经验池={(progression.pool != null)} " +
                  $"HUD={(hud != null)} Canvas={hud.transform.parent?.name}");
    }

    /// <summary>把 RectTransform 拉满父级（父级是全屏 Canvas，才谈得上「屏幕上方中间」）</summary>
    static void StretchFull(RectTransform rt)
    {
        if (rt == null) return;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        rt.localScale = Vector3.one;
    }

    static Canvas rogueCanvas;

    /// <summary>
    /// 肉鸽 HUD 专用的 Canvas：**自己造一个**，不复用场景里的 HUD 画布。
    /// 理由是复用不可控 —— 场景里的 HUD Canvas 可能是 Screen Space - Camera、
    /// 或者只是个局部面板，父级尺寸不是全屏的话「锚到顶部中央」就会算到别处去。
    /// 自建一个 ScreenSpaceOverlay + sortingOrder 40 的画布，位置永远可预期。
    /// </summary>
    public static Transform HudCanvas()
    {
        if (rogueCanvas != null) return rogueCanvas.transform;

        // 注意 typeof(RectTransform)：Canvas 是 UI 根，必须自带 RectTransform 才能被
        // Canvas 组件驱动成「屏幕尺寸」。漏了它的话 GameObject 只有普通 Transform，
        // 子对象的 anchorMin/Max=(0.5,1) 就无处可锚，全部退化成「屏幕中心的 100×100」——
        // 表现就是经验条跑到屏幕正中央。（UiKit.CreateCanvas 里是显式写了这个类型的。）
        var go = new GameObject("RogueCanvas",
            typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));

        rogueCanvas = go.GetComponent<Canvas>();
        rogueCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        rogueCanvas.sortingOrder = 40;

        var scaler = go.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        return go.transform;
    }
}
