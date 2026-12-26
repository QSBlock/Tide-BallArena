using UnityEngine;

/// <summary>
/// 玩家球体控制器：平衡球式惯性移动 + 滞空跳跃 + 空中下砸(按高度计伤) + 地面冲刺。
/// 依赖：Rigidbody、SphereCollider；攻击目标需挂 Health。
/// </summary>
[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(SphereCollider))]
public class PlayerController : MonoBehaviour
{
    [Header("移动 / 惯性（平衡球式重手感）")]
    [Tooltip("水平加速度，越小启动越慢、球越沉")]
    public float moveForce = 16f;
    [Tooltip("水平最大速度")]
    public float maxSpeed = 11f;
    [Tooltip("水平阻尼，越小松手后滑得越远（惯性越强）")]
    public float moveDrag = 1.2f;

    [Header("跳跃 / 滞空")]
    public float jumpForce = 6f;
    [Tooltip("滞空时长（秒）")]
    public float hoverDuration = 0.5f;
    [Tooltip("滞空期间重力倍率，越小飘得越明显")]
    public float hoverGravityScale = 0.35f;

    [Header("下砸攻击（按高度计伤，y = a·x^n）")]
    public float slamSpeed = 15f;
    public float slamGravityScale = 3f;
    [Tooltip("满伤害值：下落高度达到 slamMaxFallHeight 时达到")]
    public float slamMaxDamage = 35f;
    [Tooltip("达到满伤害所需的下落高度（米）")]
    public float slamMaxFallHeight = 4.5f;
    [Tooltip("曲线指数：越大低高度惩罚越狠，2 = 平方")]
    public float damageExponent = 2f;
    [Tooltip("下砸落地后的僵直时间（秒），期间不能移动、跳跃、冲刺")]
    public float slamRecovery = 0.5f;

    [Header("冲击波（落点向外扩散）")]
    [Tooltip("冲击波最大半径（米）")]
    public float slamRadius = 4f;
    [Tooltip("波前扩散速度（米/秒），越大扩散越快")]
    public float slamExpandSpeed = 22f;
    [Tooltip("半径满处保留的伤害比例：0 = 边缘零伤害，1 = 不衰减")]
    [Range(0f, 1f)] public float slamEdgeDamage = 0.3f;
    [Tooltip("衰减曲线指数：越大中心区越厚，越小衰减越快")]
    public float slamFalloffExponent = 1f;
    public float knockbackForce = 12f;
    [Tooltip("垂直容差（米）：目标球心高出落点超过这个值就躲过。\n" +
             "1 = 跳起来能躲（玩家跳跃峰 3.5m），2m 高台上完全躲过")]
    public float slamHeightTolerance = 1f;

    [Header("冲刺（Shift，仅地面）")]
    public float dashSpeed = 25f;
    public float dashDuration = 0.18f;
    public float dashCooldown = 1f;

    [Header("地面检测")]
    public LayerMask groundMask = ~0;
    public float groundCheckDistance = 0.15f;

    [Header("肉鸽：伤害倍率")]
    [Tooltip("造成伤害的乘区（强化会改它）。作用在下砸冲击波的基础伤害上")]
    public float damageMul = 1f;

    private Rigidbody rb;
    private Health health;
    private bool dead = false;
    private float sphereRadius;
    private bool grounded = false;
    private bool hovering = false;
    private float hoverTimer = 0f;
    private bool slamming = false;
    private float slamStartY = 0f;
    private float recoverTimer = 0f;
    private bool recovering => recoverTimer > 0f;
    private float staggerTimer = 0f;

    /// <summary>正在下砸（AI 用来判断威胁）</summary>
    public bool IsSlamming => slamming;

    /// <summary>冲刺冷却剩余比例：1 = 刚用完，0 = 就绪</summary>
    public float DashCooldownNormalized
        => dashCooldown > 0.0001f ? Mathf.Clamp01(dashCooldownTimer / dashCooldown) : 0f;

    public bool DashReady => dashCooldownTimer <= 0f;
    public bool IsGrounded => grounded;

    private bool dashing = false;
    private float dashTimer = 0f;
    private float dashCooldownTimer = 0f;
    private Vector3 dashDir = Vector3.forward;

    /// <summary>当前皮肤色（特效取色用）：优先 Health 的 skinColor</summary>
    Color SkinColor
    {
        get
        {
            if (health == null) return new Color(0.93f, 0.94f, 0.98f);
            if (health.tintByHealth) return health.fullHealthColor;
            return health.useSkinColor ? health.skinColor : new Color(0.93f, 0.94f, 0.98f);
        }
    }

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        SphereCollider col = GetComponent<SphereCollider>();
        sphereRadius = col.radius * Mathf.Max(transform.lossyScale.x, transform.lossyScale.y, transform.lossyScale.z);

        rb.useGravity = false; // 重力手动管理，便于滞空/下砸调节
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        // 不冻结旋转，允许球滚动（平衡球手感）
    }

    void Start()
    {
        health = GetComponent<Health>();
        if (health != null) health.OnDeath += OnDeath;
    }

    void OnDestroy()
    {
        if (health != null) health.OnDeath -= OnDeath;
    }

    void OnDeath()
    {
        if (dead) return;
        dead = true;
        slamming = false;
        hovering = false;
        dashing = false;
        rb.linearVelocity = Vector3.zero;
        rb.isKinematic = true;

        Renderer rend = GetComponent<Renderer>();
        if (rend != null) rend.material.color = new Color(0.72f, 0.72f, 0.72f, 1f);
    }

    void Update()
    {
        if (dead) return;

        if (Input.GetKeyDown(KeyCode.Space) && !recovering)
        {
            if (grounded)
                Jump();
            else if (!slamming)
                Slam(); // 空中随时可下砸，不再限于滞空阶段
        }

        if (Input.GetKeyDown(KeyCode.LeftShift) && grounded && !dashing && !recovering && dashCooldownTimer <= 0f)
        {
            StartDash();
        }
    }

    void FixedUpdate()
    {
        if (dead) return;

        bool wasGrounded = grounded;
        grounded = CheckGrounded();

        if (slamming && grounded && !wasGrounded)
            SlamImpact();
        else if (grounded && !wasGrounded)
            SpeedFx.SoftLand(transform.position, Mathf.Clamp01(Mathf.Abs(rb.linearVelocity.y) / 12f), transform);

        if (hovering)
        {
            hoverTimer -= Time.fixedDeltaTime;
            if (hoverTimer <= 0f) hovering = false;
        }

        if (dashCooldownTimer > 0f) dashCooldownTimer -= Time.fixedDeltaTime;
        if (recoverTimer > 0f) recoverTimer -= Time.fixedDeltaTime;
        if (staggerTimer > 0f) staggerTimer -= Time.fixedDeltaTime;

        // 重力
        if (slamming)
            rb.AddForce(Physics.gravity * slamGravityScale, ForceMode.Acceleration);
        else
            rb.AddForce(Physics.gravity * (hovering ? hoverGravityScale : 1f), ForceMode.Acceleration);

        // 移动 / 冲刺
        if (dashing)
        {
            dashTimer -= Time.fixedDeltaTime;
            rb.linearVelocity = new Vector3(dashDir.x * dashSpeed, rb.linearVelocity.y, dashDir.z * dashSpeed);
            if (dashTimer <= 0f) dashing = false;
        }
        else if (!slamming && !recovering && staggerTimer <= 0f)
        {
            ApplyMovement();
        }
    }

    /// <summary>
    /// 被击退时调用：这段时间内不施加自己的移动力。
    /// 不给这个，玩家 16 m/s² 的加速度会在 0.15 秒内把碰撞击退吃掉，手感上等于没有。
    /// </summary>
    public void ApplyStagger(float time)
    {
        staggerTimer = Mathf.Max(staggerTimer, time);
        hovering = false;
    }

    void ApplyMovement()
    {
        Vector3 moveDir = GetMoveInputDirection();
        if (moveDir.sqrMagnitude > 0.01f)
            rb.AddForce(moveDir * moveForce, ForceMode.Acceleration);

        Vector3 vel = rb.linearVelocity;
        Vector3 flat = new Vector3(vel.x, 0f, vel.z);
        flat *= Mathf.Clamp01(1f - moveDrag * Time.fixedDeltaTime); // 只衰减水平，不影响垂直
        if (flat.magnitude > maxSpeed)
            flat = flat.normalized * maxSpeed;
        rb.linearVelocity = new Vector3(flat.x, vel.y, flat.z);
    }

    Vector3 GetMoveInputDirection()
    {
        float h = Input.GetAxisRaw("Horizontal");
        float v = Input.GetAxisRaw("Vertical");
        Vector3 input = new Vector3(h, 0f, v);
        if (input.sqrMagnitude > 1f) input.Normalize();

        Camera cam = Camera.main;
        Vector3 forward = Vector3.forward, right = Vector3.right;
        if (cam != null)
        {
            forward = cam.transform.forward; forward.y = 0f; forward.Normalize();
            right = cam.transform.right;   right.y = 0f; right.Normalize();
        }
        return forward * input.z + right * input.x;
    }

    void Jump()
    {
        rb.linearVelocity = new Vector3(rb.linearVelocity.x, jumpForce, rb.linearVelocity.z);
        hovering = true;
        hoverTimer = hoverDuration;
        slamming = false;

        SpeedFx.Jump(transform.position, SkinColor, 1f, transform);
        Sfx.PlayJump(transform.position, 0.6f);
    }

    void Slam()
    {
        hovering = false;
        slamming = true;
        slamStartY = transform.position.y; // 记录下砸起始高度
        rb.linearVelocity = new Vector3(rb.linearVelocity.x * 0.2f, -slamSpeed, rb.linearVelocity.z * 0.2f);

        SlamFx.PlaySlamStart(transform.position, SkinColor);
        Sfx.PlayJump(transform.position, 0.25f);
    }

    void SlamImpact()
    {
        slamming = false;
        rb.linearVelocity = Vector3.zero;

        // 按实际下落高度计算伤害：y = a·x^n，a = 满伤 / 满伤高度^n
        float fallHeight = Mathf.Max(0f, slamStartY - transform.position.y);
        float damage = 0f;
        if (slamMaxFallHeight > 0.0001f)
        {
            float a = slamMaxDamage / Mathf.Pow(slamMaxFallHeight, damageExponent);
            damage = a * Mathf.Pow(fallHeight, damageExponent);
        }
        damage = Mathf.Clamp(damage, 0f, slamMaxDamage);
        damage *= Mathf.Max(0f, damageMul);

        // 冲击波：波前从落点向外扩散，扫到目标才结算伤害，伤害按距离衰减
        Shockwave.Spawn(transform.position, transform, damage, slamRadius, slamExpandSpeed,
                        slamEdgeDamage, slamFalloffExponent, knockbackForce, slamHeightTolerance);

        // 落地僵直
        recoverTimer = slamRecovery;
        MusicDirector.Pulse(0.5f);
    }

    void StartDash()
    {
        dashing = true;
        dashTimer = dashDuration;
        dashCooldownTimer = dashCooldown;

        Vector3 dir = GetMoveInputDirection();
        if (dir.sqrMagnitude < 0.01f)
        {
            Camera cam = Camera.main;
            if (cam != null) { dir = cam.transform.forward; dir.y = 0f; dir.Normalize(); }
            else dir = Vector3.forward;
        }
        dashDir = dir.normalized;

        SpeedFx.Dash(transform, dashDir, SkinColor);
        Sfx.PlayDash(transform.position, 1f);
    }

    bool CheckGrounded()
    {
        return Physics.SphereCast(transform.position, sphereRadius * 0.9f, Vector3.down, out RaycastHit _, groundCheckDistance, groundMask);
    }

    // ------------------------------------------------------------------ 肉鸽：体型缩放

    /// <summary>当前球半径（米），随体型缩放更新</summary>
    public float BodyRadius => sphereRadius;

    /// <summary>
    /// 整球缩放（"大大大"这类强化）。视觉、碰撞体、地面检测半径一起变。
    /// 只缩 Mesh 会穿模，只缩 Collider 会有幽灵墙，所以直接改 transform.localScale 再刷新缓存。
    /// </summary>
    public void SetBodyScale(float scale)
    {
        scale = Mathf.Clamp(scale, 0.5f, 2.2f);
        transform.localScale = Vector3.one * scale;
        RefreshBodyRadius();
    }

    /// <summary>缩放后重算碰撞半径与地面检测距离（0.3×半径，和初始 0.5 m 球 / 0.15 m 检测一致）</summary>
    public void RefreshBodyRadius()
    {
        var col = GetComponent<SphereCollider>();
        if (col == null) return;

        float s = Mathf.Max(transform.lossyScale.x, Mathf.Max(transform.lossyScale.y, transform.lossyScale.z));
        sphereRadius = col.radius * s;
        groundCheckDistance = Mathf.Max(0.08f, sphereRadius * 0.3f);
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(1f, 0.2f, 0.2f, 0.4f);
        Gizmos.DrawWireSphere(transform.position, slamRadius);
    }
}
