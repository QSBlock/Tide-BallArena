using UnityEngine;
using UnityEditor;

/// <summary>
/// 生成竞技场地形：方形地面 + 四角高台 + 斜坡 + 边界围墙。
/// 尺寸全部由下面的常量控制，改完重新点菜单即可。
/// 菜单：Tools → 生成竞技场地形
/// </summary>
public static class ArenaBuilder
{
    public const float GroundSize = 40f;        // 地面边长
    public const float WallHeight = 12f;        // 空气墙高度（不可见，只要够高挡住跳跃）
    public const float WallThickness = 1f;      // 碰撞体厚度
    public const float PlatformHeight = 2f;     // 高台高度（与冲击波垂直容差配套，见 Shockwave.heightTolerance 注释）
    public const float PlatformSize = 8f;       // 高台边长
    public const float PlatformCenter = 8.5f;   // 高台中心离场地中心的距离
    public const float RampLength = 7f;         // 斜坡水平投影长度
    public const float RampWidth = 4f;          // 斜坡宽度

    [MenuItem("Tools/生成竞技场地形")]
    public static void BuildArenaMenu()
    {
        BuildArena();
        Debug.Log("竞技场地形已生成：" + GroundSize + "m 见方，四角高台 " +
                  PlatformHeight + "m，斜坡 " + RampLength + "m。");
    }

    public static void BuildArena()
    {
        // 清理旧地形
        foreach (var go in Object.FindObjectsOfType<GameObject>())
        {
            if (go == null) continue;
            if (go.name.StartsWith("Arena_")) Object.DestroyImmediate(go);
        }

        GameObject root = new GameObject("Arena_Root");

        // 地面
        GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Cube);
        ground.name = "Arena_Ground";
        ground.transform.SetParent(root.transform, false);
        ground.transform.position = new Vector3(0f, -0.5f, 0f);
        ground.transform.localScale = new Vector3(GroundSize, 1f, GroundSize);

        // 四面空气墙：只有碰撞体、没有渲染，看不到但挡得住
        float half = GroundSize * 0.5f + WallThickness * 0.5f;
        float y = WallHeight * 0.5f;
        CreateInvisibleWall(root.transform, "Arena_Wall_N", new Vector3(0f, y, half),
                            new Vector3(GroundSize + WallThickness * 2f, WallHeight, WallThickness));
        CreateInvisibleWall(root.transform, "Arena_Wall_S", new Vector3(0f, y, -half),
                            new Vector3(GroundSize + WallThickness * 2f, WallHeight, WallThickness));
        CreateInvisibleWall(root.transform, "Arena_Wall_E", new Vector3(half, y, 0f),
                            new Vector3(WallThickness, WallHeight, GroundSize + WallThickness * 2f));
        CreateInvisibleWall(root.transform, "Arena_Wall_W", new Vector3(-half, y, 0f),
                            new Vector3(WallThickness, WallHeight, GroundSize + WallThickness * 2f));

        // 四角高台 + 朝外的斜坡
        float c = PlatformCenter;
        CreatePlatformWithRamp(root.transform, "NE", new Vector3(c, 0f, c), new Vector3(1f, 0f, 1f));
        CreatePlatformWithRamp(root.transform, "NW", new Vector3(-c, 0f, c), new Vector3(-1f, 0f, 1f));
        CreatePlatformWithRamp(root.transform, "SE", new Vector3(c, 0f, -c), new Vector3(1f, 0f, -1f));
        CreatePlatformWithRamp(root.transform, "SW", new Vector3(-c, 0f, -c), new Vector3(-1f, 0f, -1f));
    }

    static void CreatePlatformWithRamp(Transform parent, string tag, Vector3 center, Vector3 outDir)
    {
        Vector3 dir = outDir.normalized;

        // 高台：底面贴地，顶面在 PlatformHeight
        CreateBox(parent, "Arena_Platform_" + tag,
            new Vector3(center.x, PlatformHeight * 0.5f, center.z),
            new Vector3(PlatformSize, PlatformHeight, PlatformSize));

        // 斜坡：从高台外侧边沿延伸到地面
        Vector3 edge = new Vector3(center.x, PlatformHeight, center.z) + dir * (PlatformSize * 0.5f);
        Vector3 mid = edge + dir * (RampLength * 0.5f);
        float len = Mathf.Sqrt(RampLength * RampLength + PlatformHeight * PlatformHeight);
        float angle = Mathf.Atan2(PlatformHeight, RampLength) * Mathf.Rad2Deg;

        GameObject ramp = CreateBox(parent, "Arena_Ramp_" + tag,
            new Vector3(mid.x, PlatformHeight * 0.5f - 0.2f, mid.z),
            new Vector3(RampWidth, 0.4f, len));
        // 先让本地 +Z 指向朝外方向，再绕本地 X 轴倾斜，使外端下降到地面
        ramp.transform.rotation = Quaternion.LookRotation(dir) * Quaternion.Euler(angle, 0f, 0f);
    }

    static GameObject CreateBox(Transform parent, string name, Vector3 pos, Vector3 scale)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.position = pos;
        go.transform.localScale = scale;
        return go;
    }

    /// <summary>只有 BoxCollider、没有渲染的墙</summary>
    static GameObject CreateInvisibleWall(Transform parent, string name, Vector3 center, Vector3 size)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.position = center;
        BoxCollider bc = go.AddComponent<BoxCollider>();
        bc.size = size;
        return go;
    }
}
