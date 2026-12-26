using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// 特效资源库：所有粒子/贴花共用一份贴图与材质（静态缓存）。
/// 贴图来自 Assets/Resources/Art/Fx*.png（_art_gen.py 生成），材质用 BallArena/FxGlow。
/// </summary>
public static class VfxLibrary
{
    public const string AdditiveShader = "BallArena/FxGlow";

    static Texture2D glow, ring, smoke, spark, crack;
    static readonly Dictionary<Texture2D, Material> addMats = new Dictionary<Texture2D, Material>();
    static readonly Dictionary<Texture2D, Material> alphaMats = new Dictionary<Texture2D, Material>();
    static Mesh quad;

    // ---------------------------------------------------------------- 贴图（按风格取）
    // 卡通版用 Toon* 前缀的硬边形状，霓虹版用 Fx* 的柔边发光形状。
    public static Texture2D Glow { get { if (glow == null) glow = Pick("FxGlow", "ToonGlow"); return glow; } }
    public static Texture2D Ring { get { if (ring == null) ring = Pick("FxRing", "ToonRing"); return ring; } }
    public static Texture2D Smoke { get { if (smoke == null) smoke = Pick("FxSmoke", "ToonSmoke"); return smoke; } }
    public static Texture2D Spark { get { if (spark == null) spark = Pick("FxSpark", "ToonSpark"); return spark; } }
    public static Texture2D Crack { get { if (crack == null) crack = Pick("FxCrack", "ToonCrack"); return crack; } }

    static Texture2D Pick(string neonName, string toonName)
    {
        string name = ArenaArt.IsToon ? toonName : neonName;
        var t = RemoteAssets.Texture(name);
        if (t == null && ArenaArt.IsToon) t = RemoteAssets.Texture(neonName);   // 卡通贴图没生成时退回霓虹
        if (t == null) Debug.LogWarning("[VfxLibrary] 缺少贴图 Resources/Art/" + name);
        return t;
    }

    /// <summary>切风格后清缓存：贴图/材质都是按引用缓存的，不清会拿到上一套</summary>
    public static void ResetCache()
    {
        glow = ring = smoke = spark = crack = null;
        shockRingTex = starburstTex = wallTex = null;
        addMats.Clear();
        alphaMats.Clear();
    }

    // ------------------------------------------------------------------ 材质
    public static Material Additive(Texture2D tex)
    {
        if (tex != null && addMats.TryGetValue(tex, out var cached) && cached != null) return cached;

        Material m = MakeMaterial(tex, true);
        m.name = "FxAdd_" + (tex != null ? tex.name : "null");
        if (tex != null) addMats[tex] = m;
        return m;
    }

    public static Material AlphaBlend(Texture2D tex)
    {
        if (tex != null && alphaMats.TryGetValue(tex, out var cached) && cached != null) return cached;

        Material m = MakeMaterial(tex, false);
        m.name = "FxAlpha_" + (tex != null ? tex.name : "null");
        if (tex != null) alphaMats[tex] = m;
        return m;
    }

    static Material MakeMaterial(Texture2D tex, bool additive)
    {
        Shader sh = Shader.Find(AdditiveShader);
        if (sh == null)
        {
            // 退回内置 Additive / Sprites，最差也能看见东西而不是粉色
            sh = additive ? Shader.Find("Legacy Shaders/Particles/Additive") : Shader.Find("Sprites/Default");
        }
        if (sh == null) sh = Shader.Find("Unlit/Transparent");

        var m = new Material(sh);
        if (tex != null)
        {
            if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
            if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex);
        }
        if (m.HasProperty("_SrcBlend")) m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        if (m.HasProperty("_DstBlend")) m.SetFloat("_DstBlend", (float)(additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
        // 卡通要"平涂色块"而不是"霓虹过曝"，加法强度压低
        if (m.HasProperty("_Intensity")) m.SetFloat("_Intensity", additive ? (ArenaArt.IsToon ? 1.15f : 2.2f) : 1f);
        if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
        if (m.HasProperty("_Cull")) m.SetFloat("_Cull", (float)CullMode.Off);
        m.renderQueue = additive ? (int)RenderQueue.Transparent + 10 : (int)RenderQueue.Transparent;
        return m;
    }

    /// <summary>HDR 提亮：给加法材质当颜色用，配合 Bloom 出霓虹味（卡通风格整体压低，避免过曝糊成一团）</summary>
    public static Color Hdr(Color c, float intensity)
    {
        float k = ArenaArt.IsToon ? intensity * 0.8f : intensity;
        return new Color(c.r * k, c.g * k, c.b * k, c.a);
    }

    // ------------------------------------------------------------------ 网格
    /// <summary>贴地的单位四边形（1×1，XZ 平面，朝向 +Y）</summary>
    public static Mesh GroundQuad()
    {
        if (quad != null) return quad;

        var m = new Mesh();
        m.name = "FxGroundQuad";
        m.vertices = new[]
        {
            new Vector3(-0.5f, 0f, -0.5f),
            new Vector3(0.5f, 0f, -0.5f),
            new Vector3(0.5f, 0f, 0.5f),
            new Vector3(-0.5f, 0f, 0.5f),
        };
        m.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) };
        m.colors = new[] { Color.white, Color.white, Color.white, Color.white };
        m.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        m.RecalculateNormals();
        m.RecalculateBounds();
        quad = m;
        return quad;
    }

    /// <summary>建一个贴地四边形（贴花 / 冲击环），返回 renderer 供淡出用</summary>
    public static MeshRenderer CreateGroundDecal(string name, Vector3 position, float size, Material mat)
    {
        var go = new GameObject(name);
        go.transform.position = position + Vector3.up * 0.02f;
        go.transform.rotation = Quaternion.identity;
        go.transform.localScale = new Vector3(size, 1f, size);

        var mf = go.AddComponent<MeshFilter>();
        mf.sharedMesh = GroundQuad();
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        return mr;
    }

    // ------------------------------------------------------------------ 光柱
    static Mesh pillarMesh;

    /// <summary>
    /// 竖直光柱用的网格：两片交叉的竖直面片（XY 面 + ZY 面），底边在 y=0，宽 1、高 1。
    /// 交叉是为了从任何水平角度看过去都有宽度，不用做朝向相机的 billboard。
    /// </summary>
    public static Mesh PillarMesh()
    {
        if (pillarMesh != null) return pillarMesh;

        var m = new Mesh();
        m.name = "FxPillar";
        m.vertices = new[]
        {
            new Vector3(-0.5f, 0f, 0f), new Vector3(0.5f, 0f, 0f), new Vector3(0.5f, 1f, 0f), new Vector3(-0.5f, 1f, 0f),
            new Vector3(0f, 0f, -0.5f), new Vector3(0f, 0f, 0.5f), new Vector3(0f, 1f, 0.5f), new Vector3(0f, 1f, -0.5f),
        };
        m.uv = new[]
        {
            new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f),
        };
        m.colors = new[] { Color.white, Color.white, Color.white, Color.white,
                           Color.white, Color.white, Color.white, Color.white };
        m.triangles = new[] { 0, 2, 1, 0, 3, 2, 4, 6, 5, 4, 7, 6 };
        m.RecalculateNormals();
        m.RecalculateBounds();
        pillarMesh = m;
        return m;
    }

    /// <summary>建一根光柱（底边贴地），返回 renderer 供淡出用</summary>
    public static MeshRenderer CreatePillar(string name, Vector3 position, float width, float height, Material mat)
    {
        var go = new GameObject(name);
        go.transform.position = position;
        go.transform.rotation = Quaternion.identity;
        go.transform.localScale = new Vector3(width, height, width);

        var mf = go.AddComponent<MeshFilter>();
        mf.sharedMesh = PillarMesh();
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        return mr;
    }

    // ------------------------------------------------------------------ 程序化贴图
    // 这三张是运行时算出来的，不走资源包：
    //   · 冲击环要「细、锐、内侧带拖尾」—— 资源包那张柔光圆环放大后加上 Bloom 会糊成一坨白饼；
    //   · 星芒要「放射尖刺」，命中瞬间的爆闪靠它；
    //   · 环墙要「底亮顶透 + 竖向能量条纹」，把平面冲击波撑出体积感。
    static Texture2D shockRingTex, starburstTex, wallTex;

    /// <summary>冲击环的环心在贴图半径的 0.90 处。想让环的视觉半径 = R，四边形边长要取 2R / ShockRingCenter</summary>
    public const float ShockRingCenter = 0.90f;

    public static Texture2D ShockRing { get { if (shockRingTex == null) shockRingTex = BuildShockRing(256); return shockRingTex; } }
    public static Texture2D Starburst { get { if (starburstTex == null) starburstTex = BuildStarburst(256); return starburstTex; } }
    public static Texture2D Wall { get { if (wallTex == null) wallTex = BuildWall(128, 64); return wallTex; } }

    static Texture2D NewTex(int w, int h)
    {
        var t = new Texture2D(w, h, TextureFormat.RGBA32, false);
        t.wrapMode = TextureWrapMode.Clamp;
        t.filterMode = FilterMode.Bilinear;
        t.hideFlags = HideFlags.DontSave;
        return t;
    }

    static Texture2D BuildShockRing(int size)
    {
        var tex = NewTex(size, size);
        var px = new Color32[size * size];
        float half = size * 0.5f;
        bool soft = !ArenaArt.IsToon;              // 卡通风格走硬边色块
        float w = soft ? 0.030f : 0.050f;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f - half) / half;
                float dy = (y + 0.5f - half) / half;
                float r = Mathf.Sqrt(dx * dx + dy * dy);

                float d = (r - ShockRingCenter) / w;
                float core = soft ? Mathf.Exp(-d * d) : (Mathf.Abs(d) < 1f ? 1f : 0f);

                // 内侧拖尾：紧贴波前最亮，往圆心方向迅速衰减 —— 读起来是「一道波扫过去」而不是一个圈
                float tail = 0f;
                if (r < ShockRingCenter)
                {
                    float t = r / ShockRingCenter;
                    tail = (soft ? 0.28f : 0.22f) * t * t * t * t * t;
                }

                float a = r > 1f ? 0f : Mathf.Clamp01(core + tail);
                px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }

        tex.SetPixels32(px);
        tex.Apply();
        tex.name = "FxShockRing";
        return tex;
    }

    static Texture2D BuildStarburst(int size)
    {
        var tex = NewTex(size, size);
        var px = new Color32[size * size];
        float half = size * 0.5f;
        bool soft = !ArenaArt.IsToon;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f - half) / half;
                float dy = (y + 0.5f - half) / half;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float ang = Mathf.Atan2(dy, dx);

                float core = Mathf.Exp(-r * r * 16f) * 0.95f;      // 中心光核
                float rays = 0f;
                for (int i = 0; i < 8; i++)
                {
                    float dir = i * Mathf.PI * 0.25f;
                    float len = (i % 2 == 0) ? 0.98f : 0.58f;      // 长短交替，四长四短
                    float c = Mathf.Cos(ang - dir);
                    if (c <= 0f) continue;
                    float sharp = soft ? Mathf.Pow(c, 56f) : (c > 0.985f ? 1f : 0f);
                    float fall = Mathf.Clamp01(1f - r / len);
                    rays = Mathf.Max(rays, sharp * fall * fall);
                }

                float a = r > 1f ? 0f : Mathf.Clamp01(core + rays);
                px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }

        tex.SetPixels32(px);
        tex.Apply();
        tex.name = "FxStarburst";
        return tex;
    }

    static Texture2D BuildWall(int w, int h)
    {
        var tex = NewTex(w, h);
        var px = new Color32[w * h];
        bool soft = !ArenaArt.IsToon;

        for (int y = 0; y < h; y++)
        {
            float v = (y + 0.5f) / h;                              // 0 = 底
            float baseA = Mathf.Pow(1f - v, soft ? 1.7f : 1.0f);   // 底亮顶透
            float foot = Mathf.Clamp01(1f - v * 9f);               // 贴地一条亮线
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w;
                // 整数频率的条纹：u=0 与 u=1 取值相同，贴图 Clamp 也不怕接缝
                float streak = 0.72f + 0.28f * Mathf.Sin(u * Mathf.PI * 2f * 12f);
                float a = Mathf.Clamp01(baseA * streak + foot * 0.6f);
                px[y * w + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }

        tex.SetPixels32(px);
        tex.Apply();
        tex.name = "FxWall";
        return tex;
    }

    // ------------------------------------------------------------------ 冲击环墙 / 公告板
    static Mesh ringWallMesh, billboardMesh;

    /// <summary>无盖圆筒：直径 1、高 1、底边在 y=0，u 绕一圈、v 从底到顶</summary>
    public static Mesh RingWallMesh()
    {
        if (ringWallMesh != null) return ringWallMesh;

        const int seg = 48;
        var verts = new Vector3[(seg + 1) * 2];
        var uvs = new Vector2[(seg + 1) * 2];
        var cols = new Color[(seg + 1) * 2];
        var tris = new int[seg * 6];

        for (int i = 0; i <= seg; i++)
        {
            float a = (float)i / seg * Mathf.PI * 2f;
            float cx = Mathf.Cos(a) * 0.5f;
            float cz = Mathf.Sin(a) * 0.5f;
            verts[i * 2] = new Vector3(cx, 0f, cz);
            verts[i * 2 + 1] = new Vector3(cx, 1f, cz);
            uvs[i * 2] = new Vector2((float)i / seg, 0f);
            uvs[i * 2 + 1] = new Vector2((float)i / seg, 1f);
            cols[i * 2] = Color.white;
            cols[i * 2 + 1] = Color.white;
        }

        for (int i = 0; i < seg; i++)
        {
            int b = i * 2;
            tris[i * 6 + 0] = b;
            tris[i * 6 + 1] = b + 2;
            tris[i * 6 + 2] = b + 1;
            tris[i * 6 + 3] = b + 1;
            tris[i * 6 + 4] = b + 2;
            tris[i * 6 + 5] = b + 3;
        }

        var m = new Mesh { name = "FxRingWall", vertices = verts, uv = uvs, colors = cols, triangles = tris };
        m.RecalculateNormals();
        m.RecalculateBounds();
        ringWallMesh = m;
        return m;
    }

    /// <summary>建一圈贴地冲击环墙（竖着的波壁），返回 renderer 供淡出用</summary>
    public static MeshRenderer CreateRingWall(string name, Vector3 position, float diameter, float height, Material mat)
    {
        var go = new GameObject(name);
        go.transform.position = position + Vector3.up * 0.02f;
        go.transform.localScale = new Vector3(diameter, height, diameter);

        var mf = go.AddComponent<MeshFilter>();
        mf.sharedMesh = RingWallMesh();
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        return mr;
    }

    static Mesh BillboardMesh()
    {
        if (billboardMesh != null) return billboardMesh;

        var m = new Mesh();
        m.name = "FxBillboard";
        m.vertices = new[]
        {
            new Vector3(-0.5f, -0.5f, 0f),
            new Vector3(0.5f, -0.5f, 0f),
            new Vector3(0.5f, 0.5f, 0f),
            new Vector3(-0.5f, 0.5f, 0f),
        };
        m.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) };
        m.colors = new[] { Color.white, Color.white, Color.white, Color.white };
        m.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        m.RecalculateNormals();
        m.RecalculateBounds();
        billboardMesh = m;
        return m;
    }

    /// <summary>朝向相机的面片：命中爆闪这种发生在半空的东西不能贴地</summary>
    public static MeshRenderer CreateBillboard(string name, Vector3 position, float size, Material mat)
    {
        var go = new GameObject(name);
        go.transform.position = position;
        var cam = Camera.main;
        if (cam != null) go.transform.rotation = cam.transform.rotation;
        go.transform.localScale = new Vector3(size, size, size);

        var mf = go.AddComponent<MeshFilter>();
        mf.sharedMesh = BillboardMesh();
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        return mr;
    }

    // ------------------------------------------------------------------ 粒子
    public struct Burst
    {
        public Vector3 position;
        public Vector3 direction;
        public Texture2D texture;
        public Color color;
        public int count;
        public float lifeMin, lifeMax;
        public float speedMin, speedMax;
        public float sizeMin, sizeMax;
        public float gravity;
        public float radius;
        public float spreadDeg;
        public bool stretch;
        public float stretchLength;
        public bool additive;
        public float drag;
    }

    public static ParticleSystem Emit(Burst b)
    {
        var go = new GameObject("FxBurst");
        go.transform.position = b.position;

        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.loop = false;
        main.playOnAwake = false;
        main.duration = 0.2f;
        main.startLifetime = new ParticleSystem.MinMaxCurve(Mathf.Max(0.05f, b.lifeMin), Mathf.Max(b.lifeMin + 0.01f, b.lifeMax));
        main.startSpeed = new ParticleSystem.MinMaxCurve(b.speedMin, Mathf.Max(b.speedMin + 0.01f, b.speedMax));
        main.startSize = new ParticleSystem.MinMaxCurve(b.sizeMin, Mathf.Max(b.sizeMin + 0.01f, b.sizeMax));
        main.startColor = b.color;
        main.gravityModifier = b.gravity;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = Mathf.Max(16, b.count * 2);
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);

        var emission = ps.emission;
        emission.enabled = false;

        var shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = Mathf.Max(0.01f, b.radius);
        if (b.spreadDeg > 0.01f && b.direction.sqrMagnitude > 0.0001f)
        {
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = b.spreadDeg;
            shape.radiusThickness = 0.5f;
            go.transform.rotation = Quaternion.LookRotation(b.direction.normalized);
        }

        var col = ps.colorOverLifetime;
        col.enabled = true;
        var g = new Gradient();
        g.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.85f, 0.55f), new GradientAlphaKey(0f, 1f) });
        col.color = new ParticleSystem.MinMaxGradient(g);

        var sizeOverLife = ps.sizeOverLifetime;
        sizeOverLife.enabled = true;
        sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 1f, 1f, 0.25f));

        if (b.drag > 0f)
        {
            var limit = ps.limitVelocityOverLifetime;
            limit.enabled = true;
            limit.drag = b.drag;
            limit.multiplyDragByParticleSize = false;
        }

        var pr = go.GetComponent<ParticleSystemRenderer>();
        pr.renderMode = b.stretch ? ParticleSystemRenderMode.Stretch : ParticleSystemRenderMode.Billboard;
        if (b.stretch)
        {
            pr.velocityScale = Mathf.Max(0.02f, b.stretchLength);
            pr.lengthScale = 2f;
        }
        pr.sharedMaterial = b.additive ? Additive(b.texture) : AlphaBlend(b.texture);
        pr.shadowCastingMode = ShadowCastingMode.Off;
        pr.receiveShadows = false;
        pr.sortMode = ParticleSystemSortMode.Distance;

        ps.Play();
        ps.Emit(Mathf.Max(1, b.count));

        Object.Destroy(go, main.startLifetime.constantMax + 0.6f);
        return ps;
    }

    // ------------------------------------------------------------------ 定向喷射
    /// <summary>
    /// 按粒子逐个给速度的喷射器。
    ///
    /// 上面那个 Burst 只能「朝一个方向开锥形」，做不出「贴地向四周炸开」「抛物线喷溅」
    /// 「慢悠悠往上飘的余烬」这几种形态 —— 冲击感全靠这几层叠出来。
    /// 这里直接用 EmitParams 给每个粒子算位置和速度，方向完全可控。
    /// </summary>
    public struct Spray
    {
        public Vector3 position;
        public Texture2D texture;
        public bool additive;
        public int count;
        public float lifeMin, lifeMax;
        public float speedMin, speedMax;      // 初速度大小
        public float arcMin, arcMax;          // 发射仰角（度）：0 = 贴地水平飞，90 = 垂直向上
        public float sizeMin, sizeMax;
        public Color color;
        public float gravity;
        public float drag;
        public float spawnRadius;             // 出生圈半径（随机落在一圈上）
        public float spawnHeight;             // 出生高度随机上限
        public float grow;                    // 寿命末的尺寸倍数：<1 缩小，>1 膨胀（烟尘用）
        public float fadeStart;               // 0~1，从寿命的哪一段开始淡出
        public bool stretch;
        public float stretchLength;
    }

    public static ParticleSystem EmitSpray(Spray s)
    {
        var go = new GameObject("FxSpray");
        // 粒子系统放在世界原点、零旋转：EmitParams 的 position/velocity 无论按局部还是世界解释，结果都一样
        go.transform.position = Vector3.zero;
        go.transform.rotation = Quaternion.identity;

        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        float lifeMin = Mathf.Max(0.05f, s.lifeMin);
        float lifeMax = Mathf.Max(lifeMin + 0.01f, s.lifeMax);
        float sizeMin = Mathf.Max(0.005f, s.sizeMin);
        float sizeMax = Mathf.Max(sizeMin + 0.005f, s.sizeMax);

        var main = ps.main;
        main.loop = false;
        main.playOnAwake = false;
        main.duration = 0.2f;
        main.startLifetime = new ParticleSystem.MinMaxCurve(lifeMin, lifeMax);
        main.startSpeed = 0f;                 // 速度由 EmitParams 给
        main.startSize = new ParticleSystem.MinMaxCurve(sizeMin, sizeMax);
        main.startColor = s.color;
        main.gravityModifier = s.gravity;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = Mathf.Max(16, s.count + 8);
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);

        var emission = ps.emission;
        emission.enabled = false;

        var shape = ps.shape;
        shape.enabled = false;

        var col = ps.colorOverLifetime;
        col.enabled = true;
        var g = new Gradient();
        float fade = Mathf.Clamp(s.fadeStart, 0.05f, 0.95f);
        g.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, fade), new GradientAlphaKey(0f, 1f) });
        col.color = new ParticleSystem.MinMaxGradient(g);

        var sizeOverLife = ps.sizeOverLifetime;
        sizeOverLife.enabled = true;
        float grow = s.grow > 0.01f ? s.grow : 0.25f;
        sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 1f, 1f, grow));

        if (s.drag > 0f)
        {
            var limit = ps.limitVelocityOverLifetime;
            limit.enabled = true;
            limit.drag = s.drag;
            limit.multiplyDragByParticleSize = false;
        }

        var pr = go.GetComponent<ParticleSystemRenderer>();
        pr.renderMode = s.stretch ? ParticleSystemRenderMode.Stretch : ParticleSystemRenderMode.Billboard;
        if (s.stretch)
        {
            pr.velocityScale = Mathf.Max(0.02f, s.stretchLength);
            pr.lengthScale = 2f;
        }
        pr.sharedMaterial = s.additive ? Additive(s.texture) : AlphaBlend(s.texture);
        pr.shadowCastingMode = ShadowCastingMode.Off;
        pr.receiveShadows = false;
        pr.sortMode = ParticleSystemSortMode.Distance;

        ps.Play();

        int n = Mathf.Max(1, s.count);
        for (int i = 0; i < n; i++)
        {
            float ang = Random.Range(0f, Mathf.PI * 2f);
            Vector3 radial = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));

            float arc = Random.Range(s.arcMin, s.arcMax) * Mathf.Deg2Rad;
            float spd = Random.Range(s.speedMin, s.speedMax);

            var ep = new ParticleSystem.EmitParams();
            ep.position = s.position
                          + radial * (s.spawnRadius * Random.Range(0.55f, 1f))
                          + Vector3.up * Random.Range(0f, Mathf.Max(0f, s.spawnHeight));
            ep.velocity = radial * (Mathf.Cos(arc) * spd) + Vector3.up * (Mathf.Sin(arc) * spd);
            ep.startLifetime = Random.Range(lifeMin, lifeMax);
            ep.startSize = Random.Range(sizeMin, sizeMax);
            ep.startColor = s.color;
            ep.rotation = Random.Range(0f, 360f);
            ps.Emit(ep, 1);
        }

        Object.Destroy(go, lifeMax + 0.6f);
        return ps;
    }
}
