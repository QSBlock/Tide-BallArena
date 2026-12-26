using System;
using System.Collections.Generic;

namespace BallArena.Sim
{
    /// <summary>三维向量（float）。</summary>
    public struct Vec3
    {
        public float X, Y, Z;
        public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }

        public static readonly Vec3 Zero = new Vec3(0, 0, 0);

        public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3 operator -(Vec3 a) => new Vec3(-a.X, -a.Y, -a.Z);
        public static Vec3 operator *(Vec3 a, float s) => new Vec3(a.X * s, a.Y * s, a.Z * s);

        public float LengthSq => X * X + Y * Y + Z * Z;
        public float Length => MathF.Sqrt(X * X + Y * Y + Z * Z);

        public Vec3 Normalized
        {
            get { float l = Length; return l > 1e-6f ? new Vec3(X / l, Y / l, Z / l) : Zero; }
        }

        public Vec3 Flat => new Vec3(X, 0f, Z);

        public static float Distance(Vec3 a, Vec3 b) => (a - b).Length;
        public static float DistanceFlat(Vec3 a, Vec3 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

        public override string ToString() => string.Format("({0:F2},{1:F2},{2:F2})", X, Y, Z);
    }

    public static class M
    {
        public const float Gravity = -9.81f;
        public const float Pi = 3.14159265358979f;

        public static float Clamp(float v, float a, float b) => v < a ? a : (v > b ? b : v);
        public static int ClampI(int v, int a, int b) => v < a ? a : (v > b ? b : v);
        public static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
        public static float Max(float a, float b) => a > b ? a : b;
        public static float Min(float a, float b) => a < b ? a : b;
        public static float Abs(float a) => a < 0f ? -a : a;
        public static float Pow(float a, float b) => MathF.Pow(a, b);
        public static int RoundInt(float v) => (int)MathF.Round(v, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// 与 .NET / Mono 的 System.Random(seed) 同源的伪随机数发生器（Knuth 减法法）。
    /// 复制它只为一件事：同一 seed 生成同一张地图。
    /// </summary>
    public sealed class Rng
    {
        const int MBIG = int.MaxValue;
        const int MSEED = 161803398;

        readonly int[] _seedArray = new int[56];
        int _inext, _inextp;

        public Rng(int seed)
        {
            int subtraction = (seed == int.MinValue) ? int.MaxValue : Math.Abs(seed);
            int mj = MSEED - subtraction;
            _seedArray[55] = mj;
            int mk = 1;
            for (int i = 1; i < 55; i++)
            {
                int ii = (21 * i) % 55;
                _seedArray[ii] = mk;
                mk = mj - mk;
                if (mk < 0) mk += MBIG;
                mj = _seedArray[ii];
            }
            for (int k = 1; k < 5; k++)
            {
                for (int i = 1; i < 56; i++)
                {
                    _seedArray[i] -= _seedArray[1 + (i + 30) % 55];
                    if (_seedArray[i] < 0) _seedArray[i] += MBIG;
                }
            }
            _inext = 0;
            _inextp = 21;
        }

        int InternalSample()
        {
            if (++_inext >= 56) _inext = 1;
            if (++_inextp >= 56) _inextp = 1;
            int ret = _seedArray[_inext] - _seedArray[_inextp];
            if (ret == MBIG) ret--;
            if (ret < 0) ret += MBIG;
            _seedArray[_inext] = ret;
            return ret;
        }

        public double NextDouble() => InternalSample() * (1.0 / MBIG);
        public float NextFloat() => (float)NextDouble();
        public int Next() => InternalSample();
        public int Next(int maxExclusive) => Next(0, maxExclusive);

        public int Next(int minInclusive, int maxExclusive)
        {
            if (minInclusive == maxExclusive) return minInclusive;
            long range = (long)maxExclusive - minInclusive;
            if (range <= int.MaxValue) return (int)(minInclusive + (long)(NextDouble() * range));
            return minInclusive + (int)(NextDouble() * (double)range);
        }

        public float Range(float a, float b) => a + (b - a) * NextFloat();

        public void Shuffle<T>(IList<T> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = Next(0, i + 1);
                T tmp = list[i]; list[i] = list[j]; list[j] = tmp;
            }
        }
    }

    /// <summary>模拟用的全部数值（由服务器配置填充，改 server.json 即可改手感）。</summary>
    public sealed class SimSettings
    {
        // 地图
        public float BigWeight=.35f, ParkourWeight=.25f, MazeWeight=.2f, VerticalWeight=.2f;
        public int ChunkCols = 16;
        public int ChunkSize = 8;

        // 球
        public float MaxHealth = 60f;
        public float Radius = 0.5f;
        public float MoveForce = 16f;
        public float MaxSpeed = 11f;
        public float MoveDrag = 1.2f;
        public float JumpForce = 6f;
        public float HoverDuration = 0.5f;
        public float HoverGravityScale = 0.35f;
        public float SlamSpeed = 15f;
        public float SlamGravityScale = 3f;
        public float SlamMaxDamage = 35f;
        public float SlamMaxFallHeight = 4.5f;
        public float DamageExponent = 2f;
        public float SlamRecovery = 0.5f;
        public float SlamRadius = 4f;
        public float SlamExpandSpeed = 22f;
        public float SlamEdgeDamage = 0.3f;
        public float SlamFalloffExponent = 1f;
        public float SlamHeightTolerance = 1f;
        public float KnockbackForce = 12f;
        public float DashSpeed = 25f;
        public float DashDuration = 0.18f;
        public float DashCooldown = 1f;

        // 碰撞攻击
        public float MinContactDamage = 2f;
        public float MaxContactDamage = 10f;
        public float MinContactSpeed = 0.8f;
        public float FullContactSpeed = 12f;
        public float ContactCooldown = 0.8f;
        public float MinKnockback = 0.8f;
        public float MaxKnockback = 2f;
        public float StaggerTime = 0.22f;

        // 崩塌
        public bool CollapseEnabled = true;
        public float CollapseStartDelay = 30f;
        public int CollapseChunksPerWave = 20;
        public int CollapseWaves = 0;
        public int[] CollapseWaveChunks = null;   // 逐批块数列表；null/用完时用 CollapseChunksPerWave
        public float CollapseInterval = 7f;
        public float CollapseWarn = 3f;
        public bool CollapseRandomOrder = false;
        public float KillY = -8f;

        // 经验
        public ShrineRewards Shrines = new ShrineRewards();
        public bool XpEnabled = true;
        public float OrbInterval = 0.4f;
        public int OrbPerSpawn = 3;
        public int OrbMax = 260;
        public float OrbLifetime = 32f;
        public float OrbMagnetRange = 5f;
        public float OrbPickupRadius = 1.0f;
        public float OrbPickupRadiusBot = 0.85f;
        public float OrbNormalMin = 1, OrbNormalMax = 3;
        public float OrbBigChance = 0.12f, OrbBigMin = 4, OrbBigMax = 8;
        public float KillTransferRatio = 0.4f;
        public float TerrainKillTransferRatio = -1f;
        public float KillCreditWindow = 1.5f;

        // 升级曲线：索引 = 等级 - 1，值 = 升到该级所需的「累计」经验（和 server.json 的 xp.levelXpTable 对齐）。
        // 以前服务端根本没读这张表，写死成 xp / 25 —— 结果每级一样快，等级一眨眼就上去。
        public int[] LevelXpTable =
        {
            0, 25, 60, 110, 180, 270, 380, 520, 700, 920, 1200, 1550, 2000, 2600, 3400, 4400
        };
        /// <summary>表尾之后每级再追加多少累计经验（第一级追加量）</summary>
        public int OverflowStep = 1200;
        /// <summary>表尾之后每次追加量再涨多少（保持"后期越来越慢"，和 config 的 overflowGrowth 对齐）</summary>
        public int OverflowGrowth = 200;

        // 升级卡颜色抽样权重（相对权重，运行时会归一化）。
        // 只有当前卡池里存在该颜色时，这个颜色才参与抽样。
        public double CardBlueWeight = 0.70;
        public double CardPurpleWeight = 0.25;
        public double CardGoldWeight = 0.05;

        // 主动技能（卡牌只负责解锁；数值单独放配置，便于后续平衡）
        public float SkillCooldown = 8f;
        public float SkillRadius = 5f;
        public float SkillDamage = 24f;
        public float SkillKnockback = 14f;

        // AI
        public bool AiEnabled = true;
        public float AiMoveForce = 14f, AiMaxSpeed = 7f, AiDrag = 1.5f;
        public float AiAttackRange = 4f, AiAttackCooldown = 2.5f;
        public float AiSlamDamage = 18f;
        public float AiThreatRadius = 8f;

        public float Tick = 1f / 60f;
    }
}
