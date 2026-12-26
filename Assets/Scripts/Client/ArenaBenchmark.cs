using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

// Optional local Unity player measurement. No hooks or auto-input in ordinary games.
public class ArenaBenchmark : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot() {
        if(Array.IndexOf(Environment.GetCommandLineArgs(),"--arena-benchmark")<0)return;
        var obj=new GameObject("Arena benchmark");
        DontDestroyOnLoad(obj);
        obj.AddComponent<ArenaBenchmark>();
    }
    IEnumerator Start() {
        float deadline=Time.realtimeSinceStartup+90;
        while(!NetMatch.Instance && Time.realtimeSinceStartup<deadline) yield return null;
        if(!NetMatch.Instance){Debug.LogError("BENCH timeout");Application.Quit(2);yield break;}
        yield return new WaitForSecondsRealtime(2);
        var samples=new List<float>();
        float begin=Time.realtimeSinceStartup;
        while(Time.realtimeSinceStartup<begin+8) {
            yield return null;
            samples.Add(Time.unscaledDeltaTime*1000);
        }
        if(NetMatch.Instance && NetMatch.Instance.IsSpectating) {
            var pg=FindAnyObjectByType<PlayerProgression>(FindObjectsInactive.Include);
            Debug.Log($"BENCH spectating=true choosing={pg?.IsChoosing} pending={pg?.pendingChoices}");
        }
        samples.Sort();
        int count=0;
        foreach(var ch in FindObjectsByType<Chunk>(FindObjectsSortMode.None)) if(ch.surface)count++;
        Debug.Log($"BENCH cols={MapGenerator.Cols} meshes={count} frames={samples.Count} medianMs={samples[samples.Count/2]:F2} p95Ms={samples[(int)(samples.Count*.95)]:F2}");
        int small = 0, big = 0, shared = 0;
        var positions = new HashSet<Vector3>();
        foreach (var orb in FindObjectsByType<OrbView>(FindObjectsSortMode.None))
        {
            if (orb.big) big++; else small++;
            if (!positions.Add(orb.ServerPos)) shared++;
        }
        Debug.Log($"BENCH pearls={small} suns={big} sharedPoints={shared}");
        Directory.CreateDirectory("Logs");
        ScreenCapture.CaptureScreenshot(Path.GetFullPath("Logs/arena-benchmark.png"));
        yield return new WaitForSecondsRealtime(2);
        Application.Quit();
    }
}
