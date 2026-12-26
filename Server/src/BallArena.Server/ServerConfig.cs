using System.Text.Json;
using System.Text.Json.Serialization;

namespace BallArena.Server;

// ============================================================================
//  服务器配置：全部可调项都在 config/server.json 里（支持 // 注释）。
//  这里的类是「配置的形状」，字段名 = JSON 里的 key，改 JSON 不用改代码。
//  下发给客户端的部分由 ClientConfig.Build() 组装（JSON 字段名与 Unity 侧 DTO 一一对应）。
// ============================================================================

public sealed class ServerSection
{
    public int port { get; set; } = 7777;
    public int httpPort { get; set; } = 7778;
    public string serverName { get; set; } = "小球对战 Demo 服务器";
    public int minPlayers { get; set; } = 2;
    public int maxPlayers { get; set; } = 8;
    public bool autoStart { get; set; } = true;
    public double playerTimeoutSeconds { get; set; } = 8;
    public string bindAddress { get; set; } = "0.0.0.0";
}

public sealed class MatchSection
{
    public int seed { get; set; } = 0;
    /// <summary>场上总球数。0（或负数）= 跟随 server.maxPlayers，即「对局内 AI 数 = 最大玩家数 − 真人玩家数」。</summary>
    public int playerCount { get; set; } = 0;
    public double countdownSeconds { get; set; } = 3;
    public double postMatchSeconds { get; set; } = 10;
    public bool xpEnabled { get; set; } = true;
    public bool upgradeEnabled { get; set; } = true;
    public bool aiEnabled { get; set; } = true;
    /// <summary>已不再用于计算 AI 数（改成 playerCount − 真人），保留只为旧配置能反序列化。</summary>
    public int aiCount { get; set; } = 4;
    /// <summary>本局最后一名真人离开后停止模拟。仍在观战的参赛者保留席位。</summary>
    public bool autoStopWhenNoHumans { get; set; } = true;
    public double maxMatchSeconds { get; set; } = 600;
}

public sealed class MapSection
{
    public int cols { get; set; } = 16;
    public int rows { get; set; } = 16;
    public int chunkSize { get; set; } = 8;
    public float zoneWeightBig { get; set; } = 0.35f;
    public float zoneWeightParkour { get; set; } = 0.25f;
    public float zoneWeightMaze { get; set; } = 0.20f;
    public float zoneWeightVertical { get; set; } = 0.20f;
    public float mazeWallHeight { get; set; } = 1.3f;
    public float verticalStepHeight { get; set; } = 2.5f;
    public float spawnMinDistance { get; set; } = 28f;
    public float boundaryWallHeight { get; set; } = 14f;
    public float[] platformHeights { get; set; } = { 2.4f, 3.6f, 4.8f };
}

public sealed class CollapseSection
{
    public bool enabled { get; set; } = true;
    public double startDelaySeconds { get; set; } = 30;
    public bool autoPace { get; set; }
    public int waves { get; set; } = 0;              // 0 = 自动（有 waveChunks 时列表用完继续按 chunksPerWave 直到崩完；否则 Ceil(区块总数/每批)）；>0 截断到该批数
    public int chunksPerWave { get; set; } = 20;
    public int[] waveChunks { get; set; } = null;    // 可选：逐批块数列表，优先于 chunksPerWave；用完回落到 chunksPerWave
    public double intervalSeconds { get; set; } = 7;
    public double warnSeconds { get; set; } = 3;
    public string order { get; set; } = "edgesInward";   // edgesInward | random
    public float killY { get; set; } = -8f;
}

public sealed class BallSection
{
    public float maxHealth { get; set; } = 60;
    public float radius { get; set; } = 0.5f;
    public float moveForce { get; set; } = 16;
    public float maxSpeed { get; set; } = 11;
    public float moveDrag { get; set; } = 1.2f;
    public float jumpForce { get; set; } = 6;
    public float hoverDuration { get; set; } = 0.5f;
    public float hoverGravityScale { get; set; } = 0.35f;
    public float slamSpeed { get; set; } = 15;
    public float slamGravityScale { get; set; } = 3;
    public float slamMaxDamage { get; set; } = 35;
    public float slamMaxFallHeight { get; set; } = 4.5f;
    public float damageExponent { get; set; } = 2;
    public float slamRecovery { get; set; } = 0.5f;
    public float slamRadius { get; set; } = 4;
    public float slamExpandSpeed { get; set; } = 22;
    public float slamEdgeDamage { get; set; } = 0.3f;
    public float slamFalloffExponent { get; set; } = 1;
    public float slamHeightTolerance { get; set; } = 1;
    public float knockbackForce { get; set; } = 12;
    public float dashSpeed { get; set; } = 25;
    public float dashDuration { get; set; } = 0.18f;
    public float dashCooldown { get; set; } = 1;
}

public sealed class ContactSection
{
    public float minDamage { get; set; } = 2;
    public float maxDamage { get; set; } = 10;
    public float minSpeed { get; set; } = 0.8f;
    public float fullSpeed { get; set; } = 12;
    public float cooldown { get; set; } = 0.8f;
    public float minKnockback { get; set; } = 0.8f;
    public float maxKnockback { get; set; } = 2;
    public float staggerTime { get; set; } = 0.22f;
}

public sealed class AiSection
{
    public float moveForce { get; set; } = 14;
    public float maxSpeed { get; set; } = 7;
    public float moveDrag { get; set; } = 1.5f;
    public float attackRange { get; set; } = 4;
    public float attackCooldown { get; set; } = 2.5f;
    public float jumpForce { get; set; } = 5.5f;
    public float slamSpeed { get; set; } = 16;
    public float slamDamage { get; set; } = 18;
    public float threatRadius { get; set; } = 8;
    public float dodgeSpeedMul { get; set; } = 1.8f;
    public bool avoidVoid { get; set; } = true;
    public bool jumpOverWalls { get; set; } = true;

    /// <summary>
    /// 大脑权重表：键 = ai/brains/&lt;name&gt;.py 的文件名，值 = 抽取权重。
    /// 每颗 AI 球在对局启动前独立抽取一次；builtin 表示服务端内置 BotThink。
    /// 权重会归一化，0 或负数忽略；表为空时全部使用 builtin。
    /// </summary>
    public Dictionary<string, double> brain { get; set; } = new();

    /// <summary>外部大脑的运行参数（全局，不按球配置）。</summary>
    public string python { get; set; } = "python";
    public int decisionHz { get; set; } = 15;
    public int readyTimeoutMs { get; set; } = 30000;
    public int actionTtlMs { get; set; } = 1200;
    public int maxObservedOrbs { get; set; } = 36;
    public float orbSenseRadius { get; set; } = 48f;
}

public sealed class XpSection
{
    public bool enabled { get; set; } = true;
    public float spawnIntervalSeconds { get; set; } = 0.4f;
    public int spawnPerTick { get; set; } = 3;
    public int maxOrbs { get; set; } = 260;
    public int initialBurst { get; set; } = 80;
    public float lifetimeSeconds { get; set; } = 32;
    public float magnetRange { get; set; } = 5;
    public float pickupRadius { get; set; } = 1.0f;
    public float pickupRadiusBot { get; set; } = 0.85f;
    public float normalXpMin { get; set; } = 1;
    public float normalXpMax { get; set; } = 3;
    public float bigChance { get; set; } = 0.12f;
    public float bigXpMin { get; set; } = 4;
    public float bigXpMax { get; set; } = 8;
    public float killTransferRatio { get; set; } = 0.4f;
    public float terrainKillTransferRatio { get; set; } = -1f;
    public float terrainKillWindowSeconds { get; set; } = 1.5f;
    public int[] levelXpTable { get; set; } =
    {
        0, 25, 60, 110, 180, 270, 380, 520, 700, 920,
        1200, 1550, 2000, 2600, 3400, 4400
    };
    public int overflowStep { get; set; } = 1200;
    public int overflowGrowth { get; set; } = 200;
}

public sealed class EffectDto
{
    public string stat { get; set; } = "";
    public float value { get; set; }
}

/// <summary>
/// 每次抽卡时先按颜色抽样，再在该颜色内按卡牌 weight 抽样。
/// 三个值都是相对权重，不要求加起来等于 1；当前卡池里没有的颜色会自动跳过。
/// </summary>
public sealed class CardColorWeights
{
    public double blue { get; set; } = 0.70;
    public double purple { get; set; } = 0.25;
    public double gold { get; set; } = 0.05;
}

public sealed class SkillSection
{
    public float cooldownSeconds { get; set; } = 8f;
    public float radius { get; set; } = 5f;
    public float damage { get; set; } = 24f;
    public float knockbackForce { get; set; } = 14f;
}

public sealed class CardDto
{
    public string id { get; set; } = "";
    public string name { get; set; } = "";
    public string desc { get; set; } = "";
    public string tree { get; set; } = "";
    public string requires { get; set; } = "";
    public int weight { get; set; } = 10;
    public int maxStacks { get; set; } = 1;
    public EffectDto[] effects { get; set; } = Array.Empty<EffectDto>();
}

public sealed class UpgradesSection
{
    public bool enabled { get; set; } = true;
    public int cardsPerLevel { get; set; } = 3;
    public CardColorWeights cardColorWeights { get; set; } = new();
    public CardDto[] cards { get; set; } = Array.Empty<CardDto>();
}

public sealed class PresentationSection
{
    public string artStyle { get; set; } = "toon";
    public float masterVolume { get; set; } = 0.55f;
    public float musicVolume { get; set; } = 0.55f;
    public float sfxVolume { get; set; } = 0.85f;
    public float cameraOffsetX { get; set; } = 0;
    public float cameraOffsetY { get; set; } = 12;
    public float cameraOffsetZ { get; set; } = -10;
    public float cameraFar { get; set; } = 320;
    public string musicMode { get; set; } = "stems";   // stems | playlist
}

public sealed class PacksSection
{
    public bool enabled { get; set; } = true;
    public string directory { get; set; } = "packs";
    public string defaultPack { get; set; } = "";
    public bool requireForReady { get; set; } = true;
}

public sealed class ServerConfig
{
    public ServerSection server { get; set; } = new();
    public MatchSection match { get; set; } = new();
    public MapSection map { get; set; } = new();
    public CollapseSection collapse { get; set; } = new();
    public BallSection ball { get; set; } = new();
    public ContactSection contact { get; set; } = new();
    public AiSection ai { get; set; } = new();
    public SkillSection skill { get; set; } = new();
    public XpSection xp { get; set; } = new();
    public ShrineRewards shrines { get; set; } = new();
    public UpgradesSection upgrades { get; set; } = new();
    public PresentationSection presentation { get; set; } = new();
    public PacksSection packs { get; set; } = new();

    public static ServerConfig Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("找不到配置文件", path);

        var text = File.ReadAllText(path);
        var options = new JsonSerializerOptions
        {
            IncludeFields = true, // ShrineRewards 与 Unity 共用可序列化字段
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString
        };

        var cfg = JsonSerializer.Deserialize<ServerConfig>(text, options);
        if (cfg == null) throw new InvalidDataException("配置文件解析结果为空：" + path);
        cfg.Validate();
        return cfg;
    }

    public void Validate()
    {
        server.port = Math.Clamp(server.port, 1, 65535);
        server.httpPort = Math.Clamp(server.httpPort, 1, 65535);
        server.minPlayers = Math.Clamp(server.minPlayers, 1, server.maxPlayers);
        server.maxPlayers = Math.Clamp(server.maxPlayers, 1, 64);

        // 地图边长：算法下限 12 区块（96 m），上限 64（512 m）
        map.cols = Math.Clamp(map.cols, 12, 64);
        map.rows = map.cols;
        if (collapse.autoPace && collapse.waves == 0)
        {
            // Quadratic area curve keeps the shrinking front at nearly constant speed.
            int steps = Math.Min(32, map.cols + 8);
            collapse.waveChunks = new int[steps];
            int left = ChunkCount;
            for (int i=1; i<=steps; i++) {
                int target = Math.Max(steps-i, (int)Math.Round(ChunkCount * Math.Pow(1-i/(double)steps, 2)));
                collapse.waveChunks[i-1] = left-target;
                left = target;
            }
        }
        map.chunkSize = 8; // MapBlob and collision cells are always 8 metres per chunk.

        collapse.chunksPerWave = Math.Clamp(collapse.chunksPerWave, 1, 256);
        if (collapse.waveChunks != null)
        {
            if (collapse.waveChunks.Length == 0) collapse.waveChunks = null;
            else
            {
                for (int i = 0; i < collapse.waveChunks.Length; i++)
                    collapse.waveChunks[i] = Math.Clamp(collapse.waveChunks[i], 1, 256);
            }
        }
        collapse.startDelaySeconds = Math.Max(0, collapse.startDelaySeconds);
        collapse.warnSeconds = Math.Max(0.1, collapse.warnSeconds);
        collapse.intervalSeconds = Math.Max(0.1, collapse.intervalSeconds);

        match.playerCount = Math.Clamp(match.playerCount, 0, 64);   // 0 = 跟随 maxPlayers
        match.aiCount = Math.Clamp(match.aiCount, 0, 15);
        match.postMatchSeconds = Math.Max(1, match.postMatchSeconds);

        shrines ??= new ShrineRewards();
        static float NonNegative(float v) => float.IsFinite(v) && v > 0 ? v : 0;
        shrines.sunXp = NonNegative(shrines.sunXp);
        shrines.sunHeal = NonNegative(shrines.sunHeal);
        shrines.moonXp = NonNegative(shrines.moonXp);
        shrines.moonHeal = NonNegative(shrines.moonHeal);

        if (xp.levelXpTable == null || xp.levelXpTable.Length == 0)
            xp.levelXpTable = new[] { 0, 25, 60 };

        if (upgrades.cardColorWeights == null) upgrades.cardColorWeights = new CardColorWeights();
        upgrades.cardColorWeights.blue = Math.Max(0, upgrades.cardColorWeights.blue);
        upgrades.cardColorWeights.purple = Math.Max(0, upgrades.cardColorWeights.purple);
        upgrades.cardColorWeights.gold = Math.Max(0, upgrades.cardColorWeights.gold);
        if (upgrades.cardColorWeights.blue + upgrades.cardColorWeights.purple + upgrades.cardColorWeights.gold <= 0)
        {
            upgrades.cardColorWeights.blue = 0.70;
            upgrades.cardColorWeights.purple = 0.25;
            upgrades.cardColorWeights.gold = 0.05;
        }

        if (skill == null) skill = new SkillSection();
        skill.cooldownSeconds = Math.Clamp(skill.cooldownSeconds, 0.1f, 120f);
        skill.radius = Math.Clamp(skill.radius, 0.5f, 40f);
        skill.damage = Math.Clamp(skill.damage, 0f, 1000f);
        skill.knockbackForce = Math.Clamp(skill.knockbackForce, 0f, 100f);

        if (string.IsNullOrWhiteSpace(packs.directory)) packs.directory = "packs";
        if (packs.defaultPack == null) packs.defaultPack = "";

        if (ai.brain == null) ai.brain = new Dictionary<string, double>();
        if (string.IsNullOrWhiteSpace(ai.python)) ai.python = "python";
        ai.decisionHz = Math.Clamp(ai.decisionHz, 5, 30);
        ai.readyTimeoutMs = Math.Clamp(ai.readyTimeoutMs, 1000, 60000);
        ai.actionTtlMs = Math.Clamp(ai.actionTtlMs, 100, 5000);
        ai.maxObservedOrbs = Math.Clamp(ai.maxObservedOrbs, 0, 200);
        ai.orbSenseRadius = Math.Clamp(ai.orbSenseRadius, 4f, 256f);
    }

    /// <summary>区块总数（与地图尺寸联动，用于推导崩塌批数等）</summary>
    public int ChunkCount => map.cols * map.rows;

    /// <summary>实际生效的崩塌批数：配置为 0 时按「区块总数 / 每批」自动推导</summary>
    public int EffectiveWaves
    {
        get
        {
            if (collapse.waves > 0) return Math.Min(collapse.waves, 512);
            // 有逐批列表且没写死总批数：列表只覆盖前几批，后面按 chunksPerWave 继续直到崩完，
            // 返回 0 表示「不封顶」（两边都把 0 当作无上限）。
            if (collapse.waveChunks != null && collapse.waveChunks.Length > 0) return 0;
            return Math.Max(1, (int)Math.Ceiling(ChunkCount / (double)collapse.chunksPerWave));
        }
    }
}
