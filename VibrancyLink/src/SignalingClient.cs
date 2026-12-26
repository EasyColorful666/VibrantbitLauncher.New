using System.Text.Json;

namespace VibrancyLink;

/// <summary>
/// 信令客户端：连上会合服务器做两件事 —— 报名进房间、互换打洞候选。
///
/// <para>
/// 协议是「一行一条 JSON」的纯文本（WebSocket 下就是一条文本帧）：
/// </para>
/// <list type="bullet">
/// <item>C→S <c>hi</c>：房间 ID、鉴权 token、身份、本机候选；</item>
/// <item>S→C <c>room</c>：报名成功；</item>
/// <item>S→C <c>peer</c>：对方的候选与公网映射（两人都在房间里时推给双方）；</item>
/// <item>S→C <c>err</c> / <c>bye</c>：进不去 / 对方离开。</item>
/// </list>
///
/// <para>
/// 地址两种写法自动识别：<c>wss://host/api/ws</c>（Vercel）走 WebSocket，
/// <c>host:port</c>（老服务器）走裸 TCP。服务器只验证 token，接触不到 PSK；
/// 这里没有游戏流量，游戏流量全部走打洞隧道端到端加密。
/// </para>
/// </summary>
public sealed class SignalingClient : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        IncludeFields = false
    };

    private ISignalingTransport? _transport;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    /// <summary>服务端眼里看到的本机公网映射（Vercel 版恒为空，客户端自己 STUN 测）。</summary>
    public string? MyMapping { get; private set; }

    /// <summary>对方上线（带候选）。</summary>
    public event Action<RemotePeer>? PeerJoined;

    /// <summary>对方离开房间。</summary>
    public event Action? PeerLeft;

    /// <summary>服务器明确拒绝（token 不对等），不会再重试。</summary>
    public event Action<string>? Rejected;

    /// <summary>连接断开（服务器挂了 / 网络断了）。</summary>
    public event Action? Disconnected;

    public sealed record RemotePeer(string PublicMapping, IReadOnlyList<string> LanCandidates);

    /// <summary>
    /// 注册进房间。<paramref name="endpoint"/> 形如 <c>wss://host/api/ws</c> 或 <c>host:port</c>。
    /// <paramref name="localCandidates"/> 是本机候选，直接写进 hi —— 对方第一次收到 peer 就带齐地址。
    /// </summary>
    public async Task RegisterAsync(VRoomCode room, bool isHost, string endpoint,
        IReadOnlyList<string>? localCandidates, CancellationToken ct)
    {
        _transport = IsWebSocketEndpoint(endpoint)
            ? new WebSocketTransport()
            : new TcpSignalingTransport();
        _cts = new CancellationTokenSource();

        try
        {
            await _transport.ConnectAsync(endpoint, ct).ConfigureAwait(false);
        }
        catch (SignalingException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new SignalingException($"连不上信令服务器 {endpoint}：{ex.Message}");
        }

        var message = new
        {
            t = "hi",
            room = room.RoomId,
            token = room.AuthToken,
            role = isHost ? "host" : "guest",
            lan = localCandidates?.ToArray() ?? Array.Empty<string>()
        };

        await _transport.SendAsync(JsonSerializer.Serialize(message, Json), ct).ConfigureAwait(false);

        // 等第一条应答：room（成功）或 err（拒绝）
        var first = await _transport.ReceiveAsync(ct).ConfigureAwait(false)
                    ?? throw new SignalingException("信令服务器断开了连接。");

        if (TryReadMessage(first, out var kind, out var doc))
        {
            if (kind == "err")
            {
                var reason = doc.RootElement.TryGetProperty("msg", out var msg)
                    ? msg.GetString() ?? "被服务器拒绝"
                    : "被服务器拒绝";
                throw new SignalingException(reason);
            }

            if (kind == "room"
                && doc.RootElement.TryGetProperty("your", out var yours))
            {
                MyMapping = yours.GetString();
            }
        }

        // 后台读事件流
        _ = Task.Run(() => ReadLoopAsync(ct), CancellationToken.None);
    }

    /// <summary>
    /// 候选有更新时补发给服务器（会触发再次推 peer）。
    /// 候选必须来自打洞 socket 自身，公网映射在 <see cref="UdpPunchTunnel.AddPublicCandidateAsync"/> 里测。
    /// </summary>
    public async Task SendCandidatesAsync(IReadOnlyList<string> lanCandidates)
    {
        if (_transport is null)
            return;

        try
        {
            await _transport.SendAsync(
                JsonSerializer.Serialize(new { t = "cand", list = lanCandidates }, Json),
                _cts?.Token ?? CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch
        {
            // 连接断了由 Disconnected 事件兜底
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var transport = _transport;
        if (transport is null)
            return;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var line = await transport.ReceiveAsync(ct).ConfigureAwait(false);
                if (line is null)
                    break;

                if (!TryReadMessage(line, out var kind, out var doc))
                    continue;

                switch (kind)
                {
                    case "peer":
                    {
                        var pub = doc.RootElement.TryGetProperty("pub", out var p) ? p.GetString() ?? "" : "";
                        var lan = new List<string>();
                        if (doc.RootElement.TryGetProperty("lan", out var l) && l.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in l.EnumerateArray())
                            {
                                var text = item.GetString();
                                if (!string.IsNullOrEmpty(text))
                                    lan.Add(text);
                            }
                        }

                        PeerJoined?.Invoke(new RemotePeer(pub, lan));
                        break;
                    }

                    case "bye":
                        PeerLeft?.Invoke();
                        break;

                    case "err":
                        Rejected?.Invoke(
                            doc.RootElement.TryGetProperty("msg", out var m) ? m.GetString() ?? "" : "");
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;   // 房间主动清理，不是服务器掉线
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }

        if (!ct.IsCancellationRequested && !_disposed)
            Disconnected?.Invoke();
    }

    private static bool TryReadMessage(string line, out string kind, out JsonDocument doc)
    {
        kind = "";
        try
        {
            doc = JsonDocument.Parse(line);
            kind = doc.RootElement.TryGetProperty("t", out var t) ? t.GetString() ?? "" : "";
            return kind.Length > 0;
        }
        catch (JsonException)
        {
            doc = null!;
            return false;
        }
    }

    public static bool IsWebSocketEndpoint(string endpoint)
    {
        var value = endpoint.Trim();
        return value.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)
               || value.StartsWith("ws://", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>裸 TCP 地址解析（<c>host:port</c> 或 <c>tcp://host:port</c>）。</summary>
    public static (string Host, int Port) ParseEndpoint(string endpoint)
    {
        var value = endpoint.Trim();
        if (value.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase))
            value = value["tcp://".Length..];

        value = value.TrimEnd('/');

        var colon = value.LastIndexOf(':');
        if (colon < 0)
            throw new SignalingException($"服务器地址「{endpoint}」缺端口号，写成 host:port 或 wss:// 的形式。");

        var host = value[..colon];
        if (!int.TryParse(value[(colon + 1)..], out var port) || port is < 1 or > 65535)
            throw new SignalingException($"服务器地址「{endpoint}」的端口号不对。");

        return (host, port);
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        try { _cts?.Cancel(); } catch { /* 已取消 */ }
        if (_transport is not null)
            await _transport.DisposeAsync().ConfigureAwait(false);

        try { _cts?.Dispose(); } catch { /* 已释放 */ }
        _transport = null;
    }
}

/// <summary>信令阶段失败（连不上 / 被拒 / 掉线）。</summary>
public sealed class SignalingException(string message) : Exception(message);
