using UnityEngine;

/// <summary>
/// 动态音乐，两种模式（按资源包里有什么自动选）：
///
/// 1) 叠层模式（默认 / 霓虹包）：5 条 stem 同时播放、始终对齐（PlayScheduled 同一时刻起播），
///    靠每帧改音量做「叠层」，而不是切歌 —— 任何时候都不会有接缝。
///      pad   铺底和弦      始终
///      bass  低音          始终
///      perc  鼓组          始终，随战斗强度微调
///      arp   琶音          有交火时淡入（NotifyHit / Pulse）
///      tense 紧张层        残血、崩塌中淡入
///
/// 2) 曲目模式（卡通包等带 music_track_N.ogg 的包）：整首成品歌顺序轮播、交叉淡化。
///    成品歌拆成 5 条分频 stem 会把音质拆碎，所以整首放；动态交给音量与低通滤波
///    （交火抬音量、危险时把高频压掉）。
///
/// 音频文件由 _music_gen.py 离线合成到 Assets/Resources/Audio/。
/// 按 M 静音（复用 Sfx.muted，PlayerHUD 里切换）。
/// </summary>
public class MusicDirector : MonoBehaviour
{
    public static MusicDirector Instance { get; private set; }

    [Header("总音量")]
    [Range(0f, 1f)] public float masterVolume = 0.55f;

    [Header("各层基础音量（叠层模式）")]
    public float padVolume = 0.55f;
    public float bassVolume = 0.50f;
    public float percVolume = 0.40f;
    public float arpVolume = 0.40f;
    public float tenseVolume = 0.44f;

    [Header("曲目模式")]
    [Tooltip("整首歌的基础音量")]
    public float trackVolume = 0.62f;
    [Tooltip("两首歌之间交叉淡化多少秒")]
    public float crossFadeSeconds = 1.8f;

    [Header("动态")]
    [Tooltip("交火能量每秒衰减多少")]
    public float actionDecay = 0.6f;
    [Tooltip("音量跟随速度（每秒）")]
    public float volumeFollow = 2.2f;
    [Tooltip("残血阈值：血量低于它开始进紧张层")]
    public float dangerHealthRatio = 0.5f;

    AudioSource pad, bass, arp, perc, tense, stinger;
    Health playerHealth;
    MapCollapse collapse;
    GameManager gm;

    // ---- 曲目模式状态 ----
    bool trackMode;
    readonly System.Collections.Generic.List<AudioClip> tracks = new System.Collections.Generic.List<AudioClip>();
    readonly AudioSource[] trk = new AudioSource[2];
    readonly AudioLowPassFilter[] trkLpf = new AudioLowPassFilter[2];
    int trkCur;          // 当前在播的是哪个源
    int trackIdx = -1;   // 当前第几首（可超过 tracks.Count，按模取）
    float crossT = -1f;  // <0 = 没在切歌

    float action;      // 交火能量 0..1
    float danger;      // 危险度 0..1
    float duck = 1f;   // 结算 / 静音时压低
    bool wasWarning;
    bool stingerPlayed;
    float heartbeatTimer;
    float refreshTimer;

    public float ActionLevel { get { return action; } }
    public float DangerLevel { get { return danger; } }

    void Awake()
    {
        Instance = this;
    }

    void Start()
    {
        // 没有 AudioListener 的话，音乐和音效一起哑，先补一个
        Sfx.EnsureAudioListener();
        BuildSources();
        RefreshRefs();
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    // ------------------------------------------------------------------ 建源
    void BuildSources()
    {
        stinger = gameObject.AddComponent<AudioSource>();
        stinger.playOnAwake = false;
        stinger.loop = false;
        stinger.spatialBlend = 0f;
        stinger.volume = 0.85f;

        if (TryBuildTracks()) return;

        pad = MakeLoop("music_pad", padVolume);
        bass = MakeLoop("music_bass", bassVolume);
        perc = MakeLoop("music_perc", percVolume);
        arp = MakeLoop("music_arp", arpVolume);
        tense = MakeLoop("music_tense", tenseVolume);

        // 同一时刻起播：5 条 stem 的小节线永远对齐，循环长度都是 4 小节的整数倍
        double startAt = AudioSettings.dspTime + 0.25;
        PlayAt(pad, startAt);
        PlayAt(bass, startAt);
        PlayAt(perc, startAt);
        PlayAt(arp, startAt);
        PlayAt(tense, startAt);
    }

    /// <summary>资源包里带了 music_track_N 就走曲目模式；返回 false = 没有，走叠层模式</summary>
    bool TryBuildTracks()
    {
        var names = new System.Collections.Generic.List<string>();
        foreach (var n in RemoteAssets.ClipNames)
            if (!string.IsNullOrEmpty(n) && n.StartsWith("music_track_", System.StringComparison.OrdinalIgnoreCase))
                names.Add(n);
        if (names.Count == 0) return false;

        // 按名字里的序号排（字符串排序会把 _10 排到 _2 前面）
        names.Sort((a, b) => TrackOrder(a).CompareTo(TrackOrder(b)));

        foreach (var n in names)
        {
            var c = RemoteAssets.Clip(n);
            if (c != null) tracks.Add(c);
        }
        if (tracks.Count == 0) return false;

        for (int i = 0; i < trk.Length; i++)
        {
            // 每个源一个独立子物体：AudioLowPassFilter 一个 GameObject 只能挂一个，
            // 两个源共用一个物体会互相串滤波，还会让 stinger 也被滤掉
            var go = new GameObject("MusicTrack_" + i);
            go.transform.SetParent(transform, false);

            trk[i] = go.AddComponent<AudioSource>();
            trk[i].playOnAwake = false;
            trk[i].loop = false;
            trk[i].spatialBlend = 0f;
            trk[i].dopplerLevel = 0f;
            trk[i].volume = 0f;

            trkLpf[i] = go.AddComponent<AudioLowPassFilter>();
            trkLpf[i].cutoffFrequency = 22000f;
        }

        trackMode = true;
        StartTrack(0, 0);
        trkCur = 0;
        Debug.Log($"[MusicDirector] 曲目模式：{tracks.Count} 首歌轮播");
        return true;
    }

    static int TrackOrder(string name)
    {
        int v;
        return int.TryParse(name.Substring("music_track_".Length), out v) ? v : int.MaxValue;
    }

    void StartTrack(int src, int idx)
    {
        var clip = tracks[((idx % tracks.Count) + tracks.Count) % tracks.Count];
        trk[src].clip = clip;
        trk[src].volume = 0f;
        trk[src].Play();
    }

    AudioSource MakeLoop(string resource, float volume)
    {
        var clip = RemoteAssets.Clip(resource);
        var src = gameObject.AddComponent<AudioSource>();
        src.playOnAwake = false;
        src.loop = true;
        src.spatialBlend = 0f;
        src.dopplerLevel = 0f;
        src.volume = 0f;
        src.clip = clip;
        if (clip == null)
        {
            Debug.LogWarning("[MusicDirector] 缺少音频 Resources/Audio/" + resource + "（跑一次 _music_gen.py）");
        }
        return src;
    }

    static void PlayAt(AudioSource src, double dspTime)
    {
        if (src == null || src.clip == null) return;
        src.PlayScheduled(dspTime);
    }

    void RefreshRefs()
    {
        if (playerHealth == null)
        {
            var all = Object.FindObjectsByType<Health>(FindObjectsSortMode.None);
            foreach (var h in all)
                if (h != null && h.isPlayer) { playerHealth = h; break; }
        }
        if (collapse == null) collapse = MapCollapse.Instance;
        if (collapse == null) collapse = Object.FindAnyObjectByType<MapCollapse>();
        if (gm == null) gm = Object.FindAnyObjectByType<GameManager>();
    }

    // ------------------------------------------------------------------ 每帧
    void Update()
    {
        float dt = Time.unscaledDeltaTime;

        refreshTimer -= dt;
        if (refreshTimer <= 0f)
        {
            refreshTimer = 1f;
            RefreshRefs();
        }

        action = Mathf.Max(0f, action - actionDecay * dt);

        // 危险度：残血 + 崩塌推进 + 预警
        float target = 0f;
        if (playerHealth != null && playerHealth.maxHealth > 0.001f && playerHealth.currentHealth > 0f)
        {
            float ratio = playerHealth.currentHealth / playerHealth.maxHealth;
            target += Mathf.Clamp01((dangerHealthRatio - ratio) / Mathf.Max(0.01f, dangerHealthRatio)) * 0.75f;
        }
        if (collapse != null)
        {
            if (collapse.running) target += Mathf.Clamp01(1f - collapse.AliveRatio) * 0.5f;
            if (collapse.warning) target += 0.25f;
        }
        danger = Mathf.MoveTowards(danger, Mathf.Clamp01(target), dt * 0.8f);

        // 崩塌预警响一次警报，顺带把紧张层顶起来
        if (collapse != null)
        {
            if (collapse.warning && !wasWarning)
            {
                Vector3 warnAt = playerHealth != null ? playerHealth.transform.position : Vector3.zero;
                Sfx.PlayWarn(warnAt);
                action = Mathf.Max(action, 0.55f);
            }
            wasWarning = collapse.warning;
        }

        // 残血心跳
        if (playerHealth != null && playerHealth.currentHealth > 0f &&
            playerHealth.currentHealth / Mathf.Max(1f, playerHealth.maxHealth) < 0.25f)
        {
            heartbeatTimer -= dt;
            if (heartbeatTimer <= 0f)
            {
                heartbeatTimer = 1.15f;
                Sfx.PlayHeartbeat(0.85f);
            }
        }
        else heartbeatTimer = 0f;

        // 结算：放一条短句并把音乐压下去
        if (gm != null && gm.matchOver && !stingerPlayed)
        {
            stingerPlayed = true;
            PlayStinger(gm.playerWon);
        }

        float mute = Sfx.muted ? 0f : 1f;
        float duckTarget = stingerPlayed ? 0.35f : 1f;
        duck = Mathf.MoveTowards(duck, duckTarget, dt * 0.8f);

        float g = masterVolume * mute * duck;
        if (trackMode) UpdateTracks(dt, g);
        else
        {
            Apply(pad, padVolume * g, dt);
            Apply(bass, bassVolume * g, dt);
            Apply(perc, percVolume * (0.78f + 0.22f * Mathf.Max(action, danger)) * g, dt);
            Apply(arp, arpVolume * (0.15f + 0.85f * action) * g, dt);
            Apply(tense, tenseVolume * (0.10f + 0.90f * danger) * g, dt);
        }
    }

    /// <summary>
    /// 换了资源包之后重建音源（本地包加载完成 / 切回内置时由 PackRuntime 调）。
    ///
    /// 走的是和 Start 完全相同的 BuildSources，所以「有 music_track_N 就整曲轮播、
    /// 否则 5 条 stem 叠层」的判断不用重写一遍。只动音频：渲染、材质、时间都不碰。
    /// </summary>
    public void ReloadFromPack()
    {
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            var c = transform.GetChild(i);
            if (c != null && c.name.StartsWith("MusicTrack_", System.StringComparison.Ordinal))
                Destroy(c.gameObject);
        }

        StopAndDestroy(pad);
        StopAndDestroy(bass);
        StopAndDestroy(arp);
        StopAndDestroy(perc);
        StopAndDestroy(tense);
        StopAndDestroy(stinger);

        pad = bass = arp = perc = tense = stinger = null;
        trk[0] = null; trk[1] = null;
        trkLpf[0] = null; trkLpf[1] = null;

        tracks.Clear();
        trackMode = false;
        trkCur = 0;
        trackIdx = -1;
        crossT = -1f;

        BuildSources();
        Debug.Log("[MusicDirector] 已按当前资源包重建音源（" + (trackMode ? "曲目模式" : "叠层模式") + "）");
    }

    static void StopAndDestroy(AudioSource src)
    {
        if (src == null) return;
        src.Stop();
        Destroy(src);
    }

    /// <summary>曲目模式：顺序轮播 + 交叉淡化；交火抬音量，危险时低通把高频压掉</summary>
    void UpdateTracks(float dt, float g)
    {
        // 整首歌没有「紧张层」可叠，用低通营造压迫感（danger 平方，残血时才明显）
        float cutoff = Mathf.Lerp(22000f, 2600f, danger * danger);
        for (int i = 0; i < trkLpf.Length; i++)
            if (trkLpf[i] != null) trkLpf[i].cutoffFrequency = cutoff;

        float target = Mathf.Clamp01(trackVolume * g * (1f + 0.18f * action));

        var cur = trk[trkCur];
        if (cur == null || cur.clip == null) return;

        bool ending = cur.clip.length - cur.time <= crossFadeSeconds;
        bool stopped = !cur.isPlaying && crossT < 0f;      // 兜底：异常停了就直接切
        if (crossT < 0f && (ending || stopped))
        {
            trackIdx++;
            StartTrack(1 - trkCur, trackIdx);
            crossT = 0f;
        }

        if (crossT >= 0f)
        {
            crossT += dt;
            float k = Mathf.Clamp01(crossT / Mathf.Max(0.05f, crossFadeSeconds));
            int other = 1 - trkCur;
            trk[other].volume = k * target;
            cur.volume = (1f - k) * target;
            if (k >= 1f)
            {
                cur.Stop();
                trkCur = other;
                crossT = -1f;
            }
        }
        else
        {
            cur.volume = Mathf.MoveTowards(cur.volume, target, dt * volumeFollow * 2f);
        }
    }

    void Apply(AudioSource src, float target, float dt)
    {
        if (src == null) return;
        src.volume = Mathf.MoveTowards(src.volume, Mathf.Clamp01(target), dt * volumeFollow * 2f);
    }

    // ------------------------------------------------------------------ 对外
    /// <summary>交火能量：击中、下砸、被击中都调它，琶音层会顶上来</summary>
    public static void Pulse(float amount = 0.35f)
    {
        if (Instance == null) return;
        Instance.action = Mathf.Clamp01(Instance.action + amount);
    }

    public void PlayStinger(bool win)
    {
        var clip = RemoteAssets.Clip(win ? "stinger_win" : "stinger_lose");
        if (clip == null || stinger == null) return;
        stinger.clip = clip;
        stinger.volume = Sfx.muted ? 0f : 0.9f * Mathf.Clamp01(masterVolume + 0.4f);
        stinger.Play();
    }

    /// <summary>老场景没有 MusicDirector 时由表现层兜底创建</summary>
    public static MusicDirector Ensure()
    {
        if (Instance != null) return Instance;
        var existing = Object.FindAnyObjectByType<MusicDirector>();
        if (existing != null) { Instance = existing; return existing; }
        var go = new GameObject("MusicDirector");
        return go.AddComponent<MusicDirector>();
    }
}
