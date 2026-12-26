using System;
using UnityEngine;

/// <summary>
/// 客户端设置（PlayerPrefs 持久化）：音量、窗口、资源包策略、上次连的服务器。
/// 服务器下发的音量只是「首次启动的默认值」，玩家改过就以本地为准。
/// </summary>
public static class ClientSettings
{
    const string K_master = "client.volume.master";
    const string K_music = "client.volume.music";
    const string K_sfx = "client.volume.sfx";
    const string K_resW = "client.res.w";
    const string K_resH = "client.res.h";
    const string K_fullscreen = "client.res.fullscreen";   // 0 窗口 1 无边框全屏 2 独占全屏
    const string K_useRemote = "client.pack.useRemote";
    const string K_packName = "client.pack.name";
    public const string DefaultPackName = "tide-pack";
    const string K_lastHost = "client.lastHost";
    const string K_playerName = "client.playerName";
    const string K_firstRun = "client.firstRun";
    const string K_uiVersion = "client.uiVersion";

    public static float MasterVolume
    {
        get => PlayerPrefs.GetFloat(K_master, 0.8f);
        set { PlayerPrefs.SetFloat(K_master, Mathf.Clamp01(value)); PlayerPrefs.Save(); ApplyAudio(); }
    }

    public static float MusicVolume
    {
        get => PlayerPrefs.GetFloat(K_music, 0.55f);
        set { PlayerPrefs.SetFloat(K_music, Mathf.Clamp01(value)); PlayerPrefs.Save(); ApplyAudio(); }
    }

    public static float SfxVolume
    {
        get => PlayerPrefs.GetFloat(K_sfx, 0.85f);
        set { PlayerPrefs.SetFloat(K_sfx, Mathf.Clamp01(value)); PlayerPrefs.Save(); ApplyAudio(); }
    }

    public static int ResWidth
    {
        get => PlayerPrefs.GetInt(K_resW, 1600);
        set { PlayerPrefs.SetInt(K_resW, value); PlayerPrefs.Save(); }
    }

    public static int ResHeight
    {
        get => PlayerPrefs.GetInt(K_resH, 900);
        set { PlayerPrefs.SetInt(K_resH, value); PlayerPrefs.Save(); }
    }

    /// <summary>0 = 窗口化，1 = 无边框全屏，2 = 独占全屏</summary>
    public static int FullscreenMode
    {
        // 默认窗口化：150% DPI 的机器上「无边框全屏 + systemWidth」会把窗口撑到 3840 物理像素，
        // 画面整体右移、右侧超出屏幕（实测）。窗口化没有这个坑。
        get => PlayerPrefs.GetInt(K_fullscreen, 0);
        set { PlayerPrefs.SetInt(K_fullscreen, Mathf.Clamp(value, 0, 2)); PlayerPrefs.Save(); }
    }

    public static bool UseRemotePack
    {
        get => PlayerPrefs.GetInt(K_useRemote, 1) == 1;
        set { PlayerPrefs.SetInt(K_useRemote, value ? 1 : 0); PlayerPrefs.Save(); }
    }

    public static string PackName
    {
        // 全新配置（没存过包名）且还没连上服务器时，兜底选 tide-pack（本地 Packs 目录）
        get => PlayerPrefs.GetString(K_packName, DefaultPackName);
        set { PlayerPrefs.SetString(K_packName, value ?? ""); PlayerPrefs.Save(); }
    }

    public static string LastHost
    {
        get => PlayerPrefs.GetString(K_lastHost, "127.0.0.1:7777");
        set { PlayerPrefs.SetString(K_lastHost, value ?? ""); PlayerPrefs.Save(); }
    }

    /// <summary>玩家昵称（连接前由连接页输入，HELLO 时上行；服务器负责重名校验）</summary>
    public static string PlayerName
    {
        get => PlayerPrefs.GetString(K_playerName, "");
        set { PlayerPrefs.SetString(K_playerName, (value ?? "").Trim()); PlayerPrefs.Save(); }
    }

    public static bool FirstRun
    {
        get => PlayerPrefs.GetInt(K_firstRun, 1) == 1;
        set { PlayerPrefs.SetInt(K_firstRun, value ? 1 : 0); PlayerPrefs.Save(); }
    }

    /// <summary>
    /// 一次性迁移：v1 的默认是「无边框全屏 + 桌面分辨率」，在 DPI 缩放的机器上会错位。
    /// 这里把旧的显示设置清掉，回落到窗口化 1600×900。
    /// </summary>
    public static void MigrateOnce()
    {
        int v = PlayerPrefs.GetInt(K_uiVersion, 0);
        if (v >= 2) return;

        PlayerPrefs.DeleteKey(K_resW);
        PlayerPrefs.DeleteKey(K_resH);
        PlayerPrefs.SetInt(K_fullscreen, 0);
        PlayerPrefs.SetInt(K_uiVersion, 2);
        PlayerPrefs.Save();
        Debug.Log("[ClientSettings] 已迁移显示设置到 v2（窗口化 1600×900）");
    }

    /// <summary>把音量设置写进实际音频系统</summary>
    public static void ApplyAudio()
    {
        AudioListener.volume = MasterVolume;

        var music = MusicDirector.Instance;
        if (music != null) music.masterVolume = MusicVolume;

        Sfx.masterVolume = SfxVolume;
    }
}
