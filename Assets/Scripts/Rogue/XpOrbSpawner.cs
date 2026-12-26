using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 经验点刷新器：每 interval 秒在可行走的地面上撒 countPerSpawn 个。
///
/// 落点来源：MapGenerator 的「平地 + 5×5 净空」候选点池（和出生点同源），
/// 再偏移几米、向下打一条射线确认真的踩得到地、且区块没塌没预警。
/// 这样经验点不会挂在虚空上，也不会落在柱子顶或高台边缘。
/// </summary>
public class XpOrbSpawner : MonoBehaviour
{
    [Header("节奏（2026-12-12 晚：整条刷新率 ×5）")]
    [Tooltip("每隔多久撒一次（秒）。0.4 s × 3 个 = 7.5 个/秒")]
    public float interval = 0.4f;
    [Tooltip("每次撒几个")]
    public int countPerSpawn = 3;
    [Tooltip("场上最多同时存在多少个")]
    public int maxOrbs = 260;

    [Header("经验值（偏小，所以数量要够）")]
    public float normalXpMin = 1f;
    public float normalXpMax = 3f;
    [Range(0f, 1f)] public float bigChance = 0.12f;
    public float bigXpMin = 4f;
    public float bigXpMax = 8f;

    [Header("行为")]
    public float orbLifetime = 32f;
    public float magnetRange = 5f;
    [Tooltip("开局先撒一批，避免前 10 秒一个都没有（配合 5 倍刷新已提到 80）")]
    public int initialBurst = 80;

    readonly List<XpOrb> spawned = new List<XpOrb>();
    System.Random rng;
    float timer;

    void Awake()
    {
        rng = new System.Random(System.Environment.TickCount ^ 0x51A7C3);
    }

    void Start()
    {
        // 开局撒一批（地图可能还没准备好就等下一帧）
        timer = 0f;
        for (int i = 0; i < initialBurst; i++) SpawnOne();
    }

    /// <summary>
    /// 换地图后重撒（客户端按服务器 seed 重建地图时调用）：
    /// 先清掉上一张图上撒出来的点，再按新的候选池撒开局那一批。
    /// </summary>
    public void ResetAndSeed()
    {
        for (int i = spawned.Count - 1; i >= 0; i--)
            if (spawned[i] != null) DestroyImmediate(spawned[i].gameObject);
        spawned.Clear();

        for (int i = XpOrb.All.Count - 1; i >= 0; i--)
            if (XpOrb.All[i] != null) DestroyImmediate(XpOrb.All[i].gameObject);
        XpOrb.All.Clear();

        timer = 0f;
        int n = Mathf.Min(initialBurst, maxOrbs);
        for (int i = 0; i < n; i++) SpawnOne();

        Debug.Log($"[XpOrbSpawner] 重置完成：撒了 {spawned.Count} 个点（候选点 {MapGenerator.SpawnCandidateCount}）");
    }

    void Update()
    {
        // 暂停（选卡）时 Time.deltaTime = 0，这里自然停住
        timer -= Time.deltaTime;
        if (timer > 0f) return;
        timer = Mathf.Max(0.2f, interval);

        // 清掉已销毁的引用
        for (int i = spawned.Count - 1; i >= 0; i--)
            if (spawned[i] == null) spawned.RemoveAt(i);

        int room = maxOrbs - spawned.Count;
        int n = Mathf.Min(Mathf.Max(1, countPerSpawn), Mathf.Max(0, room));
        for (int i = 0; i < n; i++) SpawnOne();
    }

    void SpawnOne()
    {
        if (XpOrb.All.Count >= maxOrbs) return;

        Vector3 pos;
        if (!TryPickSpot(out pos)) return;

        bool big = rng.NextDouble() < bigChance;
        float xp = big
            ? Mathf.Lerp(bigXpMin, bigXpMax, (float)rng.NextDouble())
            : Mathf.Lerp(normalXpMin, normalXpMax, (float)rng.NextDouble());

        var go = new GameObject(big ? "XpOrb_Big" : "XpOrb");
        go.transform.position = pos;

        var orb = go.AddComponent<XpOrb>();
        orb.lifetime = orbLifetime;
        orb.magnetRange = magnetRange;
        orb.Init(xp, big);

        spawned.Add(orb);
    }

    /// <summary>在可行走地面上挑一个点（最多试 12 次）</summary>
    bool TryPickSpot(out Vector3 pos)
    {
        pos = Vector3.zero;

        for (int attempt = 0; attempt < 12; attempt++)
        {
            Vector3 basePoint;
            if (!TryGetBasePoint(out basePoint)) return false;

            // 在候选点附近抖一下，避免所有经验点排成网格
            Vector3 q = basePoint + new Vector3(
                (float)(rng.NextDouble() * 2.0 - 1.0) * 3.5f, 0f,
                (float)(rng.NextDouble() * 2.0 - 1.0) * 3.5f);

            // 从高处往下打，找真正的地面
            if (!Physics.Raycast(q + Vector3.up * 6f, Vector3.down, out RaycastHit hit, 16f, ~0, QueryTriggerInteraction.Ignore))
                continue;

            if (hit.normal.y < 0.72f) continue;             // 太斜的地方不刷
            if (hit.point.y > 0.35f) continue;              // 只在"地面层"，不刷到高台/柱顶

            var chunk = hit.collider.GetComponentInParent<Chunk>();
            if (chunk != null && (!chunk.IsAlive || chunk.IsWarning)) continue;

            pos = hit.point + Vector3.up * 0.55f;
            return true;
        }
        return false;
    }

    /// <summary>
    /// 取一个"大概在地面上"的基准点。
    /// 优先用 MapGenerator 的候选池；但那张池子是编辑器里生成地图时填的静态表，
    /// Play 时如果发生域重载就是空的 —— 这时退回"全图随机 + 射线找地"。
    /// </summary>
    bool TryGetBasePoint(out Vector3 p)
    {
        if (MapGenerator.SpawnCandidateCount > 0 && MapGenerator.TryRandomGroundPoint(rng, out p))
            return true;

        float half = MapGenerator.MapSize * 0.5f - 7f;
        p = new Vector3(
            (float)(rng.NextDouble() * 2.0 - 1.0) * half,
            1.5f,
            (float)(rng.NextDouble() * 2.0 - 1.0) * half);
        return true;
    }
}
