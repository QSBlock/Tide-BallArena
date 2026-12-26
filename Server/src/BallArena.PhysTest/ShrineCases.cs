using BallArena.Sim;

namespace BallArena.PhysTest;

static class ShrineCases
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string msg)
        {
            if (!ok) throw new Exception(msg);
            checks++;
        }
        // 同时占领两种据点。本级经验需求 80，当前已攒 20，最大生命 120。
        void Test(ShrineRewards rules, float sunXp, float sunHp, float moonXp, float moonHp,
                  bool xpEnabled = true, float hp = 25)
        {
            var w = new World();
            w.Cfg.CollapseEnabled = false;
            w.Cfg.XpEnabled = xpEnabled;
            w.Cfg.OrbMax = 0;
            w.Cfg.MaxHealth = 120;
            w.Cfg.LevelXpTable = new[]{0,40,120,260};
            w.Cfg.Shrines = rules;
            w.Build(31,12,2,0);
            var sites = new[]{w.Shrines.Single(s=>s.Kind=='S'),w.Shrines.First(s=>s.Kind=='L')};
            for(int i=0;i<2;i++)
            {
                var b = w.Balls[i];
                b.Pos = new Vec3(sites[i].X,.5f,sites[i].Z);
                b.Health = hp;
                b.Xp = 60;
                b.Level = 2;
                b.XpGainMul = 2;
                b.DashCd = b.SkillCd = 8;
            }
            for(int j=0;j<130;j++)w.Step();
            for(int i=0;i<2;i++)
            {
                var b=w.Balls[i];
                float gain = i==0 ? sunXp : moonXp;
                float heal = i==0 ? sunHp : moonHp;
                Check(Math.Abs(b.Xp-60-gain)<.001f, $"XP {i} received {b.Xp-60}, expected {gain}");
                Check(b.Level==w.LevelForXp(60+gain), "level");
                Check(Math.Abs(b.Health-hp-heal)<.001f,$"HP {i} {b.Health}");
                Check(i==0 ? b.SkillCd==0 && b.DashCd==0 : b.SkillCd>0 && b.DashCd>0,"cooldown");
                string msg=$"EVT SHRINE {sites[i].Chunk} {i} {(i==0 ? 32 : 24)} {Proto.Num(gain)} {Proto.Num(heal)}";
                Check(w.Events.Count(x=>x==msg)==1,msg+" missing or duplicated");
            }
            Check(w.Events.Count(x=>x.StartsWith("EVT SHRINE "))==2,"exactly two claims");
        }
        Test(new ShrineRewards(),72,14.4f,36,36);
        for(int mask=0;mask<16;mask++)
        {
            int Mode(int bit)=>(mask>>bit)&1;
            var rules = new ShrineRewards {
                sunXp=25,sunXpMode=Mode(0),sunHeal=25,sunHealMode=Mode(1),
                moonXp=25,moonXpMode=Mode(2),moonHeal=25,moonHealMode=Mode(3)
            };
            Test(rules,Mode(0)==1?20:25,Mode(1)==1?30:25,Mode(2)==1?20:25,Mode(3)==1?30:25);
        }
        Test(new ShrineRewards{sunXp=0,sunHeal=0,moonXp=10.5f,moonXpMode=2,moonHealMode=-1},0,0,10.5f,30);
        Test(new ShrineRewards(),0,5,0,5,false,115);
        Test(new ShrineRewards{sunXp=125,moonXpMode=0,moonXp=200},100,14.4f,200,36);
        Console.WriteLine($"SHRINES PASS {checks} checks, all 16 mode combinations");
        return 0;
    }
}
