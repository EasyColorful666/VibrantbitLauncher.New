using System.Net;
using System.Net.Sockets;
using VibrancyLink.Voice;

namespace VibrantbitLauncher.Services;

/// <summary>
/// EasyTier 虚拟网络语音：不依赖 V/ 语音码，也不需要打洞，
/// 直接把 20 ms 语音帧通过 EasyTier 虚拟网卡 UDP 单播给同一联机码里的在线成员。
///
/// <para>
/// 与文字聊天同一思路：每台机器监听同一个固定端口，按 EasyTier 成员列表里的虚拟 IP
/// 发给对方；收到的语音按来源 IP 分路进抖动缓冲，播放环混合后输出。
/// 音频采集/播放复用 <see cref="VoiceSession"/>（与「语音码直连」共用麦克风与音量偏好）。
/// </para>
/// </summary>
public sealed class EasyTierVoiceService : IDisposable
{
    /// <summary>语音统一监听端口；被占用时本机顺延，但发往对方永远用这个端口。</summary>
    public const int VoicePort = 39124;

    private const int PortProbeCount = 8;

    private readonly EasyTierService _easyTier;
    private readonly VoiceSession _voice;

    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private string _boundIp = string.Empty;
    private int _actualPort;
    private bool _disposed;

    public EasyTierVoiceService(EasyTierService easyTier, VoiceSession voice)
    {
        _easyTier = easyTier;
        _voice = voice;
        _easyTier.StateChanged += OnEasyTierStateChanged;
        _voice.Changed += OnVoiceChanged;
    }

    /// <summary>语音或组网状态变化（可能在后台线程，订阅方自行切回 UI 线程）。</summary>
    public event Action? Changed;

    /// <summary>当前是否正在进行 EasyTier 语音通话。</summary>
    public bool IsRunning { get; private set; }

    /// <summary>一句话状态；空串表示不显示。</summary>
    public string StatusText { get; private set; } = string.Empty;

    /// <summary>状态档位：Idle / Busy / Ready / Danger。</summary>
    public string StatusLevel { get; private set; } = "Idle";

    /// <summary>EasyTier 是否已组网并拿到虚拟 IP。</summary>
    public bool IsNetworkReady =>
        _easyTier.IsRunning && !string.IsNullOrWhiteSpace(_easyTier.LocalVirtualIp);

    /// <summary>当前网络里除自己以外的成员数。</summary>
    public int RemotePeerCount =>
        _easyTier.Peers.Count(p => !p.IsSelf && !string.IsNullOrWhiteSpace(p.Ipv4));

    /// <summary>本机实际绑定的语音端口（未启动为 0）。</summary>
    public int ListenPort => _actualPort;

    /// <summary>共享的语音采集/播放会话（与语音码直连共用音量、静音偏好）。</summary>
    public VoiceSession Voice => _voice;

    /// <summary>成员平均延迟文案（<c>24 ms</c>；未知为空）。</summary>
    public string RttText
    {
        get
        {
            double sum = 0;
            var count = 0;
            foreach (var peer in _easyTier.Peers)
            {
                if (peer.IsSelf || peer.Latency < 0)
                    continue;

                sum += peer.Latency;
                count++;
            }

            return count > 0 ? $"{sum / count:F0} ms" : string.Empty;
        }
    }

    /// <summary>开始 EasyTier 语音通话。组网未就绪、端口被占或没有音频设备时返回 false 并给出原因。</summary>
    public bool Start()
    {
        if (_disposed)
            return false;
        if (IsRunning)
            return true;

        if (!_easyTier.IsRunning)
        {
            SetStatus("Idle", "EasyTier 联机服务未启动：先到「多人」页启动服务，再回来开语音。");
            return false;
        }

        if (string.IsNullOrWhiteSpace(_easyTier.LocalVirtualIp))
        {
            SetStatus("Busy", "正在加入虚拟网络，稍等片刻再开始语音。");
            return false;
        }

        if (!_voice.IsSupported)
        {
            SetStatus("Danger", "当前系统暂不支持内置语音（Windows 可用）");
            return false;
        }

        if (!TryBind(_easyTier.LocalVirtualIp, out var boundIp))
        {
            SetStatus("Danger", $"语音端口（{VoicePort}）被其他程序占用，无法开始语音。关掉占用端口的程序后重试。");
            return false;
        }

        _boundIp = boundIp;
        _cts = new CancellationTokenSource();
        IsRunning = true;

        _voice.AttachSender(SendToPeers);
        _ = Task.Run(() => ReceiveLoopAsync(_udp!, _cts.Token), CancellationToken.None);

        if (!_voice.Start())
        {
            var reason = _voice.StatusText;
            StopInternal(resetVoice: true);
            SetStatus("Danger", reason);
            return false;
        }

        RefreshStatus();
        return true;
    }

    /// <summary>停止 EasyTier 语音通话（幂等）。</summary>
    public void Stop()
    {
        if (_disposed)
            return;

        StopInternal(resetVoice: true);
        SetStatus("Idle", string.Empty);
    }

    /// <summary>开启或关闭本次 EasyTier 语音通话的采集/播放（用户手动关闭后需手动再开）。</summary>
    public void SetVoiceEnabled(bool enabled)
    {
        if (!IsRunning)
            return;

        if (enabled)
        {
            _voice.Start();
        }
        else if (_voice.IsActive)
        {
            _voice.Stop();
        }

        NotifyChanged();
    }

    private bool TryBind(string localIp, out string boundIp)
    {
        boundIp = string.Empty;

        if (IPAddress.TryParse(localIp.Trim(), out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
        {
            for (var offset = 0; offset < PortProbeCount; offset++)
            {
                if (TryBindAddress(new IPEndPoint(ip, VoicePort + offset)))
                {
                    boundIp = ip.ToString();
                    return true;
                }
            }
        }

        // 虚拟网卡地址上绑不上时退回监听所有地址；收到的包仍按成员 IP 过滤
        for (var offset = 0; offset < PortProbeCount; offset++)
        {
            if (TryBindAddress(new IPEndPoint(IPAddress.Any, VoicePort + offset)))
                return true;
        }

        return false;
    }

    private bool TryBindAddress(IPEndPoint endpoint)
    {
        try
        {
            var udp = new UdpClient(endpoint);
            udp.Client.ReceiveBufferSize = 256 * 1024;
            _udp = udp;
            _actualPort = endpoint.Port;
            return true;
        }
        catch (SocketException)
        {
            // 端口被别的程序占了，试下一个
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private void SendToPeers(byte[] packet)
    {
        var sender = _udp;
        if (sender is null)
            return;

        foreach (var peer in _easyTier.Peers)
        {
            if (peer.IsSelf || string.IsNullOrWhiteSpace(peer.Ipv4))
                continue;

            if (!IPAddress.TryParse(peer.Ipv4.Trim(), out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
                continue;

            try
            {
                sender.Send(packet, packet.Length, new IPEndPoint(ip, VoicePort));
            }
            catch (SocketException ex)
            {
                Serilog.Log.Debug(ex, "EasyTier 语音发送失败：{Target}", peer.Ipv4);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }
    }

    private async Task ReceiveLoopAsync(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                var remote = result.RemoteEndPoint.Address;
                if (!IsPeerAddress(remote))
                    continue;

                _voice.FeedDatagram(remote.ToString(), result.Buffer);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex)
            {
                // Windows 上先发后收不可达地址可能触发 10054，不该把监听循环打死
                if (ex.SocketErrorCode == SocketError.ConnectionReset)
                    continue;

                Serilog.Log.Debug(ex, "EasyTier 语音接收异常");
                try
                {
                    await Task.Delay(200, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    /// <summary>只接收当前虚拟网络成员发来的语音包，避免虚拟网段里其他程序误撞端口。</summary>
    private bool IsPeerAddress(IPAddress address)
    {
        foreach (var peer in _easyTier.Peers)
        {
            if (peer.IsSelf || string.IsNullOrWhiteSpace(peer.Ipv4))
                continue;

            if (IPAddress.TryParse(peer.Ipv4.Trim(), out var ip) && ip.Equals(address))
                return true;
        }

        return false;
    }

    private void StopInternal(bool resetVoice)
    {
        IsRunning = false;

        var cts = _cts;
        _cts = null;
        try { cts?.Cancel(); } catch { /* 已取消 */ }
        try { cts?.Dispose(); } catch { /* 已释放 */ }

        var udp = _udp;
        _udp = null;
        try { udp?.Dispose(); } catch { /* 已释放 */ }

        _actualPort = 0;
        _boundIp = string.Empty;

        if (resetVoice)
        {
            _voice.AttachSender(null);
            _voice.Stop();
        }

        NotifyChanged();
    }

    private void RefreshStatus()
    {
        if (!IsRunning)
        {
            SetStatus("Idle", string.Empty);
            return;
        }

        var peers = RemotePeerCount;
        if (peers <= 0)
            SetStatus("Busy", "EasyTier 语音已就绪，等待好友加入…");
        else
            SetStatus("Ready", $"EasyTier 语音已连接，{peers} 位好友在线，直接说话就行。");
    }

    private void OnEasyTierStateChanged()
    {
        if (IsRunning)
        {
            // 虚拟网络停了、IP 还没拿到或地址变了：当前 socket 已经失效，结束这次通话
            var currentIp = (_easyTier.LocalVirtualIp ?? string.Empty).Trim();
            var ipChanged = _boundIp.Length > 0
                && !string.Equals(_boundIp, currentIp, StringComparison.Ordinal);

            if (!_easyTier.IsRunning || currentIp.Length == 0 || ipChanged)
            {
                var message = _easyTier.IsRunning
                    ? "虚拟网络地址已变化，语音通话已停止，请重新开始。"
                    : "EasyTier 联机服务已停止，语音通话已结束。";

                StopInternal(resetVoice: true);
                SetStatus(_easyTier.IsRunning ? "Busy" : "Idle", message);
                return;
            }

            RefreshStatus();
            return;
        }

        NotifyChanged();
    }

    private void OnVoiceChanged() => NotifyChanged();

    private void SetStatus(string level, string text)
    {
        if (string.Equals(StatusLevel, level, StringComparison.Ordinal)
            && string.Equals(StatusText, text, StringComparison.Ordinal))
            return;

        if (text.Length > 0)
            Serilog.Log.Information("EasyTier 语音：{Level} — {Text}", level, text);

        StatusLevel = level;
        StatusText = text;
        NotifyChanged();
    }

    private void NotifyChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { Serilog.Log.Debug(ex, "EasyTier 语音状态通知失败"); }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _easyTier.StateChanged -= OnEasyTierStateChanged;
        _voice.Changed -= OnVoiceChanged;
        StopInternal(resetVoice: true);
    }
}
