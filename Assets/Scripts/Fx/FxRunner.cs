using System.Collections;
using UnityEngine;

/// <summary>
/// 特效的协程宿主：淡出、扩张、衰减都需要逐帧推进，但特效本身是一次性对象，
/// 不该各自带一个 MonoBehaviour。统一挂在这个单例上跑，跑完自动销毁对象。
/// </summary>
public class FxRunner : MonoBehaviour
{
    static FxRunner inst;

    public static FxRunner Instance
    {
        get
        {
            if (inst != null) return inst;
            var existing = Object.FindAnyObjectByType<FxRunner>();
            if (existing != null) { inst = existing; return inst; }
            var go = new GameObject("FxRunner");
            inst = go.AddComponent<FxRunner>();
            return inst;
        }
    }

    void Update()
    {
        CameraShake.Tick(Time.unscaledDeltaTime);
    }

    public static Coroutine Run(IEnumerator routine)
    {
        if (routine == null) return null;
        var r = Instance;
        if (r == null || !r.isActiveAndEnabled) return null;
        return r.StartCoroutine(routine);
    }

    // ------------------------------------------------------------------ 常用动画
    /// <summary>延迟一小会儿再执行：冲击波的「回波环」要晚几帧出来，才有层次</summary>
    public static void Delay(float seconds, System.Action action)
    {
        if (action == null) return;
        Run(DelayRoutine(seconds, action));
    }

    static IEnumerator DelayRoutine(float seconds, System.Action action)
    {
        float t = 0f;
        while (t < seconds)
        {
            t += Time.deltaTime;
            yield return null;
        }
        action();
    }

    /// <summary>贴花：从小放大 + 强度衰减 + 淡出后销毁（spinYDeg 让贴花边扩边转，星芒用）</summary>
    public static void ExpandFade(GameObject go, float fromSize, float toSize, float duration,
        float intensityFrom, float intensityTo, float fadeStart01 = 0.55f, float spinYDeg = 0f)
    {
        if (go == null) return;
        Run(ExpandFadeRoutine(go, fromSize, toSize, duration, intensityFrom, intensityTo, fadeStart01, spinYDeg));
    }

    static IEnumerator ExpandFadeRoutine(GameObject go, float fromSize, float toSize, float duration,
        float intensityFrom, float intensityTo, float fadeStart01, float spinYDeg)
    {
        var mr = go.GetComponent<MeshRenderer>();
        MaterialPropertyBlock mpb = mr != null ? new MaterialPropertyBlock() : null;
        float t = 0f;
        Vector3 baseScale = go.transform.localScale;
        float scaleY = Mathf.Approximately(baseScale.y, 0f) ? 1f : baseScale.y;

        while (t < duration && go != null)
        {
            t += Time.deltaTime;
            float k = Mathf.Clamp01(t / Mathf.Max(0.01f, duration));
            float size = Mathf.Lerp(fromSize, toSize, Mathf.Sqrt(k));
            go.transform.localScale = new Vector3(size, scaleY, size);
            if (spinYDeg != 0f) go.transform.rotation = Quaternion.Euler(0f, spinYDeg * k, 0f);

            if (mr != null)
            {
                float fade = k < fadeStart01 ? 1f : 1f - Mathf.InverseLerp(fadeStart01, 1f, k);
                float inten = Mathf.Lerp(intensityFrom, intensityTo, k) * fade;
                mr.GetPropertyBlock(mpb);
                mpb.SetFloat("_Intensity", inten);
                mr.SetPropertyBlock(mpb);
            }
            yield return null;
        }

        if (go != null)
        {
            // 贴花材质是每次克隆的，销毁对象时一起回收，避免一局下来攒几百个材质
            if (mr != null && mr.sharedMaterial != null) Object.Destroy(mr.sharedMaterial);
            Object.Destroy(go);
        }
    }

    /// <summary>朝向相机的面片：等比放大 + 绕自身 Z 轴转 + 淡出（命中星芒用）</summary>
    public static void FlashBillboard(GameObject go, float fromSize, float toSize, float duration,
        float intensityFrom, float intensityTo, float fadeStart01 = 0.35f, float spinDeg = 0f)
    {
        if (go == null) return;
        Run(FlashBillboardRoutine(go, fromSize, toSize, duration, intensityFrom, intensityTo, fadeStart01, spinDeg));
    }

    static IEnumerator FlashBillboardRoutine(GameObject go, float fromSize, float toSize, float duration,
        float intensityFrom, float intensityTo, float fadeStart01, float spinDeg)
    {
        var mr = go.GetComponent<MeshRenderer>();
        MaterialPropertyBlock mpb = mr != null ? new MaterialPropertyBlock() : null;
        Quaternion baseRot = go.transform.rotation;
        float t = 0f;

        while (t < duration && go != null)
        {
            t += Time.deltaTime;
            float k = Mathf.Clamp01(t / Mathf.Max(0.01f, duration));
            float size = Mathf.Lerp(fromSize, toSize, Mathf.Sqrt(k));
            go.transform.localScale = new Vector3(size, size, size);
            if (spinDeg != 0f) go.transform.rotation = baseRot * Quaternion.Euler(0f, 0f, spinDeg * k);

            if (mr != null)
            {
                float fade = k < fadeStart01 ? 1f : 1f - Mathf.InverseLerp(fadeStart01, 1f, k);
                float inten = Mathf.Lerp(intensityFrom, intensityTo, k) * fade;
                mr.GetPropertyBlock(mpb);
                mpb.SetFloat("_Intensity", inten);
                mr.SetPropertyBlock(mpb);
            }
            yield return null;
        }

        if (go != null)
        {
            if (mr != null && mr.sharedMaterial != null) Object.Destroy(mr.sharedMaterial);
            Object.Destroy(go);
        }
    }

    /// <summary>
    /// 冲击环墙：直径先快后慢地扩，高度一路压扁，强度二次衰减。
    /// 平面贴花再怎么叠也只是「地上多了个圈」，竖着的波壁才撑得出体积感。
    /// </summary>
    public static void RingWallFade(GameObject go, float duration, float intensity,
                                     float diameterFrom, float diameterTo, float heightFrom, float heightTo)
    {
        if (go == null) return;
        Run(RingWallRoutine(go, duration, intensity, diameterFrom, diameterTo, heightFrom, heightTo));
    }

    static IEnumerator RingWallRoutine(GameObject go, float duration, float intensity,
                                        float diameterFrom, float diameterTo, float heightFrom, float heightTo)
    {
        var mr = go.GetComponent<MeshRenderer>();
        MaterialPropertyBlock mpb = mr != null ? new MaterialPropertyBlock() : null;
        float t = 0f;

        while (t < duration && go != null)
        {
            t += Time.deltaTime;
            float k = Mathf.Clamp01(t / Mathf.Max(0.01f, duration));
            float d = Mathf.Lerp(diameterFrom, diameterTo, Mathf.Sqrt(k));
            float h = Mathf.Lerp(heightFrom, heightTo, k);
            go.transform.localScale = new Vector3(d, h, d);

            if (mr != null)
            {
                mr.GetPropertyBlock(mpb);
                mpb.SetFloat("_Intensity", intensity * (1f - k) * (1f - k));
                mr.SetPropertyBlock(mpb);
            }
            yield return null;
        }

        if (go != null)
        {
            if (mr != null && mr.sharedMaterial != null) Object.Destroy(mr.sharedMaterial);
            Object.Destroy(go);
        }
    }

    /// <summary>
    /// 光柱：底边贴地、往上长，同时变细变暗，跑完销毁。
    /// 和 ExpandFade 分开是因为光柱要缩放的是 Y（高度），贴花缩放的是 XZ。
    /// </summary>
    public static void PillarFade(GameObject go, float duration, float intensityFrom,
                                  float widthFrom, float widthTo, float heightFrom, float heightTo)
    {
        if (go == null) return;
        Run(PillarRoutine(go, duration, intensityFrom, widthFrom, widthTo, heightFrom, heightTo));
    }

    static IEnumerator PillarRoutine(GameObject go, float duration, float intensityFrom,
                                     float widthFrom, float widthTo, float heightFrom, float heightTo)
    {
        var mr = go.GetComponent<MeshRenderer>();
        MaterialPropertyBlock mpb = mr != null ? new MaterialPropertyBlock() : null;
        float t = 0f;

        while (t < duration && go != null)
        {
            t += Time.deltaTime;
            float k = Mathf.Clamp01(t / Mathf.Max(0.01f, duration));
            float w = Mathf.Lerp(widthFrom, widthTo, k);
            float h = Mathf.Lerp(heightFrom, heightTo, Mathf.Sqrt(k));
            go.transform.localScale = new Vector3(w, h, w);

            if (mr != null)
            {
                mr.GetPropertyBlock(mpb);
                mpb.SetFloat("_Intensity", intensityFrom * (1f - k) * (1f - k));
                mr.SetPropertyBlock(mpb);
            }
            yield return null;
        }

        if (go != null)
        {
            if (mr != null && mr.sharedMaterial != null) Object.Destroy(mr.sharedMaterial);
            Object.Destroy(go);
        }
    }

    /// <summary>点光源闪光：强度指数衰减</summary>
    public static void FlashLight(Vector3 position, Color color, float intensity, float duration, float range)    {
        var go = new GameObject("FxFlash");
        go.transform.position = position;
        var l = go.AddComponent<Light>();
        l.type = LightType.Point;
        l.color = color;
        l.intensity = intensity;
        l.range = range;
        l.shadows = LightShadows.None;
        Run(FlashLightRoutine(go, l, intensity, duration));
    }

    static IEnumerator FlashLightRoutine(GameObject go, Light l, float intensity, float duration)
    {
        float t = 0f;
        while (t < duration && go != null && l != null)
        {
            t += Time.deltaTime;
            float k = Mathf.Clamp01(t / Mathf.Max(0.01f, duration));
            l.intensity = intensity * Mathf.Pow(1f - k, 2.2f);
            yield return null;
        }
        if (go != null) Object.Destroy(go);
    }
}
