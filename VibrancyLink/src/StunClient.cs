using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace VibrancyLink;

/// <summary>
/// 最小化 STUN（RFC 5389）客户端：只发 Binding Request，读 XOR-MAPPED-ADDRESS，
/// 拿到本机在公网上的 UDP 映射 <c>ip:port</c>。
///
/// <para>
/// 为什么需要它：老 TCP 信令服务器把「客户端连信令的 TCP 对端地址」当公网候选，
/// 但 NAT 给 TCP 和 UDP 分配的映射通常不是同一个端口 —— 拿 TCP 映射去打 UDP 洞，
/// 十有八九打空。信令上 Vercel 后更拿不到对端端口了，所以干脆让客户端自己问 STUN。
/// </para>
///
/// <para>
/// 必须用<b>打洞的那个 socket</b>去问：NAT 的 UDP 映射是按本地端口分配的，
/// 换个 socket 测出来的公网端口对打洞没用。<see cref="QueryOnSocketAsync"/> 就是干这个的。
/// </para>
/// </summary>
public static class StunClient
{
    private const uint MagicCookie = 0x2112A442;
    private const ushort BindingRequest = 0x0001;
    private const ushort BindingSuccess = 0x0101;
    private const ushort XorMappedAddress = 0x0020;
    private const ushort MappedAddress = 0x0001;

    /// <summary>公共 STUN 服务器（会解析域名；都失败就返回 null，不影响纯内网打洞）。</summary>
    private static readonly (string Host, int Port)[] Servers =
    {
        ("stun.l.google.com", 19302),
        ("stun.cloudflare.com", 3478),
        ("stun.mixvoip.com", 3478),
    };

    /// <summary>
    /// 用指定（已绑定、未 connect）的 UDP socket 查公网映射。
    /// 查询完该 socket 状态不变，可继续用于打洞。
    /// 查不到返回 null —— 调用方跳过即可，不能因此判失败。
    /// </summary>
    public static async Task<string?> QueryOnSocketAsync(
        Socket socket, CancellationToken ct, TimeSpan? timeout = null)
    {
        var budget = timeout ?? TimeSpan.FromSeconds(3);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(budget);

        // 顺序尝试：一个 socket 只有一个接收口，并发查询会互相抢读响应。
        foreach (var (host, port) in Servers)
        {
            if (cts.IsCancellationRequested)
                break;

            var found = await QueryOneOnSocketAsync(socket, host, port, cts.Token).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(found))
                return found;
        }
        return null;
    }

    /// <summary>自建 socket 查询（供独立使用；打洞场景请用 <see cref="QueryOnSocketAsync"/>）。</summary>
    public static async Task<string?> QueryAsync(CancellationToken ct, TimeSpan? timeout = null)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        return await QueryOnSocketAsync(socket, ct, timeout).ConfigureAwait(false);
    }

    private static async Task<string?> QueryOneOnSocketAsync(
        Socket socket, string host, int port, CancellationToken ct)
    {
        var buffer = new byte[512];
        var remote = (EndPoint)new IPEndPoint(IPAddress.Any, 0);

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
            var ip = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (ip is null)
                return null;

            var target = new IPEndPoint(ip, port);
            var request = BuildRequest();
            await socket.SendToAsync(request, SocketFlags.None, target, ct).ConfigureAwait(false);

            // 注意：多个并发查询共用一个 socket，收到的包可能属于别的请求；
            // 这里只认 transaction id 匹配的响应，其余丢掉继续收。
            var txId = request.AsSpan(8, 12).ToArray();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));

            while (true)
            {
                var received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, remote, timeout.Token)
                    .ConfigureAwait(false);
                if (received.ReceivedBytes >= 20
                    && buffer.AsSpan(8, 12).SequenceEqual(txId))
                {
                    return Parse(buffer, received.ReceivedBytes);
                }
            }
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or IOException)
        {
            return null;
        }
    }

    private static byte[] BuildRequest()
    {
        var packet = new byte[20];
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0, 2), BindingRequest);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2, 2), 0); // 无属性
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4, 4), MagicCookie);
        Random.Shared.NextBytes(packet.AsSpan(8, 12)); // transaction id
        return packet;
    }

    private static string? Parse(byte[] buffer, int length)
    {
        if (length < 20)
            return null;

        if (BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(0, 2)) != BindingSuccess)
            return null;

        var cookie = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(4, 4));
        if (cookie != MagicCookie)
            return null;

        var offset = 20;
        string? fallback = null;

        while (offset + 4 <= length)
        {
            var type = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(offset, 2));
            var size = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(offset + 2, 2));
            offset += 4;

            if (offset + size > length)
                break;

            if (type == XorMappedAddress && size >= 8)
            {
                var family = buffer[offset + 1];
                var port = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(offset + 2, 2))
                           ^ (ushort)(MagicCookie >> 16);

                if (family == 0x01) // IPv4
                {
                    var ip = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(offset + 4, 4))
                             ^ MagicCookie;
                    var address = new IPAddress((uint)ip);
                    return $"{address}:{port}";
                }
            }
            else if (type == MappedAddress && size >= 8 && buffer[offset + 1] == 0x01)
            {
                var port = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(offset + 2, 2));
                var address = new IPAddress(buffer.AsSpan(offset + 4, 4));
                fallback = $"{address}:{port}";
            }

            // 属性按 4 字节对齐
            offset += (size + 3) & ~3;
        }

        return fallback;
    }
}
