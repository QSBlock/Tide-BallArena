using System;

/// <summary>
/// 服务器下发的配置（字段名与服务器 JSON 一一对应，JsonUtility 按名字反序列化）。
/// 只放客户端真正要用的部分；服务器 server 段（端口、超时那些）客户端不需要。
/// </summary>
[Serializable]
public class ClientConfig
{
    public string serverName;
    public int minPlayers;
    public int maxPlayers;

    /// <summary>服务器是否权威模拟（true 时客户端不跑本地物理）。</summary>
    public bool authoritative = true;

    /// <summary>
    /// 服务器协议版本。客户端收到后和 <see cref="Proto.Version"/> 比对。
    ///
    /// 以前服务器发了这个字段但 DTO 里没有 —— 客户端根本读不到，版本不匹配只能靠
    /// 行为异常去猜。现在它是显式校验点。
    /// </summary>
    public int protocol;

    public MatchCfg match = new MatchCfg();
    public MapCfg map = new MapCfg();
    public CollapseCfg collapse = new CollapseCfg();
    public BallCfg ball = new BallCfg();
    public ContactCfg contact = new ContactCfg();
    public AiCfg ai = new AiCfg();
    public SkillCfg skill = new SkillCfg();
    public XpCfg xp = new XpCfg();
    public ShrineRewards shrines;
    public UpgradesCfg upgrades = new UpgradesCfg();
    public PresentationCfg presentation = new PresentationCfg();
    public PacksCfg packs = new PacksCfg();

    public string MapSummary()
    {
        if (map == null) return "?";
        return map.cols + "×" + map.rows + " 区块 = " + (map.cols * map.chunkSize) + "×" + (map.rows * map.chunkSize) + " m";
    }

    public string CollapseSummary()
    {
        if (collapse == null) return "?";
        if (!collapse.enabled) return "关闭";
        string batches = collapse.waveChunks != null && collapse.waveChunks.Length > 0
            ? $"逐批 {collapse.waveChunks.Length} 批（之后 {collapse.chunksPerWave} 块/批）"
            : $"{collapse.waves} 批 × {collapse.chunksPerWave} 块";
        return $"{batches}，开局 {collapse.startDelaySeconds:F0}s 起，" +
               $"每批 {collapse.intervalSeconds:F0}s + 预警 {collapse.warnSeconds:F0}s";
    }
}

[Serializable] public class MatchCfg
{
    public int seed;
    public int playerCount = 5;
    public float countdownSeconds = 3;
    public float postMatchSeconds = 10;
    public bool xpEnabled = true;
    public bool upgradeEnabled = true;
    public bool aiEnabled = true;
    public int aiCount = 4;
    public float maxMatchSeconds = 600;
}

[Serializable] public class MapCfg
{
    public int cols = 16;
    public int rows = 16;
    public int chunkSize = 8;
    public float zoneWeightBig = 0.35f;
    public float zoneWeightParkour = 0.25f;
    public float zoneWeightMaze = 0.20f;
    public float zoneWeightVertical = 0.20f;
    public float mazeWallHeight = 1.3f;
    public float verticalStepHeight = 2.5f;
    public float spawnMinDistance = 28;
    public float boundaryWallHeight = 14;
    public float[] platformHeights = { 2.4f, 3.6f, 4.8f };
}

[Serializable] public class CollapseCfg
{
    public bool enabled = true;
    public float startDelaySeconds = 30;
    public int waves = 13;
    public int chunksPerWave = 20;
    public int[] waveChunks = new int[0];   // 逐批块数列表（空 = 使用 chunksPerWave）
    public float intervalSeconds = 7;
    public float warnSeconds = 3;
    public string order = "edgesInward";
    public float killY = -8;
    public int chunkCount = 256;
}

[Serializable] public class BallCfg
{
    public float maxHealth = 60;
    public float radius = 0.5f;
    public float moveForce = 16, maxSpeed = 11, moveDrag = 1.2f;
    public float jumpForce = 6, hoverDuration = 0.5f, hoverGravityScale = 0.35f;
    public float slamSpeed = 15, slamGravityScale = 3, slamMaxDamage = 35, slamMaxFallHeight = 4.5f;
    public float damageExponent = 2, slamRecovery = 0.5f;
    public float slamRadius = 4, slamExpandSpeed = 22, slamEdgeDamage = 0.3f, slamFalloffExponent = 1;
    public float slamHeightTolerance = 1, knockbackForce = 12;
    public float dashSpeed = 25, dashDuration = 0.18f, dashCooldown = 1;
}

[Serializable] public class ContactCfg
{
    public float minDamage = 2, maxDamage = 10;
    public float minSpeed = 0.8f, fullSpeed = 12, cooldown = 0.8f;
    public float minKnockback = 0.8f, maxKnockback = 2, staggerTime = 0.22f;
}

[Serializable] public class AiCfg
{
    public float moveForce = 14, maxSpeed = 7, moveDrag = 1.5f;
    public float attackRange = 4, attackCooldown = 2.5f;
    public float jumpForce = 5.5f, slamSpeed = 16, slamDamage = 18;
    public float threatRadius = 8, dodgeSpeedMul = 1.8f;
    public bool avoidVoid = true, jumpOverWalls = true;
}

[Serializable] public class XpCfg
{
    public bool enabled = true;
    public float spawnIntervalSeconds = 0.4f;
    public int spawnPerTick = 3, maxOrbs = 260, initialBurst = 80;
    public float lifetimeSeconds = 32, magnetRange = 5;
    public float pickupRadius = 1.0f, pickupRadiusBot = 0.85f;
    public float normalXpMin = 1, normalXpMax = 3;
    public float bigChance = 0.12f, bigXpMin = 4, bigXpMax = 8;
    public float killTransferRatio = 0.4f, terrainKillWindowSeconds = 1.5f;
    public int[] levelXpTable = { 0, 25, 60 };
    public int overflowStep = 1200, overflowGrowth = 200;
}

[Serializable] public class SkillCfg
{
    public float cooldownSeconds = 8f, radius = 5f, damage = 24f, knockbackForce = 14f;
}

[Serializable] public class UpgradesCfg
{
    public bool enabled = true;
    public int cardsPerLevel = 3;
    public CardColorWeightsCfg cardColorWeights = new CardColorWeightsCfg();
    public CardCfg[] cards = new CardCfg[0];
}

[Serializable] public class CardColorWeightsCfg
{
    public float blue = 0.70f, purple = 0.25f, gold = 0.05f;
}

[Serializable] public class CardCfg
{
    public string id, name, desc, tree, requires;
    public int weight = 10, maxStacks = 1;
    public EffectCfg[] effects = new EffectCfg[0];
}

[Serializable] public class EffectCfg
{
    public string stat;
    public float value;
}

[Serializable] public class PresentationCfg
{
    public string artStyle = "toon";
    public float masterVolume = 0.55f, musicVolume = 0.55f, sfxVolume = 0.85f;
    public float cameraOffsetX = 0, cameraOffsetY = 12, cameraOffsetZ = -10;
    public float cameraFar = 320;
    public string musicMode = "stems";
}

[Serializable] public class PacksCfg
{
    public bool enabled = true;
    public string defaultPack = "";
    public bool requireForReady = true;
    public string[] names = new string[0];
}
