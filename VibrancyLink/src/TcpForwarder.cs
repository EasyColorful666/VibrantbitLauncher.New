using System.Net;
using System.Net.Sockets;

namespace VibrancyLink;

/// <summary>
/// 把打洞隧道接到本机 TCP 世界的两个帮手。
///
/// <para>
/// 房客侧：本地开一个 <c>127.0.0.1</c> 监听，Minecraft 连它，字节进隧道 ——
/// 游戏的多人游戏列表 / 直接连接照常工作，无需虚拟网卡。
/// 房主侧：隧道里进来的字节转发给本机游戏真实监听的端口。
/// </para>
/// </summary>
public static class TcpForwarder
{
    /// <summary>
    /// 起本地监听并逐条转发到隧道。
    /// <paramref name="openTunnel"/> 在每条 TCP 连接建立时调用（返回当次的隧道流），
    /// 隧道流结束（对端关 / 打洞失败）时本地连接跟着关。
    /// 返回实际绑定的端口（首选被占时顺延到下一个可用端口）。
    /// </summary>
    public static async Task<int> ForwardAsync(
        int preferredPort,
        Func<CancellationToken, Task<Stream>> openTunnel,
        CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Loopback, preferredPort);

        try
        {
            listener.Start();
        }
        catch (SocketException)
        {
            // 首选端口被占（本机可能已经开了真服务器）：顺延着挑一个
            var bound = false;
            for (var candidate = preferredPort + 1; candidate < preferredPort + 64 && !bound; candidate++)
            {
                try
                {
                    listener = new TcpListener(IPAddress.Loopback, candidate);
                    listener.Start();
                    bound = true;
                }
                catch (SocketException)
                {
                    // 继续试下一个
                }
            }

            if (!bound)
                throw;
        }

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        _ = Task.Run(() => AcceptLoopAsync(listener, openTunnel, ct), CancellationToken.None);

        await Task.CompletedTask;
        return port;
    }

    private static async Task AcceptLoopAsync(
        TcpListener listener,
        Func<CancellationToken, Task<Stream>> openTunnel,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                continue;
            }

            _ = Task.Run(() => PumpClientAsync(client, openTunnel, ct), CancellationToken.None);
        }

        try { listener.Stop(); } catch { /* 已停 */ }
    }

    private static async Task PumpClientAsync(
        TcpClient client,
        Func<CancellationToken, Task<Stream>> openTunnel,
        CancellationToken ct)
    {
        using (client)
        {
            Stream tunnel;

            try
            {
                tunnel = await openTunnel(ct).ConfigureAwait(false);
            }
            catch
            {
                // 隧道开不出来（打洞失败 / 对方不在线）：本地连接直接关，游戏会提示连接失败
                return;
            }

            client.NoDelay = true;

            // 游戏客户端退出只关这条 TCP；隧道要留着等下次连接，不能跟着关
            await PumpAsync(client.GetStream(), tunnel, ct, closeA: true, closeB: false)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 房主侧：把隧道流转发给本机游戏的监听端口（每条游戏连接一次）。
    /// 先等隧道上真正出现数据再连游戏，避免空连着被 MC 握手超时掐掉。
    /// </summary>
    public static async Task ForwardToLoopbackAsync(
        Stream tunnel,
        int targetPort,
        CancellationToken ct)
    {
        // 隧道保活 PING 不会进 ReadAsync，所以这里读到的就是 MC 握手/数据包。
        // 用链接 CTS 直接取消原读取（而不是 WaitAsync 丢下原任务），
        // 避免隧道随后关闭时 ChannelClosedException 变成未观察异常。
        var first = new byte[4096];
        int firstLen;
        using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            readCts.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                firstLen = await tunnel.ReadAsync(first, readCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return;   // 15 秒内没人连进来，让宿主重扫端口
            }
            catch (Exception ex) when (ex is System.Threading.Channels.ChannelClosedException
                or IOException or ObjectDisposedException)
            {
                return;   // 隧道已关
            }
        }

        if (firstLen == 0)
            return;   // 隧道已关

        using var upstream = new TcpClient();

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            await upstream.ConnectAsync(IPAddress.Loopback, targetPort, timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            // 游戏还没开世界 / 世界刚关：不关隧道，等宿主下一轮重扫端口
            return;
        }

        upstream.NoDelay = true;
        var upstreamStream = upstream.GetStream();
        await upstreamStream.WriteAsync(first.AsMemory(0, firstLen), ct).ConfigureAwait(false);

        // 游戏关掉世界只关这条 TCP；隧道继续保活等下一次开房
        await PumpAsync(tunnel, upstreamStream, ct, closeA: false, closeB: true)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 双向搬运：任一边结束就掐掉另一边。
    /// <paramref name="closeA"/>/<paramref name="closeB"/> 分别控制该方向结束时是否关闭对端流 ——
    /// 隧道侧传 false，避免一次游戏连接断开就把整条 P2P 隧道关掉。
    /// </summary>
    public static async Task PumpAsync(Stream a, Stream b, CancellationToken ct,
        bool closeA = true, bool closeB = true)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var aToB = CopyAsync(a, b, linked.Token, closeB);
        var bToA = CopyAsync(b, a, linked.Token, closeA);

        await Task.WhenAny(aToB, bToA).ConfigureAwait(false);

        try { linked.Cancel(); } catch { /* 已取消 */ }

        await Task.WhenAny(Task.WhenAll(aToB, bToA), Task.Delay(1000)).ConfigureAwait(false);
    }

    private static async Task CopyAsync(Stream from, Stream to, CancellationToken ct, bool closeDestination)
    {
        try
        {
            await from.CopyToAsync(to, ct).ConfigureAwait(false);
        }
        catch
        {
            // 对端关闭是常态
        }

        if (closeDestination)
        {
            try { to.Close(); } catch { /* 已关 */ }
        }
    }
}
