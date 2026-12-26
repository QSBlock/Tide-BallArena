using System;
using System.Collections.Generic;

namespace BallArena.Sim
{
    /// <summary>
    /// 地图生成（服务端权威版）：与 Unity 的 MapGenerator 同一套算法 ——
    /// BSP 分四区 → 各区算法 → 接缝 → 连通校验 → 出生点 → 崩塌顺序。
    /// 不生成网格；生成结果会序列化下发给客户端，客户端只负责画。
    /// </summary>
    public static class MapGen
    {
        struct Rect
        {
            public int x0, y0, x1, y1;   // 区块坐标，右下开区间
            public Rect(int x0, int y0, int x1, int y1) { this.x0 = x0; this.y0 = y0; this.x1 = x1; this.y1 = y1; }
            public int Area => (x1 - x0) * (y1 - y0);
            public float Cx => (x0 + x1) * 0.5f;
            public float Cy => (y0 + y1) * 0.5f;
        }

        public static MapData Build(int seed, int chunkCols, float wB = 0.35f, float wP = 0.25f, float wM = 0.20f, float wV = 0.20f)
        {
            chunkCols = M.ClampI(chunkCols, 12, 64);

            MapData map = null;
            float reach = 0f;

            for (int attempt = 0; attempt < 4; attempt++)
            {
                int s = seed + attempt * 7919;
                var rng = new Rng(s);
                map = new MapData(chunkCols);

                var rects = new List<Rect>();
                SplitRect(rng, new Rect(0, 0, chunkCols, chunkCols), rects);
                var zones = AssignZones(rng, rects, wB, wP, wM, wV);
                

                for (int i = 0; i < rects.Count; i++)
                    GenerateZone(map, rects[i], zones[i], new Rng(s + i * 3571));

                CarveGates(map, rects, new Rng(s + 13));
                Landmarks(map);
                reach = Reachable(map);
                if (reach >= 0.99f) break;
            }

            map.RebuildZones();
            map.CollectSpawnCandidates();
            map.ChunkDead = new bool[map.ChunkCount];
            map.ChunkWarn = new bool[map.ChunkCount];
            map.ChunkOrder = BuildChunkOrder(map, new Rng(seed + 99));
            return map;
        }

        // ------------------------------------------------------------ 分区
        static void SplitRect(Rng rng, Rect rect, List<Rect> outList, int mn = 3, int mx = 6, int depth = 0)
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

        static List<char> AssignZones(Rng rng, List<Rect> rects, float wB, float wP, float wM, float wV)
        {
            var weights = new[]{Math.Max(wB,0),Math.Max(wP,0),Math.Max(wM,0),Math.Max(wV,0)};
            if (weights.Sum() <= 0) weights = new[]{.35f,.25f,.2f,.2f};
            float scale = rects.Sum(r=>r.Area) / weights.Sum();
            var deficit = weights.Select(w=>w*scale).ToArray();
            var result = new char[rects.Count];
            foreach (int i in Enumerable.Range(0,rects.Count).OrderByDescending(i=>rects[i].Area + rng.NextDouble())) {
                int k = Array.IndexOf(deficit, deficit.Max());
                result[i] = "BPMV"[k];
                deficit[k] -= rects[i].Area;
            }
            return result.ToList();
        }

        // Gold at the final ring, jade on four flanks. Approach paths stay at ground level.
        static void Landmarks(MapData m)
        {
            int mid=m.Cols/2, d=Math.Max(3,m.Cols/4);
            void Road(int x,int z,int w,int h) => Carve(m,8*x+2,8*z+2,w,h);
            Road(mid-d,mid,16*d+4,4);
            Road(mid,mid-d,4,16*d+4);
            void Shrine(int c,int r,char zone)
            {
                int cx=c*8+4, cy=r*8+4;
                for(int y=cy-10;y<cy+10;y++)
                for(int x=cx-10;x<cx+10;x++) {
                    double a=Math.Abs(x+.5-cx), b=Math.Abs(y+.5-cy), dist=Math.Sqrt(a*a+b*b);
                    if(dist>9.8) continue;
                    bool lane=Math.Min(a,b)<2;
                    float height = dist<4 ? 0 : lane ? 0 : dist<6 ? .6f : dist<8 ? 1.2f : .6f;
                    SetH(m,x,y,height);
                    SetZone(m,x,y,dist<4 ? zone : lane ? 'C' : 'V');
                }
            }
            Shrine(mid,mid,'S');
            Shrine(mid-d,mid,'L'); Shrine(mid+d,mid,'L');
            Shrine(mid,mid-d,'L'); Shrine(mid,mid+d,'L');
        }

        // ------------------------------------------------------------ 各区分派
        static void GenerateZone(MapData map, Rect rect, char zone, Rng rng)
        {
            switch (zone)
            {
                case 'P': GenParkour(map, rect, rng); break;
                case 'M': GenMaze(map, rect, rng); break;
                case 'V': GenVertical(map, rect, rng); break;
                default: GenBig(map, rect, rng); break;
            }
        }

        static void SetH(MapData m, int x, int y, float h)
        {
            if (!m.In(x, y)) return;
            int i = m.Idx(x, y);
            m.H[i] = h;
            m.Flags[i] = (byte)((m.Flags[i] & 0xF0) | 0);
        }

        static void SetZone(MapData m, int x, int y, char z)
        {
            if (!m.In(x, y)) return;
            int i = m.Idx(x, y);
            int code = MapBlob.ZoneId(z);
            m.Flags[i] = (byte)((m.Flags[i] & 0x8F) | (code << 4));
            m.Zone[i] = z;
        }

        static void SetWall(MapData m, int x, int y, bool on)
        {
            if (!m.In(x, y)) return;
            int i = m.Idx(x, y);
            if (on) m.Flags[i] |= 2; else m.Flags[i] = (byte)(m.Flags[i] & ~2);
        }

        static void SetPillar(MapData m, int x, int y, float h)
        {
            if (!m.In(x, y)) return;
            int i = m.Idx(x, y);
            if (h > 0f) { m.Flags[i] |= 4; m.PillarQ[i] = (byte)M.ClampI((int)(h * 10f), 0, 255); }
            else { m.Flags[i] = (byte)(m.Flags[i] & ~4); m.PillarQ[i] = 0; }
        }

        static void SetRamp(MapData m, int x, int y, bool on)
        {
            if (!m.In(x, y)) return;
            int i = m.Idx(x, y);
            if (on) m.Flags[i] |= 8; else m.Flags[i] = (byte)(m.Flags[i] & ~8);
        }

        // ------------------------------------------------------------ B 大平台
        static void GenBig(MapData m, Rect rect, Rng rng)
        {
            int x0 = rect.x0 * MapData.CellsPerChunk, y0 = rect.y0 * MapData.CellsPerChunk;
            int x1 = rect.x1 * MapData.CellsPerChunk, y1 = rect.y1 * MapData.CellsPerChunk;

            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    SetH(m, x, y, 0f);
                    SetZone(m, x, y, 'B');
                }

            var placed = new List<(int x, int y)>();
            for (int attempt = 0; attempt < 80 && placed.Count < 3; attempt++)
            {
                if (x1 - x0 < 7 || y1 - y0 < 7) break;
                int x = rng.Next(x0 + 3, x1 - 3);
                int y = rng.Next(y0 + 3, y1 - 3);

                bool ok = true;
                foreach (var p in placed)
                    if ((p.x - x) * (p.x - x) + (p.y - y) * (p.y - y) < 36) { ok = false; break; }
                if (!ok) continue;
                placed.Add((x, y));

                if (rng.NextDouble() < 0.62)
                {
                    int size = rng.Next(0, 2) == 0 ? 4 : 5;
                    float hh = rng.Next(3) switch { 0 => 1.2f, 1 => 1.8f, _ => 2.4f };
                    for (int yy = y; yy < Math.Min(y + size, y1); yy++)
                        for (int xx = x; xx < Math.Min(x + size, x1); xx++)
                            SetH(m, xx, yy, hh);
                }
                else
                {
                    float ph = rng.Next(2) == 0 ? 2.5f : 3.5f;
                    for (int yy = y; yy < Math.Min(y + 2, y1); yy++)
                        for (int xx = x; xx < Math.Min(x + 2, x1); xx++)
                            SetPillar(m, xx, yy, ph);
                }
            }
        }

        // ------------------------------------------------------------ P 跑酷
        static void GenParkour(MapData m, Rect rect, Rng rng)
        {
            int w=(rect.x1-rect.x0)*8, h=(rect.y1-rect.y0)*8;
            bool turn=h>w;
            int length=Math.Max(w,h), width=Math.Min(w,h);
            int phase=rng.Next(0,2)*2-1;
            // Continuous winding low road and two fast lines of staggered stepping stones.
            for(int u=0;u<length;u++)
            for(int v=0;v<width;v++) {
                int x=rect.x0*8+(turn?v:u), y=rect.y0*8+(turn?u:v);
                double bend=phase*1.8*Math.Sin(u*Math.PI/12);
                double side=v+.5-width*.5-bend;
                int end=Math.Min(u,length-1-u);
                float top=float.NaN;
                char zone='P';
                if(end<3 || v<3 || v>=width-3) top=0;
                else if(Math.Abs(side)<2.1) {
                    top=.15f*Math.Min(6,end-2);
                    zone='C';
                }
                else {
                    double lane=Math.Abs(side)-width*.27;
                    int k=u/8;
                    double a=Math.Abs(u%8-3.5), b=Math.Abs(lane);
                    bool pad=k%2==0 ? a*a+b*b<11.5 : a+b<4.6 && a<3 && b<3.5;
                    if(pad) top=.65f*(1+Math.Min(k,(length-1-u)/8)%3);
                    if(u%16>=2 && u%16<=5 && Math.Abs(side)<width*.27) top=.75f;
                }
                SetH(m,x,y,top);
                SetZone(m,x,y,zone);
            }
        }

        static void GenMaze(MapData m, Rect rect, Rng rng)
        {
            int x0 = rect.x0 * MapData.CellsPerChunk, y0 = rect.y0 * MapData.CellsPerChunk;
            int x1 = rect.x1 * MapData.CellsPerChunk, y1 = rect.y1 * MapData.CellsPerChunk;

            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    SetH(m, x, y, 0f);
                    SetZone(m, x, y, 'M');
                }

            int cw = Math.Max(2, (x1 - x0) / 4);
            int ch = Math.Max(2, (y1 - y0) / 4);

            var we = new bool[cw + 1, ch];
            var ws = new bool[cw, ch + 1];
            for (int i = 0; i <= cw; i++) for (int j = 0; j < ch; j++) we[i, j] = true;
            for (int i = 0; i < cw; i++) for (int j = 0; j <= ch; j++) ws[i, j] = true;

            var visited = new bool[cw, ch];
            var stack = new Stack<(int x, int y)>();
            visited[0, 0] = true;
            stack.Push((0, 0));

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
                stack.Push((tx, ty));
            }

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

            for (int j = 0; j < ch; j++)
                for (int i = 0; i < cw; i++)
                {
                    int bx = x0 + i * 4, by = y0 + j * 4;
                    if (we[i, j] && bx >= x0 && bx < x1)
                        for (int y = by; y < Math.Min(by + 4, y1); y++) SetWall(m, bx, y, true);
                    if (ws[i, j] && by >= y0 && by < y1)
                        for (int x = bx; x < Math.Min(bx + 4, x1); x++) SetWall(m, x, by, true);
                }
        }

        // ------------------------------------------------------------ V 垂直差
        static void GenVertical(MapData m, Rect rect, Rng rng)
        {
            int x0 = rect.x0 * MapData.CellsPerChunk, y0 = rect.y0 * MapData.CellsPerChunk;
            int x1 = rect.x1 * MapData.CellsPerChunk, y1 = rect.y1 * MapData.CellsPerChunk;
            const int cell = 12;

            int bw = Math.Max(2, (x1 - x0) / cell);
            int bh = Math.Max(2, (y1 - y0) / cell);

            var lv = new float[bw, bh];
            for (int j = 0; j < bh; j++)
                for (int i = 0; i < bw; i++)
                {
                    float cx = (i + 0.5f) / bw * 2f - 1f;
                    float cy = (j + 0.5f) / bh * 2f - 1f;
                    float r = Math.Min(1f, MathF.Sqrt(cx * cx + cy * cy));
                    float centerness = 1f - r;

                    float w0 = 0.62f - 0.45f * centerness;
                    float w2 = 0.08f + 0.42f * centerness;
                    float w1 = Math.Max(0.05f, 1f - w0 - w2);
                    lv[i, j] = PickLevel(rng, w0, w1, w2);
                }

            for (int pass = 0; pass < 6; pass++)
            {
                bool changed = false;
                for (int j = 0; j < bh; j++)
                    for (int i = 0; i < bw; i++)
                    {
                        if (i + 1 < bw && M.Abs(lv[i + 1, j] - lv[i, j]) > 2.5f)
                        {
                            if (lv[i + 1, j] > lv[i, j]) lv[i, j] = lv[i + 1, j] - 2.5f;
                            else lv[i + 1, j] = lv[i, j] - 2.5f;
                            changed = true;
                        }
                        if (j + 1 < bh && M.Abs(lv[i, j + 1] - lv[i, j]) > 2.5f)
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
                    int ex = Math.Min(sx + cell, x1), ey = Math.Min(sy + cell, y1);
                    for (int y = sy; y < ey; y++)
                        for (int x = sx; x < ex; x++)
                        {
                            SetH(m, x, y, lv[i, j]);
                            SetZone(m, x, y, 'V');
                        }
                }

            for (int j = 0; j < bh; j++)
                for (int i = 0; i < bw; i++)
                {
                    if (i + 1 < bw && M.Abs(lv[i + 1, j] - lv[i, j]) > 2.4f)
                    {
                        float baseH = Math.Min(lv[i, j], lv[i + 1, j]);
                        int bx = Math.Min(x0 + (i + 1) * cell, x1 - 1);
                        int by = y0 + j * cell + rng.Next(2, Math.Max(3, cell - 2));
                        for (int k = 0; k < 2; k++)
                        {
                            int px = M.ClampI(bx - 1 + k, x0, x1 - 1);
                            for (int yy = by; yy < Math.Min(by + 2, y1); yy++)
                                SetH(m, px, yy, baseH + (k == 0 ? 1.0f : 1.8f));
                        }
                    }
                    if (j + 1 < bh && M.Abs(lv[i, j + 1] - lv[i, j]) > 2.4f)
                    {
                        float baseH = Math.Min(lv[i, j], lv[i, j + 1]);
                        int by = Math.Min(y0 + (j + 1) * cell, y1 - 1);
                        int bx = x0 + i * cell + rng.Next(2, Math.Max(3, cell - 2));
                        for (int k = 0; k < 2; k++)
                        {
                            int py = M.ClampI(by - 1 + k, y0, y1 - 1);
                            for (int xx = bx; xx < Math.Min(bx + 2, x1); xx++)
                                SetH(m, xx, py, baseH + (k == 0 ? 1.0f : 1.8f));
                        }
                    }
                }
        }

        static float PickLevel(Rng rng, float w0, float w1, float w2)
        {
            double r = rng.NextDouble() * (w0 + w1 + w2);
            if (r < w0) return 0f;
            if (r < w0 + w1) return 2.5f;
            return 5f;
        }

        // ------------------------------------------------------------ 接缝
        static void CarveGates(MapData m, List<Rect> rects, Rng rng)
        {
            for (int i = 0; i < rects.Count; i++)
                for (int j = i + 1; j < rects.Count; j++)
                {
                    var a = rects[i];
                    var b = rects[j];

                    if (a.x1 == b.x0 || b.x1 == a.x0)
                    {
                        int lo = Math.Max(a.y0, b.y0), hi = Math.Min(a.y1, b.y1);
                        if (hi - lo < 2) continue;
                        int bx = (a.x1 == b.x0 ? a.x1 : b.x1) * MapData.CellsPerChunk;
                        int by = rng.Next(lo * MapData.CellsPerChunk + 2,
                                          Math.Max(lo * MapData.CellsPerChunk + 3, hi * MapData.CellsPerChunk - 6));
                        Carve(m, bx - 8, by, 16, 4);
                    }
                    else if (a.y1 == b.y0 || b.y1 == a.y0)
                    {
                        int lo = Math.Max(a.x0, b.x0), hi = Math.Min(a.x1, b.x1);
                        if (hi - lo < 2) continue;
                        int by = (a.y1 == b.y0 ? a.y1 : b.y1) * MapData.CellsPerChunk;
                        int bx = rng.Next(lo * MapData.CellsPerChunk + 2,
                                          Math.Max(lo * MapData.CellsPerChunk + 3, hi * MapData.CellsPerChunk - 6));
                        Carve(m, bx, by - 8, 4, 16);
                    }
                }
        }

        static void Carve(MapData m, int x0, int y0, int w, int h)
        {
            for (int y = Math.Max(0, y0); y < Math.Min(m.Cells, y0 + h); y++)
                for (int x = Math.Max(0, x0); x < Math.Min(m.Cells, x0 + w); x++)
                {
                    SetH(m, x, y, 0f);
                    SetWall(m, x, y, false);
                    SetPillar(m, x, y, 0f);
                    SetZone(m, x, y, 'C');
                }
        }

        // ------------------------------------------------------------ 连通校验
        static float Reachable(MapData m)
        {
            int startX = -1, startY = -1;
            for (int y = 3; y < m.Cells - 3 && startX < 0; y++)
                for (int x = 3; x < m.Cells - 3; x++)
                    if (!float.IsNaN(m.H[m.Idx(x, y)])) { startX = x; startY = y; break; }
            if (startX < 0) return 0f;

            var seen = new bool[m.Cells, m.Cells];
            var stack = new Stack<(int x, int y)>();
            seen[startX, startY] = true;
            stack.Push((startX, startY));

            int reached = 1, total = 0;
            for (int i = 0; i < m.H.Length; i++) if (!float.IsNaN(m.H[i])) total++;

            int[] dx = { 1, -1, 0, 0 }, dy = { 0, 0, 1, -1 };
            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                float hc = m.H[m.Idx(cur.x, cur.y)];

                for (int k = 0; k < 4; k++)
                    for (int step = 1; step <= 3; step++)
                    {
                        int nx2 = cur.x + dx[k] * step, ny2 = cur.y + dy[k] * step;
                        if (nx2 < 0 || nx2 >= m.Cells || ny2 < 0 || ny2 >= m.Cells) break;
                        if (step > 1 && !float.IsNaN(m.H[m.Idx(cur.x + dx[k] * (step - 1), cur.y + dy[k] * (step - 1))])) break;
                        if (seen[nx2, ny2] || float.IsNaN(m.H[m.Idx(nx2, ny2)])) continue;
                        if (M.Abs(m.H[m.Idx(nx2, ny2)] - hc) > 2.6f) continue;

                        seen[nx2, ny2] = true;
                        reached++;
                        stack.Push((nx2, ny2));
                    }
            }

            return total > 0 ? (float)reached / total : 0f;
        }

        // ------------------------------------------------------------ 崩塌顺序（外圈向内）
        static int[] BuildChunkOrder(MapData m, Rng rng)
        {
            int n = m.ChunkCount;
            var order = new List<int>(n);
            for (int i = 0; i < n; i++) order.Add(i);

            float cx = (m.Cols - 1) * 0.5f, cy = (m.Rows - 1) * 0.5f;
            float RingOf(int idx)
            {
                int col = idx % m.Cols, row = idx / m.Cols;
                return M.Max(M.Abs(col - cx), M.Abs(row - cy));
            }

            order.Sort((a, b) => RingOf(b).CompareTo(RingOf(a)));

            int i2 = 0;
            while (i2 < order.Count)
            {
                float ring = RingOf(order[i2]);
                int j = i2;
                while (j < order.Count && M.Abs(RingOf(order[j]) - ring) < 0.01f) j++;

                for (int k = j - 1; k > i2; k--)
                {
                    int mm = rng.Next(i2, k + 1);
                    (order[k], order[mm]) = (order[mm], order[k]);
                }
                i2 = j;
            }

            return order.ToArray();
        }

        static int Manhattan((int x, int y) a, (int x, int y) b) => Math.Abs(a.x - b.x) + Math.Abs(a.y - b.y);
    }
}
