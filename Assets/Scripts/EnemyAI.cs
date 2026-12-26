using UnityEngine;

/// <summary>
/// 球体对战 AI：追最近的其他球（玩家和敌人一律敌对），近身后起跳下砸。
/// 会在三种情况下主动躲避：冲击波正在扩散且尚未扫到自己、别人正在下砸。
/// 攻击冷却期间不贴脸，改为保持距离绕圈，等待下一轮。
/// </summary>
[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(SphereCollider))]
public class EnemyAI : MonoBehaviour
{
    [Header("目标")]
    [Tooltip("重新搜索最近目标的间隔（秒）")]
    public float retargetInterval = 0.5f;

    [Header("追击")]
    public float moveForce = 14f;
    public float maxSpeed = 7f;
    public float moveDrag = 1.5f;

    [Header("跳跃下砸")]
    [Tooltip("进入这个距离就开始起跳攻击（米）")]
    public float attackRange = 4f;
    public float jumpForce = 5.5f;
    [Tooltip("起跳后多久转入下砸（秒），越短越不会漂过头")]
    public float riseTime = 0.35f;
    public float slamSpeed = 16f;
    [Tooltip("两次下砸之间的冷却（秒）")]
    public float attackCooldown = 2.5f;

    [Header("躲避")]
    [Tooltip("威胁离自己多近开始闪避（米）")]
    public float threatRadius = 8f;
    [Tooltip("闪避时的加速度倍率")]
    public float dodgeSpeedMul = 1.8f;
    [Tooltip("一次闪避持续多久（秒）")]
    public float dodgeDuration = 0.4f;
    [Tooltip("威胁扫描间隔（秒），越小反应越快也越耗性能")]
    public float dodgeScanInterval = 0.1f;

    [Header("冷却期周旋")]
    [Tooltip("冷却时小于这个距离就后退")]
    public float kiteMin = 3.5f;
    [Tooltip("冷却时大于这个距离就拉近")]
    public float kiteMax = 10f;

    [Header("伤害")]
    [Tooltip("冲击波基础伤害")]
    public float slamDamage = 18f;

    [Tooltip("冲击波击退力")]
    public float knockbackForce = 8f;

    [Header("冲击波")]
    public float shockwaveRadius = 5f;
    public float shockwaveSpeed = 22f;
    [Range(0f, 1f)] public float shockwaveEdgeDamage = 0.3f;
    public float shockwaveFalloff = 1f;
    [Tooltip("垂直容差（米）：目标球心高出落点超过这个值就躲过。1 与玩家侧一致")]
    public float shockwaveHeightTolerance = 1f;

    [Header("虚空规避")]
    [Tooltip("前方多少米没地就转向")]
    public float voidProbeDistance = 5f;
    [Tooltip("探测球半径")]
    public float voidProbeRadius = 0.5f;
    [Tooltip("开：追人的时候会绕开地面缺口和正在预警的区块")]
    public bool avoidVoid = true;

    [Header("卡住脱困（没有寻路时的局部修补）")]
    [Tooltip("开：卡住时自动起跳翻越，并沿墙面侧滑绕行")]
    public bool autoUnstick = true;
    [Tooltip("判定窗口（秒）：每隔这么久看一次自己有没有挪动")]
    public float stuckWindow = 0.55f;
    [Tooltip("一个窗口内水平位移小于这个值（米）就算卡住")]
    public float stuckMinMove = 0.9f;
    [Tooltip("两次脱困动作的最小间隔（秒）")]
    public float unstickCooldown = 0.9f;
    [Tooltip("侧滑绕行持续时长（秒）")]
    public float wallFollowDuration = 0.8f;
    [Tooltip("前方多近有墙就开始绕（米）")]
    public float wallProbeDistance = 1.8f;
    [Tooltip("开：前方是墙就起跳翻过去（迷宫墙 1.3 m，用 wallJumpForce 起跳能过）")]
    public bool jumpOverWalls = true;
    [Tooltip("翻墙用的起跳速度（m/s）。6.4 的跳跃峰约 2.1 m，够越过 1.3 m 墙 + 0.5 m 球半径；攻击跳仍用 jumpForce")]
    public float wallJumpForce = 6.4f;
    [Tooltip("写 Logs/ai_nav.txt 记录脱困事件")]
    public bool debugNav = true;

    [Header("僵直")]
    public float recoverTime = 0.5f;
    [Tooltip("被冲击波打中后的僵直时间（秒）")]
    public float stunTime = 0.35f;

    private enum State { Chase, Rising, Slamming, Recover, Dodge }

    private Rigidbody rb;
    private SphereCollider col;
    private Health selfHealth;
    private Transform target;

    private State state = State.Chase;
    private float retargetTimer = 0f;
    private float stateTimer = 0f;
    private float cooldownTimer = 0f;
    private float stunTimer = 0f;
    private float scanTimer = 0f;
    private float slamStartY = 0f;

    private Vector3 dodgeDir = Vector3.forward;
    private float orbitSign = 1f;

    // 脱困状态
    private Vector3 stuckAnchor;
    private float stuckTimer = 0f;
    private float unstickTimer = 0f;      // 冷却
    private float wallFollowTimer = 0f;
    private float wallSide = 1f;
    private int stuckCount = 0;
    private int jumpOverCount = 0;

    public bool IsSlamming => state == State.Rising || state == State.Slamming;

    public float Radius
    {
        get
        {
            if (col == null) col = GetComponent<SphereCollider>();
            float s = Mathf.Max(transform.lossyScale.x, Mathf.Max(transform.lossyScale.y, transform.lossyScale.z));
            return col.radius * s;
        }
    }

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        col = GetComponent<SphereCollider>();
        selfHealth = GetComponent<Health>();

        rb.useGravity = true;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

        orbitSign = Random.value < 0.5f ? -1f : 1f;
        wallSide = Random.value < 0.5f ? -1f : 1f;
        stuckAnchor = transform.position;

        if (debugNav) LogNav(string.Format("挂载：autoUnstick={0} jumpOverWalls={1} 探测距离={2} m",
            autoUnstick, jumpOverWalls, wallProbeDistance));
    }

    void FixedUpdate()
    {
        float dt = Time.fixedDeltaTime;

        if (cooldownTimer > 0f) cooldownTimer -= dt;
        if (unstickTimer > 0f) unstickTimer -= dt;
        if (wallFollowTimer > 0f) wallFollowTimer -= dt;

        if (stunTimer > 0f)
        {
            stunTimer -= dt;
            return;
        }

        if (selfHealth != null && selfHealth.currentHealth <= 0f) return;

        retargetTimer -= dt;
        if (retargetTimer <= 0f)
        {
            retargetTimer = retargetInterval;
            target = FindNearestTarget();
        }

        scanTimer -= dt;
        if (scanTimer <= 0f)
        {
            scanTimer = dodgeScanInterval;
            ScanThreats();
        }

        switch (state)
        {
            case State.Chase: TickChase(dt); break;
            case State.Rising: TickRising(dt); break;
            case State.Slamming: TickSlamming(dt); break;
            case State.Recover: TickRecover(dt); break;
            case State.Dodge: TickDodge(dt); break;
        }

        TickStuck(dt);

        LimitHorizontalSpeed();
    }

    void TickChase(float dt)
    {
        if (target == null) return;

        Vector3 to = target.position - transform.position;
        to.y = 0f;
        float dist = to.magnitude;

        // 冷却期不贴脸，保持距离绕圈
        if (cooldownTimer > 0f)
        {
            Vector3 dir;
            if (dist < kiteMin) dir = -to.normalized;
            else if (dist > kiteMax) dir = to.normalized;
            else dir = Vector3.Cross(Vector3.up, to.normalized) * orbitSign;

            dir = Steer(dir);
            rb.AddForce(dir * moveForce * 0.8f, ForceMode.Acceleration);
            return;
        }

        if (dist > 0.01f)
        {
            Vector3 dir = Steer(to.normalized);
            rb.AddForce(dir * moveForce, ForceMode.Acceleration);
        }

        if (dist <= attackRange && IsGrounded())
        {
            Vector3 v = rb.linearVelocity;
            rb.linearVelocity = new Vector3(v.x, jumpForce, v.z);
            state = State.Rising;
            stateTimer = riseTime;
        }
    }

    void TickRising(float dt)
    {
        if (target != null)
        {
            Vector3 to = target.position - transform.position;
            to.y = 0f;
            if (to.sqrMagnitude > 0.01f)
                rb.AddForce(Steer(to.normalized) * moveForce * 0.6f, ForceMode.Acceleration);
        }

        stateTimer -= dt;
        if (stateTimer <= 0f)
        {
            slamStartY = transform.position.y;
            Vector3 v = rb.linearVelocity;
            rb.linearVelocity = new Vector3(v.x * 0.2f, -slamSpeed, v.z * 0.2f);
            state = State.Slamming;
        }
    }

    void TickSlamming(float dt)
    {
        // 下落途中继续朝目标贴，避免砸空
        if (target != null)
        {
            Vector3 to = target.position - transform.position;
            to.y = 0f;
            if (to.sqrMagnitude > 0.01f)
                rb.AddForce(Steer(to.normalized) * moveForce * 0.8f, ForceMode.Acceleration);
        }

        if (IsGrounded())
        {
            float fallHeight = Mathf.Max(0f, slamStartY - transform.position.y);
            float dmg = slamDamage * Mathf.Clamp01(fallHeight / 3f + 0.4f);

            Shockwave.Spawn(transform.position, transform, dmg, shockwaveRadius, shockwaveSpeed,
                            shockwaveEdgeDamage, shockwaveFalloff, knockbackForce, shockwaveHeightTolerance);

            rb.linearVelocity = Vector3.zero;
            cooldownTimer = attackCooldown;
            stateTimer = recoverTime;
            state = State.Recover;
        }
    }

    void TickRecover(float dt)
    {
        stateTimer -= dt;
        if (stateTimer <= 0f) state = State.Chase;
    }

    void TickDodge(float dt)
    {
        Vector3 dodgeMove = Steer(dodgeDir);
        rb.AddForce(dodgeMove * moveForce * dodgeSpeedMul, ForceMode.Acceleration);
        stateTimer -= dt;
        if (stateTimer <= 0f) state = State.Chase;
    }

    /// <summary>扫描威胁，发现就切到 Dodge</summary>
    void ScanThreats()
    {
        if (state == State.Dodge || state == State.Slamming) return;

        Vector3 me = transform.position;
        Vector3 bestDir = Vector3.zero;
        float bestScore = 0f;

        // 1) 正在扩散的冲击波：波前还没扫到自己才值得躲
        foreach (Shockwave sw in Shockwave.Active)
        {
            if (sw == null) continue;

            Vector3 d = me - sw.Center;
            d.y = 0f;
            float dist = d.magnitude;

            if (dist <= sw.CurrentRadius) continue;   // 已经中招
            if (dist > sw.MaxRadius) continue;        // 不在波及范围内

            float remain = sw.MaxRadius - sw.CurrentRadius;
            float score = 1f - Mathf.Clamp01((dist - sw.CurrentRadius) / Mathf.Max(0.01f, remain));
            if (score > bestScore)
            {
                bestScore = score;
                bestDir = d.sqrMagnitude < 0.0001f ? Vector3.forward : d.normalized;
            }
        }

        // 2) 附近有球正在下砸（玩家或其他敌人）
        var player = Object.FindFirstObjectByType<PlayerController>();
        if (player != null && player.IsSlamming)
            ConsiderSlamThreat(player.transform.position, me, ref bestScore, ref bestDir);

        foreach (EnemyAI ai in Object.FindObjectsByType<EnemyAI>(FindObjectsSortMode.None))
        {
            if (ai == null || ai == this) continue;
            if (!ai.IsSlamming) continue;
            ConsiderSlamThreat(ai.transform.position, me, ref bestScore, ref bestDir);
        }

        if (bestScore > 0f)
        {
            dodgeDir = bestDir;
            stateTimer = dodgeDuration;
            state = State.Dodge;
        }
    }

    void ConsiderSlamThreat(Vector3 threatPos, Vector3 me, ref float bestScore, ref Vector3 bestDir)
    {
        Vector3 d = me - threatPos;
        d.y = 0f;
        float dist = d.magnitude;
        if (dist > threatRadius) return;

        float score = 1f - Mathf.Clamp01(dist / threatRadius);
        if (score > bestScore)
        {
            bestScore = score;
            bestDir = d.sqrMagnitude < 0.0001f ? Vector3.forward : d.normalized;
        }
    }

    /// <summary>前方这块有没有地（顺便把「正在预警/已经塌了」的区块当成没有地）</summary>
    bool HasGroundAhead(Vector3 dir)
    {
        if (dir.sqrMagnitude < 0.0001f) return true;
        Vector3 d = dir.normalized;
        Vector3 origin = transform.position + d * voidProbeDistance + Vector3.up * 2f;

        if (Physics.SphereCast(origin, voidProbeRadius, Vector3.down, out RaycastHit hit,
                               8f, ~0, QueryTriggerInteraction.Ignore))
        {
            var chunk = hit.collider.GetComponentInParent<Chunk>();
            if (chunk != null && (chunk.IsWarning || !chunk.IsAlive)) return false;
            return true;
        }
        return false;
    }

    /// <summary>前方是虚空就左右找一条有地的方向，实在没有就掉头</summary>
    Vector3 AvoidVoid(Vector3 dir)
    {
        if (!avoidVoid || dir.sqrMagnitude < 0.0001f) return dir;
        if (HasGroundAhead(dir)) return dir;

        for (int i = 1; i <= 4; i++)
        {
            float ang = 35f * i;
            for (int sgn = 0; sgn < 2; sgn++)
            {
                Vector3 d = Quaternion.Euler(0f, sgn == 0 ? ang : -ang, 0f) * dir;
                if (HasGroundAhead(d)) return d;
            }
        }
        return -dir;
    }

    /// <summary>正前方有没有墙（不把地板/坡面/别的球算墙）</summary>
    bool WallAhead(Vector3 dir, out Vector3 normal)
    {
        normal = Vector3.up;
        if (dir.sqrMagnitude < 0.0001f) return false;

        Vector3 d = dir.normalized;
        float dist = Mathf.Max(0.8f, wallProbeDistance);
        Vector3 origin = transform.position + Vector3.up * 0.1f;

        if (!Physics.SphereCast(origin, Radius * 0.85f, d, out RaycastHit hit, dist, ~0, QueryTriggerInteraction.Ignore))
            return false;

        if (Mathf.Abs(hit.normal.y) > 0.5f) return false;              // 地板 / 台阶顶面
        if (hit.collider.GetComponentInParent<Health>() != null) return false;  // 别的球不是墙，别绕着它滑

        normal = hit.normal;
        return true;
    }

    /// <summary>这堵墙是不是高得跳不过去（在球心上方 1.7 m 再探一次）</summary>
    bool WallTall(Vector3 dir)
    {
        Vector3 d = dir.normalized;
        float dist = Mathf.Max(0.8f, wallProbeDistance);
        Vector3 origin = transform.position + Vector3.up * 1.7f;

        if (!Physics.SphereCast(origin, Radius * 0.8f, d, out RaycastHit hit, dist, ~0, QueryTriggerInteraction.Ignore))
            return false;   // 上方没东西 → 矮墙

        if (Mathf.Abs(hit.normal.y) > 0.5f) return false;
        if (hit.collider.GetComponentInParent<Health>() != null) return false;
        return true;
    }

    /// <summary>
    /// 把「想去哪」翻译成「实际往哪推」：先避虚空，再处理墙。
    /// 撞墙时沿墙切线侧滑；追击状态且贴地就顺手起跳翻过去（迷宫墙 1.3 m 能过）。
    /// 这样 AI 在迷宫区不会顶着墙一直卡着。
    /// </summary>
    Vector3 Steer(Vector3 dir)
    {
        Vector3 d = AvoidVoid(dir);
        if (!autoUnstick || d.sqrMagnitude < 0.0001f) return d;
        d.Normalize();

        if (!WallAhead(d, out Vector3 normal)) return d;

        Vector3 tangent = Vector3.Cross(Vector3.up, normal);
        if (tangent.sqrMagnitude < 0.0001f) return d;
        tangent.Normalize();

        // 脱困期间固定一侧，避免左右反复横跳；平时按"哪边更接近目标"选
        float side = wallFollowTimer > 0f ? wallSide : (Vector3.Dot(tangent, d) >= 0f ? 1f : -1f);
        Vector3 slide = (tangent * side * 0.9f + d * 0.15f).normalized;

        if (state == State.Chase && jumpOverWalls && IsGrounded() && unstickTimer <= 0f && !WallTall(d))
        {
            unstickTimer = unstickCooldown;
            jumpOverCount++;
            Vector3 v = rb.linearVelocity;
            rb.linearVelocity = new Vector3(v.x, wallJumpForce, v.z);
            LogNav("遇墙 → 起跳翻越（" + gameObject.name + " 累计 " + jumpOverCount + " 次）");
        }

        return slide;
    }

    /// <summary>窗口内几乎没挪动 = 卡住了：起跳 + 接下来一小段沿墙侧滑</summary>
    void TickStuck(float dt)
    {
        if (!autoUnstick || target == null) return;
        if (state == State.Rising || state == State.Slamming || state == State.Recover) return;

        stuckTimer += dt;
        if (stuckTimer < stuckWindow) return;

        float moved = FlatDistance(transform.position, stuckAnchor);
        stuckTimer = 0f;
        stuckAnchor = transform.position;

        if (moved >= stuckMinMove) return;
        if (!IsGrounded()) return;
        if (unstickTimer > 0f) return;

        unstickTimer = unstickCooldown;
        wallFollowTimer = wallFollowDuration;
        wallSide = Random.value < 0.5f ? -1f : 1f;
        stuckCount++;

        Vector3 v = rb.linearVelocity;
        rb.linearVelocity = new Vector3(v.x, wallJumpForce, v.z);

        LogNav(string.Format("卡住 → 起跳 + 侧滑（{0} 累计 {1} 次，位置 {2:F1},{3:F1}）",
            gameObject.name, stuckCount, transform.position.x, transform.position.z));
    }

    static float FlatDistance(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    void LogNav(string msg)
    {
        if (!debugNav) return;
        try
        {
            string dir = System.IO.Path.Combine(Application.dataPath, "..", "Logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "ai_nav.txt"),
                System.DateTime.Now.ToString("HH:mm:ss") + "  " + msg + "\n");
        }
        catch { }
    }

    void LimitHorizontalSpeed()
    {
        Vector3 v = rb.linearVelocity;
        Vector3 flat = new Vector3(v.x, 0f, v.z);
        flat *= Mathf.Clamp01(1f - moveDrag * Time.fixedDeltaTime);

        float cap = state == State.Dodge ? maxSpeed * 1.5f : maxSpeed;
        if (flat.magnitude > cap) flat = flat.normalized * cap;
        rb.linearVelocity = new Vector3(flat.x, v.y, flat.z);
    }

    bool IsGrounded()
    {
        return Physics.SphereCast(transform.position, Radius * 0.9f, Vector3.down, out RaycastHit _, 0.25f);
    }

    Transform FindNearestTarget()
    {
        Transform best = null;
        float bestDist = float.MaxValue;
        Vector3 me = transform.position;

        foreach (var h in Object.FindObjectsByType<Health>(FindObjectsSortMode.None))
        {
            if (h == null || h == selfHealth) continue;
            if (h.currentHealth <= 0f) continue;

            float d = Vector3.Distance(me, h.transform.position);
            if (d < bestDist)
            {
                bestDist = d;
                best = h.transform;
            }
        }
        return best;
    }


    /// <summary>被冲击波击退时调用，打断当前动作</summary>
    public void ApplyStun(float time)
    {
        stunTimer = Mathf.Max(stunTimer, time);
    }
}
