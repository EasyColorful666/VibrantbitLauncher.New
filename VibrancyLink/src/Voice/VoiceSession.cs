using System.Threading.Channels;

namespace VibrancyLink.Voice;

/// <summary>
/// P2P 语音会话：复用 <see cref="ReliableStream"/> 的加密 UDP 通道传 20 ms 语音帧，
/// 不新开端口、不新加信令、不走 ARQ 重传（语音迟到不如丢了）。
///
/// <para>
/// 链路：麦克风 → VAD → 增益 → VoicePacket → SendVoiceDatagram（PktVoice）
///       → 对端 VoiceDatagram 事件 → 抖动缓冲 → 丢包补偿 → 音量/限幅 → 扬声器。
/// </para>
///
/// <para>
/// 当前随 1v1 直连房间运行；帧格式预留了序号与标志位，可平滑扩展到多人房间
/// （每人一路抖动缓冲 + 混音）。
/// </para>
/// </summary>
public sealed class VoiceSession : IDisposable
{
    private readonly Channel<short[]> _outgoing = Channel.CreateBounded<short[]>(
        new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    private readonly VoiceVad _vad = new();
    private readonly VoiceJitterBuffer _incoming = new();
    private readonly object _gate = new();

    /// <summary>EasyTier 语音模式：按来源（对方虚拟 IP）各用一路抖动缓冲，混合后播放。</summary>
    private sealed class GroupChannel
    {
        public VoiceJitterBuffer Buffer { get; } = new();
        public long LastTick { get; set; }
    }

    private readonly object _groupGate = new();
    private readonly Dictionary<string, GroupChannel> _groupBuffers = new(StringComparer.Ordinal);

    private IAudioCapture? _capture;
    private IAudioPlayback? _playback;
    private ReliableStream? _stream;
    private Action<byte[]>? _sender;
    private CancellationTokenSource? _cts;
    private Task? _sendLoop;
    private Task? _playLoop;

    private uint _seq;
    private bool _micMuted;
    private bool _deafened;
    private bool _localSpeaking;
    private bool _peerSpeaking;
    private double _outputVolume = 0.85;
    private double _inputGain = 1.0;
    private string _statusText = "语音就绪（连上语音房自动开启）";
    private bool _disposed;

    public VoiceSession()
    {
    }

    /// <summary>当前平台是否支持音频采集与播放。</summary>
    public bool IsSupported => AudioDeviceFactory.IsSupported;

    public bool IsActive { get; private set; }

    public bool HasStream { get { lock (_gate) return _stream is not null || _sender is not null; } }

    public bool MicMuted
    {
        get => _micMuted;
        set
        {
            if (_micMuted == value) return;
            _micMuted = value;
            if (value) SetLocalSpeaking(false);
            Notify();
        }
    }

    public bool Deafened
    {
        get => _deafened;
        set
        {
            if (_deafened == value) return;
            _deafened = value;
            StatusText = value ? "已关闭收听（静音耳机）" : "语音就绪（连上语音房自动开启）";
            Notify();
        }
    }

    /// <summary>播放音量（0 ~ 1.5）。</summary>
    public double OutputVolume
    {
        get => _outputVolume;
        set
        {
            _outputVolume = Math.Clamp(value, 0, 1.5);
            Notify();
        }
    }

    /// <summary>麦克风增益（0.2 ~ 3.0）。</summary>
    public double InputGain
    {
        get => _inputGain;
        set
        {
            _inputGain = Math.Clamp(value, 0.2, 3.0);
            Notify();
        }
    }

    public bool IsSpeaking => _localSpeaking;

    public bool PeerSpeaking => _peerSpeaking;

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (_statusText == value) return;
            _statusText = value;
            Notify();
        }
    }

    public event Action? Changed;

    /// <summary>绑定一条新打通的 P2P 流；旧流自动解绑。</summary>
    public void Attach(ReliableStream stream)
    {
        if (_disposed) return;

        Detach();
        lock (_gate)
        {
            _stream = stream;
            _seq = 0;
        }

        stream.VoiceDatagram += OnVoiceDatagram;
        StatusText = IsActive ? "语音已连接 · 直接说话即可" : "直连已建立，点击「开启语音」加入通话";
        Notify();
    }

    /// <summary>对端断开时调用：清空对端缓冲与说话状态，设备保持待命等重连。</summary>
    public void Detach()
    {
        ReliableStream? old;
        lock (_gate)
        {
            old = _stream;
            _stream = null;
        }

        if (old is not null)
            old.VoiceDatagram -= OnVoiceDatagram;

        _incoming.Reset();
        ClearGroupBuffers();
        _vad.Reset();
        SetPeerSpeaking(false);
        StatusText = IsActive ? "等待对方重新连接…" : "语音未启动";
        Notify();
    }

    /// <summary>
    /// 绑定/解除一个外部发送通道（例如 EasyTier 虚拟网卡上的 UDP 语音）。
    /// 传 <c>null</c> 表示断开外部通道，回到未连接状态。
    /// </summary>
    public void AttachSender(Action<byte[]>? sender)
    {
        if (_disposed)
            return;

        lock (_gate)
        {
            _sender = sender;
            _seq = 0;
        }

        _incoming.Reset();
        ClearGroupBuffers();
        _vad.Reset();
        SetPeerSpeaking(false);

        StatusText = sender is not null
            ? (IsActive ? "语音已连接 · 直接说话即可" : "直连已建立，点击「开启语音」加入通话")
            : (IsActive ? "等待对方重新连接…" : "语音未启动");
        Notify();
    }

    /// <summary>
    /// 外部通道收到一帧语音（多源模式）：按来源各用一路抖动缓冲，播放环混合输出。
    /// 来源通常是对端的虚拟 IP。
    /// </summary>
    public void FeedDatagram(string source, byte[] packet)
    {
        if (_disposed || _deafened || string.IsNullOrEmpty(source))
            return;

        if (!VoicePacket.TryDecode(packet, out var seq, out var pcm))
            return;

        var now = Environment.TickCount64;
        lock (_groupGate)
        {
            if (!_groupBuffers.TryGetValue(source, out var channel))
            {
                // 同一网络里同时说话的人不会太多，给一个上限防止被随机包撑爆
                if (_groupBuffers.Count >= 16)
                    return;

                channel = new GroupChannel();
                _groupBuffers[source] = channel;
            }

            channel.LastTick = now;
            channel.Buffer.Offer(seq, pcm);
        }
    }

    private void ClearGroupBuffers()
    {
        lock (_groupGate)
            _groupBuffers.Clear();
    }

    /// <summary>开启本地采集与播放。设备打不开时返回 false，不影响游戏联机。</summary>
    public bool Start()
    {
        if (_disposed || IsActive)
            return IsActive;

        if (!IsSupported)
        {
            StatusText = "当前系统暂不支持内置语音（Windows 可用）";
            Notify();
            return false;
        }

        IAudioCapture? capture = null;
        IAudioPlayback? playback = null;
        try
        {
            capture = AudioDeviceFactory.CreateCapture()
                ?? throw new InvalidOperationException("找不到音频采集后端。");
            playback = AudioDeviceFactory.CreatePlayback()
                ?? throw new InvalidOperationException("找不到音频播放后端。");

            capture.Start();
            playback.Start();
        }
        catch (Exception ex)
        {
            try { capture?.Dispose(); } catch { /* 已失败 */ }
            try { playback?.Dispose(); } catch { /* 已失败 */ }
            StatusText = $"麦克风或扬声器不可用：{ex.Message}";
            Notify();
            return false;
        }

        _capture = capture;
        _playback = playback;
        capture.FrameCaptured += OnCaptured;
        _cts = new CancellationTokenSource();
        IsActive = true;
        _sendLoop = Task.Run(() => SendLoopAsync(_cts.Token), CancellationToken.None);
        _playLoop = Task.Run(() => PlayLoopAsync(_cts.Token), CancellationToken.None);

        StatusText = HasStream ? "语音已连接 · 直接说话即可" : "语音已开启 · 等待对方连入";
        Notify();
        return true;
    }

    public void Stop()
    {
        if (!IsActive)
            return;

        IsActive = false;
        try { _cts?.Cancel(); } catch { /* 已取消 */ }

        if (_capture is not null)
        {
            _capture.FrameCaptured -= OnCaptured;
            try { _capture.Dispose(); } catch { /* 设备已拔出 */ }
            _capture = null;
        }

        if (_playback is not null)
        {
            try { _playback.Dispose(); } catch { /* 设备已拔出 */ }
            _playback = null;
        }

        try { _cts?.Dispose(); } catch { /* 已释放 */ }
        _cts = null;
        _sendLoop = null;
        _playLoop = null;
        _outgoing.Writer.TryComplete();
        SetLocalSpeaking(false);
        SetPeerSpeaking(false);
        _incoming.Reset();
        ClearGroupBuffers();
        StatusText = "语音已关闭";
        Notify();
    }

    private void OnCaptured(short[] pcm)
    {
        if (!IsActive || _disposed)
            return;
        _outgoing.Writer.TryWrite(pcm);
    }

    private void OnVoiceDatagram(byte[] packet)
    {
        if (_deafened || !VoicePacket.TryDecode(packet, out var seq, out var pcm))
            return;

        _incoming.Offer(seq, pcm);
    }

    private async Task SendLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var frame = await _outgoing.Reader.ReadAsync(ct).ConfigureAwait(false);
                if (_micMuted)
                {
                    SetLocalSpeaking(false);
                    continue;
                }

                var speaking = _vad.IsSpeaking(frame);
                SetLocalSpeaking(speaking);
                if (!speaking)
                    continue;

                if (_inputGain != 1.0)
                {
                    for (var i = 0; i < frame.Length; i++)
                        frame[i] = (short)Math.Clamp(frame[i] * _inputGain, short.MinValue, short.MaxValue);
                }

                ReliableStream? stream;
                Action<byte[]>? sender;
                uint seq;
                lock (_gate)
                {
                    stream = _stream;
                    sender = _sender;
                    seq = _seq++;
                }

                if (stream is not null && !stream.IsClosed)
                {
                    try
                    {
                        stream.SendVoiceDatagram(VoicePacket.Encode(seq, frame));
                    }
                    catch
                    {
                        // 隧道正在切换，下一帧继续
                    }
                }
                else if (sender is not null)
                {
                    try
                    {
                        sender(VoicePacket.Encode(seq, frame));
                    }
                    catch
                    {
                        // 外部通道暂时不可用（例如虚拟网卡正在重连），下一帧继续
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            // 隧道切换或设备异常时静默收尾，语音不能影响游戏联机
        }
    }

    private async Task PlayLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(VoiceFormat.FrameDurationMs));

        try
        {
            while (!ct.IsCancellationRequested && await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                short[]? frame;
                if (_incoming.TryTake(out var single))
                    frame = single;
                else
                    frame = MixGroupFrames();

                if (frame is null)
                    continue;

                SetPeerSpeaking(true);

                if (_deafened || _outputVolume <= 0)
                    continue;

                if (Math.Abs(_outputVolume - 1.0) > 0.001)
                {
                    for (var i = 0; i < frame.Length; i++)
                        frame[i] = (short)Math.Clamp(frame[i] * _outputVolume, short.MinValue, short.MaxValue);
                }

                try { _playback?.Write(frame); } catch { /* 设备已拔出 */ }
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            // 同上：播放环异常不向上抛
        }
        finally
        {
            SetPeerSpeaking(false);
        }
    }

    /// <summary>把各来源当前可播放的帧混合成一帧；没有可播放帧返回 null。</summary>
    private short[]? MixGroupFrames()
    {
        lock (_groupGate)
        {
            if (_groupBuffers.Count == 0)
                return null;

            var now = Environment.TickCount64;
            short[]? mix = null;
            List<string>? stale = null;

            foreach (var pair in _groupBuffers)
            {
                var channel = pair.Value;
                if (!channel.Buffer.TryTake(out var pcm))
                {
                    // 很久没再收到包的对端从缓冲表里摘掉，避免越积越多
                    if (now - channel.LastTick > 6000)
                        (stale ??= new List<string>()).Add(pair.Key);
                    continue;
                }

                channel.LastTick = now;
                if (mix is null)
                    mix = new short[pcm.Length];

                var length = Math.Min(mix.Length, pcm.Length);
                for (var i = 0; i < length; i++)
                    mix[i] = (short)Math.Clamp(mix[i] + pcm[i], short.MinValue, short.MaxValue);
            }

            if (stale is not null)
            {
                foreach (var key in stale)
                    _groupBuffers.Remove(key);
            }

            return mix;
        }
    }

    private void SetLocalSpeaking(bool value)
    {
        if (_localSpeaking == value) return;
        _localSpeaking = value;
        Notify();
    }

    private void SetPeerSpeaking(bool value)
    {
        if (_peerSpeaking == value) return;
        _peerSpeaking = value;
        Notify();
    }

    private void Notify()
    {
        try { Changed?.Invoke(); } catch { /* 订阅方异常不外冒 */ }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        Detach();
    }
}
