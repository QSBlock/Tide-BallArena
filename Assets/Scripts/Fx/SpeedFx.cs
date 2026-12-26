using System.Collections;
using UnityEngine;

/// <summary>
/// 移动相关特效：起跳尘、冲刺残影 + 气流、落地小烟。
/// 玩家和 AI 共用，颜色取球的皮肤色，所以视觉上能分清谁在动。
/// </summary>
public static class SpeedFx
{
    /// <summary>起跳：脚下一小圈尘 + 轻微圆环</summary>
    public static void Jump(Vector3 position, Color color, float strength01 = 1f, Transform ignore = null)
    {
        Vector3 ground = SlamFx.GroundPoint(position, ignore);
        strength01 = Mathf.Clamp01(strength01);

        VfxLibrary.Emit(new VfxLibrary.Burst
        {
            position = ground + Vector3.up * 0.12f,
            texture = VfxLibrary.Smoke,
            color = new Color(0.62f, 0.68f, 0.82f, 0.4f),
            count = 8,
            lifeMin = 0.28f,
            lifeMax = 0.55f,
            speedMin = 0.8f,
            speedMax = 2.2f,
            sizeMin = 0.7f,
            sizeMax = 1.5f,
            gravity = -0.02f,
            radius = 0.35f,
            spreadDeg = 70f,
            direction = Vector3.up,
            drag = 1.8f,
            additive = false
        });

        var ringMat = Tinted(VfxLibrary.Ring, true, color, 1.6f);
        var ring = VfxLibrary.CreateGroundDecal("FxJumpRing", ground, 0.4f, ringMat);
        FxRunner.ExpandFade(ring.gameObject, 0.4f, 2.2f * strength01 + 0.8f, 0.35f, 1.6f, 0f, 0.4f);
    }

    /// <summary>冲刺：残影（沿速度方向拖尾的球体副本）+ 拉伸火花</summary>
    public static void Dash(Transform source, Vector3 direction, Color color)
    {
        if (source == null) return;
        if (direction.sqrMagnitude < 0.0001f) direction = source.forward;

        var mf = source.GetComponent<MeshFilter>();
        if (mf != null && mf.sharedMesh != null)
        {
            for (int i = 0; i < 3; i++)
            {
                var go = new GameObject("FxDashGhost");
                go.transform.position = source.position - direction.normalized * (i * 0.55f);
                go.transform.rotation = source.rotation;
                go.transform.localScale = source.lossyScale * (1f - i * 0.10f);

                go.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;

                var mat = new Material(VfxLibrary.Additive(VfxLibrary.Glow));
                mat.SetColor("_Color", color);
                mat.SetFloat("_Intensity", 2.4f - i * 0.5f);
                mr.sharedMaterial = mat;

                FxRunner.Run(GhostRoutine(go, mr, 0.26f + i * 0.05f, 2.4f - i * 0.5f));
            }
        }

        VfxLibrary.Emit(new VfxLibrary.Burst
        {
            position = source.position,
            texture = VfxLibrary.Spark,
            color = VfxLibrary.Hdr(color, 2.6f),
            count = 16,
            lifeMin = 0.15f,
            lifeMax = 0.32f,
            speedMin = 5f,
            speedMax = 9f,
            sizeMin = 0.12f,
            sizeMax = 0.22f,
            gravity = 0f,
            radius = 0.3f,
            spreadDeg = 35f,
            direction = -direction.normalized,
            stretch = true,
            stretchLength = 0.06f,
            additive = true
        });
    }

    /// <summary>普通落地（非下砸）：一点点灰</summary>
    public static void SoftLand(Vector3 position, float strength01, Transform ignore = null)
    {
        strength01 = Mathf.Clamp01(strength01);
        if (strength01 < 0.15f) return;
        VfxLibrary.Emit(new VfxLibrary.Burst
        {
            position = SlamFx.GroundPoint(position, ignore) + Vector3.up * 0.1f,
            texture = VfxLibrary.Smoke,
            color = new Color(0.6f, 0.66f, 0.8f, 0.35f),
            count = Mathf.RoundToInt(4f + 6f * strength01),
            lifeMin = 0.3f,
            lifeMax = 0.6f,
            speedMin = 0.6f,
            speedMax = 1.8f,
            sizeMin = 0.6f,
            sizeMax = 1.2f,
            gravity = -0.02f,
            radius = 0.4f,
            spreadDeg = 80f,
            direction = Vector3.up,
            drag = 2f,
            additive = false
        });
        // 普通落地很轻，只在玩家脚边才震（见 CameraShake）
        CameraShake.ShakeAt(position, 0.03f + 0.05f * strength01, 0.15f, 3f, 9f);
    }

    static IEnumerator GhostRoutine(GameObject go, MeshRenderer mr, float duration, float intensity)
    {
        float t = 0f;
        var mpb = new MaterialPropertyBlock();
        while (t < duration && go != null)
        {
            t += Time.deltaTime;
            float k = Mathf.Clamp01(t / duration);
            mr.GetPropertyBlock(mpb);
            mpb.SetFloat("_Intensity", intensity * (1f - k) * (1f - k));
            mr.SetPropertyBlock(mpb);
            go.transform.localScale *= 1f + 0.6f * Time.deltaTime;
            yield return null;
        }
        if (go != null)
        {
            if (mr != null && mr.sharedMaterial != null) Object.Destroy(mr.sharedMaterial);
            Object.Destroy(go);
        }
    }

    static Material Tinted(Texture2D tex, bool additive, Color color, float intensity)
    {
        var src = additive ? VfxLibrary.Additive(tex) : VfxLibrary.AlphaBlend(tex);
        var m = new Material(src);
        m.SetColor("_Color", color);
        m.SetFloat("_Intensity", intensity);
        return m;
    }
}
