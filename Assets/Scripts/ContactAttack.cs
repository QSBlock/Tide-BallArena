using UnityEngine;

/// <summary>
/// 碰撞攻击：两个球撞在一起时，按**三维相对速度**互相造成伤害并击退。
/// 挂到所有球上（玩家 + 敌人），这样"我撞它"和"它撞我"都成立。
///
/// 为什么单独抽一个组件：
///   之前这段逻辑写在 EnemyAI 里，结果是只有敌人会"打"碰撞，玩家撞上去只会自己被弹，
///   而且被 3 m/s 的速度门槛挡掉，低速碰撞完全没有反应。
///
/// 击退按"位移"而不是"力"来配：球是纯阻尼运动（每帧水平速度乘 1-drag·dt），
/// 位移≈初速/阻尼，所以 初速 = 目标位移 × 目标阻尼。改米数就能调强弱。
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(Health))]
public class ContactAttack : MonoBehaviour
{
    [Header("伤害（随三维相对速度）")]
    [Tooltip("最低相对速度下的保底伤害")]
    public float minContactDamage = 2f;
    [Tooltip("相对速度达到 fullSpeed 时的伤害")]
    public float maxContactDamage = 10f;
    [Tooltip("低于这个相对速度（m/s）视为静止挤压，不触发（但要低，否则轻碰完全没反应）")]
    public float minSpeed = 0.8f;
    [Tooltip("相对速度达到这个值就按满伤害、满击退")]
    public float fullSpeed = 12f;
    [Tooltip("同一对球两次碰撞攻击的最小间隔（秒）")]
    public float cooldown = 0.8f;

    [Header("击退（按位移计，不是力）")]
    public float minKnockbackDistance = 0.8f;
    public float maxKnockbackDistance = 2f;
    [Tooltip("总倍率，肉鸽叠 buff 改这个")]
    public float knockbackStrengthMul = 1f;
    [Tooltip("造成伤害的乘区（肉鸽强化会改这个）。1 = 原样")]
    public float damageMul = 1f;
    [Tooltip("被弹开的一方在这段时间内不施加自己的移动力。不给这个，击退会被它自己的加速度在 0.2 秒内吃掉，等于没有")]
    public float staggerTime = 0.22f;

    [Header("反馈")]
    public bool spawnBurst = true;
    public bool debugLog = true;

    Health health;
    float timer;

    void Awake()
    {
        health = GetComponent<Health>();
    }

    void Start()
    {
        WriteDiagnostic();
    }

    void Update()
    {
        if (timer > 0f) timer -= Time.deltaTime;
    }

    void OnCollisionEnter(Collision c) { TryAttack(c); }
    void OnCollisionStay(Collision c) { TryAttack(c); }

    void TryAttack(Collision c)
    {
        if (timer > 0f) return;
        if (health != null && health.currentHealth <= 0f) return;
        if (c.collider == null) return;

        Health other = c.collider.GetComponentInParent<Health>();
        if (other == null || other == health) return;
        if (other.currentHealth <= 0f) return;

        // 三维相对速度：从上方砸下来的速度几乎全在竖直轴上，只看水平会把"砸"当成"蹭"
        float relSpeed = c.relativeVelocity.magnitude;
        if (relSpeed < minSpeed) return;

        float t = Mathf.Clamp01(Mathf.InverseLerp(minSpeed, fullSpeed, relSpeed));

        // 伤害走 damageMul（肉鸽强化），并把攻击者传过去：击杀经验夺取要用
        float damage = Mathf.Lerp(minContactDamage, maxContactDamage, t) * Mathf.Max(0f, damageMul);
        other.TakeDamage(damage, gameObject);

        Rigidbody otherRb = c.collider.GetComponentInParent<Rigidbody>();
        if (otherRb != null) ApplyKnockback(otherRb, t);

        if (spawnBurst) Burst(c, other, t);

        timer = cooldown;
    }

    void ApplyKnockback(Rigidbody target, float t)
    {
        if (target == null) return;

        Vector3 dir = target.transform.position - transform.position;
        if (dir.sqrMagnitude < 0.0001f) dir = Vector3.up;
        dir.y = Mathf.Max(dir.y, 0.05f);
        dir = new Vector3(dir.x, dir.y * 0.35f, dir.z).normalized; // 主要水平推开，带一点上扬

        float distance = Mathf.Lerp(minKnockbackDistance, maxKnockbackDistance, t)
                         * Mathf.Max(0f, knockbackStrengthMul);
        float drag = EstimateDrag(target);
        float speed = distance * drag;

        // Δv = impulse / mass
        target.AddForce(dir * speed * target.mass, ForceMode.Impulse);

        // 让被弹的一方短暂失控，否则它自己的移动加速度会立刻把击退吃掉
        var pc = target.GetComponent<PlayerController>();
        if (pc != null) pc.ApplyStagger(staggerTime);

        var ai = target.GetComponent<EnemyAI>();
        if (ai != null) ai.ApplyStun(staggerTime);
    }

    void Burst(Collision c, Health other, float t)
    {
        Color col = other != null ? other.skinColor : Color.white;

        if (c.contactCount > 0)
        {
            ContactPoint cp = c.GetContact(0);
            ImpactBurst.Play(cp.point, cp.normal, col, t);
            Sfx.PlayImpact(cp.point, t);
            // 位置感知震屏：远处两只 AI 互撞不该晃玩家的镜头（见 CameraShake）
            CameraShake.ShakeAt(cp.point, 0.03f + 0.07f * t, 0.14f, 4f, 13f);
            MusicDirector.Pulse(0.15f + 0.35f * t);
        }
        else
        {
            Vector3 mid = other != null ? (transform.position + other.transform.position) * 0.5f : transform.position;
            ImpactBurst.Play(mid, Vector3.up, col, t);
            Sfx.PlayImpact(mid, t);
            CameraShake.ShakeAt(mid, 0.03f + 0.07f * t, 0.14f, 4f, 13f);
            MusicDirector.Pulse(0.15f + 0.35f * t);
        }
    }

    static float EstimateDrag(Rigidbody rb)
    {
        if (rb == null) return 1.2f;
        var ai = rb.GetComponent<EnemyAI>();
        if (ai != null) return Mathf.Max(0.01f, ai.moveDrag);
        var pc = rb.GetComponent<PlayerController>();
        if (pc != null) return Mathf.Max(0.01f, pc.moveDrag);
        return 1.2f;
    }

    void WriteDiagnostic()
    {
        if (!debugLog) return;
        try
        {
            string dir = System.IO.Path.Combine(Application.dataPath, "..", "Logs");
            System.IO.Directory.CreateDirectory(dir);
            string line = string.Format(
                "{0:HH:mm:ss} ContactAttack {1,-10} minSpeed={2} minDmg={3} kMin={4} kMax={5} stagger={6}\n",
                System.DateTime.Now, gameObject.name, minSpeed, minContactDamage,
                minKnockbackDistance, maxKnockbackDistance, staggerTime);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "contact_attack.txt"), line);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[ContactAttack] 写诊断失败：" + e.Message);
        }
    }
}
