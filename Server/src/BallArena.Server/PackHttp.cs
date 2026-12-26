using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BallArena.Server;

/// <summary>
/// 资源包下载服务 + WebSocket 游戏入口（同一个 Kestrel，同一个端口）。
///
///   GET  /packs                        → 所有包的名字
///   GET  /packs/{pack}                 → 包清单（文件列表 + 每个文件的下载地址）
///   GET  /packs/{pack}/{path...}       → 单个文件
///   WS   /play                         → 大厅/对局协议（同一套行文本，套在 WebSocket 上）
///
/// 为什么游戏也走 HTTP 端口：裸 TCP 7777 挂不了 Cloudflare 隧道（CF 只放行 80/443 等固定端口，
/// 且只代理 HTTP）。走 WebSocket 之后，客户端填 wss://域名 就能连，隧道那边只需要一条 ingress，
/// 资源包（/packs）和游戏（/play）共用同一个域名。
/// </summary>
public static class PackHttp
{
    public static async Task RunAsync(ServerConfig cfg, PackStore packs, Lobby lobby, CancellationToken ct, Action stopServer)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://{cfg.server.bindAddress}:{cfg.server.httpPort}");

        await using var app = builder.Build();
        using var stopping = app.Lifetime.ApplicationStopping.Register(stopServer);

        // Kestrel 默认 30 s 发一次协议级 PING；客户端回 PONG 即可。游戏本身 2 s 一次应用层 PING，够活跃。
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

        app.MapGet("/", () => Results.Text(
            "小球对战 Demo 服务\n" +
            "GET /packs               列出资源包\n" +
            "GET /packs/{pack}        包清单\n" +
            "GET /packs/{pack}/{file} 下载单个文件\n" +
            "WS  /play                游戏协议（wss://域名/play）\n", "text/plain; charset=utf-8"));

        app.MapGet("/health", () => Results.Text("ok", "text/plain"));

        app.MapGet("/packs", () =>
        {
            var list = packs.All.Select(p => new { name = p.name, artStyle = p.artStyle, files = p.files.Count, bytes = p.totalBytes });
            return Results.Json(list);
        });

        app.MapGet("/packs/{pack}", (string pack) =>
        {
            var p = packs.Get(pack);
            if (p == null) return Results.NotFound(new { error = "没有这个资源包", pack });

            var files = p.files.Select(f => new
            {
                path = f.relPath,
                kind = f.kind,
                name = f.resName,
                size = f.size,
                url = $"/packs/{p.name}/{Uri.EscapeDataString(f.relPath).Replace("%2F", "/")}"
            });

            return Results.Json(new
            {
                name = p.name,
                artStyle = p.artStyle,
                bytes = p.totalBytes,
                files
            });
        });

        app.MapGet("/packs/{pack}/{**path}", (string pack, string path) =>
        {
            if (!packs.TryResolveFile(pack, path, out var full))
                return Results.NotFound(new { error = "文件不存在", pack, path });

            return Results.File(full, MimeOf(full), enableRangeProcessing: true);
        });

        // ---- 游戏入口：WebSocket → Stream → 复用整套大厅/对局协议
        app.Map("/play", async (HttpContext ctx) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
                await ctx.Response.WriteAsync("这个地址是游戏端口，需要 WebSocket 升级（客户端填 wss://域名）");
                return;
            }

            WebSocket ws = await ctx.WebSockets.AcceptWebSocketAsync();
            var remote = ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
            var ep = $"{remote}:ws";
            var stream = new WebSocketStream(ws);

            try
            {
                await lobby.HandleStream(stream, ep,
                    () => ws.State == WebSocketState.Open,
                    () => { try { ws.Abort(); } catch { } },
                    ct);
            }
            catch (Exception e)
            {
                Log.Warn($"WS 连接异常（{ep}）：{e.Message}");
            }
            finally
            {
                try { ws.Dispose(); } catch { }
                try { stream.Dispose(); } catch { }
            }
        });

        await app.StartAsync(ct);
        Log.Info($"资源包/游戏端口 HTTP+WS {cfg.server.bindAddress}:{cfg.server.httpPort} 已监听（{packs.All.Count} 个包，游戏入口 /play）");
        await app.WaitForShutdownAsync(ct);
    }

    static string MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".tga" => "image/x-tga",
        ".wav" => "audio/wav",
        ".ogg" => "audio/ogg",
        ".mp3" => "audio/mpeg",
        ".json" => "application/json; charset=utf-8",
        _ => "application/octet-stream"
    };
}
