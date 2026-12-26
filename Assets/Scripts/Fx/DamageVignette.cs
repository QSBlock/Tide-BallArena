using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 受伤 / 残血时的屏幕暗角：受击闪一下红光，血少时随心跳脉动。
/// 运行时自己建一个铺满屏幕的 Image（用 UiArt 生成的径向贴图），不依赖任何 UI 资源。
/// 挂在 HUD 画布下，绘制顺序压在最底层，不会盖住血条文字。
/// </summary>
public class DamageVignette : MonoBehaviour
{
    [Header("引用（留空自动找玩家）")]
    public Health playerHealth;

    [Header("受击闪红")]
    public Color flashColor = new Color(0.85f, 0.06f, 0.10f, 1f);
    public float flashAlpha = 0.55f;
    public float flashDecay = 2.6f;

    [Header("残血脉动")]
    [Tooltip("血量低于这个比例开始脉动")]
    public float lowHealthThreshold = 0.45f;
    public float pulseMinAlpha = 0.10f;
    public float pulseMaxAlpha = 0.34f;

    Image image;
    float flash;

    void Start()
    {
        if (playerHealth == null) playerHealth = FindPlayerHealth();
        Build();
        if (playerHealth != null) playerHealth.OnHealthChanged += OnHealthChanged;
    }

    void OnDestroy()
    {
        if (playerHealth != null) playerHealth.OnHealthChanged -= OnHealthChanged;
    }

    void Build()
    {
        var go = new GameObject("DamageVignette", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(transform, false);

        image = go.GetComponent<Image>();
        image.sprite = UiArt.Radial(256, 2.4f, true);
        image.color = new Color(flashColor.r, flashColor.g, flashColor.b, 0f);
        image.raycastTarget = false;

        var rt = image.rectTransform;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        rt.SetSiblingIndex(0);
    }

    void OnHealthChanged(float current)
    {
        flash = 1f;
    }

    void Update()
    {
        if (image == null) return;

        float alpha = 0f;
        if (flash > 0f)
        {
            flash = Mathf.Max(0f, flash - Time.deltaTime * flashDecay);
            alpha = flashAlpha * flash;
        }

        if (playerHealth != null && playerHealth.maxHealth > 0.001f && playerHealth.currentHealth > 0f)
        {
            float ratio = playerHealth.currentHealth / playerHealth.maxHealth;
            if (ratio < lowHealthThreshold)
            {
                float k = 1f - Mathf.InverseLerp(0f, lowHealthThreshold, ratio);
                // 心跳：两下快、一下慢
                float beat = Mathf.Max(0f, Mathf.Sin(Time.time * 4.6f)) ;
                float shaped = Mathf.Pow(beat, 6f);
                float pulse = Mathf.Lerp(pulseMinAlpha, pulseMaxAlpha, k) * (0.55f + 0.45f * shaped);
                alpha = Mathf.Max(alpha, pulse);
            }
        }

        var c = image.color;
        c.a = Mathf.Clamp01(alpha);
        image.color = c;
    }

    static Health FindPlayerHealth()
    {
        var all = Object.FindObjectsByType<Health>(FindObjectsSortMode.None);
        foreach (var h in all)
            if (h != null && h.isPlayer) return h;
        return null;
    }
}
