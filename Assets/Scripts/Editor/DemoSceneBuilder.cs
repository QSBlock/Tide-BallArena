using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using UnityEditor;

/// <summary>
/// 一键搭建球体对战 Demo 场景。
/// 菜单：Tools → 生成球体对战 Demo
/// 敌人颜色表示血量（满血红 → 空血白），无头顶血条。
/// </summary>
public static class DemoSceneBuilder
{
    const string LastSeedKey = "BallDemo.LastSeed";
    const string StyleKey = "BallDemo.ArtStyle";

    /// <summary>当前美术风格（存在 EditorPrefs，跨会话保留）</summary>
    static ArenaArt.ArenaStyle CurrentStyle
    {
        get
        {
            string v = EditorPrefs.GetString(StyleKey, "Toon");
            return v == "Neon" ? ArenaArt.ArenaStyle.Neon : ArenaArt.ArenaStyle.Toon;
        }
        set { EditorPrefs.SetString(StyleKey, value == ArenaArt.ArenaStyle.Neon ? "Neon" : "Toon"); }
    }

    [MenuItem("Tools/生成球体对战 Demo")]
    public static void Build()
    {
        BuildInternal(NewSeed());
    }

    /// <summary>用上次的 seed 重建（调参时用，保证地图不变）</summary>
    [MenuItem("Tools/生成球体对战 Demo（复用上次 seed）")]
    public static void BuildWithLastSeed()
    {
        BuildInternal(EditorPrefs.GetInt(LastSeedKey, 20261205));
    }

    /// <summary>卡通 ⇄ 霓虹：切换后立刻用同一个 seed 重建，地图不变、只换皮</summary>
    [MenuItem("Tools/切换美术风格（卡通 ⇄ 霓虹）")]
    public static void ToggleStyle()
    {
        CurrentStyle = CurrentStyle == ArenaArt.ArenaStyle.Toon ? ArenaArt.ArenaStyle.Neon : ArenaArt.ArenaStyle.Toon;
        Debug.Log("[Demo] 美术风格切到「" + (CurrentStyle == ArenaArt.ArenaStyle.Toon ? "卡通" : "霓虹") + "」，用上次 seed 重建场景…");
        BuildInternal(EditorPrefs.GetInt(LastSeedKey, 20261205));
    }

    static int NewSeed()
    {
        int s = (int)(System.DateTime.Now.Ticks & 0x7FFFFFFF);
        return s == 0 ? 20261205 : s;
    }

    public static void BuildInternal(int seed)
    {
        EditorPrefs.SetInt(LastSeedKey, seed);

        // 美术风格先落地：后面所有材质/天空/后处理都按它来
        ArenaArt.Style = CurrentStyle;
        VfxLibrary.ResetCache();
        Debug.Log("[Demo] 美术风格 = " + (ArenaArt.Style == ArenaArt.ArenaStyle.Toon ? "卡通（明亮玩具城）" : "霓虹（霓虹遗迹）"));
        // 清理旧 Demo 对象，重复点菜单不会叠加
        var all = Object.FindObjectsOfType<GameObject>();
        foreach (var go in all)
        {
            if (go == null) continue;
            if (go.name == "Ground" || go.name == "Player" || go.name.StartsWith("Enemy_") ||
                go.name.EndsWith("_HealthBar") || go.name == "HUD" ||
                go.name == "Map_Root" || go.name == "MapCollapse" || go.name == "GameManager" ||
                go.name == "Presentation" || go.name == "PostFX_Volume" || go.name == "FxRunner" ||
                go.name == "MusicDirector" || go.name == "Ambient_Dust" || go.name == "XpOrbSpawner" ||
                go.name.StartsWith("Arena_"))
                Object.DestroyImmediate(go);
        }

        // ---- 美术底座：天空盒 + 雾 + 环境光 + 主光/轮廓光（编辑器里立刻能看到效果）----
        var skyMat = EnsureSkyMaterial();
        ArenaArt.ApplyEnvironment(skyMat);
        ArenaArt.SetupLighting();

        // 地图：网格化分区（大平台 / 跑酷 / 迷宫 / 垂直差），96×96 m，12×12 个区块
        Debug.Log("[Demo] 本次地图 seed = " + seed + "（Tools/生成球体对战 Demo（复用上次 seed）可重建同一张图）");
        var chunks = MapGenerator.Build(seed, null);

        // 大逃杀：分批崩塌 + 虚空判定
        var collapseGo = new GameObject("MapCollapse");
        var collapse = collapseGo.AddComponent<MapCollapse>();
        collapse.startDelay = 30f;
        collapse.autoWaveCount = 12;      // 12 批 × 20 块 ≈ 256
        collapse.autoChunksPerWave = 20;
        collapse.autoInterval = 7f;
        collapse.autoWarnTime = 3f;
        collapse.killY = -8f;
        collapse.RebuildDefaultWaves();
        collapse.SetChunks(chunks);

        // 裂纹遮罩（BallFeedback 用；找不到就退化成没有裂纹）
        Texture2D crackTex = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Textures/BallCracks.png");
        if (crackTex == null)
            Debug.LogWarning("没找到 Assets/Textures/BallCracks.png，球的血量裂纹会被跳过。");

        // 出生点：全图随机（地面、不临空、周围 5×5 净空），彼此至少 28 m
        var spawnRng = new System.Random(seed ^ 0x2F6B5C1D);
        var usedSpawns = new List<Vector3>();

        GameObject player = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        player.name = "Player";
        MapGenerator.TryRandomSpawn(spawnRng, usedSpawns, 0f, out Vector3 playerSpawn);
        player.transform.position = playerSpawn;
        usedSpawns.Add(playerSpawn);
        PlayerController pc = player.AddComponent<PlayerController>();
        // 显式写入关键数值，避免场景里残留旧的序列化值盖掉脚本默认值
        pc.jumpForce = 6f;
        pc.hoverDuration = 0.5f;
        pc.slamMaxDamage = 35f;
        pc.slamMaxFallHeight = 4.5f;
        pc.damageExponent = 2f;
        pc.slamRecovery = 0.5f;
        pc.dashCooldown = 1f;
        pc.slamRadius = 4f;
        pc.slamExpandSpeed = 22f;
        pc.slamEdgeDamage = 0.3f;
        pc.slamFalloffExponent = 1f;
        pc.slamHeightTolerance = 1f;     // 跳起来能躲；2m 高台完全免疫（取舍见交接文档第 6 节）
        Health playerHealth = player.AddComponent<Health>();
        playerHealth.maxHealth = 60f;
        playerHealth.isPlayer = true;
        AttachBallFeedback(player, crackTex, new Color(0.93f, 0.94f, 0.98f)); // 玩家：近白皮肤

        // 敌人（4 个，带追击 AI，散在大平台区的不同区块上）
        var enemyPos = new Vector3[4];
        for (int i = 0; i < enemyPos.Length; i++)
        {
            MapGenerator.TryRandomSpawn(spawnRng, usedSpawns, 28f, out Vector3 ep);
            enemyPos[i] = ep;
            usedSpawns.Add(ep);
        }
        // 每个球自己的皮肤色（颜色不再表示血量，血量只由裂纹表现）
        Color[] skins =
        {
            new Color(0.32f, 0.64f, 1.00f),   // 蓝
            new Color(0.38f, 0.90f, 0.52f),   // 绿
            new Color(1.00f, 0.62f, 0.20f),   // 橙
            new Color(0.74f, 0.42f, 1.00f),   // 紫
        };
        for (int i = 0; i < enemyPos.Length; i++)
        {
            GameObject enemy = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            enemy.name = "Enemy_" + (i + 1);
            enemy.transform.position = enemyPos[i];

            Rigidbody rb = enemy.AddComponent<Rigidbody>();
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.linearDamping = 0f; // 水平阻尼交给 EnemyAI 的 moveDrag 管

            Health enemyHealth = enemy.AddComponent<Health>(); // Awake 时自动变红
            enemyHealth.maxHealth = 60f;

            EnemyAI ai = enemy.AddComponent<EnemyAI>();
            ai.moveForce = 14f;
            ai.maxSpeed = 7f;
            ai.attackRange = 4f;
            ai.riseTime = 0.35f;
            ai.shockwaveRadius = 5f;
            ai.kiteMin = 3.5f;
            ai.stunTime = 0.35f;
            ai.shockwaveHeightTolerance = 1f;
            ai.autoUnstick = true;            // 卡住自动起跳翻越 + 沿墙侧滑
            ai.jumpOverWalls = true;
            ai.stuckWindow = 0.55f;
            ai.stuckMinMove = 0.9f;
            ai.unstickCooldown = 0.9f;
            ai.debugNav = true;               // 写 Logs/ai_nav.txt

            AttachBallFeedback(enemy, crackTex, skins[i]);

            // AI 的经验吸取范围略窄：经验点主要留给玩家，AI 只是路过时顺走
            var enemyPool = enemy.GetComponent<XpPool>();
            if (enemyPool != null) enemyPool.pickupRadius = 0.85f;
        }

        // 玩家屏幕血条
        PlayerHUD phud = CreatePlayerHUD(playerHealth);

        // 相机跟随
        Camera cam = Camera.main;
        if (cam == null)
        {
            var camGO = new GameObject("Main Camera");
            cam = camGO.AddComponent<Camera>();
            camGO.tag = "MainCamera";
        }
        CameraFollow cf = cam.gameObject.GetComponent<CameraFollow>();
        if (cf == null) cf = cam.gameObject.AddComponent<CameraFollow>();
        cf.target = player.transform;
        cf.offset = new Vector3(0f, 12f, -10f);
        cf.spectateExclude = player.transform;

        // 相机：拉远裁剪面（天空盒 + 星点不能被裁掉），开 HDR 给 Bloom 用
        cam.farClipPlane = 320f;
        cam.nearClipPlane = 0.3f;
        cam.allowHDR = true;
        cam.clearFlags = CameraClearFlags.Skybox;
        if (cam.GetComponent<AudioListener>() == null) cam.gameObject.AddComponent<AudioListener>();

        if (phud != null)
        {
            phud.cameraFollow = cf;
            phud.player = pc;
            phud.collapse = collapse;
            phud.DashCooldownSeconds = pc.dashCooldown;
        }

        CreateMinimap(phud.transform, player.transform, collapse);

        // ---------- 表现层：后处理 Volume（存成资源，重载场景不丢）+ 音乐/氛围启动器 ----------
        var volumeProfile = EnsureVolumeProfile();
        ArenaArt.SetupPostFx(cam, volumeProfile);

        var presentationGo = new GameObject("Presentation");
        var presentation = presentationGo.AddComponent<PresentationSetup>();
        presentation.skyMaterial = skyMat;
        presentation.volumeProfile = volumeProfile;
        presentation.style = ArenaArt.Style;

        // 受伤 / 残血屏幕暗角（自己建 UI，不改 HUD 结构）
        if (phud != null)
        {
            var vignette = phud.gameObject.AddComponent<DamageVignette>();
            vignette.playerHealth = playerHealth;
            phud.gameObject.AddComponent<HudStyle>();
        }

        // 对局管理：存活计数 + 名次 + 结算（UI 若没挂会在运行时自己建）
        var gmGo = new GameObject("GameManager");
        var gm = gmGo.AddComponent<GameManager>();
        gm.playerHealth = playerHealth;
        gm.pollInterval = 0.15f;
        gm.debugLog = true;                    // 写 Logs/match_log.txt

        // ---------- 肉鸽：升级 / 三选一 / 经验点 ----------
        // UpgradeState 必须在 PlayerController 所有显式赋值之后加：它在 Awake 里做基准快照
        var upgradeState = player.AddComponent<UpgradeState>();
        upgradeState.ballScaleAffectsBody = true;

        var progression = player.AddComponent<PlayerProgression>();
        progression.pool = player.GetComponent<XpPool>();
        progression.upgrades = upgradeState;
        progression.cardsPerLevel = 3;
        progression.pauseWhileChoosing = false;   // 选卡不再冻结游戏：可以边移动边选
        progression.debugLog = true;

        var spawnerGo = new GameObject("XpOrbSpawner");
        var spawner = spawnerGo.AddComponent<XpOrbSpawner>();
        spawner.interval = 0.4f;        // 3 个 / 0.4 s = 7.5 个/秒（上一版 1.5 个/秒的 5 倍）
        spawner.countPerSpawn = 3;
        spawner.maxOrbs = 260;
        spawner.initialBurst = 80;
        spawner.bigChance = 0.12f;
        spawner.orbLifetime = 32f;

        if (phud != null)
        {
            var rogueHud = phud.gameObject.AddComponent<RogueHUD>();
            rogueHud.progression = progression;
            progression.hud = rogueHud;
        }

        Selection.activeGameObject = player;
        Debug.Log("Demo 搭建完成：128×128 m 网格地图（16×16 = 256 区块；B 大平台 / P 跑酷 / M 迷宫 / V 垂直差，每次按 seed 随机分区），30 秒后开始分批崩塌（每批等 7 秒 + 预警 3 秒，每批 20 块，外圈先崩），掉出地图判死。WASD 移动，Space 起跳/空中下砸，Shift 地面冲刺。阵亡后 C 观战 / Tab 换视角 / R 重开。");
    }

    // ------------------------------------------------------------------ 美术资源
    /// <summary>天空盒材质落成资源：只在内存里 new 的话，场景重载后引用会变 null</summary>
    static Material EnsureSkyMaterial()
    {
        const string path = "Assets/Settings/ArenaSky.mat";
        try
        {
            var fresh = ArenaArt.CreateSkyMaterial();
            if (fresh == null) return null;

            // 每次重建都覆盖：两套风格用的 shader/参数都不一样，CopyPropertiesFromMaterial
            // 清不掉上一套的残留属性，直接删了重建最干净
            if (AssetDatabase.LoadAssetAtPath<Material>(path) != null) AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(fresh, path);
            AssetDatabase.SaveAssets();
            return fresh;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Demo] 天空盒材质落盘失败，改用运行时自建：" + e.Message);
            return null;
        }
    }

    /// <summary>
    /// 后处理 Profile 落成资源：Volume 必须引用资源，否则重载后 profile 丢失。
    /// 每次重建都删掉重写 —— 两套风格的 override 组成不同（卡通没有颗粒/色差），
    /// 沿用旧资产会把霓虹的 FilmGrain 留在卡通里。
    /// 注意：只 CreateAsset 再 Add 是不够的——VolumeComponent 需要显式 AddObjectToAsset，
    /// 否则磁盘上只剩一个空 profile（实测踩过：override 数变成 0，等于没有后处理）。
    /// </summary>
    static VolumeProfile EnsureVolumeProfile()
    {
        const string path = "Assets/Settings/ArenaVolumeProfile.asset";
        try
        {
            if (AssetDatabase.LoadAssetAtPath<VolumeProfile>(path) != null) AssetDatabase.DeleteAsset(path);

            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, path);
            ArenaArt.FillVolumeProfile(profile);

            foreach (var comp in profile.components)
                if (comp != null && !AssetDatabase.Contains(comp))
                    AssetDatabase.AddObjectToAsset(comp, profile);

            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return profile;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Demo] 后处理 Profile 落盘失败，改用运行时自建：" + e.Message);
            return null;
        }
    }

    static void CreateMinimap(Transform hudRoot, Transform player, MapCollapse collapse)
    {
        const string planPath = "Assets/Textures/MapPlan.png";
        var plan = MapGenerator.LastPlanTexture;
        if (plan != null)
        {
            string full = System.IO.Path.Combine(Application.dataPath, "Textures/MapPlan.png");
            System.IO.File.WriteAllBytes(full, plan.EncodeToPNG());
            AssetDatabase.ImportAsset(planPath, ImportAssetOptions.ForceUpdate);

            var imp = AssetImporter.GetAtPath(planPath) as TextureImporter;
            if (imp != null)
            {
                imp.filterMode = FilterMode.Point;
                imp.textureCompression = TextureImporterCompression.Uncompressed;
                imp.maxTextureSize = 512;
                imp.SaveAndReimport();
            }
        }
        Texture2D planTex = AssetDatabase.LoadAssetAtPath<Texture2D>(planPath);

        var root = new GameObject("Minimap", typeof(RectTransform));
        root.transform.SetParent(hudRoot, false);
        var rt = root.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(1f, 1f);
        rt.anchorMax = new Vector2(1f, 1f);
        rt.pivot = new Vector2(1f, 1f);
        rt.anchoredPosition = new Vector2(-24f, -72f);
        rt.sizeDelta = new Vector2(190f, 190f);

        CreateImage("MiniBorder", rt, new Color(0.02f, 0.02f, 0.03f, 0.92f), 3f);

        var baseGO = new GameObject("MiniBase", typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
        baseGO.transform.SetParent(rt, false);
        var baseImg = baseGO.GetComponent<RawImage>();
        baseImg.texture = planTex;
        baseImg.raycastTarget = false;
        Stretch(baseImg.rectTransform);

        var ovGO = new GameObject("MiniOverlay", typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
        ovGO.transform.SetParent(rt, false);
        var ov = ovGO.GetComponent<RawImage>();
        ov.raycastTarget = false;
        Stretch(ov.rectTransform);

        var dotGO = new GameObject("PlayerDot", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        dotGO.transform.SetParent(rt, false);
        var dot = dotGO.GetComponent<Image>();
        dot.color = new Color(1f, 0.95f, 0.45f, 1f);
        dot.raycastTarget = false;
        var dotRt = dot.rectTransform;
        dotRt.anchorMin = new Vector2(0.5f, 0.5f);
        dotRt.anchorMax = new Vector2(0.5f, 0.5f);
        dotRt.pivot = new Vector2(0.5f, 0.5f);
        dotRt.sizeDelta = new Vector2(7f, 7f);

        var mm = root.AddComponent<Minimap>();
        mm.area = rt;
        mm.overlay = ov;
        mm.playerDot = dot;
        mm.player = player;
        mm.collapse = collapse;
        mm.mapSize = MapGenerator.MapSize;
    }

    /// <summary>取某个分区第 index 个区块的中心当出生点（抬高 1.5 m 让它落到地面）</summary>


    /// <summary>球体通用视觉：皮肤色 + 受击描边 + 血量裂纹 + 阵亡碎裂</summary>
    static void AttachBallFeedback(GameObject ball, Texture2D crackTex, Color skin)
    {
        // 表面材质：球面贴图 + 皮肤色 + 轻微自发光（Health 之后会把 _BaseColor 写成 skinColor）
        var mr = ball.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            var ballMat = ArenaArt.MakeBallMaterial(skin);
            if (ballMat != null) mr.sharedMaterial = ballMat;
        }

        var health = ball.GetComponent<Health>();
        if (health != null)
        {
            health.tintByHealth = false;   // 不再用颜色表示血量
            health.useSkinColor = true;
            health.skinColor = skin;
        }

        var fb = ball.AddComponent<BallFeedback>();
        fb.crackTexture = crackTex;

        var shatter = ball.AddComponent<BallShatter>();
        shatter.fragmentCount = 16;

        // 拖尾 + 地面光晕（球的"存在感"，纯表现）
        var look = ball.AddComponent<BallLook>();
        look.tint = skin;
        look.autoTintFromHealth = true;
        look.haloSize = 3.2f;
        look.trailTime = 0.32f;

        // 碰撞攻击挂到所有球上：玩家撞敌人和敌人撞玩家都成立
        var contact = ball.AddComponent<ContactAttack>();
        contact.minSpeed = 0.8f;          // 门槛要低，否则轻碰完全没反应
        contact.minContactDamage = 2f;
        contact.maxContactDamage = 10f;
        contact.fullSpeed = 12f;
        contact.minKnockbackDistance = 0.8f;
        contact.maxKnockbackDistance = 2f;
        contact.staggerTime = 0.22f;
        contact.cooldown = 0.8f;

        // 肉鸽：每个球都有经验池 —— AI 吃的经验在被击杀时 40% 转给击杀者
        if (ball.GetComponent<XpPool>() == null)
        {
            var pool = ball.AddComponent<XpPool>();
            pool.pickupRadius = 1.0f;
            pool.killTransferRatio = 0.4f;
        }
    }

    static PlayerHUD CreatePlayerHUD(Health playerHealth)
    {
        var hudGO = new GameObject("HUD", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = hudGO.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;

        var scaler = hudGO.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        // ---- 血条根（左上角）----
        var barRoot = new GameObject("HealthBar", typeof(RectTransform));
        barRoot.transform.SetParent(hudGO.transform, false);
        var barRt = barRoot.GetComponent<RectTransform>();
        barRt.anchorMin = new Vector2(0f, 1f);
        barRt.anchorMax = new Vector2(0f, 1f);
        barRt.pivot = new Vector2(0f, 1f);
        barRt.anchoredPosition = new Vector2(28f, -28f);
        barRt.sizeDelta = new Vector2(360f, 26f);

        // 外框：比底槽外扩 3px 的深色块（Image 不需要 sprite 也能画实心矩形）
        CreateImage("BarBorder", barRt, new Color(0.02f, 0.02f, 0.03f, 0.92f), 3f);
        var track = CreateImage("BarTrack", barRt, new Color(0.16f, 0.16f, 0.19f, 0.95f), 0f);

        // 残影条：掉血时慢一拍收回去，表现「刚掉了多少」
        var ghost = CreateImage("BarGhost", track.transform, new Color(0.95f, 0.55f, 0.30f, 0.8f), 0f);
        RectTransform ghostRt = MakeBarFill(ghost);

        // 主血条：宽度 = 血量比例
        var fill = CreateImage("BarFill", track.transform, new Color(0.92f, 0.28f, 0.26f, 1f), 0f);
        RectTransform fillRt = MakeBarFill(fill);

        // HUD 贴图：运行时生成的圆角面板 + 渐变条（UiArt，零导入风险）
        track.sprite = UiArt.Panel(64, 8);
        track.type = Image.Type.Sliced;
        ghost.sprite = UiArt.BarFill();
        fill.sprite = UiArt.BarFill();

        // 血量数字：贴在血条右侧外面，不压在条上
        var txtGO = new GameObject("HealthText", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        txtGO.transform.SetParent(barRt, false);
        var txt = txtGO.GetComponent<Text>();
        txt.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        txt.fontSize = 20;
        txt.color = new Color(0.95f, 0.95f, 0.95f, 1f);
        txt.alignment = TextAnchor.MiddleLeft;
        var txtRt = txt.rectTransform;
        txtRt.anchorMin = new Vector2(1f, 0f);
        txtRt.anchorMax = new Vector2(1f, 1f);
        txtRt.pivot = new Vector2(0f, 0.5f);
        txtRt.offsetMin = new Vector2(10f, 0f);
        txtRt.offsetMax = new Vector2(150f, 0f);

        var phud = hudGO.AddComponent<PlayerHUD>();
        phud.playerHealth = playerHealth;
        phud.fillRect = fillRt;
        phud.ghostRect = ghostRt;
        phud.healthText = txt;

        // ---- 冲刺冷却条（血条下方）----
        var dashRoot = new GameObject("DashBar", typeof(RectTransform));
        dashRoot.transform.SetParent(hudGO.transform, false);
        var dashRt = dashRoot.GetComponent<RectTransform>();
        dashRt.anchorMin = new Vector2(0f, 1f);
        dashRt.anchorMax = new Vector2(0f, 1f);
        dashRt.pivot = new Vector2(0f, 1f);
        dashRt.anchoredPosition = new Vector2(28f, -68f);
        dashRt.sizeDelta = new Vector2(240f, 14f);

        CreateImage("DashBorder", dashRt, new Color(0.02f, 0.02f, 0.03f, 0.9f), 3f);
        var dashTrack = CreateImage("DashTrack", dashRt, new Color(0.13f, 0.14f, 0.17f, 0.95f), 0f);
        var dashFill = CreateImage("DashFill", dashTrack.transform, new Color(0.35f, 0.85f, 0.58f, 1f), 0f);
        RectTransform dashFillRt = MakeBarFill(dashFill);

        dashTrack.sprite = UiArt.Panel(64, 6);
        dashTrack.type = Image.Type.Sliced;
        dashFill.sprite = UiArt.BarFill();

        var dashTxtGO = new GameObject("DashText", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        dashTxtGO.transform.SetParent(hudGO.transform, false);
        var dashTxt = dashTxtGO.GetComponent<Text>();
        dashTxt.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        dashTxt.fontSize = 18;
        dashTxt.color = new Color(0.8f, 0.85f, 0.9f);
        dashTxt.alignment = TextAnchor.MiddleLeft;
        var dashTxtRt = dashTxt.rectTransform;
        dashTxtRt.anchorMin = new Vector2(0f, 1f);
        dashTxtRt.anchorMax = new Vector2(0f, 1f);
        dashTxtRt.pivot = new Vector2(0f, 1f);
        dashTxtRt.anchoredPosition = new Vector2(278f, -63f);
        dashTxtRt.sizeDelta = new Vector2(160f, 24f);

        phud.dashFillRect = dashFillRt;
        phud.dashText = dashTxt;

        // ---- 右上：崩塌倒计时 ----
        var colTxtGO = new GameObject("CollapseText", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        colTxtGO.transform.SetParent(hudGO.transform, false);
        var colTxt = colTxtGO.GetComponent<Text>();
        colTxt.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        colTxt.fontSize = 24;
        colTxt.color = new Color(0.85f, 0.88f, 0.95f);
        colTxt.alignment = TextAnchor.MiddleRight;
        var colRt = colTxt.rectTransform;
        colRt.anchorMin = new Vector2(1f, 1f);
        colRt.anchorMax = new Vector2(1f, 1f);
        colRt.pivot = new Vector2(1f, 1f);
        colRt.anchoredPosition = new Vector2(-24f, -24f);
        colRt.sizeDelta = new Vector2(360f, 34f);
        phud.collapseText = colTxt;

        // 阵亡提示（默认隐藏）
        var deathGO = new GameObject("DeathText", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        deathGO.transform.SetParent(hudGO.transform, false);
        var death = deathGO.GetComponent<Text>();
        death.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        death.fontSize = 64;
        death.color = new Color(1f, 0.25f, 0.25f, 1f);
        death.alignment = TextAnchor.MiddleCenter;
        Stretch(death.rectTransform);
        phud.deathText = death;

        // 观战提示（阵亡后才出现，底部居中）
        var specGO = new GameObject("SpectateText", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        specGO.transform.SetParent(hudGO.transform, false);
        var spec = specGO.GetComponent<Text>();
        spec.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        spec.fontSize = 26;
        spec.color = new Color(0.85f, 0.9f, 1f, 1f);
        spec.alignment = TextAnchor.MiddleCenter;
        var specRt = spec.rectTransform;
        specRt.anchorMin = new Vector2(0f, 0f);
        specRt.anchorMax = new Vector2(1f, 0f);
        specRt.pivot = new Vector2(0.5f, 0f);
        specRt.offsetMin = new Vector2(0f, 40f);
        specRt.offsetMax = new Vector2(0f, 80f);
        specGO.SetActive(false);
        phud.spectateText = spec;

        return phud;
    }

    /// <summary>满铺父物体的实心 Image；expand 为正表示向外扩这么多像素</summary>
    static Image CreateImage(string name, Transform parent, Color color, float expand)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(parent, false);
        var img = go.GetComponent<Image>();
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

    /// <summary>把 Image 改成「左端起、宽度由 anchorMax.x 决定」的进度条填充</summary>
    static RectTransform MakeBarFill(Image img)
    {
        var rt = img.rectTransform;
        rt.anchorMin = new Vector2(0f, 0f);
        rt.anchorMax = new Vector2(1f, 1f);
        rt.pivot = new Vector2(0f, 0.5f);
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        return rt;
    }

    static void Stretch(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }
}
