using UnityEngine;

/// <summary>
/// 球的唯一生成入口（运行时）。
///
/// 为什么要有这个东西：以前球分两批出现 —— 场景里烘焙了 Player + Enemy_1..4（5 个），
/// 服务端球数更多时再由 NetMatch 用 CreatePrimitive 现补。两批的初始化路径不一样，
/// 补出来的那批没有 BallLook / BallFeedback / 材质，渲染成纯粉色空壳（默认 shader 被打包剥离）。
///
/// 现在：**场景只负责地形和 HUD，所有球都由这里按实际数量一次性生成**。
/// 参数与 DemoSceneBuilder 里烘焙球时保持一致，单机模式和 PvP 看到的东西才是同一套。
/// </summary>
public static class BallFactory
{
    static Texture2D _crack;
    static bool _crackTried;

    /// <summary>血量裂纹贴图（放在 Assets/Resources 下，运行时能直接取到）</summary>
    static Texture2D CrackTexture()
    {
        if (_crackTried) return _crack;
        _crackTried = true;
        _crack = Resources.Load<Texture2D>("BallCracks");
        if (_crack == null)
            Debug.LogWarning("[BallFactory] 没找到 Resources/BallCracks.png，球的血量裂纹会缺失");
        return _crack;
    }

    /// <summary>
    /// 造一个球。isPlayer 只影响 Health.isPlayer（不做本地判定，PvP 下血量全部来自服务器）。
    /// </summary>
    public static GameObject Create(string name, bool isPlayer, Color skin)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        go.name = name;
        go.transform.localScale = Vector3.one;

        // 材质要在 Health 之前设：Health.Awake 会抓 MeshRenderer.material 当自己的皮肤材质，
        // 晚设的话颜色写到的是内置默认材质上。
        var mr = go.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            var mat = ArenaArt.MakeBallMaterial(skin);
            if (mat != null) mr.sharedMaterial = mat;
        }

        var rb = go.AddComponent<Rigidbody>();
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.linearDamping = 0f;

        var health = go.AddComponent<Health>();
        health.maxHealth = 60f;
        health.isPlayer = isPlayer;
        health.tintByHealth = false;      // 颜色不再表示血量，血量只靠裂纹
        health.useSkinColor = true;
        health.skinColor = skin;

        var fb = go.AddComponent<BallFeedback>();
        fb.SetCrackTexture(CrackTexture());      // AddComponent 已触发 Awake→BuildShell，赋值要同时补绑 _CrackTex

        var shatter = go.AddComponent<BallShatter>();
        shatter.fragmentCount = 16;

        var look = go.AddComponent<BallLook>();
        look.tint = skin;
        look.autoTintFromHealth = true;
        look.haloSize = 3.2f;
        look.trailTime = 0.32f;
        look.trailWidth = 0.62f;

        // 滚动：物理驱动的球自己会滚；PvP 里球被快照拖着走，得靠这个补旋转
        var roll = go.AddComponent<BallRoll>();
        roll.radius = 0.5f;

        // 挤压形变（跳/冲/落地/受击的形变）。
        // **默认关闭**：单机模式下 localScale 由 PlayerController / UpgradeState 自己管，
        // 这个组件一开就会在 LateUpdate 里覆盖它们。PvP 下由 NetMatch.BuildViews 打开。
        var squash = go.AddComponent<BallSquash>();
        squash.baseDiameter = 1f;
        squash.enabled = false;

        var contact = go.AddComponent<ContactAttack>();
        contact.minSpeed = 0.8f;
        contact.minContactDamage = 2f;
        contact.maxContactDamage = 10f;
        contact.fullSpeed = 12f;
        contact.minKnockbackDistance = 0.8f;
        contact.maxKnockbackDistance = 2f;
        contact.staggerTime = 0.22f;
        contact.cooldown = 0.8f;

        // 肉鸽：每个球都有经验池（AI 被击杀时 40% 经验转给击杀者）
        var pool = go.AddComponent<XpPool>();
        pool.pickupRadius = 1.0f;
        pool.killTransferRatio = 0.4f;

        return go;
    }

    /// <summary>球的外观光色板。id 0 是自己（白），其余按 id 轮换。</summary>
    static readonly Color[] Palette =
    {
        new Color(0.62f, 0.42f, 1.00f),   // 紫
        new Color(1.00f, 0.58f, 0.28f),   // 橙
        new Color(0.35f, 0.85f, 0.95f),   // 青
        new Color(0.55f, 0.95f, 0.55f),   // 绿
        new Color(1.00f, 0.86f, 0.35f),   // 黄
        new Color(0.95f, 0.45f, 0.68f),   // 玫红
        new Color(0.45f, 0.62f, 1.00f),   // 蓝
        new Color(0.88f, 0.90f, 0.96f),   // 白灰
    };

    public static Color ColorFor(int id)
    {
        if (id <= 0) return RemoteAssets.Texture("TideStar") ? new Color(.28f,.22f,.92f) : new Color(.92f,.92f,.96f);      // 自己：白
        return Palette[(id - 1) % Palette.Length];
    }
}
