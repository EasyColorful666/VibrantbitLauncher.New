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

    /// <summary>
    /// 公共 STUN 服务器。全部实测可返回 XOR-MAPPED-ADDRESS；多节点并发查询
    /// 既能绕开单个节点被运营商丢包，也能靠「同一 socket 映射端口是否一致」
    /// 判断本机是不是对称 NAT。
    /// </summary>
    private static readonly (string Host, int Port)[] Servers =
    {
        ("stun.l.google.com", 19302),
        ("stun.cloudflare.com", 3478),
        ("stun.nextcloud.com", 3478),
        ("stun1.l.google.com", 19302),
        ("stun2.l.google.com", 19302),
    };

    /// <summary>STUN 探测结果：映射候选 + NAT 类型线索。</summary>
    public sealed record StunProbeResult(
        IReadOnlyList<string> Mappings,
        bool IsSymmetric,
        bool IsCgnat)
    {
        public string? Primary => Mappings.Count > 0 ? Mappings[0] : null;
    }

    /// <summary>
    /// 用指定（已绑定、未 connect）的 UDP socket 并发探测多个 STUN 节点。
    /// 同一 socket 只有一个接收口，但每个请求带独立 transaction id，
    /// 接收循环按 id 分拣响应，一个 RTT 就能拿齐所有映射。
    /// </summary>
    public static async Task<StunProbeResult> ProbeOnSocketAsync(
        Socket socket, CancellationToken ct, TimeSpan? timeout = null)
    {
        var budget = timeout ?? TimeSpan.FromSeconds(3.5);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(budget);

        var pending = new HashSet<string>(StringComparer.Ordinal);
        var requests = new List<byte[]>();

        foreach (var (host, port) in Servers)
        {
            if (cts.IsCancellationRequested)
                break;

            try
            {
                var addresses = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
                var ip = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (ip is null)
                    continue;

                var packet = BuildRequest();
                await socket.SendToAsync(packet, SocketFlags.None, new IPEndPoint(ip, port), cts.Token)
                    .ConfigureAwait(false);
                requests.Add(packet);
                pending.Add(TxIdHex(packet));
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or IOException)
            {
                // 单个节点解析/发送失败不影响其他节点
            }
        }

        var found = new List<string>();
        if (requests.Count == 0)
            return new StunProbeResult(found, false, false);

        var buffer = new byte[512];
        var remote = (EndPoint)new IPEndPoint(IPAddress.Any, 0);

        while (pending.Count > 0 && !cts.IsCancellationRequested)
        {
            try
            {
                var received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, remote, cts.Token)
                    .ConfigureAwait(false);
                if (received.ReceivedBytes < 20)
                    continue;

                if (!pending.Remove(TxIdHex(buffer)))
                    continue;

                var mapping = Parse(buffer, received.ReceivedBytes);
                if (!string.IsNullOrEmpty(mapping) && !found.Contains(mapping, StringComparer.Ordinal))
                    found.Add(mapping);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
            {
                continue;
            }
            catch (Exception ex) when (ex is SocketException or IOException)
            {
                // 个别 STUN 节点回 ICMP 不可达，不影响已收到的响应
            }
        }

        var distinctPorts = found.Select(m => m[(m.LastIndexOf(':') + 1)..])
            .Distinct(StringComparer.Ordinal).Count();
        var isSymmetric = distinctPorts > 1;
        var isCgnat = found.Any(m => IsPrivateMapping(m.Split(':')[0]));
        return new StunProbeResult(found, isSymmetric, isCgnat);
    }

    private static string TxIdHex(ReadOnlySpan<byte> packet)
        => Convert.ToHexString(packet[8..20]);

    /// <summary>
    /// 只发不收：给已经占用了接收口的打洞循环用。
    /// 响应由调用方在自己的接收循环里按 transaction id 交给 <see cref="TryParseResponse"/> 分拣，
    /// 这样打洞期间永远只有一个 ReceiveFromAsync，不会漏掉对方的 HELLO/AUTH。
    /// </summary>
    public static async Task<IReadOnlyList<string>> SendProbesOnSocketAsync(
        Socket socket, CancellationToken ct, TimeSpan? timeout = null)
    {
        var budget = timeout ?? TimeSpan.FromSeconds(1.5);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(budget);

        var ids = new List<string>();
        foreach (var (host, port) in Servers)
        {
            if (cts.IsCancellationRequested)
                break;

            try
            {
                var addresses = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
                var ip = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (ip is null)
                    continue;

                var packet = BuildRequest();
                await socket.SendToAsync(packet, SocketFlags.None, new IPEndPoint(ip, port), cts.Token)
                    .ConfigureAwait(false);
                ids.Add(TxIdHex(packet));
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or IOException)
            {
                // 单个节点解析/发送失败不影响其他节点
            }
        }
        return ids;
    }

    /// <summary>
    /// 判断收到的数据报是不是本轮 STUN 请求的响应；是就把它从 <paramref name="pendingIds"/> 移除，
    /// 并解析出公网映射（解析失败时 mapping 为 null，但返回 true 表示这个包已被认领）。
    /// </summary>
    public static bool TryParseResponse(
        ReadOnlySpan<byte> buffer, ICollection<string> pendingIds, out string? mapping)
    {
        mapping = null;
        if (buffer.Length < 20)
            return false;

        var id = TxIdHex(buffer);
        if (!pendingIds.Remove(id))
            return false;

        if (BinaryPrimitives.ReadUInt16BigEndian(buffer[..2]) != BindingSuccess
            || BinaryPrimitives.ReadUInt32BigEndian(buffer[4..8]) != MagicCookie)
            return true;

        var offset = 20;
        while (offset + 4 <= buffer.Length)
        {
            var type = BinaryPrimitives.ReadUInt16BigEndian(buffer[offset..(offset + 2)]);
            var size = BinaryPrimitives.ReadUInt16BigEndian(buffer[(offset + 2)..(offset + 4)]);
            offset += 4;
            if (offset + size > buffer.Length)
                break;

            if (type == XorMappedAddress && size >= 8 && buffer[offset + 1] == 0x01)
            {
                var port = BinaryPrimitives.ReadUInt16BigEndian(buffer[(offset + 2)..(offset + 4)])
                           ^ (ushort)(MagicCookie >> 16);
                var ip = BinaryPrimitives.ReadUInt32BigEndian(buffer[(offset + 4)..(offset + 8)])
                         ^ MagicCookie;
                mapping = $"{new IPAddress((uint)ip)}:{port}";
                return true;
            }
            if (type == MappedAddress && size >= 8 && buffer[offset + 1] == 0x01)
            {
                var port = BinaryPrimitives.ReadUInt16BigEndian(buffer[(offset + 2)..(offset + 4)]);
                mapping = $"{new IPAddress(buffer[(offset + 4)..(offset + 8)])}:{port}";
                return true;
            }

            offset += (size + 3) & ~3;
        }
        return true;
    }

    /// <summary>100.64.0.0/10 是运营商级 NAT 的标志，此外还包括常见私网段。</summary>
    private static bool IsPrivateMapping(string ipText)
    {
        if (!IPAddress.TryParse(ipText, out var address))
            return true;

        var b = address.GetAddressBytes();
        if (b.Length != 4)
            return true;

        return b[0] == 10
               || b[0] == 127
               || (b[0] == 172 && b[1] is >= 16 and <= 31)
               || (b[0] == 192 && b[1] == 168)
               || (b[0] == 100 && b[1] is >= 64 and <= 127)
               || b[0] is >= 224;
    }

    /// <summary>
    /// 用指定（已绑定、未 connect）的 UDP socket 查公网映射。
    /// 查询完该 socket 状态不变，可继续用于打洞。
    /// 查不到返回 null —— 调用方跳过即可，不能因此判失败。
    /// </summary>
    public static async Task<string?> QueryOnSocketAsync(
        Socket socket, CancellationToken ct, TimeSpan? timeout = null)
    {
        var result = await ProbeOnSocketAsync(socket, ct, timeout).ConfigureAwait(false);
        return result.Primary;
    }

    /// <summary>自建 socket 查询（供独立使用；打洞场景请用 <see cref="QueryOnSocketAsync"/>）。</summary>
    public static async Task<string?> QueryAsync(CancellationToken ct, TimeSpan? timeout = null)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        return await QueryOnSocketAsync(socket, ct, timeout).ConfigureAwait(false);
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
