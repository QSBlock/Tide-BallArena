using System.Collections.Generic;
using UnityEngine;

/// <summary>只预测经验珠的飞行。经验结算和吸收对象以服务器 ORB 事件为准。</summary>
public class OrbView : MonoBehaviour
{
    public int id;
    public bool big;

    Transform tr, collector;
    MeshRenderer surface;
    public Vector3 ServerPos { get; private set; }
    Vector3 visualPos, startPos, target, spread, desiredSpread;
    int slot;
    float phase, born, endStart, endSize, diameter;
    bool flying, absorbing, expiring;

    public static OrbView Spawn(Transform parent, int id, bool big, Vector3 position)
    {
        var go = new GameObject(big ? "NetOrb_Big" : "NetOrb");
        go.transform.SetParent(parent, false);
        var v = go.AddComponent<OrbView>();
        v.id = id;
        v.big = big;
        v.tr = go.transform;
        v.diameter = ExperienceArt.Diameter(big);
        v.ServerPos = v.visualPos = position;
        v.born = Time.time;
        v.phase = (id * .731f) % (2 * Mathf.PI);
        v.tr.position = position - Vector3.up * .5f;
        v.tr.localScale = Vector3.one * .001f;
        v.surface = ExperienceArt.Attach(go, big, v.phase);
        return v;
    }

    public void SetServerPos(Vector3 p, int index)
    {
        ServerPos = p;
        slot = index;
    }

    // 同一格重复刷新时将珠子分开显示，逻辑坐标和磁吸仍使用原位。
    public void Arrange(int count)
    {
        desiredSpread = Vector3.zero;
        if (count <= 1) return;
        float angle = slot * (Mathf.PI * 2f / count);
        float radius = count == 2 ? .325f : .4f;
        desiredSpread = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * radius;
        if (born == Time.time) spread = desiredSpread;
    }

    void SetFlight(bool active)
    {
        if (flying == active) return;
        flying = active;
        ExperienceArt.SetFlight(surface, phase, flying);
    }

    // 每帧沿上一帧的位置推演。离开吸附范围时向最新快照平滑回正。
    public void Step(float dt, List<Vector3> balls, List<float> pickupMuls,
                     float magnetRange, float pickupRadius)
    {
        if (absorbing || expiring) return;
        int best = -1;
        float nearest = float.MaxValue, range = 0f;
        bool picking = false;
        for (int i = 0; i < balls.Count; i++)
        {
            float mul = pickupMuls[i] > 0 ? pickupMuls[i] : 1f;
            float magnet = magnetRange * mul;
            float pickup = pickupRadius * mul;
            float d2 = (balls[i] - visualPos).sqrMagnitude;
            bool close = d2 <= pickup * pickup;
            if (!close && (picking || d2 > magnet * magnet)) continue;
            if (picking == close && d2 >= nearest) continue;
            best = i;
            nearest = d2;
            range = magnet;
            picking = close;
        }

        SetFlight(best >= 0);
        if (flying)
        {
            float d = Mathf.Sqrt(nearest);
            // 保留一点间距，等 ORB 确认后再飞进球内。
            float travel = Mathf.Min(26f, 8f + Mathf.Max(0f, range - d) * 4f) * dt;
            visualPos = Vector3.MoveTowards(visualPos, balls[best],
                Mathf.Min(travel, Mathf.Max(0f, d - .62f)));
        }
        else if (visualPos != ServerPos)
        {
            visualPos = Vector3.Lerp(visualPos, ServerPos, 1f - Mathf.Exp(-15f * dt));
        }

        float u = Mathf.Clamp01((Time.time - born) / .3f) - 1f;
        Vector3 offset = flying ? Vector3.zero : desiredSpread;
        if (spread != offset) spread = Vector3.MoveTowards(spread, offset, dt * 3.5f);
        tr.position = visualPos + spread + Vector3.up * (.5f * u * u * u);
        if (u < 0f || tr.localScale.x != diameter)
        {
            float pop = 1f + u * u * (2.4f * u + 1.4f);
            tr.localScale = Vector3.one * Mathf.Max(.001f, diameter * pop);
        }
    }

    public void Absorb(Transform eater, Vector3 fallback)
    {
        if (absorbing || expiring) return;
        absorbing = true;
        collector = eater;
        startPos = tr.position;
        target = fallback;
        endStart = Time.time;
        endSize = Mathf.Max(diameter * .5f, tr.localScale.x);
        SetFlight(true);
    }

    public void Expire()
    {
        if (absorbing || expiring) return;
        expiring = true;
        endStart = Time.time;
        endSize = tr.localScale.x;
    }

    // 收尾时客户端可能已经把本珠移出同步字典，必须独立播放完毕。
    void Update()
    {
        if (!absorbing && !expiring) return;
        float k = Mathf.Clamp01((Time.time - endStart) / (absorbing ? .16f : .20f));
        if (absorbing)
        {
            if (collector) target = collector.position + Vector3.up * .42f;
            tr.position = Vector3.Lerp(startPos, target, k * k) + Vector3.up * (1.24f * k * (1f - k));
        }
        tr.localScale = Vector3.one * Mathf.Max(.001f, endSize * (1f - k * k));
        if (k < 1f) return;
        if (absorbing) ExperienceArt.Collect(target, big);
        Destroy(gameObject);
    }
}
