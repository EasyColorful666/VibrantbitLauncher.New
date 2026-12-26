using System.Net;

namespace VibrancyLink.Voice;

/// <summary>
/// 独立 P2P 语音房间：与 <see cref="VibrancyLinkRoom"/> 平级的另一套完整打洞编排，
/// 有自己独立的房间凭据、信令报名、UDP 打洞 socket 与 AES-GCM 加密隧道，
/// 不依赖游戏联机房间，也不经过任何音频中继。
///
/// <para>
/// 链路（与联机核心同样两层，只是承载的是语音帧）：
/// </para>
/// <list type="number">
/// <item>信令会合：用 <see cref="VRoomCode.ForVoice"/> 派生的独立房间 ID 报名，只交换候选地址；</item>
/// <item>端到端直连：<see cref="UdpPunchTunnel"/>（STUN + NAT-PMP/UPnP）打洞，<see cref="TunnelCrypto"/> 加密，
/// <see cref="ReliableStream"/> 的不可靠语音数据报通道（PktVoice）传 20 ms PCM 帧。</item>
/// </list>
///
/// <para>
/// 用法（房主、房客同构）：
/// </para>
/// <code>
/// var code = VRoomCode.Parse(text);
/// var room = new VoiceRoom(code, isHost: true, endpoint);
/// room.Status += text => ...;
/// room.PunchFailed += reason => ...;
/// room.Start();
/// ...
/// await room.StopAsync();
/// </code>
///
/// <para>
/// 同一个 V/ 码可以同时用于「P2P 直连」和「P2P 语音」：两者经不同 HKDF 盐派生，
/// 在信令服务器上是两个房间、两条独立隧道，互不影响；也可以填完全不同的两个码。
/// </para>
/// </summary>
public sealed class VoiceRoom : IAsyncDisposable
{
    /// <summary>打洞等对方上线多久（信令等对方也要这么久）。</summary>
    public TimeSpan WaitForPeer { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>打洞本身的超时。</summary>
    public TimeSpan PunchTimeout { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>等对方上线时多久补发一次候选（顺便续信令房间的 TTL）。</summary>
    private static readonly TimeSpan WaitSlice = TimeSpan.FromSeconds(60);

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
    private bool _voiceManuallyClosed;
    private readonly bool _ownsVoice;

    /// <summary>语音编解码 / 采集播放会话；宿主可传入常驻实例以保留音量与静音偏好。</summary>
    public VoiceSession Voice { get; }

    /// <summary>打通后是否自动开麦；默认开启，用户手动关过则本次会话不再自动开。</summary>
    public bool AutoStartVoice { get; init; } = true;

    /// <summary>进度文案（中文，宿主可直接展示）。</summary>
    public event Action<string>? Status;

    /// <summary>语音直连打通（或重连成功）：可靠流已就绪。</summary>
    public event Action<ReliableStream>? Connected;

    /// <summary>打洞失败（超时或码不对）。reason 是给人看的一句话。</summary>
    public event Action<string>? PunchFailed;

    /// <summary>对方离开；房间不会停，会自动重新报名等待对方再连。</summary>
    public event Action? Disconnected;

    /// <summary>隧道运行期异常（诊断用）；不触发界面状态变化。</summary>
    public event Action<Exception>? Faulted;

    /// <summary>麦克风 / 音量 / 说话状态变化。</summary>
    public event Action? VoiceChanged;

    public VoiceRoom(VRoomCode room, bool isHost, string signalingEndpoint, VoiceSession? voice = null)
    {
        // 派生语音专用凭据：TLS 意义上的「同码不同房」，与游戏联机房间彻底隔离
        _room = room.ForVoice();
        _isHost = isHost;
        _endpoint = signalingEndpoint;
        _ownsVoice = voice is null;
        Voice = voice ?? new VoiceSession();
        Voice.Changed += OnVoiceChanged;
    }

    private void OnVoiceChanged() => VoiceChanged?.Invoke();

    /// <summary>是否已成功建立语音直连。</summary>
    public bool IsConnected { get; private set; }

    /// <summary>探测到的往返延迟（毫秒），未测得为 -1。</summary>
    public double RttMs => _tunnel?.RttMs ?? -1;

    /// <summary>路由器自动开端口的方式（NAT-PMP / UPnP）；null 表示未开成。</summary>
    public string? PortMappingMethod => _tunnel?.PortMappingMethod;

    /// <summary>开启或关闭语音采集/播放；手动关闭后本次会话重连不会再自动开麦。</summary>
    public void SetVoiceEnabled(bool enabled)
    {
        if (enabled)
        {
            _voiceManuallyClosed = false;
            Voice.Start();
        }
        else
        {
            _voiceManuallyClosed = true;
            Voice.Stop();
        }

        VoiceChanged?.Invoke();
    }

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
    /// 常驻流水线：报名 → 等对方 → 打洞 → 交付语音流 → 等隧道结束；
    /// 任一端断开后自动回到等待对方重连，直到用户主动 <see cref="StopAsync"/>。
    /// </summary>
    private async Task RunAsync(CancellationToken ct)
    {
        var cycle = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                Status?.Invoke(cycle == 0 ? "正在准备语音连接…" : "正在重新连接语音…");

                // 每轮新建打洞 socket（NAT 映射/端口可能已变），候选在报名时带齐
                _tunnel = new UdpPunchTunnel(_room, _isHost);
                _tunnel.Faulted += ex => Faulted?.Invoke(ex);
                await _tunnel.AddPublicCandidateAsync(ct).ConfigureAwait(false);
                var localCandidates = _tunnel.LocalCandidates.ToList();

                Status?.Invoke(_tunnel.PortMappingMethod is string method
                    ? $"已通过 {method} 自动开放本机端口，正在连接信令服务器…"
                    : "正在连接信令服务器…");

                _signaling = new SignalingClient();
                var peerReady = new TaskCompletionSource<SignalingClient.RemotePeer>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _ = peerReady.Task.ContinueWith(
                    t => { _ = t.Exception; },
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                var peerLeft = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _signaling.PeerJoined += peer => peerReady.TrySetResult(peer);
                _signaling.Rejected += reason => peerReady.TrySetException(new SignalingException(reason));
                _signaling.Disconnected += () =>
                {
                    if (!peerReady.Task.IsCompleted)
                        peerReady.TrySetException(new SignalingException("信令服务器断开了连接。"));
                };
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
                Status?.Invoke("已进入语音房间，等待对方上线…");

                SignalingClient.RemotePeer peer;
                var firstDeadline = Environment.TickCount64 + (long)WaitForPeer.TotalMilliseconds;
                var firstWait = cycle == 0 && !_everConnected;

                while (true)
                {
                    using var slice = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var remaining = firstDeadline - Environment.TickCount64;
                    if (firstWait && remaining <= 0)
                        throw new SignalingException("等了很久对方都没上线。请确认对方已经用同一个语音码进入房间。");

                    slice.CancelAfter(firstWait
                        ? (int)Math.Min(WaitSlice.TotalMilliseconds, remaining)
                        : (int)WaitSlice.TotalMilliseconds);

                    try
                    {
                        peer = await peerReady.Task.WaitAsync(slice.Token).ConfigureAwait(false);
                        break;
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        if (firstWait)
                            throw new SignalingException("等了很久对方都没上线。请确认对方已经用同一个语音码进入房间。");

                        await _signaling.SendCandidatesAsync(_tunnel.LocalCandidates.ToList())
                            .ConfigureAwait(false);
                    }
                }

                Status?.Invoke("正在打洞建立语音直连…");

                var candidates = new List<IPEndPoint>();
                if (!string.IsNullOrWhiteSpace(peer.PublicMapping)
                    && IPEndPoint.TryParse(peer.PublicMapping, out var pub))
                {
                    candidates.Add(pub);
                }

                candidates.AddRange(Candidates.Parse(peer.LanCandidates));

                var stream = await _tunnel.PunchAsync(candidates, PunchTimeout, ct).ConfigureAwait(false);

                IsConnected = true;
                _everConnected = true;
                _stream = stream;
                _resultDelivered = true;
                Status?.Invoke($"语音直连已建立（延迟 {(_tunnel.RttMs >= 0 ? $"{_tunnel.RttMs:F0} ms" : "测量中")}）。");
                Connected?.Invoke(stream);

                Voice.Attach(stream);
                if (AutoStartVoice && !_voiceManuallyClosed && Voice.IsSupported && !Voice.IsActive)
                    Voice.Start();

                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                stream.Closed += () => closed.TrySetResult();
                await Task.WhenAny(closed.Task, peerLeft.Task).WaitAsync(ct).ConfigureAwait(false);

                IsConnected = false;
                _stream = null;
                cycle++;
                Voice.Detach();
                Status?.Invoke("对方已离开语音房，正在等待重新连接…");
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
                await HandleCycleFailureAsync($"语音连接出错：{ex.Message}", ct).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleCycleFailureAsync(string message, CancellationToken ct)
    {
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

        Voice.Detach();
        Voice.Stop();
        IsConnected = false;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        Voice.Changed -= OnVoiceChanged;
        if (_ownsVoice)
            Voice.Dispose();
        _cts.Dispose();
    }
}
