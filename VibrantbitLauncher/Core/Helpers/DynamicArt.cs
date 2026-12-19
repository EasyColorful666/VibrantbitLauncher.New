using SkiaSharp;

namespace VibrantbitLauncher.Helpers;

/// <summary>
/// 内置动态壁纸的画法。
///
/// <para>
/// 不做视频解码：「流光」是纯 SkiaSharp 的渐变与光带，每帧只画一块底色和几条线性渐变，
/// 软件渲染也能跑；「网格扭曲」的仿真与绘制在 <see cref="DynamicWallpaper"/> 里（要跟着指针动），
/// 这里只负责 id / 名字 / 取色样张。主题色识别会把一帧样张当真壁纸来取色
/// （见 <see cref="WallpaperTheme"/>），不是写死的。
/// </para>
/// </summary>
public static class DynamicArt
{
    /// <summary>内置动态壁纸表：id（写进设置）与设置页里的名字。</summary>
    public static readonly (string Id, string Name)[] Builtins =
    {
        ("grid", "网格扭曲"),
        ("flow", "流光"),
    };

    /// <summary>网格扭曲壁纸要扭的那张图：Shell 每次刷背景时同步过来（图片壁纸路径或默认壁纸）。</summary>
    public static string? GridImagePath;

    public const string DefaultId = "grid";

    /// <summary>是不是内置动态壁纸的 id。</summary>
    public static bool IsBuiltin(string? id) => id is "grid" or "flow";

    /// <summary>
    /// 把配置里存的值规整成「内置 id」或「动图文件路径」。
    /// 旧版存过的极光 / 星云已经下架，统一并回流光；认不回来就当文件路径。
    /// </summary>
    public static string Resolve(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return DefaultId;

        var value = raw.Trim();
        if (value is "aurora" or "nebula" or "极光" or "星云")
            return "flow";

        if (IsBuiltin(value))
            return value;

        foreach (var (id, name) in Builtins)
        {
            if (string.Equals(name, value, StringComparison.OrdinalIgnoreCase))
                return id;
        }

        return value;
    }

    /// <summary>是不是「用户选的动图文件」。</summary>
    public static bool IsFile(string? raw) => !IsBuiltin(Resolve(raw));

    /// <summary>设置页里显示的名字：内置用中文名，文件只显示文件名。</summary>
    public static string DisplayName(string? raw)
    {
        var value = Resolve(raw);
        foreach (var (id, name) in Builtins)
        {
            if (id == value)
                return name;
        }

        var file = Path.GetFileName(value);
        return string.IsNullOrEmpty(file) ? value : file;
    }

    /// <summary>画一帧。尺寸是逻辑像素，时间单位秒。网格扭曲不走这里（要仿真状态，见 DynamicWallpaper）。</summary>
    public static void Paint(SKCanvas canvas, string? raw, float w, float h, double time)
    {
        if (w < 2 || h < 2)
            return;

        canvas.Save();
        canvas.ClipRect(SKRect.Create(0, 0, w, h));
        PaintFlow(canvas, w, h, time);
        canvas.Restore();
    }

    /// <summary>画一张缩略样张给主题色识别用（取一个中段时刻，色彩分布比第 0 帧更均衡）。</summary>
    public static SKBitmap? RenderSample(string? raw, int width = 160, int height = 100)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        if (surface is null)
            return null;

        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Black);

        // 网格扭曲的主色调就是它扭的那张图：直接把图 cover 到样张上取色，
        // 图缺失才退回流光的深底色。
        if (Resolve(raw) == "grid")
        {
            using var stream = WallpaperTheme.OpenSource(GridImagePath ?? string.Empty);
            using var bitmap = stream is null ? null : SKBitmap.Decode(stream);
            if (bitmap is not null)
            {
                var scale = Math.Max(width / (float)bitmap.Width, height / (float)bitmap.Height);
                var drawW = bitmap.Width * scale;
                var drawH = bitmap.Height * scale;
                canvas.DrawBitmap(bitmap, SKRect.Create((width - drawW) / 2, (height - drawH) / 2, drawW, drawH));
                using var image = surface.Snapshot();
                return SKBitmap.FromImage(image);
            }
        }

        Paint(canvas, raw, width, height, 7.3);
        using var fallback = surface.Snapshot();
        return SKBitmap.FromImage(fallback);
    }

    /// <summary>流光光带：颜色 / 相位 / 速度 / 纵向位置 / 高度（占高比）。</summary>
    private static readonly (uint Color, double Phase, double Speed, double Y, double Height)[] FlowRibbons =
    {
        (0xFF8A4C, 0.0, 0.15, -0.25, 0.20),
        (0xFF4F8B, 1.4, 0.12, -0.05, 0.22),
        (0x5B7CFF, 2.8, 0.18, 0.16, 0.22),
        (0x2BD9C4, 4.0, 0.14, 0.34, 0.18),
    };

    // ===== 流光：近黑底 + 几条缓慢横移的斜向光带 =====

    private static void PaintFlow(SKCanvas canvas, float w, float h, double t)
    {
        FillBase(canvas, w, h, 0x08, 0x0A, 0x12, 0x0E, 0x0A, 0x18, 0x07, 0x08, 0x10);

        canvas.Save();
        canvas.Translate(w / 2, h / 2);
        canvas.RotateDegrees((float)(-24 + 5 * Math.Sin(t * 0.18)));

        foreach (var (color, phase, speed, yRatio, heightRatio) in FlowRibbons)
        {
            var cx = (float)(w * 0.22 * Math.Sin(t * speed + phase));
            var bandH = (float)(h * 1.5 * heightRatio);
            var cy = (float)(h * 1.5 * yRatio);
            var half = (float)(w * 1.35);

            using var shader = SKShader.CreateLinearGradient(
                new SKPoint(cx - half, 0), new SKPoint(cx + half, 0),
                new[] { Rgb(color, 0), Rgb(color, 86), Rgb(color, 0) },
                new[] { 0f, 0.5f, 1f },
                SKShaderTileMode.Clamp);
            using var paint = new SKPaint { IsAntialias = true, Shader = shader, BlendMode = SKBlendMode.Plus };
            canvas.DrawRect(SKRect.Create(cx - half, cy, half * 2, bandH), paint);
        }

        canvas.Restore();
    }

    // ===== 小工具 =====

    private static void FillBase(
        SKCanvas canvas, float w, float h,
        byte r1, byte g1, byte b1, byte r2, byte g2, byte b2, byte r3, byte g3, byte b3)
    {
        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0), new SKPoint(0, h),
            new[]
            {
                new SKColor(r1, g1, b1),
                new SKColor(r2, g2, b2),
                new SKColor(r3, g3, b3)
            },
            new[] { 0f, 0.55f, 1f },
            SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawRect(SKRect.Create(0, 0, w, h), paint);
    }

    private static SKColor Rgb(uint rgb, byte alpha = 255) => new(
        (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF), alpha);
}
