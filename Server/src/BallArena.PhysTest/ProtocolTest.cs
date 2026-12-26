using System;
using System.Text;

namespace BallArena.PhysTest;

/// <summary>
/// 协议契约回归。
///
/// 目的只有一个：**改协议时漏改一端，必须在这里红。**
///
/// 覆盖四件事：
///   1. 编解码往返一致（字段位置、顺序、精度）
///   2. 每种事件的参数个数和 <c>Evt.xxxF.MinLen</c> 对得上
///   3. 地图格子的位定义 / 高度量化往返一致
///   4. 短包必须被拒绝（不能把老服务器的包读成垃圾数据）
///
/// 运行：<c>dotnet run -c Release -- --proto</c>（在 Server/src/BallArena.PhysTest 下）
///
/// 注意：这个测试跑的是**服务端编译进来的 Protocol.cs**，也就是 Unity 端同一个物理文件。
/// 它能抓的是「字段常量 / 结构体 / 编解码三者自相矛盾」；抓不到的是「客户端忘了调用」，
/// 那种只能靠端到端对局验证。
/// </summary>
internal static class ProtocolTest
{
    static int _fail;

    public static int Run()
    {
        _fail = 0;
        Console.WriteLine($"协议契约测试（Proto.Version = {Proto.Version}）");
        Console.WriteLine();

        SnapRoundTrip();
        OrbsRoundTrip();
        EventShapes();
        MapCellRoundTrip();
        FlagBits();

        Console.WriteLine();
        if (_fail == 0)
        {
            Console.WriteLine("全部通过。");
            return 0;
        }
        Console.WriteLine($"失败 {_fail} 项。");
        return 1;
    }

    // ------------------------------------------------------------------ 各项

    static void SnapRoundTrip()
    {
        Console.WriteLine("[SNAP]");

        var b = new SnapBall
        {
            id = 7,
            x = 1.5f, y = -2.25f, z = 33.33f,
            vx = 0.1f, vy = -9.8f, vz = 2f,
            hp = 42f, maxHp = 60f,
            level = 5,
            xpInto = 17f,
            radius = 0.55f,
            flags = (byte)(SnapCodec.FlagAlive | SnapCodec.FlagBot),
            dashCd = 0.75f,
            xpNeed = 120f,
            skillCd = 0.4f
        };

        var sb = new StringBuilder();
        SnapCodec.Write(sb, b);
        var f = sb.ToString().Split(Proto.ValueSep);

        Check("字段数 == Count", f.Length == SnapCodec.Count, $"{f.Length} != {SnapCodec.Count}");
        Check("TryRead 成功", SnapCodec.TryRead(f, out var r), "解码失败");

        Check("id", r.id == b.id, $"{r.id} != {b.id}");
        Near("x", r.x, b.x);
        Near("y", r.y, b.y);
        Near("z", r.z, b.z);
        Near("vx", r.vx, b.vx);
        Near("vy", r.vy, b.vy);
        Near("vz", r.vz, b.vz);
        Near("hp", r.hp, b.hp);
        Near("maxHp", r.maxHp, b.maxHp);
        Check("level", r.level == b.level, $"{r.level} != {b.level}");
        Near("xpInto", r.xpInto, b.xpInto);
        Near("radius", r.radius, b.radius);
        Check("flags", r.flags == b.flags, $"{r.flags} != {b.flags}");
        Near("dashCd", r.dashCd, b.dashCd);
        Near("xpNeed", r.xpNeed, b.xpNeed);
        Near("skillCd", r.skillCd, b.skillCd);

        // 每个位置都必须真的被读到：把任意一个字段改成一个哨兵值，
        // 只要解码后对应成员没变，就说明那个位置的常量指错了。
        float[] probes = { 11.11f, 22.22f, 33.33f, 44.44f, 55.55f, 66.66f, 77.77f, 88.88f, 99.99f, 12.34f, 23.45f, 34.56f, 45.67f };
        int[] floatSlots = { SnapCodec.X, SnapCodec.Y, SnapCodec.Z, SnapCodec.Vx, SnapCodec.Vy, SnapCodec.Vz,
                             SnapCodec.Hp, SnapCodec.MaxHp, SnapCodec.XpInto, SnapCodec.Radius, SnapCodec.DashCd, SnapCodec.XpNeed, SnapCodec.SkillCd };
        for (int i = 0; i < floatSlots.Length; i++)
        {
            var copy = (string[])f.Clone();
            copy[floatSlots[i]] = Proto.Num(probes[i]);
            SnapCodec.TryRead(copy, out var p);
            float got = p.x, want = probes[i];
            switch (floatSlots[i])
            {
                case SnapCodec.X: got = p.x; break;
                case SnapCodec.Y: got = p.y; break;
                case SnapCodec.Z: got = p.z; break;
                case SnapCodec.Vx: got = p.vx; break;
                case SnapCodec.Vy: got = p.vy; break;
                case SnapCodec.Vz: got = p.vz; break;
                case SnapCodec.Hp: got = p.hp; break;
                case SnapCodec.MaxHp: got = p.maxHp; break;
                case SnapCodec.XpInto: got = p.xpInto; break;
                case SnapCodec.Radius: got = p.radius; break;
                case SnapCodec.DashCd: got = p.dashCd; break;
                case SnapCodec.XpNeed: got = p.xpNeed; break;
                case SnapCodec.SkillCd: got = p.skillCd; break;
            }
            Near($"位置 {floatSlots[i]} 独立生效", got, want);
        }

        // 短包必须拒绝：老服务器少发字段时客户端应该跳过这个球，而不是读出半条垃圾
        var shortArr = new string[SnapCodec.Count - 1];
        for (int i = 0; i < shortArr.Length; i++) shortArr[i] = f[i];
        Check("短包被拒绝", !SnapCodec.TryRead(shortArr, out _), "字段不够却接受了");

        // 位置常量必须两两不同，且在 [0, Count) 内
        var used = new System.Collections.Generic.HashSet<int>();
        int[] all = { SnapCodec.Id, SnapCodec.X, SnapCodec.Y, SnapCodec.Z, SnapCodec.Vx, SnapCodec.Vy, SnapCodec.Vz,
                      SnapCodec.Hp, SnapCodec.MaxHp, SnapCodec.Level, SnapCodec.XpInto, SnapCodec.Radius,
                      SnapCodec.Flags, SnapCodec.DashCd, SnapCodec.XpNeed, SnapCodec.SkillCd };
        bool ok = true;
        foreach (var s in all) if (s < 0 || s >= SnapCodec.Count || !used.Add(s)) ok = false;
        Check("位置常量无重复且合法", ok, string.Join(",", all));
        Check("位置常量个数 == Count", all.Length == SnapCodec.Count, $"{all.Length} != {SnapCodec.Count}");
    }

    static void OrbsRoundTrip()
    {
        Console.WriteLine();
        Console.WriteLine("[ORBS]");

        var o = new OrbSnap { id = 3, x = -12.5f, y = 0.75f, z = 44.44f, big = true };
        var sb = new StringBuilder();
        OrbSnapCodec.Write(sb, o);
        var f = sb.ToString().Split(Proto.ValueSep);

        Check("字段数 == Count", f.Length == OrbSnapCodec.Count, $"{f.Length} != {OrbSnapCodec.Count}");
        Check("TryRead 成功", OrbSnapCodec.TryRead(f, out var r), "解码失败");
        Check("id", r.id == o.id, "");
        Near("x", r.x, o.x);
        Near("y", r.y, o.y);
        Near("z", r.z, o.z);
        Check("big", r.big == o.big, "");

        var shortArr = new string[OrbSnapCodec.Count - 1];
        Check("短包被拒绝", !OrbSnapCodec.TryRead(shortArr, out _), "字段不够却接受了");
    }

    /// <summary>
    /// 服务端建出来的行，按空格切之后：
    ///   长度 == Evt.xxxF.MinLen + 1（多出来的那个是行首的 "EVT"，客户端会剥掉）
    ///   第 0 个 token 是 "EVT"，第 1 个是事件名
    /// </summary>
    static void EventShapes()
    {
        Console.WriteLine();
        Console.WriteLine("[EVT]");

        Shape("SLAM", EvtLine.Slam(1, 2, 3, 4, 5, 6), Evt.Slam, Evt.SlamF.MinLen);
        Shape("HIT", EvtLine.Hit(1, 2, 3, 4, 5, 6), Evt.Hit, Evt.HitF.MinLen);
        Shape("WAVE", EvtLine.Wave(1, 2, 3), Evt.Wave, Evt.WaveF.MinLen);
        Shape("DIE", EvtLine.Die(1, 2), Evt.Die, Evt.DieF.MinLen);
        Shape("LEFT", EvtLine.Left(1), Evt.Left, Evt.LeftF.MinLen);
        Shape("LVL", EvtLine.Lvl(1, 2), Evt.Lvl, Evt.LvlF.MinLen);
        Shape("PEND", EvtLine.Pend(1, 2), Evt.Pend, Evt.PendF.MinLen);
        Shape("CARD", EvtLine.Card(1, 2, "c1", "名字 带空格"), Evt.Card, Evt.CardF.MinLen);
        Shape("ORB", EvtLine.Orb(1, 2, 3), Evt.Orb, Evt.OrbF.MinLen);
        Shape("WARN", EvtLine.Warn(1), Evt.Warn, Evt.WarnF.MinLen);
        Shape("DROP", EvtLine.Drop(1), Evt.Drop, Evt.DropF.MinLen);
        Shape("END", EvtLine.End("赢家"), Evt.End, Evt.EndF.MinLen);

        // OFFER 变长：起始行 + 一张卡
        var sb = new StringBuilder();
        sb.Append(EvtLine.OfferBegin(5));
        EvtLine.AppendOfferCard(sb, "c1", "大", "描述", "tree", "");
        Shape("OFFER(1 张)", sb.ToString(), Evt.Offer, Evt.OfferF.MinLen);

        // 卡片 token 的子字段数必须和 OfferF.CardFieldCount 一致
        var offerTokens = sb.ToString().Split(Proto.Sep);
        // 服务端行比客户端多一个行首 "EVT"，所以索引要 +1（和 MinLen + 1 同理）
        var cardParts = offerTokens[Evt.OfferF.FirstCard + 1].Split(Proto.ItemSep);
        Check("OFFER 卡片子字段数", cardParts.Length == Evt.OfferF.CardFieldCount,
              $"{cardParts.Length} != {Evt.OfferF.CardFieldCount}");

        // 带空格的字段必须能原样还原（Esc/Unesc 闭环）
        Check("Esc/Unesc 闭环", Proto.Unesc(Proto.Esc("无敌 之光")) == "无敌 之光",
              Proto.Unesc(Proto.Esc("无敌 之光")));
        Check("Esc 去掉了空格", Proto.Esc("a b") == "a+b", Proto.Esc("a b"));
    }

    static void Shape(string label, string line, string expectedName, int minLen)
    {
        var t = line.Split(Proto.Sep);
        Check($"{label} 行首是 EVT", t.Length > 0 && t[0] == Msg.Evt, t.Length > 0 ? t[0] : "(空)");
        Check($"{label} 事件名", t.Length > 1 && t[1] == expectedName, t.Length > 1 ? t[1] : "(空)");
        Check($"{label} 参数个数", t.Length == minLen + 1, $"行长 {t.Length}，应为 {minLen + 1}（MinLen {minLen} + 行首 EVT）");
    }

    static void MapCellRoundTrip()
    {
        Console.WriteLine();
        Console.WriteLine("[MAP]");

        Check("ExpectedBytes(128)", MapBlob.ExpectedBytes(128) == MapBlob.HeaderBytes + 128 * 128 * MapBlob.CellBytes,
              MapBlob.ExpectedBytes(128).ToString());

        float[] heights = { 0f, 0.5f, -8.25f, 12.34f, -10f, 55.5f };
        foreach (var h in heights)
        {
            float back = MapBlob.DequantHeight(MapBlob.QuantHeight(h));
            Near($"高度 {h} 往返", back, h);
        }

        // 虚空格用 NaN 表示，量化成 0；解包时靠 flags 里的 FlagVoid 还原成 NaN
        Check("NaN 量化", MapBlob.QuantHeight(float.NaN) == 0, MapBlob.QuantHeight(float.NaN).ToString());

        for (int z = 0; z <= 4; z++)
        {
            byte f = MapBlob.WithZone((byte)(MapBlob.FlagWall | MapBlob.FlagPillar), z);
            Check($"zone {z} 与 flag 共存",
                  MapBlob.ZoneOf(f) == z && (f & MapBlob.FlagWall) != 0 && (f & MapBlob.FlagPillar) != 0,
                  $"flags={f}");
            Check($"ZoneChar/ZoneId 往返 {z}", MapBlob.ZoneId(MapBlob.ZoneChar(z)) == z,
                  $"{MapBlob.ZoneChar(z)}");
        }

        // 越界的 zone 不能污染到 flags 的其它位
        byte over = MapBlob.WithZone(MapBlob.FlagVoid, 7);
        Check("zone 掩码不越界", (over & MapBlob.FlagVoid) != 0 && MapBlob.ZoneOf(over) == 7, over.ToString());
    }

    static void FlagBits()
    {
        Console.WriteLine();
        Console.WriteLine("[FLAGS]");

        byte[] bits = { SnapCodec.FlagAlive, SnapCodec.FlagGrounded, SnapCodec.FlagSlamming,
                        SnapCodec.FlagDashing, SnapCodec.FlagHovering, SnapCodec.FlagBot, SnapCodec.FlagSkillUnlocked };
        bool distinct = true;
        for (int i = 0; i < bits.Length; i++)
        {
            if (bits[i] == 0 || (bits[i] & (bits[i] - 1)) != 0) distinct = false;   // 必须是单 bit
            for (int j = i + 1; j < bits.Length; j++)
                if ((bits[i] & bits[j]) != 0) distinct = false;
        }
        Check("快照 flags 各自单 bit 且互不重叠", distinct, "有位重叠或不是单 bit");

        byte[] mapBits = { MapBlob.FlagVoid, MapBlob.FlagWall, MapBlob.FlagPillar };
        bool mapDistinct = true;
        foreach (var b in mapBits)
        {
            if (b == 0 || (b & (b - 1)) != 0) mapDistinct = false;
            for (int j = 0; j < mapBits.Length; j++) if (mapBits[j] != b && (b & mapBits[j]) != 0) mapDistinct = false;
        }
        Check("地图 flags 各自单 bit", mapDistinct, "有位重叠");
        Check("地图 zone 位不与 flags 冲突",
              (MapBlob.ZoneMask << MapBlob.ZoneShift & (MapBlob.FlagVoid | MapBlob.FlagWall | MapBlob.FlagPillar)) == 0,
              "zone 位压到了 flags 上");
    }

    // ------------------------------------------------------------------ 断言

    static void Check(string label, bool ok, string detail)
    {
        if (ok)
        {
            Console.WriteLine($"  [ok]   {label}");
            return;
        }
        _fail++;
        Console.WriteLine($"  [FAIL] {label}" + (string.IsNullOrEmpty(detail) ? "" : $"  —— {detail}"));
    }

    /// <summary>浮点比较：线上格式是两位小数，所以容差按四舍五入来</summary>
    static void Near(string label, float got, float want)
    {
        Check(label, Math.Abs(got - want) <= 0.011f, $"{got} vs {want}");
    }
}
