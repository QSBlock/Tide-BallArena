using System.Collections.Generic;
using UnityEngine;

// ============================================================================
//  肉鸽强化数据库
//  想调数值 / 加强化 / 改强化树 / 改升级曲线，**只改这个文件**。
//
//  分三块：
//    ① 每级所需经验（最上面，一个 int 列表）
//    ② 强化定义表 All[]（名称 / 描述 / 数值 / 权重 / 树 / 前置 / 叠加上限）
//    ③ 查询与抽卡工具（池子过滤、加权随机、等级反查）
//
//  加一条新强化：往 All[] 里 copy 一段，改 id/name/desc/weight/effects 即可。
//  想让某个强化属于树：填 tree（树名随便起，中文也行），再给 requires 填前置 id。
//  想让某个强化暂时不出现：weight = 0。
// ============================================================================

/// <summary>
/// 一条强化能动的数值。乘算类最终值 = 基础值 × (1 + 所有层叠的 value 之和)，
/// 加算类（SlamHeightTolerance）直接加到基础值上。
/// 新增 Stat 时记得去 UpgradeState.Recompute 里加对应的一行应用逻辑。
/// </summary>
public enum Stat
{
    BallScale,           // 球直径（碰撞体一起变）
    SlamRadius,          // 冲击波最大半径 = 攻击直径
    Damage,              // 造成伤害（下砸冲击波 + 碰撞，一起乘）
    ContactDamage,       // 仅碰撞伤害
    Knockback,           // 击退强度
    MoveDrag,            // 移动阻尼（越大越快停、越"重"）
    MaxSpeed,
    MoveForce,
    JumpForce,
    HoverDuration,
    MaxHealth,
    DashSpeed,
    DashCooldown,        // 负值 = 冷却缩短
    SlamMaxDamage,
    SlamExpandSpeed,
    SlamHeightTolerance, // 加算（米），让高台上的球也能被砸到
    PickupRadius,        // 吸取经验点的半径
    XpGain,              // 经验获取倍率
    DamageTaken,         // 受到伤害（负值 = 减伤）
    Lifesteal,           // 造成伤害转化为治疗的比例
    ExtraJumps,          // 空中额外跳跃次数
    HealOnPickupChance,  // 吸取经验点时回血概率
    HealOnPickupAmount,  // 触发时回复的生命值
    DashGuard, SlamRefund, OrbCharge, LastStand,
    SkillUnlock,         // 解锁 R 键主动技能
}

/// <summary>升级卡颜色：通用蓝 / 树节点紫 / 树最终节点金。</summary>
public enum CardColor
{
    Blue = 0,
    Purple = 1,
    Gold = 2
}

/// <summary>一条具体效果：改哪个数值、改多少</summary>
[System.Serializable]
public struct Effect
{
    public Stat stat;
    public float value;

    public Effect(Stat stat, float value)
    {
        this.stat = stat;
        this.value = value;
    }
}

/// <summary>一张强化卡的定义</summary>
[System.Serializable]
public class UpgradeDef
{
    [Tooltip("唯一 id，别重名；树的 requires 引用它")]
    public string id;

    [Tooltip("卡片标题")]
    public string name;

    [Tooltip("卡片正文，写清楚改什么（用 % 或米）")]
    public string desc;

    [Tooltip("所属强化树；留空 = 通用强化")]
    public string tree;

    [Tooltip("前置强化 id；留空 = 无条件")]
    public string requires;

    [Tooltip("刷取权重，越大越常出现；0 = 永不自动出现")]
    public int weight = 10;

    [Tooltip("最多叠几层")]
    public int maxStacks = 1;

    public Effect[] effects;
}

public static class UpgradeDatabase
{
    // ══════════════════════════════════════════════════════════════════
    //  ① 每级所需经验（累计值）
    //     索引 = 等级 - 1。XpToReachLevel[0] = 0 表示 Lv1 从 0 经验开始；
    //     XpToReachLevel[1] = 25 表示累计 25 经验升到 Lv2。
    //     表尾之后按 XpOverflowStep、每级再多 XpOverflowGrowth 递增。
    // ══════════════════════════════════════════════════════════════════

    public static int[] XpToReachLevel =
    {
        0,      // Lv1（起手）
        25,     // Lv2
        60,     // Lv3
        110,    // Lv4
        180,    // Lv5
        270,    // Lv6
        380,    // Lv7
        520,    // Lv8
        700,    // Lv9
        920,    // Lv10
        1200,   // Lv11
        1550,   // Lv12
        2000,   // Lv13
        2600,   // Lv14
        3400,   // Lv15
        4400,   // Lv16
    };

    /// <summary>超出表尾后，每级额外需要的基础经验</summary>
    public static int XpOverflowStep = 1200;
    /// <summary>超出表尾后，每高一级再多要这么多（线性加码）</summary>
    public static int XpOverflowGrowth = 200;

    /// <summary>抽卡颜色相对权重（与服务器 upgrades.cardColorWeights 对齐）</summary>
    public static float CardBlueWeight = 0.70f;
    public static float CardPurpleWeight = 0.25f;
    public static float CardGoldWeight = 0.05f;

    // ══════════════════════════════════════════════════════════════════
    //  ② 强化定义表
    //     weight: 通用 10~14 属于常客，树节点 8~10；0 = 不刷
    // ══════════════════════════════════════════════════════════════════

    static Effect E(Stat s, float v) => new Effect(s, v);

    public static UpgradeDef[] All =
    {
        // ---------------- 通用 ----------------
        new UpgradeDef
        {
            id = "big_big_big", name = "大大大",
            desc = "球体直径 +20%，冲击波直径 +20%",
            weight = 13, maxStacks = 3,
            effects = new[] { E(Stat.BallScale, 0.20f), E(Stat.SlamRadius, 0.20f) },
        },
        new UpgradeDef
        {
            id = "heavy_heavy_heavy", name = "重重重",
            desc = "移动阻尼 +30%（更快停住），造成的伤害 +20%",
            weight = 13, maxStacks = 3,
            effects = new[] { E(Stat.MoveDrag, 0.30f), E(Stat.Damage, 0.20f) },
        },
        new UpgradeDef
        {
            id = "fast_fast_fast", name = "快快快",
            desc = "最大速度 +12%，移动加速度 +15%",
            weight = 12, maxStacks = 3,
            effects = new[] { E(Stat.MaxSpeed, 0.12f), E(Stat.MoveForce, 0.15f) },
        },
        new UpgradeDef
        {
            id = "high_high_high", name = "高高高",
            desc = "跳跃力 +10%，滞空时长 +20%",
            weight = 11, maxStacks = 3,
            effects = new[] { E(Stat.JumpForce, 0.10f), E(Stat.HoverDuration, 0.20f) },
        },
        new UpgradeDef
        {
            id = "hard_hard_hard", name = "硬硬硬",
            desc = "最大生命 +25%（同时补满新增部分）",
            weight = 12, maxStacks = 3,
            effects = new[] { E(Stat.MaxHealth, 0.25f) },
        },
        new UpgradeDef
        {
            id = "far_far_far", name = "远远远",
            desc = "冲击波直径 +25%，垂直容差 +0.3 m（能打到更高的高台）",
            weight = 10, maxStacks = 2,
            effects = new[] { E(Stat.SlamRadius, 0.25f), E(Stat.SlamHeightTolerance, 0.30f) },
        },
        new UpgradeDef
        {
            id = "smash_smash", name = "碎碎碎",
            desc = "碰撞伤害 +25%，击退距离 +35%",
            weight = 10, maxStacks = 3,
            effects = new[] { E(Stat.ContactDamage, 0.25f), E(Stat.Knockback, 0.35f) },
        },
        new UpgradeDef
        {
            id = "suck_suck", name = "吸吸吸",
            desc = "经验点吸取半径 +40%，经验获取 +15%",
            weight = 11, maxStacks = 3,
            effects = new[] { E(Stat.PickupRadius, 0.40f), E(Stat.XpGain, 0.15f) },
        },
        new UpgradeDef
        {
            id = "dash_dash", name = "冲冲冲",
            desc = "冲刺速度 +25%，冲刺冷却 -20%",
            weight = 10, maxStacks = 2,
            effects = new[] { E(Stat.DashSpeed, 0.25f), E(Stat.DashCooldown, -0.20f) },
        },
        new UpgradeDef
        {
            id = "boom_boom", name = "猛猛猛",
            desc = "下砸满伤害 +25%",
            weight = 11, maxStacks = 3,
            effects = new[] { E(Stat.SlamMaxDamage, 0.25f) },
        },
        new UpgradeDef
        {
            id = "tough_tough", name = "抗抗抗",
            desc = "受到的伤害 -12%",
            weight = 10, maxStacks = 3,
            effects = new[] { E(Stat.DamageTaken, -0.12f) },
        },
        new UpgradeDef
        {
            id = "blast_blast", name = "炸炸炸",
            desc = "冲击波扩散速度 +20%（更难被躲）",
            weight = 9, maxStacks = 2,
            effects = new[] { E(Stat.SlamExpandSpeed, 0.20f) },
        },

        // ---------------- 巨物树（根是通用卡「大大大」） ----------------
        new UpgradeDef
        {
            id = "giant_behemoth", name = "巨无霸",
            desc = "球体直径 +25%，最大生命 +20%",
            tree = "giant", requires = "big_big_big",
            weight = 10, maxStacks = 2,
            effects = new[] { E(Stat.BallScale, 0.25f), E(Stat.MaxHealth, 0.20f) },
        },
        new UpgradeDef
        {
            id = "giant_cataclysm", name = "天罚",
            desc = "冲击波直径 +50%，伤害 +25%",
            tree = "giant", requires = "giant_behemoth",
            weight = 10, maxStacks = 1,
            effects = new[] { E(Stat.SlamRadius, 0.50f), E(Stat.Damage, 0.25f) },
        },

        // ---------------- 重击树（根是通用卡「重重重」） ----------------
        new UpgradeDef
        {
            id = "heavy_giant_drop", name = "千斤坠",
            desc = "下砸满伤害 +40%，移动阻尼 +20%",
            tree = "heavy", requires = "heavy_heavy_heavy",
            weight = 10, maxStacks = 2,
            effects = new[] { E(Stat.SlamMaxDamage, 0.40f), E(Stat.MoveDrag, 0.20f) },
        },
        new UpgradeDef
        {
            id = "heavy_earthsplit", name = "地裂",
            desc = "冲击波扩散 +30%，垂直容差 +0.5 m",
            tree = "heavy", requires = "heavy_giant_drop",
            weight = 10, maxStacks = 1,
            effects = new[] { E(Stat.SlamExpandSpeed, 0.30f), E(Stat.SlamHeightTolerance, 0.50f) },
        },
    };

    // ══════════════════════════════════════════════════════════════════
    //  ③ 查询工具
    // ══════════════════════════════════════════════════════════════════

    /// <summary>
    /// 用服务器下发的配置覆盖本地的经验表与强化表（客户端开局前调用）。
    /// 服务器没配或配置为空时保持本地默认，玩法不会因为连不上而失效。
    /// </summary>
    public static void ApplyOverrides(CardCfg[] cards, int[] xpTable, int overflowStep, int overflowGrowth,
                                      CardColorWeightsCfg colorWeights = null)
    {
        if (xpTable != null && xpTable.Length > 1)
        {
            XpToReachLevel = (int[])xpTable.Clone();
            XpOverflowStep = Mathf.Max(1, overflowStep);
            XpOverflowGrowth = Mathf.Max(0, overflowGrowth);
        }

        if (colorWeights != null)
        {
            CardBlueWeight = Mathf.Max(0f, colorWeights.blue);
            CardPurpleWeight = Mathf.Max(0f, colorWeights.purple);
            CardGoldWeight = Mathf.Max(0f, colorWeights.gold);
            if (CardBlueWeight + CardPurpleWeight + CardGoldWeight <= 0f)
            {
                CardBlueWeight = 0.70f;
                CardPurpleWeight = 0.25f;
                CardGoldWeight = 0.05f;
            }
        }

        if (cards == null || cards.Length == 0) return;

        var list = new List<UpgradeDef>(cards.Length);
        for (int i = 0; i < cards.Length; i++)
        {
            var c = cards[i];
            if (c == null || string.IsNullOrEmpty(c.id)) continue;

            var def = new UpgradeDef
            {
                id = c.id,
                name = c.name,
                desc = c.desc,
                tree = c.tree ?? "",
                requires = c.requires ?? "",
                weight = c.weight,
                maxStacks = Mathf.Max(1, c.maxStacks)
            };

            var eff = new List<Effect>();
            if (c.effects != null)
            {
                for (int k = 0; k < c.effects.Length; k++)
                {
                    var e = c.effects[k];
                    if (e == null || string.IsNullOrEmpty(e.stat)) continue;
                    if (System.Enum.TryParse<Stat>(e.stat, true, out var stat))
                        eff.Add(new Effect(stat, e.value));
                    else
                        Debug.LogWarning("[UpgradeDatabase] 未知 stat：" + e.stat);
                }
            }
            def.effects = eff.ToArray();
            list.Add(def);
        }

        if (list.Count > 0) All = list.ToArray();
        Debug.Log($"[UpgradeDatabase] 已按服务器配置覆盖：{All.Length} 条强化，经验表 {XpToReachLevel.Length} 档");
    }

    public static UpgradeDef ById(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        for (int i = 0; i < All.Length; i++)
            if (All[i] != null && All[i].id == id) return All[i];
        return null;
    }

    public static string TreeName(string tree)
    {
        switch (tree)
        {
            case "giant": return "巨物";
            case "heavy": return "重击";
            case "": return "";
            default: return tree;
        }
    }

    /// <summary>这个 id 是否是某棵增益树的最终节点（没有其他卡以它为前置）</summary>
    public static bool IsTreeFinal(string id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        for (int i = 0; i < All.Length; i++)
        {
            var d = All[i];
            if (d != null && d.requires == id) return false;
        }
        return true;
    }

    /// <summary>卡牌颜色：通用蓝 / 树节点紫 / 树最终节点金。</summary>
    public static CardColor ColorOf(UpgradeDef def)
    {
        if (def == null || string.IsNullOrEmpty(def.tree)) return CardColor.Blue;
        return IsTreeFinal(def.id) ? CardColor.Gold : CardColor.Purple;
    }

    /// <summary>升到 level 级需要的累计经验（level 1 = 0）</summary>
    public static int XpToReach(int level)
    {
        if (level <= 1) return 0;

        int idx = level - 1;
        if (idx < XpToReachLevel.Length) return XpToReachLevel[idx];

        // 表尾之后：每级加 step，并且每高一级再多 growth
        int total = XpToReachLevel[XpToReachLevel.Length - 1];
        int beyond = level - XpToReachLevel.Length;
        for (int i = 0; i < beyond; i++)
            total += XpOverflowStep + i * XpOverflowGrowth;
        return total;
    }

    /// <summary>当前累计经验对应的等级</summary>
    public static int LevelForXp(float xp)
    {
        int level = 1;
        while (level < 999 && xp >= XpToReach(level + 1)) level++;
        return level;
    }

    /// <summary>当前等级内的进度 0~1，以及这一级需要多少经验</summary>
    public static void LevelProgress(float xp, out float t01, out int cur, out int need)
    {
        cur = LevelForXp(xp);
        int from = XpToReach(cur);
        int to = XpToReach(cur + 1);
        need = Mathf.Max(1, to - from);
        t01 = Mathf.Clamp01((xp - from) / need);
    }

    /// <summary>按当前已有层数过滤出可刷的池子（前置满足、没叠满、权重 > 0）</summary>
    public static List<UpgradeDef> BuildPool(IReadOnlyDictionary<string, int> stacks)
    {
        var pool = new List<UpgradeDef>();
        for (int i = 0; i < All.Length; i++)
        {
            var d = All[i];
            if (d == null || d.weight <= 0) continue;

            int have = 0;
            stacks?.TryGetValue(d.id, out have);
            if (have >= d.maxStacks) continue;

            if (!string.IsNullOrEmpty(d.requires))
            {
                int req = 0;
                stacks?.TryGetValue(d.requires, out req);
                if (req <= 0) continue;
            }

            pool.Add(d);
        }
        return pool;
    }

    /// <summary>加权抽 count 张不重复的卡</summary>
    public static List<UpgradeDef> DrawCards(IReadOnlyDictionary<string, int> stacks, int count, System.Random rng)
    {
        var pool = BuildPool(stacks);
        var result = new List<UpgradeDef>(count);
        if (rng == null) rng = new System.Random();

        while (result.Count < count && pool.Count > 0)
        {
            bool hasBlue = false, hasPurple = false, hasGold = false;
            for (int i = 0; i < pool.Count; i++)
            {
                switch (ColorOf(pool[i]))
                {
                    case CardColor.Purple: hasPurple = true; break;
                    case CardColor.Gold: hasGold = true; break;
                    default: hasBlue = true; break;
                }
            }

            double totalColor = 0;
            if (hasBlue) totalColor += Mathf.Max(0f, CardBlueWeight);
            if (hasPurple) totalColor += Mathf.Max(0f, CardPurpleWeight);
            if (hasGold) totalColor += Mathf.Max(0f, CardGoldWeight);

            int pick = 0;
            if (totalColor > 0)
            {
                double colorRoll = rng.NextDouble() * totalColor;
                CardColor wanted = hasBlue ? CardColor.Blue : (hasPurple ? CardColor.Purple : CardColor.Gold);
                bool colorPicked = false;
                if (hasBlue)
                {
                    double w = Mathf.Max(0f, CardBlueWeight);
                    if (colorRoll < w) { wanted = CardColor.Blue; colorPicked = true; } else colorRoll -= w;
                }
                if (!colorPicked && hasPurple)
                {
                    double w = Mathf.Max(0f, CardPurpleWeight);
                    if (colorRoll < w) { wanted = CardColor.Purple; colorPicked = true; } else colorRoll -= w;
                }
                if (!colorPicked && hasGold) wanted = CardColor.Gold;

                int colorWeight = 0;
                for (int i = 0; i < pool.Count; i++)
                    if (ColorOf(pool[i]) == wanted) colorWeight += Mathf.Max(1, pool[i].weight);
                if (colorWeight > 0)
                {
                    int roll = rng.Next(0, colorWeight);
                    bool found = false;
                    for (int i = 0; i < pool.Count; i++)
                    {
                        if (ColorOf(pool[i]) != wanted) continue;
                        roll -= Mathf.Max(1, pool[i].weight);
                        if (roll < 0) { pick = i; found = true; break; }
                    }
                    if (!found) pick = pool.Count - 1;
                    result.Add(pool[pick]);
                    pool.RemoveAt(pick);
                    continue;
                }
            }

            // 配置权重全 0 时退回纯卡牌 weight 抽样，保证不会卡住。
            int totalWeight = 0;
            for (int i = 0; i < pool.Count; i++) totalWeight += Mathf.Max(1, pool[i].weight);
            int fallback = rng.Next(0, totalWeight);
            for (int i = 0; i < pool.Count; i++)
            {
                fallback -= Mathf.Max(1, pool[i].weight);
                if (fallback < 0) { pick = i; break; }
            }

            result.Add(pool[pick]);
            pool.RemoveAt(pick);
        }
        return result;
    }
}
