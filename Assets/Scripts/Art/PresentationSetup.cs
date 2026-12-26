using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// 表现层启动器：进场景时把「美术 + 后处理 + 音乐 + 氛围粒子」一次性拉起。
///
/// 为什么做成运行时组件而不是全靠场景序列化：
///   1. 天空盒 / 后处理 Profile 若只靠编辑器里 new 出来的对象，场景一重载引用就丢
///   2. 老场景（没跑过生成菜单的 SampleScene）也能自动获得同一套观感
/// 编辑器侧 DemoSceneBuilder 会把 .mat / .asset 存好并填进来，这里只是兜底 + 应用。
///
/// 2026-12-13（第 39 轮）修「混搭」：
///   以前 Awake 用「天空盒材质的 shader」反推风格，而 Assets/Settings/ArenaSky.mat 是
///   上一次构建留下的残影（当时是卡通），于是反推成 Toon —— 天空/雾/后处理/特效贴图全按卡通，
///   可地形材质是运行时按 MapGenerator 建的，那时资源包已经把风格改成 Neon 了。
///   结果就是「卡通天空 + 霓虹地形 + ToonGlow 拖尾」。
///   现在改成：风格由一个明确来源决定（资源包 > 场景字段），天空盒**按风格重建**，
///   不再信任可能过期的 .mat 资产。
/// </summary>
[DefaultExecutionOrder(-90)]
public class PresentationSetup : MonoBehaviour
{
    [Header("资源（留空则运行时自建）")]
    public Material skyMaterial;
    public VolumeProfile volumeProfile;

    [Header("风格（重建场景时由 builder 写入）")]
    public ArenaArt.ArenaStyle style = ArenaArt.ArenaStyle.Neon;

    [Header("开关")]
    public bool applyEnvironment = true;
    public bool setupLights = true;
    public bool setupPostFx = true;
    public bool setupMusic = true;
    public bool setupAmbient = true;

    void Awake()
    {
        ArenaArt.SetStyle(ResolveStyle());

        Reapply();

        if (setupMusic)
        {
            var music = MusicDirector.Ensure();
            if (music != null) music.masterVolume = Mathf.Clamp01(music.masterVolume);
        }

        if (setupAmbient && Object.FindAnyObjectByType<AmbientFx>() == null)
            gameObject.AddComponent<AmbientFx>();

        ArenaArt.OnStyleChanged -= HandleStyleChanged;
        ArenaArt.OnStyleChanged += HandleStyleChanged;

        WriteDiagnostic();
    }

    void OnDestroy()
    {
        ArenaArt.OnStyleChanged -= HandleStyleChanged;
    }

    void HandleStyleChanged(ArenaArt.ArenaStyle s)
    {
        Reapply();
    }

    /// <summary>
    /// 风格从哪来，优先级从高到低：
    ///   1. 资源包声明的 style —— 对局里 START 会重载场景，那时包已经拉完，这是玩家真正看到的那套
    ///   2. 场景里序列化的 style 字段（builder 重建场景时写入；没写过的老场景是字段默认值 Neon）
    /// 天空盒材质**不参与判断**：它只是上次构建的产物，跟着 1/2 走。
    /// </summary>
    ArenaArt.ArenaStyle ResolveStyle()
    {
        string pack = RemoteAssets.LoadedStyle;
        if (!string.IsNullOrEmpty(pack))
            return pack.Equals("neon", System.StringComparison.OrdinalIgnoreCase)
                ? ArenaArt.ArenaStyle.Neon
                : ArenaArt.ArenaStyle.Toon;

        return style;
    }

    /// <summary>把环境相关的三层（天空盒/雾/环境光 → 主光轮廓光 → 后处理）按当前风格重刷一遍。
    /// 风格变更时由 OnStyleChanged 再调一次。</summary>
    public void Reapply()
    {
        if (applyEnvironment)
        {
            // 按风格重建，而不是复用 skyMaterial：那个 .mat 可能停在另一套风格上
            var sky = ArenaArt.CreateSkyMaterial();
            if (sky != null) skyMaterial = sky;
            ArenaArt.ApplyEnvironment(skyMaterial);
        }

        if (setupLights) ArenaArt.SetupLighting();
        if (setupPostFx) ArenaArt.SetupPostFx(Camera.main, volumeProfile);
    }

    /// <summary>
    /// 把表现层的关键状态写进 Logs/art_log.txt —— 出现"一片黑 / 粉色 / 没音乐"时先看这里，
    /// 能直接分辨是 shader 找不到、贴图没导入，还是音频文件没生成。
    /// </summary>
    void WriteDiagnostic()
    {
        try
        {
            string dir = System.IO.Path.Combine(Application.dataPath, "..", "Logs");
            System.IO.Directory.CreateDirectory(dir);

            int texOk = 0;
            string[] texNames = { "TerrainAlbedo", "TerrainNormal", "TerrainEmission", "BallAlbedo", "BallNormal",
                                  "FxGlow", "FxRing", "FxSmoke", "FxSpark", "FxCrack" };
            foreach (var n in texNames)
                if (Resources.Load<Texture2D>("Art/" + n) != null) texOk++;

            int clipOk = 0;
            string[] clipNames = { "music_pad", "music_bass", "music_perc", "music_arp", "music_tense",
                                   "stinger_win", "stinger_lose" };
            foreach (var n in clipNames)
                if (Resources.Load<AudioClip>("Audio/" + n) != null) clipOk++;

            var cam = Camera.main;
            var camData = cam != null ? cam.GetUniversalAdditionalCameraData() : null;

            string line = string.Format(
                "{0:HH:mm:ss} 贴图 {1}/{2}  音频 {3}/{4}  风格={5}  天空盒={6}  特效shader={7}  Volume={8}  相机后处理={9}  音乐={10}\n",
                System.DateTime.Now,
                texOk, texNames.Length,
                clipOk, clipNames.Length,
                ArenaArt.Style,
                RenderSettings.skybox != null && RenderSettings.skybox.shader != null
                    ? RenderSettings.skybox.shader.name : "null",
                Shader.Find("BallArena/FxGlow") != null,
                volumeProfile != null,
                camData != null && camData.renderPostProcessing,
                MusicDirector.Instance != null);

            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "art_log.txt"), line);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Presentation] 写诊断文件失败：" + e.Message);
        }
    }
}
