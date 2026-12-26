using System.Diagnostics;
using System.Threading.Channels;

namespace VibrancyLink;

/// <summary>
/// 可靠有序字节流：在「可能丢、可能乱序」的加密包通道上还原出一条 TCP 式的流。
///
/// <para>
/// 实现：选择重传 ARQ —— 发送方给每个数据包编序号并保留未确认副本，超时重发；
/// 接收方按序交付，并用「累积确认 + 64 位选择位图」告诉发送方哪些收到了。
/// 游戏联机就一条 TCP 流，所以这里不做多路复用，整个会话一条流。
/// </para>
///
/// <para>
/// 包类型（type 字节）：
/// 0=DATA [4B 序号][数据]；1=ACK [4B 累积确认][8B 位图]；
/// 2=PING [8B 时间戳]；3=PONG 回显；4=FIN 关闭；
/// 5=VOICE 不可靠语音数据报（不重传、不进字节流，由 <see cref="Voice.VoiceSession"/> 处理）。
/// </para>
/// </summary>
public sealed class ReliableStream : Stream
{
    /// <summary>应用层写入被切成的报文上限（留出加密与 UDP 余量）。</summary>
    public const int ChunkSize = 1200;

    private const byte PktData = 0;
    private const byte PktAck = 1;
    private const byte PktPing = 2;
    private const byte PktPong = 3;
    private const byte PktFin = 4;
    private const byte PktVoice = 5;

    /// <summary>在途窗口：未确认的包最多这么多，超出就压住写入。</summary>
    private const int SendWindow = 256;

    /// <summary>重传/保活定时器的步进：10ms 级，避免 60ms 量化把 RTT 和丢包恢复都拖慢。</summary>
    private static readonly TimeSpan RetransmitTick = TimeSpan.FromMilliseconds(10);

    /// <summary>一个包多久没被确认就重发（MC 对丢包卡顿敏感，60ms 比 200ms 手感好很多）。</summary>
    private static readonly TimeSpan RetransmitAfter = TimeSpan.FromMilliseconds(60);

    /// <summary>高频精确时钟换算成毫秒，PING/PONG 的 RTT 测量不受定时器步进量化影响。</summary>
    private static double PreciseNowMs => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    private const int SelectiveBits = 64;

    private readonly object _gate = new();
    private readonly Action<byte, byte[]> _sendPacket;
    private readonly Channel<byte[]> _incoming =
        Channel.CreateBounded<byte[]>(new BoundedChannelOptions(4096)
        {
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });

    private readonly System.Threading.Timer _retransmitTimer;

    // ===== 发送侧 =====
    private uint _nextSeq;
    private readonly Dictionary<uint, (byte[] Packet, long SentAt)> _unacked = new();
    private TaskCompletionSource? _windowCleared;

    // ===== 接收侧 =====
    private uint _recvNext;
    private readonly Dictionary<uint, byte[]> _recvBuffer = new();

    // ===== 状态 =====
    private long _lastActivity = Environment.TickCount64;
    private bool _finSent;
    private bool _finReceived;
    private ulong _pingTag;
    private double _pingSentAt;
    private readonly List<double> _rttSamples = new(8);

    /// <summary>最近的往返延迟（毫秒，取最近 5 次中位数）；还没测到时为 -1。</summary>
    public double RttMs { get; private set; } = -1;

    /// <summary>对端发来 FIN 或本侧发出 FIN 后，流视为结束。</summary>
    public bool IsClosed => _finReceived;

    /// <summary>远端关闭（或检测到连接死掉）时触发一次。</summary>
    public event Action? Closed;

    /// <summary>收到不可靠语音数据报（同一条加密隧道，但不走 ARQ 与字节流）。</summary>
    public event Action<byte[]>? VoiceDatagram;

    /// <summary>发一帧不可靠语音数据报：不占 ARQ 序号、不重传、不影响游戏字节流。</summary>
    public void SendVoiceDatagram(byte[] payload)
    {
        if (payload.Length == 0 || _finReceived)
            return;

        _sendPacket(PktVoice, payload);
    }

    /// <summary>多久没收到任何包就判定连接已死（每秒 PING 兜底，超时后交给房间层重连）。</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public ReliableStream(Action<byte, byte[]> sendPacket)
    {
        _sendPacket = sendPacket;
        _retransmitTimer = new Timer(
            _ => { try { OnRetransmitTimer(); } catch { /* 定时器里的异常不能往外冒 */ } },
            null, RetransmitTick, RetransmitTick);
    }

    // ===== 收包入口（由传输层调用） =====

    public void HandlePacket(byte type, byte[] payload)
    {
        Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);

        switch (type)
        {
            case PktData:
                HandleData(payload);
                break;

            case PktAck:
                HandleAck(payload);
                break;

            case PktPing:
                if (payload.Length >= 8)
                    _sendPacket(PktPong, payload);
                break;

            case PktPong:
                if (payload.Length >= 8)
                {
                    var tag = BitConverter.ToUInt64(payload, 0);
                    lock (_gate)
                    {
                        if (tag == _pingTag && _pingSentAt > 0)
                        {
                            var sample = Math.Max(0.1, PreciseNowMs - _pingSentAt);
                            _rttSamples.Add(sample);
                            if (_rttSamples.Count > 5)
                                _rttSamples.RemoveAt(0);

                            var sorted = _rttSamples.OrderBy(x => x).ToList();
                            RttMs = sorted[sorted.Count / 2];
                        }
                    }
                }

                break;

            case PktFin:
                HandleFin();
                break;

            case PktVoice:
                try { VoiceDatagram?.Invoke(payload); } catch { /* 语音订阅方异常不影响主链路 */ }
                break;
        }
    }

    // ===== 数据接收 =====

    private void HandleData(byte[] payload)
    {
        var overflow = false;

        lock (_gate)
        {
            if (payload.Length < 4)
                return;

            var seq = BitConverter.ToUInt32(payload, 0);
            var data = payload[4..];

            if (seq < _recvNext || _finReceived)
                return;   // 已交付过 / 已收尾

            if (seq == _recvNext)
            {
                overflow = !Deliver(data);

                // 连续段一口气交付
                while (!overflow && _recvBuffer.Remove(_recvNext, out var buffered))
                {
                    overflow = !Deliver(buffered);
                }
            }
            else
            {
                // 乱序先收着；缓冲爆炸（远端乱发）就丢弃超窗的
                if (seq - _recvNext <= SendWindow * 2)
                    _recvBuffer[seq] = data;
                else
                    return;
            }

            if (!overflow)
                SendAckLocked();
        }

        // 读队列满时宁可明确断链，也不能悄悄丢包让 Minecraft 协议错位
        if (overflow)
            HandleFin();
    }

    /// <summary>锁内调用：把一段字节排进读队列；队列满返回 false。</summary>
    private bool Deliver(byte[] data)
    {
        _recvNext++;
        if (data.Length == 0)
            return true;

        return _incoming.Writer.TryWrite(data);
    }

    private void SendAckLocked()
    {
        var ack = new byte[4 + SelectiveBits / 8];
        BitConverter.GetBytes(_recvNext).CopyTo(ack, 0);

        for (var i = 0; i < SelectiveBits; i++)
        {
            if (_recvBuffer.ContainsKey(_recvNext + (uint)i))
                ack[4 + i / 8] |= (byte)(1 << (i % 8));
        }

        _sendPacket(PktAck, ack);
    }

    private void HandleAck(byte[] payload)
    {
        lock (_gate)
        {
            if (payload.Length < 4)
                return;

            var cumulative = BitConverter.ToUInt32(payload, 0);

            // 累积确认：小于该序号的未确认包全部清掉
            var removed = new List<uint>();
            foreach (var seq in _unacked.Keys)
            {
                if (seq < cumulative)
                    removed.Add(seq);
            }

            foreach (var seq in removed)
                _unacked.Remove(seq);

            // 选择位图
            for (var i = 0; i < SelectiveBits && payload.Length >= 4 + SelectiveBits / 8; i++)
            {
                if ((payload[4 + i / 8] & (byte)(1 << (i % 8))) != 0)
                    _unacked.Remove(cumulative + (uint)i);
            }

            if (_unacked.Count == 0)
            {
                var waiter = _windowCleared;
                _windowCleared = null;
                waiter?.TrySetResult();
            }
        }
    }

    // ===== 重传 =====

    private void OnRetransmitTimer()
    {
        var now = Environment.TickCount64;

        // 心跳：从建连那一刻起每 400ms 探一次，既保住 NAT 映射，
        // 也让 RTT 每 0.4 秒刷新一次（10ms 定时器步进 + 高精度时钟，量化误差 ≤10ms）。
        var idle = now - _lastActivity;
        ulong pingTag = 0;
        var sendPing = false;
        lock (_gate)
        {
            if (_pingSentAt == 0 || PreciseNowMs - _pingSentAt >= 400)
            {
                pingTag = (ulong)Stopwatch.GetTimestamp();
                _pingTag = pingTag;
                _pingSentAt = PreciseNowMs;
                sendPing = true;
            }
        }

        if (sendPing)
            _sendPacket(PktPing, BitConverter.GetBytes(pingTag));

        List<(byte[] Packet, long SentAt)> resend;

        lock (_gate)
        {
            resend = new List<(byte[], long)>();
            foreach (var (seq, entry) in _unacked)
            {
                if (now - entry.SentAt >= RetransmitAfter.Milliseconds)
                {
                    _unacked[seq] = (entry.Packet, now);
                    resend.Add(entry);
                }

                if (resend.Count >= 64)
                    break;
            }
        }

        foreach (var entry in resend)
            _sendPacket(PktData, entry.Packet);

        // 判死：超时没收到任何包且对端还没关流
        if (idle > IdleTimeout.TotalMilliseconds && !_finReceived)
            HandleFin();
    }

    // ===== 写 =====

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        for (var offset = 0; offset < buffer.Length; offset += ChunkSize)
        {
            var chunk = buffer.Slice(offset, Math.Min(ChunkSize, buffer.Length - offset));

            // 窗口满了先在锁外等 ACK 腾地方（锁里不能 await）
            Task? wait = null;

            lock (_gate)
            {
                if (_unacked.Count >= SendWindow)
                {
                    _windowCleared ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    wait = _windowCleared.Task;
                }
            }

            if (wait is not null)
                await wait.WaitAsync(cancellationToken).ConfigureAwait(false);

            byte[] packet;
            uint seq;

            lock (_gate)
            {
                seq = _nextSeq++;
                packet = new byte[4 + chunk.Length];
                BitConverter.GetBytes(seq).CopyTo(packet, 0);
                chunk.Span.CopyTo(packet.AsSpan(4));
                _unacked[seq] = (packet, Environment.TickCount64);
            }

            _sendPacket(PktData, packet);
        }
    }

    // ===== 关闭 =====

    /// <summary>发 FIN 并结束本侧写入；对端发来 FIN 后 <see cref="ReadAsync"/> 会返回 0。</summary>
    public new void Close()
    {
        lock (_gate)
        {
            if (_finSent)
                return;

            _finSent = true;
        }

        try
        {
            _sendPacket(PktFin, Array.Empty<byte>());
        }
        catch
        {
            // 通道已经死了就随它去
        }
    }

    private void HandleFin()
    {
        bool first;

        lock (_gate)
        {
            first = !_finReceived;
            _finReceived = true;
        }

        _incoming.Writer.TryComplete();

        if (first)
        {
            try { Closed?.Invoke(); } catch { /* 订阅方异常不外冒 */ }
        }
    }

    // ===== Stream 接口 =====

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length == 0)
            return 0;

        var chunk = await _incoming.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);

        var take = Math.Min(chunk.Length, buffer.Length);
        chunk.AsSpan(0, take).CopyTo(buffer.Span);

        // 没读完的尾巴丢回去（MC 的包一般一次读不满，这种情况极少）
        if (take < chunk.Length)
        {
            var rest = chunk[take..];
            await _incoming.Writer.WriteAsync(rest, cancellationToken).ConfigureAwait(false);
        }

        return take;
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => await ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public override void Flush() { }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _retransmitTimer.Dispose();
            _incoming.Writer.TryComplete();
            Close();
        }

        base.Dispose(disposing);
    }
}
