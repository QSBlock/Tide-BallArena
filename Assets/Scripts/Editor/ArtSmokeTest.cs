using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// 表现层自检：把 shader / 贴图 / 音频 / 后处理 Profile / 球体材质的实际可用性打出来。
///
/// 两个入口：
///   菜单 Tools → 表现层自检         只读检查，不动场景
///   命令行 -executeMethod ArtSmokeTest.BatchBuildAndReport
///                                   打开 SampleScene → 重建 Demo → 保存 → 报告（CI/批处理用）
/// </summary>
public static class ArtSmokeTest
{
    const string ScenePath = "Assets/Scenes/SampleScene.unity";

    [MenuItem("Tools/表现层自检")]
    public static void ReportMenu()
    {
        Report();
        EditorUtility.DisplayDialog("表现层自检", "结果已打到 Console 和 Logs/art_smoke.txt", "好");
    }

    public static void Report()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("=== 表现层自检 " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===");
        sb.AppendLine("当前风格：" + (ArenaArt.IsToon ? "卡通（Toon）" : "霓虹（Neon）"));

        CheckShader(sb, "BallArena/Toon");
        CheckShader(sb, "BallArena/ToonSky");
        CheckShader(sb, "BallArena/Sky");
        CheckShader(sb, "BallArena/FxGlow");
        CheckShader(sb, "Universal Render Pipeline/Lit");

        string[] texNames = ArenaArt.IsToon
            ? new[] { "ToonTerrainAlbedo", "ToonBallAlbedo", "ToonGlow", "ToonRing", "ToonSmoke", "ToonSpark", "ToonCrack" }
            : new[] { "TerrainAlbedo", "TerrainNormal", "TerrainEmission", "BallAlbedo", "BallNormal",
                      "FxGlow", "FxRing", "FxSmoke", "FxSpark", "FxCrack" };
        int texOk = 0;
        foreach (var n in texNames)
        {
            var t = Resources.Load<Texture2D>("Art/" + n);
            if (t != null) texOk++;
            else sb.AppendLine("[缺] 贴图 Art/" + n);
        }
        sb.AppendLine("贴图：" + texOk + "/" + texNames.Length);

        string[] clipNames = { "music_pad", "music_bass", "music_perc", "music_arp", "music_tense",
                               "stinger_win", "stinger_lose" };
        int clipOk = 0;
        foreach (var n in clipNames)
        {
            var c = Resources.Load<AudioClip>("Audio/" + n);
            if (c != null) clipOk++;
            else sb.AppendLine("[缺] 音频 Audio/" + n);
        }
        sb.AppendLine("音频：" + clipOk + "/" + clipNames.Length);

        var sky = AssetDatabase.LoadAssetAtPath<Material>("Assets/Settings/ArenaSky.mat");
        sb.AppendLine("ArenaSky.mat：" + (sky != null ? "有（shader=" + sky.shader.name + "）" : "没有（首次重建会是运行时自建）"));

        var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>("Assets/Settings/ArenaVolumeProfile.asset");
        sb.AppendLine("VolumeProfile：" + (profile != null ? "有（override " + profile.components.Count + " 个）" : "没有"));

        var cam = Camera.main;
        if (cam != null)
        {
            var data = cam.GetUniversalAdditionalCameraData();
            sb.AppendLine("相机：" + cam.name + " far=" + cam.farClipPlane + " HDR=" + cam.allowHDR +
                          " 后处理=" + (data != null && data.renderPostProcessing) +
                          " AA=" + (data != null ? data.antialiasing.ToString() : "无"));
        }
        else sb.AppendLine("相机：场景里没有 MainCamera");

        var ballMat = ArenaArt.MakeBallMaterial(new Color(0.32f, 0.64f, 1f));
        if (ballMat != null)
        {
            sb.AppendLine("球体材质：shader=" + ballMat.shader.name +
                          " 贴图=" + (ballMat.HasProperty("_BaseMap") && ballMat.GetTexture("_BaseMap") != null) +
                          " 描边=" + (ballMat.HasProperty("_OutlineWidth") ? ballMat.GetFloat("_OutlineWidth").ToString("F3") : "无") +
                          " 法线=" + (ballMat.HasProperty("_BumpMap") && ballMat.GetTexture("_BumpMap") != null));
            Object.DestroyImmediate(ballMat);
        }

        var zoneMat = ArenaArt.MakeZoneMaterial(null, 'P');
        if (zoneMat != null)
        {
            sb.AppendLine("地形材质：shader=" + zoneMat.shader.name +
                          " 贴图=" + (zoneMat.HasProperty("_BaseMap") && zoneMat.GetTexture("_BaseMap") != null) +
                          " 自发光贴图=" + (zoneMat.HasProperty("_EmissionMap") && zoneMat.GetTexture("_EmissionMap") != null) +
                          " 底色=" + (zoneMat.HasProperty("_BaseColor") ? zoneMat.GetColor("_BaseColor").ToString() : "无"));
            Object.DestroyImmediate(zoneMat);
        }

        var fx = VfxLibrary.Additive(VfxLibrary.Glow);
        sb.AppendLine("特效材质：" + (fx != null ? fx.shader.name + " 贴图=" + (fx.GetTexture("_MainTex") != null) : "无"));

        sb.AppendLine("场景里存在的表现层对象：" +
                      "Presentation=" + (Object.FindAnyObjectByType<PresentationSetup>() != null) +
                      " PostFX=" + (Object.FindAnyObjectByType<UnityEngine.Rendering.Volume>() != null) +
                      " Music=" + (Object.FindAnyObjectByType<MusicDirector>() != null) +
                      " Ambient=" + (Object.FindAnyObjectByType<AmbientFx>() != null) +
                      " BallLook=" + (Object.FindAnyObjectByType<BallLook>() != null));

        string text = sb.ToString();
        Debug.Log(text);
        try
        {
            string dir = System.IO.Path.Combine(Application.dataPath, "..", "Logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "art_smoke.txt"), text, System.Text.Encoding.UTF8);
        }
        catch { }
    }

    static void CheckShader(System.Text.StringBuilder sb, string name)
    {
        var sh = Shader.Find(name);
        if (sh == null)
        {
            sb.AppendLine("[缺] shader " + name + " —— 找不到（资源没导入 / 名字写错）");
            return;
        }
        sb.AppendLine("shader " + name + "：找到，isSupported=" + sh.isSupported +
                      "，pass 数=" + sh.passCount);
    }

    /// <summary>批处理入口：重建场景 + 保存 + 自检（会覆盖当前 SampleScene）</summary>
    public static void BatchBuildAndReport()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        DemoSceneBuilder.BuildInternal(20261205);

        // 批处理里 new GameObject 不一定把场景标脏，显式 MarkSceneDirty + SaveScene 才真的落盘
        EditorSceneManager.MarkSceneDirty(scene);
        bool saved = EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();
        Debug.Log("[Smoke] 场景保存 = " + saved + "；激活场景对象数 = " + scene.rootCount);

        Report();
    }
}
