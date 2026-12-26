using System;
using System.Globalization;
using System.Text;

/*
 * ============================================================================
 *  协议单一来源（Single Source of Truth）
 * ============================================================================
 *
 * 这个文件被 **两端同时编译**：
 *   · Unity 端：Assets/Scripts/Net/Protocol.cs（Assembly-CSharp）
 *   · 服务端：Server/src/BallArena.Sim/BallArena.Sim.csproj 里用 <Compile Include="...">
 *     链接到同一个物理文件
 *
 * 所以「加一个快照字段」只需要动这个文件里的三处：常量、结构体、Write/TryRead。
 * 两端读写的字段位置永远对得上 —— 这是第 40 轮为美术扩展（每球皮肤、队色、
 * 地形材质变体…）做的准备。
 *
 * 铁律（改这个文件之前先读完）：
 *   1. **只能往后加字段**，不能插在中间、不能删、不能改顺序 —— 老客户端会读串。
 *   2. 加字段时三处一起改：SnapCodec.Count / SnapBall / Write+TryRead。
 *   3. 不兼容改动（删字段、换语义）必须 Proto.Version +1，老客户端会被服务器拒绝。
 *   4. 这里**不允许出现 UnityEngine 类型**。服务端是纯 .NET，引用不到。
 *   5. 数值一律 InvariantCulture，服务端是英文区域设置、客户端是中文 —— 不处理会出
 *      小数点变逗号那种"闪一下就炸"的事故。
 */

/// <summary>协议版本与基础编码</summary>
public static class Proto
{
    /// <summary>
    /// 协议版本。**任何不兼容改动都要 +1**：服务器在 HELLO 里比对，不一致直接踢，
    /// 玩家看到的是「服务器协议 v3，客户端是 v2」，而不是一连串莫名其妙的行为异常。
    /// v3（第 40 轮）：字段位置全部收进本文件；SNAP/ORBS/EVT 结构不变，仅消除两端手抄。
    /// </summary>
    public const int Version = 4;

    /// <summary>字段分隔（空格）。字段内容里不能有空格，见 Esc。</summary>
    public const char Sep = ' ';

    /// <summary>记录列表分隔（一帧里多个球 / 多个经验点）</summary>
    public const char ItemSep = '|';

    /// <summary>单条记录内部的子字段分隔（OFFER 的卡、ORBS 的点）</summary>
    public const char ValueSep = ',';

    /// <summary>浮点格式化：固定 InvariantCulture，最多两位小数</summary>
    public static string Num(float v)
    {
        if (float.IsNaN(v) || float.IsInfinity(v)) return "0";
        return v.ToString("0.##", CultureInfo.InvariantCulture);
    }

    public static bool TryNum(string s, out float v)
    {
        return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    }

    public static bool TryInt(string s, out int v)
    {
        return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
    }

    /// <summary>字段内容里不能有空格（协议按空格切）：空格换 +，空串用 - 占位</summary>
    public static string Esc(string s)
    {
        if (string.IsNullOrEmpty(s)) return "-";
        return s.Replace(' ', '+');
    }

    public static string Unesc(string s)
    {
        if (string.IsNullOrEmpty(s) || s == "-") return "";
        return s.Replace('+', ' ');
    }
}

/// <summary>消息名。两端都从这里取，不接受任何地方再写字面量。</summary>
public static class Msg
{
    // ---- 服务器 → 客户端
    public const string Welcome = "WELCOME";   // <ballId> <name> <minPlayers> <maxPlayers>
    public const string Players = "PLAYERS";   // <n> [<id>|<name>|<ready> ...]
    public const string Config = "CONFIG";     // <json>
    public const string Packs = "PACKS";       // <a,b,c>
    public const string Phase = "PHASE";       // <stage> <seconds>
    public const string Start = "START";       // <seed>
    public const string Match = "MATCH";       // <balls> <cols> <mapChunks>
    public const string Names = "NAMES";       // <count> <ballId>,<escapedName>|<...>（开局前下发全员的球名）
    public const string Map = "MAP";           // <i> <base64>
    public const string You = "YOU";           // <ballId> <name>
    public const string Snap = "SNAP";         // <tick> <n> <ball|ball|...>
    public const string Orbs = "ORBS";         // <n> <orb|orb|...>
    public const string Evt = "EVT";           // <type> <args...>
    public const string End = "END";           // <name> <seconds> <winnerBallId>
    public const string Stop = "STOP";         // <reason>
    public const string Exit = "EXIT";
    public const string Error = "ERROR";       // <code> <detail>
    public const string Pong = "PONG";
    public const string Diag = "DIAG";         // 仅诊断，客户端可忽略

    // ---- 客户端 → 服务器
    public const string Hello = "HELLO";       // <version> <name>
    public const string Sync = "SYNC";
    public const string Ready = "READY";       // <0|1>
    public const string Input = "INPUT";       // <seq> <mx> <mz> <yaw> <buttons>
    public const string Ping = "PING";
    public const string Pick = "PICK";         // <cardIndex>
    public const string Pack = "PACK";         // <name> 选择资源包
    public const string Result = "RESULT";     // <WIN|LOSE> 客户端上报结果
    public const string Leave = "LEAVE";       // 主动退出对局
    public const string Bye = "BYE";           // 主动断开

    // ---- PHASE 的取值
    public const string StageLobby = "lobby";
    public const string StageCountdown = "countdown";
    public const string StageLoadingAI = "loading_ai";
    public const string StagePlaying = "playing";
    public const string StageEnded = "ended";

    // ---- ERROR 的 code
    public const string ErrorFull = "FULL";
    public const string ErrorVersion = "VERSION";
    public const string ErrorNameTaken = "NAMETAKEN";
}

/// <summary>
/// 一个球的快照记录。
///
/// 定义成 struct 而不是直接拼字符串，是为了让「服务端填字段 → 编码 → 解码 → 客户端读字段」
/// 这条路上只有一个地方知道字段顺序（SnapCodec）。
/// </summary>
public struct SnapBall
{
    public int id;
    public float x, y, z;
    public float vx, vy, vz;
    public float hp, maxHp;
    public int level;
    public float xpInto;    // 本级已攒（不是累计）
    public float radius;
    public byte flags;
    public float dashCd;    // 0 = 就绪，1 = 刚用完
    public float xpNeed;    // 本级升下一级需要多少
    public float skillCd;   // 0 = 就绪，1 = 刚释放（未解锁时也是 0）
}

/// <summary>SNAP 行的编解码。字段顺序 = 线上顺序，改这里等于改协议。</summary>
public static class SnapCodec
{
    /// <summary>每个球的字段数（不含 tick/n）</summary>
    public const int Count = 16;

    // ---- 字段位置。客户端从这里取，不再写 f[7] / f[14] 这种魔法索引。
    public const int Id = 0;
    public const int X = 1;
    public const int Y = 2;
    public const int Z = 3;
    public const int Vx = 4;
    public const int Vy = 5;
    public const int Vz = 6;
    public const int Hp = 7;
    public const int MaxHp = 8;
    public const int Level = 9;
    public const int XpInto = 10;
    public const int Radius = 11;
    public const int Flags = 12;
    public const int DashCd = 13;
    public const int XpNeed = 14;
    public const int SkillCd = 15;

    // ---- flags 位
    public const byte FlagAlive = 1;
    public const byte FlagGrounded = 2;
    public const byte FlagSlamming = 4;
    public const byte FlagDashing = 8;
    public const byte FlagHovering = 16;
    public const byte FlagBot = 32;
    public const byte FlagSkillUnlocked = 64;

    /// <summary>编码一个球（不含分隔符）</summary>
    public static void Write(StringBuilder sb, in SnapBall b)
    {
        sb.Append(b.id).Append(Proto.ValueSep)
          .Append(Proto.Num(b.x)).Append(Proto.ValueSep)
          .Append(Proto.Num(b.y)).Append(Proto.ValueSep)
          .Append(Proto.Num(b.z)).Append(Proto.ValueSep)
          .Append(Proto.Num(b.vx)).Append(Proto.ValueSep)
          .Append(Proto.Num(b.vy)).Append(Proto.ValueSep)
          .Append(Proto.Num(b.vz)).Append(Proto.ValueSep)
          .Append(Proto.Num(b.hp)).Append(Proto.ValueSep)
          .Append(Proto.Num(b.maxHp)).Append(Proto.ValueSep)
          .Append(b.level).Append(Proto.ValueSep)
          .Append(Proto.Num(b.xpInto)).Append(Proto.ValueSep)
          .Append(Proto.Num(b.radius)).Append(Proto.ValueSep)
          .Append(b.flags).Append(Proto.ValueSep)
          .Append(Proto.Num(b.dashCd)).Append(Proto.ValueSep)
          .Append(Proto.Num(b.xpNeed)).Append(Proto.ValueSep)
          .Append(Proto.Num(b.skillCd));
    }

    /// <summary>解码一个球。字段不够时返回 false（老服务器 / 截断的包）</summary>
    public static bool TryRead(string[] f, out SnapBall b)
    {
        b = default;
        if (f == null || f.Length < Count) return false;

        if (!Proto.TryInt(f[Id], out b.id)) return false;
        Proto.TryNum(f[X], out b.x);
        Proto.TryNum(f[Y], out b.y);
        Proto.TryNum(f[Z], out b.z);
        Proto.TryNum(f[Vx], out b.vx);
        Proto.TryNum(f[Vy], out b.vy);
        Proto.TryNum(f[Vz], out b.vz);
        Proto.TryNum(f[Hp], out b.hp);
        Proto.TryNum(f[MaxHp], out b.maxHp);
        Proto.TryInt(f[Level], out b.level);
        Proto.TryNum(f[XpInto], out b.xpInto);
        Proto.TryNum(f[Radius], out b.radius);
        byte.TryParse(f[Flags], NumberStyles.Integer, CultureInfo.InvariantCulture, out b.flags);
        Proto.TryNum(f[DashCd], out b.dashCd);
        Proto.TryNum(f[XpNeed], out b.xpNeed);
        Proto.TryNum(f[SkillCd], out b.skillCd);
        return true;
    }
}

/// <summary>一个经验点的快照</summary>
public struct OrbSnap
{
    public int id;
    public float x, y, z;
    public bool big;
}

/// <summary>ORBS 行的编解码</summary>
public static class OrbSnapCodec
{
    public const int Count = 5;

    public const int Id = 0;
    public const int X = 1;
    public const int Y = 2;
    public const int Z = 3;
    public const int Big = 4;

    public static void Write(StringBuilder sb, in OrbSnap o)
    {
        sb.Append(o.id).Append(Proto.ValueSep)
          .Append(Proto.Num(o.x)).Append(Proto.ValueSep)
          .Append(Proto.Num(o.y)).Append(Proto.ValueSep)
          .Append(Proto.Num(o.z)).Append(Proto.ValueSep)
          .Append(o.big ? 1 : 0);
    }

    public static bool TryRead(string[] f, out OrbSnap o)
    {
        o = default;
        if (f == null || f.Length < Count) return false;
        if (!Proto.TryInt(f[Id], out o.id)) return false;
        Proto.TryNum(f[X], out o.x);
        Proto.TryNum(f[Y], out o.y);
        Proto.TryNum(f[Z], out o.z);
        o.big = f[Big] == "1";
        return true;
    }
}

/// <summary>
/// 事件名 + 每个事件的参数字段位置。
///
/// 客户端 `HandleEvent` 收到的是**已剥掉 "EVT " 前缀**的部分，所以 p[0] 是事件名，
/// 参数从 1 开始 —— 下面的常量就是按这个基准写的。
/// </summary>
public static class Evt
{
    public const string Slam = "SLAM";
    public const string Hit = "HIT";
    public const string Wave = "WAVE";
    public const string Die = "DIE";
    public const string Shrine = "SHRINE";

    // 前 3 个参数保留旧版布局，末尾可选参数为服务端实际到账量。
    public static class ShrineF
    {
        public const int Chunk = 1, Owner = 2, Seconds = 3, Xp = 4, Heal = 5;
        public const int MinLen = 4;
    }
    public const string Left = "LEFT";
    public const string Lvl = "LVL";
    public const string Pend = "PEND";
    public const string Offer = "OFFER";
    public const string Card = "CARD";
    public const string Orb = "ORB";
    public const string Warn = "WARN";
    public const string Drop = "DROP";
    public const string End = "END";

    /// <summary>SLAM：下砸冲击波。位置 + 半径 + 强度</summary>
    public static class SlamF
    {
        public const int Id = 1, X = 2, Y = 3, Z = 4, Radius = 5, Power = 6;
        public const int MinLen = 7;
    }

    /// <summary>HIT：球撞球。a 打 b，伤害 + 命中点</summary>
    public static class HitF
    {
        public const int A = 1, B = 2, Dmg = 3, X = 4, Y = 5, Z = 6;
        public const int MinLen = 7;
    }

    /// <summary>WAVE：冲击波扫到某人。注意**没有坐标**，别用 HIT 的位置去读</summary>
    public static class WaveF
    {
        public const int Owner = 1, Victim = 2, Dmg = 3;
        public const int MinLen = 4;
    }

    /// <summary>DIE：阵亡</summary>
    public static class DieF
    {
        // v4 旧包只有前两项。新包附加判定类型和实际发放的经验。
        public const int Victim = 1, Killer = 2, Cause = 3, Reward = 4;
        public const string Direct = "DIRECT", Terrain = "TERRAIN", Fall = "FALL";
        public const int MinLen = 3;
    }

    /// <summary>LEFT：掉线</summary>
    public static class LeftF
    {
        public const int Ball = 1;
        public const int MinLen = 2;
    }

    /// <summary>LVL：升级</summary>
    public static class LvlF
    {
        public const int Ball = 1, Level = 2;
        public const int MinLen = 3;
    }

    /// <summary>PEND：还剩几次待选卡</summary>
    public static class PendF
    {
        public const int Ball = 1, Count = 2;
        public const int MinLen = 3;
    }

    /// <summary>OFFER：抽卡。<c>p[Ball]</c> 之后每一项是一张卡，用 <see cref="Proto.ValueSep"/> 切子字段</summary>
    public static class OfferF
    {
        public const int Ball = 1;
        public const int FirstCard = 2;
        public const int MinLen = 3;

        // 卡片 token 内部（Split(ValueSep) 之后）
        public const int CardId = 0, CardName = 1, CardDesc = 2, CardTree = 3, CardRequires = 4;
        public const int CardFieldCount = 5;
    }

    /// <summary>CARD：选完卡（飘字用）</summary>
    public static class CardF
    {
        public const int Ball = 1, Stack = 2, CardId = 3, Name = 4;
        public const int MinLen = 5;
    }

    /// <summary>ORB：吃到经验</summary>
    public static class OrbF
    {
        // OrbId 是第 41 轮加的第 4 个参数：客户端据此知道「是哪个点被吃了」，
        // 才能让那一个点飞向吃球者，而不是整批一起消失。
        public const int Ball = 1, Xp = 2, OrbId = 3;
        public const int MinLen = 4;
    }

    /// <summary>WARN：区块崩塌预警</summary>
    public static class WarnF
    {
        public const int Chunk = 1;
        public const int MinLen = 2;
    }

    /// <summary>DROP：区块崩塌</summary>
    public static class DropF
    {
        public const int Chunk = 1;
        public const int MinLen = 2;
    }

    /// <summary>END：对局结束</summary>
    public static class EndF
    {
        public const int Winner = 1;
        public const int MinLen = 2;
    }
}

/// <summary>服务端建事件行。客户端永远不会调这里，但放在同一个文件里能保证两边同步。</summary>
public static class EvtLine
{
    static StringBuilder New(string name)
    {
        return new StringBuilder(64).Append(Msg.Evt).Append(Proto.Sep).Append(name).Append(Proto.Sep);
    }

    public static string Slam(int id, float x, float y, float z, float radius, float power)
    {
        return New(Evt.Slam).Append(id).Append(Proto.Sep)
            .Append(Proto.Num(x)).Append(Proto.Sep)
            .Append(Proto.Num(y)).Append(Proto.Sep)
            .Append(Proto.Num(z)).Append(Proto.Sep)
            .Append(Proto.Num(radius)).Append(Proto.Sep)
            .Append(Proto.Num(power)).ToString();
    }

    public static string Hit(int a, int b, float dmg, float x, float y, float z)
    {
        return New(Evt.Hit).Append(a).Append(Proto.Sep)
            .Append(b).Append(Proto.Sep)
            .Append(Proto.Num(dmg)).Append(Proto.Sep)
            .Append(Proto.Num(x)).Append(Proto.Sep)
            .Append(Proto.Num(y)).Append(Proto.Sep)
            .Append(Proto.Num(z)).ToString();
    }

    public static string Wave(int owner, int victim, float dmg)
    {
        return New(Evt.Wave).Append(owner).Append(Proto.Sep)
            .Append(victim).Append(Proto.Sep)
            .Append(Proto.Num(dmg)).ToString();
    }

    public static string Shrine(int chunk, int owner, int seconds, float xp, float heal)
    {
        return New(Evt.Shrine).Append(chunk).Append(Proto.Sep).Append(owner).Append(Proto.Sep)
            .Append(seconds).Append(Proto.Sep).Append(Proto.Num(xp)).Append(Proto.Sep)
            .Append(Proto.Num(heal)).ToString();
    }

    public static string Die(int victim, int killer)
    {
        return New(Evt.Die).Append(victim).Append(Proto.Sep).Append(killer).ToString();
    }

    public static string Die(int victim, int killer, string cause, float reward)
    {
        return Die(victim, killer) + Proto.Sep + cause + Proto.Sep + Proto.Num(reward);
    }

    public static string Left(int ball)
    {
        return New(Evt.Left).Append(ball).ToString();
    }

    public static string Lvl(int ball, int level)
    {
        return New(Evt.Lvl).Append(ball).Append(Proto.Sep).Append(level).ToString();
    }

    public static string Pend(int ball, int count)
    {
        return New(Evt.Pend).Append(ball).Append(Proto.Sep).Append(count).ToString();
    }

    public static string Card(int ball, int stack, string cardId, string cardName)
    {
        return New(Evt.Card).Append(ball).Append(Proto.Sep)
            .Append(stack).Append(Proto.Sep)
            .Append(cardId).Append(Proto.Sep)
            .Append(Proto.Esc(cardName)).ToString();
    }

    public static string Orb(int ball, float xp, int orbId)
    {
        return New(Evt.Orb).Append(ball).Append(Proto.Sep)
            .Append(Proto.Num(xp)).Append(Proto.Sep)
            .Append(orbId).ToString();
    }

    public static string Warn(int chunk)
    {
        return New(Evt.Warn).Append(chunk).ToString();
    }

    public static string Drop(int chunk)
    {
        return New(Evt.Drop).Append(chunk).ToString();
    }

    public static string End(string winnerName)
    {
        return New(Evt.End).Append(Proto.Esc(winnerName)).ToString();
    }

    /// <summary>
    /// OFFER 是一行里塞 N 张卡：<c>EVT OFFER &lt;球&gt; &lt;id|名|描述|树|前置&gt; ...</c>
    /// 单张卡的拼装放在这里，调用方只负责收集卡片数据。
    /// </summary>
    public static void AppendOfferCard(StringBuilder sb, string cardId, string name, string desc, string tree, string requires)
    {
        // 卡片 token 内部用 ItemSep 分隔 —— 外层按 Sep（空格）切 token，
        // 这里不能再用 ValueSep（逗号），否则和服务端发出的格式对不上。
        sb.Append(Proto.Sep).Append(cardId).Append(Proto.ItemSep)
          .Append(Proto.Esc(name)).Append(Proto.ItemSep)
          .Append(Proto.Esc(desc)).Append(Proto.ItemSep)
          .Append(Proto.Esc(tree)).Append(Proto.ItemSep)
          .Append(Proto.Esc(requires));
    }

    public static string OfferBegin(int ballId)
    {
        return Msg.Evt + Proto.Sep + Evt.Offer + Proto.Sep + ballId;
    }
}

/// <summary>
/// 地图二进制格式（MAP 消息的 base64 内容）。
///
/// 布局：2 字节头（Cols、CellsPerChunk）+ 每格 4 字节（高度 uint16 量化 + flags + 柱高）。
/// 128×128 格 = 64 KB。
///
/// 美术扩展要注意：<b>flags 只剩 bit3 和 bit7 两个空闲位</b>。想要「地形材质变体」这类
/// 超过 2 个取值的属性，只能加字节（CellBytes 4 → 5）并升 Proto.Version。
/// </summary>
public static class MapBlob
{
    /// <summary>头长度：Cols + CellsPerChunk</summary>
    public const int HeaderBytes = 2;

    /// <summary>每格字节数：高度 2 + flags 1 + 柱高 1</summary>
    public const int CellBytes = 4;

    /// <summary>高度量化：0.01 m 一分</summary>
    public const float HeightQuant = 100f;

    /// <summary>高度零点偏移（让 -10 m 也能用 uint16 表示）</summary>
    public const int HeightBias = 1000;

    // ---- flags 位定义（两端共用，别再写 `& 2` 这种字面量）
    public const byte FlagVoid = 1;      // 这一格是虚空（没有地板）
    public const byte FlagWall = 2;      // 两层高的墙
    public const byte FlagPillar = 4;    // 柱子
    public const int ZoneShift = 4;      // 分区 id 在 bit4..6
    public const byte ZoneMask = 7;

    /// <summary>分区 id（0=B 大地 1=P 跑酷 2=M 迷宫 3=V 竖井 4=C 连接件）</summary>
    public static int ZoneOf(byte flags)
    {
        return (flags >> ZoneShift) & ZoneMask;
    }

    public static byte WithZone(byte flags, int zone)
    {
        return (byte)((flags & ~(ZoneMask << ZoneShift)) | ((zone & ZoneMask) << ZoneShift));
    }

    /// <summary>分区 id → 单字符标记（和服务端 MapData.Zone 一致）</summary>
    public static char ZoneChar(int zone)
    {
        return zone switch { 1 => 'P', 2 => 'M', 3 => 'V', 4 => 'C', 5 => 'S', 6 => 'L', _ => 'B' };
    }

    public static int ZoneId(char zone)
    {
        return zone switch { 'P' => 1, 'M' => 2, 'V' => 3, 'C' => 4, 'S' => 5, 'L' => 6, _ => 0 };
    }

    /// <summary>
    /// 一份地图 blob 的完整字节数。
    ///
    /// 注意参数是**每边格子数**（128），不是区块数（16）：blob 头里的 Cols 是区块数，
    /// 但格子数据是按 Cells×Cells 铺的。这两个数搞混会直接越界（第 40 轮踩过一次）。
    /// </summary>
    public static int ExpectedBytes(int cells)
    {
        return HeaderBytes + cells * cells * CellBytes;
    }

    /// <summary>高度量化（NaN = 虚空格）</summary>
    public static ushort QuantHeight(float h)
    {
        if (float.IsNaN(h)) return 0;
        int q = (int)(h * HeightQuant) + HeightBias;
        if (q < 0) q = 0;
        if (q > 65535) q = 65535;
        return (ushort)q;
    }

    public static float DequantHeight(ushort q)
    {
        return (q - HeightBias) / HeightQuant;
    }
}
