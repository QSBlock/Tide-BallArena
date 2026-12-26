using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 已选强化的运行时状态：记录每张卡叠了几层，并把累计效果**重算并写回**玩家组件。
///
/// 关键做法是「基准快照 + 全量重算」：Start 时把 PlayerController / Health / ContactAttack
/// 的原始数值记下来，每次选卡后从基准重新算一遍。这样叠多少层都不会累积误差，
/// 也不会出现「关掉一个 buff 数值回不去」的问题。
///
/// 加新 Stat：① UpgradeDatabase.Stat 加一项 ② 这里 Recompute 里加一行应用。
/// </summary>
[DisallowMultipleComponent]
public class UpgradeState : MonoBehaviour
{
    [Header("状态（只读）")]
    [Tooltip("id → 已叠层数")]
    public List<string> stackIds = new List<string>();
    public List<int> stackCounts = new List<int>();

    [Tooltip("球体缩放是否连碰撞体一起变（关掉只改视觉，用于对照手感）")]
    public bool ballScaleAffectsBody = true;

    public event System.Action OnChanged;

    readonly Dictionary<string, int> stacks = new Dictionary<string, int>();

    PlayerController pc;
    Health health;
    ContactAttack contact;
    XpPool pool;

    bool ready;
    float baseScale = 1f;
    float baseSlamRadius, baseMoveDrag, baseMaxSpeed, baseMoveForce, baseJumpForce, baseHoverDuration;
    float baseMaxHealth, baseDashSpeed, baseDashCooldown, baseSlamMaxDamage, baseSlamExpandSpeed;
    float baseSlamHeightTolerance, baseKnockbackMul;
    float basePickupRadius, baseXpGainMul;

    public IReadOnlyDictionary<string, int> Stacks => stacks;
    public bool Ready => ready;

    void Awake()
    {
        pc = GetComponent<PlayerController>();
        health = GetComponent<Health>();
        contact = GetComponent<ContactAttack>();
        pool = GetComponent<XpPool>();

        if (pc != null) baseScale = Mathf.Max(0.1f, transform.localScale.x);
        if (pc != null)
        {
            baseSlamRadius = pc.slamRadius;
            baseMoveDrag = pc.moveDrag;
            baseMaxSpeed = pc.maxSpeed;
            baseMoveForce = pc.moveForce;
            baseJumpForce = pc.jumpForce;
            baseHoverDuration = pc.hoverDuration;
            baseDashSpeed = pc.dashSpeed;
            baseDashCooldown = pc.dashCooldown;
            baseSlamMaxDamage = pc.slamMaxDamage;
            baseSlamExpandSpeed = pc.slamExpandSpeed;
            baseSlamHeightTolerance = pc.slamHeightTolerance;
        }
        if (health != null) baseMaxHealth = health.maxHealth;
        if (contact != null) baseKnockbackMul = contact.knockbackStrengthMul;
        if (pool != null)
        {
            basePickupRadius = pool.pickupRadius;
            baseXpGainMul = pool.xpGainMul;
        }

        ready = true;
        Recompute();
    }

    // ------------------------------------------------------------------ 查询
    public bool Has(string id)
    {
        return !string.IsNullOrEmpty(id) && stacks.ContainsKey(id) && stacks[id] > 0;
    }

    public int StacksOf(string id)
    {
        int n = 0;
        if (!string.IsNullOrEmpty(id)) stacks.TryGetValue(id, out n);
        return n;
    }

    /// <summary>加一层，返回加完后的层数；已满层或 id 不存在则返回原层数</summary>
    public int Add(string id)
    {
        var def = UpgradeDatabase.ById(id);
        if (def == null) return 0;

        int have = StacksOf(id);
        if (have >= def.maxStacks && def.maxStacks > 0) return have;

        stacks[id] = have + 1;
        SyncLists();
        Recompute();
        OnChanged?.Invoke();
        return stacks[id];
    }

    void SyncLists()
    {
        stackIds.Clear();
        stackCounts.Clear();
        foreach (var kv in stacks)
        {
            stackIds.Add(kv.Key);
            stackCounts.Add(kv.Value);
        }
    }

    // ------------------------------------------------------------------ 应用
    /// <summary>从基准重算所有数值并写回组件</summary>
    public void Recompute()
    {
        if (!ready) return;

        float damageMul = 1f + Sum(Stat.Damage);

        if (pc != null)
        {
            pc.slamRadius = baseSlamRadius * (1f + Sum(Stat.SlamRadius));
            pc.moveDrag = baseMoveDrag * (1f + Sum(Stat.MoveDrag));
            pc.maxSpeed = baseMaxSpeed * (1f + Sum(Stat.MaxSpeed));
            pc.moveForce = baseMoveForce * (1f + Sum(Stat.MoveForce));
            pc.jumpForce = baseJumpForce * (1f + Sum(Stat.JumpForce));
            pc.hoverDuration = baseHoverDuration * (1f + Sum(Stat.HoverDuration));
            pc.dashSpeed = baseDashSpeed * (1f + Sum(Stat.DashSpeed));
            pc.dashCooldown = Mathf.Max(0.1f, baseDashCooldown * (1f + Sum(Stat.DashCooldown)));
            pc.slamMaxDamage = baseSlamMaxDamage * (1f + Sum(Stat.SlamMaxDamage));
            pc.slamExpandSpeed = baseSlamExpandSpeed * (1f + Sum(Stat.SlamExpandSpeed));
            pc.slamHeightTolerance = Mathf.Max(0f, baseSlamHeightTolerance + Sum(Stat.SlamHeightTolerance));
            pc.damageMul = Mathf.Max(0.05f, damageMul);

            float scale = baseScale * (1f + Sum(Stat.BallScale));
            if (ballScaleAffectsBody) pc.SetBodyScale(scale);
        }

        if (health != null)
        {
            health.SetMaxHealth(baseMaxHealth * (1f + Sum(Stat.MaxHealth)), true);
            health.damageTakenMul = Mathf.Max(0.05f, 1f + Sum(Stat.DamageTaken));
        }

        if (contact != null)
        {
            contact.knockbackStrengthMul = baseKnockbackMul * (1f + Sum(Stat.Knockback));
            contact.damageMul = Mathf.Max(0.05f, damageMul * (1f + Sum(Stat.ContactDamage)));
        }

        if (pool != null)
        {
            pool.pickupRadius = basePickupRadius * (1f + Sum(Stat.PickupRadius));
            pool.xpGainMul = baseXpGainMul * (1f + Sum(Stat.XpGain));
        }
    }

    /// <summary>某个 Stat 的累计值（已乘层数）</summary>
    public float Sum(Stat stat)
    {
        float total = 0f;
        foreach (var kv in stacks)
        {
            var def = UpgradeDatabase.ById(kv.Key);
            if (def == null || def.effects == null) continue;

            for (int i = 0; i < def.effects.Length; i++)
                if (def.effects[i].stat == stat)
                    total += def.effects[i].value * kv.Value;
        }
        return total;
    }

    /// <summary>给 HUD 用：把已获得的强化拼成一行「大大大 ×2 · 重重重 ×1」</summary>
    public string DescribeOwned()
    {
        if (stacks.Count == 0) return "还没有强化";

        var sb = new System.Text.StringBuilder();
        foreach (var kv in stacks)
        {
            var def = UpgradeDatabase.ById(kv.Key);
            string name = def != null ? def.name : kv.Key;
            if (sb.Length > 0) sb.Append("  ·  ");
            sb.Append(name);
            if (kv.Value > 1) sb.Append(" ×").Append(kv.Value);
        }
        return sb.ToString();
    }
}
