using UnityEngine;
using UnityEngine.UI;

// Screen-space ribbon follows the camera projection, including during a dash or a jump.
public sealed class CardFlight : Graphic
{
    const float Flight = .31f, Burst = .41f;
    Transform ball;
    Camera eye;
    Text label;
    Vector2 source, destination;
    float born, age, radius;
    bool arrived;

    public void Play(RectTransform card, Transform player, Color tint, Text title)
    {
        raycastTarget = false;
        color = tint;
        ball = player;
        label = title;
        born = Time.unscaledTime;
        source = rectTransform.InverseTransformPoint(card.TransformPoint(card.rect.center));
        UpdatePose();
    }

    public void HideLabel() { if (label) label.enabled = false; }

    void LateUpdate()
    {
        age = Time.unscaledTime - born;
        if (!ball || !ball.gameObject.activeInHierarchy || age > 1.38f)
        {
            Destroy(gameObject);
            return;
        }
        UpdatePose();
    }

    void UpdatePose()
    {
        if (!eye) eye = Camera.main;
        if (!eye || !ball) return;
        var p = ball.position;
        var screen = eye.WorldToScreenPoint(p);
        if (screen.z <= 0) return;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, screen, null, out destination);
        float half = Mathf.Max(.3f, Mathf.Abs(ball.lossyScale.x) * .5f);
        var edge = eye.WorldToScreenPoint(p + eye.transform.right * half);
        radius = Mathf.Clamp((edge.x - screen.x) / canvas.scaleFactor, 24f, 110f);
        float elapsed = age - Flight;
        if (!arrived && elapsed >= 0f)
        {
            arrived = true;
            ball.GetComponent<TideCore>()?.Flash();
        }
        // Keep the name readable after pickup without covering the ball or intercepting input.
        float lift = Mathf.SmoothStep(0f, 1f, elapsed / .19f);
        label.rectTransform.anchoredPosition = elapsed < 0f
            ? source + Vector2.down * 57f
            : destination + Vector2.up * (radius + 74f + 22f * lift);
        var c = Color.Lerp(color, Color.white, .55f);
        c.a = elapsed < 0 ? Mathf.Clamp01(-elapsed * 13f) : Mathf.Clamp01((1.05f - elapsed) * 4f);
        label.color = c;
        SetVerticesDirty();
    }

    int V(VertexHelper mesh, Vector2 p, Color c, float alpha)
    {
        c.a = Mathf.Clamp01(alpha);
        mesh.AddVert(p, c, Vector2.zero);
        return mesh.currentVertCount - 1;
    }

    // A soft radial fan. Alternating tips make the travelling star and the smaller glints.
    void Glow(VertexHelper mesh, Vector2 p, float r, Color c, float alpha, bool star = false)
    {
        int middle = V(mesh,p,c,alpha);
        int steps = star ? 8 : 28;
        for (int j = 0; j <= steps; ++j)
        {
            float a = j * (Mathf.PI * 2 / steps);
            float size = star && (j & 1) == 1 ? r * .18f : r;
            int b = V(mesh,p + new Vector2(Mathf.Cos(a),Mathf.Sin(a))*size,c,star ? alpha*.52f : 0f);
            if (j > 0) mesh.AddTriangle(middle,b,b-1);
        }
    }

    Vector2 Curve(float u)
    {
        var d = destination - source;
        var bend = new Vector2(-d.y,d.x).normalized * (source.x < 0 ? 1f : -1f);
        return source + d*u + bend * (Mathf.Sin(u*Mathf.PI) * Mathf.Min(78f,d.magnitude*.26f));
    }

    void Ribbon(VertexHelper mesh, float head, float tail, float width, Color c)
    {
        for (int j=0; j<=24; ++j)
        {
            float f = j / 24f, u = Mathf.Lerp(tail,head,f);
            var tangent = (Curve(u+.002f)-Curve(u-.002f)).normalized;
            var offset = new Vector2(-tangent.y,tangent.x)*width*f;
            float alpha = Mathf.Sqrt(f) * Mathf.Clamp01((1f-tail)*2);
            int b = V(mesh, Curve(u)-offset,c,alpha);
            V(mesh, Curve(u)+offset,c,alpha);
            if (j==0) continue;
            mesh.AddTriangle(b-2,b-1,b);
            mesh.AddTriangle(b,b-1,b+1);
        }
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        float t = age/Flight, h = Mathf.Clamp01(t*t*.5f + .5f*t);
        float tail = t < 1f ? .34f*t*t*t : Mathf.Clamp01(.34f + (t-1f)*1.6f);
        if (tail < h)
        {
            Ribbon(mesh,h,tail,18f,color*.50f);
            Ribbon(mesh,h,tail,13f,color);
            Ribbon(mesh,h,tail,5f,Color.white);
            for(int i=0;i<8;i++)
            {
                float f = (i+1)/9f;
                var p = Curve(Mathf.Lerp(tail,h,f)) + new Vector2(Mathf.Sin(i*12f+t*6f),Mathf.Cos(i*7f))*19f;
                Glow(mesh,p,4+5*f,Color.white,(1-tail)*f,true);
            }
        }
        if (t < 1f)
        {
            Vector2 p = Curve(h);
            Glow(mesh,source,122,color,1-t);
            Glow(mesh,p,66,color,1);
            Glow(mesh,p,23,Color.white,1);
            Glow(mesh,p,32,Color.white,1,true);
            return;
        }
        float u = (age-Flight)/Burst;
        if (u >= 1f) return;
        float fade = 1-u, reach = 1-fade*fade*fade;
        Glow(mesh,destination,2.6f*radius,color,fade);
        Glow(mesh,destination,1.55f*radius,Color.white,fade*fade);
        float r = radius*(.72f + reach*1.08f);
        int previous = -1;
        for (int j=0;j<=64;j++)
        {
            float a = j*Mathf.PI/32f;
            var ray = new Vector2(Mathf.Cos(a),Mathf.Sin(a));
            int b = V(mesh,destination+ray*(r-10*fade),color,0);
            V(mesh,destination+ray*r,Color.Lerp(color,Color.white,.70f),fade);
            V(mesh,destination+ray*(r+6*fade),color,0);
            if (previous >= 0)
            {
                for (int i=0; i<2; ++i)
                {
                    mesh.AddTriangle(previous+i,previous+i+1,b+i);
                    mesh.AddTriangle(b+i,previous+i+1,b+i+1);
                }
            }
            previous = b;
            if (j==0) continue;
            if (j%8==0)
            {
                var p = destination + ray * (r + reach*(j%16==0?29:13));
                Glow(mesh,p,24*fade,color,fade);
                Glow(mesh,p,17*fade,Color.white,fade,true);
            }
        }
    }
}
