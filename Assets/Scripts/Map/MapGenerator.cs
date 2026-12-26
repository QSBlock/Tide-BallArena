using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 96×96 网格地图生成器（与 _algo_map_preview.py 的原型一一对应）。
///
/// 流程：
///   1) BSP 把 12×12 个 8 m 区块切成若干矩形「区域」
///   2) 每个区域随机指派一种地形（B 大平台 / P 跑酷 / M 迷宫 / V 垂直差）
///   3) 相邻区域之间的边界上挖「接缝通道」（4 m 宽、两侧各 8 m），保证连通
///   4) 各区域按自己的算法在 1 m 格子上生成（地面高度 / 矮墙 / 柱子）
///   5) 全局连通校验（允许 3 m 内跳跃跨缝），不达标就换 seed 重试
///   6) 按区块（8×8 格）贪心合并同高同类的格子成 box，挂到 Chunk 上供崩塌使用
/// </summary>
public static partial class MapGenerator
{
    public const float ChunkSize = 8f;
    public const int CellsPerChunk = 8;         // 1 m 格子

    // ==== 尺寸可配（2026-12-12 客户端化）====================================
    // 服务器下发的 seed + 尺寸会在重建地图前调用 SetSize()。
    // 只支持正方形地图：Cells 是单边格数，生成期数组按 [Cells, Cells] 开。
    public static int Cols = 16;
    public static int Rows = 16;                // 恒等于 Cols，保留是因为旧代码到处引用 Rows
    public static int Cells => Cols * CellsPerChunk;   // 128（16 区块时）
    public static float MapSize => ChunkSize * Cols;   // 128（16 区块时）

    public const int MinChunks = 12;            // 96 m：再小四种地形凑不齐
    public const int MaxChunks = 64;

    /// <summary>调整地图尺寸（区块数，正方形）。12–64，默认 16 = 128 m。</summary>
    public static void SetSize(int chunkCount)
    {
        chunkCount = Mathf.Clamp(chunkCount, MinChunks, MaxChunks);
        Cols = chunkCount;
        Rows = chunkCount;
    }

    const float NoHeight = float.NaN;

    public static readonly Color ColorBig = new Color(0.52f, 0.56f, 0.62f);
    public static readonly Color ColorParkour = new Color(0.42f, 0.62f, 0.56f);
    public static readonly Color ColorMaze = new Color(0.62f, 0.56f, 0.46f);
    public static readonly Color ColorVertical = new Color(0.58f, 0.50f, 0.64f);
    public static readonly Color ColorConnector = new Color(0.70f, 0.70f, 0.74f);

    static Shader litShader;

    // ------------------------------------------------------------------ 数据
    class Grid
    {
        public float[,] h = new float[Cells, Cells];
        public bool[,] wall = new bool[Cells, Cells];
        public float[,] pillar = new float[Cells, Cells];
        public char[,] zone = new char[Cells, Cells];
        public bool[,] rampCell = new bool[Cells, Cells];
        public List<Ramp> ramps = new List<Ramp>();

        public Grid()
        {
            for (int y = 0; y < Cells; y++)
                for (int x = 0; x < Cells; x++)
                    h[x, y] = NoHeight;
        }
    }

    /// <summary>斜坡/平桥：直接生成一个旋转过的 box，不参与格子高度</summary>
    class Ramp
    {
        public Vector3 center;
        public Vector3 size;
        public Quaternion rot;
        public int col, row;
    }

    struct Rect
    {
        public int x0, y0, x1, y1;   // 区块坐标，右下开区间
        public Rect(int x0, int y0, int x1, int y1) { this.x0 = x0; this.y0 = y0; this.x1 = x1; this.y1 = y1; }
        public int Area => (x1 - x0) * (y1 - y0);
        public Vector2 Center => new Vector2((x0 + x1) * 0.5f, (y0 + y1) * 0.5f);
    }

    // ------------------------------------------------------------------ 入口
    public static List<Chunk> Build(int seed, Transform parent)
    {
        litShader = Shader.Find("Universal Render Pipeline/Lit");
        if (litShader == null) litShader = Shader.Find("Standard");

        Grid grid = null;
        List<Rect> rects = null;
        List<char> zones = null;
        float reach = 0f;

        for (int attempt = 0; attempt < 4; attempt++)
        {
            int s = seed + attempt * 7919;
            var rng = new System.Random(s);
            grid = new Grid();
            rects = new List<Rect>();
            SplitRect(rng, new Rect(0, 0, Cols, Rows), rects);
            zones = AssignZones(rng, rects);
            EnsureAllZones(rng, rects, zones);

            for (int i = 0; i < rects.Count; i++)
                GenerateZone(grid, rects[i], zones[i], new System.Random(s + i * 3571));

            CarveGates(grid, rects, new System.Random(s + 13));

            reach = Reachable(grid);
            if (reach >= 0.99f) break;
        }

        Debug.Log(string.Format("[Map] seed={0} 区域={1} 连通率={2:P1} 走行格={3}",
            seed, rects.Count, reach, CountWalkable(grid)));

        CollectSpawnCandidates(grid);
        BuildPlanTexture(grid);

        return BuildGeometry(grid, parent, (c, r) => ZoneOfChunk(rects, zones, c, r));
    }

    /// <summary>
    /// PvP：按服务器下发的格子数据建图（2 字节头 + 每格 4 字节）。
    /// 这样客户端画出来的地形与服务端物理用的是同一份数据，不会因为随机算法差异错位。
    /// </summary>
    public static List<Chunk> BuildFromData(byte[] blob, Transform parent)
    {
        if (blob == null || blob.Length < 6)
        {
            Debug.LogError("[Map] 服务器地图数据为空");
            return new List<Chunk>();
        }

        int cols = Mathf.Clamp(blob[0], MinChunks, MaxChunks);
        SetSize(cols);

        var g = new Grid();
        int n = Cells * Cells;

        // 格子格式（头长度 / 每格字节 / 高度量化 / flags 位）全部来自共享的 MapBlob，
        // 和服务器 MapData.Serialize 是同一份定义 —— 扩展格式时两端一起改，不会出现只改一边。
        int expect = MapBlob.ExpectedBytes(Cells);
        if (blob.Length < expect)
        {
            Debug.LogError($"[Map] 地图数据长度不符：{blob.Length} < {expect}");
            return new List<Chunk>();
        }

        int off = MapBlob.HeaderBytes;
        for (int i = 0; i < n; i++)
        {
            ushort hq = (ushort)(blob[off] | (blob[off + 1] << 8));
            byte flags = blob[off + 2];
            byte pillar = blob[off + 3];

            int gx = i % Cells, gy = i / Cells;
            // 高度 q=0 也是虚空（QuantHeight(NaN)=0）：旧地图 blob 可能漏了 FlagVoid，
            // 这里必须单独剔除，否则空洞会被解成 -10 m 的负高度平台。
            g.h[gx, gy] = ((flags & MapBlob.FlagVoid) != 0 || hq == 0)
                ? NoHeight : MapBlob.DequantHeight(hq);
            g.wall[gx, gy] = (flags & MapBlob.FlagWall) != 0;
            g.pillar[gx, gy] = (flags & MapBlob.FlagPillar) != 0 ? pillar * 0.1f : 0f;
            g.rampCell[gx, gy] = false;     // 斜坡按格子高度出阶梯地面（服务端物理也是格子高度）
            g.zone[gx, gy] = MapBlob.ZoneChar(MapBlob.ZoneOf(flags));

            off += MapBlob.CellBytes;
        }


        BuildPlanTexture(g);
        Debug.Log($"[Map] 按服务器数据建图：{cols}×{cols} 区块");

        return StreamGeometry(g, parent, (c, r) =>
            g.zone[Mathf.Clamp(c * CellsPerChunk + 4, 0, Cells - 1),
                   Mathf.Clamp(r * CellsPerChunk + 4, 0, Cells - 1)]);
    }

    static List<Chunk> BuildGeometry(Grid g, Transform parent, System.Func<int, int, char> zoneOf)
    {
        var mapRoot = new GameObject("Map_Root");
        if (parent != null) mapRoot.transform.SetParent(parent, false);

        var chunks = new List<Chunk>();
        for (int r = 0; r < Rows; r++)
        {
            for (int c = 0; c < Cols; c++)
            {
                char zone = zoneOf != null ? zoneOf(c, r) : 'B';

                var chunkGo = new GameObject("Chunk_" + c + "_" + r + "_" + zone);
                chunkGo.transform.SetParent(mapRoot.transform, false);
                chunkGo.transform.position = ChunkCenter(c, r);
                // 材质走 ArenaArt：贴图 + 分区染色 + 板缝自发光（Chunk 仍按 mat.color 做预警染色）
                var mat = ArenaArt.MakeZoneMaterial(litShader, zone);
                MeshChunk(chunkGo.transform, g, c, r, mat);

                var chunk = chunkGo.AddComponent<Chunk>();
                chunk.Init(c, r, zone, mat);
                chunk.spawnHint = FindFreeCell(g, c, r);
                chunks.Add(chunk);
            }
        }

        BuildBoundaryWalls(mapRoot.transform);
        return chunks;
    }

    static char ZoneOfChunk(List<Rect> rects, List<char> zones, int c, int r)
    {
        for (int i = 0; i < rects.Count; i++)
        {
            var q = rects[i];
            if (c >= q.x0 && c < q.x1 && r >= q.y0 && r < q.y1) return zones[i];
        }
        return 'B';
    }

    public static Vector3 ChunkCenter(int col, int row)
    {
        return new Vector3((col - (Cols - 1) * 0.5f) * ChunkSize, 0f,
                           (row - (Rows - 1) * 0.5f) * ChunkSize);
    }

    public static Color ZoneColor(char zone)
    {
        switch (zone)
        {
            case 'P': return ColorParkour;
            case 'M': return ColorMaze;
            case 'V': return ColorVertical;
            case 'C': return ColorConnector;
            default: return ColorBig;
        }
    }

    /// <summary>在该区块里找一个实体、平坦、周围 2 m 净空的格子中心（世界坐标）</summary>
    static Vector3 FindFreeCell(Grid g, int col, int row)
    {
        int cx0 = col * CellsPerChunk, cy0 = row * CellsPerChunk;
        for (int j = 1; j < CellsPerChunk - 1; j++)
            for (int i = 1; i < CellsPerChunk - 1; i++)
            {
                int gx = cx0 + i, gy = cy0 + j;
                if (float.IsNaN(g.h[gx, gy]) || g.wall[gx, gy] || g.pillar[gx, gy] > 0f) continue;
                if (Mathf.Abs(g.h[gx, gy]) > 0.05f) continue;

                bool clear = true;
                for (int dj = -2; dj <= 2 && clear; dj++)
                    for (int di = -2; di <= 2; di++)
                    {
                        int nx2 = gx + di, ny2 = gy + dj;
                        if (nx2 < 0 || ny2 < 0 || nx2 >= Cells || ny2 >= Cells) { clear = false; break; }
                        if (float.IsNaN(g.h[nx2, ny2]) || g.wall[nx2, ny2] || g.pillar[nx2, ny2] > 0f) { clear = false; break; }
                    }
                if (!clear) continue;

                float wx = gx + 0.5f - Cells * 0.5f;
                float wz = gy + 0.5f - Cells * 0.5f;
                return new Vector3(wx, 1.5f, wz);
            }
        return ChunkCenter(col, row) + new Vector3(0f, 2.5f, 0f);
    }

    /// <summary>生成时的平面图（1 像素 = 1 m），小地图用；Build 结束后可取用</summary>
    public static Texture2D LastPlanTexture { get; private set; }

    static void BuildPlanTexture(Grid g)
    {
        var tex = new Texture2D(Cells, Cells, TextureFormat.RGBA32, true)
        {
            name = "MapPlan",
            filterMode = FilterMode.Trilinear,
            wrapMode = TextureWrapMode.Clamp
        };

        // 小地图底图：原来是「灰白底 + 按高度分档的灰蓝」，和霓虹地形完全不搭，
        // 而且四个分区在小地图上长得一模一样。现在改成：
        //   · 虚空 = 近黑（和 HUD 面板一个色），塌掉的地方一眼看得出是空的；
        //   · 地面 = 分区色（和地形同一套 ArenaArt.ZoneTint），亮度按高度分档；
        //   · 墙 / 柱 = 分区色的高亮版，障碍物在小地图上仍然读得出来。
        var voidColor = new Color(0.015f, 0.020f, 0.045f, 1f);

        var px = new Color32[Cells * Cells];
        for (int y = 0; y < Cells; y++)
            for (int x = 0; x < Cells; x++)
            {
                Color c;
                if (float.IsNaN(g.h[x, y]))
                {
                    c = voidColor;
                }
                else
                {
                    Color tint = g.zone[x,y] switch {
                        'S'=>new Color(1,.68f,.13f), 'L'=>new Color(.2f,1,.83f),
                        'C'=>new Color(1,.95f,.71f), 'P'=>new Color(.47f,.82f,.77f),
                        'M'=>new Color(.87f,.62f,.44f), 'V'=>new Color(.59f,.61f,.82f),
                        _=>new Color(.8f,.76f,.62f)
                    };

                    if (g.pillar[x, y] > 0f)
                        c = Color.Lerp(tint, Color.white, 0.75f);          // 柱：最亮
                    else if (g.wall[x, y])
                        c = Color.Lerp(tint, Color.white, 0.45f);          // 墙：次亮
                    else
                    {
                        // 地面：越高越亮，四档
                        float h = g.h[x, y];
                        float k = g.zone[x,y]=='C' ? .88f : .50f+.08f*h;
                        c = new Color(tint.r * k, tint.g * k, tint.b * k, 1f);
                    }
                }

                px[y * Cells + x] = c;
            }

        tex.SetPixels32(px);
        tex.Apply();
        if(LastPlanTexture != null && Application.isPlaying) Object.Destroy(LastPlanTexture);
        LastPlanTexture = tex;
    }

    static readonly List<Vector3> spawnCandidates = new List<Vector3>();

    /// <summary>整张图上所有「平地、非墙非柱、周围 5×5 格净空」的格子中心</summary>
    static void CollectSpawnCandidates(Grid g)
    {
        spawnCandidates.Clear();
        for (int y = 2; y < Cells - 2; y++)
            for (int x = 2; x < Cells - 2; x++)
            {
                if (float.IsNaN(g.h[x, y]) || g.wall[x, y] || g.pillar[x, y] > 0f) continue;
                if (Mathf.Abs(g.h[x, y]) > 0.05f) continue;   // 只在地面高度出生，别落在高台上

                bool clear = true;
                for (int dy = -2; dy <= 2 && clear; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int nx2 = x + dx, ny2 = y + dy;
                        if (float.IsNaN(g.h[nx2, ny2]) || g.wall[nx2, ny2] || g.pillar[nx2, ny2] > 0f)
                        { clear = false; break; }
                    }
                if (!clear) continue;

                spawnCandidates.Add(CellCenterWorld(x, y, 1.5f));
            }
    }

    public static int SpawnCandidateCount => spawnCandidates.Count;

    /// <summary>
    /// 随机取一个「平地 + 5×5 净空」的候选点（世界坐标，y = 1.5），给经验点撒点用。
    /// 和出生点同源，所以不会落在柱子、墙、高台顶上。
    /// </summary>
    public static bool TryRandomGroundPoint(System.Random rng, out Vector3 pos)
    {
        if (spawnCandidates.Count == 0)
        {
            pos = new Vector3(0f, 1.5f, 0f);
            return false;
        }
        if (rng == null) rng = new System.Random();
        pos = spawnCandidates[rng.Next(0, spawnCandidates.Count)];
        return true;
    }

    /// <summary>随机取一个出生点：不和已有点靠太近、也不会落在虚空/高台上空</summary>
    public static bool TryRandomSpawn(System.Random rng, List<Vector3> used, float minDistance, out Vector3 pos)
    {
        if (spawnCandidates.Count == 0)
        {
            pos = new Vector3(0f, 1.5f, 0f);
            return false;
        }

        for (int attempt = 0; attempt < 600; attempt++)
        {
            var p0 = spawnCandidates[rng.Next(0, spawnCandidates.Count)];
            bool ok = true;
            foreach (var u in used)
                if ((u - p0).sqrMagnitude < minDistance * minDistance) { ok = false; break; }
            if (!ok) continue;
            pos = p0;
            return true;
        }

        // 实在放不下就放宽：不检查间距
        pos = spawnCandidates[rng.Next(0, spawnCandidates.Count)];
        return true;
    }

    /// <summary>取某分区第 index 个区块的出生点（旧接口，保留兼容）</summary>
    public static Vector3 SpawnPoint(List<Chunk> chunks, char zone, int index)
    {
        int n = 0;
        foreach (var ch in chunks)
        {
            if (ch == null || ch.zone != zone) continue;
            if (n == index) return ch.spawnHint;
            n++;
        }
        return chunks.Count > 0 && chunks[0] != null ? chunks[0].spawnHint : new Vector3(0f, 1.5f, 0f);
    }
    public static Transform FindChunkRoot(List<Chunk> chunks, char zone, int index)
    {
        int n = 0;
        foreach (var ch in chunks)
        {
            if (ch == null || ch.zone != zone) continue;
            if (n == index) return ch.transform;
            n++;
        }
        return chunks.Count > 0 && chunks[0] != null ? chunks[0].transform : null;
    }

    // ------------------------------------------------------------------ 分区
    static void SplitRect(System.Random rng, Rect rect, List<Rect> outList, int mn = 3, int mx = 6, int depth = 0)
    {
        int w = rect.x1 - rect.x0, h = rect.y1 - rect.y0;

        if (depth > 0 && w <= mx && h <= mx && rng.NextDouble() < 0.75) { outList.Add(rect); return; }
        if (w < 2 * mn && h < 2 * mn) { outList.Add(rect); return; }

        bool alongX = w >= h;
        if (w >= 2 * mn && h >= 2 * mn && rng.NextDouble() < 0.3) alongX = !alongX;

        if (alongX && w >= 2 * mn)
        {
            int cut = rng.Next(mn, w - mn + 1);
            SplitRect(rng, new Rect(rect.x0, rect.y0, rect.x0 + cut, rect.y1), outList, mn, mx, depth + 1);
            SplitRect(rng, new Rect(rect.x0 + cut, rect.y0, rect.x1, rect.y1), outList, mn, mx, depth + 1);
        }
        else if (h >= 2 * mn)
        {
            int cut = rng.Next(mn, h - mn + 1);
            SplitRect(rng, new Rect(rect.x0, rect.y0, rect.x1, rect.y0 + cut), outList, mn, mx, depth + 1);
            SplitRect(rng, new Rect(rect.x0, rect.y0 + cut, rect.x1, rect.y1), outList, mn, mx, depth + 1);
        }
        else outList.Add(rect);
    }

    static List<char> AssignZones(System.Random rng, List<Rect> rects)
    {
        var res = new List<char>();
        for (int i = 0; i < rects.Count; i++)
        {
            double r = rng.NextDouble();
            if (r < 0.35) res.Add('B');
            else if (r < 0.60) res.Add('P');
            else if (r < 0.80) res.Add('M');
            else res.Add('V');
        }

        // 中心至少两个 B，保证出生区
        var order = new List<int>();
        for (int i = 0; i < rects.Count; i++) order.Add(i);
        order.Sort((a, b) =>
            (rects[a].Center - new Vector2(Cols * 0.5f, Rows * 0.5f)).sqrMagnitude
            .CompareTo((rects[b].Center - new Vector2(Cols * 0.5f, Rows * 0.5f)).sqrMagnitude));

        int bCount = 0;
        foreach (var z in res) if (z == 'B') bCount++;
        foreach (int i in order)
        {
            if (bCount >= 2) break;
            if (res[i] != 'B') { res[i] = 'B'; bCount++; }
        }
        return res;
    }

    /// <summary>保证四种地形都出现：缺哪种就把最大的一块「最多的那种」改过去</summary>
    static void EnsureAllZones(System.Random rng, List<Rect> rects, List<char> zones)
    {
        char[] wanted = { 'B', 'P', 'M', 'V' };
        foreach (char w in wanted)
        {
            if (zones.Contains(w)) continue;

            // 找出现次数最多的那种地形，把其中面积最大的一块改成缺的那种
            var counts = new Dictionary<char, int>();
            foreach (char z in zones) counts[z] = counts.TryGetValue(z, out int c) ? c + 1 : 1;

            char donor = 'B';
            int best = -1;
            foreach (var kv in counts)
                if (kv.Value > best) { best = kv.Value; donor = kv.Key; }

            int pickIdx = -1, pickArea = -1;
            for (int i = 0; i < zones.Count; i++)
                if (zones[i] == donor && rects[i].Area > pickArea) { pickArea = rects[i].Area; pickIdx = i; }

            if (pickIdx >= 0) zones[pickIdx] = w;
        }

        // 中心至少两个 B（出生区）
        var order = new List<int>();
        for (int i = 0; i < rects.Count; i++) order.Add(i);
        var center = new Vector2(Cols * 0.5f, Rows * 0.5f);
        order.Sort((a, b) => (rects[a].Center - center).sqrMagnitude.CompareTo((rects[b].Center - center).sqrMagnitude));

        int bCount = 0;
        foreach (char z in zones) if (z == 'B') bCount++;
        foreach (int i in order)
        {
            if (bCount >= 2) break;
            if (zones[i] != 'B') { zones[i] = 'B'; bCount++; }
        }
    }

    // ------------------------------------------------------------------ 各区生成
    static void GenerateZone(Grid g, Rect rect, char zone, System.Random rng)
    {
        switch (zone)
        {
            case 'P': GenParkour(g, rect, rng); break;
            case 'M': GenMaze(g, rect, rng); break;
            case 'V': GenVertical(g, rect, rng); break;
            default: GenBig(g, rect, rng); break;
        }
    }

    static void GenBig(Grid g, Rect rect, System.Random rng)
    {
        int x0 = rect.x0 * CellsPerChunk, y0 = rect.y0 * CellsPerChunk;
        int x1 = rect.x1 * CellsPerChunk, y1 = rect.y1 * CellsPerChunk;

        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                g.h[x, y] = 0f;
                g.zone[x, y] = 'B';
            }

        var placed = new List<Vector2Int>();
        for (int attempt = 0; attempt < 80 && placed.Count < 3; attempt++)
        {
            if (x1 - x0 < 7 || y1 - y0 < 7) break;
            int x = rng.Next(x0 + 3, x1 - 3);
            int y = rng.Next(y0 + 3, y1 - 3);
            bool ok = true;
            foreach (var p in placed)
                if ((p.x - x) * (p.x - x) + (p.y - y) * (p.y - y) < 36) { ok = false; break; }
            if (!ok) continue;
            placed.Add(new Vector2Int(x, y));

            if (rng.NextDouble() < 0.62)
            {
                int size = rng.Next(0, 2) == 0 ? 4 : 5;
                float hh = rng.Next(3) switch { 0 => 1.2f, 1 => 1.8f, _ => 2.4f };
                for (int yy = y; yy < Mathf.Min(y + size, y1); yy++)
                    for (int xx = x; xx < Mathf.Min(x + size, x1); xx++)
                        g.h[xx, yy] = hh;
            }
            else
            {
                float ph = rng.Next(2) == 0 ? 2.5f : 3.5f;
                for (int yy = y; yy < Mathf.Min(y + 2, y1); yy++)
                    for (int xx = x; xx < Mathf.Min(x + 2, x1); xx++)
                        g.pillar[xx, yy] = ph;
            }
        }
    }

    /// <summary>
    /// 跑酷区 = 带镂空的地面 + 高台 + 从地面接上去的斜坡。
    /// 关键点：斜坡的坡脚一定落在地面上（不是浮空斜板），坡顶接平台边缘。
    /// 地面连通性由「粗格生成树 + 只删叶子」保证。
    /// </summary>
    static void GenParkour(Grid g, Rect rect, System.Random rng)
    {
        int x0 = rect.x0 * CellsPerChunk, y0 = rect.y0 * CellsPerChunk;
        int x1 = rect.x1 * CellsPerChunk, y1 = rect.y1 * CellsPerChunk;

        const int coarse = 4;                       // 粗格 4 m，用来挖洞和放平台
        int nx = Mathf.Max(2, (x1 - x0) / coarse);
        int ny = Mathf.Max(2, (y1 - y0) / coarse);

        // ---- 1) 粗格生成树（保证地面连通），再删叶子制造镂空
        var keys = new List<Vector2Int>();
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++) keys.Add(new Vector2Int(i, j));

        var root = keys[0];
        var inTree = new HashSet<Vector2Int> { root };
        var adj = new Dictionary<Vector2Int, List<Vector2Int>>();
        foreach (var k in keys) adj[k] = new List<Vector2Int>();

        var frontier = new List<KeyValuePair<Vector2Int, Vector2Int>>();
        foreach (var k in keys) if (Manhattan(k, root) == 1) frontier.Add(new KeyValuePair<Vector2Int, Vector2Int>(root, k));

        while (inTree.Count < keys.Count)
        {
            frontier.RemoveAll(e => inTree.Contains(e.Key) == inTree.Contains(e.Value));
            if (frontier.Count == 0) break;
            var e = frontier[rng.Next(0, frontier.Count)];
            frontier.Remove(e);
            adj[e.Key].Add(e.Value);
            adj[e.Value].Add(e.Key);
            inTree.Add(e.Key); inTree.Add(e.Value);
            foreach (var k in keys)
                if (!inTree.Contains(k) && Manhattan(k, e.Value) == 1)
                    frontier.Add(new KeyValuePair<Vector2Int, Vector2Int>(e.Value, k));
        }

        var keep = new HashSet<Vector2Int>(keys);
        var leaves = new List<Vector2Int>();
        foreach (var k in keys) if (k != root && adj[k].Count == 1) leaves.Add(k);
        Shuffle(leaves, rng);
        int budget = Mathf.RoundToInt(leaves.Count * 0.45f);
        for (int i = 0; i < budget && i < leaves.Count; i++)
        {
            var leaf = leaves[i];
            if (!keep.Contains(leaf)) continue;
            keep.Remove(leaf);
            foreach (var nb in adj[leaf]) adj[nb].Remove(leaf);
        }

        // ---- 2) 铺地面（保留的粗格）
        foreach (var cell in keep)
        {
            int sx = x0 + cell.x * coarse, sy = y0 + cell.y * coarse;
            for (int y = sy; y < Mathf.Min(sy + coarse, y1); y++)
                for (int x = sx; x < Mathf.Min(sx + coarse, x1); x++)
                {
                    g.h[x, y] = 0f;
                    g.zone[x, y] = 'P';
                }
        }

        // ---- 3) 在实心地面上放高台 + 从地面接上去的斜坡
        var platforms = new List<Vector2Int>();
        int wanted = Mathf.Max(2, keep.Count / 14);
        for (int attempt = 0; attempt < wanted * 6 && platforms.Count < wanted; attempt++)
        {
            var cell = new Vector2Int(rng.Next(0, nx), rng.Next(0, ny));
            if (!keep.Contains(cell)) continue;

            bool farEnough = true;
            foreach (var p in platforms)
                if (Mathf.Abs(p.x - cell.x) + Mathf.Abs(p.y - cell.y) < 3) { farEnough = false; break; }
            if (!farEnough) continue;

            // 平台要落在 2×2 粗格的实心上
            if (!keep.Contains(new Vector2Int(cell.x + 1, cell.y)) ||
                !keep.Contains(new Vector2Int(cell.x, cell.y + 1)) ||
                !keep.Contains(new Vector2Int(cell.x + 1, cell.y + 1))) continue;

            float hh = 2.4f + rng.Next(0, 3) * 1.2f;      // 2.4 / 3.6 / 4.8
            int px = x0 + cell.x * coarse + coarse;        // 平台中心（格子）
            int py = y0 + cell.y * coarse + coarse;

            if (!TryBuildRamp(g, rng, keep, coarse, px, py, hh, x0, y0, x1, y1)) continue;

            // 平台本体 3×3 格（比原来窄一档）
            for (int y = py - 1; y < py + 2; y++)
                for (int x = px - 1; x < px + 2; x++)
                {
                    if (x < x0 || y < y0 || x >= x1 || y >= y1) continue;
                    g.h[x, y] = hh;
                    g.rampCell[x, y] = false;
                    g.zone[x, y] = 'P';
                }

            platforms.Add(cell);
        }
    }

    /// <summary>从平台边缘向四个方向试一条斜坡：坡顶接平台，坡脚必须落在实心地面上</summary>
    static bool TryBuildRamp(Grid g, System.Random rng, HashSet<Vector2Int> keep, int coarse,
                             int px, int py, float ph, int x0, int y0, int x1, int y1)
    {
        int[] order = { 0, 1, 2, 3 };
        for (int i = 3; i > 0; i--) { int j = rng.Next(0, i + 1); (order[i], order[j]) = (order[j], order[i]); }

        foreach (int dir in order)
        {
            int dx = dir == 0 ? 1 : dir == 1 ? -1 : 0;
            int dy = dir == 2 ? 1 : dir == 3 ? -1 : 0;

            int horiz = Mathf.Max(3, Mathf.RoundToInt(ph * 2.0f));   // 坡度约 27°

            // 坡脚位置（地面）
            int baseX = px + dx * (2 + horiz);
            int baseY = py + dy * (2 + horiz);
            if (baseX < x0 + 1 || baseY < y0 + 1 || baseX >= x1 - 1 || baseY >= y1 - 1) continue;

            // 整条坡下面必须是实心地面（否则坡脚悬空）
            bool ok = true;
            for (int k = 0; k <= horiz + 2 && ok; k++)
            {
                int cx = px + dx * (2 + k), cy = py + dy * (2 + k);
                var cc = new Vector2Int((cx - x0) / coarse, (cy - y0) / coarse);
                if (!keep.Contains(cc)) ok = false;
                for (int w = -1; w <= 1 && ok; w++)
                {
                    int px2 = dx != 0 ? cx : cx + w;
                    int py2 = dx != 0 ? cy + w : cy;
                    if (px2 < x0 || py2 < y0 || px2 >= x1 || py2 >= y1) { ok = false; break; }
                    if (!float.IsNaN(g.h[px2, py2]) && g.h[px2, py2] > 0.05f) ok = false;  // 别穿过别的平台
                }
            }
            if (!ok) continue;

            // 生成斜坡 box：从地面 0 m 升到平台高度
            Vector3 top = CellCenterWorld(px + dx * 2, py + dy * 2, ph);
            Vector3 foot = CellCenterWorld(baseX, baseY, 0f);
            Vector3 along = (top - foot).normalized;
            foot -= along * 0.5f;
            top += along * 0.5f;

            var ramp = new Ramp();
            ramp.center = (top + foot) * 0.5f;
            Vector3 delta = top - foot;
            ramp.rot = Quaternion.LookRotation(delta.normalized, Vector3.up);
            ramp.size = new Vector3(3f, 0.4f, delta.magnitude);
            ramp.center -= ramp.rot * (Vector3.up * 0.2f);
            ramp.col = Mathf.Clamp((int)((ramp.center.x + MapSize * 0.5f) / ChunkSize), 0, Cols - 1);
            ramp.row = Mathf.Clamp((int)((ramp.center.z + MapSize * 0.5f) / ChunkSize), 0, Rows - 1);
            g.ramps.Add(ramp);

            // 格子近似：沿坡插值，供连通校验与探地用
            int steps = horiz + 2;
            for (int k = 0; k <= steps; k++)
            {
                int gx = px + dx * (2 + k), gy = py + dy * (2 + k);
                float hgt = Mathf.Lerp(ph, 0f, k / (float)steps);
                for (int w = -1; w <= 1; w++)
                {
                    int ax = dx != 0 ? gx : gx + w;
                    int ay = dx != 0 ? gy + w : gy;
                    if (ax < 0 || ay < 0 || ax >= Cells || ay >= Cells) continue;
                    g.h[ax, ay] = hgt;
                    g.rampCell[ax, ay] = true;
                    g.zone[ax, ay] = 'P';
                }
            }
            return true;
        }
        return false;
    }

    static Vector3 CellCenterWorld(int gx, int gy, float h)
    {
        return new Vector3(gx + 0.5f - Cells * 0.5f, h, gy + 0.5f - Cells * 0.5f);
    }

    static void GenMaze(Grid g, Rect rect, System.Random rng)
    {
        int x0 = rect.x0 * CellsPerChunk, y0 = rect.y0 * CellsPerChunk;
        int x1 = rect.x1 * CellsPerChunk, y1 = rect.y1 * CellsPerChunk;

        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                g.h[x, y] = 0f;
                g.zone[x, y] = 'M';
            }

        int cw = Mathf.Max(2, (x1 - x0) / 4);
        int ch = Mathf.Max(2, (y1 - y0) / 4);

        bool[,] we = new bool[cw + 1, ch];   // 竖直墙：we[i, j] 表示格子 (i,j) 的西侧
        bool[,] ws = new bool[cw, ch + 1];   // 水平墙：ws[i, j] 表示格子 (i,j) 的南侧
        for (int i = 0; i <= cw; i++) for (int j = 0; j < ch; j++) we[i, j] = true;
        for (int i = 0; i < cw; i++) for (int j = 0; j <= ch; j++) ws[i, j] = true;

        var visited = new bool[cw, ch];
        var stack = new Stack<Vector2Int>();
        visited[0, 0] = true;
        stack.Push(new Vector2Int(0, 0));

        int[] dx = { 1, -1, 0, 0 }, dy = { 0, 0, 1, -1 };
        while (stack.Count > 0)
        {
            var cur = stack.Peek();
            var options = new List<int>();
            for (int k = 0; k < 4; k++)
            {
                int nx2 = cur.x + dx[k], ny2 = cur.y + dy[k];
                if (nx2 >= 0 && nx2 < cw && ny2 >= 0 && ny2 < ch && !visited[nx2, ny2]) options.Add(k);
            }
            if (options.Count == 0) { stack.Pop(); continue; }

            int pick = options[rng.Next(0, options.Count)];
            int tx = cur.x + dx[pick], ty = cur.y + dy[pick];
            if (dx[pick] == 1) we[cur.x + 1, cur.y] = false;
            else if (dx[pick] == -1) we[cur.x, cur.y] = false;
            else if (dy[pick] == 1) ws[cur.x, cur.y + 1] = false;
            else ws[cur.x, cur.y] = false;

            visited[tx, ty] = true;
            stack.Push(new Vector2Int(tx, ty));
        }

        // braid：35% 死路打通一面内墙
        for (int j = 0; j < ch; j++)
            for (int i = 0; i < cw; i++)
            {
                var sides = new List<int>();
                if (we[i, j]) sides.Add(0);
                if (we[i + 1, j]) sides.Add(1);
                if (ws[i, j]) sides.Add(2);
                if (ws[i, j + 1]) sides.Add(3);
                if (sides.Count >= 3 && rng.NextDouble() < 0.35)
                {
                    int s = sides[rng.Next(0, sides.Count)];
                    if (s == 0 && i > 0) we[i, j] = false;
                    else if (s == 1 && i + 1 < cw) we[i + 1, j] = false;
                    else if (s == 2 && j > 0) ws[i, j] = false;
                    else if (s == 3 && j + 1 < ch) ws[i, j + 1] = false;
                }
            }

        // 落墙
        for (int j = 0; j < ch; j++)
            for (int i = 0; i < cw; i++)
            {
                int bx = x0 + i * 4, by = y0 + j * 4;
                if (we[i, j] && bx >= x0 && bx < x1)
                    for (int y = by; y < Mathf.Min(by + 4, y1); y++) g.wall[bx, y] = true;
                if (ws[i, j] && by >= y0 && by < y1)
                    for (int x = bx; x < Mathf.Min(bx + 4, x1); x++) g.wall[x, by] = true;
            }
    }

    static void GenVertical(Grid g, Rect rect, System.Random rng)
    {
        int x0 = rect.x0 * CellsPerChunk, y0 = rect.y0 * CellsPerChunk;
        int x1 = rect.x1 * CellsPerChunk, y1 = rect.y1 * CellsPerChunk;
        const int cell = 12;

        int bw = Mathf.Max(2, (x1 - x0) / cell);
        int bh = Mathf.Max(2, (y1 - y0) / cell);

        var lv = new float[bw, bh];
        for (int j = 0; j < bh; j++)
            for (int i = 0; i < bw; i++)
            {
                float cx = (i + 0.5f) / bw * 2f - 1f;
                float cy = (j + 0.5f) / bh * 2f - 1f;
                float r = Mathf.Min(1f, Mathf.Sqrt(cx * cx + cy * cy));
                float centerness = 1f - r;

                float w0 = 0.62f - 0.45f * centerness;
                float w2 = 0.08f + 0.42f * centerness;
                float w1 = Mathf.Max(0.05f, 1f - w0 - w2);
                lv[i, j] = PickLevel(rng, w0, w1, w2);
            }

        // 邻接落差 ≤ 2.5 m（抬高低的，不铲平高的）
        for (int pass = 0; pass < 6; pass++)
        {
            bool changed = false;
            for (int j = 0; j < bh; j++)
                for (int i = 0; i < bw; i++)
                {
                    if (i + 1 < bw && Mathf.Abs(lv[i + 1, j] - lv[i, j]) > 2.5f)
                    {
                        if (lv[i + 1, j] > lv[i, j]) lv[i, j] = lv[i + 1, j] - 2.5f;
                        else lv[i + 1, j] = lv[i, j] - 2.5f;
                        changed = true;
                    }
                    if (j + 1 < bh && Mathf.Abs(lv[i, j + 1] - lv[i, j]) > 2.5f)
                    {
                        if (lv[i, j + 1] > lv[i, j]) lv[i, j] = lv[i, j + 1] - 2.5f;
                        else lv[i, j + 1] = lv[i, j] - 2.5f;
                        changed = true;
                    }
                }
            if (!changed) break;
        }

        for (int j = 0; j < bh; j++)
            for (int i = 0; i < bw; i++)
            {
                int sx = x0 + i * cell, sy = y0 + j * cell;
                int ex = Mathf.Min(sx + cell, x1), ey = Mathf.Min(sy + cell, y1);
                for (int y = sy; y < ey; y++)
                    for (int x = sx; x < ex; x++)
                    {
                        g.h[x, y] = lv[i, j];
                        g.zone[x, y] = 'V';
                    }
            }

        // 落差 2.5 m 的邻接处放台阶（两级，球能滚上去也能跳）
        for (int j = 0; j < bh; j++)
            for (int i = 0; i < bw; i++)
            {
                if (i + 1 < bw && Mathf.Abs(lv[i + 1, j] - lv[i, j]) > 2.4f)
                {
                    float baseH = Mathf.Min(lv[i, j], lv[i + 1, j]);
                    int bx = Mathf.Min(x0 + (i + 1) * cell, x1 - 1);
                    int by = y0 + j * cell + rng.Next(2, Mathf.Max(3, cell - 2));
                    for (int k = 0; k < 2; k++)
                    {
                        int px = Mathf.Clamp(bx - 1 + k, x0, x1 - 1);
                        for (int yy = by; yy < Mathf.Min(by + 2, y1); yy++)
                            g.h[px, yy] = baseH + (k == 0 ? 1.0f : 1.8f);
                    }
                }
                if (j + 1 < bh && Mathf.Abs(lv[i, j + 1] - lv[i, j]) > 2.4f)
                {
                    float baseH = Mathf.Min(lv[i, j], lv[i, j + 1]);
                    int by = Mathf.Min(y0 + (j + 1) * cell, y1 - 1);
                    int bx = x0 + i * cell + rng.Next(2, Mathf.Max(3, cell - 2));
                    for (int k = 0; k < 2; k++)
                    {
                        int py = Mathf.Clamp(by - 1 + k, y0, y1 - 1);
                        for (int xx = bx; xx < Mathf.Min(bx + 2, x1); xx++)
                            g.h[xx, py] = baseH + (k == 0 ? 1.0f : 1.8f);
                    }
                }
            }
    }

    static float PickLevel(System.Random rng, float w0, float w1, float w2)
    {
        double r = rng.NextDouble() * (w0 + w1 + w2);
        if (r < w0) return 0f;
        if (r < w0 + w1) return 2.5f;
        return 5f;
    }

    // ------------------------------------------------------------------ 接缝
    static void CarveGates(Grid g, List<Rect> rects, System.Random rng)
    {
        for (int i = 0; i < rects.Count; i++)
            for (int j = i + 1; j < rects.Count; j++)
            {
                var a = rects[i];
                var b = rects[j];

                if (a.x1 == b.x0 || b.x1 == a.x0)
                {
                    int lo = Mathf.Max(a.y0, b.y0), hi = Mathf.Min(a.y1, b.y1);
                    if (hi - lo < 2) continue;
                    int bx = (a.x1 == b.x0 ? a.x1 : b.x1) * CellsPerChunk;
                    int by = rng.Next(lo * CellsPerChunk + 2, Mathf.Max(lo * CellsPerChunk + 3, hi * CellsPerChunk - 6));
                    Carve(g, bx - 8, by, 16, 4);
                }
                else if (a.y1 == b.y0 || b.y1 == a.y0)
                {
                    int lo = Mathf.Max(a.x0, b.x0), hi = Mathf.Min(a.x1, b.x1);
                    if (hi - lo < 2) continue;
                    int by = (a.y1 == b.y0 ? a.y1 : b.y1) * CellsPerChunk;
                    int bx = rng.Next(lo * CellsPerChunk + 2, Mathf.Max(lo * CellsPerChunk + 3, hi * CellsPerChunk - 6));
                    Carve(g, bx, by - 8, 4, 16);
                }
            }
    }

    static void Carve(Grid g, int x0, int y0, int w, int h)
    {
        for (int y = Mathf.Max(0, y0); y < Mathf.Min(Cells, y0 + h); y++)
            for (int x = Mathf.Max(0, x0); x < Mathf.Min(Cells, x0 + w); x++)
            {
                g.h[x, y] = 0f;
                g.wall[x, y] = false;
                g.pillar[x, y] = 0f;
                g.zone[x, y] = 'C';
            }
    }

    // ------------------------------------------------------------------ 校验
    static int CountWalkable(Grid g)
    {
        int n = 0;
        for (int y = 0; y < Cells; y++)
            for (int x = 0; x < Cells; x++)
                if (!float.IsNaN(g.h[x, y])) n++;
        return n;
    }

    static float Reachable(Grid g)
    {
        int startX = -1, startY = -1;
        for (int y = 3; y < Cells - 3 && startX < 0; y++)
            for (int x = 3; x < Cells - 3; x++)
                if (!float.IsNaN(g.h[x, y])) { startX = x; startY = y; break; }
        if (startX < 0) return 0f;

        var seen = new bool[Cells, Cells];
        var stack = new Stack<Vector2Int>();
        seen[startX, startY] = true;
        stack.Push(new Vector2Int(startX, startY));
        int reached = 1;
        int total = CountWalkable(g);

        int[] dx = { 1, -1, 0, 0 }, dy = { 0, 0, 1, -1 };
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            float hc = g.h[cur.x, cur.y];
            for (int k = 0; k < 4; k++)
            {
                // 相邻 1 m，或者跨最多 3 m 的空隙（球能跳过去）
                for (int step = 1; step <= 3; step++)
                {
                    int nx2 = cur.x + dx[k] * step, ny2 = cur.y + dy[k] * step;
                    if (nx2 < 0 || nx2 >= Cells || ny2 < 0 || ny2 >= Cells) break;
                    if (step > 1 && !float.IsNaN(g.h[cur.x + dx[k] * (step - 1), cur.y + dy[k] * (step - 1)])) break;
                    if (seen[nx2, ny2] || float.IsNaN(g.h[nx2, ny2])) continue;
                    if (Mathf.Abs(g.h[nx2, ny2] - hc) > 2.6f) continue;
                    seen[nx2, ny2] = true;
                    reached++;
                    stack.Push(new Vector2Int(nx2, ny2));
                }
            }
        }
        return total > 0 ? (float)reached / total : 0f;
    }

    // ------------------------------------------------------------------ 出几何
    static void MeshChunk(Transform root, Grid g, int col, int row, Material mat)
    {
        int cx0 = col * CellsPerChunk, cy0 = row * CellsPerChunk;

        // 局部坐标原点 = 区块中心，而归一化格子索引 i/j 是从区块**左下角**起算的。
        // 少了这个半区块偏移，整张地形会往 +x/+z 平移半个区块（16 区块时 4 m）——
        // 表现就是「看得见的墙穿得过去、空地上却被挡住」，穿地板也是它：
        // 视觉上站在平台上，服务端的碰撞格子其实在 4 m 之外。
        const float half = CellsPerChunk * 0.5f;

        // 地面：同高同类的格子贪心合并成矩形
        var used = new bool[CellsPerChunk, CellsPerChunk];
        for (int j = 0; j < CellsPerChunk; j++)
            for (int i = 0; i < CellsPerChunk; i++)
            {
                int gx = cx0 + i, gy = cy0 + j;
                if (used[i, j] || float.IsNaN(g.h[gx, gy])) continue;
                if (g.wall[gx, gy] || g.rampCell[gx, gy]) continue;

                float hh = g.h[gx, gy];

                int w = 1;
                while (i + w < CellsPerChunk)
                {
                    int nx2 = cx0 + i + w, ny2 = cy0 + j;
                    if (used[i + w, j] || float.IsNaN(g.h[nx2, ny2]) || g.wall[nx2, ny2] || g.rampCell[nx2, ny2]) break;
                    if (Mathf.Abs(g.h[nx2, ny2] - hh) > 0.05f) break;
                    w++;
                }

                int hgt = 1;
                while (j + hgt < CellsPerChunk)
                {
                    bool rowOk = true;
                    for (int k = 0; k < w; k++)
                    {
                        int nx2 = cx0 + i + k, ny2 = cy0 + j + hgt;
                        if (used[i + k, j + hgt] || float.IsNaN(g.h[nx2, ny2]) || g.wall[nx2, ny2] || g.rampCell[nx2, ny2] ||
                            Mathf.Abs(g.h[nx2, ny2] - hh) > 0.05f) { rowOk = false; break; }
                    }
                    if (!rowOk) break;
                    hgt++;
                }

                for (int jj = 0; jj < hgt; jj++)
                    for (int ii = 0; ii < w; ii++)
                        used[i + ii, j + jj] = true;

                var box = CreateBox(root, "Floor",
                    new Vector3(i + w * 0.5f - half, hh - 0.3f, j + hgt * 0.5f - half),
                    new Vector3(w, 0.6f, hgt), mat);

            }

        // 矮墙：单独合并（都立在各自地面上）
        var usedWall = new bool[CellsPerChunk, CellsPerChunk];
        for (int j = 0; j < CellsPerChunk; j++)
            for (int i = 0; i < CellsPerChunk; i++)
            {
                int gx = cx0 + i, gy = cy0 + j;
                if (usedWall[i, j] || !g.wall[gx, gy] || float.IsNaN(g.h[gx, gy])) continue;

                int w = 1;
                while (i + w < CellsPerChunk && !usedWall[i + w, j] && g.wall[cx0 + i + w, cy0 + j] &&
                       Mathf.Abs(g.h[cx0 + i + w, cy0 + j] - g.h[gx, gy]) < 0.05f) w++;
                int hgt = 1;
                while (j + hgt < CellsPerChunk)
                {
                    bool ok = true;
                    for (int k = 0; k < w; k++)
                        if (usedWall[i + k, j + hgt] || !g.wall[cx0 + i + k, cy0 + j + hgt] ||
                            Mathf.Abs(g.h[cx0 + i + k, cy0 + j + hgt] - g.h[gx, gy]) >= 0.05f) { ok = false; break; }
                    if (!ok) break;
                    hgt++;
                }

                for (int jj = 0; jj < hgt; jj++)
                    for (int ii = 0; ii < w; ii++)
                        usedWall[i + ii, j + jj] = true;

                float hh = g.h[gx, gy];
                CreateBox(root, "Wall",
                    new Vector3(i + w * 0.5f - half, hh + 0.65f, j + hgt * 0.5f - half),
                    new Vector3(w, 1.3f, hgt), mat);
            }

        // 斜坡 / 平桥
        foreach (var ramp in g.ramps)
        {
            if (ramp.col != col || ramp.row != row) continue;
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "Ramp";
            go.transform.SetParent(root, false);
            // ramp.center 是世界坐标，父级区块在 Map_Root 下、区块中心不为零，
            // 所以必须换算成局部坐标再赋，否则斜坡会再叠一层区块中心偏移。
            go.transform.localPosition = root.InverseTransformPoint(ramp.center);
            go.transform.rotation = ramp.rot;
            go.transform.localScale = ramp.size;
            var mr = go.GetComponent<MeshRenderer>();
            if (mat != null) mr.sharedMaterial = mat;
        }

        // 柱子：同高合并（B 区里是 2×2 的方柱，合并后仍是一块）
        var usedPillar = new bool[CellsPerChunk, CellsPerChunk];
        for (int j = 0; j < CellsPerChunk; j++)
            for (int i = 0; i < CellsPerChunk; i++)
            {
                int gx = cx0 + i, gy = cy0 + j;
                if (usedPillar[i, j] || g.pillar[gx, gy] <= 0f) continue;
                float ph = g.pillar[gx, gy];

                int w = 1;
                while (i + w < CellsPerChunk && !usedPillar[i + w, j] &&
                       Mathf.Abs(g.pillar[cx0 + i + w, cy0 + j] - ph) < 0.01f &&
                       Mathf.Abs(g.h[cx0 + i + w, cy0 + j] - g.h[gx, gy]) < 0.05f) w++;
                int hgt = 1;
                while (j + hgt < CellsPerChunk)
                {
                    bool ok = true;
                    for (int k = 0; k < w; k++)
                        if (usedPillar[i + k, j + hgt] ||
                            Mathf.Abs(g.pillar[cx0 + i + k, cy0 + j + hgt] - ph) >= 0.01f ||
                            Mathf.Abs(g.h[cx0 + i + k, cy0 + j + hgt] - g.h[gx, gy]) >= 0.05f) { ok = false; break; }
                    if (!ok) break;
                    hgt++;
                }

                for (int jj = 0; jj < hgt; jj++)
                    for (int ii = 0; ii < w; ii++)
                        usedPillar[i + ii, j + jj] = true;

                float floorH = float.IsNaN(g.h[gx, gy]) ? 0f : g.h[gx, gy];
                CreateBox(root, "Pillar",
                    new Vector3(i + w * 0.5f - half, floorH + ph * 0.5f, j + hgt * 0.5f - half),
                    new Vector3(w, ph, hgt), mat);
            }
    }

    static GameObject CreateBox(Transform parent, string name, Vector3 localPos, Vector3 size, Material mat)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        go.transform.localScale = size;

        var mr = go.GetComponent<MeshRenderer>();
        if (mat != null) mr.sharedMaterial = mat;

        return go;
    }

    static void BuildBoundaryWalls(Transform parent)
    {
        float half = MapSize * 0.5f + 0.5f;
        const float h = 14f;
        for (int i = 0; i < 4; i++)
        {
            var go = new GameObject("Boundary_" + i);
            go.transform.SetParent(parent, false);
            var bc = go.AddComponent<BoxCollider>();
            if (i < 2)
            {
                go.transform.position = new Vector3(0f, h * 0.5f, i == 0 ? half : -half);
                bc.size = new Vector3(MapSize + 2f, h, 1f);
            }
            else
            {
                go.transform.position = new Vector3(i == 2 ? half : -half, h * 0.5f, 0f);
                bc.size = new Vector3(1f, h, MapSize + 2f);
            }
        }
    }

    // ------------------------------------------------------------------ 工具
    static int Manhattan(Vector2Int a, Vector2Int b) => Mathf.Abs(a.x - b.x) + Mathf.Abs(a.y - b.y);

    static void Shuffle<T>(List<T> list, System.Random rng)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = rng.Next(0, i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
