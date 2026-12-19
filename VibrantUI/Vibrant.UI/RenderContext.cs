using SkiaSharp;

namespace Vibrant.UI;

/// <summary>
/// 绘制上下文。所有坐标都是**逻辑像素** —— 构造时已经按 DPI 缩放把画布矩阵设好，
/// 元素布局代码不需要知道屏幕是 100% 还是 150%。
///
/// <para>
/// 内部复用两个 SKPaint（填充 / 描边），每帧只改属性不新建对象 ——
/// 一个满屏界面每帧有上千次绘制调用，每处 new 一个 paint 就是上千次分配。
/// </para>
/// </summary>
public sealed class RenderContext
{
    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint _layer = new() { IsAntialias = true };
    private readonly Stack<int> _saves = new();

    public RenderContext(SKCanvas canvas, double scaling)
    {
        Canvas = canvas;
        Scaling = scaling;
    }

    public SKCanvas Canvas { get; }

    /// <summary>
    /// 这一帧画在哪块表面上（磨砂玻璃要回读像素）。离屏截图时同样有值；
    /// 后端给不出来就留空，玻璃会自己降级成"没有磨砂"。
    /// </summary>
    public SKSurface? Surface { get; set; }

    /// <summary>物理像素 / 逻辑像素。</summary>
    public double Scaling { get; }

    /// <summary>当前 Push 深度。自检用：每帧结束时应该是 0。</summary>
    public int Depth => _saves.Count;

    public void Push(double dx, double dy)
    {
        _saves.Push(Canvas.Save());
        if (dx != 0 || dy != 0)
            Canvas.Translate((float)dx, (float)dy);
    }

    public void Push(double dx, double dy, double scale)
    {
        _saves.Push(Canvas.Save());
        Canvas.Translate((float)dx, (float)dy);
        Canvas.Scale((float)scale);
    }

    /// <summary>整层半透明：SaveLayer + alpha，子元素自己的 alpha 会正确叠加。</summary>
    public void PushOpacity(double opacity)
    {
        _layer.Color = new SKColor(0, 0, 0, (byte)Math.Clamp(Math.Round(opacity * 255), 0, 255));
        _layer.BlendMode = SKBlendMode.SrcOver;
        _saves.Push(Canvas.SaveLayer(_layer));
    }

    public void PushClip(Rect rect)
    {
        _saves.Push(Canvas.Save());
        Canvas.ClipRect(ToSk(rect));
    }

    /// <summary>圆角裁剪（要自己配对 <see cref="Pop"/>）。玻璃的磨砂层、高光层都靠它收边。</summary>
    public void PushClipRound(Rect rect, double radius)
    {
        _saves.Push(Canvas.Save());
        ClipRoundRect(rect, radius);
    }

    /// <summary>
    /// 回读「这块矩形背后已经画好的像素」，是磨砂玻璃唯一的数据来源。
    ///
    /// <para>
    /// 读的是设备像素（当前画布矩阵含 DPI 缩放），返回的图也是设备像素 ——
    /// 调用方按逻辑坐标画回去即可，缩放由画布自己算。
    /// 非光栅后端（拿不到 <see cref="Surface"/>，或 GPU 拒绝回读）返回 null，
    /// 玻璃自动退化成"只有染色和高光"，不会崩也不会画黑块。
    /// </para>
    /// </summary>
    public SKImage? CaptureBackdrop(Rect localRect)
    {
        if (Surface is null || localRect.Width < 1 || localRect.Height < 1)
            return null;

        // SKCanvas 没有回读接口，像素只能从 surface 上取；
        // PeekPixels 是零拷贝视图，取子集再复制一块（尺寸 = 这一块，不是整窗）
        using var pixmap = Surface.PeekPixels();
        if (pixmap is null)
            return null;

        var device = Canvas.TotalMatrix.MapRect(ToSk(localRect));
        var x = (int)Math.Floor(device.Left);
        var y = (int)Math.Floor(device.Top);
        var w = (int)Math.Ceiling(device.Width);
        var h = (int)Math.Ceiling(device.Height);

        if (w <= 0 || h <= 0)
            return null;

        var subset = SKRectI.Intersect(
            new SKRectI(x, y, x + w, y + h),
            new SKRectI(0, 0, pixmap.Width, pixmap.Height));

        if (subset.Width <= 0 || subset.Height <= 0)
            return null;

        var view = pixmap.ExtractSubset(subset);
        if (view is null)
            return null;

        try
        {
            return SKImage.FromPixelCopy(view);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Pop()
    {
        if (_saves.Count == 0)
            return;

        Canvas.RestoreToCount(_saves.Pop());
    }

    public void FillRect(Rect rect, Color color)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || color.A == 0)
            return;

        _fill.Color = ToSk(color);
        Canvas.DrawRect(ToSk(rect), _fill);
    }

    public void FillRoundRect(Rect rect, double radius, Color color)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || color.A == 0)
            return;

        _fill.Color = ToSk(color);
        var r = (float)Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2);
        if (r <= 0.01f)
            Canvas.DrawRect(ToSk(rect), _fill);
        else
            Canvas.DrawRoundRect(ToSk(rect), r, r, _fill);
    }

    public void FillCircle(Point center, double radius, Color color)
    {
        if (radius <= 0 || color.A == 0)
            return;

        _fill.Color = ToSk(color);
        Canvas.DrawCircle((float)center.X, (float)center.Y, (float)radius, _fill);
    }

    public void StrokeRoundRect(Rect rect, double radius, Color color, double width = 1)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || color.A == 0 || width <= 0)
            return;

        _stroke.Color = ToSk(color);
        _stroke.StrokeWidth = (float)width;
        var r = (float)Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2);
        var inset = (float)(width / 2);
        var target = new SKRect(
            (float)rect.X + inset,
            (float)rect.Y + inset,
            (float)rect.Right - inset,
            (float)rect.Bottom - inset);

        if (r <= 0.01f)
            Canvas.DrawRect(target, _stroke);
        else
            Canvas.DrawRoundRect(target, Math.Max(0, r - inset), Math.Max(0, r - inset), _stroke);
    }

    /// <summary>画一条线，宽度按 1 物理像素对齐，避免发灰。</summary>
    public void StrokeLine(Point from, Point to, Color color, double width = 1)
    {
        if (color.A == 0 || width <= 0)
            return;

        _stroke.Color = ToSk(color);
        _stroke.StrokeWidth = (float)width;
        Canvas.DrawLine((float)from.X, (float)from.Y, (float)to.X, (float)to.Y, _stroke);
    }

    /// <summary>虚线（选中框、分隔装饰用）。</summary>
    public void StrokeDashedLine(Point from, Point to, Color color, double dash = 3, double width = 1)
    {
        if (color.A == 0)
            return;

        _stroke.Color = ToSk(color);
        _stroke.StrokeWidth = (float)width;
        _stroke.PathEffect = SKPathEffect.CreateDash(new[] { (float)dash, (float)dash }, 0);
        Canvas.DrawLine((float)from.X, (float)from.Y, (float)to.X, (float)to.Y, _stroke);
        _stroke.PathEffect = null;
    }

    public void ClipRect(Rect rect) => Canvas.ClipRect(ToSk(rect));

    public void ClipRoundRect(Rect rect, double radius)
    {
        var r = (float)Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2);
        if (r <= 0.01f)
            Canvas.ClipRect(ToSk(rect));
        else
            Canvas.ClipRoundRect(new SKRoundRect(ToSk(rect), r, r), SKClipOperation.Intersect, true);
    }

    /// <summary>画一段文字。位置是**基线左端**。</summary>
    public void DrawText(string text, double x, double baselineY, SKFont font, Color color)
    {
        if (string.IsNullOrEmpty(text) || color.A == 0)
            return;

        _fill.Color = ToSk(color);
        Canvas.DrawText(text, (float)x, (float)baselineY, SKTextAlign.Left, font, _fill);
    }

    public void DrawPath(SKPath path, Color fill, bool stroke = false, double strokeWidth = 1)
    {
        if (fill.A == 0 || path.IsEmpty)
            return;

        if (stroke)
        {
            _stroke.Color = ToSk(fill);
            _stroke.StrokeWidth = (float)strokeWidth;
            Canvas.DrawPath(path, _stroke);
        }
        else
        {
            _fill.Color = ToSk(fill);
            Canvas.DrawPath(path, _fill);
        }
    }

    public void DrawImage(SKImage image, Rect dest, double opacity = 1)
    {
        if (dest.Width <= 0 || dest.Height <= 0 || opacity <= 0)
            return;

        // 只用双线性，不要 MipmapMode.Linear：Skia 的 CPU 后端遇到没带 mipmap 的图
        // 会在每次绘制时现建一整条 mipmap 链 —— 整窗背景图每帧贴一次就是十几毫秒。
        _fill.Color = new SKColor(255, 255, 255, (byte)Math.Clamp(Math.Round(opacity * 255), 0, 255));
        Canvas.DrawImage(image, ToSk(dest), BilinearSampling, _fill);
    }

    /// <summary>把图片按 Uniform / Fill 摆进目标矩形（等比缩放，居中留白）。</summary>
    public void DrawImageUniform(SKImage image, Rect dest, bool crop = false)
    {
        var iw = image.Width;
        var ih = image.Height;
        if (iw <= 0 || ih <= 0 || dest.Width <= 0 || dest.Height <= 0)
            return;

        var scale = crop
            ? Math.Max(dest.Width / iw, dest.Height / ih)
            : Math.Min(dest.Width / iw, dest.Height / ih);

        var w = iw * scale;
        var h = ih * scale;
        var rect = new Rect(dest.X + (dest.Width - w) / 2, dest.Y + (dest.Height - h) / 2, w, h);

        if (!crop)
        {
            DrawImage(image, rect);
            return;
        }

        PushClip(dest);
        DrawImage(image, rect);
        Pop();
    }

    /// <summary>
    /// 用多层低透明度圆角矩形近似的高斯阴影。不用 SKImageFilter 是因为它每次尺寸变化都要
    /// 重新建滤镜对象，而弹层一两帧内就会被重建好几次；8 层内嵌在 60fps 下几乎看不出来。
    /// </summary>
    public void DrawSoftShadow(Rect rect, double radius, double blur, Color color)
    {
        if (color.A == 0 || blur <= 0)
            return;

        const int layers = 8;
        for (var i = layers; i >= 1; i--)
        {
            var spread = blur * i / layers;
            var alpha = color.A * (1.0 / layers) * (1 - (double)(i - 1) / (layers + 2));
            FillRoundRect(rect.Inflate(spread), radius + spread, color.WithAlpha((byte)Math.Clamp(alpha, 0, 255)));
        }
    }

    public static SKColor ToSk(Color c) => new(c.R, c.G, c.B, c.A);

    private static readonly SKSamplingOptions BilinearSampling = new(SKFilterMode.Linear);

    public static SKRect ToSk(Rect r) => new((float)r.X, (float)r.Y, (float)r.Right, (float)r.Bottom);
}
