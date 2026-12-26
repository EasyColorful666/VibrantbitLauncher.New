using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace VibrancyLink;

/// <summary>路由器上开出的固定公网映射。</summary>
internal sealed record PortMappingInfo(string ExternalIp, int ExternalPort, string Method);

/// <summary>
/// 自动端口映射：NAT-PMP（RFC 6886）优先，其次 UPnP IGD。
///
/// <para>
/// 为什么打洞还需要它：对称 NAT（NAT4）每次连不同目的都会换公网端口，
/// 双方没法预测对方端口，纯打洞在物理上过不去。若路由器允许自动开端口，
/// 把打洞 socket 的本地端口 1:1 映射成固定公网端口，对端就有了一个稳定入口 ——
/// 这是「无中继」前提下唯一能覆盖 NAT4 的办法（运营商级 CGNAT 不支持时仍需 EasyTier）。
/// </para>
///
/// <para>
/// 只接受<b>外部端口 == 打洞本地端口</b>的 1:1 映射：若路由器另分配了端口，
/// 对称 NAT 下我方主动外发仍会换成别的源端口，对端回包到这个入口到不了本机，
/// 这种映射对打洞没用。
/// </para>
///
/// <para>全程本地局域网操作，超时上限 2.5 秒，失败静默回退到原有 STUN 候选，不影响启动速度。</para>
/// </summary>
internal static class PortMapping
{
    private const int LifetimeSeconds = 3600;
    private const string Description = "VibrancyLink";

    public static async Task<PortMappingInfo?> TryMapAsync(int localPort, CancellationToken ct)
    {
        if (localPort is < 1 or > 65535)
            return null;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(2.5));

        try
        {
            var pmp = await NatPmpAsync(localPort, cts.Token).ConfigureAwait(false);
            if (pmp is not null)
                return pmp;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        catch
        {
            // 路由器不支持 NAT-PMP，继续试 UPnP
        }

        try
        {
            return await UpnpAsync(localPort, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    // ==================== NAT-PMP ====================

    private static async Task<PortMappingInfo?> NatPmpAsync(int localPort, CancellationToken ct)
    {
        var gateway = GetDefaultGateway();
        if (gateway is null)
            return null;

        using var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        udp.Bind(new IPEndPoint(IPAddress.Any, 0));
        udp.ReceiveTimeout = 700;

        var target = new IPEndPoint(gateway, 5351);
        var remote = (EndPoint)new IPEndPoint(IPAddress.Any, 0);
        var buffer = new byte[256];

        // 请求 1:1 映射（建议外部端口 = 本地端口）
        var request = new byte[12];
        request[0] = 0;                                      // version
        request[1] = 0;                                      // opcode = MAP
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(4, 2), (ushort)localPort);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(6, 2), (ushort)localPort);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(8, 4), LifetimeSeconds);

        for (var attempt = 0; attempt < 2 && !ct.IsCancellationRequested; attempt++)
        {
            try
            {
                await udp.SendToAsync(request, SocketFlags.None, target, ct).ConfigureAwait(false);
                var received = await udp.ReceiveFromAsync(buffer, SocketFlags.None, remote, ct)
                    .ConfigureAwait(false);

                if (received.ReceivedBytes < 16 || buffer[0] != 0 || buffer[1] != 128)
                    continue;

                var result = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(2, 2));
                var externalPort = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(8, 2));
                if (result != 0 || externalPort != localPort)
                    return null;   // 不是 1:1，对对称 NAT 没用

                var publicIp = await NatPmpPublicIpAsync(udp, target, remote, buffer, ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(publicIp) || IsPrivateIp(publicIp))
                    return null;

                return new PortMappingInfo(publicIp, localPort, "NAT-PMP");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                continue;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
            {
                continue;
            }
            catch (SocketException)
            {
                return null;
            }
            catch (IOException)
            {
                return null;
            }
        }

        return null;

        static async Task<string?> NatPmpPublicIpAsync(
            Socket udp, IPEndPoint target, EndPoint remote, byte[] buffer, CancellationToken ct)
        {
            var req = new byte[2];
            req[0] = 0;
            req[1] = 1;   // opcode = PUBLIC ADDRESS

            try
            {
                await udp.SendToAsync(req, SocketFlags.None, target, ct).ConfigureAwait(false);
                var r = await udp.ReceiveFromAsync(buffer, SocketFlags.None, remote, ct).ConfigureAwait(false);
                if (r.ReceivedBytes < 12 || buffer[0] != 0 || buffer[1] != 129)
                    return null;

                var result = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(2, 2));
                if (result != 0)
                    return null;

                return new IPAddress(buffer.AsSpan(8, 4)).ToString();
            }
            catch
            {
                return null;
            }
        }
    }

    // ==================== UPnP IGD ====================

    private static async Task<PortMappingInfo?> UpnpAsync(int localPort, CancellationToken ct)
    {
        var gateway = GetDefaultGateway();
        var internalIp = GetLocalIpForGateway(gateway);
        if (internalIp is null)
            return null;

        var location = await DiscoverUpnpAsync(ct).ConfigureAwait(false);
        if (location is null)
            return null;

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(1.2) };

        var (serviceType, controlUrl) = await ReadServiceAsync(http, location, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(serviceType) || string.IsNullOrEmpty(controlUrl))
            return null;

        var baseUri = new Uri(location);
        var controlUri = new Uri(baseUri, controlUrl);

        var addBody = Soap(serviceType, "AddPortMapping",
            "<NewRemoteHost></NewRemoteHost>" +
            $"<NewExternalPort>{localPort}</NewExternalPort>" +
            "<NewProtocol>UDP</NewProtocol>" +
            $"<NewInternalPort>{localPort}</NewInternalPort>" +
            $"<NewInternalClient>{internalIp}</NewInternalClient>" +
            "<NewEnabled>1</NewEnabled>" +
            $"<NewPortMappingDescription>{Description}</NewPortMappingDescription>" +
            $"<NewLeaseDuration>{LifetimeSeconds}</NewLeaseDuration>");

        var addResp = await PostSoapAsync(http, controlUri, serviceType, "AddPortMapping", addBody, ct)
            .ConfigureAwait(false);
        // ConflictInMappingEntry = 该端口已被本应用此前的映射占用（TTL 未到），对 1:1 映射而言等价于成功
        if (addResp is null
            || (addResp.Contains("<Fault", StringComparison.OrdinalIgnoreCase)
                && !addResp.Contains("ConflictInMappingEntry", StringComparison.OrdinalIgnoreCase)))
            return null;

        var ipBody = Soap(serviceType, "GetExternalIPAddress", string.Empty);
        var ipResp = await PostSoapAsync(http, controlUri, serviceType, "GetExternalIPAddress", ipBody, ct)
            .ConfigureAwait(false);
        if (ipResp is null)
            return null;

        var match = Regex.Match(ipResp, @"<NewExternalIPAddress>([^<]+)</NewExternalIPAddress>",
            RegexOptions.IgnoreCase);
        if (!match.Success || !IPAddress.TryParse(match.Groups[1].Value.Trim(), out var externalIp))
            return null;

        var text = externalIp.ToString();
        if (IsPrivateIp(text))
            return null;

        return new PortMappingInfo(text, localPort, "UPnP");
    }

    private static async Task<string?> DiscoverUpnpAsync(CancellationToken ct)
    {
        using var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        udp.Bind(new IPEndPoint(IPAddress.Any, 0));
        udp.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
            new MulticastOption(IPAddress.Parse("239.255.255.250"), IPAddress.Any));
        udp.ReceiveTimeout = 600;

        const string search =
            "M-SEARCH * HTTP/1.1\r\n" +
            "HOST: 239.255.255.250:1900\r\n" +
            "MAN: \"ssdp:discover\"\r\n" +
            "MX: 1\r\n" +
            "ST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n\r\n";
        var payload = Encoding.ASCII.GetBytes(search);
        var multicast = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
        var remote = (EndPoint)new IPEndPoint(IPAddress.Any, 0);
        var buffer = new byte[2048];

        for (var attempt = 0; attempt < 2 && !ct.IsCancellationRequested; attempt++)
        {
            try
            {
                await udp.SendToAsync(payload, SocketFlags.None, multicast, ct).ConfigureAwait(false);
                var r = await udp.ReceiveFromAsync(buffer, SocketFlags.None, remote, ct).ConfigureAwait(false);
                var text = Encoding.ASCII.GetString(buffer, 0, r.ReceivedBytes);
                var m = Regex.Match(text, @"(?im)^LOCATION\s*:\s*(\S+)");
                if (m.Success && Uri.TryCreate(m.Groups[1].Value.Trim(), UriKind.Absolute, out var uri))
                    return uri.ToString();
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                continue;
            }
            catch (SocketException)
            {
                continue;
            }
            catch (IOException)
            {
                continue;
            }
        }

        return null;
    }

    private static async Task<(string? ServiceType, string? ControlUrl)> ReadServiceAsync(
        HttpClient http, string location, CancellationToken ct)
    {
        var xml = await http.GetStringAsync(location, ct).ConfigureAwait(false);
        var doc = XDocument.Parse(xml);

        foreach (var service in doc.Descendants().Where(e => e.Name.LocalName == "service"))
        {
            var type = service.Elements().FirstOrDefault(e => e.Name.LocalName == "serviceType")?.Value;
            var control = service.Elements().FirstOrDefault(e => e.Name.LocalName == "controlURL")?.Value;

            if (type is null || control is null)
                continue;

            if (type.Contains("WANIPConnection", StringComparison.OrdinalIgnoreCase)
                || type.Contains("WANPPPConnection", StringComparison.OrdinalIgnoreCase))
            {
                return (type.Trim(), control.Trim());
            }
        }

        return (null, null);
    }

    private static string Soap(string serviceType, string action, string args)
        => "<?xml version=\"1.0\"?>" +
           "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
           "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
           "<s:Body>" +
           $"<u:{action} xmlns:u=\"{serviceType}\">{args}</u:{action}>" +
           "</s:Body></s:Envelope>";

    private static async Task<string?> PostSoapAsync(
        HttpClient http, Uri uri, string serviceType, string action, string body, CancellationToken ct)
    {
        using var content = new StringContent(body, Encoding.UTF8, "text/xml");
        content.Headers.Add("SOAPAction", $"\"{serviceType}#{action}\"");
        using var response = await http.PostAsync(uri, content, ct).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    // ==================== 本机网络信息 ====================

    private static IPAddress? GetDefaultGateway()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().GatewayAddresses)
                .Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork
                                     && !a.Equals(IPAddress.Any));
        }
        catch
        {
            return null;
        }
    }

    private static string? GetLocalIpForGateway(IPAddress? gateway)
    {
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(u => u.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork
                            && !IPAddress.IsLoopback(a)
                            && !a.Equals(IPAddress.Any))
                .ToList();

            if (gateway is not null)
            {
                var gw = gateway.GetAddressBytes();
                var sameSubnet = candidates.FirstOrDefault(a =>
                {
                    var b = a.GetAddressBytes();
                    return b.Length == gw.Length && b[0] == gw[0] && b[1] == gw[1] && b[2] == gw[2];
                });
                if (sameSubnet is not null)
                    return sameSubnet.ToString();
            }

            return candidates.FirstOrDefault()?.ToString();
        }
        catch
        {
            return null;
        }
    }

    private static bool IsPrivateIp(string ip)
    {
        if (!IPAddress.TryParse(ip, out var address))
            return true;

        var b = address.GetAddressBytes();
        if (b.Length != 4)
            return true;

        return b[0] == 10
               || b[0] == 127
               || (b[0] == 172 && b[1] is >= 16 and <= 31)
               || (b[0] == 192 && b[1] == 168)
               || (b[0] == 100 && b[1] is >= 64 and <= 127)   // CGNAT
               || b[0] is >= 224;                             // 组播/保留
    }
}
