using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;

namespace VibrancyLink;

/// <summary>
/// 最小 WebSocket 客户端（RFC 6455），只跑文本帧。
///
/// <para>
/// 为什么不用 <c>System.Net.WebSockets.ClientWebSocket</c>：它依赖系统自带的
/// WebSocket 实现，旧 Windows（Win7 / Server 2008）上只有抽象类、没有公开实现，
/// 会抛 <c>PlatformNotSupportedException</c>。这里用 Socket + SslStream 手写握手与
/// 帧，纯托管、零依赖，Win7 到 Win11 行为一致。
/// </para>
///
/// <para>
/// 信令只有几个小 JSON，不需要分片/压缩/扩展：客户端发掩码帧，服务端发非掩码帧；
/// 收到 ping 回 pong，收到 close 就断开。
/// </para>
/// </summary>
internal sealed class WebSocketTransport : ISignalingTransport
{
    private const string MagicGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private const int MaxFrame = 64 * 1024;

    private Socket? _socket;
    private Stream? _stream;
    private readonly byte[] _buffer = new byte[8192];
    private int _filled;
    private int _offset;

    public bool IsConnected => _socket is not null;

    public async Task ConnectAsync(string endpoint, CancellationToken ct)
    {
        var (uri, host, port, path) = Parse(endpoint);
        var secure = uri.Scheme.Equals("wss", StringComparison.OrdinalIgnoreCase);

        var addresses = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
        IPAddress? ip = null;
        foreach (var candidate in addresses)
        {
            if (candidate.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
            {
                ip = candidate;
                break;
            }
        }

        if (ip is null)
            throw new SignalingException($"解析信令服务器「{host}」失败，域名没查到可用地址。");

        var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        _socket = socket;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await socket.ConnectAsync(ip, port, timeout.Token).ConfigureAwait(false);

            Stream raw = new NetworkStream(socket, ownsSocket: false);
            if (secure)
            {
                var ssl = new SslStream(raw, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12
                                          | System.Security.Authentication.SslProtocols.Tls13
                }, ct).ConfigureAwait(false);
                _stream = ssl;
            }
            else
            {
                _stream = raw;
            }

            await HandshakeAsync(host, port, path, secure, ct).ConfigureAwait(false);
        }
        catch (SignalingException)
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException
                                      or AuthenticationException or IOException)
        {
            await DisposeAsync().ConfigureAwait(false);
            throw new SignalingException($"连不上信令服务器 {endpoint}：{ex.Message}");
        }
    }

    private async Task HandshakeAsync(string host, int port, string path, bool secure, CancellationToken ct)
    {
        var stream = _stream!;
        var key = new byte[16];
        RandomNumberGenerator.Fill(key);
        var keyText = Convert.ToBase64String(key);

        var authority = port == (secure ? 443 : 80) ? host : $"{host}:{port}";
        var request =
            $"GET {path} HTTP/1.1\r\n" +
            $"Host: {authority}\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Key: {keyText}\r\n" +
            "Sec-WebSocket-Version: 13\r\n" +
            "User-Agent: VibrancyLink/1.0\r\n" +
            "\r\n";

        var bytes = Encoding.ASCII.GetBytes(request);
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);

        // 读响应头（最多 16KB，遇到 \r\n\r\n 停）
        using var header = new MemoryStream();
        var chunk = new byte[1024];
        while (header.Length < 16 * 1024)
        {
            var n = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (n == 0)
                throw new SignalingException("信令服务器在握手时断开了连接。");

            header.Write(chunk, 0, n);
            var all = header.ToArray();
            var end = IndexOf(all, "\r\n\r\n"u8);
            if (end >= 0)
            {
                var head = Encoding.ASCII.GetString(all, 0, end);
                var firstLine = head.Split('\r')[0];
                if (!firstLine.Contains(" 101", StringComparison.Ordinal))
                    throw new SignalingException($"信令服务器拒绝升级：{firstLine}");

                var accept = FindHeader(head, "sec-websocket-accept");
                var expected = AcceptKey(keyText);
                if (!string.Equals(accept, expected, StringComparison.Ordinal))
                    throw new SignalingException("信令服务器握手校验失败（可能不是 WebSocket 服务）。");

                // 握手包里可能带了一点帧数据，留给读帧用
                var leftover = all.Length - (end + 4);
                if (leftover > 0)
                {
                    Array.Copy(all, end + 4, _buffer, 0, leftover);
                    _filled = leftover;
                    _offset = 0;
                }
                return;
            }
        }

        throw new SignalingException("信令服务器响应头太长，握手失败。");
    }

    public async Task SendAsync(string line, CancellationToken ct)
    {
        var stream = _stream ?? throw new SignalingException("信令连接还没建立。");
        var payload = Encoding.UTF8.GetBytes(line);
        if (payload.Length > MaxFrame)
            throw new SignalingException("信令消息太大，被拒绝发送。");

        var mask = new byte[4];
        RandomNumberGenerator.Fill(mask);

        int headerLength;
        if (payload.Length < 126)
            headerLength = 2;
        else if (payload.Length <= ushort.MaxValue)
            headerLength = 4;
        else
            headerLength = 10;

        var frame = new byte[headerLength + 4 + payload.Length];
        frame[0] = 0x81; // FIN + text
        frame[1] = (byte)(0x80 | (payload.Length < 126
            ? payload.Length
            : payload.Length <= ushort.MaxValue ? 126 : 127));

        if (payload.Length >= 126 && payload.Length <= ushort.MaxValue)
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2, 2), (ushort)payload.Length);
        else if (payload.Length > ushort.MaxValue)
            BinaryPrimitives.WriteUInt64BigEndian(frame.AsSpan(2, 8), (ulong)payload.Length);

        var maskAt = headerLength;
        mask.CopyTo(frame, maskAt);
        for (var i = 0; i < payload.Length; i++)
            frame[maskAt + 4 + i] = (byte)(payload[i] ^ mask[i & 3]);

        await stream.WriteAsync(frame, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 收一条文本消息。ping 自动回 pong，close 返回 null；
    /// 分片帧按 RFC 6455 拼起来（Vercel 的 ws 库用得上）。
    /// </summary>
    public async Task<string?> ReceiveAsync(CancellationToken ct)
    {
        var stream = _stream ?? throw new SignalingException("信令连接还没建立。");
        var pieces = new List<byte[]>();
        var total = 0;

        while (true)
        {
            var b0 = await ReadByteAsync(ct).ConfigureAwait(false);
            if (b0 < 0)
                return null;

            var b1 = await ReadByteAsync(ct).ConfigureAwait(false);
            if (b1 < 0)
                return null;

            var fin = (b0 & 0x80) != 0;
            var opcode = b0 & 0x0F;
            var masked = (b1 & 0x80) != 0;

            long length = b1 & 0x7F;
            if (length == 126)
            {
                var lenBytes = await ReadExactAsync(2, ct).ConfigureAwait(false);
                length = BinaryPrimitives.ReadUInt16BigEndian(lenBytes);
            }
            else if (length == 127)
            {
                var lenBytes = await ReadExactAsync(8, ct).ConfigureAwait(false);
                length = (long)BinaryPrimitives.ReadUInt64BigEndian(lenBytes);
            }

            if (length > MaxFrame || length < 0)
                throw new SignalingException("信令消息超过大小限制。");

            byte[] mask;
            if (masked)
            {
                mask = await ReadExactAsync(4, ct).ConfigureAwait(false);
            }
            else
            {
                mask = Array.Empty<byte>();
            }

            var payload = await ReadExactAsync((int)length, ct).ConfigureAwait(false);
            if (masked)
            {
                for (var i = 0; i < payload.Length; i++)
                    payload[i] ^= mask[i & 3];
            }

            switch (opcode)
            {
                case 0x8: // close
                    return null;
                case 0x9: // ping → pong
                    await SendPongAsync(payload, ct).ConfigureAwait(false);
                    continue;
                case 0xA: // pong
                    continue;
                case 0x0: // continuation
                case 0x1: // text
                    total += payload.Length;
                    if (total > MaxFrame)
                        throw new SignalingException("信令消息超过大小限制。");
                    pieces.Add(payload);
                    if (!fin)
                        continue;

                    var joined = new byte[total];
                    var at = 0;
                    foreach (var p in pieces)
                    {
                        p.CopyTo(joined, at);
                        at += p.Length;
                    }
                    return Encoding.UTF8.GetString(joined);
                default:
                    // 二进制等扩展帧，忽略
                    if (fin)
                        continue;
                    continue;
            }
        }
    }

    private async Task SendPongAsync(byte[] payload, CancellationToken ct)
    {
        var frame = new byte[2 + 4 + payload.Length];
        frame[0] = 0x8A; // FIN + pong
        frame[1] = (byte)(0x80 | payload.Length);
        var mask = new byte[4];
        RandomNumberGenerator.Fill(mask);
        mask.CopyTo(frame, 2);
        for (var i = 0; i < payload.Length; i++)
            frame[6 + i] = (byte)(payload[i] ^ mask[i & 3]);
        await _stream!.WriteAsync(frame, ct).ConfigureAwait(false);
    }

    private async Task<int> ReadByteAsync(CancellationToken ct)
    {
        if (_offset < _filled)
            return _buffer[_offset++];

        var stream = _stream!;
        var n = await stream.ReadAsync(_buffer, ct).ConfigureAwait(false);
        if (n == 0)
            return -1;

        _filled = n;
        _offset = 1;
        return _buffer[0];
    }

    private async Task<byte[]> ReadExactAsync(int count, CancellationToken ct)
    {
        var result = new byte[count];
        var written = 0;

        while (written < count)
        {
            if (_offset < _filled)
            {
                var take = Math.Min(count - written, _filled - _offset);
                Array.Copy(_buffer, _offset, result, written, take);
                _offset += take;
                written += take;
                continue;
            }

            var stream = _stream!;
            var n = await stream.ReadAsync(_buffer, ct).ConfigureAwait(false);
            if (n == 0)
                throw new SignalingException("信令服务器提前关闭了连接。");
            _filled = n;
            _offset = 0;
        }

        return result;
    }

    public async ValueTask DisposeAsync()
    {
        if (_stream is not null)
        {
            try
            {
                // 尽力发一个 close 帧，对端好立刻清理房间
                var mask = new byte[4];
                RandomNumberGenerator.Fill(mask);
                var frame = new byte[2 + 4];
                frame[0] = 0x88; // FIN + close
                frame[1] = 0x80; // 掩码 + 空负载
                mask.CopyTo(frame, 2);
                await _stream.WriteAsync(frame, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // 关闭时的异常一律吞掉
            }
        }

        try { _stream?.Dispose(); } catch { /* 已释放 */ }
        try { _socket?.Dispose(); } catch { /* 已释放 */ }
        _stream = null;
        _socket = null;
        _filled = 0;
        _offset = 0;
    }

    private static (Uri Uri, string Host, int Port, string Path) Parse(string endpoint)
    {
        var value = endpoint.Trim();
        if (!value.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
        {
            throw new SignalingException($"WebSocket 信令地址要以 wss:// 或 ws:// 开头：「{endpoint}」。");
        }

        Uri uri;
        try
        {
            uri = new Uri(value);
        }
        catch (UriFormatException)
        {
            throw new SignalingException($"信令服务器地址「{endpoint}」不是合法的网址。");
        }

        var path = uri.AbsolutePath;
        if (string.IsNullOrEmpty(path))
            path = "/";
        if (!string.IsNullOrEmpty(uri.Query))
            path += uri.Query;

        return (uri, uri.Host, uri.Port, path);
    }

    private static int IndexOf(byte[] haystack, ReadOnlySpan<byte> needle)
    {
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle))
                return i;
        }
        return -1;
    }

    private static string? FindHeader(string head, string name)
    {
        foreach (var line in head.Split('\r', '\n'))
        {
            var colon = line.IndexOf(':');
            if (colon > 0 && line[..colon].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                return line[(colon + 1)..].Trim();
        }
        return null;
    }

    private static string AcceptKey(string key)
    {
        var raw = Encoding.ASCII.GetBytes(key + MagicGuid);
        var hash = SHA1.HashData(raw);
        return Convert.ToBase64String(hash);
    }
}
