using System.Diagnostics;
using SkiaSharp;
using VibrantbitLauncher.Helpers;

namespace VibrantbitLauncher;

/// <summary>
/// 动态壁纸层：内置的程序化动态壁纸（流光），或用户挑的动图文件（GIF / 动态 WebP）。
///
/// <para>
/// 帧时钟不占主帧循环：一个 40ms 的定时器往 UI 线程 Post 一次，改完时间就
/// <see cref="Element.InvalidateRender"/> 要一帧。窗口被后台挡住 / 切成别的背景时
/// 调 <see cref="Stop"/> 把定时器摘掉，不会白白重绘。
/// </para>
/// <para>
/// 流光是低频渐变，先画到 1/4 大小的离屏表面上再平滑放大：像素量少十六倍，
/// 单帧耗时从二十多毫秒降到一两毫秒，不会再拖住整个窗口的帧循环。
/// </para>
/// </summary>
public sealed class DynamicWallpaper : Element
{
    /// <summary>帧间隔：40ms 约 25fps。再快对壁纸没有意义，只会多占 CPU。</summary>
    private const int FrameIntervalMs = 40;

    /// <summary>流光壁纸的离屏分辨率：逻辑尺寸的 1/4。</summary>
    private const int ArtDownscale = 4;

    private readonly Timer _timer;
    private string _id = string.Empty;
    private double _time;
    private bool _running;
    private long _lastTick;
    private int _tickPending;

    // ===== 流光的低分辨率画布 =====
    private SKBitmap? _artBitmap;
    private SKSurface? _artSurface;
    private int _artW;
    private int _artH;

    // ===== 动图（GIF / 动态 WebP） =====
    private SKCodec? _codec;
    private Stream? _stream;
    private SKBitmap? _frame;
    private SKImage? _frameImage;
    private int _frameCount = 1;
    private int _frameIndex;
    private int _frameLeftMs;

    public DynamicWallpaper()
    {
        // 纯壁纸层，不能吃掉任何点击
        HitTestMode = HitTestMode.None;
        _timer = new Timer(_ => QueueTick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>
    /// 换源并决定要不要播。<paramref name="raw"/> 是内置 id 或动图文件路径；
    /// <paramref name="play"/> 为 false 时（性能模式 / 关动效 / 截图自检）只画一帧。
    /// </summary>
    public void SetSource(string? raw, bool play)
    {
        var id = DynamicArt.Resolve(raw);
        if (!string.Equals(id, _id, StringComparison.OrdinalIgnoreCase))
        {
            _id = id;
            _time = 0;
            _lastTick = 0;
            ReleaseCodec();
            ReleaseArt();
            if (!DynamicArt.IsBuiltin(id))
                LoadCodec(id);
        }

        if (play && !_running)
            _lastTick = 0;

        _running = play;
        UpdateTimer();
        InvalidateRender();
    }

    /// <summary>停止推进（层被隐藏 / 切成别的背景时调）。</summary>
    public void Stop()
    {
        if (!_running)
            return;

        _running = false;
        UpdateTimer();
    }

    private void UpdateTimer()
    {
        if (_running)
            _timer.Change(FrameIntervalMs, FrameIntervalMs);
        else
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>
    /// 定时器线程只负责排一次队：上一帧还没被 UI 线程消费掉时不再继续堆，
    /// 免得窗口忙的时候积一长串迟到的 tick 让时间跳变。
    /// </summary>
    private void QueueTick()
    {
        if (Interlocked.Exchange(ref _tickPending, 1) == 1)
            return;

        Ui.Post(DrainTick);
    }

    private void DrainTick()
    {
        Interlocked.Exchange(ref _tickPending, 0);
        OnTick();
    }

    private void OnTick()
    {
        if (!_running)
            return;

        // 用真实流逝时间推进：偶发卡顿后动画不会变慢，也不会因为一帧迟到就跳一大截。
        var now = Stopwatch.GetTimestamp();
        var dt = _lastTick == 0
            ? FrameIntervalMs / 1000.0
            : (now - _lastTick) / (double)Stopwatch.Frequency;
        _lastTick = now;
        dt = Math.Clamp(dt, 0.001, 0.15);

        _time += dt;

        if (_codec is not null && _frameCount > 1)
        {
            _frameLeftMs -= (int)Math.Round(dt * 1000);
            if (_frameLeftMs <= 0)
                AdvanceFrame();
        }

        InvalidateRender();
    }

    // ===== 动图解码 =====

    private void LoadCodec(string path)
    {
        try
        {
            // 流要一直留着：动图后面每帧还要从里面读，提前 Dispose 会让第二帧起全部取不到像素
            _stream = WallpaperTheme.OpenSource(path);
            if (_stream is null)
                return;

            _codec = SKCodec.Create(_stream);
            if (_codec is null)
            {
                ReleaseCodec();
                return;
            }

            var info = _codec.Info;
            var target = new SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            _frame = new SKBitmap(target);
            _frameCount = Math.Max(1, _codec.FrameCount);
            _frameIndex = 0;
            DecodeFrame(0);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "动态壁纸解码失败：{Path}", path);
            ReleaseCodec();
        }
    }

    private void DecodeFrame(int index)
    {
        if (_codec is null || _frame is null)
            return;

        try
        {
            var info = _frame.Info;
            var options = new SKCodecOptions(index);
            var result = _codec.GetPixels(info, _frame.GetPixels(), options);
            if (result != SKCodecResult.Success && result != SKCodecResult.IncompleteInput)
                return;

            _frameIndex = index;
            var durations = _codec.FrameInfo;
            _frameLeftMs = index < durations.Length && durations[index].Duration > 0
                ? durations[index].Duration
                : 100;

            _frameImage?.Dispose();
            _frameImage = SKImage.FromBitmap(_frame);
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "动图取帧失败");
        }
    }

    private void AdvanceFrame()
    {
        if (_frameCount <= 1)
            return;

        DecodeFrame((_frameIndex + 1) % _frameCount);
    }

    private void ReleaseCodec()
    {
        _frameImage?.Dispose();
        _frameImage = null;
        _frame?.Dispose();
        _frame = null;
        _codec?.Dispose();
        _codec = null;
        _stream?.Dispose();
        _stream = null;
        _frameCount = 1;
        _frameIndex = 0;
    }

    // ===== 绘制 =====

    protected override void RenderCore(RenderContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 2 || h < 2 || string.IsNullOrEmpty(_id))
            return;

        if (_frameImage is not null)
        {
            ctx.DrawImageUniform(_frameImage, new Rect(0, 0, w, h), crop: true);
            return;
        }

        RenderBuiltin(ctx, w, h);
    }

    private void RenderBuiltin(RenderContext ctx, double w, double h)
    {
        var aw = Math.Max(8, (int)Math.Ceiling(w / ArtDownscale));
        var ah = Math.Max(8, (int)Math.Ceiling(h / ArtDownscale));
        EnsureArt(aw, ah);

        var surface = _artSurface;
        if (surface is null)
            return;

        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        DynamicArt.Paint(canvas, _id, aw, ah, _time);

        using var image = surface.Snapshot();
        ctx.DrawImage(image, new Rect(0, 0, w, h));
    }

    private void EnsureArt(int width, int height)
    {
        if (_artSurface is not null && _artW == width && _artH == height)
            return;

        ReleaseArt();
        _artW = width;
        _artH = height;
        _artBitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        _artSurface = SKSurface.Create(_artBitmap.Info, _artBitmap.GetPixels(), _artBitmap.RowBytes);
    }

    private void ReleaseArt()
    {
        _artSurface?.Dispose();
        _artSurface = null;
        _artBitmap?.Dispose();
        _artBitmap = null;
        _artW = 0;
        _artH = 0;
    }

}
