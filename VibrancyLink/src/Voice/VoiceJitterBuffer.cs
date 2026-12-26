namespace VibrancyLink.Voice;

/// <summary>
/// 单路语音的抖动缓冲：把乱序、间隔不均的 UDP 语音帧理成连续 20 ms 的 PCM 流。
///
/// <para>
/// 目标缓冲深度按到达间隔抖动自适应（2~6 帧 = 40~120 ms）：
/// 局域网通常稳在 2 帧（40 ms），跨网波动时自动加深换流畅。
/// 序号缺口不重传，直接交给 <see cref="VoicePlc"/> 补一帧，避免延迟累积。
/// </para>
/// </summary>
public sealed class VoiceJitterBuffer
{
    private const int MaxBufferedFrames = 24;
    private const int MinTargetFrames = 2;
    private const int MaxTargetFrames = 6;

    private readonly object _gate = new();
    private readonly SortedDictionary<uint, short[]> _frames = new();
    private uint? _nextSeq;
    private int _targetFrames = MinTargetFrames;
    private int _consecutiveLoss;
    private int _arrivalJitterMs;
    private long _lastArrivalTick;
    private long _lastPushTick;
    private short[]? _lastPlayed;
    private bool _primed;

    /// <summary>当前估计的缓冲帧数（界面可显示网络抖动档位）。</summary>
    public int TargetFrames { get { lock (_gate) return _targetFrames; } }

    public void Offer(uint seq, short[] pcm)
    {
        lock (_gate)
        {
            var now = Environment.TickCount64;

            if (_lastArrivalTick != 0)
            {
                var gap = (int)Math.Clamp(now - _lastArrivalTick, 0, 200);
                var deviation = Math.Abs(gap - VoiceFormat.FrameDurationMs);
                _arrivalJitterMs = (_arrivalJitterMs * 3 + deviation) / 4;
                _targetFrames = Math.Clamp(
                    MinTargetFrames + _arrivalJitterMs / VoiceFormat.FrameDurationMs,
                    MinTargetFrames, MaxTargetFrames);
            }

            _lastArrivalTick = now;
            _lastPushTick = now;

            if (_nextSeq is null)
            {
                _nextSeq = seq;
                _primed = false; // 首帧直接起播，不等攒缓冲
            }

            if (seq < _nextSeq.Value)
                return; // 迟到的重复帧

            _frames[seq] = pcm;

            while (_frames.Count > MaxBufferedFrames)
                _frames.Remove(_frames.Keys.First());
        }
    }

    /// <summary>
    /// 取一帧可播放的 PCM。没有到播放时机返回 false；
    /// 若判定为丢包，返回 <see cref="VoicePlc"/> 合成的替代帧。
    /// </summary>
    public bool TryTake(out short[] pcm)
    {
        lock (_gate)
        {
            pcm = Array.Empty<short>();
            if (_nextSeq is null)
                return false;

            var expected = _nextSeq.Value;
            var now = Environment.TickCount64;
            var deadlineReached = !_primed
                || _frames.Count >= _targetFrames
                || now - _lastPushTick >= _targetFrames * VoiceFormat.FrameDurationMs - 6;

            if (!deadlineReached)
                return false;

            if (_frames.Remove(expected, out var exact))
            {
                _nextSeq = expected + 1;
                _consecutiveLoss = 0;
                _lastPlayed = exact;
                _primed = true;
                pcm = exact;
                return true;
            }

            // 缓冲里还有更靠后的帧 = 当前这一帧确实丢了；不能一直等它
            if (_frames.Count > 0 && _frames.Keys.First() > expected)
            {
                _nextSeq = expected + 1;
                _consecutiveLoss++;
                pcm = VoicePlc.Hide(_lastPlayed, VoiceFormat.FrameSamples, _consecutiveLoss);
                _lastPlayed = pcm;
                return true;
            }

            return false;
        }
    }

    /// <summary>对端断开或重连时清空，防止旧序号卡住新会话。</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _frames.Clear();
            _nextSeq = null;
            _consecutiveLoss = 0;
            _arrivalJitterMs = 0;
            _lastArrivalTick = 0;
            _lastPushTick = 0;
            _lastPlayed = null;
            _primed = false;
            _targetFrames = MinTargetFrames;
        }
    }
}
