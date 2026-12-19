using System.Diagnostics;
using SkiaSharp;
using VibrantbitLauncher.Helpers;

namespace VibrantbitLauncher;

/// <summary>
/// 动态壁纸层：内置的程序化动态壁纸（网格扭曲 / 流光），或用户挑的动图文件（GIF / 动态 WebP）。
///
/// <para>
/// 帧时钟不占主帧循环：一个 40ms 的定时器往 UI 线程 Post 一次，改完时间就
/// <see cref="Element.InvalidateRender"/> 要一帧。窗口被后台挡住 / 切成别的背景时
/// 调 <see cref="Stop"/> 把定时器摘掉，不会白白重绘。
/// </para>
/// <para>
/// 流光是低频渐变，先画到 1/4 大小的离屏表面上再平滑放大：像素量少十六倍，
/// 单帧耗时从二十多毫秒降到一两毫秒，不会再拖住整个窗口的帧循环。
/// 网格扭曲（grid）另有一套网格仿真：整窗被分成 15 列小格，指针拖拽 / 点击涟漪 /
/// 待机漂移推动每格位移，图按格错位重画 —— 灵感来自 React Bits 的 GridDistortion。
/// </para>
/// </summary>
public sealed class DynamicWallpaper : Element
{
    /// <summary>帧间隔：40ms 约 25fps。再快对壁纸没有意义，只会多占 CPU。</summary>
    private const int FrameIntervalMs = 40;

    /// <summary>流光壁纸的离屏分辨率：逻辑尺寸的 1/4。</summary>
    private const int ArtDownscale = 4;

    // ===== 网格扭曲参数（对齐 React Bits GridDistortion 默认值） =====
    private const int GridCols = 15;
    private const float GridRadius = 0.18f;
    private const float GridStrength = 0.15f;
    private const float GridRelaxation = 0.96f;
    private const float GridIdle = 0.3f;
    private const float GridGain = 18f;
    private const float RippleLife = 1.6f;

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

    // ===== 网格扭曲（grid） =====
    private string _gridImagePath = string.Empty;
    private SKImage? _gridImage;
    private SKPaint? _gridPaint;
    private float _gridImageAspect = 1f;
    private bool _gridLoaded;
    private float _reveal;
    private int _cols;
    private int _rows;
    private float[] _gsim = [];   // 每格位移（归一化到宽 / 高）
    private float[] _gout = [];
    private float _pointerX;
    private float _pointerY;
    private float _pointerPx;
    private float _pointerPy;
    private bool _pointerInside;
    private double _lastMove = -10;
    private float _phantom = 1f;
    private bool _pointerHooked;
    private readonly List<(float X, float Y, double Start)> _ripples = [];
    private readonly Random _gridRandom = new(20261219);

    public DynamicWallpaper()
    {
        // 纯壁纸层，不能吃掉任何点击
        HitTestMode = HitTestMode.None;
        _timer = new Timer(_ => QueueTick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>
    /// 网格扭曲壁纸要扭的那张图（图片壁纸路径或默认壁纸）。
    /// Shell 在刷背景时同步过来；已经是 grid 时换图立刻重载。
    /// </summary>
    public string GridImagePath
    {
        get => _gridImagePath;
        set
        {
            var path = value ?? string.Empty;
            if (string.Equals(path, _gridImagePath, StringComparison.OrdinalIgnoreCase))
                return;

            _gridImagePath = path;
            if (_id == "grid")
                LoadGridImage(path);
        }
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
            ReleaseGrid();
            if (!DynamicArt.IsBuiltin(id))
            {
                LoadCodec(id);
            }
            else if (id == "grid")
            {
                // 进场：图先打乱再落定（intro），渐显归零等仿真推起来
                LoadGridImage(_gridImagePath);
                _reveal = 0;
                EnsureGridLayout((float)Bounds.Width, (float)Bounds.Height);
                ScrambleGrid();
            }
        }

        if (play && !_running)
            _lastTick = 0;

        _running = play;
        UpdateTimer();

        // 性能模式 / 截图自检：不启动定时器，但也要画出一帧完整的静态图
        if (id == "grid" && !play && _gridLoaded)
        {
            EnsureGridLayout((float)Bounds.Width, (float)Bounds.Height);
            Array.Copy(_gsim, _gout, _gsim.Length);
            _reveal = 1;
        }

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

        if (_id == "grid")
            StepGrid(dt);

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

        if (_id == "grid")
        {
            RenderGrid(ctx, w, h);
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

    // ===== 网格扭曲（grid）：移植自 React Bits 的 GridDistortion =====

    /// <summary>
    /// 推进一步网格仿真：位移按松弛系数衰减、指针笔刷 / 待机漂移推动格子、
    /// 涟漪从点击处往外推一圈格子，最后把要画的结果落进 <see cref="_gout"/>。
    /// </summary>
    private void StepGrid(double dt)
    {
        var w = (float)Bounds.Width;
        var h = (float)Bounds.Height;
        if (w < 2 || h < 2)
            return;

        EnsurePointerHook();
        EnsureGridLayout(w, h);
        if (_gsim.Length == 0)
            return;

        // 位移衰减：relaxation 越高落定越慢。按 60fps 基准换算，帧率无关。
        var decay = (float)Math.Pow(GridRelaxation, dt * 60);
        var peak = 0f;
        for (var i = 0; i < _gsim.Length; i++)
        {
            _gsim[i] *= decay;
            if (Math.Abs(_gsim[i]) < 1e-5f)
                _gsim[i] = 0;
            else
                peak = Math.Max(peak, Math.Abs(_gsim[i]));
        }

        // 指针笔刷：两次仿真之间指针走了多远，就把沿路的格子拽多远（drag 模式）
        var dx = _pointerX - _pointerPx;
        var dy = _pointerY - _pointerPy;
        _pointerPx = _pointerX;
        _pointerPy = _pointerY;
        if (_pointerInside && (dx != 0 || dy != 0))
        {
            _lastMove = _time;
            GridBrush(w, h, _pointerX, _pointerY, dx, dy, 1f);
            peak = Math.Max(peak, 1e-3f);
        }

        // 待机漂移：指针闲下来后一个"幻影"指针按李萨如轨迹慢慢游，画面保持活着
        var resting = _time - _lastMove > 2.5;
        _phantom = Math.Clamp(_phantom + (resting ? (float)dt : -(float)dt * 3), 0, 1);
        if (GridIdle > 0 && _phantom > 0)
        {
            var (x, y) = Wander(w, h, _time);
            var (px, py) = Wander(w, h, _time - dt);
            GridBrush(w, h, x, y, x - px, y - py, GridIdle * 0.6f * _phantom * _phantom);
        }

        // 渐显：图装载后 0.6 秒淡入到位
        if (_gridLoaded && _reveal < 1)
            _reveal = Math.Min(1f, _reveal + (float)dt / 0.6f);

        ComposeGridRipples(w, h);
    }

    /// <summary>网格布局：15 列，行数按容器长宽比走，格子保持方形。尺寸变了重开数组（位移归零）。</summary>
    private void EnsureGridLayout(float w, float h)
    {
        var cols = GridCols;
        var rows = Math.Max(1, (int)MathF.Round(cols * h / Math.Max(1f, w)));
        if (cols == _cols && rows == _rows)
            return;

        _cols = cols;
        _rows = rows;
        _gsim = new float[cols * rows * 2];
        _gout = new float[cols * rows * 2];
    }

    /// <summary>进场打乱：每格从最大 12% 画面尺寸的随机位移开始，让整张图落定成原样。</summary>
    private void ScrambleGrid()
    {
        if (_gsim.Length == 0)
            return;

        var w = (float)Math.Max(1, Bounds.Width);
        var h = (float)Math.Max(1, Bounds.Height);
        var reach = Math.Min(w, h) * 0.12f;
        for (var i = 0; i < _gsim.Length; i += 2)
        {
            _gsim[i] = (float)(_gridRandom.NextDouble() * 2 - 1) * reach / w;
            _gsim[i + 1] = (float)(_gridRandom.NextDouble() * 2 - 1) * reach / h;
        }
    }

    /// <summary>
    /// 指针笔刷：把半径内的格子沿指针移动方向推出去（位移量按距离平方衰减，
    /// 总位移用 tanh 软限幅，拖得再快也不会把格子甩飞）。
    /// </summary>
    private void GridBrush(float w, float h, float x, float y, float dx, float dy, float weight)
    {
        if (_gsim.Length == 0 || GridStrength <= 0)
            return;

        var reach = Math.Max(1f, GridRadius * w);
        var cellW = w / _cols;
        var cellH = h / _rows;
        var speed = MathF.Sqrt(dx * dx + dy * dy);
        var limit = (0.25f + GridStrength) * 0.4f * w;
        var fromCol = Math.Max(0, (int)MathF.Floor((x - reach) / cellW));
        var toCol = Math.Min(_cols - 1, (int)MathF.Floor((x + reach) / cellW));
        var fromRow = Math.Max(0, (int)MathF.Floor((y - reach) / cellH));
        var toRow = Math.Min(_rows - 1, (int)MathF.Floor((y + reach) / cellH));

        for (var row = fromRow; row <= toRow; row++)
        {
            for (var col = fromCol; col <= toCol; col++)
            {
                var ox = (col + 0.5f) * cellW - x;
                var oy = (row + 0.5f) * cellH - y;
                var distance = MathF.Sqrt(ox * ox + oy * oy);
                if (distance >= reach)
                    continue;

                var t = 1f - (distance / reach) * (distance / reach);
                var k = GridStrength * GridGain * weight * t * t;
                var i = (row * _cols + col) * 2;
                var px = _gsim[i] * w + dx * k;
                var py = _gsim[i + 1] * h + dy * k;
                var length = MathF.Sqrt(px * px + py * py);
                var scale = length > 0 ? limit * MathF.Tanh(length / limit) / length : 0;
                _gsim[i] = px * scale / w;
                _gsim[i + 1] = py * scale / h;
            }
        }
    }

    /// <summary>待机漂移的幻影指针轨迹：两个不同频率的正弦叠出来的慢速李萨如曲线。</summary>
    private (float X, float Y) Wander(float w, float h, double t)
    {
        var x = w * (0.5f + 0.34f * MathF.Sin((float)(t * 0.43)) + 0.08f * MathF.Sin((float)(t * 1.21 + 1.7)));
        var y = h * (0.5f + 0.30f * MathF.Sin((float)(t * 0.61 + 0.9)) + 0.08f * MathF.Cos((float)(t * 1.03 + 0.4)));
        return (x, y);
    }

    /// <summary>把仿真位移落进输出缓冲，再叠上所有还活着的点击涟漪。</summary>
    private void ComposeGridRipples(float w, float h)
    {
        Array.Copy(_gsim, _gout, _gsim.Length);
        if (_ripples.Count == 0 || _gout.Length == 0)
            return;

        var cellW = w / _cols;
        var cellH = h / _rows;
        var span = MathF.Sqrt(w * w + h * h);
        var band = Math.Max(cellW, cellH) * 1.2f + span * 0.03f;
        var amount = w * (0.03f + GridStrength * 0.3f);

        _ripples.RemoveAll(r => _time - r.Start >= RippleLife);
        foreach (var ripple in _ripples)
        {
            var age = (_time - ripple.Start) / RippleLife;
            var front = (float)age * span * 0.75f;
            var fade = (1 - (float)age) * (1 - (float)age);
            for (var row = 0; row < _rows; row++)
            {
                for (var col = 0; col < _cols; col++)
                {
                    var ox = (col + 0.5f) * cellW - ripple.X;
                    var oy = (row + 0.5f) * cellH - ripple.Y;
                    var distance = MathF.Sqrt(ox * ox + oy * oy);
                    if (distance <= 0)
                        continue;

                    var wave = MathF.Exp(-((distance - front) / band) * ((distance - front) / band)) * fade;
                    if (wave < 0.002f)
                        continue;

                    var i = (row * _cols + col) * 2;
                    _gout[i] += ox / distance * (wave * amount / w);
                    _gout[i + 1] += oy / distance * (wave * amount / h);
                }
            }
        }
    }

    /// <summary>
    /// 画网格：先整张 cover 铺底（绝大多数格子没被推走时零额外开销），
    /// 再把位移超过半像素的格子按「源矩形偏移」重画 —— 每格显示的是图像里挪了
    /// 同样一段的内容，就是 React Bits 那个 per-cell 错位的效果。
    /// </summary>
    private void RenderGrid(RenderContext ctx, double w, double h)
    {
        if (_gridImage is null)
        {
            // 图没装载成功：退回流光的画法，至少有一块会动的深色底
            RenderBuiltin(ctx, w, h);
            return;
        }

        var canvas = ctx.Canvas;
        var fw = (float)w;
        var fh = (float)h;
        _gridPaint ??= new SKPaint { IsAntialias = false };

        // 渐显（intro）：整层按 reveal 淡入
        if (_reveal < 1)
            _gridPaint.Color = SKColors.White.WithAlpha((byte)Math.Clamp(_reveal * 255, 0, 255));
        else if (_gridPaint.Color.Alpha != 255)
            _gridPaint.Color = SKColors.White;

        // 图像里参与采样的窗口（cover 裁切：等比缩到盖满，居中裁掉溢出）
        var iw = _gridImage.Width;
        var ih = _gridImage.Height;
        var scale = MathF.Max(fw / iw, fh / ih);
        var winW = fw / scale;
        var winH = fh / scale;
        var winX = (iw - winW) / 2;
        var winY = (ih - winH) / 2;

        var window = SKRect.Create(winX, winY, winW, winH);
        var dest = SKRect.Create(0, 0, fw, fh);
        canvas.DrawImage(_gridImage, window, dest, _gridPaint);

        // 位移格子逐格错位重画
        if (_gout.Length > 0)
        {
            var kx = winW / fw;
            var ky = winH / fh;
            var cellW = fw / _cols;
            var cellH = fh / _rows;
            for (var row = 0; row < _rows; row++)
            {
                for (var col = 0; col < _cols; col++)
                {
                    var i = (row * _cols + col) * 2;
                    var sx = _gout[i] * fw;
                    var sy = _gout[i + 1] * fh;
                    if (Math.Abs(sx) < 0.4f && Math.Abs(sy) < 0.4f)
                        continue;

                    var x0 = col * cellW;
                    var y0 = row * cellH;
                    var src = SKRect.Create(
                        winX + (x0 - sx) * kx, winY + (y0 - sy) * ky,
                        cellW * kx, cellH * ky);
                    var cell = SKRect.Create(x0, y0, cellW, cellH);
                    canvas.DrawImage(_gridImage, src, cell, _gridPaint);
                }
            }
        }
    }

    /// <summary>装载网格扭曲要扭的那张图（走 WallpaperTheme 的路径解析：磁盘 / 内嵌资源都行）。</summary>
    private void LoadGridImage(string? path)
    {
        ReleaseGridImage();
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            using var stream = WallpaperTheme.OpenSource(path);
            if (stream is null)
                return;

            using var bitmap = SKBitmap.Decode(stream);
            if (bitmap is null)
                return;

            _gridImage = SKImage.FromBitmap(bitmap);
            _gridImageAspect = bitmap.Width / (float)Math.Max(1, bitmap.Height);
            _gridLoaded = true;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "网格扭曲壁纸装载失败：{Path}", path);
        }
    }

    private void ReleaseGridImage()
    {
        _gridImage?.Dispose();
        _gridImage = null;
        _gridPaint?.Dispose();
        _gridPaint = null;
        _gridLoaded = false;
    }

    private void ReleaseGrid()
    {
        ReleaseGridImage();
        _gsim = [];
        _gout = [];
        _cols = 0;
        _rows = 0;
        _ripples.Clear();
        _reveal = 1;
        _phantom = 1;
        _lastMove = -10;
        _pointerInside = false;
    }

    // ===== 网格扭曲的指针输入 =====
    // 壁纸层 HitTestMode.None 收不到命中事件，直接挂窗口级原始指针：
    // 反正它铺满整窗，窗口坐标就是它的本地坐标，也不影响页面上任何控件。

    private void EnsurePointerHook()
    {
        if (_pointerHooked)
            return;

        var window = Vibrant.UI.Application.Current?.Window;
        if (window is null)
            return;

        _pointerHooked = true;
        window.PointerMoved += GridOnPointerMoved;
        window.PointerPressed += GridOnPointerPressed;
        window.PointerLeft += GridOnPointerLeft;
    }

    private void GridOnPointerMoved(Point point, bool left, bool right)
    {
        var w = (float)Bounds.Width;
        var h = (float)Bounds.Height;
        var x = (float)point.X;
        var y = (float)point.Y;
        var inside = x >= 0 && y >= 0 && x <= w && y <= h;
        if (inside && !_pointerInside)
        {
            // 刚从外面进来：上一位置重置到当前位置，不然第一帧会把整段位移砸在同一处
            _pointerPx = x;
            _pointerPy = y;
        }

        _pointerX = x;
        _pointerY = y;
        _pointerInside = inside;
    }

    private void GridOnPointerPressed(Point point, bool left, int clickCount)
    {
        if (!left)
            return;

        var w = (float)Bounds.Width;
        var h = (float)Bounds.Height;
        var x = (float)point.X;
        var y = (float)point.Y;
        if (x < 0 || y < 0 || x > w || y > h)
            return;

        _ripples.Add((x, y, _time));
        if (_ripples.Count > 4)
            _ripples.RemoveAt(0);
    }

    private void GridOnPointerLeft()
    {
        _pointerInside = false;
    }
}
