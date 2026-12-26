using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 大逃杀崩塌。两件事：
///   1) 崩塌节奏逐批可配（每一批的等待时间、块数、预警时长都能单独改）
///   2) 默认「从外圈往里收」：区块按到中心的方格距离分环，先崩最外环，环内随机
///
/// 坑：SetChunks 是编辑器里（生成 Demo 时）调用的，而 queue 是私有字段、不参与序列化，
/// 所以进 Play 时 queue 是空的 —— 那就会「一次都不崩」或崩两下就停。现在 Start 里会自愈：
/// 发现 queue 为空就自己把场上的 Chunk 全找一遍。
/// </summary>
public class MapCollapse : MonoBehaviour
{
    public enum Order { EdgesInward, Random }

    [System.Serializable]
    public class WaveStep
    {
        [Tooltip("这一批开始前等待多少秒（含前一阶段的间隔）")]
        public float delayBefore = 7f;
        [Tooltip("这一批崩多少块")]
        public int chunkCount = 20;
        [Tooltip("这一批的预警时间")]
        public float warnTime = 3f;
    }

    [Header("节奏")]
    public Order order = Order.EdgesInward;
    [Tooltip("开局到第一批的等待（秒）")]
    public float startDelay = 30f;
    [Tooltip("留空则按下面的自动规则生成")]
    public List<WaveStep> waves = new List<WaveStep>();
    [Tooltip("自动模式下总共崩几批")]
    public int autoWaveCount = 13;
    [Tooltip("自动模式下每批崩多少块")]
    public int autoChunksPerWave = 20;
    [Tooltip("自动模式下每批间隔（秒）")]
    public float autoInterval = 7f;
    [Tooltip("自动模式下的预警时间（秒）")]
    public float autoWarnTime = 3f;

    [Header("崩塌表现")]
    public float fallTime = 3.5f;
    public float dropSpeed = 4f;

    [Header("虚空")]
    public float killY = -8f;

    [Header("状态（只读）")]
    public int waveIndex;
    public int aliveChunks;
    public int totalChunks;
    public bool running;
    public bool warning;
    public bool debugLog = true;

    public static MapCollapse Instance { get; private set; }

    /// <summary>某个区块开始崩塌时触发（区块几秒后会被销毁，小地图必须靠这个事件记账）</summary>
    public event System.Action<Chunk> OnChunkCollapsed;

    public float TimeToNextWave => running ? Mathf.Max(0f, nextEventAt - Time.time) : 0f;
    public float AliveRatio => totalChunks > 0 ? (float)aliveChunks / totalChunks : 0f;

    public void SyncClock(bool active,bool warn,float remaining)
    {
        running=active;
        warning=warn;
        nextEventAt=Time.time+Mathf.Max(0,remaining);
    }
    float nextEventAt;
    readonly List<Chunk> queue = new List<Chunk>();
    readonly List<Chunk> allChunks = new List<Chunk>();

    void Awake() { Instance = this; }
    void OnDestroy() { if (Instance == this) Instance = null; }

    // 右键组件菜单：用当前参数重算一批默认节奏
    [ContextMenu("重建默认崩塌节奏")]
    public void RebuildDefaultWaves()
    {
        waves.Clear();
        for (int i = 0; i < autoWaveCount; i++)
            waves.Add(new WaveStep { delayBefore = autoInterval, chunkCount = autoChunksPerWave, warnTime = autoWarnTime });
    }

    public void SetChunks(IEnumerable<Chunk> chunks)
    {
        allChunks.Clear();
        if (chunks != null)
            foreach (var c in chunks)
                if (c != null) allChunks.Add(c);

        BuildQueue();
    }

    void BuildQueue()
    {
        queue.Clear();
        foreach (var c in allChunks) if (c != null) queue.Add(c);

        totalChunks = queue.Count;
        aliveChunks = queue.Count;

        if (order == Order.EdgesInward)
        {
            float cx = (MapGenerator.Cols - 1) * 0.5f;
            float cy = (MapGenerator.Rows - 1) * 0.5f;

            queue.Sort((a, b) =>
            {
                float ra = RingOf(a, cx, cy);
                float rb = RingOf(b, cx, cy);
                return rb.CompareTo(ra);       // 环号大的在前
            });

            // 同环内洗牌，避免一批全砸在同一侧
            int i = 0;
            while (i < queue.Count)
            {
                float ring = RingOf(queue[i], cx, cy);
                int j = i;
                while (j < queue.Count && Mathf.Abs(RingOf(queue[j], cx, cy) - ring) < 0.01f) j++;
                for (int k = j - 1; k > i; k--)
                {
                    int m = Random.Range(i, k + 1);
                    (queue[k], queue[m]) = (queue[m], queue[k]);
                }
                i = j;
            }
        }
        else
        {
            for (int k = queue.Count - 1; k > 0; k--)
            {
                int m = Random.Range(0, k + 1);
                (queue[k], queue[m]) = (queue[m], queue[k]);
            }
        }
    }

    static float RingOf(Chunk c, float cx, float cy)
        => Mathf.Max(Mathf.Abs(c.col - cx), Mathf.Abs(c.row - cy));

    void Start()
    {
        // 自愈：编辑器里塞进来的 list 不进序列化，Play 时会是空的
        if (allChunks.Count == 0)
        {
            var found = Object.FindObjectsByType<Chunk>(FindObjectsSortMode.None);
            SetChunks(found);
            Log("Start: 队列为空，自动收集场上 Chunk = " + allChunks.Count);
        }

        if (waves == null || waves.Count == 0) RebuildDefaultWaves();

        Log(string.Format("Start: 总块数={0} 批数={1} 顺序={2}", totalChunks, waves.Count, order));
        StartCoroutine(RunWaves());
        StartCoroutine(VoidCheck());
    }

    /// <summary>
    /// 换地图后重启崩塌（客户端按服务器 seed 重建地图时调用）：
    /// 停掉旧协程、重收场上所有 Chunk、按当前参数重建批次、重新开跑。
    /// </summary>
    public void Restart()
    {
        StopAllCoroutines();
        queue.Clear();
        allChunks.Clear();

        var found = Object.FindObjectsByType<Chunk>(FindObjectsSortMode.None);
        SetChunks(found);

        if (waves == null || waves.Count == 0) RebuildDefaultWaves();

        waveIndex = 0;
        running = false;
        warning = false;

        Log(string.Format("Restart: 总块数={0} 批数={1}", totalChunks, waves.Count));
        StartCoroutine(RunWaves());
        StartCoroutine(VoidCheck());
    }

    IEnumerator RunWaves()
    {
        running = true;
        nextEventAt = Time.time + startDelay;
        yield return new WaitForSeconds(startDelay);

        int step = 0;
        while (queue.Count > 0)
        {
            // autoWaveCount 是总批数上限：服务器把它下发布里的 waves（effective）。
            // 列表用完后不再无限按 autoChunksPerWave 追加，否则 waves 配置根本截不住。
            if (autoWaveCount > 0 && step >= autoWaveCount) break;

            WaveStep w = step < waves.Count
                ? waves[step]
                : new WaveStep { delayBefore = autoInterval, chunkCount = autoChunksPerWave, warnTime = autoWarnTime };
            step++;

            if (step > 1)
            {
                float rest = Mathf.Max(0.2f, w.delayBefore);
                nextEventAt = Time.time + rest;
                yield return new WaitForSeconds(rest);
            }
            if (queue.Count == 0) break;

            int n = Mathf.Clamp(w.chunkCount, 1, queue.Count);
            var batch = new List<Chunk>(n);
            for (int i = 0; i < n; i++)
            {
                batch.Add(queue[0]);
                queue.RemoveAt(0);
            }

            warning = true;
            nextEventAt = Time.time + w.warnTime;
            foreach (var c in batch) if (c != null) c.Warn(w.warnTime);
            yield return new WaitForSeconds(w.warnTime);

            warning = false;
            int collapsed = 0;
            foreach (var c in batch)
            {
                if (c == null) continue;
                c.Collapse(fallTime, dropSpeed);
                collapsed++;
                OnChunkCollapsed?.Invoke(c);
            }

            waveIndex++;
            aliveChunks = queue.Count;
            Log(string.Format("第 {0} 批: 崩 {1} 块, 剩余 {2}", waveIndex, collapsed, aliveChunks));
        }

        running = false;
        warning = false;
        Log("全部批次完成，剩余 " + aliveChunks);
    }

    IEnumerator VoidCheck()
    {
        var wait = new WaitForSeconds(0.2f);
        while (true)
        {
            yield return wait;
            var all = Object.FindObjectsByType<Health>(FindObjectsSortMode.None);
            foreach (var h in all)
            {
                if (h == null || h.currentHealth <= 0f) continue;
                if (h.transform.position.y < killY) h.TakeDamage(99999f);
            }
        }
    }

    public void CollapseNextBatch()
    {
        if (queue.Count == 0) return;
        int n = Mathf.Min(autoChunksPerWave, queue.Count);
        for (int i = 0; i < n; i++)
        {
            var c = queue[0];
            queue.RemoveAt(0);
            if (c != null)
            {
                c.Collapse(fallTime, dropSpeed);
                OnChunkCollapsed?.Invoke(c);
            }
        }
        aliveChunks = queue.Count;
    }

    void Log(string msg)
    {
        if (!debugLog) return;
        try
        {
            string dir = System.IO.Path.Combine(Application.dataPath, "..", "Logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "collapse_log.txt"),
                System.DateTime.Now.ToString("HH:mm:ss") + "  " + msg + "\n");
        }
        catch { }
    }
}
