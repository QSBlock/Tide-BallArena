using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace BallArena.Sim
{
    /// <summary>
    /// 服务端权威地图：1 m 格子的高度场 + 墙 + 柱 + 斜坡标记 + 分区。
    /// 与 Unity 的 MapGenerator.Grid 同构（相同的生成算法），但**不生成 Mesh**。
    /// 生成后会序列化下发给客户端，客户端据此建图 —— 这样物理和视觉一定是同一张图。
    /// </summary>
    public sealed class MapData
    {
        public const int CellsPerChunk = 8;

        public int Cols;              // 区块数（正方形）
        public int Rows;
        public int Cells;             // Cols * CellsPerChunk
        public float ChunkSize = 8f;
        public float MapSize => Cells;

        public float[] H;             // NaN = 虚空
        public byte[] Flags;          // bit0 虚空, bit1 墙, bit2 柱, bit3 斜坡, bit4-6 分区
        public byte[] PillarQ;        // 柱高 ×10（0 = 无柱）
        public char[] Zone;

        public int[] ChunkOrder;      // 崩塌顺序（chunk 序号数组）

        public MapData(int cols)
        {
            Cols = cols;
            Rows = cols;
            Cells = cols * CellsPerChunk;
            H = new float[Cells * Cells];
            Flags = new byte[Cells * Cells];
            PillarQ = new byte[Cells * Cells];
            Zone = new char[Cells * Cells];
            for (int i = 0; i < H.Length; i++) H[i] = float.NaN;
        }

        // ------------------------------------------------------------ 索引
        public int Idx(int gx, int gy) => gy * Cells + gx;
        public bool In(int gx, int gy) => gx >= 0 && gy >= 0 && gx < Cells && gy < Cells;

        public static float CellCenterX(int gx, int cells) => gx + 0.5f - cells * 0.5f;
        public static float CellCenterZ(int gy, int cells) => gy + 0.5f - cells * 0.5f;

        public int CellXOf(float worldX) => M.ClampI((int)MathF.Floor(worldX + Cells * 0.5f), 0, Cells - 1);
        public int CellZOf(float worldZ) => M.ClampI((int)MathF.Floor(worldZ + Cells * 0.5f), 0, Cells - 1);

        /// <summary>
        /// 不做 clamp 的格索引。地图外必须用这个来判断 ——
        /// CellXOf 会把 x=-67 夹到 0，于是「地图外面」被当成边缘那一格，
        /// 球走出边界后还能被吸在空气上，或者反过来在边界上莫名其妙掉下去。
        /// </summary>
        public int CellXOfRaw(float worldX) => (int)MathF.Floor(worldX + Cells * 0.5f);
        public int CellZOfRaw(float worldZ) => (int)MathF.Floor(worldZ + Cells * 0.5f);

        public static int ChunkOf(int gx, int gy, int cells) =>
            M.ClampI(gy / CellsPerChunk, 0, cells / CellsPerChunk - 1) * (cells / CellsPerChunk) +
            M.ClampI(gx / CellsPerChunk, 0, cells / CellsPerChunk - 1);

        public int ChunkCount => Cols * Rows;

        /// <summary>区块是否已崩塌（崩塌后整块变虚空）</summary>
        public bool[] ChunkDead;
        public bool[] ChunkWarn;

        // ------------------------------------------------------------ 查询
        public bool IsVoid(int gx, int gy)
        {
            if (!In(gx, gy)) return true;
            int i = Idx(gx, gy);
            if (float.IsNaN(H[i])) return true;
            return ChunkDead != null && ChunkDead[ChunkOf(gx, gy, Cells)];
        }

        public bool IsWall(int gx, int gy)
        {
            if (!In(gx, gy)) return true;
            return (Flags[Idx(gx, gy)] & 2) != 0;
        }

        public float PillarH(int gx, int gy)
        {
            if (!In(gx, gy)) return 0f;
            int i = Idx(gx, gy);
            return (Flags[i] & 4) != 0 ? PillarQ[i] * 0.1f : 0f;
        }

        /// <summary>可站立面高度（虚空/墙返回 NaN）</summary>
        public float GroundTop(int gx, int gy)
        {
            if (IsVoid(gx, gy)) return float.NaN;
            int i = Idx(gx, gy);
            float h = H[i];
            // 墙格也返回地面高度：万一球被挤进墙格里，至少能站住，
            // 而不是失去支撑直接穿过地板掉进虚空（那是「穿地板」最常见的成因）。
            if ((Flags[i] & 2) != 0) return h;
            if ((Flags[i] & 4) != 0) h += PillarQ[i] * 0.1f;
            return h;
        }

        /// <summary>障碍顶部高度（墙 = 地面 + 1.3；柱 = 地面 + 柱高；无则 NaN）</summary>
        public float ObstacleTop(int gx, int gy)
        {
            if (IsVoid(gx, gy)) return float.NaN;
            int i = Idx(gx, gy);
            if ((Flags[i] & 2) != 0) return H[i] + 1.3f;
            if ((Flags[i] & 4) != 0) return H[i] + PillarQ[i] * 0.1f;
            return float.NaN;
        }

        public float ObstacleBottom(int gx, int gy)
        {
            if (!In(gx, gy)) return 0f;
            float h = H[Idx(gx, gy)];
            return float.IsNaN(h) ? 0f : h;
        }

        /// <summary>
        /// 地面板厚度。客户端 `MapGenerator.MeshChunk` 画的地板是 **0.6 m 厚的板**：
        /// 上沿 = H，下沿 = H - 0.6，**板下面什么都没有**（高台下方是空的，这是设计如此）。
        /// 服务端以前把整格当成「从地心到 H 的实心柱」，于是球钻不进高台下面的空间 —— 这里必须跟着视觉走。
        /// </summary>
        public const float SlabThickness = 0.6f;

        /// <summary>
        /// 这一格实心体的竖直区间 [bottom, top]（虚空格返回 false）：
        ///   墙   = [H, H + 1.3]      立在地面上
        ///   柱   = [H, H + 柱高]     立在（柱格自带的那块）地板上
        ///   地板 = [H - 0.6, H]      0.6 m 厚的板，下面没有实体
        /// </summary>
        public bool SolidSpan(int gx, int gy, out float bottom, out float top)
        {
            bottom = 0f;
            top = 0f;
            if (IsVoid(gx, gy)) return false;

            int i = Idx(gx, gy);
            float h = H[i];
            if ((Flags[i] & 2) != 0) { bottom = h; top = h + 1.3f; return true; }
            if ((Flags[i] & 4) != 0) { bottom = h; top = h + PillarQ[i] * 0.1f; return true; }

            bottom = h - SlabThickness;
            top = h;
            return true;
        }

        // ------------------------------------------------------------ 出生点
        public List<Vec3> SpawnCandidates = new();

        public void CollectSpawnCandidates()
        {
            SpawnCandidates.Clear();
            for (int y = 2; y < Cells - 2; y++)
                for (int x = 2; x < Cells - 2; x++)
                {
                    if (IsVoid(x, y) || IsWall(x, y) || PillarH(x, y) > 0f) continue;
                    if (Zone[Idx(x,y)] is 'S' or 'L') continue;
                    if (M.Abs(H[Idx(x, y)]) > 0.05f) continue;

                    bool clear = true;
                    for (int dy = -2; dy <= 2 && clear; dy++)
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            int nx = x + dx, ny = y + dy;
                            if (IsVoid(nx, ny) || IsWall(nx, ny) || PillarH(nx, ny) > 0f) { clear = false; break; }
                        }
                    if (!clear) continue;

                    SpawnCandidates.Add(new Vec3(CellCenterX(x, Cells), 0f, CellCenterZ(y, Cells)));
                }
        }

        public bool TryRandomSpawn(Rng rng, List<Vec3> used, float minDist, out Vec3 pos)
        {
            pos = Vec3.Zero;
            if (SpawnCandidates.Count == 0) return false;

            for (int attempt = 0; attempt < 600; attempt++)
            {
                var p = SpawnCandidates[rng.Next(0, SpawnCandidates.Count)];
                bool ok = true;
                for (int i = 0; i < used.Count; i++)
                    if (Vec3.DistanceFlat(used[i], p) < minDist) { ok = false; break; }
                if (!ok) continue;
                pos = p;
                return true;
            }
            pos = SpawnCandidates[rng.Next(0, SpawnCandidates.Count)];
            return true;
        }

        // ------------------------------------------------------------ 序列化
        /// <summary>
        /// 打包成客户端能直接用的字节流：2 字节头（Cols、CellsPerChunk）+ 每格 4 字节
        /// （高度 uint16 量化 0.01 m + flags + 柱高）。
        /// 128×128 格 = 64 KB，走 TCP 分块传，不做压缩（客户端不必依赖 gzip 实现）。
        /// </summary>
        public byte[] Serialize()
        {
            int n = Cells * Cells;
            var buf = new byte[MapBlob.ExpectedBytes(Cells)];
            buf[0] = (byte)Cols;
            buf[1] = (byte)CellsPerChunk;

            int off = MapBlob.HeaderBytes;
            for (int i = 0; i < n; i++)
            {
                // 高度量化/零点偏移/每格字节数都由共享的 MapBlob 定义（客户端按同一份解包）
                ushort hq = MapBlob.QuantHeight(H[i]);
                byte flags = Flags[i];
                // NaN 格就是虚空（地形的镂空）：QuantHeight 会写成 0，客户端解出来是 -10 m；
                // 必须同时带上 FlagVoid，客户端/服务器才会把这格当成空洞，而不是负高度地板。
                if (float.IsNaN(H[i])) flags |= MapBlob.FlagVoid;
                buf[off + 0] = (byte)(hq & 0xFF);
                buf[off + 1] = (byte)((hq >> 8) & 0xFF);
                buf[off + 2] = flags;
                buf[off + 3] = PillarQ[i];
                off += MapBlob.CellBytes;
            }
            return buf;
        }

        /// <summary>客户端/服务器解包（客户端用 Unity 侧同名实现）</summary>
        public static MapData Deserialize(byte[] blob)
        {
            if (blob == null || blob.Length < 6) throw new InvalidDataException("地图数据太短");

            int cols = blob[0];
            var map = new MapData(cols);
            int n = map.Cells * map.Cells;
            int expect = MapBlob.ExpectedBytes(map.Cells);
            if (blob.Length < expect) throw new InvalidDataException($"地图数据长度不符：{blob.Length} < {expect}");

            int off = MapBlob.HeaderBytes;
            for (int i = 0; i < n; i++)
            {
                ushort hq = (ushort)(blob[off] | (blob[off + 1] << 8));
                map.Flags[i] = blob[off + 2];
                map.PillarQ[i] = blob[off + 3];
                map.H[i] = ((map.Flags[i] & MapBlob.FlagVoid) != 0 || hq == 0)
                    ? float.NaN : MapBlob.DequantHeight(hq);
                off += MapBlob.CellBytes;
            }
            map.RebuildZones();
            map.CollectSpawnCandidates();
            return map;
        }

        public void RebuildZones()
        {
            for (int i = 0; i < Zone.Length; i++)
            {
                int z = (Flags[i] >> 4) & 0x7;
                Zone[i] = MapBlob.ZoneChar(z);
            }
        }
    }
}
