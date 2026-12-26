using UnityEngine;
using UnityEngine.Rendering;

/// <summary>联机和本地共用。每颗珠子用一个网格画接触阴影、珠面与星环。</summary>
public static class ExperienceArt
{
    public static float Diameter(bool big) => big ? .58f : .38f;

    static Mesh mesh;
    static readonly Material[] pearls = new Material[2];
    static readonly bool[] dirty = { true, true };
    static MaterialPropertyBlock properties;
    static readonly int Motion = Shader.PropertyToID("_Motion");
    static ParticleSystem glints;

    public static void Invalidate()
    {
        dirty[0] = dirty[1] = true;
    }

    static Mesh PickupMesh()
    {
        if (mesh) return mesh;
        mesh = new Mesh { name = "XP Pearl" };
        mesh.vertices = new[] {
            new Vector3(-1,-1,-1), new Vector3(1,-1,-1), new Vector3(1,1,-1), new Vector3(-1,1,-1),
            new Vector3(-1,-1, 1), new Vector3(1,-1, 1), new Vector3(1,1, 1), new Vector3(-1,1, 1)
        };
        mesh.triangles = new[]{0,1,2,0,2,3,4,5,6,4,6,7};
        mesh.bounds = new Bounds(Vector3.zero,Vector3.one*3.6f);
        mesh.UploadMeshData(true);
        return mesh;
    }

    static Material Pearl(bool big)
    {
        int index = big ? 1 : 0;
        Material mat = pearls[index];
        if (!mat) {
            mat = new Material(Resources.Load<Shader>("Art/TideOrb")) {
                name = big ? "XP Sun" : "XP Pearl",
                enableInstancing = SystemInfo.supportsInstancing
            };
            mat.SetFloat("_Rare",index);
            pearls[index] = mat;
            dirty[index] = true;
        }
        if (dirty[index]) {
            string key = big ? "XpSun" : "XpPearl";
            var texture = RemoteAssets.Texture(key);
            mat.SetTexture("_Pearl",texture);
            dirty[index] = false;
            Debug.Log($"[XP] {key} = {texture?.name}, shader={mat.shader.name}");
        }
        return mat;
    }

    public static MeshRenderer Attach(GameObject go,bool big,float phase)
    {
        go.AddComponent<MeshFilter>().sharedMesh=PickupMesh();
        var renderer=go.AddComponent<MeshRenderer>();
        renderer.sharedMaterial=Pearl(big);
        renderer.shadowCastingMode=ShadowCastingMode.Off;
        renderer.receiveShadows=false;
        renderer.lightProbeUsage=LightProbeUsage.Off;
        renderer.reflectionProbeUsage=ReflectionProbeUsage.Off;
        SetFlight(renderer,phase,false);
        return renderer;
    }

    // Renderers copy the property block. Only change it on state transitions.
    public static void SetFlight(MeshRenderer renderer,float phase,bool flying)
    {
        if (properties==null) properties=new MaterialPropertyBlock();
        properties.SetVector(Motion,new Vector4(phase,flying ? 1f : 0f,0,0));
        renderer.SetPropertyBlock(properties);
    }

    // One bounded particle system per scene, shared by all pickups.
    public static void Collect(Vector3 point,bool big)
    {
        var cam=Camera.main;
        if (!cam || (cam.transform.position-point).sqrMagnitude>36f*36f) return;
        if (!glints) {
            glints=new GameObject("XP Glints").AddComponent<ParticleSystem>();
            glints.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
            var main=glints.main;
            main.loop=false;
            main.playOnAwake=false;
            main.simulationSpace=ParticleSystemSimulationSpace.World;
            main.maxParticles=96;
            main.gravityModifier=.26f;
            var emission=glints.emission;
            emission.enabled=false;
            var shape=glints.shape;
            shape.enabled=false;
            var fade=glints.sizeOverLifetime;
            fade.enabled=true;
            fade.size=new ParticleSystem.MinMaxCurve(1f,AnimationCurve.EaseInOut(0,1,1,0));
            var r=glints.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial=VfxLibrary.Additive(VfxLibrary.Spark);
            r.shadowCastingMode=ShadowCastingMode.Off;
            r.receiveShadows=false;
        }
        if (!glints.isPlaying) glints.Play();
        var props=new ParticleSystem.EmitParams {
            startColor=big ? new Color(1f,.8f,.24f) : new Color(.18f,.94f,1f)
        };
        int n=big ? 9 : 5;
        for(int k=0;k<n;k++) {
            float angle=Time.time+k*(Mathf.PI*2/n);
            Vector3 radial=new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle));
            props.position=point+.18f*radial;
            props.velocity=radial*(big?3.3f:2.5f)+Vector3.up*(1.4f+.57f*(k%3));
            props.startLifetime=(big ? .31f:.21f)+.029f*(k%3);
            props.startSize=(big ? .37f:.24f)*(1f-.15f*(k%2));
            glints.Emit(props,1);
        }
    }
}
