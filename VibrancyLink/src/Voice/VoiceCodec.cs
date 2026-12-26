using System.Runtime.InteropServices;

namespace VibrancyLink.Voice;

/// <summary>
/// 语音帧格式：16 kHz / 单声道 / 20 ms（320 个采样）。
/// 20 ms 是延迟与抗丢包的平衡点：一帧丢掉也不会听出明显断字。
/// </summary>
public static class VoiceFormat
{
    public const int SampleRate = 16000;
    public const int FrameDurationMs = 20;
    public const int FrameSamples = SampleRate * FrameDurationMs / 1000; // 320
    public const int Pcm16Bytes = FrameSamples * 2;                      // 640
    public const int MulawBytes = FrameSamples;                          // 320
}

/// <summary>
/// 语音数据报编解码。走 <see cref="ReliableStream"/> 的不可靠低延迟通道（不重传、不进字节流）。
///
/// <para>
/// 线上格式：[4B 序号 LE][1B 标志][3B 保留][载荷]
/// 标志 bit0 = 0 表示 PCM16（640 B），1 表示 G.711 μ-law（320 B）。
/// 序号只用于抖动缓冲排序与丢包检测，不触发 ARQ 重传 —— 语音迟到比丢了更糟。
/// </para>
/// </summary>
public static class VoicePacket
{
    private const int HeaderSize = 8;
    private const byte FlagMulaw = 0x01;

    public static bool UseMulaw { get; set; } = false;

    public static byte[] Encode(uint seq, short[] pcm)
    {
        var mulaw = UseMulaw;
        var payloadBytes = mulaw ? VoiceFormat.MulawBytes : VoiceFormat.Pcm16Bytes;
        var packet = new byte[HeaderSize + payloadBytes];

        BitConverter.GetBytes(seq).CopyTo(packet, 0);
        packet[4] = mulaw ? FlagMulaw : (byte)0;

        if (mulaw)
        {
            for (var i = 0; i < VoiceFormat.FrameSamples; i++)
                packet[HeaderSize + i] = EncodeMuLaw(pcm[i]);
        }
        else
        {
            MemoryMarshal.AsBytes(pcm.AsSpan()).CopyTo(packet.AsSpan(HeaderSize));
        }

        return packet;
    }

    public static bool TryDecode(ReadOnlySpan<byte> packet, out uint seq, out short[] pcm)
    {
        seq = 0;
        pcm = Array.Empty<short>();

        var mulaw = (packet.Length >= HeaderSize && (packet[4] & FlagMulaw) != 0);
        var expected = mulaw ? VoiceFormat.MulawBytes : VoiceFormat.Pcm16Bytes;
        if (packet.Length != HeaderSize + expected)
            return false;

        seq = (uint)(packet[0] | (packet[1] << 8) | (packet[2] << 16) | (packet[3] << 24));
        pcm = new short[VoiceFormat.FrameSamples];

        if (mulaw)
        {
            for (var i = 0; i < VoiceFormat.FrameSamples; i++)
                pcm[i] = DecodeMuLaw(packet[HeaderSize + i]);
        }
        else
        {
            packet.Slice(HeaderSize, expected).CopyTo(MemoryMarshal.AsBytes(pcm.AsSpan()));
        }

        return true;
    }

    private const int MuLawBias = 0x84;

    private static byte EncodeMuLaw(short sample)
    {
        var sign = (sample >> 8) & 0x80;
        var value = sign != 0 ? -sample : sample;
        var adjusted = value + MuLawBias;
        if (adjusted > 0x7FFF) adjusted = 0x7FFF;

        var exponent = 0;
        for (var exp = 7; exp > 0; exp--)
        {
            if ((adjusted & 0x4000) != 0)
            {
                exponent = exp;
                break;
            }
            adjusted <<= 1;
        }

        var mantissa = (adjusted >> 7) & 0x0F;
        return (byte)(~(sign | (exponent << 4) | mantissa));
    }

    private static short DecodeMuLaw(byte encoded)
    {
        var value = (byte)~encoded;
        var sign = value & 0x80;
        var exponent = (value >> 4) & 0x07;
        var mantissa = value & 0x0F;

        var sample = ((mantissa << 3) + MuLawBias) << exponent;
        sample -= MuLawBias;
        return (short)(sign != 0 ? -sample : sample);
    }
}

/// <summary>
/// 简单的自适应语音活动检测（VAD）：静音时不发包，省带宽也避免无意义地占着通道。
/// 噪声底只在静音时缓慢跟随，说话时不会被抬高；带 2 帧挂起，避免音节间频繁通断。
/// </summary>
public sealed class VoiceVad
{
    private float _noiseFloor = 180f;
    private bool _speaking;
    private int _holdFrames;

    public bool IsSpeaking(short[] pcm)
    {
        double sum = 0;
        foreach (var sample in pcm)
            sum += (double)sample * sample;

        var rms = Math.Sqrt(sum / Math.Max(1, pcm.Length));

        if (!_speaking)
            _noiseFloor = _noiseFloor * 0.98f + (float)rms * 0.02f;

        var threshold = Math.Max(220f, _noiseFloor * 2.4f);
        var on = rms >= threshold * 1.25f;
        var off = rms < threshold * 0.7f;

        if (!_speaking && on)
        {
            _speaking = true;
            _holdFrames = 2;
        }
        else if (_speaking)
        {
            if (on)
                _holdFrames = 2;
            else if (off && _holdFrames-- <= 0)
                _speaking = false;
        }

        return _speaking;
    }

    public void Reset()
    {
        _noiseFloor = 180f;
        _speaking = false;
        _holdFrames = 0;
    }
}

/// <summary>
/// 丢包隐藏（PLC）：用上一帧尾部波形做衰减重复，比直接填 0 少「咔哒」声。
/// 连续丢包超过 8 帧就彻底静音，避免拖出嗡鸣。
/// </summary>
public static class VoicePlc
{
    public static short[] Hide(short[]? previous, int samples, int consecutiveLoss)
    {
        var output = new short[samples];
        if (previous is null || previous.Length == 0 || consecutiveLoss > 8)
            return output;

        var tailLength = Math.Min(64, previous.Length);
        var decay = Math.Max(0.2f, 1f - consecutiveLoss * 0.12f);

        for (var i = 0; i < samples; i++)
        {
            var source = previous[previous.Length - tailLength + (i % tailLength)];
            var fade = decay * (1f - (float)i / samples);
            output[i] = (short)(source * fade);
        }

        return output;
    }
}
