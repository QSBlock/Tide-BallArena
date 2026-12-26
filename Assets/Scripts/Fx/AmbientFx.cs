using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// 场景氛围粒子：空中缓慢漂浮的尘埃（冷色）+ 零星上升的余烬（暖色）。
/// 一整套两个 ParticleSystem，常驻不销毁，撑起"空中有东西"的密度感。
/// 关掉阴影、限制数量，1080p 下开销可以忽略。
/// </summary>
public class AmbientFx : MonoBehaviour
{
    [Header("尘埃")]
    public int dustCount = 260;
    public float area = 132f;
    public float height = 26f;
    public Color dustColor = new Color(0.55f, 0.78f, 1f, 0.5f);
    public float dustSize = 0.10f;

    [Header("余烬")]
    public int emberCount = 60;
    public Color emberColor = new Color(1f, 0.62f, 0.32f, 0.7f);
    public float emberSize = 0.07f;

    GameObject dustGo;
    GameObject emberGo;

    void Start()
    {
        BuildDust();
        BuildEmbers();
    }

    void BuildDust()
    {
        dustGo = new GameObject("Ambient_Dust");
        dustGo.transform.SetParent(transform, false);
        dustGo.transform.position = new Vector3(0f, height * 0.45f, 0f);

        var ps = dustGo.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.loop = true;
        main.playOnAwake = false;
        main.duration = 8f;
        main.startLifetime = new ParticleSystem.MinMaxCurve(14f, 24f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.05f, 0.35f);
        main.startSize = new ParticleSystem.MinMaxCurve(dustSize * 0.5f, dustSize * 1.6f);
        main.startColor = dustColor;
        main.gravityModifier = -0.004f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = dustCount + 20;

        var emission = ps.emission;
        emission.enabled = true;
        emission.rateOverTime = dustCount / 19f;

        var shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Box;
        shape.scale = new Vector3(area, height, area);

        var col = ps.colorOverLifetime;
        col.enabled = true;
        var g = new Gradient();
        g.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[]
            {
                new GradientAlphaKey(0f, 0f),
                new GradientAlphaKey(1f, 0.25f),
                new GradientAlphaKey(1f, 0.75f),
                new GradientAlphaKey(0f, 1f)
            });
        col.color = new ParticleSystem.MinMaxGradient(g);

        var noise = ps.noise;
        noise.enabled = true;
        noise.strength = 0.22f;
        noise.frequency = 0.22f;
        noise.scrollSpeed = 0.06f;

        var pr = dustGo.GetComponent<ParticleSystemRenderer>();
        pr.renderMode = ParticleSystemRenderMode.Billboard;
        pr.sharedMaterial = VfxLibrary.Additive(VfxLibrary.Glow);
        pr.shadowCastingMode = ShadowCastingMode.Off;
        pr.receiveShadows = false;
        pr.sortMode = ParticleSystemSortMode.None;

        ps.Play();
    }

    void BuildEmbers()
    {
        emberGo = new GameObject("Ambient_Embers");
        emberGo.transform.SetParent(transform, false);
        emberGo.transform.position = new Vector3(0f, 1.5f, 0f);

        var ps = emberGo.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.loop = true;
        main.playOnAwake = false;
        main.duration = 6f;
        main.startLifetime = new ParticleSystem.MinMaxCurve(5f, 9f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.2f, 0.7f);
        main.startSize = new ParticleSystem.MinMaxCurve(emberSize * 0.6f, emberSize * 1.8f);
        main.startColor = emberColor;
        main.gravityModifier = -0.02f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = emberCount + 20;

        var emission = ps.emission;
        emission.enabled = true;
        emission.rateOverTime = emberCount / 6.5f;

        var shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Box;
        shape.scale = new Vector3(area * 0.85f, 2.5f, area * 0.85f);

        var col = ps.colorOverLifetime;
        col.enabled = true;
        var g = new Gradient();
        g.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(new Color(1f, 0.5f, 0.2f), 1f) },
            new[]
            {
                new GradientAlphaKey(0f, 0f),
                new GradientAlphaKey(1f, 0.15f),
                new GradientAlphaKey(0.6f, 0.7f),
                new GradientAlphaKey(0f, 1f)
            });
        col.color = new ParticleSystem.MinMaxGradient(g);

        var noise = ps.noise;
        noise.enabled = true;
        noise.strength = 0.5f;
        noise.frequency = 0.35f;
        noise.scrollSpeed = 0.12f;

        var pr = emberGo.GetComponent<ParticleSystemRenderer>();
        pr.renderMode = ParticleSystemRenderMode.Billboard;
        pr.sharedMaterial = VfxLibrary.Additive(VfxLibrary.Glow);
        pr.shadowCastingMode = ShadowCastingMode.Off;
        pr.receiveShadows = false;

        ps.Play();
    }
}
