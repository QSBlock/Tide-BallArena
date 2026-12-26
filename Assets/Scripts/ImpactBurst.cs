using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// 碰撞火花：运行时临时生成一个 ParticleSystem，炸一小把粒子后自毁。
/// 不需要任何预制体/贴图资源——点状贴图在代码里生成，材质静态缓存一份。
/// 颜色取被打那一方的皮肤色，强度决定粒子数量和速度。
/// </summary>
public static class ImpactBurst
{
    static Material burstMaterial;
    static Texture2D dotTexture;

    public static void Play(Vector3 point, Vector3 normal, Color color, float strength01)
    {
        strength01 = Mathf.Clamp01(strength01);

        int count = Mathf.RoundToInt(Mathf.Lerp(14f, 34f, strength01));
        float speedMax = 3.2f + 5.5f * strength01;
        float sizeMax = 0.16f + 0.16f * strength01;

        var go = new GameObject("ImpactBurst");
        go.transform.position = point;

        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.loop = false;
        main.playOnAwake = false;
        main.duration = 0.2f;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.28f, 0.55f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(1.8f, speedMax);
        main.startSize = new ParticleSystem.MinMaxCurve(0.12f, sizeMax);
        main.startColor = color;
        main.gravityModifier = 0.7f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 200;

        // 只靠 Emit 一次性喷，不用持续发射
        var emission = ps.emission;
        emission.enabled = false;

        var shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = 0.12f;

        // 淡出
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var g = new Gradient();
        g.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
        col.color = new ParticleSystem.MinMaxGradient(g);

        var pr = go.GetComponent<ParticleSystemRenderer>();
        pr.renderMode = ParticleSystemRenderMode.Billboard;
        pr.sharedMaterial = GetBurstMaterial();
        pr.shadowCastingMode = ShadowCastingMode.Off;
        pr.receiveShadows = false;

        ps.Play();
        ps.Emit(count);

        Object.Destroy(go, 1.1f);
    }

    static Material GetBurstMaterial()
    {
        if (burstMaterial != null) return burstMaterial;

        // Sprites/Default 是确定带 alpha 混合的，优先用它；
        // URP 的 Particles/Unlit 默认是不透明，容易出现白色方块
        Shader sh = Shader.Find("Sprites/Default");
        if (sh == null) sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (sh == null) sh = Shader.Find("Legacy Shaders/Particles/Additive");

        burstMaterial = new Material(sh);
        burstMaterial.name = "ImpactBurst (runtime)";

        var tex = GetDotTexture();
        if (tex != null)
        {
            if (burstMaterial.HasProperty("_BaseMap")) burstMaterial.SetTexture("_BaseMap", tex);
            if (burstMaterial.HasProperty("_MainTex")) burstMaterial.SetTexture("_MainTex", tex);
        }
        return burstMaterial;
    }

    /// <summary>64×64 的柔边圆点，程序生成，避免依赖任何贴图资源</summary>
    static Texture2D GetDotTexture()
    {
        if (dotTexture != null) return dotTexture;

        const int size = 64;
        dotTexture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        dotTexture.name = "ImpactDot (runtime)";
        dotTexture.wrapMode = TextureWrapMode.Clamp;
        dotTexture.filterMode = FilterMode.Bilinear;

        float half = size * 0.5f;
        var px = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f - half) / half;
                float dy = (y + 0.5f - half) / half;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Clamp01(1f - r);
                a = a * a;
                px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }
        dotTexture.SetPixels32(px);
        dotTexture.Apply();
        return dotTexture;
    }
}
