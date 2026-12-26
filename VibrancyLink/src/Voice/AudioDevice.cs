using System.Runtime.InteropServices;

namespace VibrancyLink.Voice;

/// <summary>音频采集后端：每 20 ms 吐出一帧 16 kHz / 单声道 PCM16。</summary>
public interface IAudioCapture : IDisposable
{
    event Action<short[]>? FrameCaptured;
    void Start();
    void Stop();
}

/// <summary>音频播放后端：接受连续的 20 ms PCM16 帧。</summary>
public interface IAudioPlayback : IDisposable
{
    void Start();
    void Stop();
    void Write(short[] pcm);
}

/// <summary>
/// 平台音频设备工厂。Windows 用 WinMM（waveIn/waveOut，无第三方依赖、无额外 DLL）；
/// 其余平台返回 null，由 <see cref="VoiceSession"/> 给出明确提示而不影响游戏联机。
/// </summary>
public static class AudioDeviceFactory
{
    public static bool IsSupported => OperatingSystem.IsWindows();

    public static IAudioCapture? CreateCapture()
        => OperatingSystem.IsWindows() ? new WinMmCapture() : null;

    public static IAudioPlayback? CreatePlayback()
        => OperatingSystem.IsWindows() ? new WinMmPlayback() : null;
}

// ==================== Windows WinMM ====================

internal static class WinMm
{
    internal const uint WaveMapper = unchecked((uint)-1);
    internal const ushort WaveFormatPcm = 1;
    internal const uint CallbackFunction = 0x00030000;
    internal const uint WimData = 0x03CE;
    internal const uint WomDone = 0x03BD;

    [StructLayout(LayoutKind.Sequential)]
    internal struct WaveFormatEx
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WaveHdr
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    internal static readonly int HdrSize = Marshal.SizeOf<WaveHdr>();
    internal const int FrameBytes = VoiceFormat.Pcm16Bytes;

    internal static WaveFormatEx Format => new()
    {
        wFormatTag = WaveFormatPcm,
        nChannels = 1,
        nSamplesPerSec = VoiceFormat.SampleRate,
        nAvgBytesPerSec = VoiceFormat.SampleRate * 2,
        nBlockAlign = 2,
        wBitsPerSample = 16,
        cbSize = 0
    };

    internal delegate void WaveInProc(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);
    internal delegate void WaveOutProc(IntPtr hwo, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

    [DllImport("winmm.dll", EntryPoint = "waveInOpen", ExactSpelling = true)]
    internal static extern uint waveInOpen(out IntPtr phwi, uint uDeviceID, ref WaveFormatEx lpFormat,
        WaveInProc dwCallback, IntPtr dwInstance, uint fdwOpen);

    [DllImport("winmm.dll", EntryPoint = "waveInPrepareHeader", ExactSpelling = true)]
    internal static extern uint waveInPrepareHeader(IntPtr hwi, IntPtr hdr, uint uSize);

    [DllImport("winmm.dll", EntryPoint = "waveInUnprepareHeader", ExactSpelling = true)]
    internal static extern uint waveInUnprepareHeader(IntPtr hwi, IntPtr hdr, uint uSize);

    [DllImport("winmm.dll", EntryPoint = "waveInAddBuffer", ExactSpelling = true)]
    internal static extern uint waveInAddBuffer(IntPtr hwi, IntPtr hdr, uint uSize);

    [DllImport("winmm.dll", EntryPoint = "waveInStart", ExactSpelling = true)]
    internal static extern uint waveInStart(IntPtr hwi);

    [DllImport("winmm.dll", EntryPoint = "waveInStop", ExactSpelling = true)]
    internal static extern uint waveInStop(IntPtr hwi);

    [DllImport("winmm.dll", EntryPoint = "waveInReset", ExactSpelling = true)]
    internal static extern uint waveInReset(IntPtr hwi);

    [DllImport("winmm.dll", EntryPoint = "waveInClose", ExactSpelling = true)]
    internal static extern uint waveInClose(IntPtr hwi);

    [DllImport("winmm.dll", EntryPoint = "waveOutOpen", ExactSpelling = true)]
    internal static extern uint waveOutOpen(out IntPtr phwo, uint uDeviceID, ref WaveFormatEx lpFormat,
        WaveOutProc dwCallback, IntPtr dwInstance, uint fdwOpen);

    [DllImport("winmm.dll", EntryPoint = "waveOutPrepareHeader", ExactSpelling = true)]
    internal static extern uint waveOutPrepareHeader(IntPtr hwo, IntPtr hdr, uint uSize);

    [DllImport("winmm.dll", EntryPoint = "waveOutUnprepareHeader", ExactSpelling = true)]
    internal static extern uint waveOutUnprepareHeader(IntPtr hwo, IntPtr hdr, uint uSize);

    [DllImport("winmm.dll", EntryPoint = "waveOutWrite", ExactSpelling = true)]
    internal static extern uint waveOutWrite(IntPtr hwo, IntPtr hdr, uint uSize);

    [DllImport("winmm.dll", EntryPoint = "waveOutReset", ExactSpelling = true)]
    internal static extern uint waveOutReset(IntPtr hwo);

    [DllImport("winmm.dll", EntryPoint = "waveOutClose", ExactSpelling = true)]
    internal static extern uint waveOutClose(IntPtr hwo);
}

/// <summary>WinMM 麦克风采集：3 个缓冲轮转，回调里只做一次拷贝与 TryWrite，不阻塞音频线程。</summary>
internal sealed class WinMmCapture : IAudioCapture
{
    private const int BufferCount = 3;

    private readonly List<IntPtr> _headers = new();
    private readonly List<IntPtr> _buffers = new();
    private readonly WinMm.WaveInProc _proc;
    private IntPtr _handle;
    private bool _started;
    private bool _disposed;

    public event Action<short[]>? FrameCaptured;

    public WinMmCapture()
    {
        _proc = OnWaveIn; // 保持委托强引用，防止被 GC 回收后回调崩溃
    }

    public void Start()
    {
        if (_started || _disposed)
            return;

        var format = WinMm.Format;
        var err = WinMm.waveInOpen(out _handle, WinMm.WaveMapper, ref format, _proc, IntPtr.Zero, WinMm.CallbackFunction);
        if (err != 0)
            throw new InvalidOperationException($"无法打开麦克风（WinMM 错误 {err}）。");

        try
        {
            for (var i = 0; i < BufferCount; i++)
            {
                var data = Marshal.AllocHGlobal(WinMm.FrameBytes);
                var hdr = Marshal.AllocHGlobal(WinMm.HdrSize);
                _buffers.Add(data);
                _headers.Add(hdr);

                Marshal.StructureToPtr(new WinMm.WaveHdr
                {
                    lpData = data,
                    dwBufferLength = WinMm.FrameBytes,
                    dwBytesRecorded = 0,
                    dwUser = IntPtr.Zero,
                    dwFlags = 0,
                    dwLoops = 0,
                    lpNext = IntPtr.Zero,
                    reserved = IntPtr.Zero
                }, hdr, false);

                err = WinMm.waveInPrepareHeader(_handle, hdr, (uint)WinMm.HdrSize);
                if (err != 0) throw new InvalidOperationException($"准备音频缓冲失败（{err}）。");

                err = WinMm.waveInAddBuffer(_handle, hdr, (uint)WinMm.HdrSize);
                if (err != 0) throw new InvalidOperationException($"提交音频缓冲失败（{err}）。");
            }

            err = WinMm.waveInStart(_handle);
            if (err != 0) throw new InvalidOperationException($"启动麦克风失败（{err}）。");

            _started = true;
        }
        catch
        {
            Stop();
            throw;
        }
    }

    private void OnWaveIn(IntPtr hwi, uint msg, IntPtr instance, IntPtr param1, IntPtr param2)
    {
        if (msg != WinMm.WimData || _disposed)
            return;

        try
        {
            var hdr = Marshal.PtrToStructure<WinMm.WaveHdr>(param1);
            var bytes = (int)Math.Min(hdr.dwBytesRecorded, (uint)WinMm.FrameBytes);
            if (bytes >= 2)
            {
                var pcm = new short[bytes / 2];
                Marshal.Copy(hdr.lpData, pcm, 0, pcm.Length);
                try { FrameCaptured?.Invoke(pcm); } catch { /* 订阅方异常不能进音频回调 */ }
            }

            WinMm.waveInUnprepareHeader(hwi, param1, (uint)WinMm.HdrSize);
            hdr.dwBufferLength = WinMm.FrameBytes;
            hdr.dwBytesRecorded = 0;
            hdr.dwFlags = 0;
            Marshal.StructureToPtr(hdr, param1, false);
            WinMm.waveInPrepareHeader(hwi, param1, (uint)WinMm.HdrSize);
            WinMm.waveInAddBuffer(hwi, param1, (uint)WinMm.HdrSize);
        }
        catch
        {
            // 设备被拔出/独占时忽略这一帧，避免从非托管回调往外抛异常
        }
    }

    public void Stop()
    {
        if (_handle != IntPtr.Zero)
        {
            WinMm.waveInReset(_handle);
            WinMm.waveInStop(_handle);

            foreach (var hdr in _headers)
                WinMm.waveInUnprepareHeader(_handle, hdr, (uint)WinMm.HdrSize);

            WinMm.waveInClose(_handle);
            _handle = IntPtr.Zero;
        }

        foreach (var hdr in _headers) Marshal.FreeHGlobal(hdr);
        foreach (var buf in _buffers) Marshal.FreeHGlobal(buf);
        _headers.Clear();
        _buffers.Clear();
        _started = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}

/// <summary>WinMM 扬声器播放：4 个缓冲轮转，空闲池空时丢一帧而不是阻塞发送线程。</summary>
internal sealed class WinMmPlayback : IAudioPlayback
{
    private const int BufferCount = 4;

    private readonly List<IntPtr> _headers = new();
    private readonly List<IntPtr> _buffers = new();
    private readonly Queue<IntPtr> _free = new();
    private readonly WinMm.WaveOutProc _proc;
    private readonly object _gate = new();
    private IntPtr _handle;
    private bool _started;
    private bool _disposed;

    public WinMmPlayback()
    {
        _proc = OnWaveOut;
    }

    public void Start()
    {
        if (_started || _disposed)
            return;

        var format = WinMm.Format;
        var err = WinMm.waveOutOpen(out _handle, WinMm.WaveMapper, ref format, _proc, IntPtr.Zero, WinMm.CallbackFunction);
        if (err != 0)
            throw new InvalidOperationException($"无法打开扬声器（WinMM 错误 {err}）。");

        try
        {
            for (var i = 0; i < BufferCount; i++)
            {
                var data = Marshal.AllocHGlobal(WinMm.FrameBytes);
                var hdr = Marshal.AllocHGlobal(WinMm.HdrSize);
                _buffers.Add(data);
                _headers.Add(hdr);

                Marshal.StructureToPtr(new WinMm.WaveHdr
                {
                    lpData = data,
                    dwBufferLength = WinMm.FrameBytes,
                    dwBytesRecorded = 0,
                    dwUser = IntPtr.Zero,
                    dwFlags = 0,
                    dwLoops = 0,
                    lpNext = IntPtr.Zero,
                    reserved = IntPtr.Zero
                }, hdr, false);

                err = WinMm.waveOutPrepareHeader(_handle, hdr, (uint)WinMm.HdrSize);
                if (err != 0) throw new InvalidOperationException($"准备播放缓冲失败（{err}）。");

                _free.Enqueue(hdr);
            }

            // 先写静音帧让输出设备进入运行态，避免首帧被驱动吞掉
            for (var i = 0; i < BufferCount; i++)
                Write(new short[VoiceFormat.FrameSamples]);

            _started = true;
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public void Write(short[] pcm)
    {
        if (!_started || _disposed || pcm.Length == 0)
            return;

        IntPtr hdr;
        lock (_gate)
        {
            if (_free.Count == 0)
                return; // 播放跟不上就丢帧，绝不堆积延迟
            hdr = _free.Dequeue();
        }

        try
        {
            var bytes = Math.Min(pcm.Length * 2, WinMm.FrameBytes);
            var current = Marshal.PtrToStructure<WinMm.WaveHdr>(hdr);
            Marshal.Copy(pcm, 0, current.lpData, bytes / 2);
            current.dwBufferLength = (uint)bytes;
            current.dwFlags = 0;
            Marshal.StructureToPtr(current, hdr, false);

            WinMm.waveOutWrite(_handle, hdr, (uint)WinMm.HdrSize);
        }
        catch
        {
            lock (_gate) _free.Enqueue(hdr);
        }
    }

    private void OnWaveOut(IntPtr hwo, uint msg, IntPtr instance, IntPtr param1, IntPtr param2)
    {
        if (msg != WinMm.WomDone || _disposed)
            return;

        try
        {
            var hdr = Marshal.PtrToStructure<WinMm.WaveHdr>(param1);
            hdr.dwFlags = 0;
            Marshal.StructureToPtr(hdr, param1, false);
            lock (_gate) _free.Enqueue(param1);
        }
        catch
        {
            // 设备关闭途中的回调直接忽略
        }
    }

    public void Stop()
    {
        lock (_gate) _free.Clear();

        if (_handle != IntPtr.Zero)
        {
            WinMm.waveOutReset(_handle);
            foreach (var hdr in _headers)
                WinMm.waveOutUnprepareHeader(_handle, hdr, (uint)WinMm.HdrSize);
            WinMm.waveOutClose(_handle);
            _handle = IntPtr.Zero;
        }

        foreach (var hdr in _headers) Marshal.FreeHGlobal(hdr);
        foreach (var buf in _buffers) Marshal.FreeHGlobal(buf);
        _headers.Clear();
        _buffers.Clear();
        _started = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
