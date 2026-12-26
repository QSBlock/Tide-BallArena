using BallArena.Sim;

namespace BallArena.PhysTest;

static class TerrainCases
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string label) {
            if (!ok) throw new Exception(label);
            checks++;
        }
        World w = null;
        Ball a = null, b = null, c = null;
        void Reset() {
            w = new World();
            w.Cfg.CollapseEnabled = false;
            w.Cfg.OrbMax = 0;
            w.Cfg.KillTransferRatio = .4f;
            w.Cfg.KillCreditWindow = 1.5f;
            w.Build(31,12,3,0);
            a = w.Balls[0]; b = w.Balls[1]; c = w.Balls[2];
            var s = w.Shrines.First(q=>q.Kind=='S');
            b.Pos = new Vec3(s.X,.5f,s.Z);
            a.Pos = b.Pos + new Vec3(-2,0,0);
            c.Pos = b.Pos + new Vec3(2,0,0);
            a.Grounded=b.Grounded=c.Grounded=true;
            a.XpGainMul=2;
            b.Xp=200;
        }
        void Wave(Ball source, float force=3f) {
            var wave = new Shockwave { Center=source.Pos, OwnerId=source.Id, Speed=300,
                MaxRadius=4, Damage=1, EdgeMul=1, Falloff=1, Knockback=force, Tolerance=2 };
            wave.Targets.Add((b.Id,2));
            w.Waves.Add(wave);
            w.Step();
        }
        void Fall() {
            b.Pos=new Vec3(b.Pos.X,-3,b.Pos.Z);
            b.Vel=new Vec3(0,-5,0);
            for(int i=0;i<180 && b.Alive;i++)w.Step();
            Check(!b.Alive,"did not fall");
        }
        void Death(int killer,string cause,int xp) {
            string expected=$"EVT DIE 1 {killer} {cause} {xp}";
            string actual=w.Events.Single(e=>e.StartsWith("EVT DIE 1 "));
            Check(actual==expected,actual+" expected "+expected);
        }
        Reset(); w.Damage(b,999,0); w.Kill(b,0,false); Death(0,"DIRECT",80);
        Check(a.Kills==1 && a.Xp==80 && a.Level>1,"direct XP once");
        Reset(); w.Damage(b,1,0); Fall(); Death(-1,"FALL",0);
        Reset(); Wave(a,0); Fall(); Death(-1,"FALL",0);
        Reset(); w.Cfg.KillCreditWindow=.06f; Wave(a); Fall(); Death(0,"TERRAIN",80);
        Check(a.Kills==1 && a.Xp==80 && a.Level>1,"terrain XP and level");
        Reset(); w.Cfg.TerrainKillTransferRatio=.25f; Wave(a); Wave(c); Fall(); Death(2,"TERRAIN",50);
        Check(a.Kills==0 && c.Kills==1 && c.Xp==50,"last push");
        Reset(); w.Cfg.TerrainKillTransferRatio=0; Wave(a); Fall(); Death(0,"TERRAIN",0);
        Check(a.Kills==1 && a.Xp==0,"zero ratio");
        Reset(); w.Cfg.KillCreditWindow=0; Wave(a); Fall(); Death(-1,"FALL",0);
        Reset(); w.Cfg.XpEnabled=false; Wave(a); Fall(); Death(0,"TERRAIN",0);
        Reset(); Wave(a); w.LeaveMatch(0); Fall(); Death(-1,"FALL",0);
        Reset(); Wave(a); w.LeaveMatch(1); Check(a.Kills==0 && a.Xp==0 && !w.Events.Any(x=>x.StartsWith("EVT DIE")),"leave");
        Reset(); Wave(a); w.Time+=2; Fall(); Death(-1,"FALL",0);
        Reset(); Wave(a); b.Input.Buttons=1; w.Step(); Fall(); Death(-1,"FALL",0);
        Reset(); Wave(a); b.Input.Buttons=2; w.Step(); Fall(); Death(-1,"FALL",0);
        Reset(); Wave(a); b.Vel=default; for(int i=0;i<40;i++)w.Step(); Fall(); Death(-1,"FALL",0);
        Reset(); a.Pos=b.Pos+new Vec3(-.9f,0,0); a.Vel=new Vec3(5,0,0);
        w.Step(); Fall(); Death(0,"TERRAIN",80);
        // 不直接改坠落位置。移除旁边区块，实跑冲击波、越过悬崖、重力和死亡线。
        Reset();
        var center=w.Shrines.First(q=>q.Kind=='S');
        w.Map.ChunkDead[center.Chunk+1]=true;
        c.Pos = b.Pos + new Vec3(-3,0,2);
        b.Pos.X+=3;
        a.Pos.X+=3;
        w.Cfg.KillCreditWindow=.35f;
        Wave(a,11);
        for(int i=0;i<180 && b.Alive;i++)w.Step();
        Check(!b.Alive && w.Time>.35,"real edge fall");
        Death(0,"TERRAIN",80);
        Reset(); Wave(a); b.Pos.Y=-3; w.Step();
        a.Pos.Y=b.Pos.Y=w.Cfg.KillY-1; w.Step(); Death(-1,"FALL",0);
        Reset(); Wave(a); w.Damage(b,999,2); Death(2,"DIRECT",80);
        Reset(); w.Cfg.TerrainKillTransferRatio=2; Wave(a); Fall(); Death(0,"TERRAIN",200);
        Reset(); Wave(a); b.Pos.Y=2; w.Step(); b.Pos.Y=.5f; b.Vel=default;
        for(int i=0;i<20;i++)w.Step();
        Fall(); Death(-1,"FALL",0);
        Console.WriteLine($"TERRAIN PASS {checks} checks");
        return 0;
    }
}
