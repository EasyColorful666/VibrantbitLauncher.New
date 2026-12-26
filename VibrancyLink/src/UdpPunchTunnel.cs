using System.Net;
using System.Net.Sockets;

namespace VibrancyLink;

/// <summary>
/// UDP 打洞隧道：一个本地 UDP socket，先向对端候选地址对发握手包打洞，
/// 打通后整条会话走它（加密包 ⇄ 可靠流）。
///
/// <para>
/// 打洞阶段发的是明文 HELLO/AUTH（见 <see cref="TunnelHandshake"/>），
/// 双方同时对发才能在 NAT 上把洞顶开；任一候选通了就锁定那个端点。
/// 打洞失败（超时/码不对）抛 <see cref="PunchException"/>。
/// </para>
/// </summary>
public sealed class UdpPunchTunnel : IAsyncDisposable
{
    private const int HelloIntervalMs = 70;
    private const int FanoutIntervalMs = 250;
    private const int RefreshIntervalMs = 4000;
    private const int PostEstablishRecvTimeoutMs = 200;
    private const int MaxDatagramSize = 1600;

    private readonly Socket _udp = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly VRoomCode _room;
    private readonly bool _isHost;
    private readonly IPEndPoint _localEndPoint;
    private readonly HashSet<IPEndPoint> _selfEndPoints;
    private readonly HashSet<string> _stunPending = new(StringComparer.Ordinal);
    private IReadOnlyList<IPEndPoint> _candidates = Array.Empty<IPEndPoint>();

    private TunnelCrypto? _crypto;
    private ReliableStream? _stream;
    private IPEndPoint? _peer;
    private readonly object _peerGate = new();
    private readonly List<IPEndPoint> _peerCandidates = new();
    private long _lastFanout;
    private bool _disposed;

    private byte[] _localNonce = TunnelHandshake.NewNonce();
    private byte[]? _remoteNonce;
    private byte[]? _remoteAuth;
    private IPEndPoint? _lastHelloFrom;

    private readonly TaskCompletionSource<ReliableStream> _established =
        new(TaskCreationOptions.RunContinuationsAsynchronously);


    /// <summary>收到的远端包里最后见到的时间，判死用。</summary>
    private long _lastTraffic = Environment.TickCount64;

    public UdpPunchTunnel(VRoomCode room, bool isHost)
    {
        _room = room;
        _isHost = isHost;

        _udp.Bind(new IPEndPoint(IPAddress.Any, 0));
        _localEndPoint = (IPEndPoint)_udp.LocalEndPoint!;
        // 两端都在 192.168.1.x / 192.168.0.x 这类常见网段时，对端局域网候选
        // 很可能正好指到本机自己；不排除就会把自发的 HELLO 当成对方，锁死握手。
        _selfEndPoints = new HashSet<IPEndPoint>(Candidates.GetLocal(_localEndPoint.Port)
            .Select(text => IPEndPoint.TryParse(text, out var ep) ? ep : null)
            .Where(ep => ep is not null)!);
        _udp.EnableBroadcast = false;
        // MC 区块/资源包是突发大流量：放大 socket 缓冲，避免瞬时拥塞丢包触发 ARQ 重传
        _udp.SendBufferSize = 512 * 1024;
        _udp.ReceiveBufferSize = 1024 * 1024;
        DisableUdpConnectionReset();

        // PunchAsync 只 await WhenAny，_established 若先失败必须有人观察它的异常，
        // 否则 CLR 终结线程会报「未观察的任务异常」。
        _ = _established.Task.ContinueWith(
            t => { _ = t.Exception; },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// 关掉 Windows UDP 的「ICMP 端口不可达 → WSAECONNRESET(10054)」行为。
    ///
    /// <para>
    /// 打洞时会向所有候选地址对发 HELLO，其中某个过期候选/已关端口会回 ICMP 不可达；
    /// Windows 默认把这条错误挂到 UDP socket 上，让下一次 <c>ReceiveFromAsync</c> 直接
    /// 抛 10054。若不关掉，收发环会在连上后几秒被一个无关候选彻底打死，
    /// 双方随后因收不到心跳而同时断开。
    /// </para>
    /// </summary>
    private void DisableUdpConnectionReset()
    {
        if (!OperatingSystem.IsWindows())
            return;

        // SIO_UDP_CONNRESET = IOC_IN | IOC_VENDOR | 12
        const int sioUdpConnReset = unchecked((int)0x9800000C);
        try
        {
            _udp.IOControl(sioUdpConnReset, new byte[] { 0 }, null);
        }
        catch
        {
            // 个别平台/驱动不支持时，下面的 SocketException 兜底继续兜住 10054
        }
    }

    /// <summary>本机打洞端口的候选（局域网地址 + STUN 测到的公网地址）。</summary>
    public IReadOnlyList<string> LocalCandidates =>
        _publicCandidates ?? Candidates.GetLocal(((IPEndPoint)_udp.LocalEndPoint!).Port);

    /// <summary>
    /// 用打洞的同一个 socket 测公网 UDP 映射，并补进 <see cref="LocalCandidates"/>。
    /// 必须在报名前调用 —— 这样候选能直接写进 hi 消息，对方第一次收到 peer 就带齐地址。
    /// 测不到也无所谓（返回 false），纯局域网照样打。
    /// </summary>
    public async Task<bool> AddPublicCandidateAsync(CancellationToken ct)
    {
        try
        {
            var localPort = _localEndPoint.Port;
            var current = Candidates.GetLocal(localPort).ToList();

            // 路由器开端口与 STUN 用各自独立的 socket，可以并行，不拖慢启动
            var mappingTask = PortMapping.TryMapAsync(localPort, ct);
            var stunTask = StunClient.ProbeOnSocketAsync(_udp, ct);
            await Task.WhenAll(mappingTask, stunTask).ConfigureAwait(false);

            var mapping = mappingTask.Result;
            _stunResult = stunTask.Result;

            if (mapping is not null)
            {
                _portMapping = mapping;
                var fixedEntry = $"{mapping.ExternalIp}:{mapping.ExternalPort}";
                if (!current.Contains(fixedEntry))
                    current.Add(fixedEntry);
            }

            foreach (var publicMapping in _stunResult.Mappings)
            {
                if (!string.IsNullOrEmpty(publicMapping) && !current.Contains(publicMapping))
                    current.Add(publicMapping);
            }

            _publicCandidates = current;
            return mapping is not null || _stunResult.Primary is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 只刷新 STUN 映射（不重做路由器端口映射），用于等待对方和打洞阶段保活。
    /// 运营商 CGNAT/家用路由器的 UDP 映射常在 30 秒后回收，映射一过期，
    /// 对方发到旧端口的 HELLO 就全丢了，表现为「一直打洞超时」。
    /// </summary>
    public async Task RefreshNatAsync(CancellationToken ct)
    {
        try
        {
            var localPort = _localEndPoint.Port;
            var result = await StunClient.ProbeOnSocketAsync(_udp, ct, TimeSpan.FromSeconds(1.4))
                .ConfigureAwait(false);
            if (result.Primary is null)
                return;

            _stunResult = result;
            var current = (_publicCandidates ?? Candidates.GetLocal(localPort)).ToList();
            foreach (var mapping in result.Mappings)
            {
                if (!current.Contains(mapping))
                    current.Add(mapping);
            }

            if (_portMapping is not null)
            {
                var fixedEntry = $"{_portMapping.ExternalIp}:{_portMapping.ExternalPort}";
                if (!current.Contains(fixedEntry))
                    current.Add(fixedEntry);
            }

            _publicCandidates = current;
        }
        catch
        {
            // 刷新失败不影响已有候选，下一轮再试
        }
    }

    /// <summary>
    /// 打洞期间只发 STUN 请求，不接收：接收口由 <see cref="ReceiveLoopAsync"/> 独占，
    /// 响应在接收循环里由 <see cref="StunClient.TryParseResponse"/> 认领。
    /// 这样刷新 NAT 映射时不会把对方发来的 HELLO/AUTH 当无关包丢掉。
    /// </summary>
    private async Task SendStunRefreshAsync(CancellationToken ct)
    {
        try
        {
            _stunPending.Clear();
            var ids = await StunClient.SendProbesOnSocketAsync(_udp, ct, TimeSpan.FromSeconds(1.2))
                .ConfigureAwait(false);
            foreach (var id in ids)
                _stunPending.Add(id);

            // 发包本身也能给 NAT 映射续租，即便 STUN 响应丢了也有用
            Diagnostics?.Invoke("已发送 NAT 映射续租探测");
        }
        catch
        {
            // 刷新失败不影响已有候选，下一轮再试
        }
    }

    private void RecordStunMapping(string mapping)
    {
        var localPort = _localEndPoint.Port;
        var current = (_publicCandidates ?? Candidates.GetLocal(localPort)).ToList();
        if (!current.Contains(mapping))
            current.Add(mapping);
        _publicCandidates = current;

        var list = _stunResult?.Mappings.ToList() ?? new List<string>();
        if (!list.Contains(mapping))
            list.Add(mapping);
        var distinctPorts = list.Select(m => m[(m.LastIndexOf(':') + 1)..])
            .Distinct(StringComparer.Ordinal).Count();
        _stunResult = new StunClient.StunProbeResult(
            list,
            distinctPorts > 1,
            list.Any(m => IsPrivateCandidate(m.Split(':')[0])));

        Diagnostics?.Invoke($"STUN 刷新映射 {mapping}");
    }

    private static bool IsPrivateCandidate(string ipText)
    {
        if (!IPAddress.TryParse(ipText, out var address))
            return true;
        var b = address.GetAddressBytes();
        return b.Length != 4
               || b[0] == 10 || b[0] == 127
               || (b[0] == 172 && b[1] is >= 16 and <= 31)
               || (b[0] == 192 && b[1] == 168)
               || (b[0] == 100 && b[1] is >= 64 and <= 127)
               || b[0] is >= 224;
    }

    private IReadOnlyList<string>? _publicCandidates;
    private PortMappingInfo? _portMapping;
    private StunClient.StunProbeResult? _stunResult;

    /// <summary>路由器自动开端口的方式（NAT-PMP / UPnP）；null 表示没开成。</summary>
    public string? PortMappingMethod => _portMapping?.Method;

    /// <summary>给日志用的网络诊断摘要（公网映射、对称 NAT / CGNAT 线索）。</summary>
    public string NatSummary
    {
        get
        {
            var stun = _stunResult;
            var mapping = stun?.Primary ?? "无";
            var flags = new List<string>();
            if (stun?.IsSymmetric == true) flags.Add("对称NAT");
            if (stun?.IsCgnat == true) flags.Add("运营商内网");
            if (_portMapping is not null) flags.Add($"已开端口({_portMapping.Method})");
            return $"公网映射 {mapping}" + (flags.Count > 0 ? $"，{string.Join("、", flags)}" : "");
        }
    }

    /// <summary>对方上线后候选有更新时追加（不会覆盖已学到的真实源端口）。</summary>
    public void UpdateCandidates(IEnumerable<IPEndPoint> candidates)
    {
        lock (_peerGate)
        {
            foreach (var candidate in candidates)
                AddPeerCandidateLocked(candidate);
        }
    }

    /// <summary>打通后的可靠流。</summary>
    public ReliableStream Stream => _stream!;

    /// <summary>对端实际端点（打通后才有意义）。</summary>
    public IPEndPoint? Peer { get { lock (_peerGate) return _peer; } }

    /// <summary>收发环在隧道建立后意外退出时触发，便于宿主记录原因。</summary>
    public event Action<Exception>? Faulted;

    /// <summary>握手/STUN 关键节点诊断（宿主可写日志）。</summary>
    public event Action<string>? Diagnostics;

    /// <summary>探测到的往返延迟（毫秒），还没测到为 -1。</summary>
    public double RttMs => _stream?.RttMs ?? -1;

    /// <summary>
    /// 开始打洞并在打通后一直跑收发环；返回的流已就绪可用。
    /// 候选在对端上线后才知道，所以在这里传入。
    /// 超时或对端 AUTH 不对抛 <see cref="PunchException"/>。
    /// </summary>
    public async Task<ReliableStream> PunchAsync(
        IReadOnlyList<IPEndPoint> candidates, TimeSpan timeout, CancellationToken ct)
    {
        // 等对方上线可能已经过了一两分钟，打洞前先把自己的 NAT 映射刷新一遍，
        // 保证发出的 HELLO 源端口就是上报给对方的地址。
        await RefreshNatAsync(ct).ConfigureAwait(false);

        _candidates = candidates.Count > 0 ? candidates : _candidates;
        lock (_peerGate)
        {
            foreach (var candidate in _candidates)
                AddPeerCandidateLocked(candidate);
        }

        var receiveTask = ReceiveLoopAsync(timeout, ct);

        var completed = await Task.WhenAny(_established.Task, receiveTask).ConfigureAwait(false);

        if (completed == receiveTask)
        {
            // 收发环先退出 = 打洞失败（超时 / 码不对 / 取消）
            await receiveTask.ConfigureAwait(false);   // 抛出真实原因
            if (_established.Task.IsFaulted)
                await _established.Task.ConfigureAwait(false);
            // 主动停止/房间重建时不要误报成「打洞中断」，否则流水线会当成失败去重建房间
            if (ct.IsCancellationRequested || _disposed)
                throw new OperationCanceledException(ct);
            throw new PunchException("打洞中断。");
        }

        return _established.Task.Result;
    }

    // ===== 主循环：打洞阶段 → 建立阶段 =====

    private async Task ReceiveLoopAsync(TimeSpan punchTimeout, CancellationToken ct)
    {
        var deadline = Environment.TickCount64 + (long)punchTimeout.TotalMilliseconds;
        var lastHello = 0L;
        var lastAuth = 0L;
        var lastRefresh = Environment.TickCount64;
        Diagnostics?.Invoke($"开始打洞：目标 {string.Join(", ", HelloTargets())}");

        var buffer = new byte[MaxDatagramSize];
        var remote = (EndPoint)new IPEndPoint(IPAddress.Any, 0);

        try
        {
            while (!_disposed && !ct.IsCancellationRequested)
            {
                var now = Environment.TickCount64;

                // ===== 打洞阶段：定时对发 =====
                if (_crypto is null)
                {
                    if (now > deadline)
                        throw new PunchException("打洞超时：双方网络没能直接打通（路由器未允许自动开端口，或属于运营商级对称 NAT），暂时只能换用 EasyTier 联机。");

                    // HELLO 要一直发到握手完成：一旦收到对方 HELLO 就停发，
                    // 若对方那侧丢了包就会永远卡在「等 nonce」直到打洞超时（NAT3 常见）。
                    // 打洞期间定期给 NAT 映射续租：只发送 STUN 请求，响应由本循环统一接收分拣，
                    // 绝不能在打洞时另开一个 ReceiveFromAsync 抢走对方的 HELLO/AUTH。
                    if (now - lastRefresh >= RefreshIntervalMs)
                    {
                        lastRefresh = now;
                        await SendStunRefreshAsync(ct).ConfigureAwait(false);
                    }

                    if (now - lastHello >= HelloIntervalMs)
                    {
                        lastHello = now;
                        var hello = TunnelHandshake.BuildHello(_localNonce);
                        foreach (var candidate in HelloTargets())
                            await SafeSendToAsync(hello, candidate, ct).ConfigureAwait(false);
                    }

                    if (_remoteNonce is not null && _remoteAuth is null && now - lastAuth >= HelloIntervalMs)
                    {
                        lastAuth = now;
                        var auth = TunnelHandshake.BuildAuth(
                            _room.Psk, NonceOf(true), NonceOf(false));
                        // 向所有候选扇出：对端 NAT 映射可能在 AUTH 阶段漂移，只发主端点会漏
                        foreach (var target in PeerCandidatesSnapshot())
                            await SafeSendToAsync(auth, target, ct).ConfigureAwait(false);
                    }
                }

                // ===== 接收 =====
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(_crypto is null ? 25 : PostEstablishRecvTimeoutMs);

                SocketReceiveFromResult result;
                try
                {
                    result = await _udp.ReceiveFromAsync(buffer, SocketFlags.None, remote, timeoutCts.Token)
                                       .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    continue;   // 只是本轮接收超时
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // 兜底：即便系统不支持 SIO_UDP_CONNRESET，ICMP 端口不可达也不该杀掉收发环
                    continue;
                }

                var packet = buffer.AsSpan(0, result.ReceivedBytes);

                if (_crypto is null)
                {
                    if (StunClient.TryParseResponse(packet, _stunPending, out var stunMapping))
                    {
                        if (!string.IsNullOrEmpty(stunMapping))
                            RecordStunMapping(stunMapping);
                        continue;
                    }
                    HandleHandshake(packet, (IPEndPoint)result.RemoteEndPoint);
                    continue;
                }

                // ===== 建立阶段：解密喂给可靠流 =====
                if (!packet.IsEmpty
                    && _crypto!.TryDecrypt(packet, out var type, out var payload))
                {
                    // 对端 NAT 映射变了（换端口/换出口）：跟着挪，并把新端点记进候选池
                    UpdatePeer((IPEndPoint)result.RemoteEndPoint);

                    _stream!.HandlePacket(type, payload);
                    Interlocked.Exchange(ref _lastTraffic, Environment.TickCount64);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || _disposed)
        {
            _established.TrySetCanceled(ct);
            return;
        }
        catch (ObjectDisposedException) when (_disposed)
        {
            // 主动停止时 socket 被释放，属正常收尾
            return;
        }
        catch (SocketException ex) when (_disposed
            || ex.SocketErrorCode is SocketError.OperationAborted or SocketError.Interrupted)
        {
            // 主动停止后的 I/O 中止（995）不值得写告警日志
            return;
        }
        catch (Exception ex)
        {
            if (_established.Task.IsCompletedSuccessfully)
            {
                // 建立之后才炸：通知宿主记日志，停环即可，可靠流的空闲探测定时器会判死并关流
                try { Faulted?.Invoke(ex); } catch { /* 宿主回调异常不外冒 */ }
                _stream = null;
                return;
            }

            _established.TrySetException(ex);
            return;
        }

        if (!_established.Task.IsCompleted)
            _established.TrySetException(new PunchException("打洞中断。"));
    }

    /// <summary>HELLO 扇出目标：对方上报的候选 + 已学到的真实来源端点（去重）。</summary>
    private List<IPEndPoint> HelloTargets()
    {
        var list = new List<IPEndPoint>(_candidates);
        lock (_peerGate)
        {
            foreach (var candidate in _peerCandidates)
            {
                if (!list.Contains(candidate))
                    list.Add(candidate);
            }
        }
        return list;
    }

    private bool IsSelfEndpoint(IPEndPoint endpoint) => _selfEndPoints.Contains(endpoint);

    private void HandleHandshake(ReadOnlySpan<byte> packet, IPEndPoint from)
    {
        // 同网段候选撞车时，本机可能收到自己发出的 HELLO/AUTH；
        // 一旦把自己的 nonce 当成对方的，真正对端发来的所有包都会被当陌生人丢掉。
        if (IsSelfEndpoint(from))
            return;

        if (TunnelHandshake.TryReadHello(packet, out var nonce))
        {
            if (nonce.AsSpan().SequenceEqual(_localNonce))
                return;   // 自己发出的 HELLO（经本机/路由器回环）

            if (_remoteNonce is not null && !nonce.AsSpan().SequenceEqual(_remoteNonce))
            {
                // 对端重建了打洞 socket（换成新 nonce）：允许重新握手，
                // 后续 AUTH 仍要用房间 PSK 校验，陌生人混不进来。
                if (_remoteAuth is not null)
                    return;   // 已跟的对端不被第三方带偏
                _remoteNonce = nonce;
                _remoteAuth = null;
                Diagnostics?.Invoke($"对端换了新 nonce，重新握手：{from}");
            }
            else
            {
                _remoteNonce ??= nonce;
            }

            if (!from.Equals(_lastHelloFrom))
            {
                _lastHelloFrom = from;
                Diagnostics?.Invoke($"收到对方 HELLO：{from}");
            }

            // 关键：对称 NAT / CGNAT 下，对方发 HELLO 时的真实源端口与它上报的
            // STUN 映射端口往往不同。必须每次都把真实来源设为主端点并纳入候选池，
            // 否则 AUTH 只会发往旧的 STUN 端口，双方永远收不到校验包。
            UpdatePeer(from);
            return;
        }

        // AUTH：双方 nonce 都齐了才能验
        if (_remoteNonce is not null && packet.Length == 32)
        {
            var ok = TunnelHandshake.VerifyAuth(
                _room.Psk, NonceOf(true), NonceOf(false), packet);

            if (!ok)
            {
                _established.TrySetException(new PunchException("联机码校验失败：双方不在同一个房间。请核对联机码。"));
                return;
            }

            _remoteAuth ??= packet.ToArray();
            UpdatePeer(from);
            Diagnostics?.Invoke($"对端 AUTH 校验通过：{from}");

            if (_remoteAuth is not null && _crypto is null)
            {
                Establish();
            }
        }
    }

    /// <summary>记住对端当前端点，并把它纳入候选池（用于 NAT 映射漂移后的自动恢复）。</summary>
    private void UpdatePeer(IPEndPoint endpoint)
    {
        lock (_peerGate)
        {
            _peer = endpoint;
            AddPeerCandidateLocked(endpoint);
        }
    }

    private void AddPeerCandidateLocked(IPEndPoint endpoint)
    {
        foreach (var existing in _peerCandidates)
        {
            if (existing.Equals(endpoint))
                return;
        }

        _peerCandidates.Add(endpoint);
    }

    private List<IPEndPoint> PeerCandidatesSnapshot()
    {
        lock (_peerGate)
        {
            var list = new List<IPEndPoint>(_peerCandidates);
            if (_peer is not null && !list.Contains(_peer))
                list.Add(_peer);
            return list;
        }
    }

    private void Establish()
    {
        var keys = TunnelHandshake.DeriveKeys(_room.Psk, NonceOf(true), NonceOf(false));
        _crypto = new TunnelCrypto(keys.SessionKey, keys.SaltFor(_isHost), keys.SaltForPeer(_isHost));
        _stream = new ReliableStream((type, payload) =>
        {
            var wire = _crypto.Encrypt(type, payload);
            var now = Environment.TickCount64;

            // 每 250ms 向全部已知候选扇出：只要任一条路径的 NAT 映射还活着，
            // 对端就能收到并自动把主端点切过去，不会因为端口漂移僵死。
            if (now - Interlocked.Read(ref _lastFanout) >= FanoutIntervalMs)
            {
                Interlocked.Exchange(ref _lastFanout, now);
                foreach (var target in PeerCandidatesSnapshot())
                    _ = SafeSendToAsync(wire, target, CancellationToken.None);
            }
            else
            {
                var target = Peer;
                if (target is not null)
                    _ = SafeSendToAsync(wire, target, CancellationToken.None);
            }
        });

        _established.TrySetResult(_stream);
    }

    /// <summary>A = 房主。没拿到对方 nonce 时用本地 nonce 占位（AUTH 只在拿齐后才发）。</summary>
    private byte[] NonceOf(bool hostSide)
        => hostSide == _isHost ? _localNonce : (_remoteNonce ?? _localNonce);

    private async Task SafeSendToAsync(byte[] data, IPEndPoint target, CancellationToken ct)
    {
        try
        {
            await _udp.SendToAsync(data, SocketFlags.None, target, ct).ConfigureAwait(false);
        }
        catch
        {
            // 单个候选发不出去很正常（NAT 还没映射、地址不可达），下一轮再试
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        _disposed = true;

        try { _stream?.Dispose(); } catch { /* 已释放 */ }
        try { _udp.Dispose(); } catch { /* 已释放 */ }

        await Task.CompletedTask;
    }
}

/// <summary>打洞失败（超时、码不对、链路断了）。</summary>
public sealed class PunchException(string message) : Exception(message);
