using UnityEngine;

/// <summary>
/// 音效：资源包里带了 sfx_*.wav 就用资源包的（卡通包/其他主题包可以整套换音色），
/// 没有才用代码现场合成（正弦 + 噪声 + 包络）—— 所以工程里不出现音频文件也能响。
///
/// 资源包里的音效名：sfx_impact / sfx_slam / sfx_shatter / sfx_jump / sfx_dash /
///                   sfx_warn / sfx_heartbeat / sfx_pickup / sfx_levelup / sfx_cardpick
///
/// 播放走 8 路 AudioSource 池，3D 定位（Linear，6 m 起衰减、55 m 静音）。
/// 按 M 静音（PlayerHUD 里处理），Sfx.masterVolume 是总音量。
/// </summary>
public static class Sfx
{
    public static bool muted = false;
    public static float masterVolume = 0.85f;

    const int Rate = 44100;
    const int VoiceCount = 8;

    static AudioClip impactClip;
    static AudioClip slamClip;
    static AudioClip shatterClip;
    static AudioClip jumpClip;
    static AudioClip dashClip;
    static AudioClip warnClip;
    static AudioClip heartbeatClip;
    static AudioClip pickupClip;
    static AudioClip levelUpClip;
    static AudioClip cardPickClip;

    static AudioSource[] pool;
    static AudioSource uiSource;
    static int poolCursor;
    static Transform poolRoot;
    static bool listenerChecked;

    // ------------------------------------------------------------------ 资源包
    /// <summary>当前音效缓存对应的是哪个资源包。换了包就得把缓存清掉重取 ——
    /// 否则切了资源包还在放上一个包的音效（缓存命中时不会再查 RemoteAssets）。</summary>
    static string cachedPack;

    static void SyncPack()
    {
        if (RemoteAssets.LoadedPack == cachedPack) return;
        cachedPack = RemoteAssets.LoadedPack;
        packClipLogged = false;
        impactClip = slamClip = shatterClip = jumpClip = dashClip = null;
        warnClip = heartbeatClip = pickupClip = levelUpClip = cardPickClip = null;
    }

    static bool packClipLogged;

    /// <summary>从资源包取音效；第一次取到时打一条日志，方便确认"到底在放哪一套"</summary>
    static AudioClip PackClip(string name)
    {
        var c = RemoteAssets.Clip(name);
        if (c != null && !packClipLogged)
        {
            packClipLogged = true;
            Debug.Log($"[Sfx] 音效来自资源包 {RemoteAssets.LoadedPack}（首条 {name}）");
        }
        return c;
    }

    // ------------------------------------------------------------------ 对外
    public static void PlayImpact(Vector3 pos, float strength01)
    {
        strength01 = Mathf.Clamp01(strength01);
        float vol = 0.32f + 0.52f * strength01;
        float pitch = Random.Range(0.94f, 1.08f) * (1f - 0.20f * strength01);
        PlayAt(GetImpact(), pos, vol, pitch);
    }

    public static void PlaySlam(Vector3 pos, float strength01)
    {
        strength01 = Mathf.Clamp01(strength01);
        float vol = 0.45f + 0.45f * strength01;
        float pitch = Random.Range(0.90f, 1.02f) * (1f - 0.16f * strength01);
        PlayAt(GetSlam(), pos, vol, pitch);
    }

    public static void PlayShatter(Vector3 pos, float strength01)
    {
        strength01 = Mathf.Clamp01(strength01);
        PlayAt(GetShatter(), pos, 0.55f + 0.35f * strength01, Random.Range(0.92f, 1.06f));
    }

    /// <summary>起跳：短促上扬的「咻」</summary>
    public static void PlayJump(Vector3 pos, float strength01 = 0.5f)
    {
        strength01 = Mathf.Clamp01(strength01);
        PlayAt(GetJump(), pos, 0.30f + 0.18f * strength01, Random.Range(0.96f, 1.08f));
    }

    /// <summary>冲刺：气流「唰」，强度决定音高</summary>
    public static void PlayDash(Vector3 pos, float strength01 = 1f)
    {
        strength01 = Mathf.Clamp01(strength01);
        PlayAt(GetDash(), pos, 0.42f + 0.30f * strength01, Random.Range(0.92f, 1.05f));
    }

    /// <summary>崩塌预警：两声下行警报（位置给玩家附近即可）</summary>
    public static void PlayWarn(Vector3 pos)
    {
        PlayAt(GetWarn(), pos, 0.55f, 1f);
    }

    /// <summary>残血心跳：2D 播放，不吃 3D 衰减</summary>
    public static void PlayHeartbeat(float volume01 = 0.8f)
    {
        Play2D(GetHeartbeat(), 0.45f + 0.35f * Mathf.Clamp01(volume01), 1f);
    }

    // ------------------------------------------------------------------ 肉鸽
    /// <summary>吃经验点：清脆的上扬小铃（大经验点更亮、音高更高）</summary>
    public static void PlayPickup(Vector3 pos, float strength01 = 0.5f)
    {
        strength01 = Mathf.Clamp01(strength01);
        PlayAt(GetPickup(), pos, 0.20f + 0.26f * strength01,
               Random.Range(0.98f, 1.06f) * (0.94f + 0.20f * strength01));
    }

    /// <summary>升级：三音上行琶音；等级越高整体越高（2D 播放，保证一定听得见）</summary>
    public static void PlayLevelUp(int level = 1)
    {
        float pitch = Mathf.Clamp(1f + (level - 1) * 0.015f, 0.9f, 1.5f);
        Play2D(GetLevelUp(), 0.55f, pitch);
    }

    /// <summary>选中强化卡：轻快的一记「叮」</summary>
    public static void PlayCardPick()
    {
        Play2D(GetCardPick(), 0.5f, Random.Range(0.99f, 1.04f));
    }

    // ------------------------------------------------------------------ 播放
    static void PlayAt(AudioClip clip, Vector3 pos, float volume, float pitch)
    {
        if (muted || clip == null) return;
        float v = Mathf.Clamp01(volume * Mathf.Clamp01(masterVolume));
        if (v <= 0.002f) return;

        EnsureListener();
        AudioSource src = NextVoice();
        if (src == null) return;

        src.transform.position = pos;
        src.clip = clip;
        src.volume = v;
        src.pitch = Mathf.Clamp(pitch, 0.5f, 2f);
        src.Play();
    }

    /// <summary>2D 播放（心跳这类不吃距离衰减的）</summary>
    static void Play2D(AudioClip clip, float volume, float pitch)
    {
        if (muted || clip == null) return;
        float v = Mathf.Clamp01(volume * Mathf.Clamp01(masterVolume));
        if (v <= 0.002f) return;

        EnsureListener();
        if (uiSource == null)
        {
            var go = new GameObject("Sfx_2D");
            uiSource = go.AddComponent<AudioSource>();
            uiSource.playOnAwake = false;
            uiSource.spatialBlend = 0f;
            uiSource.dopplerLevel = 0f;
        }
        uiSource.clip = clip;
        uiSource.volume = v;
        uiSource.pitch = Mathf.Clamp(pitch, 0.5f, 2f);
        uiSource.Play();
    }

    /// <summary>给外部（音乐层）用：确保场上有一个 AudioListener，否则全是哑的</summary>
    public static void EnsureAudioListener() { EnsureListener(); }

    static void EnsureListener()
    {
        if (listenerChecked) return;
        listenerChecked = true;

        if (Object.FindAnyObjectByType<AudioListener>() != null) return;

        // Demo 里相机可能是一键生成出来的，不带 AudioListener —— 那样整场都是哑的
        Camera cam = Camera.main;
        if (cam != null) cam.gameObject.AddComponent<AudioListener>();
        else Debug.LogWarning("[Sfx] 场上没有 AudioListener，也没有 Main Camera，音效不会出声。");
    }

    static AudioSource NextVoice()
    {
        if (pool == null || pool.Length == 0 || pool[0] == null || poolRoot == null)
            BuildPool();

        if (pool == null || pool.Length == 0) return null;
        AudioSource src = pool[poolCursor];
        poolCursor = (poolCursor + 1) % pool.Length;
        return src;
    }

    static void BuildPool()
    {
        if (poolRoot == null)
            poolRoot = new GameObject("Sfx_Root").transform;

        pool = new AudioSource[VoiceCount];
        for (int i = 0; i < VoiceCount; i++)
        {
            var go = new GameObject("Sfx_Voice_" + i);
            go.transform.SetParent(poolRoot, false);

            var src = go.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.spatialBlend = 1f;                       // 全 3D
            src.rolloffMode = AudioRolloffMode.Linear;
            src.minDistance = 6f;
            src.maxDistance = 55f;
            src.dopplerLevel = 0f;
            src.bypassReverbZones = true;
            pool[i] = src;
        }
        poolCursor = 0;
    }

    // ------------------------------------------------------------------ 合成
    static AudioClip GetImpact()
    {
        SyncPack();
        if (impactClip != null) return impactClip;

        
        // 资源包里带了这条音效就用它，没有才用代码合成
        var packed = PackClip("sfx_impact");
        if (packed != null) return impactClip = packed;
        const float dur = 0.20f;
        int n = Mathf.RoundToInt(Rate * dur);
        var data = new float[n];
        var rnd = new System.Random(20261211);

        float lp = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)Rate;

            // 低频「咚」：90 Hz 迅速衰减
            float body = Mathf.Sin(2f * Mathf.PI * 92f * t) * Mathf.Exp(-t * 24f) * 0.75f;

            // 噪声「啪」：一阶低通把刺耳的高频压掉
            float noise = (float)(rnd.NextDouble() * 2.0 - 1.0);
            lp += (noise - lp) * 0.35f;
            float click = lp * Mathf.Exp(-t * 42f) * 0.95f;

            data[i] = Mathf.Clamp(body * 0.8f + click, -1f, 1f);
        }
        FadeIn(data, 24);

        impactClip = BuildClip("Sfx_Impact", data);
        return impactClip;
    }

    static AudioClip GetSlam()
    {
        SyncPack();
        if (slamClip != null) return slamClip;

        
        // 资源包里带了这条音效就用它，没有才用代码合成
        var packed = PackClip("sfx_slam");
        if (packed != null) return slamClip = packed;
        const float dur = 0.50f;
        int n = Mathf.RoundToInt(Rate * dur);
        var data = new float[n];
        var rnd = new System.Random(20261212);

        float phase = 0f;
        float lp = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)Rate;
            float k = t / dur;

            // 150 Hz → 45 Hz 下滑，像一记砸进地里的闷响
            float f = Mathf.Lerp(150f, 45f, Mathf.Clamp01(k));
            phase += 2f * Mathf.PI * f / Rate;
            float body = Mathf.Sin(phase) * Mathf.Exp(-t * 6.5f);

            float noise = (float)(rnd.NextDouble() * 2.0 - 1.0);
            lp += (noise - lp) * 0.22f;
            float burst = lp * Mathf.Exp(-t * 18f) * 0.65f;

            float tail = Mathf.Sin(phase * 0.5f) * Mathf.Exp(-t * 2.6f) * 0.22f;

            data[i] = Mathf.Clamp(body * 0.85f + burst + tail, -1f, 1f);
        }
        FadeIn(data, 32);

        slamClip = BuildClip("Sfx_Slam", data);
        return slamClip;
    }

    static AudioClip GetShatter()
    {
        SyncPack();
        if (shatterClip != null) return shatterClip;

        
        // 资源包里带了这条音效就用它，没有才用代码合成
        var packed = PackClip("sfx_shatter");
        if (packed != null) return shatterClip = packed;
        const float dur = 0.55f;
        int n = Mathf.RoundToInt(Rate * dur);
        var data = new float[n];
        var rnd = new System.Random(20261213);

        // 主体：高通噪声爆（噪声 - 低通噪声）
        int pingCount = 7;
        var pingStart = new int[pingCount];
        var pingFreq = new float[pingCount];
        var pingGain = new float[pingCount];
        for (int p = 0; p < pingCount; p++)
        {
            pingStart[p] = rnd.Next(0, Mathf.RoundToInt(Rate * 0.30f));
            pingFreq[p] = 900f + (float)rnd.NextDouble() * 2300f;
            pingGain[p] = 0.18f + (float)rnd.NextDouble() * 0.22f;
        }

        float lp = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)Rate;

            float noise = (float)(rnd.NextDouble() * 2.0 - 1.0);
            lp += (noise - lp) * 0.12f;
            float hp = noise - lp;
            float body = hp * Mathf.Exp(-t * 9f) * 0.55f;

            float pings = 0f;
            for (int p = 0; p < pingCount; p++)
            {
                if (i < pingStart[p]) continue;
                float pt = (i - pingStart[p]) / (float)Rate;
                pings += Mathf.Sin(2f * Mathf.PI * pingFreq[p] * pt)
                         * Mathf.Exp(-pt * 70f) * pingGain[p];
            }

            data[i] = Mathf.Clamp(body + pings, -1f, 1f);
        }
        FadeIn(data, 24);

        shatterClip = BuildClip("Sfx_Shatter", data);
        return shatterClip;
    }

    static AudioClip GetJump()
    {
        SyncPack();
        if (jumpClip != null) return jumpClip;

        
        // 资源包里带了这条音效就用它，没有才用代码合成
        var packed = PackClip("sfx_jump");
        if (packed != null) return jumpClip = packed;
        const float dur = 0.22f;
        int n = Mathf.RoundToInt(Rate * dur);
        var data = new float[n];
        var rnd = new System.Random(20261220);

        float phase = 0f;
        float lp = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)Rate;
            float k = Mathf.Clamp01(t / dur);

            // 320 → 640 Hz 上扬：起跳的「咻」
            float f = Mathf.Lerp(320f, 640f, k) * Mathf.Lerp(1f, 0.88f, k);
            phase += 2f * Mathf.PI * f / Rate;
            float body = Mathf.Sin(phase) * Mathf.Exp(-t * 16f) * 0.55f;

            float noise = (float)(rnd.NextDouble() * 2.0 - 1.0);
            lp += (noise - lp) * 0.28f;
            float air = lp * Mathf.Exp(-t * 30f) * 0.5f;

            data[i] = Mathf.Clamp(body + air, -1f, 1f);
        }
        FadeIn(data, 24);

        jumpClip = BuildClip("Sfx_Jump", data);
        return jumpClip;
    }

    static AudioClip GetDash()
    {
        SyncPack();
        if (dashClip != null) return dashClip;

        
        // 资源包里带了这条音效就用它，没有才用代码合成
        var packed = PackClip("sfx_dash");
        if (packed != null) return dashClip = packed;
        const float dur = 0.36f;
        int n = Mathf.RoundToInt(Rate * dur);
        var data = new float[n];
        var rnd = new System.Random(20261221);

        float lp = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)Rate;
            float k = Mathf.Clamp01(t / dur);

            // 截止频率先开后合：一段「唰」的气流
            float cutoff = Mathf.Lerp(0.04f, 0.55f, Mathf.Sin(k * Mathf.PI));
            float noise = (float)(rnd.NextDouble() * 2.0 - 1.0);
            lp += (noise - lp) * cutoff;

            float env = Mathf.Pow(Mathf.Sin(k * Mathf.PI), 0.7f);
            float body = lp * env * 1.15f;
            float sub = Mathf.Sin(2f * Mathf.PI * 72f * t) * Mathf.Exp(-t * 11f) * 0.28f;

            data[i] = Mathf.Clamp(body + sub, -1f, 1f);
        }
        FadeIn(data, 24);

        dashClip = BuildClip("Sfx_Dash", data);
        return dashClip;
    }

    static AudioClip GetWarn()
    {
        SyncPack();
        if (warnClip != null) return warnClip;

        
        // 资源包里带了这条音效就用它，没有才用代码合成
        var packed = PackClip("sfx_warn");
        if (packed != null) return warnClip = packed;
        const float dur = 0.62f;
        int n = Mathf.RoundToInt(Rate * dur);
        var data = new float[n];
        var rnd = new System.Random(20261222);

        // 两声下行警报：760 Hz → 540 Hz
        float[] beepStart = { 0.02f, 0.30f };
        float[] beepFreq = { 760f, 540f };
        float lp = 0f;

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)Rate;
            float s = 0f;

            for (int b = 0; b < beepStart.Length; b++)
            {
                float bt = t - beepStart[b];
                if (bt < 0f || bt > 0.22f) continue;
                float env = Mathf.Min(1f, bt / 0.006f) * Mathf.Exp(-bt * 9f);
                // 方波味道：正弦 + 三次谐波
                s += (Mathf.Sin(2f * Mathf.PI * beepFreq[b] * bt)
                      + 0.35f * Mathf.Sin(2f * Mathf.PI * beepFreq[b] * 3f * bt)) * env * 0.32f;
            }

            float noise = (float)(rnd.NextDouble() * 2.0 - 1.0);
            lp += (noise - lp) * 0.06f;
            float rumble = lp * Mathf.Clamp01(1f - t / dur) * 0.5f;

            data[i] = Mathf.Clamp(s + rumble, -1f, 1f);
        }
        FadeIn(data, 24);

        warnClip = BuildClip("Sfx_Warn", data);
        return warnClip;
    }

    static AudioClip GetHeartbeat()
    {
        SyncPack();
        if (heartbeatClip != null) return heartbeatClip;

        
        // 资源包里带了这条音效就用它，没有才用代码合成
        var packed = PackClip("sfx_heartbeat");
        if (packed != null) return heartbeatClip = packed;
        const float dur = 0.62f;
        int n = Mathf.RoundToInt(Rate * dur);
        var data = new float[n];

        float[] beats = { 0f, 0.19f };
        float lp = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)Rate;
            float s = 0f;
            for (int b = 0; b < beats.Length; b++)
            {
                float bt = t - beats[b];
                if (bt < 0f) continue;
                float f = Mathf.Lerp(62f, 44f, Mathf.Clamp01(bt / 0.25f));
                s += Mathf.Sin(2f * Mathf.PI * f * bt) * Mathf.Exp(-bt * 16f) * (b == 0 ? 0.9f : 0.62f);
            }
            // 一阶低通去掉齿感
            lp += (s - lp) * 0.35f;
            data[i] = Mathf.Clamp(lp, -1f, 1f);
        }
        FadeIn(data, 16);

        heartbeatClip = BuildClip("Sfx_Heartbeat", data);
        return heartbeatClip;
    }

    static AudioClip GetPickup()
    {
        SyncPack();
        if (pickupClip != null) return pickupClip;

        
        // 资源包里带了这条音效就用它，没有才用代码合成
        var packed = PackClip("sfx_pickup");
        if (packed != null) return pickupClip = packed;
        const float dur = 0.17f;
        int n = Mathf.RoundToInt(Rate * dur);
        var data = new float[n];
        var rnd = new System.Random(20261231);

        float lp = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)Rate;

            // 两个纯音（1046 + 1568 Hz）快速衰减，像玻璃小铃
            float a = Mathf.Sin(2f * Mathf.PI * 1046f * t) * Mathf.Exp(-t * 26f);
            float b = Mathf.Sin(2f * Mathf.PI * 1568f * t) * Mathf.Exp(-t * 34f) * 0.55f;

            // 起音一点点噪声，避免"电子哔"
            float noise = (float)(rnd.NextDouble() * 2.0 - 1.0);
            lp += (noise - lp) * 0.5f;
            float tick = lp * Mathf.Exp(-t * 120f) * 0.4f;

            data[i] = Mathf.Clamp((a + b) * 0.42f + tick, -1f, 1f);
        }
        FadeIn(data, 20);

        pickupClip = BuildClip("Sfx_Pickup", data);
        return pickupClip;
    }

    static AudioClip GetLevelUp()
    {
        SyncPack();
        if (levelUpClip != null) return levelUpClip;

        
        // 资源包里带了这条音效就用它，没有才用代码合成
        var packed = PackClip("sfx_levelup");
        if (packed != null) return levelUpClip = packed;
        const float dur = 0.80f;
        int n = Mathf.RoundToInt(Rate * dur);
        var data = new float[n];

        // C5 → E5 → G5 → C6 上行，每音错开 0.11 s
        float[] notes = { 523.25f, 659.25f, 783.99f, 1046.5f };
        float[] starts = { 0f, 0.11f, 0.22f, 0.33f };

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)Rate;
            float s = 0f;

            for (int k = 0; k < notes.Length; k++)
            {
                float bt = t - starts[k];
                if (bt < 0f) continue;

                float env = Mathf.Min(1f, bt / 0.008f) * Mathf.Exp(-bt * 5.5f);
                s += Mathf.Sin(2f * Mathf.PI * notes[k] * bt) * env * (0.30f - 0.03f * k);
                s += 0.25f * Mathf.Sin(2f * Mathf.PI * notes[k] * 2f * bt) * env * 0.12f;
            }

            // 尾巴加一层空气感
            s += Mathf.Sin(2f * Mathf.PI * 2093f * t) * Mathf.Exp(-t * 3.2f) * 0.05f;

            data[i] = Mathf.Clamp(s, -1f, 1f);
        }
        FadeIn(data, 24);

        levelUpClip = BuildClip("Sfx_LevelUp", data);
        return levelUpClip;
    }

    static AudioClip GetCardPick()
    {
        SyncPack();
        if (cardPickClip != null) return cardPickClip;

        
        // 资源包里带了这条音效就用它，没有才用代码合成
        var packed = PackClip("sfx_cardpick");
        if (packed != null) return cardPickClip = packed;
        const float dur = 0.14f;
        int n = Mathf.RoundToInt(Rate * dur);
        var data = new float[n];
        var rnd = new System.Random(20270101);

        float lp = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)Rate;

            float noise = (float)(rnd.NextDouble() * 2.0 - 1.0);
            lp += (noise - lp) * 0.18f;
            float crack = (noise - lp) * Mathf.Exp(-t * 60f) * 0.55f;

            float tone = Mathf.Sin(2f * Mathf.PI * 1320f * t) * Mathf.Exp(-t * 40f) * 0.35f;

            data[i] = Mathf.Clamp(crack + tone, -1f, 1f);
        }
        FadeIn(data, 16);

        cardPickClip = BuildClip("Sfx_CardPick", data);
        return cardPickClip;
    }

    static void FadeIn(float[] data, int samples)
    {
        int n = Mathf.Min(samples, data.Length);
        for (int i = 0; i < n; i++)
            data[i] *= i / (float)n;
    }

    static AudioClip BuildClip(string name, float[] data)
    {
        var clip = AudioClip.Create(name, data.Length, 1, Rate, false);
        clip.SetData(data, 0);
        return clip;
    }
}
