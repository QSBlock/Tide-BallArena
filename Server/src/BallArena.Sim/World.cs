using System;
using System.Collections.Generic;

namespace BallArena.Sim
{
    public struct InputState
    {
        public float MoveX, MoveZ;   // 世界空间方向（已归一化）
        public float Yaw;
        public byte Buttons;         // bit0 跳跃/下砸, bit1 冲刺
    }

    /// <summary>升级卡颜色分级：通用蓝 / 树节点紫 / 树最终节点金。</summary>
    public enum CardColor
    {
        Blue = 0,
        Purple = 1,
        Gold = 2
    }

    /// <summary>一条强化卡（来自服务器配置）</summary>
    public sealed class CardDef
    {
        public string Id, Name, Desc, Tree, Requires;
        public int Weight = 10, MaxStacks = 1;
        /// <summary>由卡池连通关系推导，不直接写在 JSON 里。</summary>
        public CardColor Color = CardColor.Blue;
        public List<(string stat, float value)> Effects = new();
    }

    /// <summary>卡池颜色规则：不在树里的通用卡=蓝，树节点=紫，树末端=金。</summary>
    public static class CardRules
    {
        public static void AssignColors(IList<CardDef> list)
        {
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                var c = list[i];
                if (string.IsNullOrEmpty(c.Tree))
                {
                    c.Color = CardColor.Blue;
                    continue;
                }
                bool hasChild = false;
                for (int j = 0; j < list.Count; j++)
                    if (list[j].Requires == c.Id) { hasChild = true; break; }
                c.Color = hasChild ? CardColor.Purple : CardColor.Gold;
            }
        }
    }

    public sealed class Ball
    {
        public int Id;
        public string Name = "";
        public bool IsBot;
        public int Slot;

        public Vec3 Pos, Vel;
        public float Yaw;
        public float Radius = 0.5f;

        public bool Grounded, Hovering, Slamming, Dashing, Alive = true;
        public float HoverTimer, SlamStartY, RecoverTimer, StaggerTimer, DashTimer, DashCd, ContactCd;

        /// <summary>
        /// 「刚刚自己跳起来、现在可以砸下去了」。
        /// 没有这个标志的话，球出生时 HoverTimer=0、Grounded=false、Vel.Y=0 三件事同时成立，
        /// 按下跳键就会被判成「空中下砸」—— AI 出生第一帧就以 15 m/s 砸进地面，
        /// 然后吃 0.5 秒硬直。这是 AI 开局就全灭的直接原因。
        /// </summary>
        public bool SlamArmed;

        /// <summary>
        /// 本帧积分之前的球底高度。地形吸附靠它做「扫掠」判定：
        /// 球底下落时会从 prevBottom 降到 bottom，只要途中越过某块地面就吸上去。
        /// 没有这个值，下落快的球（下砸 20 m/s → 每帧 0.33 m）会一步跨过
        /// 0.32 m 的吸附窗口，直接穿到地板底下去。
        /// </summary>
        public float PrevBottom;
        public Vec3 DashDir;

        public float Health, MaxHealth;
        public int Level = 1;
        public float Xp;
        public readonly Dictionary<string, int> Stacks = new();

        /// <summary>
        /// 等玩家选择的强化卡（最多 3 张）。
        /// PvP 下抽卡走网络：服务器发 EVT OFFER → 客户端弹三选一 → 回 PICK → 服务器应用。
        /// 单机/无客户端响应时由 OfferDeadline 超时自动选第一张，不会卡住升级。
        /// </summary>
        public List<CardDef> PendingOffer;
        public double OfferDeadline;

        /// <summary>
        /// 还没兑现的选卡次数。升级就 +1，选完一张才 -1。
        ///
        /// 以前是「升级就 OfferCards」，第二次升级会直接 Clear 掉上一批 ——
        /// 玩家连升两级只拿到一次强化，少掉的机会再也补不回来。
        /// 现在升级只攒次数，一批选完（PickCard）才会发下一批。
        /// </summary>
        public int PendingPicks;

        // 派生属性（由卡牌层数重算）
        public float DashGuard, SlamRefund, OrbCharge, LastStand;
        public float DamageMul = 1f;
        public float ContactMul = 1f;
        public float KnockbackMul = 1f;
        public float SlamRadiusMul = 1f;
        public float ToleranceAdd = 0f;
        public float MaxHealthMul = 1f;
        public float DamageTakenMul = 1f;
        public float MoveDragMul = 1f;
        public float MaxSpeedMul = 1f;
        public float MoveForceMul = 1f;
        public float JumpMul = 1f;
        public float HoverMul = 1f;
        public float SlamDamageMul = 1f;
        public float SlamExpandMul = 1f;
        public float DashSpeedMul = 1f;
        public float DashCdMul = 1f;
        public float BallScaleMul = 1f;
        public float PickupMul = 1f;
        public float XpGainMul = 1f;

        // 终局特殊增益
        public float Lifesteal = 0f;             // 造成伤害转化为治疗的比例
        public int ExtraJumps = 0;               // 空中可额外跳跃次数
        public int AirJumpsLeft = 0;             // 本次离地后还剩几次
        public float HealOnPickupChance = 0f;     // 吸取经验点时回血概率
        public float HealOnPickupAmount = 0f;     // 触发时回复的生命值
        public bool SkillUnlocked = false;        // R 键主动技能
        public float SkillCd = 0f;                // 剩余冷却（秒）

        // 地形杀记录的是击退链，独立于扣血。连续坠落时不消耗离地窗口。
        internal int pusher = -1;
        internal double pushTime;
        internal bool airborneAfterPush;
        internal float groundedAfterPush;

        public int Rank;
        public int Kills;

        public InputState Input;
        public byte PrevButtons;
        /// <summary>外部大脑正在接管：true 时跳过内置 BotThink，直接执行已写入的 Input。</summary>
        public bool ExternalControlled;

        public float Drag => 1.2f * MoveDragMul;
    }

    public sealed class Shockwave
    {
        public Vec3 Center;
        public int OwnerId;
        public float Radius, MaxRadius, Speed, Damage, EdgeMul, Falloff, Knockback, Tolerance;
        public readonly HashSet<int> Hit = new();
        public readonly List<(int id, float dist)> Targets = new();
    }

    public sealed class Orb
    {
        public int Id;
        public Vec3 Pos;
        public float Xp;
        public bool Big;
        public double ExpireAt;
    }

    public sealed class World
    {
        public MapData Map;
        public SimSettings Cfg = new SimSettings();
        public List<CardDef> Cards = new();

        public readonly List<Ball> Balls = new();
        public readonly List<Shockwave> Waves = new();
        public readonly List<Orb> Orbs = new();
        public readonly List<string> Events = new();

        public Rng Rng;
        public int Tick;
        public double Time;
        public int Seed;

        public bool CollapseRunning;
        public double NextWaveAt;
        public double WarnUntil;
        readonly Queue<int> collapseQueue = new();
        readonly List<int> orbEligible = new();   // SpawnCandidates 里仍可落经验点的候选（未塌、未预警）
        int waveIndex;
        public readonly HashSet<int> WarnChunks = new();

        public bool MatchOver;
        public string Winner = "";
        /// <summary>胜者的球 id（-1 = 未知）。客户端用它判断「是不是我赢了」。</summary>
        public int WinnerId = -1;

        public double OrbTimer;
        public int NextOrbId = 1;
        int nextBotId = 1;

        // ------------------------------------------------------------------ 构建
        public void Build(int seed, int chunkCols, int playerSlots, int botSlots)
        {
            Seed = seed;
            Rng = new Rng(seed);
            Map = MapGen.Build(seed, chunkCols, Cfg.BigWeight, Cfg.ParkourWeight, Cfg.MazeWeight, Cfg.VerticalWeight);
            Shrines.Clear();
            for (int i=0;i<Map.ChunkCount;i++) {
                int x=i%Map.Cols*8+4,z=i/Map.Cols*8+4;
                char kind=Map.Zone[Map.Idx(x,z)];
                if(kind is 'S' or 'L') Shrines.Add(new Shrine {Chunk=i, Kind=kind, X=x-Map.Cells/2, Z=z-Map.Cells/2});
            }
            Map.ChunkDead = new bool[Map.ChunkCount];
            Map.ChunkWarn = new bool[Map.ChunkCount];

            Balls.Clear();
            Waves.Clear();
            Orbs.Clear();
            Events.Clear();

            var used = new List<Vec3>();
            float minDist = Math.Max(10f, Map.MapSize * 0.22f);

            // 至少 1 个球：以前写的是 Math.Max(2, ...)，于是「1 个真人 + 关掉 AI」也会凭空多出一颗 AI 球
            int total = Math.Max(1, playerSlots + botSlots);
            for (int i = 0; i < total; i++)
            {
                Map.TryRandomSpawn(Rng, used, minDist, out var p);
                p.Y += 1.2f;
                used.Add(p);

                var b = new Ball
                {
                    Id = i,
                    Name = i < playerSlots ? "玩家" + (i + 1) : "AI" + (i - playerSlots + 1),
                    IsBot = i >= playerSlots,
                    Slot = i,
                    Pos = p,
                    Yaw = 0f,
                    Health = Cfg.MaxHealth,
                    MaxHealth = Cfg.MaxHealth,
                    Radius = Cfg.Radius
                };
                Balls.Add(b);
            }
            nextBotId = playerSlots;

            // 崩塌队列
            collapseQueue.Clear();
            foreach (int c in Map.ChunkOrder) collapseQueue.Enqueue(c);
            CollapseRunning = Cfg.CollapseEnabled;
            NextWaveAt = Time + Cfg.CollapseStartDelay;
            waveIndex = 0;

            OrbTimer = 0;
            RefreshOrbEligibility();
            if (Cfg.XpEnabled)
                for (int i = 0; i < Math.Min(80, Cfg.OrbMax); i++) SpawnOrb();

            MatchOver = false;
            Winner = "";
            WinnerId = -1;
        }

        public Ball GetBall(int id)
        {
            for (int i = 0; i < Balls.Count; i++) if (Balls[i].Id == id) return Balls[i];
            return null;
        }

        // ------------------------------------------------------------------ 主循环
        public void Step()
        {
            float dt = Cfg.Tick;
            Time += dt;
            Tick++;

            // 结算之后物理照跑 —— 那 10 秒里玩家还要能自由移动。
            // 以前这里一开头就是 if (MatchOver) return，整个模拟停摆，
            // 客户端收到的位置永远不变，看起来就是「定住了」。
            foreach (var b in Balls)
            {
                if (!b.Alive) continue;
                ApplyInput(b, dt);
                Integrate(b, dt);
                UpdateFallCredit(b, dt);
            }
            foreach (var b in Balls)
            {
                if (b.Alive && b.Pos.Y < Cfg.KillY) Kill(b, -1, true);
            }

            ResolveBallCollisions();
            StepWaves(dt);

            // 结算后不再崩塌、不再刷经验、不再判胜负（地图和结果都定格）
            if (MatchOver) return;

            StepCollapse();
            StepShrines(dt);
            if (Cfg.XpEnabled) StepOrbs(dt);
            StepOffers();
            CheckMatchEnd();
        }

        // ------------------------------------------------------------------ 输入 → 动作
        void ApplyInput(Ball b, float dt)
        {
            if (b.IsBot && !b.ExternalControlled) { BotThink(b, dt); }

            byte pressed = (byte)(b.Input.Buttons & ~b.PrevButtons);
            b.PrevButtons = b.Input.Buttons;

            bool recovering = b.RecoverTimer > 0f;

            if ((pressed & 1) != 0 && !recovering)
            {
                if (b.Grounded) Jump(b);
                // 二段跳优先于下砸：还有空中跳跃次数时先跳；次数用完后再按跳才砸。
                else if (!b.Slamming && b.ExtraJumps > 0 && b.AirJumpsLeft > 0) AirJump(b);
                // AI 只在自己跳起来之后才会砸下去；玩家保留「空中任意时刻都能下砸」的手感
                else if (!b.Slamming && (b.SlamArmed || !b.IsBot)) Slam(b);
            }

            if ((pressed & 2) != 0 && b.Grounded && !b.Dashing && !recovering && b.DashCd <= 0f)
                StartDash(b);

            // bit2：R 键主动技能（只有拿到终局特殊卡才解锁）
            if ((pressed & 4) != 0 && b.SkillUnlocked && b.Grounded && !recovering && b.SkillCd <= 0f)
                CastSkill(b);

            if (b.Hovering)
            {
                b.HoverTimer -= dt;
                if (b.HoverTimer <= 0f) b.Hovering = false;
            }

            if (b.DashCd > 0f) b.DashCd -= dt;
            if (b.SkillCd > 0f) b.SkillCd -= dt;
            if (b.RecoverTimer > 0f) b.RecoverTimer -= dt;
            if (b.StaggerTimer > 0f) b.StaggerTimer -= dt;
            if (b.ContactCd > 0f) b.ContactCd -= dt;

            // 落地/贴地（含台阶吸附）时补满空中跳跃次数
            if (b.Grounded) b.AirJumpsLeft = b.ExtraJumps;
        }

        void Jump(Ball b)
        {
            b.pusher = -1;
            b.Vel = new Vec3(b.Vel.X, Cfg.JumpForce * b.JumpMul, b.Vel.Z);
            b.Hovering = true;
            b.HoverTimer = Cfg.HoverDuration * b.HoverMul;
            b.Slamming = false;
            b.SlamArmed = true;
        }

        /// <summary>二段跳：消耗一次空中跳跃次数，可以重置下落速度。</summary>
        void AirJump(Ball b)
        {
            b.AirJumpsLeft = Math.Max(0, b.AirJumpsLeft - 1);
            b.Vel = new Vec3(b.Vel.X, Cfg.JumpForce * b.JumpMul, b.Vel.Z);
            b.Hovering = true;
            b.HoverTimer = Cfg.HoverDuration * b.HoverMul;
            b.Slamming = false;
            b.SlamArmed = true;
        }

        void Slam(Ball b)
        {
            b.Hovering = false;
            b.Slamming = true;
            b.SlamArmed = false;
            b.SlamStartY = b.Pos.Y;
            b.Vel = new Vec3(b.Vel.X * 0.2f, -Cfg.SlamSpeed, b.Vel.Z * 0.2f);
        }

        void StartDash(Ball b)
        {
            b.pusher = -1;
            b.Dashing = true;
            b.DashTimer = Cfg.DashDuration;
            b.DashCd = Cfg.DashCooldown * b.DashCdMul;

            var dir = new Vec3(b.Input.MoveX, 0f, b.Input.MoveZ);
            if (dir.LengthSq < 0.01f) dir = new Vec3(MathF.Sin(b.Yaw), 0f, MathF.Cos(b.Yaw));
            b.DashDir = dir.Normalized;
        }

        void SlamImpact(Ball b)
        {
            b.Slamming = false;
            b.Vel = Vec3.Zero;

            float fall = M.Max(0f, b.SlamStartY - b.Pos.Y);
            float damage = 0f;
            if (Cfg.SlamMaxFallHeight > 0.0001f)
            {
                float a = (Cfg.SlamMaxDamage * b.SlamDamageMul) / M.Pow(Cfg.SlamMaxFallHeight, Cfg.DamageExponent);
                damage = a * M.Pow(fall, Cfg.DamageExponent);
            }
            damage = M.Clamp(damage, 0f, Cfg.SlamMaxDamage * b.SlamDamageMul) * M.Max(0f, b.DamageMul);

            SpawnWave(b, damage);
            if(damage>=8f) b.DashCd=Math.Max(0,b.DashCd-b.SlamRefund);
            b.RecoverTimer = Cfg.SlamRecovery;
            Events.Add(EvtLine.Slam(b.Id, b.Pos.X, b.Pos.Y, b.Pos.Z, Cfg.SlamRadius * b.SlamRadiusMul, M.Clamp01(damage / 35f)));
        }

        void SpawnWave(Ball owner, float damage)
        {
            AddShockwave(owner, damage,
                Cfg.SlamRadius * owner.SlamRadiusMul,
                Cfg.SlamExpandSpeed * owner.SlamExpandMul,
                Cfg.SlamEdgeDamage, Cfg.SlamFalloffExponent,
                Cfg.KnockbackForce, Cfg.SlamHeightTolerance + owner.ToleranceAdd);
        }

        /// <summary>R 键主动技能：落地释放一圈独立冲击波。</summary>
        void CastSkill(Ball owner)
        {
            owner.SkillCd = Math.Max(0.1f, Cfg.SkillCooldown);
            float damage = Math.Max(0f, Cfg.SkillDamage) * M.Max(0f, owner.DamageMul);
            AddShockwave(owner, damage,
                Math.Max(0.1f, Cfg.SkillRadius) * owner.SlamRadiusMul,
                Cfg.SlamExpandSpeed * owner.SlamExpandMul,
                Cfg.SlamEdgeDamage, Cfg.SlamFalloffExponent,
                Math.Max(0f, Cfg.SkillKnockback), Cfg.SlamHeightTolerance + owner.ToleranceAdd);

            Events.Add(EvtLine.Slam(owner.Id, owner.Pos.X, owner.Pos.Y, owner.Pos.Z,
                Math.Max(0.1f, Cfg.SkillRadius) * owner.SlamRadiusMul, M.Clamp01(damage / 35f)));
        }

        void AddShockwave(Ball owner, float damage, float maxRadius, float speed,
            float edgeMul, float falloff, float knockback, float tolerance)
        {
            var w = new Shockwave
            {
                Center = new Vec3(owner.Pos.X, owner.Pos.Y + 0.05f, owner.Pos.Z),
                OwnerId = owner.Id,
                Radius = 0f,
                MaxRadius = maxRadius,
                Speed = speed,
                Damage = damage,
                EdgeMul = edgeMul,
                Falloff = falloff,
                Knockback = knockback,
                Tolerance = tolerance
            };

            foreach (var t in Balls)
            {
                if (!t.Alive || t.Id == owner.Id) continue;
                float d = Vec3.DistanceFlat(t.Pos, w.Center);
                if (d <= w.MaxRadius) w.Targets.Add((t.Id, d));
            }
            Waves.Add(w);
        }

        // ------------------------------------------------------------------ 物理
        void Integrate(Ball b, float dt)
        {
            b.PrevBottom = b.Pos.Y - b.Radius;      // 扫掠起点（必须在改 Y 之前）

            const float g = -9.81f;
            float gScale = b.Slamming ? Cfg.SlamGravityScale : (b.Hovering ? Cfg.HoverGravityScale : 1f);
            b.Vel.Y += g * gScale * dt;

            if (b.Dashing)
            {
                b.DashTimer -= dt;
                b.Vel = new Vec3(b.DashDir.X * Cfg.DashSpeed * b.DashSpeedMul, b.Vel.Y, b.DashDir.Z * Cfg.DashSpeed * b.DashSpeedMul);
                if (b.DashTimer <= 0f) b.Dashing = false;
            }
            else if (!b.Slamming && b.RecoverTimer <= 0f && b.StaggerTimer <= 0f)
            {
                var dir = new Vec3(b.Input.MoveX, 0f, b.Input.MoveZ);
                if (dir.LengthSq > 0.01f)
                {
                    dir = dir.Normalized;
                    b.Vel.X += dir.X * Cfg.MoveForce * b.MoveForceMul * dt;
                    b.Vel.Z += dir.Z * Cfg.MoveForce * b.MoveForceMul * dt;
                }

                float damp = M.Clamp01(1f - b.Drag * dt);
                b.Vel.X *= damp;
                b.Vel.Z *= damp;

                float flat = MathF.Sqrt(b.Vel.X * b.Vel.X + b.Vel.Z * b.Vel.Z);
                float maxSpd = Cfg.MaxSpeed * b.MaxSpeedMul;
                if (flat > maxSpd)
                {
                    float k = maxSpd / flat;
                    b.Vel.X *= k;
                    b.Vel.Z *= k;
                }
            }

            // 水平位移分步推进：冲刺 25 m/s 时单帧位移 0.42 m，一步走过去球心会深入墙格，
            // 推出方向一错就被推到墙的另一侧，那边没有地面 → 直接「穿过地板掉下去」（实测过）。
            var horiz = new Vec3(b.Vel.X, 0f, b.Vel.Z) * dt;
            float hlen = horiz.Length;
            int steps = M.ClampI((int)MathF.Ceiling(hlen / 0.12f), 1, 10);
            for (int i = 0; i < steps; i++)
            {
                b.Pos.X += horiz.X / steps;
                b.Pos.Z += horiz.Z / steps;
                StepUpAssist(b);                        // 矮台阶：抬上去
                SeparateMap(b, allowStepUp: false);
            }

            bool wasGrounded = b.Grounded;
            b.Pos.Y += b.Vel.Y * dt;

            LandOnBoxes(b, wasGrounded);        // 竖直落地（扫掠）
            SeparateMap(b, allowStepUp: false); // 侧面/头顶残余穿透

            // 地图边缘不设隐形墙：走出去就是悬崖，掉到 killY 判死。
        }
        /// <summary>
        /// 测试用：在某个位置跑一次球-盒分离，返回分离后的位置（用临时球，不改世界状态）。
        /// 用来验证「球在高台下方能不能钻过去」这种没法靠普通 Step 稳定复现的情形。
        /// </summary>
        public Vec3 DebugPushOut(Vec3 pos, float radius, bool grounded = true)
        {
            var tmp = new Ball { Id = -1, Pos = pos, Radius = radius, PrevBottom = pos.Y - radius, Grounded = grounded };
            SeparateMap(tmp, allowStepUp: grounded);
            return tmp.Pos;
        }
        /// <summary>球「能自己爬上去」的最大台阶高度（米）。分离和落地共用这一个数。</summary>
        public const float StepUpHeight = 0.65f;

        // ================================================================== 地图碰撞
        //
        // 这里是球和地图**唯一**的碰撞入口。以前是三套手写规则：PushOutOfBlocks（水平推出）、
        // ResolveTerrain（地形吸附）、外加一段「抬头撞板」，各自带自己的阈值（0.32 / 0.65 / 0.06…）。
        // 那三套规则的共同问题：它们描述的不是「球和盒子的体积关系」，而是「格子高度 + 一堆特例」，
        // 所以每修一个症状就要再调一个阈值，永远逼近不了客户端画出来的东西。
        //
        // 现在几何只有一份：MapData.SolidSpan（墙 [H,H+1.3]、柱 [H,H+柱高]、地板 [H-0.6,H]），
        // 碰撞直接对它做**精确的球-盒最近点分离**，模型和碰撞箱在数学上就是同一件事。

        /// <summary>
        /// 球心到格子实心盒的最近点分离（3D）。
        /// allowStepUp = 站地上的球撞到矮台阶时「抬上去」而不是「推回来」（这才是球能滚上小台阶的原因）。
        /// </summary>
        /// <summary>排查用：非 null 时每次球-盒接触都会回调一行说明</summary>
        public static System.Action<string> DebugContact;

        /// <summary>
        /// 台阶辅助：站地上的球朝矮台面走过去时，把它抬到台面上。
        ///
        /// 为什么单开一步：球是半径 0.5 的球，滚向 0.4 m 台阶时球心在台阶外 0.49 m 就已经贴上了，
        /// 而精确分离只会把它顶回去 —— 光靠分离永远爬不上台阶（实测：球在台阶边来回抖）。
        /// 条件：接地 + 正在朝那个格子走 + 台顶高差 ≤ StepUpHeight。
        /// </summary>
        void StepUpAssist(Ball b)
        {
            if (!b.Grounded) return;

            float vx = b.Vel.X, vz = b.Vel.Z;
            float sp = MathF.Sqrt(vx * vx + vz * vz);
            if (sp < 0.2f) return;
            vx /= sp; vz /= sp;

            float r = b.Radius;
            float bottom = b.Pos.Y - r;
            int cx = Map.CellXOf(b.Pos.X), cz = Map.CellZOf(b.Pos.Z);

            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int gx = cx + dx, gz = cz + dz;
                    if (!Map.SolidSpan(gx, gz, out float boxBottom, out float boxTop)) continue;
                    if (boxTop <= bottom + 0.01f) continue;
                    if (boxTop - bottom > StepUpHeight) continue;

                    float minX = gx - Map.Cells * 0.5f, maxX = minX + 1f;
                    float minZ = gz - Map.Cells * 0.5f, maxZ = minZ + 1f;
                    float qx = M.Clamp(b.Pos.X, minX, maxX);
                    float qz = M.Clamp(b.Pos.Z, minZ, maxZ);
                    float hx = b.Pos.X - qx, hz = b.Pos.Z - qz;
                    float hd = MathF.Sqrt(hx * hx + hz * hz);
                    if (hd > r) continue;

                    float toX = (minX + maxX) * 0.5f - b.Pos.X;
                    float toZ = (minZ + maxZ) * 0.5f - b.Pos.Z;
                    float tl = MathF.Sqrt(toX * toX + toZ * toZ);
                    if (tl > 1e-4f && (toX / tl) * vx + (toZ / tl) * vz < 0.25f) continue;

                    b.Pos.Y = boxTop + r;
                    if (b.Vel.Y < 0f) b.Vel.Y = 0f;
                    b.Grounded = true;

                    float want = r - 0.08f;
                    if (hd > want && hd > 1e-4f)
                    {
                        float k = (hd - want) / hd;
                        b.Pos.X -= hx * k;
                        b.Pos.Z -= hz * k;
                    }
                    return;
                }
        }

        void SeparateMap(Ball b, bool allowStepUp)
        {
            float r = b.Radius;

            // 两遍：同时压在两个格子的夹角上时，一遍推完另一边可能又插进去
            for (int pass = 0; pass < 2; pass++)
            {
                bool touched = false;
                int cx = Map.CellXOf(b.Pos.X), cz = Map.CellZOf(b.Pos.Z);

                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int gx = cx + dx, gz = cz + dz;
                        if (!Map.SolidSpan(gx, gz, out float boxBottom, out float boxTop)) continue;

                        float minX = gx - Map.Cells * 0.5f, maxX = minX + 1f;
                        float minZ = gz - Map.Cells * 0.5f, maxZ = minZ + 1f;

                        // 球心到盒子的最近点 → 分离方向就是这个向量
                        float qx = M.Clamp(b.Pos.X, minX, maxX);
                        float qy = M.Clamp(b.Pos.Y, boxBottom, boxTop);
                        float qz = M.Clamp(b.Pos.Z, minZ, maxZ);
                        float ox = b.Pos.X - qx, oy = b.Pos.Y - qy, oz = b.Pos.Z - qz;
                        float d2 = ox * ox + oy * oy + oz * oz;
                        DebugContact?.Invoke($"  接触 格({gx},{gz}) 盒=[{boxBottom:F2},{boxTop:F2}] 球底={(b.Pos.Y - r):F2} d2={d2:F4} 接地={b.Grounded} stepUp={allowStepUp}");
                        if (d2 >= r * r - 1e-6f) continue;      // 没碰上
                        DebugContact?.Invoke($"    >>> 命中 格({gx},{gz}) 盒=[{boxBottom:F2},{boxTop:F2}] 球=({b.Pos.X:F2},{b.Pos.Y:F2},{b.Pos.Z:F2}) d={MathF.Sqrt(d2):F3} 接地={b.Grounded} stepUp={allowStepUp} 高差={(boxTop - (b.Pos.Y - r)):F2}");

                        float bottom = b.Pos.Y - r;

                        // 矮台阶：站地上的球，球底在台阶顶下方 ≤ StepUpHeight，且球心还没高过台阶顶
                        // → 抬到台阶顶上继续走。放在分离之前，否则会被当成侧墙推回来（这就是
                        //   「0.4 m 的坎上不去」和「走进方块里」两种症状来回跳的原因）。
                        if (allowStepUp && b.Grounded && b.Pos.Y < boxTop
                            && bottom < boxTop && boxTop - bottom <= StepUpHeight)
                        {
                            b.Pos.Y = boxTop + r;
                            if (b.Vel.Y < 0f) b.Vel.Y = 0f;
                            b.Grounded = true;
                            touched = true;
                            continue;
                        }

                        if (d2 > 1e-8f)
                        {
                            float dist = MathF.Sqrt(d2);
                            float push = r - dist;
                            float nx = ox / dist, ny = oy / dist, nz = oz / dist;
                            b.Pos.X += nx * push;
                            b.Pos.Y += ny * push;
                            b.Pos.Z += nz * push;
                            KillVelocityAlong(b, nx, ny, nz);
                        }
                        else
                        {
                            // 球心陷进盒子里（只可能出现在极端情况）：沿最小穿透轴顶出去
                            float px = M.Min(b.Pos.X - minX, maxX - b.Pos.X);
                            float py = M.Min(b.Pos.Y - boxBottom, boxTop - b.Pos.Y);
                            float pz = M.Min(b.Pos.Z - minZ, maxZ - b.Pos.Z);

                            if (py <= px && py <= pz)
                            {
                                if (b.Pos.Y - boxBottom < boxTop - b.Pos.Y) { b.Pos.Y = boxBottom - r; KillVelocityAlong(b, 0f, -1f, 0f); }
                                else { b.Pos.Y = boxTop + r; KillVelocityAlong(b, 0f, 1f, 0f); }
                            }
                            else if (px <= pz)
                            {
                                float cxm = (minX + maxX) * 0.5f;
                                bool left = b.Pos.X < cxm;
                                b.Pos.X = left ? minX - r : maxX + r;
                                KillVelocityAlong(b, left ? -1f : 1f, 0f, 0f);
                            }
                            else
                            {
                                float czm = (minZ + maxZ) * 0.5f;
                                bool near = b.Pos.Z < czm;
                                b.Pos.Z = near ? minZ - r : maxZ + r;
                                KillVelocityAlong(b, 0f, 0f, near ? -1f : 1f);
                            }
                        }
                        touched = true;
                    }

                if (!touched) break;
            }
        }

        /// <summary>沿分离法线吃掉速度分量：朝下推 → 落地；朝上推 → 撞头；其余 → 撞墙</summary>
        static void KillVelocityAlong(Ball b, float nx, float ny, float nz)
        {
            if (ny > 0.7f)
            {
                b.Grounded = true;
                b.SlamArmed = false;
                if (b.Vel.Y < 0f) b.Vel.Y = 0f;
            }
            else if (ny < -0.7f)
            {
                if (b.Vel.Y > 0f) b.Vel.Y = 0f;          // 头顶撞到板底
            }
            else
            {
                float vn = b.Vel.X * nx + b.Vel.Z * nz;
                if (vn < 0f)
                {
                    b.Vel.X -= vn * nx;
                    b.Vel.Z -= vn * nz;
                }
            }
        }

        /// <summary>球心到这一格的水平 AABB 是否在 reach 之内（落地判定用，不参与分离）</summary>
        bool OverlapXZ(Ball b, int gx, int gz, float reach)
        {
            float minX = gx - Map.Cells * 0.5f, maxX = minX + 1f;
            float minZ = gz - Map.Cells * 0.5f, maxZ = minZ + 1f;
            float qx = M.Clamp(b.Pos.X, minX, maxX);
            float qz = M.Clamp(b.Pos.Z, minZ, maxZ);
            float dx = b.Pos.X - qx, dz = b.Pos.Z - qz;
            return dx * dx + dz * dz <= reach * reach;
        }

        /// <summary>
        /// 竖直落地（扫掠式）：本帧球底从 PrevBottom 落到 bottom，跨过哪个盒顶就站到哪个上面。
        ///
        /// 必须扫掠：下砸时一帧位移 0.39 m，比分帧判断的窗口还大，只判「当前是否贴着地面」会直接穿过去。
        /// 这里只认「这一帧真的跨过了顶面」（prevBottom ≥ 顶面 ≥ bottom），所以贴着墙走过时不会被吸上去。
        /// </summary>
        void LandOnBoxes(Ball b, bool wasGrounded)
        {
            if (b.Vel.Y > 0.05f)               // 上升中不吸附
            {
                b.Grounded = false;
                return;
            }

            float r = b.Radius;
            float bottom = b.Pos.Y - r;
            float prevBottom = b.PrevBottom;
            float lowest = M.Min(bottom, prevBottom);
            float highest = M.Max(bottom, prevBottom) + 0.02f;

            float bestTop = float.NegativeInfinity;
            int cx = Map.CellXOf(b.Pos.X), cz = Map.CellZOf(b.Pos.Z);

            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int gx = cx + dx, gz = cz + dz;
                    if (!Map.SolidSpan(gx, gz, out float boxBottom, out float boxTop)) continue;
                    if (boxTop > highest) continue;          // 这一帧还没落到那儿
                    if (boxTop < lowest) continue;           // 早就穿过去了
                    if (!OverlapXZ(b, gx, gz, r - 0.05f)) continue;   // 至少 0.05 m 压在格子上
                    if (boxTop > bestTop) bestTop = boxTop;
                }

            if (bestTop > float.NegativeInfinity)
            {
                b.Pos.Y = bestTop + r;
                b.Vel.Y = 0f;
                b.Grounded = true;
                b.SlamArmed = false;
                if (b.Slamming && !wasGrounded) SlamImpact(b);
                return;
            }

            b.Grounded = false;
        }


        void PushOutOfCell(Ball b, int gx, int gy, float r)
        {
            float minX = gx - Map.Cells * 0.5f;
            float maxX = minX + 1f;
            float minZ = gy - Map.Cells * 0.5f;
            float maxZ = minZ + 1f;

            float nx = M.Clamp(b.Pos.X, minX, maxX);
            float nz = M.Clamp(b.Pos.Z, minZ, maxZ);

            float dx = b.Pos.X - nx, dz = b.Pos.Z - nz;
            float d2 = dx * dx + dz * dz;

            if (d2 > r * r) return;

            if (d2 > 1e-6f)
            {
                float d = MathF.Sqrt(d2);
                float push = r - d;
                b.Pos.X += dx / d * push;
                b.Pos.Z += dz / d * push;
                b.Vel.X *= 0.2f;
                b.Vel.Z *= 0.2f;
                return;
            }

            // 圆心在格子里：往最近的边推
            float dl = b.Pos.X - minX, dr = maxX - b.Pos.X;
            float db = b.Pos.Z - minZ, dt2 = maxZ - b.Pos.Z;
            float m = Math.Min(Math.Min(dl, dr), Math.Min(db, dt2));

            if (m == dl) { b.Pos.X = minX - r; b.Vel.X = M.Min(b.Vel.X, 0f); }
            else if (m == dr) { b.Pos.X = maxX + r; b.Vel.X = M.Max(b.Vel.X, 0f); }
            else if (m == db) { b.Pos.Z = minZ - r; b.Vel.Z = M.Min(b.Vel.Z, 0f); }
            else { b.Pos.Z = maxZ + r; b.Vel.Z = M.Max(b.Vel.Z, 0f); }
        }

        // ------------------------------------------------------------------ 球碰撞
        void ResolveBallCollisions()
        {
            for (int i = 0; i < Balls.Count; i++)
            {
                var a = Balls[i];
                if (!a.Alive) continue;

                for (int j = i + 1; j < Balls.Count; j++)
                {
                    if (!a.Alive) break;
                    var b = Balls[j];
                    if (!b.Alive) continue;

                    var d = b.Pos - a.Pos;
                    float dist = d.Length;
                    float minDist = a.Radius + b.Radius;
                    if (dist >= minDist || dist < 1e-4f) continue;

                    var n = d.Normalized;
                    float overlap = minDist - dist;
                    a.Pos -= n * (overlap * 0.5f);
                    b.Pos += n * (overlap * 0.5f);

                    var relV = a.Vel - b.Vel;
                    float rel = relV.Length;
                    if (rel < Cfg.MinContactSpeed) continue;

                    float t = M.Clamp01((rel - Cfg.MinContactSpeed) / M.Max(0.01f, Cfg.FullContactSpeed - Cfg.MinContactSpeed));

                    if (a.ContactCd <= 0f && b.ContactCd <= 0f)
                    {
                        float dmgToB = M.Lerp(Cfg.MinContactDamage, Cfg.MaxContactDamage, t) * a.ContactMul * a.DamageMul;
                        float dmgToA = M.Lerp(Cfg.MinContactDamage, Cfg.MaxContactDamage, t) * b.ContactMul * b.DamageMul;

                        Damage(b, dmgToB, a.Id);
                        Damage(a, dmgToA, b.Id);

                        Knockback(b, a, t);
                        Knockback(a, b, t);

                        a.ContactCd = Cfg.ContactCooldown;
                        b.ContactCd = Cfg.ContactCooldown;

                        Events.Add(EvtLine.Hit(a.Id, b.Id, dmgToB, b.Pos.X, b.Pos.Y, b.Pos.Z));
                    }
                }
            }
        }

        void Knockback(Ball target, Ball from, float t)
        {
            var dir = target.Pos - from.Pos;
            if (dir.LengthSq < 1e-4f) dir = new Vec3(0f, 1f, 0f);
            dir = dir.Normalized;
            dir = new Vec3(dir.X, M.Max(dir.Y, 0.05f) * 0.35f, dir.Z).Normalized;

            float distance = M.Lerp(Cfg.MinKnockback, Cfg.MaxKnockback, t) * from.KnockbackMul;
            float speed = distance * M.Max(0.01f, target.Drag);

            target.Vel += dir * speed;
            RecordPush(target, from.Id, dir * speed);
            target.StaggerTimer = M.Max(target.StaggerTimer, Cfg.StaggerTime);
            target.Hovering = false;
        }

        // ------------------------------------------------------------------ 伤害 / 死亡
        public void Damage(Ball target, float amount, int attackerId)
        {
            if (!target.Alive || amount <= 0f) return;

            float dealt = amount * M.Max(0f, target.DamageTakenMul);
            if(target.Dashing) dealt*=1-target.DashGuard;
            if(target.Health<=.35f*target.MaxHealth) dealt*=1-target.LastStand;
            float applied = M.Min(target.Health, dealt);
            target.Health = M.Max(0f, target.Health - dealt);

            // 吸血按「实际造成的伤害」结算，环境伤害/无攻击者/自伤不触发。
            if (applied > 0f && attackerId >= 0 && attackerId != target.Id)
            {
                var attacker = GetBall(attackerId);
                if (attacker != null && attacker.Alive && attacker.Lifesteal > 0f)
                    Heal(attacker, applied * attacker.Lifesteal);
            }

            if (target.Health <= 0f) Kill(target, attackerId, attackerId < 0);
        }

        /// <summary>回复生命，封顶最大生命。返回实际回复量。</summary>
        public float Heal(Ball target, float amount)
        {
            if (target == null || !target.Alive || amount <= 0f) return 0f;
            float before = target.Health;
            target.Health = M.Min(target.MaxHealth, target.Health + amount);
            return Math.Max(0f, target.Health - before);
        }

        // 只记录能改变水平运动的击退。落到最低平台以下后，不允许他人补碰抢归属。
        void RecordPush(Ball victim, int owner, Vec3 impulse)
        {
            if (!victim.Alive || owner < 0 || owner == victim.Id || Cfg.KillCreditWindow <= 0 ||
                victim.Pos.Y < -victim.Radius || impulse.X*impulse.X + impulse.Z*impulse.Z < .0001f) return;
            victim.pusher = owner;
            victim.pushTime = Time;
            victim.airborneAfterPush = !victim.Grounded;
            victim.groundedAfterPush = 0;
        }

        void UpdateFallCredit(Ball b, float dt)
        {
            if (b.pusher < 0) return;
            if (!b.airborneAfterPush && Time - b.pushTime > Cfg.KillCreditWindow + 1e-6)
            {
                b.pusher = -1;
                return;
            }
            if (!b.Grounded)
            {
                b.airborneAfterPush = true;
                b.groundedAfterPush = 0;
            }
            else if (b.airborneAfterPush || (b.StaggerTimer <= 0 &&
                     b.Vel.X*b.Vel.X + b.Vel.Z*b.Vel.Z < .25f))
            {
                // 越过台阶或擦过边缘时 Grounded 偶尔会亮一两帧，稳定着地后再解除。
                b.groundedAfterPush += dt;
                if (b.groundedAfterPush >= .25f) b.pusher = -1;
            }
            else b.groundedAfterPush = 0;
        }

        public void Kill(Ball victim, int killerId, bool environmental)
        {
            if (!victim.Alive) return;
            victim.Alive = false;
            victim.Rank = AliveCount() + 1;
            victim.PendingOffer?.Clear();
            victim.PendingPicks = 0;
            if (environmental)
                killerId = victim.airborneAfterPush && Cfg.KillCreditWindow > 0 ? victim.pusher : -1;
            var killer = killerId < 0 || killerId == victim.Id ? null : GetBall(killerId);
            // 同一模拟帧一起越过死亡线，不因球编号的先后顺序给其中一方经验。
            if (environmental && (killer == null || !killer.Alive || killer.Pos.Y < Cfg.KillY))
                killer = null;
            float reward = 0;
            if (killer != null && killer.Alive)
            {
                killer.Kills++;
                if (Cfg.XpEnabled)
                {
                    float ratio = environmental && Cfg.TerrainKillTransferRatio >= 0
                        ? Cfg.TerrainKillTransferRatio : Cfg.KillTransferRatio;
                    float before = killer.Xp;
                    AddXp(killer, victim.Xp * M.Clamp01(ratio), false);
                    reward = killer.Xp - before;
                }
            }
            string cause = !environmental ? Evt.DieF.Direct :
                           killer == null ? Evt.DieF.Fall : Evt.DieF.Terrain;
            Events.Add(EvtLine.Die(victim.Id, killer?.Id ?? -1, cause, reward));
        }

        public int AliveCount()
        {
            int n = 0;
            foreach (var b in Balls) if (b.Alive) n++;
            return n;
        }

        /// <summary>
        /// 玩家主动退出对局（客户端回标题页，不关进程）。
        /// 把他的球从场上拿掉 —— 否则会留一个坐标永远不动、永远打不死的僵尸球，
        /// 对局要么拖到时间上限，要么结算出一个假的「冠军」。
        /// </summary>
        public void LeaveMatch(int ballId)
        {
            var b = GetBall(ballId);
            if (b == null || !b.Alive) return;

            b.Alive = false;
            b.PendingOffer?.Clear();
            b.PendingPicks = 0;
            b.Rank = AliveCount() + 1;
            Events.Add(EvtLine.Left(ballId));
        }

        // ------------------------------------------------------------------ 冲击波
        void StepWaves(float dt)
        {
            for (int i = Waves.Count - 1; i >= 0; i--)
            {
                var w = Waves[i];
                w.Radius += w.Speed * dt;

                for (int k = 0; k < w.Targets.Count; k++)
                {
                    var (id, dist) = w.Targets[k];
                    if (w.Hit.Contains(id)) continue;
                    if (dist > w.Radius) continue;

                    w.Hit.Add(id);

                    var t = GetBall(id);
                    if (t == null || !t.Alive) continue;

                    float dy = M.Abs(t.Pos.Y - w.Center.Y);
                    if (dy > w.Tolerance) continue;

                    float tt = w.MaxRadius > 0.0001f ? M.Clamp01(dist / w.MaxRadius) : 0f;
                    float mult = M.Lerp(1f, w.EdgeMul, M.Pow(tt, w.Falloff));
                    float dmg = w.Damage * mult;

                    Damage(t, dmg, w.OwnerId);

                    var dir = t.Pos - w.Center;
                    dir = new Vec3(dir.X, 0.4f, dir.Z).Normalized;
                    t.Vel += dir * w.Knockback;
                    RecordPush(t, w.OwnerId, dir * w.Knockback);
                    t.StaggerTimer = M.Max(t.StaggerTimer, 0.25f);

                    Events.Add(EvtLine.Wave(w.OwnerId, id, dmg));
                }

                if (w.Radius >= w.MaxRadius) Waves.RemoveAt(i);
            }
        }

        // ------------------------------------------------------------------ 崩塌
        public sealed class Shrine {
            public int Chunk, X, Z, Holder=-1;
            public char Kind;
            public float Progress;
            public double Ready;
        }
        public readonly List<Shrine> Shrines = new();
        void StepShrines(float dt)
        {
            foreach(var s in Shrines) {
                if(Map.ChunkDead[s.Chunk] || Map.ChunkWarn[s.Chunk] || Time<s.Ready) continue;
                Ball owner=null;
                foreach(var b in Balls) {
                    if(!b.Alive || !b.Grounded) continue;
                    float dx=b.Pos.X-s.X, dz=b.Pos.Z-s.Z;
                    if(dx*dx+dz*dz>14.44f) continue;
                    if(owner!=null) { owner=null; break; }
                    owner=b;
                }
                int id=owner?.Id ?? -1;
                if(id!=s.Holder) { s.Progress=0; s.Holder=id; }
                if(owner==null) continue;
                s.Progress+=dt;
                if(s.Progress<1.5f) continue;
                bool sun=s.Kind=='S';
                int cooldown=sun ? 32 : 24;
                // 先按占领前的等级和生命上限计算。升级触发抽卡，不能改变这一次的基数。
                var rewards = Cfg.Shrines;
                float xp = rewards.Xp(sun);
                float heal = rewards.Heal(sun);
                if (rewards.HealPercent(sun)) heal = owner.MaxHealth * (heal / 100f);
                float restored = Heal(owner, heal);
                float previousXp = owner.Xp;
                if (Cfg.XpEnabled && xp > 0)
                {
                    if (rewards.XpPercent(sun)) xp = XpNeedForLevel(owner.Level) * (xp / 100f);
                    // 与经验珠加成无关，沿用正常升级及待选卡结算。
                    AddXp(owner, xp, false);
                }
                if(sun) owner.SkillCd=owner.DashCd=0;
                s.Ready=Time+cooldown;
                s.Progress=0;
                s.Holder=-1;
                Events.Add(EvtLine.Shrine(s.Chunk, id, cooldown, owner.Xp - previousXp, restored));
            }
        }

        void StepCollapse()
        {
            if (!CollapseRunning) return;

            if (WarnChunks.Count > 0 && Time >= WarnUntil)
            {
                foreach (int chunk in WarnChunks)
                {
                    Map.ChunkDead[chunk] = true;
                    Map.ChunkWarn[chunk] = false;
                    Events.Add(EvtLine.Drop(chunk));
                }
                WarnChunks.Clear();
                NextWaveAt = Time + Cfg.CollapseInterval;
                RefreshOrbEligibility();   // 预警/崩塌都会改变可落点比例
            }

            if (Time < NextWaveAt || WarnChunks.Count > 0) return;

            // waves > 0 时真正按批数截断（以前 CollapseWaves 只用于显示，没用在这里）
            if (Cfg.CollapseWaves > 0 && waveIndex >= Cfg.CollapseWaves)
            {
                CollapseRunning = false;
                return;
            }
            if (collapseQueue.Count == 0) return;

            // 逐批块数列表优先；列表用完或没给时用 chunksPerWave
            int perWave = Cfg.CollapseChunksPerWave;
            if (Cfg.CollapseWaveChunks != null && waveIndex >= 0 &&
                waveIndex < Cfg.CollapseWaveChunks.Length)
                perWave = Cfg.CollapseWaveChunks[waveIndex];
            perWave = Math.Max(1, perWave);

            int n = Math.Min(perWave, collapseQueue.Count);
            for (int i = 0; i < n; i++)
            {
                int chunk = collapseQueue.Dequeue();
                WarnChunks.Add(chunk);
                Map.ChunkWarn[chunk] = true;
                Events.Add(EvtLine.Warn(chunk));
            }
            RefreshOrbEligibility();

            waveIndex++;
            WarnUntil = Time + Cfg.CollapseWarn;
        }

        // ------------------------------------------------------------------ 经验
        void StepOrbs(float dt)
        {
            OrbTimer -= dt;
            if (OrbTimer <= 0f)
            {
                OrbTimer = M.Max(0.2f, Cfg.OrbInterval);
                int room = Cfg.OrbMax - Orbs.Count;
                int n = RollOrbSpawnCount(room);
                for (int i = 0; i < n; i++) SpawnOrb();
            }

            for (int i = Orbs.Count - 1; i >= 0; i--)
            {
                var orb = Orbs[i];
                if (Time >= orb.ExpireAt) { Orbs.RemoveAt(i); continue; }

                // 所在区块已经塌了：经验球跟着移除，不能留在虚空上还能被吸。
                int gx = Map.CellXOf(orb.Pos.X), gz = Map.CellZOf(orb.Pos.Z);
                int ci = MapData.ChunkOf(gx, gz, Map.Cells);
                if (Map.ChunkDead != null && Map.ChunkDead[ci]) { Orbs.RemoveAt(i); continue; }

                // 吸取半径卡（PickupRadius）同时放大「直接吃掉」半径和「开始磁吸」半径。
                // 以前只放大 pickup 阈值，磁吸起点仍是全局 OrbMagnetRange：
                // 1.0→1.35 m 的差别被 3~5 m 的固定磁吸盖住，玩家完全感知不到。
                // 这里逐个球算有效半径：可能某个带卡的远一点的球够得着，而最近的裸球够不着。
                Ball bestPick = null;
                float bestPickD = float.MaxValue;
                Ball bestMag = null;
                float bestMagD = float.MaxValue;
                float bestMagRange = 0f;

                foreach (var b in Balls)
                {
                    if (!b.Alive) continue;
                    float mul = b.PickupMul;
                    float limit = Math.Max(Cfg.OrbMagnetRange, Math.Max(Cfg.OrbPickupRadius,Cfg.OrbPickupRadiusBot))*mul;
                    var diff=b.Pos-orb.Pos;
                    float d2=diff.LengthSq;
                    if(d2>limit*limit)continue;
                    float d=MathF.Sqrt(d2);

                    float pickup = (b.IsBot ? Cfg.OrbPickupRadiusBot : Cfg.OrbPickupRadius) * mul;
                    if (d <= pickup && d < bestPickD) { bestPickD = d; bestPick = b; }

                    float magnet = Cfg.OrbMagnetRange * mul;
                    if (d <= magnet && d < bestMagD) { bestMagD = d; bestMag = b; bestMagRange = magnet; }
                }

                if (bestPick != null)
                {
                    bestPick.SkillCd=Math.Max(0,bestPick.SkillCd-bestPick.OrbCharge);
                    AddXp(bestPick, orb.Xp * bestPick.XpGainMul, false);
                    if (bestPick.HealOnPickupChance > 0f && bestPick.HealOnPickupAmount > 0f
                        && Rng.NextDouble() < bestPick.HealOnPickupChance)
                        Heal(bestPick, bestPick.HealOnPickupAmount);
                    Orbs.RemoveAt(i);
                    Events.Add(EvtLine.Orb(bestPick.Id, orb.Xp, orb.Id));
                }
                else if (bestMag != null)
                {
                    var dir = (bestMag.Pos - orb.Pos).Normalized;
                    orb.Pos += dir * M.Min(26f, 8f + (bestMagRange - bestMagD) * 4f) * dt;
                }
            }
        }

        /// <summary>
        /// 刷新经验点候选：只保留未塌、未预警区块上的候选点。
        /// 候选点按数量占比 1:1 映射到区块，所以「存活候选占比」正好等于「区块存活占比」。
        /// </summary>
        void RefreshOrbEligibility()
        {
            orbEligible.Clear();
            if (Map == null || Map.SpawnCandidates.Count == 0) return;
            for (int i = 0; i < Map.SpawnCandidates.Count; i++)
            {
                var p = Map.SpawnCandidates[i];
                int gx = Map.CellXOf(p.X), gz = Map.CellZOf(p.Z);
                int ci = MapData.ChunkOf(gx, gz, Map.Cells);
                if (Map.ChunkDead != null && Map.ChunkDead[ci]) continue;
                if (Map.ChunkWarn != null && Map.ChunkWarn[ci]) continue;
                orbEligible.Add(i);
            }
        }

        /// <summary>
        /// 每 tick 期望生成数 = spawnPerTick × (仍可用的候选点 / 全部候选点)。
        /// 这样每个存活区块（更准确说每个候选点）的经验球产出效率在崩塌前后保持不变：
        /// 而不是总量固定、剩下的地块越来越挤；只剩 1 个地块时不会把原本 4 个全塞进去。
        /// 小数部分按概率取整，保留随机性且期望不变。
        /// </summary>
        int RollOrbSpawnCount(int room)
        {
            if (room <= 0 || orbEligible.Count == 0 || Map.SpawnCandidates.Count == 0) return 0;
            double ratio = orbEligible.Count / (double)Map.SpawnCandidates.Count;
            double expected = Math.Max(0, Cfg.OrbPerSpawn) * ratio;
            int n = (int)Math.Floor(expected);
            double frac = expected - n;
            if (frac > 0.0 && Rng.NextDouble() < frac) n++;
            if (n < 0) n = 0;
            return Math.Min(n, room);
        }

        void SpawnOrb()
        {
            if (Orbs.Count >= Cfg.OrbMax) return;
            if (orbEligible.Count == 0) return;

            var p = Map.SpawnCandidates[orbEligible[Rng.Next(0, orbEligible.Count)]];
            p.Y += 0.55f;

            bool big = Rng.NextDouble() < Cfg.OrbBigChance;
            float xp = big ? M.Lerp(Cfg.OrbBigMin, Cfg.OrbBigMax, Rng.NextFloat())
                           : M.Lerp(Cfg.OrbNormalMin, Cfg.OrbNormalMax, Rng.NextFloat());

            Orbs.Add(new Orb
            {
                Id = NextOrbId++,
                Pos = p,
                Xp = xp,
                Big = big,
                ExpireAt = Time + Cfg.OrbLifetime
            });
        }

        public void AddXp(Ball b, float amount, bool applyGain)
        {
            if (amount <= 0f) return;
            b.Xp += applyGain ? amount * b.XpGainMul : amount;

            int want = LevelForXp(b.Xp);
            bool leveled = false;
            while (b.Level < want)
            {
                b.Level++;
                leveled = true;
                Events.Add(EvtLine.Lvl(b.Id, b.Level));
                // AI 自动抽；真人玩家攒「待选次数」，一张一张来
                if (b.IsBot)
                {
                    // 外部大脑接管时也走 OFFER → pick，让它自己选卡；
                    // 内置 AI（或外部大脑还没就绪时）保持自动随机抽。
                    if (b.ExternalControlled) b.PendingPicks++;
                    else GrantRandomCard(b);
                }
                else b.PendingPicks++;
            }

            // 一次涨了多级也不会把上一次的选卡顶掉：
            // 有没选完的就先不刷新，等玩家/外部大脑选完这一批再发下一批。
            if (leveled && HasOffer(b) == false && b.PendingPicks > 0)
                OfferCards(b);
        }

        /// <summary>升到 level 需要的累计经验（level 1 = 0）。表尾之后按 OverflowStep 线性叠加。</summary>
        public float XpToReach(int level)
        {
            if (level <= 1) return 0f;

            var t = Cfg.LevelXpTable;
            int i = level - 1;
            if (t != null && t.Length > 0 && i < t.Length) return t[i];

            int last = (t != null && t.Length > 0) ? t[t.Length - 1] : 0;
            int tableTop = (t != null && t.Length > 0) ? t.Length - 1 : 0;

            // 表尾之后：每级追加量从 OverflowStep 起，每级再涨 OverflowGrowth
            int extra = i - tableTop;
            float v = last;
            int step = Math.Max(1, Cfg.OverflowStep);
            for (int k = 0; k < extra; k++)
            {
                v += step;
                step += Math.Max(0, Cfg.OverflowGrowth);
            }
            return v;
        }

        /// <summary>本级升到下一级要多少经验</summary>
        public float XpNeedForLevel(int level)
        {
            return Math.Max(1f, XpToReach(level + 1) - XpToReach(level));
        }

        /// <summary>累计经验里，「本级已经攒了多少」。客户端经验条直接照这个显示。</summary>
        public float XpIntoLevel(Ball b)
        {
            float floor = XpToReach(b.Level);
            return Math.Max(0f, b.Xp - floor);
        }

        public int LevelForXp(float xp)
        {
            int lvl = 1;
            while (xp >= XpToReach(lvl + 1)) lvl++;
            return lvl;
        }

        /// <summary>按前置/叠满过滤出当前可抽的卡池</summary>
        List<CardDef> BuildCardPool(Ball b)
        {
            var pool = new List<CardDef>();
            for (int i = 0; i < Cards.Count; i++)
            {
                var c = Cards[i];
                if (c.Weight <= 0) continue;
                b.Stacks.TryGetValue(c.Id, out var have);
                if (have >= c.MaxStacks) continue;

                if (!string.IsNullOrEmpty(c.Requires))
                {
                    b.Stacks.TryGetValue(c.Requires, out var need);
                    if (need <= 0) continue;
                }
                pool.Add(c);
            }
            return pool;
        }

        double ColorWeight(CardColor color)
        {
            switch (color)
            {
                case CardColor.Purple: return Math.Max(0.0, Cfg.CardPurpleWeight);
                case CardColor.Gold: return Math.Max(0.0, Cfg.CardGoldWeight);
                default: return Math.Max(0.0, Cfg.CardBlueWeight);
            }
        }

        /// <summary>先按颜色权重抽颜色，再在该颜色内按卡牌 weight 抽一张。</summary>
        int WeightedPickCard(List<CardDef> pool)
        {
            bool hasBlue = false, hasPurple = false, hasGold = false;
            for (int i = 0; i < pool.Count; i++)
            {
                switch (pool[i].Color)
                {
                    case CardColor.Purple: hasPurple = true; break;
                    case CardColor.Gold: hasGold = true; break;
                    default: hasBlue = true; break;
                }
            }

            double totalColor = 0;
            if (hasBlue) totalColor += ColorWeight(CardColor.Blue);
            if (hasPurple) totalColor += ColorWeight(CardColor.Purple);
            if (hasGold) totalColor += ColorWeight(CardColor.Gold);

            // 配置把可用颜色权重全设为 0（或卡池为空）时，退回只按单卡 weight 抽，避免永远抽不出卡。
            if (totalColor <= 0.0) return WeightedPick(pool);

            double colorRoll = Rng.NextDouble() * totalColor;
            CardColor chosen = hasBlue ? CardColor.Blue : (hasPurple ? CardColor.Purple : CardColor.Gold);
            bool colorPicked = false;

            if (hasBlue)
            {
                double w = ColorWeight(CardColor.Blue);
                if (colorRoll < w) { chosen = CardColor.Blue; colorPicked = true; }
                else colorRoll -= w;
            }
            if (!colorPicked && hasPurple)
            {
                double w = ColorWeight(CardColor.Purple);
                if (colorRoll < w) { chosen = CardColor.Purple; colorPicked = true; }
                else colorRoll -= w;
            }
            if (!colorPicked && hasGold)
            {
                chosen = CardColor.Gold;
                colorPicked = true;
            }

            int total = 0;
            for (int i = 0; i < pool.Count; i++)
                if (pool[i].Color == chosen) total += Math.Max(1, pool[i].Weight);
            if (total <= 0) return WeightedPick(pool);

            int roll = Rng.Next(0, total);
            for (int i = 0; i < pool.Count; i++)
            {
                if (pool[i].Color != chosen) continue;
                roll -= Math.Max(1, pool[i].Weight);
                if (roll < 0) return i;
            }
            return pool.Count - 1;
        }

        int WeightedPick(List<CardDef> pool)
        {
            int total = 0;
            for (int i = 0; i < pool.Count; i++) total += Math.Max(1, pool[i].Weight);

            int roll = Rng.Next(0, total);
            for (int i = 0; i < pool.Count; i++)
            {
                roll -= Math.Max(1, pool[i].Weight);
                if (roll < 0) return i;
            }
            return pool.Count - 1;
        }

        static bool HasOffer(Ball b) => b.PendingOffer != null && b.PendingOffer.Count > 0;

        /// <summary>抽 3 张发给这个玩家，等他 PICK。20 秒不选自动拿第一张。</summary>
        void OfferCards(Ball b)
        {
            var pool = BuildCardPool(b);
            if (pool.Count == 0)
            {
                // 卡池抽干（都叠满了 / 全被前置锁住）：把欠的次数直接兑掉，别让玩家干等
                if (b.PendingPicks > 0)
                {
                    b.PendingPicks = 0;
                    Events.Add(EvtLine.Pend(b.Id, 0));
                }
                return;
            }

            if (b.PendingOffer == null) b.PendingOffer = new List<CardDef>();
            b.PendingOffer.Clear();

            var left = new List<CardDef>(pool);
            int take = Math.Min(3, left.Count);
            for (int i = 0; i < take; i++)
            {
                int idx = WeightedPickCard(left);
                b.PendingOffer.Add(left[idx]);
                left.RemoveAt(idx);
            }
            b.OfferDeadline = Time + 20.0;

            var sb = new System.Text.StringBuilder(256);
            sb.Append(EvtLine.OfferBegin(b.Id));
            for (int i = 0; i < b.PendingOffer.Count; i++)
            {
                var c = b.PendingOffer[i];
                EvtLine.AppendOfferCard(sb, c.Id, c.Name, c.Desc, c.Tree, c.Requires);
            }
            Events.Add(sb.ToString());

            // 还剩几次待选，客户端拿它显示「还有 N 次待选」
            Events.Add(EvtLine.Pend(b.Id, b.PendingPicks));
        }

        /// <summary>字段里不能出现空格（协议按空格切），空格换成 + ；空串用 - 占位</summary>
        static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "-";
            return s.Replace(' ', '+');
        }

        /// <summary>客户端按 1/2/3 选卡。返回 true 表示选中并已应用。</summary>
        public bool PickCard(int ballId, int index)
        {
            var b = GetBall(ballId);
            if (b == null || !b.Alive || b.PendingOffer == null || b.PendingOffer.Count == 0) return false;
            if (index < 0 || index >= b.PendingOffer.Count) return false;

            ApplyCard(b, b.PendingOffer[index]);
            b.PendingOffer.Clear();

            // 兑现一次；还有欠的就接着发下一批（这才是"一次强化一次刷新"）
            if (b.PendingPicks > 0) b.PendingPicks--;

            if (b.PendingPicks > 0 && b.Alive)
            {
                OfferCards(b);
            }
            else
            {
                b.PendingPicks = 0;
                Events.Add(EvtLine.Pend(b.Id, 0));
            }
            return true;
        }

        /// <summary>超时未选的自动拿第一张，避免升级堵在那里</summary>
        void StepOffers()
        {
            for (int i = 0; i < Balls.Count; i++)
            {
                var b = Balls[i];
                if (!b.Alive)
                {
                    // 死了就不再挂着待选（不然面板会盖在观战画面上）
                    if (HasOffer(b)) b.PendingOffer.Clear();
                    b.PendingPicks = 0;
                    continue;
                }
                if (!HasOffer(b)) continue;
                // 外部大脑离线/超时回退内置时，别让 AI 的选卡面板干等 20 秒。
                if (b.IsBot && !b.ExternalControlled)
                {
                    PickCard(b.Id, 0);
                    continue;
                }
                if (Time < b.OfferDeadline) continue;
                PickCard(b.Id, 0);
            }
        }

        void ApplyCard(Ball b, CardDef pick)
        {
            b.Stacks.TryGetValue(pick.Id, out var lvl);
            b.Stacks[pick.Id] = lvl + 1;
            Recompute(b);

            // 告诉客户端「刚抽到了哪张卡」，PvP 下客户端据此飘字
            Events.Add(EvtLine.Card(b.Id, lvl + 1, pick.Id, pick.Name));
        }

        void GrantRandomCard(Ball b)
        {
            var pool = BuildCardPool(b);
            if (pool.Count == 0) return;
            ApplyCard(b, pool[WeightedPickCard(pool)]);
        }

        /// <summary>基准值 + 全部层数重算（不做增量，避免叠层漂移）</summary>
        public void Recompute(Ball b)
        {
            b.DashGuard=b.SlamRefund=b.OrbCharge=b.LastStand=0;
            float sumScale = 0, sumRadius = 0, sumDamage = 0, sumContact = 0, sumKb = 0, sumDrag = 0;
            float sumSpeed = 0, sumForce = 0, sumJump = 0, sumHover = 0, sumHp = 0, sumDash = 0, sumDashCd = 0;
            float sumSlamDmg = 0, sumExpand = 0, sumTol = 0, sumPick = 0, sumXp = 0, sumTaken = 0;
            float sumLifesteal = 0, sumExtraJumps = 0, sumHealChance = 0, sumHealAmount = 0, sumSkill = 0;

            foreach (var kv in b.Stacks)
            {
                var card = Cards.Find(c => c.Id == kv.Key);
                if (card == null) continue;
                float stacks = kv.Value;

                foreach (var (stat, value) in card.Effects)
                {
                    float v = value * stacks;
                    switch (stat)
                    {
                        case "BallScale": sumScale += v; break;
                        case "SlamRadius": sumRadius += v; break;
                        case "Damage": sumDamage += v; break;
                        case "ContactDamage": sumContact += v; break;
                        case "Knockback": sumKb += v; break;
                        case "MoveDrag": sumDrag += v; break;
                        case "MaxSpeed": sumSpeed += v; break;
                        case "MoveForce": sumForce += v; break;
                        case "JumpForce": sumJump += v; break;
                        case "HoverDuration": sumHover += v; break;
                        case "MaxHealth": sumHp += v; break;
                        case "DashSpeed": sumDash += v; break;
                        case "DashCooldown": sumDashCd += v; break;
                        case "SlamMaxDamage": sumSlamDmg += v; break;
                        case "SlamExpandSpeed": sumExpand += v; break;
                        case "SlamHeightTolerance": sumTol += v; break;
                        case "PickupRadius": sumPick += v; break;
                        case "XpGain": sumXp += v; break;
                        case "DamageTaken": sumTaken += v; break;
                        case "Lifesteal": sumLifesteal += v; break;
                        case "ExtraJumps": sumExtraJumps += v; break;
                        case "HealOnPickupChance": sumHealChance += v; break;
                        case "HealOnPickupAmount": sumHealAmount += v; break;
                        case "DashGuard": b.DashGuard=M.Clamp(b.DashGuard+v,0,.75f); break;
                        case "SlamRefund": b.SlamRefund+=v; break;
                        case "OrbCharge": b.OrbCharge+=v; break;
                        case "LastStand": b.LastStand=M.Clamp(b.LastStand+v,0,.5f); break;
                        case "SkillUnlock": sumSkill += v; break;
                    }
                }
            }

            b.BallScaleMul = 1f + sumScale;
            b.SlamRadiusMul = 1f + sumRadius;
            b.DamageMul = 1f + sumDamage;
            b.ContactMul = 1f + sumContact;
            b.KnockbackMul = 1f + sumKb;
            b.MoveDragMul = 1f + sumDrag;
            b.MaxSpeedMul = 1f + sumSpeed;
            b.MoveForceMul = 1f + sumForce;
            b.JumpMul = 1f + sumJump;
            b.HoverMul = 1f + sumHover;
            b.MaxHealthMul = 1f + sumHp;
            b.DashSpeedMul = 1f + sumDash;
            b.DashCdMul = Math.Max(.35f, 1f + sumDashCd);
            b.SlamDamageMul = 1f + sumSlamDmg;
            b.SlamExpandMul = 1f + sumExpand;
            b.ToleranceAdd = sumTol;
            b.PickupMul = 1f + sumPick;
            b.XpGainMul = Math.Min(2f, 1f + sumXp);
            b.DamageTakenMul = Math.Max(.4f, 1f + sumTaken);

            b.Lifesteal = Math.Max(0f, sumLifesteal);
            b.ExtraJumps = Math.Max(0, (int)MathF.Round(sumExtraJumps));
            if (b.Grounded) b.AirJumpsLeft = b.ExtraJumps;
            else b.AirJumpsLeft = Math.Min(b.AirJumpsLeft, b.ExtraJumps);
            b.HealOnPickupChance = M.Clamp01(sumHealChance);
            b.HealOnPickupAmount = Math.Max(0f, sumHealAmount);
            b.SkillUnlocked = sumSkill > 0.5f;
            if (!b.SkillUnlocked) b.SkillCd = 0f;

            b.Radius = Cfg.Radius * M.Clamp(b.BallScaleMul, 0.5f, 2.2f);

            float oldMax = b.MaxHealth;
            b.MaxHealth = Cfg.MaxHealth * b.MaxHealthMul;
            if (b.MaxHealth > oldMax) b.Health += b.MaxHealth - oldMax;
            b.Health = M.Clamp(b.Health, 0f, b.MaxHealth);
        }

        // ------------------------------------------------------------------ 结算
        void CheckMatchEnd()
        {
            int alive = AliveCount();
            if (alive > 1) return;

            MatchOver = true;
            foreach (var b in Balls)
            {
                if (b.Alive) { b.Rank = 1; Winner = b.Name; WinnerId = b.Id; }
                else if (b.Rank == 0) b.Rank = 2;
            }

            // 全灭（一起掉虚空/同归于尽）：最后一个死的（Rank 1）算胜者
            if (Winner == "")
            {
                foreach (var b in Balls)
                    if (b.Rank == 1) { Winner = b.Name; WinnerId = b.Id; break; }
            }

            if (Winner == "") Winner = "无";
            Events.Add(EvtLine.End(Winner));
        }

        // ------------------------------------------------------------------ AI
        void BotThink(Ball b, float dt)
        {
            Ball target = null;
            float bestD = float.MaxValue;
            foreach (var o in Balls)
            {
                if (o == b || !o.Alive) continue;
                float d = Vec3.Distance(b.Pos, o.Pos);
                if (d < bestD) { bestD = d; target = o; }
            }

            var input = new InputState { Buttons = 0 };

            if (target != null)
            {
                var dir = (target.Pos - b.Pos);
                dir.Y = 0f;
                if (dir.LengthSq > 0.01f) dir = dir.Normalized;

                // 太近就退一点，远了就靠近
                float want = bestD < Cfg.AiAttackRange * 0.6f ? -1f : 1f;
                input.MoveX = dir.X * want;
                input.MoveZ = dir.Z * want;
                input.Yaw = MathF.Atan2(dir.X, dir.Z);

                // 避虚空：沿移动方向逐米探，一路畅通才放行
                // （必须传 ref：InputState 是 struct，按值传的话这里改的方向全部丢掉，
                //   避障逻辑写了等于没写 —— 这是 AI 一直往洞里冲的真正原因。）
                AvoidVoid(b, ref input);

                // 起跳要克制：以前 2%/帧 ≈ 每秒 1.2 次，AI 一直在空中，
                // 而空中不检查地面 → 悬停那 0.5 秒直接飘进洞里（实测 2 秒就掉）。
                if (b.Grounded && bestD < Cfg.AiAttackRange && b.DashCd <= 0f
                    && Rng.NextDouble() < 0.004f
                    && PathClear(b, input.MoveX, input.MoveZ))
                    input.Buttons |= 1;   // 起跳（下一步会下砸）

                // 悬停结束还没落地就立刻下砸：不然跳起来以后会在空中飘很久，
                // 飘过洞的边缘就直接掉进虚空了。必须是「自己跳起来的」才砸。
                if (b.SlamArmed && !b.Grounded && !b.Slamming && b.HoverTimer <= 0f && b.Vel.Y < 0.5f)
                    input.Buttons |= 1;

                if (b.Grounded && bestD < Cfg.AiAttackRange * 1.4f && Rng.NextDouble() < 0.01f)
                    input.Buttons |= 2;   // 偶尔冲刺
            }

            // 已经掉进虚空：别挣扎了，等 killY 收尸
            if (b.Pos.Y < -1f)
            {
                input.MoveX = 0f;
                input.MoveZ = 0f;
                input.Buttons = 0;
            }

            b.Input = input;
        }

        /// <summary>
        /// 避虚空/避障碍：沿移动方向逐米探 7 m，一路都是能站的实心地面才放行；
        /// 有洞就按 ±30°/60°/90°/…/150° 依次试，选第一个畅通的方向。
        ///
        /// 原先是「5 m 外那一个点是不是虚空」，只看一个点+固定拐 3 m，
        /// 窄桥、跑酷区、柱子阵全躲不过去 —— 实测开局十几秒 AI 就全掉下去了。
        /// </summary>
        bool AvoidVoid(Ball b, ref InputState input)
        {
            if (input.MoveX == 0f && input.MoveZ == 0f) return false;
            if (b.Pos.Y < -1f) return false;      // 已经掉进虚空，没救了

            // 注意：这里不能因为 !b.Grounded 就直接跳过。
            // 球在悬崖边缘「吸住→掉一点→吸住」时 Grounded 会闪烁，
            // 闪到 false 的那一帧不检测，AI 就顺势往虚空里迈了一步。

            // 惯性方向：球会沿当前速度继续滑 (v/Drag) 米才停。
            // 只按「输入方向」判断是不够的 —— AI 探到前方有洞、立刻把输入拐 90°，
            // 但车身还在按原速度滑，滑 4~5 m 正好滑进那个洞。实测 1.5 秒就掉。
            float vx = b.Vel.X, vz = b.Vel.Z;
            float vlen = MathF.Sqrt(vx * vx + vz * vz);
            if (vlen > 1.5f)
            {
                float ux = vx / vlen, uz = vz / vlen;
                int brakeReach = (int)(vlen / M.Max(0.5f, b.Drag)) + 3;
                if (!PathClear(b, ux, uz, brakeReach, false))
                {
                    // 速度方向前面就是洞：全力反推，先刹住再说
                    input.MoveX = -ux;
                    input.MoveZ = -uz;
                    return true;
                }
            }

            // 第一轮：连墙/柱/高台一起避开（理想路线）
            if (PathClear(b, input.MoveX, input.MoveZ, 0, false)) return false;
            if (Steer(b, ref input, false)) return true;

            // 第二轮：只避虚空。站在柱子阵/墙角里时严格路线会全是「不通」，
            // 以前这里直接把输入清零 → AI 原地冻结（实测 55 秒一动不动）。
            // 撞墙交给 PushOutOfBlocks 处理：会停下、会沿墙滑，但不会掉进虚空。
            if (PathClear(b, input.MoveX, input.MoveZ, 0, true)) return false;
            if (Steer(b, ref input, true)) return true;

            // 四面都是虚空：说明这块平台已经孤立了（崩塌吃掉了周围）。
            // 保持原方向硬走 —— 站着等死看起来像 AI 卡死，大逃杀里该奋力一搏。
            // （无崩塌的地图永远不会走到这里：PhysTest --ai 实测 0 次掉洞。）
            return false;
        }

        /// <summary>按角度从大到小试方向（先横向绕，AI 的惯性大，小幅转向来不及）</summary>
        bool Steer(Ball b, ref InputState input, bool ignoreObstacles)
        {
            float baseAng = MathF.Atan2(input.MoveX, input.MoveZ);
            float[] offsets = { 90f, -90f, 60f, -60f, 120f, -120f, 40f, -40f, 150f, -150f, 25f, -25f };

            for (int i = 0; i < offsets.Length; i++)
            {
                float a = baseAng + offsets[i] * M.Pi / 180f;
                float mx = MathF.Sin(a), mz = MathF.Cos(a);
                if (PathClear(b, mx, mz, 0, ignoreObstacles))
                {
                    input.MoveX = mx;
                    input.MoveZ = mz;
                    return true;
                }
            }
            return false;
        }

        /// <summary>给回归测试用的探路入口（诊断 AI 为什么没躲开洞）</summary>
        public bool DebugPathClear(Ball b, float mx, float mz) => PathClear(b, mx, mz, 0, true);

        /// <summary>
        /// 沿方向逐米检查：不能是虚空/已崩塌；ignoreObstacles=false 时还要求
        /// 不能是跨不过去的墙/柱/高台（严格路线），=true 时只避虚空（宽松路线）。
        /// </summary>
        bool PathClear(Ball b, float mx, float mz, int minReach = 0, bool ignoreObstacles = false)
        {
            float bottom = b.Pos.Y - b.Radius;

            // 探多远跟速度挂钩：AI 7 m/s，探 12 m 就是 1.7 秒预警，够拐弯。
            // 只探 5 m 时，12 m 外的洞完全看不到，走着走着就进去了。
            int reach = M.ClampI((int)(b.Vel.Length * 1.6f) + 10, 10, 18);
            if (minReach > reach) reach = minReach;
            if (reach > 26) reach = 26;

            // step 从 0 开始：球心所在的格子本身也要查。
            // 站在悬崖外半个球是站得住的（ResolveTerrain 给了 0.55 m 的边缘容差），
            // 如果从 1 m 才开始探，AI 会站在虚空格边缘、然后再往虚空里迈一步。
            for (int step = 0; step <= reach; step++)
            {
                int gx = Map.CellXOfRaw(b.Pos.X + mx * step);
                int gz = Map.CellZOfRaw(b.Pos.Z + mz * step);
                if (!Map.In(gx, gz)) return false;

                bool dead = false;
                if (Map.ChunkDead != null)
                {
                    int ci = MapData.ChunkOf(gx, gz, Map.Cells);
                    dead = Map.ChunkDead[ci];
                }
                if (dead) return false;

                int gi = Map.Idx(gx, gz);
                float h = Map.H[gi];
                if (float.IsNaN(h)) return false;

                float blockTop = h;
                if ((Map.Flags[gi] & 2) != 0) blockTop = h + 1.3f;
                else if ((Map.Flags[gi] & 4) != 0) blockTop = h + Map.PillarQ[gi] * 0.1f;

                if (!ignoreObstacles && blockTop > bottom + 0.65f) return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ 序列化
        public string SnapshotLine()
        {
            var sb = new System.Text.StringBuilder(256);
            sb.Append(Msg.Snap).Append(Proto.Sep).Append(Tick).Append(Proto.Sep);
            sb.Append(Balls.Count).Append(Proto.Sep);

            for (int i = 0; i < Balls.Count; i++)
            {
                var b = Balls[i];
                if (i > 0) sb.Append(Proto.ItemSep);

                // 字段顺序由 SnapCodec 一个人说了算（两个项目编译同一份文件）
                var rec = new SnapBall
                {
                    id = b.Id,
                    x = b.Pos.X, y = b.Pos.Y, z = b.Pos.Z,
                    vx = b.Vel.X, vy = b.Vel.Y, vz = b.Vel.Z,
                    hp = b.Health, maxHp = b.MaxHealth,
                    level = b.Level,
                    // 本级已攒的经验（不是累计值）：升级曲线逐级递增，客户端拿累计值反推不出进度
                    xpInto = XpIntoLevel(b),
                    radius = b.Radius,
                    flags = BallFlags(b),
                    // 冲刺冷却归一化：1 = 刚用完，0 = 就绪。
                    // 客户端本地不跑冷却（PlayerController 在 PvP 下被禁用），不给这个字段 HUD 冲刺条会一直满格。
                    dashCd = DashRemain(b),
                    // 本级升到下一级还需要多少（经验条分母）
                    xpNeed = XpNeedForLevel(b.Level),
                    // R 技能冷却归一化：1 = 刚释放，0 = 就绪（未解锁时恒为 0）
                    skillCd = SkillRemain(b)
                };
                SnapCodec.Write(sb, rec);
            }
            return sb.ToString();
        }

        /// <summary>冲刺冷却剩余比例（1 = 刚用完，0 = 就绪）。客户端本地不跑冷却，只能靠这个。</summary>
        float DashRemain(Ball b)
        {
            float full = Cfg.DashCooldown * b.DashCdMul;
            if (full <= 0.0001f) return 0f;
            return M.Clamp01(b.DashCd / full);
        }

        float SkillRemain(Ball b)
        {
            if (!b.SkillUnlocked) return 0f;
            float full = Cfg.SkillCooldown;
            if (full <= 0.0001f) return 0f;
            return M.Clamp01(b.SkillCd / full);
        }

        /// <summary>快照 flags 位（定义在 SnapCodec 里，客户端按同一套位读）</summary>
        static byte BallFlags(Ball b)
        {
            byte f = 0;
            if (b.Alive) f |= SnapCodec.FlagAlive;
            if (b.Grounded) f |= SnapCodec.FlagGrounded;
            if (b.Slamming) f |= SnapCodec.FlagSlamming;
            if (b.Dashing) f |= SnapCodec.FlagDashing;
            if (b.Hovering) f |= SnapCodec.FlagHovering;
            if (b.IsBot) f |= SnapCodec.FlagBot;
            if (b.SkillUnlocked) f |= SnapCodec.FlagSkillUnlocked;
            return f;
        }

        /// <summary>经验点快照（0.5 秒发一次就够，点位几乎不动）</summary>
        public string OrbsLine()
        {
            var sb = new System.Text.StringBuilder(512);
            sb.Append(Msg.Orbs).Append(Proto.Sep).Append(Orbs.Count).Append(Proto.Sep);
            for (int i = 0; i < Orbs.Count; i++)
            {
                var o = Orbs[i];
                if (i > 0) sb.Append(Proto.ItemSep);
                var rec = new OrbSnap { id = o.Id, x = o.Pos.X, y = o.Pos.Y, z = o.Pos.Z, big = o.Big };
                OrbSnapCodec.Write(sb, rec);
            }
            return sb.ToString();
        }

        /// <summary>诊断用：各球当前位置 + 收到的输入（排查「动不了/瞬移」）</summary>
        public string DebugLine()
        {
            var sb = new System.Text.StringBuilder("DIAG ");
            foreach (var b in Balls)
            {
                sb.Append('#').Append(b.Id)
                  .Append(b.IsBot ? "B" : "P")
                  .Append("@(").Append(F(b.Pos.X)).Append(',')
                  .Append(F(b.Pos.Y)).Append(',').Append(F(b.Pos.Z)).Append(')')
                  .Append(" in=(").Append(F(b.Input.MoveX)).Append(',').Append(F(b.Input.MoveZ)).Append(')')
                  .Append(" btn=").Append(b.Input.Buttons)
                  .Append(" g=").Append(b.Grounded ? 1 : 0)
                  .Append(" | ");
            }
            return sb.ToString();
        }

        public void DrainEvents(List<string> into)
        {
            if (Events.Count == 0) return;
            into.AddRange(Events);
            Events.Clear();
        }

        static string F(float v)
        {
            if (float.IsNaN(v)) return "0";
            return v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
