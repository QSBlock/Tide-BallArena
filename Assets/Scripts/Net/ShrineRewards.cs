using System;

// 服务端读取配置、权威模拟、客户端预览共用同一组数值。模式为 1 时 25 表示 25%。
[Serializable]
public sealed class ShrineRewards
{
    public float sunXp = 90f;
    public int sunXpMode = 1;
    public float sunHeal = 12f;
    public int sunHealMode = 1;
    public float moonXp = 45f;
    public int moonXpMode = 1;
    public float moonHeal = 30f;
    public int moonHealMode = 1;

    public float Xp(bool sun) => sun ? sunXp : moonXp;
    public float Heal(bool sun) => sun ? sunHeal : moonHeal;
    public bool XpPercent(bool sun) => (sun ? sunXpMode : moonXpMode) == 1;
    public bool HealPercent(bool sun) => (sun ? sunHealMode : moonHealMode) == 1;
}
