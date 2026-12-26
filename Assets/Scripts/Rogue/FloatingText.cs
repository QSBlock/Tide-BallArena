using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 屏幕飘字：把世界坐标投影到 HUD 画布上，一边上浮一边淡出。
/// 走 UGUI Text 而不是 TextMesh —— URP 下内置字体的 TextMesh 材质容易变成粉色方块。
/// 只在升级这类稀疏事件里用，不参与每帧战斗表现。
/// </summary>
public class FloatingText : MonoBehaviour
{
    RectTransform canvasRt;
    RectTransform self;
    Text label;
    Vector3 worldPos;
    Color baseColor;
    float life;
    float age;

    public static void Spawn(Vector3 worldPos, string text, Color color, float life = 0.9f)
    {
        var hud = Object.FindAnyObjectByType<PlayerHUD>();
        if (hud == null) return;

        var canvasRt = hud.transform as RectTransform;
        if (canvasRt == null) return;

        var go = new GameObject("FloatText", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        go.transform.SetParent(canvasRt, false);

        var t = go.GetComponent<Text>();
        t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        t.fontSize = 28;
        t.color = color;
        t.alignment = TextAnchor.MiddleCenter;
        t.raycastTarget = false;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.text = text;

        var rt = t.rectTransform;
        rt.sizeDelta = new Vector2(300f, 44f);

        var ft = go.AddComponent<FloatingText>();
        ft.canvasRt = canvasRt;
        ft.self = rt;
        ft.label = t;
        ft.worldPos = worldPos;
        ft.baseColor = color;
        ft.life = Mathf.Max(0.2f, life);
    }

    void Update()
    {
        age += Time.unscaledDeltaTime;
        float k = Mathf.Clamp01(age / life);

        Camera cam = Camera.main;
        if (cam == null || canvasRt == null) { Destroy(gameObject); return; }

        Vector2 screen = RectTransformUtility.WorldToScreenPoint(cam, worldPos);
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRt, screen, null, out Vector2 local))
            self.anchoredPosition = local + new Vector2(0f, 34f + 62f * k);

        Color c = baseColor;
        c.a = 1f - k * k;
        if (label != null)
        {
            label.color = c;
            label.fontSize = Mathf.RoundToInt(Mathf.Lerp(30f, 22f, k));
        }

        if (k >= 1f) Destroy(gameObject);
    }
}
