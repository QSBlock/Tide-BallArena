using System;
using System.Collections.Generic;
using BallArena.Sim;

namespace BallArena.PhysTest
{
    /// <summary>
    /// 物理回归测试：关掉崩塌、关掉 AI、关掉经验，只放一个球，给它随机输入，
    /// 看它会不会在「地图界内」掉到 killY 以下。
    ///
    /// 这是「走着走着穿过平台掉下虚空」的确定性复现器。退出码 0 = 全部通过。
    ///   用法：dotnet run -c Release -- [地图数] [帧数] [-v]
    /// </summary>
    internal static class Program
    {
        static int TideTest()
        {
            void Check(bool ok,string label) { if(!ok) throw new Exception(label); }
            foreach (int size in new[]{12,24,33,48,64}) {
                var watch=System.Diagnostics.Stopwatch.StartNew();
                for(int seed=1;seed<=5;seed++) {
                    var m=MapGen.Build(seed,size,.34f,.32f,.14f,.20f);
                    var back=MapData.Deserialize(m.Serialize());
                    Check(m.Cols==size && back.Zone.SequenceEqual(m.Zone),"zone roundtrip");
                    Check(m.ChunkOrder.Distinct().Count()==size*size,"collapse order");
                    Check(m.SpawnCandidates.Count>=24,"spawn positions");
                    Check(m.Zone.Count(z=>z=='S')==52 && m.Zone.Count(z=>z=='L')==208,"shrine count");
                    if(seed==1)Console.WriteLine($"{size}x{size} "+string.Join(" ",m.Zone.GroupBy(z=>z).Select(g=>$"{g.Key}:{100.0*g.Count()/m.Zone.Length:F1}%")));
                }
                Console.WriteLine($"  generate + roundtrip mean {watch.ElapsedMilliseconds/5.0:F1} ms");
            }
            var w=new World();
            w.Cfg.CollapseEnabled=false;
            w.Cfg.OrbMax=0;
            w.Build(42,24,2,0);
            var s=w.Shrines.Single(q=>q.Kind=='S');
            var a=w.Balls[0];var b=w.Balls[1];
            a.Pos=new Vec3(s.X-1,.5f,s.Z); b.Pos=new Vec3(s.X+1,.5f,s.Z);
            void Step(int count){for(int i=0;i<count;i++)w.Step();}
            Step(110);
            Check(s.Ready==0 && a.Xp==0 && b.Xp==0,"contested");
            a.SkillCd=6;a.Health=30;
            b.Pos=new Vec3(s.X+6,.5f,s.Z);
            Step(100);
            Check(s.Ready>w.Time && a.Xp>0 && a.Health>30 && a.SkillCd<=0,"claim");
            var xp=a.Xp; Step(100); Check(a.Xp==xp,"lockout");
            var c=new CardDef{Id="guard"};c.Effects.Add(("DashGuard",.45f));c.Effects.Add(("LastStand",.25f));
            w.Cards.Add(c);a.Stacks[c.Id]=1;w.Recompute(a);
            a.Dashing=true;a.Health=20;w.Damage(a,10,b.Id);
            Check(Math.Abs(a.Health-15.875f)<.01f,"guard");
            Console.WriteLine("TIDE PASS");
            return 0;
        }

        static int Main(string[] args)
        {
            if(Array.IndexOf(args,"--shrines")>=0)return ShrineCases.Run();
            if(Array.IndexOf(args,"--terrain")>=0)return TerrainCases.Run();
            if(Array.IndexOf(args,"--tide")>=0)return TideTest();
            if (Array.IndexOf(args, "--ai") >= 0) return AiMain(args);
            if (Array.IndexOf(args, "--offer") >= 0) return OfferMain();
            if (Array.IndexOf(args, "--rogue") >= 0) return RogueMain();
            if (Array.IndexOf(args, "--snap") >= 0) return SnapMain();
            if (Array.IndexOf(args, "--end") >= 0) return EndMain();
            if (Array.IndexOf(args, "--collapse") >= 0) return CollapseMain();
            if (Array.IndexOf(args, "--block") >= 0) return BlockMain();
            if (Array.IndexOf(args, "--probe") >= 0) return Probe.Run(args);
            if (Array.IndexOf(args, "--proto") >= 0) return ProtocolTest.Run();

            int seeds = args.Length > 0 && int.TryParse(args[0], out var s) ? s : 30;
            int frames = args.Length > 1 && int.TryParse(args[1], out var f) ? f : 3600;
            bool verbose = Array.IndexOf(args, "-v") >= 0;

            int failures = 0;
            int totalFall = 0;
            int totalCavity = 0;

            Console.WriteLine($"物理回归：{seeds} 张地图 x {frames} 帧（崩塌关闭，只看地形吸附）");
            Console.WriteLine();

            for (int seed = 1; seed <= seeds; seed++)
            {
                var r = RunOne(seed, frames, verbose);
                totalFall += r.falls;
                totalCavity += r.cavityFalls;

                if (r.falls > 0)
                {
                    failures++;
                    Console.WriteLine($"  [FAIL] seed {seed}: {r.falls} 次穿地板，首次在第 {r.firstFrame} 帧");
                    if (r.diag != null) Console.WriteLine(r.diag);
                    foreach (var line in r.traces) Console.WriteLine("         " + line);
                }
                else if (verbose)
                {
                    Console.WriteLine($"  [ok]   seed {seed}: 落地 {r.landings} 次，最远 {r.maxDist:F1} m");
                }
            }

            Console.WriteLine();
            if (failures == 0)
            {
                Console.WriteLine($"全部通过：{seeds} 张地图，0 次穿地板。");
                return 0;
            }

            Console.WriteLine($"失败：{failures}/{seeds} 张地图出现穿地板，累计 {totalFall} 次。");
            Console.WriteLine($"另外：掉进台板下方空洞 {totalCavity} 次（高台下方是空的，掉出去属设计，不算穿地板）");
            return 1;
        }

        /// <summary>
        /// 肉鸽扩展回归：无等级上限、三色分类、颜色权重、二段跳、吸血、拾取回血、R 技能。
        /// 用法：dotnet run -c Release -- --rogue
        /// </summary>
        static int RogueMain()
        {
            bool pass = true;
            void Check(string name, bool ok, string detail = "")
            {
                if (!ok) pass = false;
                Console.WriteLine($"  [{(ok ? "ok" : "FAIL")}] {name}{(detail.Length > 0 ? " — " + detail : "")}");
            }

            Console.WriteLine("[LEVEL]");
            var wl = new World();
            wl.Cfg.CollapseEnabled = false; wl.Cfg.XpEnabled = false;
            wl.Build(1, 16, 1, 0);
            int high = wl.LevelForXp(1_000_000f);
            Check("经验成长可超过 31 级", high > 31, $"1,000,000 XP → Lv{high}");
            Check("超过表尾后仍有下一级需求", wl.XpNeedForLevel(31) > 0f, $"Lv31→32 = {wl.XpNeedForLevel(31):F0}");

            Console.WriteLine("[MAP VOID]");
            bool voidOk = false;
            int holes = 0, neg = 0;
            for (int seed = 1; seed <= 20 && !voidOk; seed++)
            {
                var wm = new World();
                wm.Cfg.CollapseEnabled = false; wm.Cfg.XpEnabled = false;
                wm.Build(seed, 16, 1, 0);
                int before = 0;
                foreach (float h in wm.Map.H) if (float.IsNaN(h)) before++;
                if (before == 0) continue;
                var back = MapData.Deserialize(wm.Map.Serialize());
                int after = 0;
                neg = 0;
                foreach (float h in back.H)
                {
                    if (float.IsNaN(h)) after++;
                    else if (h < -0.001f) neg++;
                }
                holes = before;
                voidOk = after == before && neg == 0;
            }
            Check("地图镂空序列化后仍是虚空而不是负高度平台", voidOk,
                $"seed 扫描到 {holes} 个洞，反序列化后负高度格 {neg}");

            Console.WriteLine("[CARD COLOR]");
            var probe = new List<CardDef>
            {
                new CardDef { Id = "u", Tree = "", Requires = "" },
                new CardDef { Id = "p", Tree = "t", Requires = "u" },
                new CardDef { Id = "g", Tree = "t", Requires = "p" },
            };
            CardRules.AssignColors(probe);
            Check("通用卡为蓝", probe[0].Color == CardColor.Blue, probe[0].Color.ToString());
            Check("树中间节点为紫", probe[1].Color == CardColor.Purple, probe[1].Color.ToString());
            Check("树末端节点为金", probe[2].Color == CardColor.Gold, probe[2].Color.ToString());

            Console.WriteLine("[COLOR WEIGHTS]");
            var wc = new World();
            wc.Cfg.CollapseEnabled = false; wc.Cfg.XpEnabled = false;
            wc.Cfg.LevelXpTable = new[] { 0, 5, 10 };
            wc.Cfg.CardBlueWeight = 0; wc.Cfg.CardPurpleWeight = 0; wc.Cfg.CardGoldWeight = 1;
            wc.Build(1, 16, 1, 0);
            wc.Cards.AddRange(probe); // 已带 Color
            wc.Cards[0].MaxStacks = 10; wc.Cards[1].MaxStacks = 10; wc.Cards[2].MaxStacks = 10;
            var bc = wc.Balls[0];
            bc.Stacks["u"] = 1; bc.Stacks["p"] = 1;
            wc.AddXp(bc, 5f, false);
            bool firstGold = bc.PendingOffer != null && bc.PendingOffer.Count == 3 && bc.PendingOffer[0].Color == CardColor.Gold;
            Check("权重只给金色时首张抽到金卡", firstGold,
                bc.PendingOffer != null ? "首张=" + bc.PendingOffer[0].Color : "无 offer");

            var wa = new World();
            wa.Cfg.CollapseEnabled = false; wa.Cfg.XpEnabled = false;
            wa.Cfg.LevelXpTable = new[] { 0, 5 };
            wa.Build(1, 16, 0, 1);
            wa.Cards.AddRange(probe);
            var ba = wa.Balls[0];
            ba.ExternalControlled = true;
            wa.AddXp(ba, 5f, false);
            bool botOffer = ba.IsBot && ba.PendingOffer != null && ba.PendingOffer.Count > 0;
            Check("外部大脑 AI 升级后拿到 OFFER", botOffer,
                botOffer ? $"{ba.PendingOffer.Count} 张，待选 {ba.PendingPicks}" : "无 offer");
            bool picked = botOffer && wa.PickCard(ba.Id, 0);
            Check("外部大脑可以按索引选卡", picked, picked ? "PickCard 返回 true" : "PickCard 返回 false");

            Console.WriteLine("[SPECIALS]");
            var wj = new World();
            wj.Cfg.CollapseEnabled = false; wj.Cfg.XpEnabled = false;
            wj.Build(1, 16, 1, 0);
            var bj = wj.Balls[0];
            bj.Grounded = true; bj.RecoverTimer = 0f; bj.ExtraJumps = 1; bj.AirJumpsLeft = 1;
            bj.Input = new InputState { Buttons = 1 };
            wj.Step();
            bj.Input = new InputState { Buttons = 0 };
            wj.Step();
            bj.Input = new InputState { Buttons = 1 };
            wj.Step();
            Check("二段跳消耗空中跳跃次数", bj.AirJumpsLeft == 0 && !bj.Slamming && bj.Vel.Y > 0f,
                $"left={bj.AirJumpsLeft} slamming={bj.Slamming} vy={bj.Vel.Y:F2}");

            var wd = new World();
            wd.Cfg.CollapseEnabled = false; wd.Cfg.XpEnabled = false;
            wd.Build(1, 16, 1, 1);
            var attacker = wd.Balls[0];
            var victim = wd.Balls[1];
            attacker.Health = 30f; attacker.MaxHealth = 60f; attacker.Lifesteal = 0.5f;
            victim.Health = 60f; victim.MaxHealth = 60f;
            wd.Damage(victim, 10f, attacker.Id);
            Check("吸血按实际伤害回血", MathF.Abs(attacker.Health - 35f) < 0.01f && MathF.Abs(victim.Health - 50f) < 0.01f,
                $"attacker={attacker.Health:F1} victim={victim.Health:F1}");

            var wp = new World();
            wp.Cfg.CollapseEnabled = false; wp.Cfg.XpEnabled = false;
            wp.Build(1, 16, 1, 0);
            wp.Cfg.XpEnabled = true; wp.Cfg.OrbInterval = 999f; wp.Orbs.Clear();
            var bp = wp.Balls[0];
            bp.Health = 20f; bp.HealOnPickupChance = 1f; bp.HealOnPickupAmount = 5f;
            wp.Orbs.Add(new Orb { Id = 99, Pos = bp.Pos, Xp = 0.1f, ExpireAt = wp.Time + 10 });
            wp.Step();
            Check("吸取经验触发回血", bp.Health >= 25f, $"hp={bp.Health:F1}");

            var ws = new World();
            ws.Cfg.CollapseEnabled = false; ws.Cfg.XpEnabled = false;
            ws.Build(1, 16, 1, 0);
            var bs = ws.Balls[0];
            bs.Grounded = true; bs.RecoverTimer = 0f; bs.SkillUnlocked = true; bs.SkillCd = 0f;
            bs.Input = new InputState { Buttons = 4 };
            ws.Step();
            Check("R 技能生成冲击波并进入冷却", bs.SkillCd > 0f && ws.Waves.Count > 0,
                $"cd={bs.SkillCd:F1} waves={ws.Waves.Count}");

            Console.WriteLine(pass ? "== 肉鸽扩展全部通过 ==" : "== 肉鸽扩展存在失败 ==");
            return pass ? 0 : 1;
        }

        sealed class Result
        {
            public int falls;
            public int cavityFalls;
            public int firstFrame = -1;
            public int landings;
            public float maxDist;
            public string diag;
            public readonly List<string> traces = new();
        }

        static Result RunOne(int seed, int frames, bool verbose)
        {
            var res = new Result();

            var w = new World();
            w.Cfg.CollapseEnabled = false;   // 崩塌会让地面合法消失，混进来就没法判
            w.Cfg.AiEnabled = false;
            w.Cfg.XpEnabled = false;
            w.Build(seed, 16, 1, 0);         // 只有 1 个玩家球

            var ball = w.Balls[0];
            var startPos = ball.Pos;

            var rnd = new Rng(seed * 7919 + 13);
            float dirX = 0f, dirZ = 0f;
            int dirHold = 0;

            // 环形缓冲：出问题时回溯最后 N 帧，看清是从哪一步开始掉的
            var ring = new Queue<string>();
            int lastSolidFrame = -1;
            int cavityFrame = -1;      // 最近一次「从台板下方失去支撑」的帧号

            for (int frame = 0; frame < frames; frame++)
            {
                if (!ball.Alive) break;

                if (dirHold-- <= 0)
                {
                    dirHold = 15 + rnd.Next(0, 57);
                    float ang = rnd.Range(0f, M.Pi * 2f);
                    dirX = MathF.Cos(ang);
                    dirZ = MathF.Sin(ang);
                }

                byte buttons = 0;
                if (rnd.Next(0, 100) < 2) buttons |= 1;
                if (rnd.Next(0, 100) < 2) buttons |= 2;

                ball.Input = new InputState { MoveX = dirX, MoveZ = dirZ, Yaw = 0f, Buttons = buttons };

                float topBefore = GroundTopAt(w.Map, ball.Pos.X, ball.Pos.Z);
                bool groundedBefore = ball.Grounded;

                w.Step();

                // 诊断：刚刚从「站着」变成「掉下去」，把脚下 3x3 的格子全打出来
                if (groundedBefore && !ball.Grounded && frame > 60 && ball.Vel.Y <= 0f && res.diag == null)
                {
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine($"--- 掉下去的那一刻 f{frame}，球 ({ball.Pos.X:F2},{ball.Pos.Y:F2},{ball.Pos.Z:F2}) " +
                                  $"bot={ball.Pos.Y - ball.Radius:F3} prev={ball.PrevBottom:F3} vy={ball.Vel.Y:F3}");
                    int cx = w.Map.CellXOfRaw(ball.Pos.X), cz = w.Map.CellZOfRaw(ball.Pos.Z);
                    sb.AppendLine($"    球心格 ({cx},{cz})，Cells={w.Map.Cells}");
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int gx = cx + dx, gz = cz + dz;
                            if (!w.Map.In(gx, gz)) { sb.Append("      越界  "); continue; }
                            int gi = w.Map.Idx(gx, gz);
                            float h = w.Map.H[gi];
                            byte f = w.Map.Flags[gi];
                            bool hasSpan = w.Map.SolidSpan(gx, gz, out float spanLo, out float spanHi);
                            sb.Append($"      ({gx},{gz}) H={(float.IsNaN(h) ? "NaN" : h.ToString("F2"))} " +
                                      $"flags={f} 柱={((f & 4) != 0 ? (w.Map.PillarQ[gi] * 0.1f).ToString("F2") : "-")} " +
                                      $"span={(hasSpan ? $"[{spanLo:F2},{spanHi:F2}]" : "虚空")}");
                        }
                        sb.AppendLine();
                    }
                    res.diag = sb.ToString();
                }

                if (ball.Grounded) res.landings++;
                float d = Vec3.DistanceFlat(ball.Pos, startPos);
                if (d > res.maxDist) res.maxDist = d;

                // 「高台下方是空的」是设计：球心在台板**下方**时，脚下本来就没有地板。
                // 这种情况从台边掉出去是几何事实，不是穿地板 —— 单独记一笔，别混进失败数里。
                if (groundedBefore && !ball.Grounded && ball.Vel.Y <= 0f)
                {
                    if (IsUnderPlate(w.Map, ball.Pos, ball.Radius)) cavityFrame = frame;
                }
                bool cavityFall = cavityFrame >= 0 && frame - cavityFrame <= 90;
                if (cavityFall && ball.Pos.Y < -6f) { res.cavityFalls++; cavityFrame = -1; }

                // 判据：最近 40 帧内还站在实心地面上，且现在球心仍压在实心格上，
                // 却已经掉到 y < -6 —— 这才叫穿过地板。
                // （掉进虚空后在洞底下继续水平飘，飘到实心格正下方，那是误报。）
                float half = w.Map.Cells * 0.5f - 0.6f;
                bool inBounds = MathF.Abs(ball.Pos.X) <= half && MathF.Abs(ball.Pos.Z) <= half;
                bool onSolidCell = !w.Map.IsVoid(w.Map.CellXOf(ball.Pos.X), w.Map.CellZOf(ball.Pos.Z));

                if (ball.Grounded && onSolidCell && inBounds) lastSolidFrame = frame;

                if (inBounds && onSolidCell && ball.Pos.Y < -6f && frame - lastSolidFrame <= 40 && !cavityFall)
                {
                    res.falls++;
                    if (res.firstFrame < 0) res.firstFrame = frame;
                    if (res.traces.Count == 0)
                    {
                        res.traces.Add("--- 最后 " + ring.Count + " 帧 ---");
                        foreach (var line in ring) res.traces.Add(line);
                    }
                    if (res.falls >= 20) break;
                }

                ring.Enqueue($"f{frame} y={ball.Pos.Y,7:F2} bot={ball.Pos.Y - ball.Radius,7:F2} " +
                             $"prev={ball.PrevBottom,7:F2} vy={ball.Vel.Y,7:F2} " +
                             $"g={(ball.Grounded ? 1 : 0)} slam={(ball.Slamming ? 1 : 0)} " +
                             $"top={topBefore,6:F2} xz=({ball.Pos.X:F1},{ball.Pos.Z:F1})");
                while (ring.Count > 300) ring.Dequeue();
            }

            return res;
        }

        /// <summary>
        /// AI 存活测试：只放 AI，不设任何输入，看它们自己在图上打多久、什么时候掉进虚空。
        /// 用法：dotnet run -c Release -- --ai [地图数] [秒数]
        /// </summary>
        static int AiMain(string[] args)
        {
            int seeds = args.Length > 1 && int.TryParse(args[1], out var s) ? s : 20;
            int seconds = args.Length > 2 && int.TryParse(args[2], out var t) ? t : 120;
            int frames = seconds * 60;

            int earlyDeaths = 0;   // 30 秒内就死光的局数

            Console.WriteLine($"AI 存活：{seeds} 张地图 x {seconds} 秒（崩塌关闭，4 个 AI）");
            Console.WriteLine();

            for (int seed = 1; seed <= seeds; seed++)
            {
                var w = new World();
                w.Cfg.CollapseEnabled = false;
                w.Cfg.XpEnabled = false;
                w.Build(seed, 16, 0, 4);

                var born = new System.Text.StringBuilder();
                for (int i = 0; i < w.Balls.Count; i++)
                    born.Append($"#{i}({w.Balls[i].Pos.X:F0},{w.Balls[i].Pos.Z:F0}) ");
                if (seed <= 3) Console.WriteLine($"  seed {seed}: 候选点 {w.Map.SpawnCandidates.Count}，出生 {born}");

                // 记住每个 AI 死在哪一帧
                var deathFrame = new int[w.Balls.Count];
                var trail = new List<string>[w.Balls.Count];
                var lastGround = new Vec3[w.Balls.Count];
                var probedir = new Vec3[w.Balls.Count];
                for (int i = 0; i < deathFrame.Length; i++) deathFrame[i] = -1;

                for (int f = 0; f < frames; f++)
                {
                    w.Step();
                    for (int i = 0; i < w.Balls.Count; i++)
                    {
                        var bb = w.Balls[i];
                        if (deathFrame[i] < 0 && !bb.Alive)
                        {
                            deathFrame[i] = f;
                            if (i == 0 && seed <= 3) Console.WriteLine($"     #{i} 死亡帧 {f}，位置 {bb.Pos}");
                        }
                        // 每 15 帧记一次位置，死亡后回溯用
                        if (deathFrame[i] < 0 && f % 15 == 0)
                        {
                            if (trail[i] == null) trail[i] = new List<string>();
                            trail[i].Add($"f{f}({bb.Pos.X:F0},{bb.Pos.Y:F1},{bb.Pos.Z:F0})g{(bb.Grounded ? 1 : 0)}" +
                                         $"in({bb.Input.MoveX:F1},{bb.Input.MoveZ:F1})v{bb.Vel.Length:F1}");
                        }
                        // 记住最后一次「站在地上」的位置 —— 掉下去是从这里开始的
                        if (deathFrame[i] < 0 && bb.Grounded)
                        {
                            lastGround[i] = bb.Pos;
                            probedir[i] = new Vec3(bb.Input.MoveX, bb.Input.MoveZ, 0f);
                        }
                    }
                    if (w.AliveCount() == 0) break;
                }

                int nulls = 0, voidDeaths = 0, early = 0;
                var detail = new System.Text.StringBuilder();
                for (int i = 0; i < w.Balls.Count; i++)
                {
                    if (deathFrame[i] < 0) { nulls++; detail.Append($"#{w.Balls[i].Id}活 "); continue; }
                    if (deathFrame[i] < 30 * 60) early++;
                    // 死亡时脚下是虚空 → 掉进洞里死的
                    var p = w.Balls[i].Pos;
                    bool overVoid = w.Map.IsVoid(w.Map.CellXOf(p.X), w.Map.CellZOf(p.Z));
                    if (overVoid) voidDeaths++;
                    detail.Append($"#{w.Balls[i].Id}@{(deathFrame[i] / 60f):F0}s{(overVoid ? "掉洞" : "打死")} ");
                    if (overVoid && seed <= 3)
                    {
                        Console.WriteLine($"     #{i} 掉洞轨迹：" + string.Join(" ", trail[i] ?? new List<string>()));
                        var g = lastGround[i];
                        int cx = w.Map.CellXOfRaw(g.X), cz = w.Map.CellZOfRaw(g.Z);
                        // 用那个位置 + 当时的输入复算一次探路：看 PathClear 到底给不给过
                        var probe = new Ball { Pos = g, Radius = 0.5f, Vel = new Vec3(0, 0, 0) };
                        bool ok = w.DebugPathClear(probe, probedir[i].X, probedir[i].Y);
                        Console.WriteLine($"     #{i} 最后一次站地 {g} 格({cx},{cz})，" +
                                          $"探路({probedir[i].X:F2},{probedir[i].Y:F2})={(ok ? "畅通(错)" : "有洞(对)")}，附近格子：");                        var sb2 = new System.Text.StringBuilder();
                        for (int dz = -1; dz <= 1; dz++)
                        {
                            sb2.Append("       ");
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int gx = cx + dx, gz = cz + dz;
                                float h = w.Map.In(gx, gz) ? w.Map.H[w.Map.Idx(gx, gz)] : float.NaN;
                                sb2.Append($"({gx},{gz})H={(float.IsNaN(h) ? "虚" : h.ToString("F1"))}  ");
                            }
                            sb2.AppendLine();
                        }
                        Console.WriteLine(sb2.ToString());
                    }
                }

                if (nulls == 0) earlyDeaths++;
                Console.WriteLine($"  seed {seed,3}: 活到最后 {nulls}/4，30 秒内死 {early}，掉洞 {voidDeaths}  {detail}");
            }

            Console.WriteLine();
            Console.WriteLine($"30 秒内全灭的局数：{earlyDeaths}/{seeds}");
            return 0;
        }

        /// <summary>
        /// PvP 三选一链路 + 升级曲线 + 待选次数：
        ///   1) 曲线逐级递增（不再是每级 25）
        ///   2) 连升两级不会顶掉上一批卡（PendingPicks 攒次数）
        ///   3) 一次 PickCard 只兑现一次，选完才发下一批
        ///   4) SNAP 每个球 16 个字段，第 11 个是「本级已攒」、第 15 个是「本级需求」、第 16 个是「技能冷却」
        /// 用法：dotnet run -c Release -- --offer
        /// </summary>
        static int OfferMain()
        {
            var w = new World();
            w.Cfg.CollapseEnabled = false;
            w.Cfg.XpEnabled = false;
            w.Build(1, 16, 1, 0);          // 1 个真人玩家（IsBot = false）

            for (int i = 0; i < 4; i++)
            {
                w.Cards.Add(new CardDef
                {
                    Id = "c" + i,
                    Name = "强化" + i,
                    Desc = "描述 " + i + " 带空格",
                    Tree = i < 2 ? "巨物树" : "",
                    Requires = "",
                    Weight = 10,
                    MaxStacks = 3
                });
            }

            var b = w.Balls[0];
            Console.WriteLine($"玩家球：IsBot={b.IsBot} Lv={b.Level}");

            // 1) 曲线
            Console.Write("升级曲线（本级需要）：");
            for (int lv = 1; lv <= 10; lv++)
                Console.Write($"L{lv}→{lv + 1}={w.XpNeedForLevel(lv):F0}  ");
            Console.WriteLine();
            Console.WriteLine($"累计阈值：L2={w.XpToReach(2):F0} L3={w.XpToReach(3):F0} L5={w.XpToReach(5):F0} L10={w.XpToReach(10):F0} L16={w.XpToReach(16):F0} L20={w.XpToReach(20):F0}");

            // 2) 一次加够两级（60 = L3 阈值）
            w.AddXp(b, 60f, false);
            int offerCount = b.PendingOffer?.Count ?? 0;
            Console.WriteLine($"加 60 经验后：Lv={b.Level}，当前批次 {offerCount} 张，待选次数 {b.PendingPicks}（应为 Lv3 / 3 张 / 2 次）");

            foreach (var e in w.Events)
                if (e.StartsWith("EVT OFFER")) { Console.WriteLine("下行：" + e); break; }
            foreach (var e in w.Events)
                if (e.StartsWith("EVT PEND")) { Console.WriteLine("下行：" + e); break; }

            // 3) 选第一张：只兑现一次，第二批立刻补上
            bool ok1 = w.PickCard(b.Id, 1);
            int offerAfter1 = b.PendingOffer?.Count ?? 0;
            Console.WriteLine($"PickCard#1 = {ok1}，卡种 {b.Stacks.Count}，剩余次数 {b.PendingPicks}（应 1），新批次 {offerAfter1} 张（应 3）");

            // 4) 选第二张：次数归零，不再发新批次
            bool ok2 = w.PickCard(b.Id, 0);
            int offerAfter2 = b.PendingOffer?.Count ?? 0;
            int totalStacks = 0;
            foreach (var kv in b.Stacks) totalStacks += kv.Value;
            Console.WriteLine($"PickCard#2 = {ok2}，总层数 {totalStacks}（应 2），剩余次数 {b.PendingPicks}（应 0），剩余批次 {offerAfter2} 张（应 0）");

            bool empty = w.PickCard(b.Id, 0);
            Console.WriteLine($"再 PickCard = {empty}（应为 False：offer 已清空）");

            // 5) 快照字段（格式："<tick> <count> <id,x,...>|<id,x,...>"）
            var snap = w.SnapshotLine();
            var firstBall = snap.Split('|')[0];
            var toks = firstBall.Split(' ');
            var f = toks[toks.Length - 1].Split(',');
            Console.WriteLine($"SNAP 首个球字段数 = {f.Length}（应 16），level={f[9]} xpInLevel={f[10]} xpNeed={f[14]} skillCd={f[15]}");

            bool pass = b.Level == 3
                        && w.XpNeedForLevel(1) == 25f
                        && w.XpNeedForLevel(2) > w.XpNeedForLevel(1)
                        && w.XpNeedForLevel(5) > w.XpNeedForLevel(2)
                        && offerCount == 3
                        && ok1 && ok2 && !empty
                        && totalStacks == 2
                        && b.PendingPicks == 0
                        && offerAfter2 == 0
                        && f.Length == 16;

            Console.WriteLine(pass ? "== 通过 ==" : "== 失败 ==");
            return pass ? 0 : 1;
        }

        /// <summary>
        /// 打印一行 SNAP，确认每球字段数（客户端按这个顺序解析）。
        /// 用法：dotnet run -c Release -- --snap
        /// </summary>
        static int SnapMain()
        {
            var w = new World();
            w.Cfg.CollapseEnabled = false;
            w.Cfg.XpEnabled = false;
            w.Build(1, 16, 1, 1);

            var line = w.SnapshotLine();
            Console.WriteLine(line);

            // SNAP <tick> <count> <球1>|<球2>  —— 球用 ',' 分隔
            int firstBar = line.IndexOf('|');
            var head = firstBar > 0 ? line.Substring(0, firstBar) : line;
            var ballPart = head.Substring(head.LastIndexOf(' ') + 1);
            var fields = ballPart.Split(',');
            Console.WriteLine($"每球字段数 = {fields.Length}（应为 16：最后两个是 xpNeed、skillCd）");
            Console.WriteLine($"dashCd = {fields[SnapCodec.DashCd]}（刚出生应为 0），skillCd = {fields[SnapCodec.SkillCd]}（未解锁应为 0）");

            // 让球冲刺一次，看 dashCd 会不会真的动
            var b = w.Balls[0];
            b.Grounded = true;
            b.Input = new InputState { MoveX = 1f, MoveZ = 0f, Buttons = 2 };
            w.Step();
            var after = w.SnapshotLine();
            int bar2 = after.IndexOf('|');
            var h2 = bar2 > 0 ? after.Substring(0, bar2) : after;
            var f2 = h2.Substring(h2.LastIndexOf(' ') + 1).Split(',');
            Console.WriteLine($"冲刺后 dashCd = {f2[SnapCodec.DashCd]}（应接近 1）");

            return fields.Length == 16 && float.Parse(f2[SnapCodec.DashCd], System.Globalization.CultureInfo.InvariantCulture) > 0.5f ? 0 : 1;
        }

        /// <summary>
        /// 结算后物理还要继续跑（玩家在那 10 秒里能自由移动）。
        /// 用法：dotnet run -c Release -- --end
        /// </summary>
        static int EndMain()
        {
            var w = new World();
            w.Cfg.CollapseEnabled = false;
            w.Cfg.XpEnabled = false;
            w.Build(1, 16, 1, 1);          // 1 玩家 + 1 AI

            var me = w.Balls[0];
            var ai = w.Balls[1];

            w.Kill(ai, -1, true);
            w.Step();                      // 触发 CheckMatchEnd

            Console.WriteLine($"AI 阵亡后：MatchOver={w.MatchOver} Winner={w.Winner} WinnerId={w.WinnerId}（应为 0）");

            var before = me.Pos;
            for (int i = 0; i < 60; i++)
            {
                me.Input = new InputState { MoveX = 1f, MoveZ = 0f, Buttons = 0 };
                w.Step();
            }

            float moved = Vec3.DistanceFlat(me.Pos, before);
            Console.WriteLine($"结算后跑 1 秒，球移动 {moved:F2} m（> 0.5 才说明物理没停）");
            Console.WriteLine($"地图崩塌是否停住：CollapseRunning={(w.CollapseRunning ? 1 : 0)}");

            return (w.MatchOver && w.WinnerId == 0 && moved > 0.5f) ? 0 : 1;
        }

        /// <summary>
        /// 崩塌后脚下的格子必须失效（球要掉下去）。
        /// 回归 bug：ResolveTerrain 只看 H 是不是 NaN，而崩塌走的是 ChunkDead，
        /// 于是崩塌之后服务端还以为地在那儿 → 球浮空。
        /// 用法：dotnet run -c Release -- --collapse
        /// </summary>
        static int CollapseMain()
        {
            var w = new World();
            w.Cfg.CollapseEnabled = false;   // 手动控制，不跑自动崩塌
            w.Cfg.XpEnabled = false;
            w.Build(1, 16, 1, 0);

            var b = w.Balls[0];
            for (int i = 0; i < 180; i++)
            {
                b.Input = default;
                w.Step();
            }
            Console.WriteLine($"先让球落地：y={b.Pos.Y:F2} grounded={b.Grounded}");

            int gx = w.Map.CellXOf(b.Pos.X), gz = w.Map.CellZOf(b.Pos.Z);
            int chunk = MapData.ChunkOf(gx, gz, w.Map.Cells);
            w.Map.ChunkDead[chunk] = true;
            Console.WriteLine($"把球心所在区块 #{chunk}（格 {gx},{gz}）标记为崩塌");

            float y0 = b.Pos.Y;
            for (int i = 0; i < 180; i++)
            {
                b.Input = default;
                w.Step();
            }

            Console.WriteLine($"3 秒后：y={b.Pos.Y:F2}（起始 {y0:F2}），Alive={b.Alive}");
            bool fell = b.Pos.Y < y0 - 2f;
            Console.WriteLine(fell ? "球掉下去了 ✓" : "!! 球还浮在空中 —— 崩塌没生效");
            return fell ? 0 : 1;
        }

        /// <summary>球心正上方（同一圈 3x3 格）有没有实心体的底面高于球顶 —— 有就是在台板下方，脚下本来就没地板</summary>
        static bool IsUnderPlate(MapData m, Vec3 pos, float radius)
        {
            int cx = m.CellXOf(pos.X), cz = m.CellZOf(pos.Z);
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int gx = cx + dx, gz = cz + dz;
                    if (!m.In(gx, gz)) continue;
                    if (!m.SolidSpan(gx, gz, out float bottom, out float top)) continue;
                    if (bottom > pos.Y + radius + 0.15f) return true;
                }
            return false;
        }
        static float GroundTopAt(MapData m, float worldX, float worldZ)
        {
            int gx = m.CellXOf(worldX);
            int gz = m.CellZOf(worldZ);
            if (!m.In(gx, gz)) return float.NaN;
            if (m.IsVoid(gx, gz)) return float.NaN;
            return m.GroundTop(gx, gz);
        }

        /// <summary>
        /// 方块碰撞回归：
        ///   1) 从上方落到柱子顶上 → 应该停在柱顶，不能被挤下去
        ///   2) 从上方落到墙顶上 → 同上
        ///   3) 站在高台下方（客户端画的是 0.6 m 厚的板）→ 水平推出不该把球顶出去
        ///   4) 贴地走向矮柱 → 要么被挡住，要么站上柱顶，绝不能钻进柱子里
        /// 用法：dotnet run -c Release -- --block
        /// </summary>
        static int BlockMain()
        {
            var w = new World();
            w.Cfg.CollapseEnabled = false;
            w.Cfg.XpEnabled = false;
            w.Cfg.AiEnabled = false;
            w.Build(7, 16, 1, 0);

            var m = w.Map;
            var b = w.Balls[0];
            int cells = m.Cells;

            int pillarIdx = -1, wallIdx = -1, platHigh = -1, platLow = -1, lowPillar = -1, openPillar = -1;
            for (int gy = 0; gy < cells; gy++)
                for (int gx = 0; gx < cells; gx++)
                {
                    if (m.IsVoid(gx, gy)) continue;
                    int i = m.Idx(gx, gy);
                    bool isWall = (m.Flags[i] & 2) != 0;
                    bool isPillar = (m.Flags[i] & 4) != 0;
                    float ph = m.PillarQ[i] * 0.1f;

                    // 柱子：挑一个四周都不是虚空、地面高度接近的（否则助跑起点直接悬空，测出来的是假失败）
                    if (isPillar && ph >= 1.0f)
                    {
                        bool open = true;
                        for (int k = 0; k < 4 && open; k++)
                        {
                            int nx = gx + (k == 0 ? 1 : k == 1 ? -1 : 0);
                            int ny = gy + (k == 2 ? 1 : k == 3 ? -1 : 0);
                            if (!m.In(nx, ny) || m.IsVoid(nx, ny)) { open = false; break; }
                            if (Math.Abs(m.H[m.Idx(nx, ny)] - m.H[i]) > 0.5f) open = false;
                        }
                        if (open)
                        {
                            if (pillarIdx < 0) pillarIdx = i;
                            if (ph <= 1.6f && openPillar < 0) openPillar = i;
                        }
                    }
                    if (lowPillar < 0 && isPillar && ph > 0.1f && ph <= 0.55f) lowPillar = i;
                    if (wallIdx < 0 && isWall) wallIdx = i;

                    // 高台：本格地板比邻居高一截，且本格不是墙/柱
                    if (platHigh < 0 && !isWall && !isPillar && m.H[i] >= 1.8f)
                    {
                        for (int k = 0; k < 4; k++)
                        {
                            int nx = gx + (k == 0 ? 1 : k == 1 ? -1 : 0);
                            int ny = gy + (k == 2 ? 1 : k == 3 ? -1 : 0);
                            if (!m.In(nx, ny) || m.IsVoid(nx, ny)) continue;
                            int ni = m.Idx(nx, ny);
                            if ((m.Flags[ni] & 6) != 0) continue;
                            if (m.H[ni] <= m.H[i] - 1.0f) { platHigh = i; platLow = ni; break; }
                        }
                    }
                }

            Console.WriteLine($"选定：柱={Desc(pillarIdx)} 开阔柱={Desc(openPillar)} 矮柱={Desc(lowPillar)} 墙={Desc(wallIdx)} 高台={Desc(platHigh)}（邻格 {Desc(platLow)}）");

            // 客户端把同高同类的墙/柱贪心合并成一个盒子；合并时如果不比高度，
            // 横跨台阶的那一段就会画错位置（服务端是按格判的）→ 「碰撞箱与模型不一致」。
            int stepWalls = 0, stepPillars = 0;
            for (int gy = 0; gy < cells; gy++)
                for (int gx = 0; gx < cells; gx++)
                {
                    if (m.IsVoid(gx, gy)) continue;
                    int i = m.Idx(gx, gy);
                    bool isWall = (m.Flags[i] & 2) != 0;
                    bool isPillar = (m.Flags[i] & 4) != 0;
                    if (!isWall && !isPillar) continue;
                    for (int k = 0; k < 4; k++)
                    {
                        int nx = gx + (k == 0 ? 1 : k == 1 ? -1 : 0);
                        int ny = gy + (k == 2 ? 1 : k == 3 ? -1 : 0);
                        if (!m.In(nx, ny) || m.IsVoid(nx, ny)) continue;
                        int ni = m.Idx(nx, ny);
                        if (Math.Abs(m.H[ni] - m.H[i]) < 0.05f) continue;
                        if (isWall && (m.Flags[ni] & 2) != 0) stepWalls++;
                        if (isPillar && (m.Flags[ni] & 4) != 0) stepPillars++;
                    }
                }
            Console.WriteLine($"跨台阶的相邻格：墙 {stepWalls} 处、柱 {stepPillars} 处（这些位置的合并盒子必须按高度分组画，否则模型与碰撞箱不一致）");

            int fail = 0;

            // ---- 1) 柱顶 ----
            if (pillarIdx >= 0)
            {
                float st = m.H[pillarIdx] + m.PillarQ[pillarIdx] * 0.1f;
                DropOnto(w, b, pillarIdx, st + b.Radius + 2f, 240, out var y, out var grounded);
                bool ok = grounded && Math.Abs(y - (st + b.Radius)) < 0.08f;
                Console.WriteLine($"1) 柱顶落下：停在 y={y:F2}（应 {st + b.Radius:F2}），grounded={grounded} → {(ok ? "通过" : "失败")}");
                if (!ok) fail++;
            }

            // ---- 2) 墙顶 ----
            if (wallIdx >= 0)
            {
                float st = m.H[wallIdx] + 1.3f;
                DropOnto(w, b, wallIdx, st + b.Radius + 2f, 240, out var y, out var grounded);
                bool ok = grounded && Math.Abs(y - (st + b.Radius)) < 0.08f;
                Console.WriteLine($"2) 墙顶落下：停在 y={y:F2}（应 {st + b.Radius:F2}），grounded={grounded} → {(ok ? "通过" : "失败")}");
                if (!ok) fail++;
            }

            // ---- 3) 高台下方的空隙 ----
            if (platHigh >= 0)
            {
                float slabBottom = m.H[platHigh] - MapData.SlabThickness;
                var p = CellCenter(m, platHigh);
                // 球顶刚好在板底下方 0.05 m
                var pos = new Vec3(p.X, slabBottom - 0.05f - b.Radius, p.Z);
                var after = w.DebugPushOut(pos, b.Radius);
                float moved = (float)Math.Sqrt((after.X - pos.X) * (after.X - pos.X) + (after.Z - pos.Z) * (after.Z - pos.Z));
                bool ok = moved < 0.01f;
                Console.WriteLine($"3) 高台下方（板底 {slabBottom:F2}）：水平推出位移 {moved:F3} m → {(ok ? "通过（可以钻过去）" : "失败（被当成柱体顶开）")}");
                if (!ok) fail++;
            }

            // ---- 4) 贴地走向矮柱 ----
            if (lowPillar >= 0)
            {
                float st = m.H[lowPillar] + m.PillarQ[lowPillar] * 0.1f;
                var c = CellCenter(m, lowPillar);
                var from = CellCenter(m, lowPillar - 1 < 0 ? lowPillar : lowPillar - 1);
                b.Pos = new Vec3(c.X - 2.2f, m.H[lowPillar] + b.Radius, c.Z);
                b.Vel = default;
                b.Grounded = true;
                for (int f = 0; f < 150; f++)
                {
                    b.Input = new InputState { MoveX = 1f, MoveZ = 0f };
                    w.Step();
                }
                b.Input = default;
                bool inside = Math.Abs(b.Pos.X - c.X) < 0.45f && Math.Abs(b.Pos.Z - c.Z) < 0.45f;
                float bottom = b.Pos.Y - b.Radius;
                bool sank = inside && bottom < st - 0.08f;
                Console.WriteLine($"4) 走向矮柱（柱顶 {st:F2}）：球心 ({b.Pos.X:F2},{b.Pos.Y:F2},{b.Pos.Z:F2})，压进柱子={sank} → {(sank ? "失败（钻进柱子）" : "通过")}");
                if (sank) fail++;
            }

            // ---- 5) 从侧面助跑 + 起跳，想落到柱顶上 ----
            if (pillarIdx >= 0)
            {
                float st = m.H[pillarIdx] + m.PillarQ[pillarIdx] * 0.1f;
                var c = CellCenter(m, pillarIdx);

                // 试四个方向找一个不悬空的助跑起点（地图边缘的柱子旁边可能直接是虚空）
                Vec3 start = default;
                float dirX = 1f, dirZ = 0f;
                bool hasStart = false;
                for (int k = 0; k < 4 && !hasStart; k++)
                {
                    float ddx = k == 0 ? 1f : k == 1 ? -1f : 0f;
                    float ddz = k == 2 ? 1f : k == 3 ? -1f : 0f;
                    float sx = c.X + ddx * 2.6f, sz = c.Z + ddz * 2.6f;
                    int sgx = m.CellXOf(sx), sgz = m.CellZOf(sz);
                    if (!m.In(sgx, sgz) || m.IsVoid(sgx, sgz)) continue;
                    start = new Vec3(sx, m.H[m.Idx(sgx, sgz)] + b.Radius + 0.02f, sz);
                    dirX = -ddx; dirZ = -ddz;   // 朝柱子方向推
                    hasStart = true;
                }

                if (hasStart)
                {
                    b.Pos = start;
                    b.Vel = default;
                    b.PrevButtons = 0;
                    b.Grounded = true;

                    float worstSink = 0f;
                    for (int f = 0; f < 240; f++)
                    {
                        b.Input = new InputState
                        {
                            MoveX = dirX,
                            MoveZ = dirZ,
                            Buttons = (byte)(f == 0 ? 1 : 0)
                        };
                        w.Step();

                        bool insideCell = Math.Abs(b.Pos.X - c.X) < 0.5f && Math.Abs(b.Pos.Z - c.Z) < 0.5f;
                        float bottom = b.Pos.Y - b.Radius;
                        if (insideCell)
                        {
                            float sink = st - bottom;
                            if (sink > worstSink) worstSink = sink;
                        }
                    }
                    b.Input = default;

                    bool ok = worstSink < 0.08f;    // 任何一帧都不许陷进柱身
                    Console.WriteLine($"5) 侧面助跑跳柱（柱顶 {st:F2}）：最深处陷进柱身 {worstSink:F3} m，" +
                                      $"最终 y={b.Pos.Y:F2} → {(ok ? "通过" : "失败（陷进柱子里）")}");
                    if (!ok) fail++;
                }
                else Console.WriteLine("5) 跳过：没找到不悬空的助跑起点");
            }

            Console.WriteLine(fail == 0 ? "== 全部通过 ==" : $"== {fail} 项失败 ==");
            return fail == 0 ? 0 : 1;
        }
        static string Desc(int idx) => idx < 0 ? "无" : "#" + idx;

        static Vec3 CellCenter(MapData m, int idx)
        {
            int gx = idx % m.Cells, gy = idx / m.Cells;
            return new Vec3(MapData.CellCenterX(gx, m.Cells), 0f, MapData.CellCenterZ(gy, m.Cells));
        }

        static void DropOnto(World w, Ball b, int cellIdx, float startY, int frames, out float endY, out bool grounded)
        {
            var c = CellCenter(w.Map, cellIdx);
            b.Alive = true; b.Health = b.MaxHealth;
            b.Slamming = false; b.Dashing = false; b.Hovering = false;
            b.RecoverTimer = 0f; b.StaggerTimer = 0f; b.DashTimer = 0f; b.DashCd = 0f;
            b.Pos = new Vec3(c.X, startY, c.Z);
            b.Vel = default;
            b.Input = default;
            b.PrevButtons = 0;
            b.Grounded = false;
            for (int f = 0; f < frames; f++) w.Step();
            endY = b.Pos.Y;
            grounded = b.Grounded;
        }
    }
}
