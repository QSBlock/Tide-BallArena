using UnityEngine;
using UnityEngine.UI;

// 所有播报来自服务器 DIE。快照、断线、切换观战都不会另造击杀。
public sealed class CombatFeed : MonoBehaviour
{
    sealed class Row
    {
        public RectTransform root;
        public Text tag, body;
        public Image line;
        public CanvasGroup fade;
        public float born;
    }

    const int Capacity = 5;
    readonly Row[] rows = new Row[Capacity];
    Row personal;
    int count;
    static readonly Color Gold = new Color(1f,.81f,.35f);
    static readonly Color Aqua = new Color(.35f,.9f,1f);
    static readonly Color Coral = new Color(1f,.53f,.46f);

    public static CombatFeed Create(Transform canvas)
    {
        var root = new GameObject("CombatFeed", typeof(RectTransform), typeof(CombatFeed));
        var rt = (RectTransform)root.transform;
        rt.SetParent(canvas,false);
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = rt.offsetMax = Vector2.zero;
        return root.GetComponent<CombatFeed>();
    }

    Row MakeRow(bool banner)
    {
        var anchor = new Vector2(banner ? .5f : 0f, 1f);
        float height = banner ? 54 : 40;
        var bg = HudTheme.AddBackdrop(transform, banner ? "Personal" : "Elimination",
            new Vector2(360,height), Vector2.zero, anchor, new Color(.022f,.064f,.113f,.88f), 11);
        var row = new Row { root = bg.rectTransform, fade = bg.gameObject.AddComponent<CanvasGroup>() };
        row.fade.blocksRaycasts = false;
        row.line = HudTheme.AddBackdrop(bg.transform,"Stripe",new Vector2(4,height-14),
            new Vector2(6,0),new Vector2(0,.5f),Color.white,2);
        row.tag = UiKit.Label(bg.transform,"",banner ? 25 : 20,Color.white,TextAnchor.MiddleCenter);
        row.body = UiKit.Label(bg.transform,"",banner ? 24 : 20,Color.white,TextAnchor.MiddleLeft);
        foreach (var text in new[]{row.tag,row.body})
        {
            var rt = text.rectTransform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0,.5f);
            rt.sizeDelta = new Vector2(300,height);
        }
        row.tag.fontStyle = FontStyle.Bold;
        return row;
    }

    static void Fill(Row row, string tag, string text, Color color)
    {
        row.root.gameObject.SetActive(true);
        row.born = Time.unscaledTime;
        row.line.color = row.tag.color = color;
        row.tag.text = tag;
        row.body.text = text;
        float w = row.tag.preferredWidth + 20;
        row.tag.rectTransform.sizeDelta = new Vector2(w,row.root.sizeDelta.y);
        row.tag.rectTransform.anchoredPosition = new Vector2(10,0);
        row.body.rectTransform.anchoredPosition = new Vector2(12+w,0);
        row.root.sizeDelta = new Vector2(w+row.body.preferredWidth+31,row.root.sizeDelta.y);
        row.fade.alpha = 1;
    }

    public void Report(string victim, string killer, bool terrain, bool mine, bool died, float xp)
    {
        string tag = killer == null ? "坠落阵亡" : terrain ? "地形杀" : "击杀";
        string message = killer == null ? victim : killer + "  →  " + victim;
        Color color = died ? Coral : mine ? Gold : killer == null ? new Color(.75f,.82f,.9f) : Aqua;
        var row = count == Capacity ? rows[Capacity-1] : rows[count] ?? MakeRow(false);
        count = Mathf.Min(count+1, Capacity);
        for (int i=count-1; i>0; --i) rows[i]=rows[i-1];
        rows[0] = row;
        Fill(row, tag, message, color);
        if (mine || died)
        {
            if (personal == null) personal = MakeRow(true);
            string detail = died ? (killer == null ? "坠落 · 进入观战" : "被 " + killer + (terrain ? " 击落" : " 击杀"))
                                 : victim + (xp > 0 ? "    +" + Proto.Num(xp) + " 经验" : "");
            Fill(personal, died ? "你已阵亡" : terrain ? "地形杀" : "你击杀了", detail, color);
        }
        Refresh();
    }

    void Update() => Refresh();

    void Refresh()
    {
        for (int i=count-1; i>=0; i--)
        {
            var row = rows[i];
            float age = Time.unscaledTime-row.born;
            if (age >= 5.5f) { row.root.gameObject.SetActive(false); count--; continue; }
            row.fade.alpha = Mathf.Clamp01((5.5f-age)*2);
            row.root.anchoredPosition = new Vector2(14-30*Mathf.Pow(Mathf.Clamp01(1-age/.18f),2), -164-i*45);
        }
        if (personal == null || !personal.root.gameObject.activeSelf) return;
        float t = Time.unscaledTime-personal.born;
        personal.root.anchoredPosition = new Vector2(0,-116+12*Mathf.Clamp01(1-t/.2f));
        personal.fade.alpha = Mathf.Clamp01((2.5f-t)*2.5f);
        if (t >= 2.5f) personal.root.gameObject.SetActive(false);
    }
}
