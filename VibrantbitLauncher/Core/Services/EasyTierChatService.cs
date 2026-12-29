using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace VibrantbitLauncher.Services;

/// <summary>一条 EasyTier 文字聊天消息。</summary>
public sealed class EasyTierChatMessage
{
    public string Id { get; init; } = string.Empty;
    public string SenderId { get; init; } = string.Empty;
    public string SenderName { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public DateTimeOffset Time { get; init; }
    public bool IsSelf { get; init; }

    /// <summary>消息头：自己显示「我」，对方显示昵称，后面跟时分。</summary>
    public string HeaderText =>
        $"{(IsSelf ? "我" : (string.IsNullOrWhiteSpace(SenderName) ? "好友" : SenderName))} · {Time.ToLocalTime():HH:mm}";
}

/// <summary>
/// EasyTier 文字聊天：不经过任何服务器，直接在 EasyTier 虚拟网卡上
/// 向同一联机码的成员虚拟 IP 单播 UDP 数据报。
///
/// <para>
/// 每台机器监听同一个固定端口；消息带随机 ID 去重，发送者 ID 持久化在本机设置里
/// （同一台电脑发的包绕回来也能认出来）。文本限制 800 字，足以塞进单个数据报。
/// </para>
/// </summary>
public sealed class EasyTierChatService : IDisposable
{
    /// <summary>聊天统一监听端口；被占用时本机顺延，但发往对方永远用这个端口。</summary>
    public const int ChatPort = 39123;

    private const int MaxTextLength = 800;
    private const int MaxMessages = 300;
    private const int MaxSeenIds = 2000;
    private const string WireTag = "vbl-chat-1";

    private static readonly JsonSerializerOptions WireJson = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly EasyTierService _easyTier;
    private readonly object _gate = new();
    private readonly List<EasyTierChatMessage> _messages = new();
    private readonly Queue<string> _seenOrder = new();
    private readonly HashSet<string> _seenIds = new(StringComparer.Ordinal);

    private UdpClient? _udp;
    private UdpClient? _sendFallback;
    private CancellationTokenSource? _cts;
    private int _actualPort;
    private bool _started;
    private bool _disposed;
    private string? _selfId;

    public EasyTierChatService(EasyTierService easyTier)
    {
        _easyTier = easyTier;
        _easyTier.StateChanged += OnEasyTierStateChanged;
    }

    /// <summary>消息或状态变化（可能在后台线程，订阅方自行切回 UI 线程）。</summary>
    public event Action? Changed;

    /// <summary>收到或自己发出一条新消息。</summary>
    public event Action<EasyTierChatMessage>? MessageReceived;

    /// <summary>本机聊天监听是否已绑定成功。</summary>
    public bool IsListening => _udp is not null;

    /// <summary>EasyTier 是否已组网并且拿到了虚拟 IP（可以收发）。</summary>
    public bool IsNetworkReady =>
        _easyTier.IsRunning && !string.IsNullOrWhiteSpace(_easyTier.LocalVirtualIp);

    /// <summary>当前网络里除自己以外的成员数。</summary>
    public int RemotePeerCount =>
        _easyTier.Peers.Count(p => !p.IsSelf && !string.IsNullOrWhiteSpace(p.Ipv4));

    /// <summary>本机实际绑定的聊天端口（未启动为 0）。</summary>
    public int ListenPort => _actualPort;

    /// <summary>昵称：未设置时用电脑用户名。</summary>
    public string Nickname
    {
        get
        {
            var saved = SettingsService.Current.ChatNickname;
            if (!string.IsNullOrWhiteSpace(saved))
                return saved.Trim();
            return string.IsNullOrWhiteSpace(Environment.UserName) ? "玩家" : Environment.UserName;
        }
        set
        {
            var value2 = (value ?? string.Empty).Trim();
            if (value2.Length > 20)
                value2 = value2[..20];
            if (string.Equals(SettingsService.Current.ChatNickname, value2, StringComparison.Ordinal))
                return;
            SettingsService.Current.ChatNickname = value2;
            SettingsService.Save();
            NotifyChanged();
        }
    }

    /// <summary>消息快照（按时间从旧到新）。</summary>
    public IReadOnlyList<EasyTierChatMessage> Messages
    {
        get
        {
            lock (_gate)
                return _messages.ToArray();
        }
    }

    /// <summary>
    /// 开始监听。页面打开时调用一次；监听端口绑定失败时会记下状态，之后可再试。
    /// </summary>
    public void EnsureStarted()
    {
        if (_disposed || _started)
            return;

        if (!TryBind())
        {
            NotifyChanged();
            return;
        }

        _started = true;
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => ReceiveLoopAsync(_udp!, _cts.Token), CancellationToken.None);
        NotifyChanged();
    }

    private bool TryBind()
    {
        if (_udp is not null)
            return true;

        for (var offset = 0; offset < 8; offset++)
        {
            var port = ChatPort + offset;
            try
            {
                var udp = new UdpClient(new IPEndPoint(IPAddress.Any, port))
                {
                    EnableBroadcast = false
                };
                udp.Client.ReceiveBufferSize = 256 * 1024;
                _udp = udp;
                _actualPort = port;
                return true;
            }
            catch (SocketException)
            {
                // 端口被别的程序占了，试下一个
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }
        return false;
    }

    /// <summary>清空聊天记录（本地显示层与缓存一起清）。</summary>
    public void Clear()
    {
        lock (_gate)
            _messages.Clear();
        NotifyChanged();
    }

    /// <summary>
    /// 发送一条文字消息。返回是否真的发出（没有组网或没有其他成员时返回 false）。
    /// </summary>
    public bool Send(string text)
    {
        text = (text ?? string.Empty).Trim();
        if (text.Length == 0)
            return false;
        if (text.Length > MaxTextLength)
            text = text[..MaxTextLength];

        EnsureStarted();

        var targets = PeerEndpoints();
        if (targets.Count == 0)
            return false;

        var message = new EasyTierChatMessage
        {
            Id = Guid.NewGuid().ToString("N"),
            SenderId = EnsureSelfId(),
            SenderName = Nickname,
            Text = text,
            Time = DateTimeOffset.Now,
            IsSelf = true
        };

        Remember(message.Id);
        Append(message);

        var payload = JsonSerializer.SerializeToUtf8Bytes(new WireMessage
        {
            T = WireTag,
            Id = message.Id,
            Sid = message.SenderId,
            Name = message.SenderName,
            Text = message.Text,
            Ts = message.Time.ToUnixTimeMilliseconds()
        }, WireJson);

        foreach (var target in targets)
            SendTo(payload, target);

        MessageReceived?.Invoke(message);
        NotifyChanged();
        return true;
    }

    private List<IPEndPoint> PeerEndpoints()
    {
        var list = new List<IPEndPoint>();
        foreach (var peer in _easyTier.Peers)
        {
            if (peer.IsSelf || string.IsNullOrWhiteSpace(peer.Ipv4))
                continue;
            if (!IPAddress.TryParse(peer.Ipv4.Trim(), out var ip))
                continue;
            if (ip.AddressFamily != AddressFamily.InterNetwork)
                continue;

            var endpoint = new IPEndPoint(ip, ChatPort);
            if (!list.Contains(endpoint))
                list.Add(endpoint);
        }
        return list;
    }

    private void SendTo(byte[] payload, IPEndPoint target)
    {
        try
        {
            var sender = _udp ?? (_sendFallback ??= new UdpClient(AddressFamily.InterNetwork));
            sender.Send(payload, payload.Length, target);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            Serilog.Log.Debug(ex, "EasyTier 文字聊天发送失败：{Target}", target);
        }
    }

    private async Task ReceiveLoopAsync(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                HandleDatagram(result.Buffer);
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
                // Windows 上先发后收某个不可达地址可能触发 10054，不该把监听循环打死
                if (ex.SocketErrorCode == SocketError.ConnectionReset)
                    continue;

                Serilog.Log.Debug(ex, "EasyTier 文字聊天接收异常");
                await Task.Delay(200, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private void HandleDatagram(byte[] buffer)
    {
        WireMessage? wire;
        try
        {
            wire = JsonSerializer.Deserialize<WireMessage>(buffer, WireJson);
        }
        catch (JsonException)
        {
            return;
        }

        if (wire is null || wire.T != WireTag)
            return;
        if (string.IsNullOrWhiteSpace(wire.Id) || string.IsNullOrWhiteSpace(wire.Text))
            return;
        if (string.Equals(wire.Sid, EnsureSelfId(), StringComparison.Ordinal))
            return;   // 自己发的包绕回来

        // JSON 解析与下面写入之间仍可能收到重放，先在锁内判重
        lock (_gate)
        {
            if (_seenIds.Contains(wire.Id))
                return;
        }

        var text = wire.Text.Trim();
        if (text.Length > MaxTextLength)
            text = text[..MaxTextLength];

        var name = (wire.Name ?? string.Empty).Trim();
        if (name.Length > 20)
            name = name[..20];

        DateTimeOffset time;
        try
        {
            time = wire.Ts > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(wire.Ts).ToLocalTime()
                : DateTimeOffset.Now;
        }
        catch (ArgumentOutOfRangeException)
        {
            time = DateTimeOffset.Now;
        }

        var message = new EasyTierChatMessage
        {
            Id = wire.Id,
            SenderId = wire.Sid ?? string.Empty,
            SenderName = name.Length > 0 ? name : "好友",
            Text = text,
            Time = time,
            IsSelf = false
        };

        if (!Remember(message.Id))
            return;

        Append(message);
        MessageReceived?.Invoke(message);
        NotifyChanged();
    }

    private bool Remember(string id)
    {
        lock (_gate)
        {
            if (!_seenIds.Add(id))
                return false;

            _seenOrder.Enqueue(id);
            while (_seenOrder.Count > MaxSeenIds)
                _seenIds.Remove(_seenOrder.Dequeue());
            return true;
        }
    }

    private void Append(EasyTierChatMessage message)
    {
        lock (_gate)
        {
            _messages.Add(message);
            while (_messages.Count > MaxMessages)
                _messages.RemoveAt(0);
        }
    }

    private string EnsureSelfId()
    {
        if (!string.IsNullOrWhiteSpace(_selfId))
            return _selfId;

        var saved = SettingsService.Current.ChatSelfId;
        if (string.IsNullOrWhiteSpace(saved))
        {
            saved = Guid.NewGuid().ToString("N");
            SettingsService.Current.ChatSelfId = saved;
            SettingsService.Save();
        }
        _selfId = saved;
        return saved;
    }

    private void OnEasyTierStateChanged() => NotifyChanged();

    private void NotifyChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { Serilog.Log.Debug(ex, "EasyTier 文字聊天状态通知失败"); }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _easyTier.StateChanged -= OnEasyTierStateChanged;
        try { _cts?.Cancel(); } catch { /* 已取消 */ }
        try { _udp?.Dispose(); } catch { /* 已释放 */ }
        try { _sendFallback?.Dispose(); } catch { /* 已释放 */ }
        try { _cts?.Dispose(); } catch { /* 已释放 */ }
        _udp = null;
        _sendFallback = null;
        _cts = null;
    }

    private sealed class WireMessage
    {
        public string T { get; set; } = string.Empty;
        public string Id { get; set; } = string.Empty;
        public string Sid { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public long Ts { get; set; }
    }
}
