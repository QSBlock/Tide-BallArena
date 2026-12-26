using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// 编辑器内的客户端打包入口（不用关编辑器、不用命令行）：
///   菜单 Tools → 打包客户端（exe）
/// 产物还是 Build\BallArena.exe，之后跑 Server\打包.ps1 就能出 zip。
/// </summary>
public static class ClientBuildMenu
{
    const string OutDir = "Build";
    const string OutExe = "Build/BallArena.exe";

    [MenuItem("Tools/打包客户端（exe）", false, 1)]
    public static void BuildClient()
    {
        var scenes = new[] { "Assets/Scenes/SampleScene.unity" };
        Directory.CreateDirectory(OutDir);

        var options = new BuildPlayerOptions
        {
            scenes = scenes,
            locationPathName = OutExe,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None
        };

        Debug.Log("[打包] 开始构建客户端 → " + Path.GetFullPath(OutExe));
        var report = BuildPipeline.BuildPlayer(options);
        var summary = report.summary;

        if (summary.result == BuildResult.Succeeded)
        {
            Debug.Log($"[打包] 成功：{summary.totalSize / 1024 / 1024} MB，用时 {summary.totalTime.TotalSeconds:F0} 秒 → {Path.GetFullPath(OutExe)}");
            foreach (string path in Directory.GetFiles("Packs","*",SearchOption.AllDirectories)) {
                string dest=Path.Combine(OutDir,path);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(path,dest,true);
            }
            if(!Application.isBatchMode) EditorUtility.DisplayDialog("打包完成",
                $"客户端已生成：\n{Path.GetFullPath(OutExe)}\n\n大小 {summary.totalSize / 1024 / 1024} MB\n用时 {summary.totalTime.TotalSeconds:F0} 秒",
                "好");
        }
        else
        {
            Debug.LogError($"[打包] 失败：{summary.result}，错误 {summary.totalErrors} 个");
            if(Application.isBatchMode) throw new Exception("Build failed");
            EditorUtility.DisplayDialog("打包失败", $"结果：{summary.result}\n错误数：{summary.totalErrors}\n详见 Console", "好");
        }
    }

    [MenuItem("Tools/打开 Build 目录", false, 2)]
    public static void OpenBuildDir()
    {
        var full = Path.GetFullPath(OutDir);
        Directory.CreateDirectory(full);
        EditorUtility.RevealInFinder(full);
    }
}
