using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 小地图：底图是生成地图时烘出来的平面图（1 像素 = 1 米），
/// 上面叠一层「区块状态」覆盖图（16×16，1 像素 = 1 个区块），用来标出
/// 「下一次崩塌的区域」（预警中=红）和已塌掉的区块，再挂一个玩家圆点。
///
/// 注意：chunks 不能在 Setup 时一次性收集——生成 Demo 是编辑器行为，
/// 私有 List 不进序列化，Play 时会变成空。所以收在 Start 里做。
/// </summary>
public class Minimap : MonoBehaviour
{
    [Header("引用")]
    public RectTransform area;         // 小地图区域（正方形）
    public RawImage overlay;           // 区块状态覆盖层
    public Image playerDot;            // 玩家圆点
    public Transform player;
    public MapCollapse collapse;

    [Header("参数")]
    public float mapSize = 128f;
    public float refreshInterval = 0.15f;

    [Header("颜色")]
    public Color warningColor = new Color(1f, 0.30f, 0.22f, 0.85f);
    public Color collapsedColor = new Color(0f, 0f, 0f, 0.75f);

    [Tooltip("预警区块的闪烁速度（弧度/秒），0 = 不闪")]
    public float warningPulseSpeed = 9f;

    [Header("其他玩家（观战时的剩余玩家）")]
    [Tooltip("剩余玩家小图标的尺寸（比主圆点更小）")]
    public Vector2 otherDotSize = new Vector2(5f, 5f);

    Texture2D overlayTex;
    readonly List<Chunk> chunks = new List<Chunk>();
    readonly List<bool> collapsedMask = new List<bool>();   // 1 像素 = 1 区块，永久记录
    readonly List<Image> otherDots = new List<Image>();
    readonly List<Transform> otherTargets = new List<Transform>();
    readonly List<Color> otherColors = new List<Color>();
    float timer;
    Color32[] pixels;
    readonly Dictionary<int,Image> markers=new Dictionary<int,Image>();
    readonly Dictionary<int,float> cooldown=new Dictionary<int,float>();
    readonly Dictionary<int,Chunk> sites=new Dictionary<int,Chunk>();
    Text nearby;
    public void Claim(int index,int seconds) {cooldown[index]=Time.unscaledTime+seconds;}

    void BuildSites() {
        foreach(var img in markers.Values) if(img) Destroy(img.gameObject);
        markers.Clear();cooldown.Clear();sites.Clear();
        if(!area) return;
        foreach(var ch in chunks) {
            if(!ch.streamed || (ch.zone!='S' && ch.zone!='L')) continue;
            int index=ch.row*MapGenerator.Cols+ch.col;
            var icon=new GameObject("Shrine",typeof(RectTransform),typeof(CanvasRenderer),typeof(Image)).GetComponent<Image>();
            icon.transform.SetParent(area,false);
            icon.sprite=ch.zone=='S'?UiArt.Panel(32,6):UiArt.Ring(32,.36f);
            icon.transform.localRotation=Quaternion.Euler(0,0,45);
            var edge=icon.gameObject.AddComponent<Outline>();
            edge.effectColor=new Color(.04f,.11f,.18f,.95f);
            edge.effectDistance=new Vector2(1.3f,-1.3f);
            icon.raycastTarget=false;
            var rt=icon.rectTransform;
            rt.anchorMin=rt.anchorMax=new Vector2((ch.col+.5f)/MapGenerator.Cols,(ch.row+.5f)/MapGenerator.Rows);
            rt.anchoredPosition=Vector2.zero;
            markers[index]=icon;
            sites[index]=ch;
        }
        if(playerDot) {
            playerDot.sprite=UiArt.Dot();
            playerDot.transform.SetAsLastSibling();
            playerDot.color=Color.white;
            var outline=playerDot.GetComponent<Outline>() ?? playerDot.gameObject.AddComponent<Outline>();
            outline.effectColor=new Color(.07f,.15f,.21f,1);
            outline.effectDistance=new Vector2(2,-2);
        }
        if(!nearby && markers.Count>0) {
            nearby=UiKit.Label(area,"",17,Color.white,TextAnchor.MiddleRight,new Vector2(360,52));
            var rt=nearby.rectTransform;
            rt.anchorMin=rt.anchorMax=rt.pivot=new Vector2(1,0);
            rt.anchoredPosition=new Vector2(0,-54);
            HudTheme.OutlineText(nearby,2);
        }
    }
    static string SiteHint(bool sun)
    {
        var cfg = MatchFlow.Instance?.Config;
        var rewards = cfg?.shrines;
        string text = sun ? "日曜台 · 冷却刷新" : "月泉";
        if (rewards == null) return text;
        if (cfg.match?.xpEnabled == true && cfg.xp?.enabled == true && rewards.Xp(sun) > 0)
            text += "  经验 +" + Proto.Num(rewards.Xp(sun)) + (rewards.XpPercent(sun) ? "%" : "");
        if (rewards.Heal(sun) > 0)
            text += "  生命 +" + Proto.Num(rewards.Heal(sun)) + (rewards.HealPercent(sun) ? "%" : "");
        return text;
    }

    void RefreshSites() {
        if(!nearby) return;
        string hint="";
        float closest=19;
        foreach(var pair in markers) {
            int i=pair.Key;
            var icon=pair.Value;
            var c=sites[i];
            if(!c || !c.IsAlive || c.IsWarning) {icon.enabled=false;continue;}
            cooldown.TryGetValue(i,out var until);
            float left=until-Time.unscaledTime;
            bool sun=c.zone=='S';
            icon.enabled=true;
            icon.color=left>0?Color.gray:sun?new Color(1,.68f,.06f):new Color(.08f,1,.94f);
            icon.rectTransform.sizeDelta=Vector2.one*((sun?13:10)+(left>0?0:1.5f*Mathf.Sin(Time.unscaledTime*4)));
            if(!player) continue;
            float d=Vector3.Distance(c.transform.position,player.position);
            if(d>=closest)continue;
            closest=d;
            hint=SiteHint(sun)+"\n"+
                (left>0?Mathf.CeilToInt(left)+" 秒后恢复": "独占 1.5 秒    "+Mathf.RoundToInt(d)+" m");
        }
        nearby.text=hint;
    }

    void Start()
    {
        Bind();
    }

    /// <summary>
    /// 换地图后重绑：客户端按服务器 seed 重建地图时调用。
    /// 尺寸、区块列表、已塌掩码、覆盖层贴图、底图全部跟着换。
    /// </summary>
    public void Rebind()
    {
        if (collapse != null) collapse.OnChunkCollapsed -= HandleChunkCollapsed;
        if (overlayTex != null) Destroy(overlayTex);
        overlayTex = null;
        Bind();
    }

    void Bind()
    {
        if (!player)
        {
            var pc = Object.FindAnyObjectByType<PlayerController>();
            if (pc != null) player = pc.transform;
        }
        if (!collapse) collapse = MapCollapse.Instance;
        mapSize = MapGenerator.MapSize;

        chunks.Clear();
        foreach (var c in Object.FindObjectsByType<Chunk>(FindObjectsSortMode.None))
            if (c != null) chunks.Add(c);

        // 已塌区块靠事件记账：区块几秒后就被 Destroy，扫描时扫不到
        collapsedMask.Clear();
        for (int i = 0; i < MapGenerator.Cols * MapGenerator.Rows; i++) collapsedMask.Add(false);

        if (collapse == null) collapse = Object.FindAnyObjectByType<MapCollapse>();
        if (collapse != null)
        {
            collapse.OnChunkCollapsed += HandleChunkCollapsed;
            // 补记：订阅之前就已经塌掉的
            foreach (var c in chunks)
                if (c != null && !c.IsAlive) Mark(c.col, c.row);
        }

        BuildSites();
        BuildOverlay();
        RefreshBaseMap();
        RefreshOverlay();
        UpdatePlayerDot();
        UpdateOtherDots();
    }

    /// <summary>
    /// 设置小图标标记的玩家（观战时 = 除被观战者外的其他存活玩家）。
    /// 图标会复用，不会随 20 Hz 快照反复创建销毁。
    /// </summary>
    public void SetOtherMarkers(List<Transform> targets, List<Color> colors)
    {
        otherTargets.Clear();
        otherColors.Clear();
        int n = targets != null ? targets.Count : 0;
        for (int i = 0; i < n; i++)
        {
            otherTargets.Add(targets[i]);
            otherColors.Add(colors != null && i < colors.Count ? colors[i] : Color.white);
        }

        while (otherDots.Count < n) CreateOtherDot();
        for (int i = 0; i < otherDots.Count; i++)
        {
            var dot = otherDots[i];
            if (dot == null) continue;
            bool on = i < n && otherTargets[i] != null;
            if (dot.gameObject.activeSelf != on) dot.gameObject.SetActive(on);
            if (on)
            {
                var c = otherColors[i];
                c.a = 0.92f;
                dot.color = c;
            }
        }
        UpdateOtherDots();
    }

    void CreateOtherDot()
    {
        if (area == null) return;
        var go = new GameObject("OtherPlayerDot", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(area, false);
        var img = go.GetComponent<Image>();
        img.raycastTarget = false;
        img.sprite=UiArt.Dot();
        img.color = Color.white;
        var rt = img.rectTransform;
        rt.anchorMin = new Vector2(0.5f, 0.5f);
        rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = otherDotSize;
        otherDots.Add(img);
    }

    void UpdateOtherDots()
    {
        if (area == null) return;
        Rect r = area.rect;
        float half = mapSize * 0.5f;
        for (int i = 0; i < otherDots.Count; i++)
        {
            var dot = otherDots[i];
            if (dot == null || !dot.gameObject.activeSelf) continue;
            if (i >= otherTargets.Count || otherTargets[i] == null) continue;
            Vector3 w = otherTargets[i].position;
            float nx = Mathf.InverseLerp(-half, half, w.x);
            float nz = Mathf.InverseLerp(-half, half, w.z);
            dot.rectTransform.anchoredPosition = new Vector2((nx - 0.5f) * r.width, (nz - 0.5f) * r.height);
        }
    }

    /// <summary>底图（生成期烘出来的平面图）换成本次新建的那张</summary>
    void RefreshBaseMap()
    {
        if (area == null) return;
        var imgs = area.GetComponentsInChildren<RawImage>(true);
        foreach (var img in imgs)
        {
            if (img == null || img == overlay) continue;
            if (MapGenerator.LastPlanTexture != null) img.texture = MapGenerator.LastPlanTexture;
        }
    }

    void OnDestroy()
    {
        if(overlayTex)Destroy(overlayTex);
        if (collapse != null) collapse.OnChunkCollapsed -= HandleChunkCollapsed;
    }

    void HandleChunkCollapsed(Chunk c)
    {
        if (c == null) return;
        Mark(c.col, c.row);
        RefreshOverlay();
    }

    /// <summary>PvP：服务器说这块塌了，小地图直接涂黑</summary>
    public void MarkCollapsed(int col, int row)
    {
        Mark(col, row);
        timer=0;
    }

    void Mark(int col, int row)
    {
        if (col < 0 || row < 0 || col >= MapGenerator.Cols || row >= MapGenerator.Rows) return;
        collapsedMask[row * MapGenerator.Cols + col] = true;
    }

    void BuildOverlay()
    {
        overlayTex = new Texture2D(MapGenerator.Cols, MapGenerator.Rows, TextureFormat.RGBA32, false)
        {
            name = "MinimapOverlay",
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        ClearOverlay();
        if (overlay != null) overlay.texture = overlayTex;
    }

    void ClearOverlay()
    {
        var clear = new Color32[MapGenerator.Cols * MapGenerator.Rows];
        overlayTex.SetPixels32(clear);
        overlayTex.Apply();
    }

    void Update()
    {
        timer -= Time.deltaTime;
        if (timer <= 0f)
        {
            timer = refreshInterval;
            RefreshOverlay();
        }
        UpdatePlayerDot();
        UpdateOtherDots();
    }

    void RefreshOverlay()
    {
        if (overlayTex == null || overlayTex.width!=MapGenerator.Cols) return;

        // 全透明起步，然后按区块状态上色
        RefreshSites();
        if(pixels==null || pixels.Length!=collapsedMask.Count) pixels=new Color32[collapsedMask.Count];
        else System.Array.Clear(pixels,0,pixels.Length);
        var px=pixels;

        // 1) 已经塌过的：永久涂暗（靠 collapsedMask，不依赖区块对象还在不在）
        for (int i = 0; i < collapsedMask.Count; i++)
            if (collapsedMask[i]) px[i] = collapsedColor;

        // 2) 还没塌但活着的：扫预警。预警色按时间呼吸，塌之前会一直闪
        float pulse = warningPulseSpeed > 0f
            ? 0.55f + 0.45f * Mathf.Sin(Time.unscaledTime * warningPulseSpeed)
            : 1f;
        var warn = new Color(warningColor.r, warningColor.g, warningColor.b, warningColor.a * pulse);

        foreach (var c in chunks)
        {
            if (c == null || !c.IsAlive) continue;
            int col = Mathf.Clamp(c.col, 0, MapGenerator.Cols - 1);
            int row = Mathf.Clamp(c.row, 0, MapGenerator.Rows - 1);
            int idx = row * MapGenerator.Cols + col;
            if (px[idx].a < 0.5f && c.IsWarning) px[idx] = warn;
        }

        overlayTex.SetPixels32(px);
        overlayTex.Apply();
    }

    void UpdatePlayerDot()
    {
        if (playerDot == null || area == null || player == null) return;

        Vector3 w = player.position;
        float nx = Mathf.InverseLerp(-mapSize * 0.5f, mapSize * 0.5f, w.x);
        float nz = Mathf.InverseLerp(-mapSize * 0.5f, mapSize * 0.5f, w.z);

        Rect r = area.rect;
        playerDot.rectTransform.anchoredPosition = new Vector2((nx - 0.5f) * r.width, (nz - 0.5f) * r.height);
    }
}
