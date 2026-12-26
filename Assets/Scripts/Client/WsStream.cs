using System;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.IO;

/// <summary>
/// 自实现的最小 WebSocket 客户端，并包装成 <see cref="Stream"/>。
///
/// 为什么不直接用 System.Net.WebSockets.ClientWebSocket：
/// Unity 用的 Mono BCL 对它的实现不完整（部分版本 wss 直接抛 NotImplementedException），
/// 而这里只需要 RFC 6455 的一小部分 —— 自己写 200 行反而确定能跑，也不引第三方插件。
///
/// 支持：ws:// 与 wss://、客户端掩码、分片重组、ping→pong、close。
/// 不支持：permessage-deflate 等扩展（我们两端都不协商）。
///
/// 用法：Connect(host, port, "/play", tls, ...) 成功后当普通 Stream 用（StreamReader/StreamWriter）。
/// </summary>
public sealed class WsStream : Stream
{
    /// <summary>跳过服务端证书校验。只在 Mono 的根证书库太旧、导致合法证书验不过时临时打开。</summary>
    public static bool AcceptAnyServerCertificate = false;

    TcpClient tcp;
    Stream net;
    Thread rx;

    readonly object writeGate = new object();
    readonly object bufGate = new object();
    byte[] buf = new byte[64 * 1024];
    int bufLen;
    volatile bool closed;

    public bool IsOpen { get { return !closed && net != null; } }

    // ------------------------------------------------------------------ 连接
    public bool Connect(string host, int port, string path, bool tls, int timeoutMs, out string error, string forceIp = null)
    {
        error = "";
        try
        {
            tcp = new TcpClient();
            // forceIp 非空时直连该 IP，但 TLS 的 SNI / HTTP 的 Host 仍然用域名 ——
            // 等价于 curl --resolve，用来在 DNS 坏掉（或负缓存）时兜底和诊断。
            string dialHost = string.IsNullOrEmpty(forceIp) ? host : forceIp;
            var ar = tcp.BeginConnect(dialHost, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs))
            {
                error = "连接超时（域名解析不到或服务器没开）";
                try { tcp.Close(); } catch { }
                return false;
            }
            tcp.EndConnect(ar);
            tcp.NoDelay = true;

            Stream s = tcp.GetStream();
            if (tls)
            {
                var ssl = new SslStream(s, false, OnCert);
                ssl.AuthenticateAsClient(host);
                s = ssl;
            }
            net = s;

            string key = Convert.ToBase64String(RandomBytes(16));
            var sb = new StringBuilder();
            sb.Append("GET ").Append(string.IsNullOrEmpty(path) ? "/" : path).Append(" HTTP/1.1\r\n");
            sb.Append("Host: ").Append(host);
            if (!((tls && port == 443) || (!tls && port == 80))) sb.Append(':').Append(port);
            sb.Append("\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n");
            sb.Append("Sec-WebSocket-Key: ").Append(key).Append("\r\n");
            sb.Append("Sec-WebSocket-Version: 13\r\nUser-Agent: BallArena/3\r\n\r\n");
            var req = Encoding.ASCII.GetBytes(sb.ToString());
            s.Write(req, 0, req.Length);
            s.Flush();

            string head;
            if (!ReadHeaderBlock(s, out head))
            {
                error = "握手失败（服务器没回响应头）";
                return false;
            }

            var lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0 || lines[0].IndexOf(" 101", StringComparison.Ordinal) < 0)
            {
                error = "服务器拒绝升级：" + (lines.Length > 0 ? lines[0].Trim() : "?");
                return false;
            }

            string expect = AcceptKey(key);
            bool acceptOk = false;
            for (int i = 1; i < lines.Length; i++)
            {
                var ln = lines[i];
                int c = ln.IndexOf(':');
                if (c <= 0) continue;
                if (ln.Substring(0, c).Trim().ToLowerInvariant() == "sec-websocket-accept")
                    acceptOk = ln.Substring(c + 1).Trim() == expect;
            }
            if (!acceptOk)
            {
                error = "握手校验失败（Sec-WebSocket-Accept 不符）";
                return false;
            }

            UnityEngine.Debug.Log(string.Format("[WsStream] 握手完成 {0}://{1}:{2}{3} (dial {4}, tls={5})",
                tls ? "wss" : "ws", host, port, path, dialHost, tls));
            rx = new Thread(ReceiveLoop) { IsBackground = true, Name = "ws-recv" };
            rx.Start();
            return true;
        }
        catch (Exception e)
        {
            error = e.Message;
            try { tcp?.Close(); } catch { }
            return false;
        }
    }

    bool OnCert(object sender, System.Security.Cryptography.X509Certificates.X509Certificate cert,
                System.Security.Cryptography.X509Certificates.X509Chain chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None) return true;
        if (AcceptAnyServerCertificate)
        {
            UnityEngine.Debug.LogWarning("[WsStream] 证书校验失败但已放行：" + errors);
            return true;
        }
        UnityEngine.Debug.LogWarning("[WsStream] 证书校验失败：" + errors);
        return false;
    }

    static string AcceptKey(string key)
    {
        using (var sha = SHA1.Create())
        {
            var raw = Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11");
            return Convert.ToBase64String(sha.ComputeHash(raw));
        }
    }

    static byte[] RandomBytes(int n)
    {
        var b = new byte[n];
        using (var r = RandomNumberGenerator.Create()) r.GetBytes(b);
        return b;
    }

    /// <summary>逐字节读到空行为止（\r\n\r\n）；不预读帧数据，否则会把第一帧的头吃掉。</summary>
    static bool ReadHeaderBlock(Stream s, out string head)
    {
        head = "";
        var sb = new StringBuilder();
        int prev = -1, prev2 = -1;
        for (int i = 0; i < 8192; i++)
        {
            int c = s.ReadByte();
            if (c < 0) return false;
            sb.Append((char)c);
            if (c == '\n' && prev == '\r' && prev2 == '\n') break;   // ...\r\n\r\n
            prev2 = prev;
            prev = c;
        }
        head = sb.ToString();
        return true;
    }

    // ------------------------------------------------------------------ 接收
    void ReceiveLoop()
    {
        var h2 = new byte[2];
        var h8 = new byte[8];
        try
        {
            while (!closed)
            {
                if (!ReadExact(h2, 2)) break;
                int opcode = h2[0] & 0x0F;
                bool masked = (h2[1] & 0x80) != 0;
                long len = h2[1] & 0x7F;

                if (len == 126)
                {
                    var b = new byte[2];
                    if (!ReadExact(b, 2)) break;
                    len = (b[0] << 8) | b[1];
                }
                else if (len == 127)
                {
                    if (!ReadExact(h8, 8)) break;
                    len = 0;
                    for (int i = 0; i < 8; i++) len = (len << 8) | h8[i];
                }

                byte[] mask = null;
                if (masked)
                {
                    mask = new byte[4];
                    if (!ReadExact(mask, 4)) break;
                }

                if (len < 0 || len > 8 * 1024 * 1024) break;      // 单帧上限 8 MB，防呆

                byte[] payload = new byte[(int)len];
                if (len > 0 && !ReadExact(payload, (int)len)) break;
                if (masked) for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i & 3];

                if (opcode == 0x8) break;                          // close
                if (opcode == 0x9) { SendFrame(0xA, payload); continue; }   // ping → pong
                if (opcode == 0xA) continue;                       // pong：忽略
                if (opcode == 0x0 || opcode == 0x1 || opcode == 0x2)
                {
                    Append(payload);
                }
            }
        }
        catch { /* 断开、超时、协议错误都走这里 */ }

        closed = true;
        lock (bufGate) { Monitor.PulseAll(bufGate); }
    }

    bool ReadExact(byte[] dst, int count)
    {
        int got = 0;
        while (got < count)
        {
            int n = net.Read(dst, got, count - got);
            if (n <= 0) return false;
            got += n;
        }
        return true;
    }

    void Append(byte[] payload)
    {
        if (payload.Length == 0) return;
        lock (bufGate)
        {
            if (bufLen + payload.Length > buf.Length)
            {
                int cap = buf.Length;
                while (cap < bufLen + payload.Length) cap *= 2;
                var nb = new byte[cap];
                Buffer.BlockCopy(buf, 0, nb, 0, bufLen);
                buf = nb;
            }
            Buffer.BlockCopy(payload, 0, buf, bufLen, payload.Length);
            bufLen += payload.Length;
            Monitor.PulseAll(bufGate);
        }
    }

    // ------------------------------------------------------------------ 发送
    void SendFrame(int opcode, byte[] payload)
    {
        if (net == null || closed) return;
        int len = payload.Length;
        int hdr;
        byte[] frame;

        if (len < 126) { hdr = 2; }
        else if (len < 65536) { hdr = 4; }
        else { hdr = 10; }
        frame = new byte[hdr + 4 + len];

        frame[0] = (byte)(0x80 | opcode);
        if (hdr == 2) frame[1] = (byte)(0x80 | len);
        else if (hdr == 4) { frame[1] = (byte)(0x80 | 126); frame[2] = (byte)(len >> 8); frame[3] = (byte)len; }
        else
        {
            frame[1] = (byte)(0x80 | 127);
            long l = len;
            for (int i = 0; i < 8; i++) frame[2 + i] = (byte)(l >> (8 * (7 - i)));
        }

        var mask = RandomBytes(4);
        Buffer.BlockCopy(mask, 0, frame, hdr, 4);
        int off = hdr + 4;
        for (int i = 0; i < len; i++) frame[off + i] = (byte)(payload[i] ^ mask[i & 3]);

        lock (writeGate)
        {
            net.Write(frame, 0, frame.Length);
            net.Flush();
        }
    }

    public void SendText(string s)
    {
        SendFrame(0x1, Encoding.UTF8.GetBytes(s));
    }

    // ------------------------------------------------------------------ Stream
    public override int Read(byte[] buffer, int offset, int count)
    {
        lock (bufGate)
        {
            while (bufLen == 0 && !closed) Monitor.Wait(bufGate, 200);

            if (bufLen == 0) return 0;                            // 真断开 → StreamReader 收 EOF

            int n = Math.Min(count, bufLen);
            Buffer.BlockCopy(buf, 0, buffer, offset, n);
            if (n < bufLen) Buffer.BlockCopy(buf, n, buf, 0, bufLen - n);
            bufLen -= n;
            return n;
        }
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        if (count <= 0) return;
        var data = new byte[count];
        Buffer.BlockCopy(buffer, offset, data, 0, count);
        SendFrame(0x2, data);
    }

    public override void Flush() { }

    public override bool CanRead { get { return true; } }
    public override bool CanWrite { get { return true; } }
    public override bool CanSeek { get { return false; } }
    public override long Length { get { throw new NotSupportedException(); } }
    public override long Position
    {
        get { throw new NotSupportedException(); }
        set { throw new NotSupportedException(); }
    }
    public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
    public override void SetLength(long value) { throw new NotSupportedException(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { if (!closed) SendFrame(0x8, new byte[0]); } catch { }
            closed = true;
            try { net?.Dispose(); } catch { }
            try { tcp?.Close(); } catch { }
            lock (bufGate) { Monitor.PulseAll(bufGate); }
        }
        base.Dispose(disposing);
    }

    /// <summary>硬断（不打招呼），用于超时/退出对局</summary>
    public void Abort()
    {
        closed = true;
        try { tcp?.Close(); } catch { }
        lock (bufGate) { Monitor.PulseAll(bufGate); }
    }
}
