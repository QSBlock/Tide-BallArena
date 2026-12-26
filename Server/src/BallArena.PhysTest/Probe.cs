using System;
using BallArena.Sim;

namespace BallArena.PhysTest
{
    /// <summary>
    /// 碰撞诊断：「高台下方进不去 / 小台阶上不去」查到帧级。
    ///   A) 高台（与邻格高差 ≥ 2 m）：球走进高台格的**正下方**，水平推出必须为 0
    ///      （进去之后有没有地板是地图设计问题，这里只验「有没有被挡住」）
    ///   B) 小台阶（0.35~0.65 m）：球应该自己爬上去（球底抬到高地面），而不是被挡在原地
    /// 用法：dotnet run -c Release -- --probe [seed]
    /// </summary>
    internal static class Probe
    {
        public static int Run(string[] args)
        {
            int seed = 7;
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "--probe" && int.TryParse(args[i + 1], out var s)) seed = s;

            var w = new World();
            w.Cfg.CollapseEnabled = false;
            w.Cfg.XpEnabled = false;
            w.Cfg.AiEnabled = false;
            w.Build(seed, 16, 1, 0);

            var m = w.Map;
            var b = w.Balls[0];
            int N = m.Cells;
            Console.WriteLine($"seed={seed}");

            int fail = 0;

            // ---------------- A) 高台下方 ----------------
            if (FindPair(m, 2.0f, out int hiX, out int hiY, out int loX, out int loY))
            {
                Dump(m, "高台", hiX, hiY);
                Dump(m, "低地", loX, loY);

                RunToward(w, b, loX, loY, hiX, hiY, 120, out float maxPush, out bool entered, out float endY);

                Console.WriteLine($"A) 高台下方：过程中最大推出 {maxPush:F3} m，进入台格下方={entered}，结束 y={endY:F2}");
                bool ok = maxPush < 0.02f && entered;
                Console.WriteLine(ok ? "   → 没被挡（进得去）" : "   → 被挡住了");
                if (!ok) fail++;

                // 说明：高台板只有 0.6 m 厚，板下面没有地板 —— 进去以后会掉下去，这是地图设计
                Console.WriteLine($"   注：台板实心区间 " +
                                  $"[{(m.H[m.Idx(hiX, hiY)] - MapData.SlabThickness):F2},{m.H[m.Idx(hiX, hiY)]:F2}]，" +
                                  $"下方没有地板 → 站不住是几何事实，不是碰撞 bug");
            }
            else Console.WriteLine("A) 这张图上没有高差 ≥ 2 m 的相邻格");

            // ---------------- B) 小台阶 ----------------
            if (FindStep(m, 0.35f, 0.65f, out int sLoX, out int sLoY, out int sHiX, out int sHiY))
            {
                Dump(m, "台阶低侧", sLoX, sLoY);
                Dump(m, "台阶高侧", sHiX, sHiY);

                float hiH = m.H[m.Idx(sHiX, sHiY)];
                RunToward(w, b, sLoX, sLoY, sHiX, sHiY, 150, out float maxPush2, out bool entered2, out float endY2);

                bool climbed = Climbed;
                Console.WriteLine($"B) 小台阶（高差 {hiH - m.H[m.Idx(sLoX, sLoY)]:F2} m）：推出 {maxPush2:F3} m，" +
                                  $"结束球底 {endY2 - b.Radius:F2}（高侧地面 {hiH:F2}）→ {(climbed ? "爬上去了" : "没上去")}");
                if (!climbed)
                {
                    // 失败时把逐帧轨迹打出来（每 5 帧）
                    Console.WriteLine("   逐帧：帧 位置(x,y,z) 球底 接地 所在格H");
                    b.Pos = new Vec3(MapData.CellCenterX(sLoX, N), m.H[m.Idx(sLoX, sLoY)] + b.Radius + 0.02f,
                                     MapData.CellCenterZ(sLoY, N));
                    b.Vel = default; b.PrevButtons = 0; b.Grounded = true;
                    float ddx = MapData.CellCenterX(sHiX, N) - b.Pos.X;
                    float ddz = MapData.CellCenterZ(sHiY, N) - b.Pos.Z;
                    float ll = (float)Math.Sqrt(ddx * ddx + ddz * ddz); ddx /= ll; ddz /= ll;
                    World.DebugContact = line => Console.WriteLine(line);
                    for (int f = 0; f < 24; f++)
                    {
                        b.Input = new InputState { MoveX = ddx, MoveZ = ddz };
                        w.Step();
                        if (f % 5 != 0) continue;
                        int gx = m.CellXOf(b.Pos.X), gy = m.CellZOf(b.Pos.Z);
                        Console.WriteLine($"   {f,3} ({b.Pos.X,7:F2},{b.Pos.Y,6:F2},{b.Pos.Z,7:F2}) " +
                                          $"{(b.Pos.Y - b.Radius),6:F2} {(b.Grounded ? "是" : "否")} " +
                                          $"({gx},{gy}) H={m.H[m.Idx(gx, gy)]:F2} " +
                                          $"vel=({b.Vel.X:F2},{b.Vel.Y:F2},{b.Vel.Z:F2}) in=({b.Input.MoveX:F2},{b.Input.MoveZ:F2}) " +
                                          $"stag={b.StaggerTimer:F2} rec={b.RecoverTimer:F2} slam={(b.Slamming ? 1 : 0)} drag={b.Drag:F2}");
                    }
                    World.DebugContact = null;
                    b.Input = default;
                    fail++;
                }
            }
            else Console.WriteLine("B) 这张图上没有 0.35~0.65 m 的小台阶");

            Console.WriteLine(fail == 0 ? "== 通过 ==" : $"== {fail} 项失败 ==");
            return fail == 0 ? 0 : 1;
        }

        /// <summary>在 lo 格中心放球，朝 hi 格中心推 frames 帧；返回最大推出位移、是否进到 hi 格、结束高度</summary>
        static void RunToward(World w, Ball b, int loX, int loY, int hiX, int hiY, int frames,
                              out float maxPush, out bool entered, out float endY)
        {
            var m = w.Map;
            int N = m.Cells;
            float loCx = MapData.CellCenterX(loX, N), loCz = MapData.CellCenterZ(loY, N);
            float hiCx = MapData.CellCenterX(hiX, N), hiCz = MapData.CellCenterZ(hiY, N);
            float hiH = m.H[m.Idx(hiX, hiY)];

            // 上一个场景可能已经把这颗球摔死了（Step 会跳过死球）——先复活
            b.Alive = true;
            b.Health = b.MaxHealth;
            b.Slamming = false; b.Dashing = false; b.Hovering = false;
            b.RecoverTimer = 0f; b.StaggerTimer = 0f; b.DashTimer = 0f; b.DashCd = 0f;
            b.Pos = new Vec3(loCx, m.H[m.Idx(loX, loY)] + b.Radius + 0.02f, loCz);
            b.Vel = default;
            b.PrevButtons = 0;
            b.Grounded = true;

            float dx = hiCx - loCx, dz = hiCz - loCz;
            float len = (float)Math.Sqrt(dx * dx + dz * dz);
            dx /= len; dz /= len;

            maxPush = 0f;
            entered = false;
            bool climbed = false;
            for (int f = 0; f < frames; f++)
            {
                if (f == 0) World.DebugContact = line => Console.WriteLine(line);
                if (f == 2) World.DebugContact = null;
                b.Input = new InputState { MoveX = dx, MoveZ = dz };
                w.Step();

                var probe = w.DebugPushOut(new Vec3(b.Pos.X, b.Pos.Y, b.Pos.Z), b.Radius, b.Grounded);
                float md = (float)Math.Sqrt((probe.X - b.Pos.X) * (probe.X - b.Pos.X) +
                                            (probe.Z - b.Pos.Z) * (probe.Z - b.Pos.Z));
                if (md > maxPush) maxPush = md;

                int gx = m.CellXOf(b.Pos.X), gy = m.CellZOf(b.Pos.Z);
                if (gx == hiX && gy == hiY)
                {
                    entered = true;
                    if (b.Pos.Y - b.Radius >= hiH - 0.08f) { climbed = true; break; }
                }
                if (!b.Alive) break;
            }
            b.Input = default;
            endY = b.Pos.Y;
            Climbed = climbed;
        }

        /// <summary>上一次 RunToward 里，球有没有真的爬到高侧地面高度</summary>
        public static bool Climbed;

        static bool FindPair(MapData m, float minDrop, out int hiX, out int hiY, out int loX, out int loY)
        {
            int N = m.Cells;
            for (hiY = 1; hiY < N - 1; hiY++)
                for (hiX = 1; hiX < N - 1; hiX++)
                {
                    if (m.IsVoid(hiX, hiY)) continue;
                    int i = m.Idx(hiX, hiY);
                    if ((m.Flags[i] & 6) != 0) continue;
                    if (m.H[i] < minDrop) continue;

                    int[][] dirs = { new[] { 1, 0 }, new[] { -1, 0 }, new[] { 0, 1 }, new[] { 0, -1 } };
                    foreach (var d in dirs)
                    {
                        int nx = hiX + d[0], ny = hiY + d[1];
                        if (!m.In(nx, ny) || m.IsVoid(nx, ny)) continue;
                        int ni = m.Idx(nx, ny);
                        if ((m.Flags[ni] & 6) != 0) continue;
                        if (m.H[i] - m.H[ni] < minDrop) continue;
                        loX = nx; loY = ny;
                        return true;
                    }
                }
            hiX = hiY = loX = loY = -1;
            return false;
        }

        static bool FindStep(MapData m, float minStep, float maxStep,
                             out int loX, out int loY, out int hiX, out int hiY)
        {
            int N = m.Cells;
            for (int y = 1; y < N - 1; y++)
                for (int x = 1; x < N - 1; x++)
                {
                    if (m.IsVoid(x, y)) continue;
                    int i = m.Idx(x, y);
                    if ((m.Flags[i] & 6) != 0) continue;

                    int[][] dirs = { new[] { 1, 0 }, new[] { -1, 0 }, new[] { 0, 1 }, new[] { 0, -1 } };
                    foreach (var d in dirs)
                    {
                        int nx = x + d[0], ny = y + d[1];
                        if (!m.In(nx, ny) || m.IsVoid(nx, ny)) continue;
                        int ni = m.Idx(nx, ny);
                        if ((m.Flags[ni] & 6) != 0) continue;

                        float diff = m.H[ni] - m.H[i];
                        if (diff < minStep || diff > maxStep) continue;

                        loX = x; loY = y; hiX = nx; hiY = ny;
                        return true;
                    }
                }
            loX = loY = hiX = hiY = -1;
            return false;
        }

        static void Dump(MapData m, string tag, int gx, int gy)
        {
            if (gx < 0) return;
            int i = m.Idx(gx, gy);
            m.SolidSpan(gx, gy, out float bb, out float tt);
            Console.WriteLine($"{tag} ({gx},{gy}) H={m.H[i]:F2} flags=0b{Convert.ToString(m.Flags[i], 2).PadLeft(8, '0')} " +
                              $"墙={((m.Flags[i] & 2) != 0)} 柱={((m.Flags[i] & 4) != 0)}({m.PillarQ[i] * 0.1f:F1}) " +
                              $"斜坡={((m.Flags[i] & 8) != 0)} 实心=[{bb:F2},{tt:F2}]");
        }
    }
}
