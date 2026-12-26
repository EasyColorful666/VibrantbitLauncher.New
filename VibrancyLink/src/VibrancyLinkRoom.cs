using System.Net;

namespace VibrancyLink;

/// <summary>
/// 一次 P2P 联机房间的完整编排：信令报名 → 等对方 → 拿候选 → 打洞 → 交付可靠流。
///
/// <para>
/// 用法（房主、房客同构）：
/// </para>
/// <code>
/// var code = VRoomCode.Parse(text);
/// var room = new VibrancyLinkRoom(code, isHost: true, endpoint);
/// room.Connected += stream => ...;        // 打通了，拿流去转发
/// room.PunchFailed += reason => ...;      // 打洞失败，提示用户改用 EasyTier
/// room.Status += text => ...;             // 进度文案
/// await room.StartAsync(cancellationToken);
/// ...
/// await room.StopAsync();
/// </code>
///
/// <para>
/// 本模块只做打洞直连，没有中继兜底 —— 打洞失败由宿主决定怎么提示（本项目：建议切回 EasyTier）。
/// </para>
/// </summary>
public sealed class VibrancyLinkRoom : IAsyncDisposable
{
    /// <summary>兼容旧 API 的等待时长；现在常驻等待对方上线，不再按这个时间判失败。</summary>
    public TimeSpan WaitForPeer { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>打洞本身的超时；异地跨运营商需要足够时间把双方 NAT 顶开。</summary>
    public TimeSpan PunchTimeout { get; init; } = TimeSpan.FromSeconds(18);

    /// <summary>等对方上线时多久刷新一次公网映射并补发候选（顺便续信令房间的 TTL）。</summary>
    private static readonly TimeSpan WaitSlice = TimeSpan.FromSeconds(20);

    /// <summary>重连间隔；带随机抖动错开两端抢房间槽位。</summary>
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    private readonly VRoomCode _room;
    private readonly bool _isHost;
    private readonly string _endpoint;
    private readonly CancellationTokenSource _cts = new();

    private SignalingClient? _signaling;
    private UdpPunchTunnel? _tunnel;
    private ReliableStream? _stream;
    private Task? _pipeline;
    private bool _resultDelivered;
    private bool _everConnected;

    /// <summary>进度文案（中文，宿主可直接展示）。</summary>
    public event Action<string>? Status;

    /// <summary>打通（或重连成功）：可靠流已就绪。每次建连都会触发，断开重连后给新流。</summary>
    public event Action<ReliableStream>? Connected;

    /// <summary>打洞失败（超时或码不对）。reason 是给人看的一句话。</summary>
    public event Action<string>? PunchFailed;

    /// <summary>已打通的隧道断开；房间不会停，会自动重新报名等待对方再连。</summary>
    public event Action? Disconnected;

    /// <summary>隧道运行期异常（诊断用）；不触发界面状态变化。</summary>
    public event Action<Exception>? Faulted;

    /// <summary>打洞诊断（本机/对端候选与 NAT 类型线索）；宿主可写进日志。</summary>
    public event Action<string>? Diagnostics;

    public VibrancyLinkRoom(VRoomCode room, bool isHost, string signalingEndpoint)
    {
        _room = room;
        _isHost = isHost;
        _endpoint = signalingEndpoint;
    }

    /// <summary>是否已成功建立隧道。</summary>
    public bool IsConnected { get; private set; }

    /// <summary>探测到的往返延迟（毫秒），未测得为 -1。</summary>
    public double RttMs => _tunnel?.RttMs ?? -1;

    /// <summary>路由器自动开端口的方式（NAT-PMP / UPnP）；null 表示未开成。</summary>
    public string? PortMappingMethod => _tunnel?.PortMappingMethod;

    /// <summary>启动整条流水线（后台跑，事件回调）。重复调用无副作用。</summary>
    public void Start()
    {
        if (_pipeline is not null)
            return;

        _pipeline = Task.Run(() => RunAsync(_cts.Token), CancellationToken.None);
    }

    /// <summary>可等待的版本：等首次结果（连通或失败）。</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        Start();

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnResult()
        {
            if (_resultDelivered)
                completion.TrySetResult();
        }

        Connected += _ => OnResult();
        PunchFailed += _ => OnResult();

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        await completion.Task.WaitAsync(linked.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// 常驻流水线：报名 → 等对方 → 打洞 → 交付可靠流 → 等隧道结束；
    /// 任一端断开后清理并重新报名，一直保持在线直到用户主动 <see cref="StopAsync"/>。
    /// </summary>
    private async Task RunAsync(CancellationToken ct)
    {
        var cycle = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                Status?.Invoke(cycle == 0 ? "正在准备本机连接…" : "正在重新连接…");

                // 每轮新建打洞 socket（NAT 映射/端口可能已经变了），
                // 并先测公网映射 —— 候选要在报名时就带齐，对方第一次收到 peer 就能开打。
                _tunnel = new UdpPunchTunnel(_room, _isHost);
                _tunnel.Faulted += ex => Faulted?.Invoke(ex);
                _tunnel.Diagnostics += text => Diagnostics?.Invoke(text);
                await _tunnel.AddPublicCandidateAsync(ct).ConfigureAwait(false);
                var localCandidates = _tunnel.LocalCandidates.ToList();

                Status?.Invoke(_tunnel.PortMappingMethod is string method
                    ? $"已通过 {method} 自动开放本机端口，正在连接信令服务器…"
                    : "正在连接信令服务器…");
                Diagnostics?.Invoke($"本机 {_tunnel.NatSummary}；候选 [{string.Join(", ", localCandidates)}]");

                _signaling = new SignalingClient();
                var peerReady = new TaskCompletionSource<SignalingClient.RemotePeer>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                // Rejected / Disconnected 可能在本轮已放弃等待 peerReady 之后才触发，
                // 先挂观察器，避免 CLR 终结线程报「未观察到的任务异常」。
                _ = peerReady.Task.ContinueWith(
                    t => { _ = t.Exception; },
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                var peerLeft = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _signaling.PeerJoined += peer =>
                {
                    peerReady.TrySetResult(peer);
                    // 对方每 20 秒补发的新映射也要实时并进打洞目标，
                    // 否则对方 NAT 端口漂移后我方还一直朝旧地址发 HELLO。
                    _tunnel?.UpdateCandidates(BuildCandidates(peer));
                };
                _signaling.Rejected += reason => peerReady.TrySetException(new SignalingException(reason));
                _signaling.Disconnected += () =>
                {
                    if (!peerReady.Task.IsCompleted)
                        peerReady.TrySetException(new SignalingException("信令服务器断开了连接。"));
                };
                // 对方退出/重连时信令会推 bye：隧道没必要再干等心跳超时，直接进重连轮
                _signaling.PeerLeft += () =>
                {
                    if (IsConnected)
                    {
                        _stream?.Close();
                        peerLeft.TrySetResult();
                    }
                };

                await _signaling.RegisterAsync(_room, _isHost, _endpoint, localCandidates, ct)
                    .ConfigureAwait(false);
                Status?.Invoke("已进入房间，等待对方上线…");

                SignalingClient.RemotePeer peer;

                while (true)
                {
                    using var slice = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    slice.CancelAfter((int)WaitSlice.TotalMilliseconds);

                    try
                    {
                        peer = await peerReady.Task.WaitAsync(slice.Token).ConfigureAwait(false);
                        break;
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        // 两端不必同时开启：先开的一端一直留在房间里等，
                        // 每 30 秒重测公网映射 + 补发候选，顺带把信令房间 TTL 续上。
                        // 绝不能因为「对方还没上线」就判打洞失败并拆房间重连 ——
                        // 那样后开的一端进来时正好撞上重连空窗，永远配不上对。
                        await _tunnel.AddPublicCandidateAsync(ct).ConfigureAwait(false);
                        await _signaling.SendCandidatesAsync(_tunnel.LocalCandidates.ToList())
                            .ConfigureAwait(false);
                    }
                }

                Status?.Invoke("正在打洞直连…");

                var candidates = BuildCandidates(peer);
                Diagnostics?.Invoke($"对方候选 [{string.Join(", ", candidates)}]；本机 {_tunnel.NatSummary}");

                var stream = await _tunnel.PunchAsync(candidates, PunchTimeout, ct).ConfigureAwait(false);

                IsConnected = true;
                _everConnected = true;
                _stream = stream;
                _resultDelivered = true;
                Status?.Invoke($"直连已建立（延迟 {(_tunnel.RttMs >= 0 ? $"{_tunnel.RttMs:F0} ms" : "测量中")}）。");
                Connected?.Invoke(stream);

                // 守着这条流，直到对端 FIN / 离开信令 / 心跳判死；随后自动回到等待对方重连
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                stream.Closed += () => closed.TrySetResult();
                await Task.WhenAny(closed.Task, peerLeft.Task).WaitAsync(ct).ConfigureAwait(false);

                IsConnected = false;
                _stream = null;
                cycle++;
                Status?.Invoke("对方已断开，正在等待重新连接…");
                Disconnected?.Invoke();

                await CleanupCycleAsync().ConfigureAwait(false);
                await DelayBeforeRetryAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (PunchException ex)
            {
                await HandleCycleFailureAsync(ex.Message, ct).ConfigureAwait(false);
            }
            catch (SignalingException ex)
            {
                await HandleCycleFailureAsync(ex.Message, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 把完整堆栈交给宿主写日志；界面只展示一句话
                try { Faulted?.Invoke(ex); } catch { /* 宿主回调异常不外冒 */ }
                await HandleCycleFailureAsync($"联机出错：{ex.Message}", ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>信令给的对方候选（公网映射 + 局域网/STUN 地址）转成可发送的端点。</summary>
    private static List<IPEndPoint> BuildCandidates(SignalingClient.RemotePeer peer)
    {
        var list = new List<IPEndPoint>();
        if (!string.IsNullOrWhiteSpace(peer.PublicMapping)
            && IPEndPoint.TryParse(peer.PublicMapping, out var pub))
        {
            list.Add(pub);
        }

        foreach (var endpoint in Candidates.Parse(peer.LanCandidates))
        {
            if (!list.Contains(endpoint))
                list.Add(endpoint);
        }

        return list;
    }

    private async Task HandleCycleFailureAsync(string message, CancellationToken ct)
    {
        // 首次建连失败才报给宿主（界面据此提示 EasyTier）；
        // 之后静默重试，服务一直保持开启，等对方再一次连进来。
        if (!_resultDelivered)
        {
            _resultDelivered = true;
            Status?.Invoke(message);
            PunchFailed?.Invoke(message);
        }
        else
        {
            Status?.Invoke($"{message} 正在等待重新连接…");
        }

        await CleanupCycleAsync().ConfigureAwait(false);
        await DelayBeforeRetryAsync(ct).ConfigureAwait(false);
    }

    private async Task CleanupCycleAsync()
    {
        if (_signaling is not null)
        {
            await _signaling.DisposeAsync().ConfigureAwait(false);
            _signaling = null;
        }

        if (_tunnel is not null)
        {
            await _tunnel.DisposeAsync().ConfigureAwait(false);
            _tunnel = null;
        }
    }

    private static async Task DelayBeforeRetryAsync(CancellationToken ct)
    {
        var jitter = Random.Shared.Next(300, 900);
        try
        {
            await Task.Delay(RetryDelay + TimeSpan.FromMilliseconds(jitter), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 主动停止，不打扰
        }
    }

    public async Task StopAsync()
    {
        try { _cts.Cancel(); } catch { /* 已取消 */ }

        if (_signaling is not null)
            await _signaling.DisposeAsync().ConfigureAwait(false);
        _signaling = null;

        if (_tunnel is not null)
            await _tunnel.DisposeAsync().ConfigureAwait(false);
        _tunnel = null;
        _stream = null;

        IsConnected = false;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}
