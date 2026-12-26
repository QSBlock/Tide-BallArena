using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// 阵亡碎裂：死亡瞬间把球的渲染关掉，在原地炸出一把立方体碎片。
/// 碎片是纯视觉（BallShard 自己积分运动，无刚体无碰撞体），不会推动场上的球。
///
/// 依赖：同物体上的 Health。玩家死亡时物体本身不销毁，所以只关渲染、关碰撞。
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Health))]
public class BallShatter : MonoBehaviour
{
    [Header("碎片")]
    [Tooltip("碎片数量")]
    public int fragmentCount = 16;
    [Tooltip("碎片边长相对球半径的比例")]
    public float fragmentSizeRatio = 0.34f;
    public float speedMin = 2.5f;
    public float speedMax = 7f;
    [Tooltip("碎片存活时间（秒）")]
    public float lifetime = 1.2f;
    [Tooltip("从什么时候开始收缩消失（秒）")]
    public float shrinkStart = 0.55f;

    [Header("颜色")]
    [Tooltip("勾选则用球当前颜色，取消则用下面指定的颜色")]
    public bool inheritBallColor = true;
    public Color fragmentColor = new Color(1f, 0.15f, 0.15f, 1f);
    [Tooltip("每片碎片的亮度随机浮动")]
    [Range(0f, 0.5f)] public float colorJitter = 0.18f;

    Health health;
    Renderer ownRenderer;
    Collider ownCollider;
    Color capturedColor;

    void Awake()
    {
        health = GetComponent<Health>();
        ownRenderer = GetComponent<Renderer>();
        ownCollider = GetComponent<Collider>();
    }

    void Start()
    {
        if (ownRenderer != null && ownRenderer.sharedMaterial != null)
            capturedColor = ownRenderer.sharedMaterial.color;
        else
            capturedColor = fragmentColor;

        if (health != null) health.OnDeath += HandleDeath;
    }

    void OnDestroy()
    {
        if (health != null) health.OnDeath -= HandleDeath;
    }

    void HandleDeath()
    {
        float radius = EstimateRadius();
        Color baseColor = inheritBallColor ? capturedColor : fragmentColor;

        DeathFx(transform.position, baseColor, transform);
        SpawnFragments(transform.position, radius, baseColor);
        Sfx.PlayShatter(transform.position, 1f);

        if (ownRenderer != null) ownRenderer.enabled = false;
        if (ownCollider != null) ownCollider.enabled = false;
    }

    /// <summary>阵亡爆点：闪光 + 星芒 + 冲击环 + 环墙 + 火花 + 余烬 + 点光 + 镜头一震</summary>
    static void DeathFx(Vector3 position, Color color, Transform ignore)
    {
        Vector3 ground = SlamFx.GroundPoint(position, ignore);
        Color hot = Color.Lerp(color, Color.white, 0.25f);
        Color warm = Color.Lerp(color, new Color(1f, 0.82f, 0.5f), 0.35f);

        // 地面闪光
        var flashMat = new Material(VfxLibrary.Additive(VfxLibrary.Glow));
        flashMat.SetColor("_Color", hot);
        flashMat.SetFloat("_Intensity", 1.6f);
        var flash = VfxLibrary.CreateGroundDecal("FxDeathFlash", ground, 1f, flashMat);
        FxRunner.ExpandFade(flash.gameObject, 1.0f, 4.5f, 0.24f, 1.6f, 0f, 0.2f);

        // 星芒：朝向相机，球可能死在半空
        var starMat = new Material(VfxLibrary.Additive(VfxLibrary.Starburst));
        starMat.SetColor("_Color", hot);
        starMat.SetFloat("_Intensity", 2.8f);
        var star = VfxLibrary.CreateBillboard("FxDeathStar", position, 1f, starMat);
        FxRunner.FlashBillboard(star.gameObject, 1.2f, 4.6f, 0.30f, 2.8f, 0f, 0.3f, 70f);

        // 冲击环：细锐、带内侧拖尾
        var ringMat = new Material(VfxLibrary.Additive(VfxLibrary.ShockRing));
        ringMat.SetColor("_Color", color);
        ringMat.SetFloat("_Intensity", 2.4f);
        var ring = VfxLibrary.CreateGroundDecal("FxDeathRing", ground, 0.5f, ringMat);
        FxRunner.ExpandFade(ring.gameObject, 0.5f, 6.5f, 0.48f, 2.4f, 0.2f, 0.4f);

        // 环墙
        var wallMat = new Material(VfxLibrary.Additive(VfxLibrary.Wall));
        wallMat.SetColor("_Color", Color.Lerp(color, Color.white, 0.20f));
        wallMat.SetFloat("_Intensity", 1.3f);
        var wall = VfxLibrary.CreateRingWall("FxDeathWall", ground, 1f, 1f, wallMat);
        FxRunner.RingWallFade(wall.gameObject, 0.36f, 1.3f, 0.8f, 6.0f, 1.2f, 0.08f);

        // 四散的火花
        VfxLibrary.Emit(new VfxLibrary.Burst
        {
            position = position,
            texture = VfxLibrary.Glow,
            color = VfxLibrary.Hdr(color, 2.2f),
            count = 34,
            lifeMin = 0.35f,
            lifeMax = 0.9f,
            speedMin = 3.5f,
            speedMax = 9f,
            sizeMin = 0.12f,
            sizeMax = 0.32f,
            gravity = 1.1f,
            radius = 0.35f,
            spreadDeg = 180f,
            direction = Vector3.up,
            additive = true
        });

        // 贴地飞溅
        VfxLibrary.EmitSpray(new VfxLibrary.Spray
        {
            position = ground + Vector3.up * 0.15f,
            texture = VfxLibrary.Spark,
            additive = true,
            count = 28,
            lifeMin = 0.2f,
            lifeMax = 0.5f,
            speedMin = 8f,
            speedMax = 19f,
            arcMin = 3f,
            arcMax = 28f,
            sizeMin = 0.09f,
            sizeMax = 0.2f,
            color = VfxLibrary.Hdr(warm, 2.0f),
            gravity = 0.8f,
            drag = 2.0f,
            spawnRadius = 0.4f,
            spawnHeight = 0.2f,
            grow = 0.3f,
            fadeStart = 0.35f,
            stretch = true,
            stretchLength = 0.06f
        });

        // 余烬
        VfxLibrary.EmitSpray(new VfxLibrary.Spray
        {
            position = ground + Vector3.up * 0.2f,
            texture = VfxLibrary.Glow,
            additive = true,
            count = 30,
            lifeMin = 1.0f,
            lifeMax = 2.2f,
            speedMin = 0.6f,
            speedMax = 2.4f,
            arcMin = 55f,
            arcMax = 90f,
            sizeMin = 0.10f,
            sizeMax = 0.22f,
            color = VfxLibrary.Hdr(warm, 1.8f),
            gravity = -0.25f,
            drag = 1.2f,
            spawnRadius = 1.6f,
            spawnHeight = 0.5f,
            grow = 1.1f,
            fadeStart = 0.6f
        });

        FxRunner.FlashLight(position, color, 7f, 0.26f, 9f);
        // 阵亡是大事，但仍然只在玩家附近才震：远处 AI 被撞碎不该晃镜头。
        // 玩家自己阵亡时距离为 0，强度不受影响。
        CameraShake.ShakeAt(position, 0.18f, 0.32f, 6f, 20f);
        MusicDirector.Pulse(0.6f);
    }

    float EstimateRadius()
    {
        var sc = GetComponent<SphereCollider>();
        if (sc != null)
        {
            float s = Mathf.Max(transform.lossyScale.x, Mathf.Max(transform.lossyScale.y, transform.lossyScale.z));
            return sc.radius * s;
        }
        if (ownRenderer != null) return ownRenderer.bounds.extents.x;
        return 0.5f;
    }

    /// <summary>在指定位置炸出一把碎片。外部也可以直接调（比如做成可复用的一次性爆点）。</summary>
    public static void SpawnFragments(Vector3 center, float radius, Color color,
        int count = 16, float sizeRatio = 0.34f,
        float speedMin = 2.5f, float speedMax = 7f,
        float lifetime = 1.2f, float shrinkStart = 0.55f,
        float colorJitter = 0.18f, float groundY = 0.02f)
    {
        Shader sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Universal Render Pipeline/Unlit");
        if (sh == null) sh = Shader.Find("Sprites/Default");

        var root = new GameObject("Shatter_" + center.x.ToString("F1") + "_" + center.z.ToString("F1"));
        Object.Destroy(root, lifetime + 0.2f);

        for (int i = 0; i < count; i++)
        {
            // 不用 CreatePrimitive：它会附带一个 Collider，而在碰撞回调里
            // DestroyImmediate 是被禁止的（"Destroying components immediately is not
            // permitted during physics trigger/contact..."）。这里改成手工拼
            // MeshFilter + MeshRenderer，碎片天生没有碰撞体，也就没有这个问题。
            var go = new GameObject("Shard");
            go.transform.SetParent(root.transform, true);

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = GetCubeMesh();

            var mr = go.AddComponent<MeshRenderer>();

            // 出生点在球体内部随机偏移，看起来像从内部炸开
            Vector3 offset = Random.insideUnitSphere * radius * 0.55f;
            go.transform.position = center + offset;
            go.transform.rotation = Random.rotation;

            float size = radius * sizeRatio * Random.Range(0.55f, 1.35f);
            go.transform.localScale = new Vector3(size, size * Random.Range(0.7f, 1.3f), size);

            Vector3 dir = offset.sqrMagnitude > 0.0001f ? offset.normalized : Random.onUnitSphere;
            float speed = Random.Range(speedMin, speedMax);

            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;

            var mat = new Material(sh);
            Color col = color;
            float j = Random.Range(-colorJitter, colorJitter);
            col.r = Mathf.Clamp01(col.r + j);
            col.g = Mathf.Clamp01(col.g + j);
            col.b = Mathf.Clamp01(col.b + j);
            col.a = 1f;
            mat.color = col;
            mr.sharedMaterial = mat;

            var shard = go.AddComponent<BallShard>();
            shard.velocity = dir * speed + Vector3.up * Random.Range(1.2f, 3.2f);
            shard.spin = Random.onUnitSphere * Random.Range(240f, 900f);
            shard.life = lifetime;
            shard.shrinkStart = shrinkStart;
            shard.groundY = groundY;
        }
    }

    static Mesh cubeMeshCache;

    /// <summary>
    /// 取内置立方体网格：用一个一次性 primitive 拿 sharedMesh 然后延迟销毁它。
    /// 这样碎片不需要 Collider，也就不会在碰撞回调里踩到 DestroyImmediate 的限制。
    /// </summary>
    static Mesh GetCubeMesh()
    {
        if (cubeMeshCache != null) return cubeMeshCache;

        var tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
        tmp.SetActive(false);                               // 别在场上露一帧
        cubeMeshCache = tmp.GetComponent<MeshFilter>().sharedMesh;
        Object.Destroy(tmp);                                // 延迟销毁，物理回调里也安全
        return cubeMeshCache;
    }
}
