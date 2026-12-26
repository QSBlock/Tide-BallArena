using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;

/// <summary>
/// 运行时冒烟测试（批处理用，不进菜单）：
///   打开 SampleScene → 进 Play → 跑 8 秒 → 收集运行期状态 → 退出编辑器
///
/// 目的不是"看画面"（批处理没有图形设备），而是让所有 Awake/Start/Update 真的跑一遍，
/// 把空引用、缺资源、Profile 空壳这类只有运行时才炸的问题提前打出来。
///
/// 命令行：Unity.exe -batchmode -projectPath ... -executeMethod ArtPlayTest.Run -logFile ...
/// 注意：不能带 -quit（否则 executeMethod 一返回就退出，来不及进 Play）。
/// </summary>
public static class ArtPlayTest
{
    const string ScenePath = "Assets/Scenes/SampleScene.unity";
    const double PlaySeconds = 12.0;
    const double QuitWait = 4.0;

    static double t0;
    static int state;
    static bool hooked;
    static int sampleIndex;
    static readonly double[] SampleAt = { 4.0, 8.0, 12.0 };

    static double nextTrace;
    static readonly System.Text.StringBuilder trace = new System.Text.StringBuilder();

    public static void Run()
    {
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        if (!hooked)
        {
            hooked = true;
            EditorApplication.update += Tick;
        }
        t0 = EditorApplication.timeSinceStartup;
        state = 0;
        EditorApplication.EnterPlaymode();
        Debug.Log("[PlayTest] 进入 Play 模式，准备跑 " + PlaySeconds + " 秒");
    }

    static void Tick()
    {
        double t = EditorApplication.timeSinceStartup - t0;

        if (state == 0)
        {
            // 0.5 秒一条轨迹：看每颗球的 HP 和高度怎么变化的（排查"AI 秒死"）
            if (t >= nextTrace)
            {
                nextTrace = t + 0.5;
                Trace(t);
            }
            if (sampleIndex < SampleAt.Length && t >= SampleAt[sampleIndex])
            {
                Report("t=" + SampleAt[sampleIndex].ToString("F0"));
                sampleIndex++;
            }
            if (t >= PlaySeconds)
            {
                EditorApplication.isPlaying = false;
                t0 = EditorApplication.timeSinceStartup;
                state = 1;
            }
            return;
        }

        if (state == 1 && (!EditorApplication.isPlaying || EditorApplication.timeSinceStartup - t0 > QuitWait))
        {
            state = 2;
            EditorApplication.update -= Tick;
            Debug.Log("[PlayTest] 结束，退出编辑器");
            EditorApplication.Exit(0);
        }
    }

    static void Trace(double t)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(t.ToString("F1").PadLeft(5) + "s  dt=" + Time.deltaTime.ToString("F3") + " | ");
        var healths = Object.FindObjectsByType<Health>(FindObjectsSortMode.None);
        int alive = 0;
        foreach (var h in healths)
        {
            if (h == null) continue;
            if (h.currentHealth > 0f) alive++;
            sb.Append(h.name + ":" + h.currentHealth.ToString("F0") + "@y" +
                      h.transform.position.y.ToString("F1") + "  ");
        }
        sb.AppendLine("活=" + alive);
        trace.Append(sb);

        if (t >= PlaySeconds - 0.1)
        {
            try
            {
                string dir = System.IO.Path.Combine(Application.dataPath, "..", "Logs");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "art_trace.txt"), trace.ToString(),
                                            System.Text.Encoding.UTF8);
            }
            catch { }
        }
    }

    static void Report(string tag)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("=== 运行时自检 [" + tag + "] " + System.DateTime.Now.ToString("HH:mm:ss") + " ===");

        var healths = Object.FindObjectsByType<Health>(FindObjectsSortMode.None);
        int alive = 0;
        foreach (var h in healths) if (h != null && h.currentHealth > 0f) alive++;
        sb.AppendLine("球：" + healths.Length + " 个，存活 " + alive);
        foreach (var h in healths)
        {
            if (h == null) continue;
            Vector3 p = h.transform.position;
            sb.AppendLine("  " + h.name + " HP=" + h.currentHealth.ToString("F0") +
                          " pos=(" + p.x.ToString("F1") + "," + p.y.ToString("F1") + "," + p.z.ToString("F1") + ")");
        }

        var looks = Object.FindObjectsByType<BallLook>(FindObjectsSortMode.None);
        sb.AppendLine("BallLook：" + looks.Length);
        foreach (var l in looks)
        {
            var trail = l.GetComponentInChildren<TrailRenderer>();
            sb.AppendLine("  " + l.name + " 拖尾=" + (trail != null) +
                          " 光晕=" + (GameObject.Find("BallHalo") != null));
        }

        var music = Object.FindAnyObjectByType<MusicDirector>();
        if (music != null)
        {
            var sources = music.GetComponents<AudioSource>();
            int playing = 0;
            float vol = 0f;
            foreach (var s in sources) { if (s.isPlaying) playing++; vol += s.volume; }
            sb.AppendLine("MusicDirector：AudioSource " + sources.Length + " 路，正在播 " + playing +
                          " 路，合计音量 " + vol.ToString("F2") +
                          "，交火=" + music.ActionLevel.ToString("F2") +
                          "，危险=" + music.DangerLevel.ToString("F2"));
        }
        else sb.AppendLine("MusicDirector：没有！");

        var ambient = Object.FindAnyObjectByType<AmbientFx>();
        sb.AppendLine("AmbientFx：" + (ambient != null ? "在" : "没有"));

        var fxRunner = Object.FindAnyObjectByType<FxRunner>();
        sb.AppendLine("FxRunner：" + (fxRunner != null ? "在" : "没有"));

        var cam = Camera.main;
        if (cam != null)
        {
            var data = cam.GetUniversalAdditionalCameraData();
            sb.AppendLine("相机后处理=" + (data != null && data.renderPostProcessing) +
                          " AudioListener=" + (Object.FindAnyObjectByType<AudioListener>() != null));
        }

        var collapse = Object.FindAnyObjectByType<MapCollapse>();
        if (collapse != null)
            sb.AppendLine("崩塌：running=" + collapse.running + " 剩余块=" + collapse.aliveChunks + "/" + collapse.totalChunks);

        var volume = Object.FindAnyObjectByType<UnityEngine.Rendering.Volume>();
        sb.AppendLine("Volume：" + (volume != null && volume.sharedProfile != null
            ? volume.sharedProfile.name + " override=" + volume.sharedProfile.components.Count
            : "无"));

        string text = sb.ToString();
        Debug.Log(text);
        try
        {
            string dir = System.IO.Path.Combine(Application.dataPath, "..", "Logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "art_playtest.txt"), text, System.Text.Encoding.UTF8);
        }
        catch { }
    }
}
