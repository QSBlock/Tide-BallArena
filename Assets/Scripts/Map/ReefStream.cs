using System;
using System.Collections.Generic;
using UnityEngine;

// The server owns collision. Only build graphics inside the camera neighbourhood.
[DefaultExecutionOrder(500)]
public class ReefStream : MonoBehaviour
{
    public Action<Vector3> sync;
    public Action release;
    Camera cam;
    void LateUpdate()
    {
        if(!cam) cam=Camera.main;
        if(!cam) return;
        var f=cam.transform.forward;
        var eye=cam.transform.position;
        sync?.Invoke(eye+f*(eye.y/Mathf.Max(.2f,-f.y)));
    }
    void OnDestroy() { release?.Invoke(); }
}

public static partial class MapGenerator
{
    public static System.Func<Vector3,float> LiveHeight;
    static List<Chunk> StreamGeometry(Grid grid,Transform parent,Func<int,int,char> zoneOf)
    {
        var root=new GameObject("Map_Root");
        root.transform.SetParent(parent,false);
        var list=new List<Chunk>(Cols*Rows);
        for(int r=0;r<Rows;r++)
        for(int c=0;c<Cols;c++) {
            var go=new GameObject("Tile");
            go.transform.SetParent(root.transform,false);
            go.transform.position=ChunkCenter(c,r);
            var ch=go.AddComponent<Chunk>();
            ch.streamed=true;
            ch.Init(c,r,zoneOf(c,r),null);
            list.Add(ch);
        }
        var stream=root.AddComponent<ReefStream>();
        var builder=new ReefMesh(grid);
        var active=new List<Chunk>();
        int prevX=-100,prevZ=-100;
        bool ready=false;
        stream.sync=point=>{
            int x=Mathf.FloorToInt((point.x+MapSize/2)/8);
            int z=Mathf.FloorToInt((point.z+MapSize/2)/8);
            if(x==prevX && z==prevZ && ready) return;
            prevX=x; prevZ=z;
            for(int i=active.Count-1;i>=0;i--) {
                var ch=active[i];
                if(!ch || !ch.IsAlive) {active.RemoveAt(i); continue;}
                if(Math.Abs(ch.col-x)>7 || Math.Abs(ch.row-z)>7) {
                    ch.ReleaseGeometry();
                    active.RemoveAt(i);
                }
            }
            ready=false;
            int budget=8;
            for(int ring=0;ring<=6;ring++)
            for(int j=-ring;j<=ring;j++)
            for(int i=-ring;i<=ring;i++) {
                if(Math.Max(Math.Abs(i),Math.Abs(j))!=ring || x+i<0 || x+i>=Cols || z+j<0 || z+j>=Rows) continue;
                var ch=list[(z+j)*Cols+x+i];
                if(!ch || !ch.IsAlive || ch.surface) continue;
                if(ring>3 && --budget<0) return;
                builder.Build(ch);
                active.Add(ch);
            }
            ready=true;
        };
        LiveHeight=point=>{
            int x=Mathf.FloorToInt(point.x+MapSize/2),z=Mathf.FloorToInt(point.z+MapSize/2);
            if(x<0||x>=Cells||z<0||z>=Cells)return float.NaN;
            var tile=list[z/8*Cols+x/8];
            if(!tile || !tile.IsAlive)return float.NaN;
            return grid.h[x,z]+(grid.wall[x,z]?1.3f:grid.pillar[x,z]);
        };
        var query=LiveHeight;
        stream.release=()=>{if(LiveHeight==query) LiveHeight=null;builder.Dispose();};
        return list;
    }

    sealed class ReefMesh
    {
        readonly Grid g;
        readonly Dictionary<string,Material> cache=new Dictionary<string,Material>();
        readonly List<Vector3> vertices=new List<Vector3>(4096);
        readonly List<Vector2> uv=new List<Vector2>(4096);
        readonly Dictionary<string,List<int>> indices=new Dictionary<string,List<int>>();
        readonly List<Material> slots=new List<Material>();
        readonly Vector3[] poly=new Vector3[8];
        int n;
        readonly bool garden=RemoteAssets.Texture("TideStar")!=null;
        // Small folded blades share the terrain mesh and never affect collision.
        void Tuft(Vector3 p,int seed)
        {
            var leaves=Surface('G',0);
            for(int k=0;k<7;k++) {
                float angle=seed%37+k*2.4f;
                var dir=new Vector3(Mathf.Sin(angle),0,Mathf.Cos(angle));
                var width=new Vector3(dir.z,0,-dir.x)*.058f;
                float h=.21f+.28f*((seed+k*19)%23)/23;
                // Separate front and back vertices so normals cannot cancel during baking.
                for(int sign=-1;sign<=1;sign+=2) {
                    int v=vertices.Count;
                    Vertex(p-width*sign,Vector2.zero);
                    Vertex(p+dir*.09f+Vector3.up*h*.63f-width*sign*.78f,Vector2.up);
                    Vertex(p+width*sign,Vector2.right);
                    Vertex(p+dir*.09f+Vector3.up*h*.63f+width*sign*.78f,Vector2.one);
                    Vertex(p+dir*(.22f+.025f*k)+Vector3.up*h,new Vector2(.5f,1));
                    leaves.Add(v);leaves.Add(v+1);leaves.Add(v+2);
                    leaves.Add(v+2);leaves.Add(v+1);leaves.Add(v+3);
                    leaves.Add(v+1);leaves.Add(v+4);leaves.Add(v+3);
                }
            }
        }
        public ReefMesh(Grid grid) {g=grid;}
        public void Dispose(){foreach(var m in cache.Values) UnityEngine.Object.Destroy(m);}
        List<int> Surface(char zone,int variant)
        {
            string key=zone.ToString()+variant;
            if(indices.TryGetValue(key,out var result)) return result;
            var mat=ArenaArt.MakeZoneMaterial(Shader.Find("Universal Render Pipeline/Lit"),zone);
            var tex=RemoteAssets.Texture("Terrain_"+key) ?? RemoteAssets.Texture("Terrain_"+zone+"0");
            if(tex && mat.HasProperty("_BaseMap")) {
                mat.SetTexture("_BaseMap",tex);
                mat.SetColor("_BaseColor",Color.white);
                if(mat.HasProperty("_OutlineWidth")) mat.SetFloat("_OutlineWidth",0);
                if(mat.HasProperty("_ShadowSoftness")) mat.SetFloat("_ShadowSoftness",.28f);
            }
            if(zone=='G') {
                mat.SetColor("_BaseColor",new Color(.31f,.62f,.45f));
                if(mat.HasProperty("_OutlineWidth"))mat.SetFloat("_OutlineWidth",0);
            }
            cache.Add(key,mat);
            indices.Add(key,result=new List<int>(600));
            return result;
        }
        void Vertex(Vector3 p,Vector2 tex) {vertices.Add(p);uv.Add(tex);}
        void Corner(float x,float y,float z,int dx,int dz,bool cut)
        {
            var p=new Vector3(x,y,z);
            if(!cut) { poly[n++]=p; return; }
            var a=p+Vector3.right*(dx*.4f);
            var b=p+Vector3.forward*(dz*.4f);
            poly[n++]=dx==dz ? a : b;
            poly[n++]=dx==dz ? b : a;
        }
        bool Hole(int x,int z) => x<0 || x>=Cells || z<0 || z>=Cells || float.IsNaN(g.h[x,z]);
        public void Build(Chunk ch)
        {
            vertices.Clear(); uv.Clear(); slots.Clear();
            foreach(var t in indices.Values)t.Clear();
            var side=Surface('W',0);
            for(int j=0;j<8;j++)
            for(int i=0;i<8;i++) {
                int x=ch.col*8+i,z=ch.row*8+j;
                if(Hole(x,z)) continue;
                float h=g.h[x,z], top=h+(g.wall[x,z]?1.3f:g.pillar[x,z]);
                char zone=top>h ? 'W' : g.zone[x,z];
                var face=Surface(zone,zone=='W'?0:((x/4*13+z/4*23+(x/8)*(z/8))&1));
                bool l=Hole(x-1,z),r=Hole(x+1,z),d=Hole(x,z-1),u=Hole(x,z+1);
                int seed=(x*73856093 ^ z*19349663)&int.MaxValue;
                if(garden && (zone=='B'||zone=='P'||zone=='V') && seed%((l||r||u||d)?6:23)==0)
                    Tuft(new Vector3(i-3.5f,top+.004f,j-3.5f),seed%10000);
                n=0;
                Corner(i-4,top,j-4,1,1,l&&d);
                Corner(i-4,top,j-3,1,-1,l&&u);
                Corner(i-3,top,j-3,-1,-1,r&&u);
                Corner(i-3,top,j-4,-1,1,r&&d);
                int start=vertices.Count;
                for(int k=0;k<n;k++) {
                    var p=poly[k];
                    Vertex(p,new Vector2(p.x,p.z));
                    if(k>=2) { face.Add(start); face.Add(start+k-1); face.Add(start+k); }
                }
                for(int k=0;k<n;k++) {
                    var a=poly[k]; var b=poly[(k+1)%n];
                    var e=b-a;
                    int dx=Math.Sign(-e.z), dz=Math.Sign(e.x);
                    float low=h-.6f;
                    if((dx==0 || dz==0) && i+dx>=0 && i+dx<8 && j+dz>=0 && j+dz<8 && !Hole(x+dx,z+dz)) {
                        int ax=x+dx,az=z+dz;
                        float adj=g.h[ax,az]+(g.wall[ax,az]?1.3f:g.pillar[ax,az]);
                        if(adj>=top && g.h[ax,az]<=h) continue;
                    }
                    int o=vertices.Count;
                    Vertex(a,Vector2.up);Vertex(a+Vector3.up*(low-top),Vector2.zero);
                    Vertex(b+Vector3.up*(low-top),Vector2.right);Vertex(b,Vector2.one);
                    side.Add(o);side.Add(o+1);side.Add(o+2);
                    side.Add(o);side.Add(o+2);side.Add(o+3);
                }
            }
            var mesh=new Mesh {name="Reef"};
            mesh.SetVertices(vertices); mesh.SetUVs(0,uv);
            int count=0;
            foreach(var p in indices) if(p.Value.Count>0) count++;
            mesh.subMeshCount=count;
            foreach(var p in indices) if(p.Value.Count>0) {
                mesh.SetTriangles(p.Value,slots.Count,false);
                slots.Add(cache[p.Key]);
            }
            mesh.RecalculateBounds(); mesh.RecalculateNormals();
            if(vertices.Count>0)mesh.RecalculateTangents();
            mesh.UploadMeshData(true);
            var obj=new GameObject("Surface");
            obj.transform.SetParent(ch.transform,false);
            obj.AddComponent<MeshFilter>().sharedMesh=mesh;
            if(ch.zone=='L'||ch.zone=='S') {
                var sigil=VfxLibrary.CreateGroundDecal("Crest",ch.transform.position+Vector3.up*.04f,7.6f,
                    VfxLibrary.Additive(RemoteAssets.Texture(ch.zone=='S'?"TideSun":"TideArc")??VfxLibrary.Ring));
                sigil.transform.SetParent(obj.transform,true);
            }
            ch.geometry=mesh;
            ch.surface=obj.AddComponent<MeshRenderer>();
            ch.surface.sharedMaterials=slots.ToArray();
        }
    }
}
