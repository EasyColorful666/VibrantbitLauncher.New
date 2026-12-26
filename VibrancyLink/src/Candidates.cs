using System.Net;
using System.Net.Sockets;

namespace VibrancyLink;

/// <summary>
/// 本机候选地址：打洞要拿的「局域网地址 + 打洞端口」。
/// 只取 IPv4 单播地址（IPv6 与回环对打洞没帮助）。
/// </summary>
public static class Candidates
{
    /// <summary>收集本机所有 IPv4 地址拼上端口，形如 <c>192.168.1.5:52104</c>。</summary>
    public static IReadOnlyList<string> GetLocal(int port)
    {
        var list = new List<string>();

        try
        {
            foreach (var address in Dns.GetHostAddresses(Dns.GetHostName()))
            {
                AddIfUsable(list, address, port);
            }
        }
        catch
        {
            // 主机名解析不出来就算了，下面还有网卡兜底
        }

        try
        {
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up)
                    continue;

                foreach (var info in nic.GetIPProperties().UnicastAddresses)
                    AddIfUsable(list, info.Address, port);
            }
        }
        catch
        {
            // 网卡枚举失败不影响主流程
        }

        return list;
    }

    private static void AddIfUsable(List<string> list, IPAddress address, int port)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
            return;

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any))
            return;

        var text = address.ToString();
        if (!list.Contains(text))
            list.Add($"{text}:{port}");
    }

    /// <summary>把信令给的候选串解析成端点；解析不了的丢弃。</summary>
    public static IReadOnlyList<IPEndPoint> Parse(IEnumerable<string> raw)
    {
        var list = new List<IPEndPoint>();

        foreach (var item in raw)
        {
            if (IPEndPoint.TryParse(item, out var endpoint)
                && endpoint.Address.AddressFamily == AddressFamily.InterNetwork)
            {
                list.Add(endpoint);
            }
        }

        return list;
    }
}
