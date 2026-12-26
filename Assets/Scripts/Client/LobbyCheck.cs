using System;
using System.Collections;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

// 仅用于本机回归测试。运行方式见 Server/tests。
public sealed class LobbyCheck : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "--server");
        if (Array.IndexOf(args, "--lobby-check") < 0 || i < 0 || i + 1 >= args.Length ||
            !args[i+1].StartsWith("127.0.0.1:")) return;
        var go = new GameObject("LobbyCheck");
        DontDestroyOnLoad(go);
        go.AddComponent<LobbyCheck>();
    }

    ClientRoot root;
    T Field<T>(string key) => (T)typeof(MainMenu).GetField(key, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(root.Menu);
    Button Ready => Field<Button>("readyBtn");
    Button Connect => Field<Button>("connectBtn");
    string Label => Ready.GetComponentInChildren<Text>(true).text;
    string TextOf(string key) => Field<Text>(key).text;
    void Require(bool ok, string msg)
    {
        if (ok) return;
        Debug.LogError("LOBBY_CHECK failed " + msg);
        Application.Quit(3);
        throw new InvalidOperationException(msg);
    }
    IEnumerator WaitFor(Func<bool> ok, string phase)
    {
        float end = Time.realtimeSinceStartup + 35;
        while (!ok() && Time.realtimeSinceStartup < end) yield return null;
        Require(ok(), phase + " " + Label + " " + TextOf("statusText"));
    }
    void CheckClosed()
    {
        root.Menu.OpenPage("connect");
        Require(root.Menu.Visible && !root.Flow.InMatch && root.Flow.Config == null, "game cleanup");
        Require(!Ready.interactable && Label == "准备（未连接）" && !Field<bool>("ready"), "ready cleanup");
        Require(TextOf("playersText") == "" && TextOf("serverInfo") == "" && TextOf("countdownText") == "", "room text cleanup");
        Require(root.Session.MyBallId == -1 && root.Session.MyId == 0 && root.Session.LastPingMs == 0 &&
                root.Session.ServerName == "" && !root.Session.Authoritative, "session cleanup");
    }

    IEnumerator Start()
    {
        root = ClientRoot.Instance;
        yield return WaitFor(() => root.Flow.InMatch, "first join");
        yield return new WaitForSecondsRealtime(.65f);
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--card-check") >= 0)
        {
            yield return WaitFor(() => UnityEngine.Object.FindAnyObjectByType<PlayerProgression>()?.IsChoosing == true, "card offer");
            var pg = UnityEngine.Object.FindAnyObjectByType<PlayerProgression>();
            Require(pg.CurrentOffer.Count == 3, "three cards");
            string expected = pg.CurrentOffer[0].name;
            yield return new WaitForSecondsRealtime(.32f);
            ScreenCapture.CaptureScreenshot("Logs/card-start.png");
            yield return new WaitForEndOfFrame();
            GameObject.Find("Card_1").GetComponent<Button>().onClick.Invoke();
            yield return WaitFor(() => UnityEngine.Object.FindAnyObjectByType<CardFlight>() != null, "card launched");
            var flight = UnityEngine.Object.FindAnyObjectByType<CardFlight>();
            Require(flight.GetComponentInChildren<Text>().text == expected && !flight.raycastTarget, "card identity");
            yield return new WaitForSecondsRealtime(.17f);
            ScreenCapture.CaptureScreenshot("Logs/card-path.png");
            yield return new WaitForSecondsRealtime(.23f);
            ScreenCapture.CaptureScreenshot("Logs/card-hit.png");
            yield return new WaitForSecondsRealtime(1.12f);
            Require(!flight, "card cleanup");
            Debug.Log("LOBBY_CHECK card PASS");
        }
        int oldId = root.Session.MyId;
        root.Flow.LeaveMatch();
        CheckClosed();
        Debug.Log("LOBBY_CHECK left");
        ScreenCapture.CaptureScreenshot("Logs/check-left.png");
        yield return new WaitForEndOfFrame();
        Connect.onClick.Invoke();
        yield return WaitFor(() => Ready.interactable, "reconnected");
        yield return new WaitForSecondsRealtime(.5f);
        Require(root.Session.MyId != oldId && Label == "准备" && !Field<bool>("ready") &&
                !TextOf("playersText").Contains("已准备") && TextOf("serverInfo").Contains(root.Session.ServerName), "fresh roster");
        Debug.Log("LOBBY_CHECK reconnected");
        ScreenCapture.CaptureScreenshot("Logs/check-connected.png");
        yield return new WaitForEndOfFrame();
        Ready.onClick.Invoke();
        Require(!Ready.interactable && Label == "等待确认…", "ready pending");
        yield return WaitFor(() => root.Flow.InMatch, "second join");
        yield return new WaitForSecondsRealtime(.4f);
        Debug.Log("LOBBY_CHECK stop-now");
        yield return WaitFor(() => root.Menu.Visible && !root.Flow.InMatch && Ready.interactable, "server stop");
        Require(root.Session.state == SessionClient.State.Lobby && Label == "准备" && root.Session.MyBallId == -1, "reset on stop");
        Connect.onClick.Invoke();
        CheckClosed();
        Connect.onClick.Invoke();
        yield return WaitFor(() => Ready.interactable && Label == "准备", "manual reconnect");
        Debug.Log("LOBBY_CHECK check-ready");
        yield return WaitFor(() => TextOf("playersText").Contains("Peer"), "second player");
        Ready.onClick.Invoke();
        yield return WaitFor(() => Ready.interactable && Label == "取消准备" && TextOf("playersText").Contains("已准备"), "ready accepted");
        Ready.onClick.Invoke();
        Require(!Ready.interactable && Label == "等待确认…", "cancel pending");
        yield return WaitFor(() => Ready.interactable && Label == "准备" && !TextOf("playersText").Contains("已准备"), "cancel accepted");
        Debug.Log("LOBBY_CHECK drop-now");
        yield return WaitFor(() => root.Session.state == SessionClient.State.Closed, "server closed");
        CheckClosed();
        Debug.Log("LOBBY_CHECK PASS");
        Application.Quit(0);
    }
}
