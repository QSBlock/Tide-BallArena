using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 地图区块：一块 ChunkSize × ChunkSize 的地形，所有子物体归它管。
/// 崩塌流程 = 预警（染红闪烁）→ 每个子物体自己加刚体掉下去 → 整块销毁。
///
/// 注意：不能只给 root 加 Rigidbody——子物体会跟着走，但不会各自翻落。
/// 所以崩塌时逐个给子物体上 Rigidbody。
/// </summary>
public class Chunk : MonoBehaviour
{
    public int col;
    public int row;
    public char zone;

    public Color baseColor = Color.gray;
    /// <summary>出生点（该区块内挑出的实体、平坦、周围 2 m 净空的格子中心，世界坐标）</summary>
    public Vector3 spawnHint;
    public bool IsAlive { get; private set; } = true;
    /// <summary>正在预警（马上要塌），AI 用来绕开</summary>
    public bool IsWarning { get; private set; }

    public bool streamed;
    public MeshRenderer surface;
    public Mesh geometry;
    MaterialPropertyBlock flash;
    void Tint(float amount)
    {
        if(!surface) return;
        if(flash==null) flash=new MaterialPropertyBlock();
        flash.SetColor("_BaseColor",Color.Lerp(Color.white,new Color(1,.13f,.07f),amount));
        surface.SetPropertyBlock(amount>0 ? flash : null);
    }
    public void ReleaseGeometry()
    {
        if(surface) Destroy(surface.gameObject);
        if(geometry) Destroy(geometry);
        surface=null;
        geometry=null;
    }
    void OnDestroy() { if(geometry) Destroy(geometry); }

    IEnumerator Sink() {
        float t=0;
        while(t<1.3f) {
            t+=Time.deltaTime;
            transform.position=MapGenerator.ChunkCenter(col,row)-Vector3.up*(4*t+9*t*t);
            transform.localRotation=Quaternion.Euler(24*t,0,12*t);
            yield return null;
        }
        Destroy(gameObject);
    }
    Material mat;
    readonly List<Renderer> renderers = new List<Renderer>();
    Coroutine warnRoutine;

    public void Init(int c, int r, char z, Material chunkMaterial)
    {
        col = c;
        row = r;
        zone = z;
        mat = chunkMaterial;
        if (mat != null) baseColor = mat.color;

        renderers.Clear();
        foreach (var mr in GetComponentsInChildren<MeshRenderer>(true))
            renderers.Add(mr);
    }

    /// <summary>崩塌预警：整块染红并闪烁，duration 秒后由 MapCollapse 调 Collapse</summary>
    public void Warn(float duration)
    {
        if (warnRoutine != null) StopCoroutine(warnRoutine);
        IsWarning = true;
        warnRoutine = StartCoroutine(WarnRoutine(duration));
    }

    IEnumerator WarnRoutine(float duration)
    {
        Color warn = new Color(1f, 0.28f, 0.22f);
        float t = 0f;
        while (t < duration)
        {
            t += Time.deltaTime;
            float k = Mathf.PingPong(t * 5f, 1f);
            if(streamed) Tint(.45f+.5f*k);
            else if (mat != null) mat.color = Color.Lerp(baseColor, warn, 0.15f + 0.55f * k);
            yield return null;
        }
        if(streamed) Tint(0);
        else if (mat != null) mat.color = baseColor;
        IsWarning = false;
    }

    /// <summary>真正掉下去：每个子物体自己碎落，过一会儿整块销毁</summary>
    public void Collapse(float fallTime, float dropSpeed)
    {
        if (!IsAlive) return;
        IsAlive = false;
        IsWarning = false;

        if (warnRoutine != null) { StopCoroutine(warnRoutine); warnRoutine = null; }
        if (mat != null) mat.color = new Color(0.80f, 0.22f, 0.20f);

        if(streamed) {
            if(!surface) { Destroy(gameObject); return; }
            Tint(.8f);
            CollapseFx.ChunkFalling(transform.position,ArenaArt.ZoneGlow(zone));
            StartCoroutine(Sink());
            return;
        }
        // 崩塌表现：尘柱 + 余烬 + 闪光（内部有节流，一批 20 块不会糊成一片）
        CollapseFx.ChunkFalling(transform.position, ArenaArt.ZoneGlow(zone));

        // 关掉所有碰撞体的触发，避免坠落过程中还把球顶起来
        foreach (var col in GetComponentsInChildren<Collider>())
        {
            var go = col.gameObject;
            var rb = go.GetComponent<Rigidbody>();
            if (rb == null) rb = go.AddComponent<Rigidbody>();
            rb.useGravity = true;
            rb.mass = 80f;
            rb.linearDamping = 0.2f;
            rb.angularDamping = 0.4f;
            rb.AddForce(Vector3.down * dropSpeed, ForceMode.VelocityChange);
            rb.AddTorque(new Vector3(
                Random.Range(-1.2f, 1.2f),
                Random.Range(-1.2f, 1.2f),
                Random.Range(-1.2f, 1.2f)), ForceMode.VelocityChange);
        }

        Destroy(gameObject, fallTime + 2f);
    }
}
