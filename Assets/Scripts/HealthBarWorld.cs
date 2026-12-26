using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 敌人头顶血条（世界空间）。挂在血条 Canvas 上，自动跟随目标并朝向相机。
/// 需要一个 Filled(水平) 的 Image 作为填充条。
/// </summary>
public class HealthBarWorld : MonoBehaviour
{
    [Tooltip("跟随的球体（Transform）")]
    public Transform target;
    [Tooltip("目标的 Health 组件（留空会自动从 target 获取）")]
    public Health health;
    [Tooltip("血条填充 Image（Image Type = Filled, Horizontal）")]
    public Image fillImage;
    [Tooltip("相对目标头顶的偏移")]
    public Vector3 offset = new Vector3(0f, 1.6f, 0f);

    private Camera cam;

    void Start()
    {
        cam = Camera.main;
        if (health == null && target != null)
            health = target.GetComponent<Health>();

        if (health != null)
        {
            health.OnHealthChanged += Refresh;
            Refresh(health.currentHealth);
        }
    }

    void LateUpdate()
    {
        if (target == null)
        {
            Destroy(gameObject);
            return;
        }

        transform.position = target.position + offset;
        if (cam != null)
            transform.rotation = Quaternion.LookRotation(transform.position - cam.transform.position);
    }

    void Refresh(float current)
    {
        if (fillImage != null && health != null)
            fillImage.fillAmount = Mathf.Clamp01(current / health.maxHealth);
    }

    void OnDestroy()
    {
        if (health != null)
            health.OnHealthChanged -= Refresh;
    }
}
