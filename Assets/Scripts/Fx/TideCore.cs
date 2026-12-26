using UnityEngine;

// Camera-facing marks remain readable while the sphere rolls beneath them.
public sealed class TideCore : MonoBehaviour
{
    Transform mark, spark, shade;
    float phase,burst;
    int style;
    Camera cam;
    public void Init(int id,Color tint)
    {
        style=id%4;
        phase=id*1.047f;
        var tex=RemoteAssets.Texture(new[]{"TideStar","TideEye","TideArc","TideSun"}[style]);
        if(!tex) {enabled=false;return;}
        var ground=VfxLibrary.CreateGroundDecal("Shadow",transform.position,1,VfxLibrary.AlphaBlend(VfxLibrary.Glow));
        var dark=new MaterialPropertyBlock();
        dark.SetColor("_Color",new Color(.10f,.06f,.18f,.68f));
        ground.SetPropertyBlock(dark);
        shade=ground.transform;
        shade.SetParent(transform,true);
        mark=Make(tex,"Sigil",Color.Lerp(tint,Color.white,.6f));
        spark=Make(RemoteAssets.Texture("TideStar")??tex,"Satellite",Color.white);
    }
    Transform Make(Texture2D tex,string label,Color tint) {
        var r=VfxLibrary.CreateBillboard(label,transform.position,1,VfxLibrary.Additive(tex));
        var props=new MaterialPropertyBlock();
        props.SetColor("_Color",tint);
        props.SetFloat("_Intensity",1.52f);
        r.SetPropertyBlock(props);
        r.transform.SetParent(transform,true);
        return r.transform;
    }
    public void Flash(){burst=1;}
    void LateUpdate() {
        if(!mark) return;
        if(!cam)cam=Camera.main;
        if(!cam)return;
        var eye=cam.transform;
        float dt=Time.deltaTime;
        phase+=dt*(1.5f+burst*5);
        burst=Mathf.MoveTowards(burst,0,dt*3.6f);
        float r=transform.lossyScale.x;
        Vector3 p=transform.position-eye.forward*(.505f*r);
        if(MapGenerator.LiveHeight!=null) {
            float h=MapGenerator.LiveHeight(transform.position);
            bool show=!float.IsNaN(h) && h<transform.position.y;
            if(shade.gameObject.activeSelf!=show)shade.gameObject.SetActive(show);
            if(show) {
                shade.position=new Vector3(transform.position.x,h+.016f,transform.position.z);
                shade.rotation=Quaternion.identity;
                shade.localScale=Vector3.one*Mathf.Clamp(2.6f-(transform.position.y-h)*.35f,.55f,2.4f);
            }
        }
        mark.position=p;
        mark.rotation=eye.rotation*Quaternion.Euler(0,0,style==1?4*Mathf.Sin(phase):phase*32);
        float size=(style==1?.83f:1.18f)+.055f*Mathf.Sin(phase*2)+burst*.25f;
        mark.localScale=new Vector3(size,style==1?size*Mathf.Clamp01(18*(1+Mathf.Sin(phase))+.09f):size,size);
        spark.position=p+r*(eye.right*Mathf.Cos(phase)*.62f+eye.up*Mathf.Sin(phase)*.43f);
        spark.rotation=eye.rotation;
        spark.localScale=Vector3.one*(.19f+.06f*Mathf.Sin(phase*4)+burst*.23f);
    }
}
