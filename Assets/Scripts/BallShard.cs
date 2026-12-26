using UnityEngine;

/// <summary>
/// 一颗碎片：纯视觉，无碰撞体、无刚体，位置和旋转由脚本自己积分。
/// 这样不会推动场上的球，也不受物理层设置影响。
/// </summary>
public class BallShard : MonoBehaviour
{
    public Vector3 velocity;
    public Vector3 spin;
    public float life = 1.2f;
    public float shrinkStart = 0.55f;
    [Tooltip("碎片落到这个高度就弹一下，模拟撞击地面")]
    public float groundY = 0f;

    Vector3 baseScale;
    float t;

    void Start()
    {
        baseScale = transform.localScale;
    }

    void Update()
    {
        float dt = Time.deltaTime;

        velocity += Physics.gravity * dt;
        transform.position += velocity * dt;
        transform.Rotate(spin * dt, Space.Self);

        if (transform.position.y < groundY && velocity.y < 0f)
        {
            Vector3 p = transform.position;
            p.y = groundY;
            transform.position = p;
            velocity = new Vector3(velocity.x * 0.6f, -velocity.y * 0.35f, velocity.z * 0.6f);
            spin *= 0.5f;
        }

        t += dt;
        if (t >= shrinkStart)
        {
            float k = Mathf.Clamp01((life - t) / Mathf.Max(0.01f, life - shrinkStart));
            transform.localScale = baseScale * k;
        }

        if (t >= life) Destroy(gameObject);
    }

    void OnDestroy()
    {
        var mr = GetComponent<MeshRenderer>();
        if (mr != null && mr.sharedMaterial != null) Destroy(mr.sharedMaterial);
    }
}
