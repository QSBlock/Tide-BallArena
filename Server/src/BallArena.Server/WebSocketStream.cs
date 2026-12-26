using System.Collections.Concurrent;
using System.Net.WebSockets;

namespace BallArena.Server;

/// <summary>
/// 把一个 WebSocket 连接包装成 <see cref="Stream"/>。
///
/// 为什么需要它：大厅/对局的全部协议代码只依赖 StreamReader/StreamWriter（一次一行 UTF-8），
/// 所以只要给出任意一个 Stream，整套逻辑就能复用 —— 不必为 WebSocket 再写一套协议解析。
///
/// 这层存在的意义是让客户端能通过 Cloudflare 隧道（只放行 80/443，代理 HTTP）连进来：
/// 裸 TCP 7777 挂不了隧道，WebSocket 可以。
/// </summary>
public sealed class WebSocketStream : Stream
{
    readonly WebSocket _ws;
    readonly BlockingCollection<byte[]> _inbox = new(new ConcurrentQueue<byte[]>());
    readonly CancellationTokenSource _cts = new();
    readonly object _writeGate = new();

    byte[] _cur;
    int _curOff;

    public WebSocketStream(WebSocket ws)
    {
        _ws = ws;
        _ = Task.Run(ReceiveLoopAsync);
    }

    async Task ReceiveLoopAsync()
    {
        var buf = new byte[16 * 1024];
        try
        {
            while (!_cts.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                var r = await _ws.ReceiveAsync(new ArraySegment<byte>(buf), _cts.Token).ConfigureAwait(false);
                if (r.MessageType == WebSocketMessageType.Close) break;
                if (r.Count > 0)
                {
                    var chunk = new byte[r.Count];
                    Buffer.BlockCopy(buf, 0, chunk, 0, r.Count);
                    _inbox.Add(chunk);
                }
            }
        }
        catch { /* 断开、取消、协议错误都走这里 */ }
        finally
        {
            try { _inbox.CompleteAdding(); } catch { }
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        while (true)
        {
            if (_cur != null && _curOff < _cur.Length)
            {
                int n = Math.Min(count, _cur.Length - _curOff);
                Buffer.BlockCopy(_cur, _curOff, buffer, offset, n);
                _curOff += n;
                if (_curOff >= _cur.Length) { _cur = null; _curOff = 0; }
                return n;
            }

            if (_inbox.IsCompleted) return 0;                 // 流结束 → StreamReader.ReadLine 返回 null

            try
            {
                if (!_inbox.TryTake(out _cur, 250, _cts.Token))
                {
                    if (_inbox.IsCompleted) return 0;
                    continue;
                }
            }
            catch (OperationCanceledException) { return 0; }
            catch (ObjectDisposedException) { return 0; }

            _curOff = 0;
        }
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        if (count <= 0) return;
        if (_ws.State != WebSocketState.Open) throw new IOException("WebSocket 已关闭");

        // 一条消息 = 一次 Write。StreamWriter 的 WriteLine 在 AutoFlush 下是一次写，
        // 所以「一行一条 WS 消息」自然成立；收到侧不管分片，按字节流拼，边界无所谓。
        var data = new byte[count];
        Buffer.BlockCopy(buffer, offset, data, 0, count);

        lock (_writeGate)
        {
            _ws.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Binary, true, _cts.Token)
               .GetAwaiter().GetResult();
        }
    }

    public override void Flush() { }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _cts.Cancel(); } catch { }
            try { _inbox.CompleteAdding(); } catch { }
            try { if (_ws.State == WebSocketState.Open) _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None).Wait(300); } catch { }
            try { _ws.Dispose(); } catch { }
            try { _cts.Dispose(); } catch { }
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
