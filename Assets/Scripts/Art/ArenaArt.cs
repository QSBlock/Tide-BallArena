using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// 美术总监：全局配色、地形/球体材质、天空盒、雾、环境光、后处理。
///
/// 两套风格并存（2026-12-12 加卡通）：
///   Toon  明亮玩具城：两段明暗 + 粗描边 + 平涂色块 + 玩具天空盒（Shaders/Toon.shader、ToonSky.shader）
///   Neon  霓虹遗迹：PBR + 板缝自发光 + 深空天空盒 + Bloom（备份在 _backup_20261212_霓虹版）
/// 由 DemoSceneBuilder 按 EditorPrefs 里的选择写进场景；材质是**重建场景时烘进场景**的，
/// 所以换风格必须重建一次场景，不能只改这个字段。
///
/// 贴图位置：Assets/Resources/Art（_art_gen.py 霓虹 / _art_gen_toon.py 卡通，文件名前缀区分）
/// </summary>
public static class ArenaArt
{
    public enum ArenaStyle { Toon, Neon }

    /// <summary>当前风格。DemoSceneBuilder（编辑器）和 PresentationSetup（运行时）都会写它。</summary>
    public static ArenaStyle Style = ArenaStyle.Toon;
    public static bool IsToon { get { return Style == ArenaStyle.Toon; } }

    /// <summary>风格变更通知：已建好的表现层（天空盒 / 雾 / 后处理 / 特效贴图）订阅它重刷。</summary>
    public static System.Action<ArenaStyle> OnStyleChanged;

    /// <summary>
    /// 切换风格的**唯一入口**。
    ///
    /// 为什么不能直接写 Style 字段：风格是全局可变状态，而消费者分散在不同时刻 ——
    ///   Awake 期：天空盒材质、雾、环境光、后处理 profile、VfxLibrary 的贴图缓存、BallLook 的拖尾
    ///   建图期：地形材质（MakeZoneMaterial 按 IsToon 分派）
    /// 只改字段的话，**已经消费过的那批保持旧风格**，后消费的用新风格 —— 这正是 2026-12-13
    /// 「卡通天空 + 霓虹地形 + ToonGlow 拖尾」混搭的成因（资源包在 Awake 之后才把风格改成 Neon，
    /// 而建图又在那之后，于是天空/雾/后处理停在卡通、地形已经是霓虹）。
    ///
    /// 所以这里必须同时做两件事：清贴图缓存 + 广播，让所有消费者在同一次调用里对齐。
    /// </summary>
    public static void SetStyle(ArenaStyle s)
    {
        bool changed = Style != s;
        Style = s;
        VfxLibrary.ResetCache();
        if (changed && OnStyleChanged != null) OnStyleChanged(s);
    }

    /// <summary>后处理 profile 是不是「当前风格那套」：霓虹必须带 FilmGrain（卡通分支没有），
    /// 卡通反之。资产里存的是哪套取决于上次构建，不能假定。</summary>
    public static bool ProfileMatchesStyle(VolumeProfile profile)
    {
        if (profile == null || profile.components.Count == 0) return false;
        return IsToon ? !profile.Has<FilmGrain>() : profile.Has<FilmGrain>();
    }

    // ------------------------------------------------------------------ 卡通调色板
    public static readonly Color ToonSkyTop = new Color(0.30f, 0.62f, 0.98f, 1f);
    public static readonly Color ToonSkyHorizon = new Color(0.74f, 0.90f, 1.00f, 1f);
    public static readonly Color ToonSkyBottom = new Color(0.52f, 0.80f, 0.98f, 1f);
    public static readonly Color ToonSun = new Color(1f, 0.96f, 0.82f, 1f);
    public static readonly Color ToonCloud = new Color(1f, 1f, 1f, 1f);
    public static readonly Color ToonFog = new Color(0.78f, 0.89f, 0.98f, 1f);
    public static readonly float ToonFogDensity = 0.0035f;
    public static readonly Color ToonAmbientSky = new Color(0.62f, 0.75f, 0.92f, 1f);
    public static readonly Color ToonAmbientEquator = new Color(0.72f, 0.80f, 0.88f, 1f);
    public static readonly Color ToonAmbientGround = new Color(0.45f, 0.52f, 0.60f, 1f);
    public static readonly Color ToonSunColor = new Color(1f, 0.97f, 0.90f, 1f);
    public static readonly Color ToonRimColor = new Color(0.55f, 0.78f, 1f, 1f);
    public static readonly Color ToonShadowTint = new Color(0.66f, 0.73f, 0.93f, 1f);
    public static readonly Color ToonBallShadowTint = new Color(0.62f, 0.66f, 0.88f, 1f);
    public static readonly Color ToonTerrainOutline = new Color(0.34f, 0.38f, 0.50f, 1f);
    public static readonly Color ToonBallOutline = new Color(0.12f, 0.13f, 0.20f, 1f);

    public static float TerrainOutlineWidth = 0.014f;

    /// <summary>卡通地形贴图的世界周期（米）：越大越不容易看出重复，太大又会糊成一片</summary>
    public const float ToonTerrainTexMeters = 10f;
    /// <summary>霓虹地形贴图 UV 缩放对应的世界周期（米）</summary>
    public const float NeonTerrainTexMeters = 4f;

    /// <summary>板面基色补偿：地形贴图是深色噪点，直接乘分区色会黑成一片，
    /// 抬一倍才读得出板面质感和高低差（2026-12-13 第 39 轮）</summary>
    public const float TerrainTintBoost = 1.45f;
    /// <summary>板缝自发光强度：配合 Bloom 阈值 0.85，2.6 能出干净的辉光</summary>
    public const float TerrainGlowBoost = 2.6f;

    public static float BallOutlineWidth = 0.032f;

    // 卡通分区色（玩具积木）
    static readonly Color ToonTintBig = new Color(0.55f, 0.80f, 0.98f);
    static readonly Color ToonTintParkour = new Color(0.52f, 0.92f, 0.62f);
    static readonly Color ToonTintMaze = new Color(1.00f, 0.86f, 0.48f);
    static readonly Color ToonTintVertical = new Color(0.80f, 0.66f, 0.98f);
    static readonly Color ToonTintConnector = new Color(0.96f, 0.96f, 0.92f);

    static readonly Color ToonGlowBig = new Color(0.25f, 0.65f, 1.00f);
    static readonly Color ToonGlowParkour = new Color(0.30f, 0.95f, 0.45f);
    static readonly Color ToonGlowMaze = new Color(1.00f, 0.62f, 0.15f);
    static readonly Color ToonGlowVertical = new Color(0.72f, 0.40f, 1.00f);
    static readonly Color ToonGlowConnector = new Color(1.00f, 0.95f, 0.80f);

    // ------------------------------------------------------------------ 霓虹调色板（原版）
    // 2026-12-13 第 39 轮整体提亮一档：之前天空/环境光/地形全压到接近纯黑，
    // 统一风格后画面虽然不再混搭，但变成「黑底 + 亮线」的线稿，看不出高差和板面材质。
    // 现在天顶/地平线/环境光都抬到能读出体积的亮度，板面靠贴图 + 高光给细节。
    public static readonly Color SkyTop = new Color(0.035f, 0.055f, 0.130f, 1f);
    public static readonly Color SkyHorizon = new Color(0.160f, 0.220f, 0.420f, 1f);
    public static readonly Color SkyBottom = new Color(0.020f, 0.025f, 0.050f, 1f);
    public static readonly Color SkyGlow = new Color(0.46f, 0.24f, 0.96f, 1f);

    public static readonly Color FogColor = new Color(0.055f, 0.075f, 0.145f, 1f);
    public static readonly Color AmbientSky = new Color(0.26f, 0.31f, 0.50f, 1f);
    public static readonly Color AmbientEquator = new Color(0.17f, 0.20f, 0.33f, 1f);
    public static readonly Color AmbientGround = new Color(0.07f, 0.085f, 0.140f, 1f);

    public static readonly Color SunColor = new Color(1f, 0.92f, 0.82f, 1f);
    public static readonly Color RimColor = new Color(0.35f, 0.65f, 1f, 1f);

    public static float FogDensity = 0.0050f;

    // 分区色（霓虹）：以前四区都是「近白色 × 深贴图」，乘出来同样是灰，分区根本看不出来。
    // 2026-12-13 改成明确带色相的饱和色 —— 板面本身承担分区的识别度，板缝再用更亮的同色系发光。
    static readonly Color TintBig = new Color(0.34f, 0.60f, 0.98f);
    static readonly Color TintParkour = new Color(0.30f, 0.88f, 0.62f);
    static readonly Color TintMaze = new Color(0.98f, 0.74f, 0.32f);
    static readonly Color TintVertical = new Color(0.64f, 0.46f, 0.98f);
    static readonly Color TintConnector = new Color(0.70f, 0.78f, 0.90f);

    static readonly Color GlowBig = new Color(0.22f, 0.72f, 1.00f);
    static readonly Color GlowParkour = new Color(0.28f, 1.00f, 0.66f);
    static readonly Color GlowMaze = new Color(1.00f, 0.56f, 0.22f);
    static readonly Color GlowVertical = new Color(0.66f, 0.42f, 1.00f);
    static readonly Color GlowConnector = new Color(0.70f, 0.80f, 1.00f);

    // ------------------------------------------------------------------ 贴图
    static Texture2D terrainAlbedo, terrainNormal, terrainEmission, ballAlbedo, ballNormal;
    static Texture2D toonTerrainAlbedo, toonBallAlbedo;
    static Texture2D ballSkin, ballSkinNormal;
    static bool texturesLoaded;

    static void EnsureTextures()
    {
        if (texturesLoaded) return;
        texturesLoaded = true;
        terrainAlbedo = RemoteAssets.Texture("TerrainAlbedo");
        terrainNormal = RemoteAssets.Texture("TerrainNormal");
        terrainEmission = RemoteAssets.Texture("TerrainEmission");
        ballAlbedo = RemoteAssets.Texture("BallAlbedo");
        ballNormal = RemoteAssets.Texture("BallNormal");
        toonTerrainAlbedo = RemoteAssets.Texture("ToonTerrainAlbedo");
        toonBallAlbedo = RemoteAssets.Texture("ToonBallAlbedo");

        // 球专用皮肤：BallAlbedo/BallNormal 是"板缝网格"贴图（本来是给地形方块用的），
        // 贴到球面 UV 上就成了一圈纬线 + 一圈经线 —— 就是 bug ⑯ 说的那层"经纬网"。
        // 现在球只认 BallSkin（无缝、没有一条直线），两套风格共用。
        ballSkin = RemoteAssets.Texture("BallSkin");
        if (ballSkin == null) ballSkin = toonBallAlbedo;
        if (ballSkin == null) ballSkin = ballAlbedo;

        ballSkinNormal = RemoteAssets.Texture("BallSkinNormal");
        if (ballSkinNormal == null) ballSkinNormal = ballNormal;
        Debug.Log(string.Format("[ArenaArt] 贴图就绪 terrainTex={0} ballTex={1}",
            TerrainAlbedo != null ? TerrainAlbedo.name : "null",
            ballSkin != null ? ballSkin.name : "null"));
    }

    /// <summary>
    /// 作废贴图缓存（换资源包之后必须调一次）。
    ///
    /// 为什么需要：EnsureTextures 只跑一次，把 RemoteAssets 里的贴图抓进静态字段。
    /// 资源包如果在那之后才加载完（本地包是异步读盘/解码的），这批字段就还是旧的，
    /// 之后新建的材质会继续用旧贴图 —— 看起来像"换了包没生效"。
    /// 这里只清引用、不 Destroy（正在用的材质还挂在上面，销毁会变粉）。
    /// </summary>
    public static void ResetTextureCache()
    {
        texturesLoaded = false;
        ExperienceArt.Invalidate();
        terrainAlbedo = null;
        terrainNormal = null;
        terrainEmission = null;
        ballAlbedo = null;
        ballNormal = null;
        toonTerrainAlbedo = null;
        toonBallAlbedo = null;
        ballSkin = null;
        ballSkinNormal = null;
    }

    public static Texture2D TerrainAlbedo
    {
        get { EnsureTextures(); return IsToon ? toonTerrainAlbedo : terrainAlbedo; }
    }
    public static Texture2D TerrainNormal { get { EnsureTextures(); return terrainNormal; } }
    public static Texture2D TerrainEmission { get { EnsureTextures(); return terrainEmission; } }
    public static Texture2D BallAlbedo { get { EnsureTextures(); return ballSkin; } }
    public static Texture2D BallNormal { get { EnsureTextures(); return ballSkinNormal; } }

    public static Color ZoneTint(char zone)
    {
        if(zone=='S')return new Color(1,.62f,.15f);
        if(zone=='L')return new Color(.18f,.93f,.72f);
        if (IsToon)
        {
            switch (zone)
            {
                case 'P': return ToonTintParkour;
                case 'M': return ToonTintMaze;
                case 'V': return ToonTintVertical;
                case 'C': return ToonTintConnector;
                default: return ToonTintBig;
            }
        }
        switch (zone)
        {
            case 'P': return TintParkour;
            case 'M': return TintMaze;
            case 'V': return TintVertical;
            case 'C': return TintConnector;
            default: return TintBig;
        }
    }

    /// <summary>分区"强调色"：霓虹版是板缝自发光，卡通版是崩塌余烬/警报的颜色</summary>
    public static Color ZoneGlow(char zone)
    {
        if(zone=='S')return new Color(1,.62f,.15f);
        if(zone=='L')return new Color(.18f,.93f,.72f);
        if (IsToon)
        {
            switch (zone)
            {
                case 'P': return ToonGlowParkour;
                case 'M': return ToonGlowMaze;
                case 'V': return ToonGlowVertical;
                case 'C': return ToonGlowConnector;
                default: return ToonGlowBig;
            }
        }
        switch (zone)
        {
            case 'P': return GlowParkour;
            case 'M': return GlowMaze;
            case 'V': return GlowVertical;
            case 'C': return GlowConnector;
            default: return GlowBig;
        }
    }

    // ------------------------------------------------------------------ 材质
    public static Material MakeZoneMaterial(Shader litShader, char zone)
    {
        if (IsToon && Shader.Find("BallArena/Toon")!=null) return MakeToonZoneMaterial(zone);

        if (litShader == null) litShader = Shader.Find("Universal Render Pipeline/Lit");
        if (litShader == null) litShader = Shader.Find("Standard");

        var mat = new Material(litShader);
        mat.name = "Arena_" + zone;
        Color tint = ZoneTint(zone);
        Color glow = ZoneGlow(zone);

        // 地形贴图本身是深色噪点（平均亮度 0.1 量级），乘上 tint 之后板面几乎是纯黑 ——
        // 只看得见发光的板缝，看不出高低差。这里把 tint 抬一档当"HDR 补偿"，
        // 让板面落在深蓝灰而不是纯黑，贴图和法线才读得出来。
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", tint * TerrainTintBoost);
        else mat.color = tint * TerrainTintBoost;

        if (TerrainAlbedo != null)
        {
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", TerrainAlbedo);
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", TerrainAlbedo);
        }
        if (TerrainNormal != null)
        {
            if (mat.HasProperty("_BumpMap")) mat.SetTexture("_BumpMap", TerrainNormal);
            if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", 1.15f);
            mat.EnableKeyword("_NORMALMAP");
        }
        if (TerrainEmission != null)
        {
            if (mat.HasProperty("_EmissionMap")) mat.SetTexture("_EmissionMap", TerrainEmission);
            if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", glow * TerrainGlowBoost);
            mat.EnableKeyword("_EMISSION");
        }
        if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0.22f);
        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.52f);
        if (mat.HasProperty("_SpecularHighlights")) mat.SetFloat("_SpecularHighlights", 1f);

        // 地形是逐格 Cube 拼的：把贴图周期放大到 4 米，避免每格重复一遍整张图。
        Vector2 neonScale = new Vector2(1f / NeonTerrainTexMeters, 1f / NeonTerrainTexMeters);
        if (mat.HasProperty("_BaseMap")) mat.SetTextureScale("_BaseMap", neonScale);
        else mat.SetTextureScale("_MainTex", neonScale);
        if (mat.HasProperty("_BumpMap")) mat.SetTextureScale("_BumpMap", neonScale);
        if (mat.HasProperty("_EmissionMap")) mat.SetTextureScale("_EmissionMap", neonScale);

        return mat;
    }

    static Material MakeToonZoneMaterial(char zone)
    {
        Shader toon = Shader.Find("BallArena/Toon");
        if (toon == null)
        {
            Debug.LogWarning("[ArenaArt] 找不到 BallArena/Toon，地形退回 URP Lit。");
            return MakeZoneMaterial(Shader.Find("Universal Render Pipeline/Lit"), zone);
        }

        var mat = new Material(toon);
        mat.name = "ArenaToon_" + zone;

        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", ZoneTint(zone));
        else mat.color = ZoneTint(zone);
        if (TerrainAlbedo != null && mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", TerrainAlbedo);

        // 地形启用世界空间 UV：贴图按世界坐标连续铺开，不再逐格重启。
        // 缩放交给 _TexWorldScale（单位 次/米），6 米一个平铺周期。
        mat.EnableKeyword("_WORLD_UV");
        SetIf(mat, "_TexWorldScale", 1f / ToonTerrainTexMeters);

        SetIf(mat, "_ShadowTint", ToonShadowTint);
        SetIf(mat, "_ShadowThreshold", 0.12f);
        SetIf(mat, "_ShadowSoftness", 0.06f);
        SetIf(mat, "_RimIntensity", 0.10f);
        SetIf(mat, "_SpecIntensity", 0.0f);
        SetIf(mat, "_AmbientBoost", 0.70f);
        SetIf(mat, "_OutlineColor", ToonTerrainOutline);
        SetIf(mat, "_OutlineWidth", TerrainOutlineWidth);
        return mat;
    }

    /// <summary>球体材质：皮肤色由 Health 写 _BaseColor，这里只给贴图和表面质感</summary>
    public static Material MakeBallMaterial(Color skin)
    {
        if (IsToon) return MakeToonBallMaterial(skin);

        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        if (lit == null) lit = Shader.Find("Standard");
        if (lit == null) return null;

        var mat = new Material(lit);
        mat.name = "BallSurface";
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", skin);
        else mat.color = skin;

        if (BallAlbedo != null)
        {
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", BallAlbedo);
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", BallAlbedo);
        }
        if (BallNormal != null)
        {
            if (mat.HasProperty("_BumpMap")) mat.SetTexture("_BumpMap", BallNormal);
            if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", 0.55f);
            mat.EnableKeyword("_NORMALMAP");
        }
        if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0.25f);
        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.62f);
        if (mat.HasProperty("_EmissionColor"))
        {
            mat.SetColor("_EmissionColor", skin * 0.22f);
            mat.EnableKeyword("_EMISSION");
        }
        return mat;
    }

    static Material MakeToonBallMaterial(Color skin)
    {
        Shader toon = Shader.Find("BallArena/Toon");
        if (toon == null) return MakeBallMaterial_NeonFallback(skin);

        var mat = new Material(toon);
        mat.name = "BallToon";
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", skin);
        else mat.color = skin;
        if (ballSkin != null && mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", ballSkin);

        if(RemoteAssets.Texture("TideStar")) SetIf(mat,"_Tide",1);
        SetIf(mat, "_ShadowTint", ToonBallShadowTint);
        SetIf(mat, "_ShadowThreshold", 0.30f);
        SetIf(mat, "_ShadowSoftness", 0.04f);
        SetIf(mat, "_RimColor", new Color(1f, 1f, 1f, 1f));
        SetIf(mat, "_RimIntensity", 0.55f);
        SetIf(mat, "_RimPower", 2.4f);
        SetIf(mat, "_SpecIntensity", 0.85f);
        SetIf(mat, "_SpecPower", 26f);
        SetIf(mat, "_AmbientBoost", 0.55f);
        SetIf(mat, "_OutlineColor", ToonBallOutline);
        SetIf(mat, "_OutlineWidth", BallOutlineWidth);
        return mat;
    }

    static Material MakeBallMaterial_NeonFallback(Color skin)
    {
        var saved = Style;
        Style = ArenaStyle.Neon;
        var mat = MakeBallMaterial(skin);
        Style = saved;
        return mat;
    }

    static void SetIf(Material mat, string prop, float v)
    {
        if (mat.HasProperty(prop)) mat.SetFloat(prop, v);
    }

    static void SetIf(Material mat, string prop, Color c)
    {
        if (mat.HasProperty(prop)) mat.SetColor(prop, c);
    }

    // ------------------------------------------------------------------ 天空 / 雾 / 环境光
    public static Material CreateSkyMaterial()
    {
        return IsToon ? CreateToonSky() : CreateNeonSky();
    }

    static Material CreateToonSky()
    {
        Shader sh = Shader.Find("BallArena/ToonSky");
        if (sh == null)
        {
            Debug.LogWarning("[ArenaArt] 找不到 BallArena/ToonSky，天空盒保持原样。");
            return null;
        }
        var m = new Material(sh);
        m.name = "ArenaToonSky";
        SetIf(m, "_TopColor", ToonSkyTop);
        SetIf(m, "_HorizonColor", ToonSkyHorizon);
        SetIf(m, "_BottomColor", ToonSkyBottom);
        SetIf(m, "_CloudColor", ToonCloud);
        SetIf(m, "_CloudCover", 0.45f);
        SetIf(m, "_CloudScale", 2.4f);
        SetIf(m, "_CloudSpeed", 0.015f);
        SetIf(m, "_SunColor", ToonSun);
        SetIf(m, "_SunSize", 0.055f);
        if(RemoteAssets.Texture("TideStar")) {
            SetIf(m,"_TopColor",new Color(.16f,.57f,.65f));
            SetIf(m,"_HorizonColor",new Color(1,.89f,.69f));
            SetIf(m,"_BottomColor",new Color(.32f,.68f,.63f));
            SetIf(m,"_CloudColor",new Color(.91f,1,.91f));
            SetIf(m,"_CloudScale",3.7f);
            SetIf(m,"_CloudSpeed",.022f);
        }
        if (m.HasProperty("_SunDir")) m.SetVector("_SunDir", new Vector4(0.42f, 0.52f, 0.62f, 0f));
        return m;
    }

    static Material CreateNeonSky()
    {
        Shader sh = Shader.Find("BallArena/Sky");
        if (sh == null)
        {
            Debug.LogWarning("[ArenaArt] 找不到 BallArena/Sky，天空盒保持原样。");
            return null;
        }
        var m = new Material(sh);
        m.name = "ArenaSky";
        m.SetColor("_TopColor", SkyTop);
        m.SetColor("_HorizonColor", SkyHorizon);
        m.SetColor("_BottomColor", SkyBottom);
        m.SetColor("_GlowColor", SkyGlow);
        m.SetFloat("_GlowPower", 1.5f);
        m.SetFloat("_StarStrength", 1.5f);
        m.SetFloat("_HazePower", 0.45f);
        return m;
    }

    /// <summary>把天空盒/雾/环境光写进场景设置（编辑器里也立刻看得到）</summary>
    public static void ApplyEnvironment(Material sky)
    {
        if (sky != null) RenderSettings.skybox = sky;

        if (IsToon)
        {
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogStartDistance = 70f;
            RenderSettings.fogEndDistance = 230f;
            RenderSettings.fogColor = ToonFog;

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = ToonAmbientSky;
            RenderSettings.ambientEquatorColor = ToonAmbientEquator;
            RenderSettings.ambientGroundColor = ToonAmbientGround;
            RenderSettings.ambientIntensity = 1f;

            RenderSettings.reflectionIntensity = 0.25f;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
        }
        else
        {
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = FogDensity;
            RenderSettings.fogColor = FogColor;

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = AmbientSky;
            RenderSettings.ambientEquatorColor = AmbientEquator;
            RenderSettings.ambientGroundColor = AmbientGround;
            RenderSettings.ambientIntensity = 1f;

            RenderSettings.reflectionIntensity = 0.45f;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
        }

        if (!Application.isPlaying) DynamicGI.UpdateEnvironment();
    }

    /// <summary>主光 + 冷色轮廓光。场景里已有 Directional Light 就改它，没有就建</summary>
    public static void SetupLighting()
    {
        Light sun = null;
        var lights = Object.FindObjectsByType<Light>(FindObjectsSortMode.None);
        foreach (var l in lights)
        {
            if (l == null) continue;
            if (l.type == LightType.Directional && !l.gameObject.name.StartsWith("Arena_RimLight"))
            {
                sun = l;
                break;
            }
        }
        if (sun == null)
        {
            var go = new GameObject("Arena_Sun");
            sun = go.AddComponent<Light>();
            sun.type = LightType.Directional;
        }
        sun.color = IsToon ? ToonSunColor : SunColor;
        sun.intensity = IsToon ? 1.45f : 1.75f;
        sun.shadows = LightShadows.Soft;
        sun.shadowStrength = IsToon ? 0.45f : 0.6f;
        sun.shadowBias = 0.04f;
        sun.shadowNormalBias = 0.4f;
        sun.transform.rotation = IsToon ? Quaternion.Euler(46f, -34f, 0f) : Quaternion.Euler(52f, -38f, 0f);

        Light rim = null;
        var rimGo = GameObject.Find("Arena_RimLight");
        if (rimGo != null) rim = rimGo.GetComponent<Light>();
        if (rim == null)
        {
            rimGo = new GameObject("Arena_RimLight");
            rim = rimGo.AddComponent<Light>();
            rim.type = LightType.Directional;
        }
        rim.color = IsToon ? ToonRimColor : RimColor;
        rim.intensity = IsToon ? 0.55f : 0.95f;
        rim.shadows = LightShadows.None;
        rim.transform.rotation = Quaternion.Euler(IsToon ? -34f : -28f, 152f, 0f);
    }

    // ------------------------------------------------------------------ 后处理
    /// <summary>往 VolumeProfile 里塞一整套后处理（霓虹要 Bloom，卡通只要极轻的辉光 + 提饱和）</summary>
    public static void FillVolumeProfile(VolumeProfile profile)
    {
        if (profile == null) return;

        if (IsToon)
        {
            var toonBloom = profile.Add<Bloom>(true);
            toonBloom.threshold.overrideState = true;
            toonBloom.threshold.value = 1.05f;
            toonBloom.intensity.overrideState = true;
            toonBloom.intensity.value = 0.30f;
            toonBloom.scatter.overrideState = true;
            toonBloom.scatter.value = 0.55f;

            var color = profile.Add<ColorAdjustments>(true);
            color.postExposure.overrideState = true;
            color.postExposure.value = 0.10f;
            color.contrast.overrideState = true;
            color.contrast.value = 12f;
            color.saturation.overrideState = true;
            color.saturation.value = 22f;

            var vig = profile.Add<Vignette>(true);
            vig.intensity.overrideState = true;
            vig.intensity.value = 0.16f;
            vig.smoothness.overrideState = true;
            vig.smoothness.value = 0.55f;
            vig.color.overrideState = true;
            vig.color.value = new Color(0.20f, 0.30f, 0.50f);

            var tone = profile.Add<Tonemapping>(true);
            tone.mode.overrideState = true;
            tone.mode.value = TonemappingMode.Neutral;
            return;
        }

        var bloom = profile.Add<Bloom>(true);
        bloom.threshold.overrideState = true;
        bloom.threshold.value = 0.85f;
        bloom.intensity.overrideState = true;
        bloom.intensity.value = 1.15f;
        bloom.scatter.overrideState = true;
        bloom.scatter.value = 0.72f;
        bloom.highQualityFiltering.overrideState = true;
        bloom.highQualityFiltering.value = true;
        bloom.tint.overrideState = true;
        bloom.tint.value = new Color(0.86f, 0.93f, 1f);

        var color2 = profile.Add<ColorAdjustments>(true);
        color2.postExposure.overrideState = true;
        color2.postExposure.value = 0.15f;
        color2.contrast.overrideState = true;
        color2.contrast.value = 16f;
        color2.saturation.overrideState = true;
        color2.saturation.value = 14f;
        color2.colorFilter.overrideState = true;
        color2.colorFilter.value = new Color(1f, 0.98f, 0.96f);

        var vig2 = profile.Add<Vignette>(true);
        vig2.intensity.overrideState = true;
        vig2.intensity.value = 0.34f;
        vig2.smoothness.overrideState = true;
        vig2.smoothness.value = 0.45f;
        vig2.color.overrideState = true;
        vig2.color.value = new Color(0.03f, 0.035f, 0.075f);

        var grain = profile.Add<FilmGrain>(true);
        grain.type.overrideState = true;
        grain.type.value = FilmGrainLookup.Thin1;
        grain.intensity.overrideState = true;
        grain.intensity.value = 0.16f;
        grain.response.overrideState = true;
        grain.response.value = 0.8f;

        var ca = profile.Add<ChromaticAberration>(true);
        ca.intensity.overrideState = true;
        ca.intensity.value = 0.12f;

        var tone2 = profile.Add<Tonemapping>(true);
        tone2.mode.overrideState = true;
        tone2.mode.value = TonemappingMode.ACES;
    }

    /// <summary>
    /// 相机后处理 + 全局 Volume。传 null 的 profile 就现场建一个（老场景兜底用）。
    /// 相机上没有 UniversalAdditionalCameraData 时 GetUniversalAdditionalCameraData 会自动补。
    /// </summary>
    public static Volume SetupPostFx(Camera cam, VolumeProfile profile)
    {
        if (cam == null) cam = Camera.main;
        if (cam == null) return null;

        var data = cam.GetUniversalAdditionalCameraData();
        if (data != null)
        {
            data.renderPostProcessing = true;
            data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            data.antialiasingQuality = AntialiasingQuality.High;
        }
        cam.allowHDR = true;

        var volGo = GameObject.Find("PostFX_Volume");
        if (volGo == null) volGo = new GameObject("PostFX_Volume");
        var vol = volGo.GetComponent<Volume>();
        if (vol == null) vol = volGo.AddComponent<Volume>();
        vol.isGlobal = true;
        vol.priority = 20f;
        vol.weight = 1f;

        // 三种情况都现场建一份：没给 / 给了但空的（子资源没落盘）/ 给了但是另一套风格的
        // （Assets/Settings/ArenaVolumeProfile.asset 里是哪套取决于上次构建，套错了就不会有
        //   霓虹要的 FilmGrain + ACES，或者卡通被塞了一堆颗粒和色差）
        if (!ProfileMatchesStyle(profile))
        {
            profile = ScriptableObject.CreateInstance<VolumeProfile>();
            profile.name = "ArenaPostFx_Runtime";
            FillVolumeProfile(profile);
        }
        vol.sharedProfile = profile;
        return vol;
    }
}
