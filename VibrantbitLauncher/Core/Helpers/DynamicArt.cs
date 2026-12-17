using SkiaSharp;

namespace VibrantbitLauncher.Helpers;

/// <summary>
/// 内置动态壁纸的画法。
///
/// <para>
/// 不做视频解码：三套动态壁纸都是纯 SkiaSharp 的渐变与光斑（极光 / 星云 / 流光），
/// 每帧只画一块底色和几个径向 / 线性渐变，软件渲染也能跑。每套都有自己的主色调，
/// 主题色识别会把一帧样张当真壁纸来取色（见 <see cref="WallpaperTheme"/>），不是写死的。
/// </para>
/// </summary>
public static class DynamicArt
{
    /// <summary>内置动态壁纸表：id（写进设置）与设置页里的名字。</summary>
    public static readonly (string Id, string Name)[] Builtins =
    {
        ("aurora", "极光"),
        ("nebula", "星云"),
        ("flow", "流光"),
    };

    public const string DefaultId = "aurora";

    /// <summary>是不是内置动态壁纸的 id。</summary>
    public static bool IsBuiltin(string? id) => id is "aurora" or "nebula" or "flow";

    /// <summary>
    /// 把配置里存的值规整成「内置 id」或「动图文件路径」。
    /// 空值 / 不认识的内置 id / 名字（"极光"）都尽量认回来，认不回来就当文件路径。
    /// </summary>
    public static string Resolve(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return DefaultId;

        var value = raw.Trim();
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

    /// <summary>画一帧。尺寸是逻辑像素，时间单位秒。</summary>
    public static void Paint(SKCanvas canvas, string? raw, float w, float h, double time)
    {
        if (w < 2 || h < 2)
            return;

        canvas.Save();
        canvas.ClipRect(SKRect.Create(0, 0, w, h));
        switch (Resolve(raw))
        {
            case "nebula":
                PaintNebula(canvas, w, h, time);
                break;
            case "flow":
                PaintFlow(canvas, w, h, time);
                break;
            default:
                PaintAurora(canvas, w, h, time);
                break;
        }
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
        Paint(canvas, raw, width, height, 7.3);
        using var image = surface.Snapshot();
        return SKBitmap.FromImage(image);
    }

    // ===== 极光：极夜底 + 四条自下而上漫开的光幕 =====

    private static void PaintAurora(SKCanvas canvas, float w, float h, double t)
    {
        FillBase(canvas, w, h, 0x05, 0x0A, 0x18, 0x0A, 0x1A, 0x2E, 0x07, 0x14, 0x26);

        var bands = new (uint Color, double Phase, double Speed, double OffsetX, double Radius)[]
        {
            (0x2BE8B0, 0.0, 0.21, 0.24, 0.36),
            (0x41A9FF, 1.9, 0.17, 0.56, 0.40),
            (0x8E6BFF, 3.1, 0.14, 0.82, 0.32),
            (0x4CE0C8, 4.4, 0.26, 0.42, 0.22),
        };

        foreach (var (color, phase, speed, offsetX, radius) in bands)
        {
            var cx = (float)(w * (offsetX + 0.09 * Math.Sin(t * speed + phase)));
            var cy = (float)(h * (0.60 + 0.12 * Math.Sin(t * speed * 0.7 + phase * 1.7)));
            var r = (float)(w * radius);

            using var shader = SKShader.CreateRadialGradient(
                new SKPoint(cx, cy), r,
                new[] { Rgb(color, 80), Rgb(color, 38), Rgb(color, 0) },
                new[] { 0f, 0.52f, 1f },
                SKShaderTileMode.Clamp);
            using var paint = new SKPaint { IsAntialias = true, Shader = shader, BlendMode = SKBlendMode.Plus };
            canvas.DrawCircle(cx, cy, r, paint);
        }

        // 贴着顶部的冷色微光：光幕的"源头"
        var topShade = SKShader.CreateLinearGradient(
            new SKPoint(0, 0), new SKPoint(0, h * 0.5f),
            new[] { Rgb(0x63FFE0, 26), Rgb(0x63FFE0, 0) },
            new[] { 0f, 1f }, SKShaderTileMode.Clamp);
        using (topShade)
        using (var paint = new SKPaint { IsAntialias = true, Shader = topShade })
            canvas.DrawRect(SKRect.Create(0, 0, w, h * 0.5f), paint);
    }

    // ===== 星云：深紫底 + 漂移的星云团 + 会闪的星点 =====

    private static void PaintNebula(SKCanvas canvas, float w, float h, double t)
    {
        FillBase(canvas, w, h, 0x05, 0x04, 0x0E, 0x12, 0x0A, 0x2A, 0x0A, 0x06, 0x18);

        var clouds = new (uint Color, double Phase, double Speed, double X, double Y, double Radius)[]
        {
            (0xC84BFF, 0.0, 0.13, 0.28, 0.40, 0.52),
            (0x4B5BFF, 2.2, 0.11, 0.70, 0.55, 0.50),
            (0xFF5C9E, 4.1, 0.16, 0.52, 0.26, 0.40),
            (0x33E0FF, 5.3, 0.19, 0.20, 0.78, 0.34),
        };

        foreach (var (color, phase, speed, x, y, radius) in clouds)
        {
            var cx = (float)(w * (x + 0.06 * Math.Sin(t * speed + phase)));
            var cy = (float)(h * (y + 0.07 * Math.Cos(t * speed * 0.8 + phase)));
            var r = (float)(w * radius);

            using var shader = SKShader.CreateRadialGradient(
                new SKPoint(cx, cy), r,
                new[] { Rgb(color, 70), Rgb(color, 30), Rgb(color, 0) },
                new[] { 0f, 0.5f, 1f },
                SKShaderTileMode.Clamp);
            using var paint = new SKPaint { IsAntialias = true, Shader = shader, BlendMode = SKBlendMode.Plus };
            canvas.DrawCircle(cx, cy, r, paint);
        }

        // 星点：固定随机种子 → 每帧同一批位置，只在亮度上呼吸
        var rnd = new Random(20261207);
        for (var i = 0; i < 110; i++)
        {
            var sx = (float)(rnd.NextDouble() * w);
            var sy = (float)(rnd.NextDouble() * h);
            var r = (float)(0.6 + rnd.NextDouble() * 1.4);
            var phase = rnd.NextDouble() * Math.PI * 2;
            var twinkle = 0.30 + 0.70 * (0.5 + 0.5 * Math.Sin(t * 1.4 + phase));

            using var paint = new SKPaint
            {
                IsAntialias = true,
                Color = new SKColor(255, 255, 255, (byte)Math.Clamp(twinkle * 200, 0, 255))
            };
            canvas.DrawCircle(sx, sy, r, paint);
        }
    }

    // ===== 流光：近黑底 + 几条缓慢横移的斜向光带 =====

    private static void PaintFlow(SKCanvas canvas, float w, float h, double t)
    {
        FillBase(canvas, w, h, 0x08, 0x0A, 0x12, 0x0E, 0x0A, 0x18, 0x07, 0x08, 0x10);

        canvas.Save();
        canvas.Translate(w / 2, h / 2);
        canvas.RotateDegrees((float)(-24 + 5 * Math.Sin(t * 0.18)));

        var ribbons = new (uint Color, double Phase, double Speed, double Y, double Height)[]
        {
            (0xFF8A4C, 0.0, 0.15, -0.25, 0.20),
            (0xFF4F8B, 1.4, 0.12, -0.05, 0.22),
            (0x5B7CFF, 2.8, 0.18, 0.16, 0.22),
            (0x2BD9C4, 4.0, 0.14, 0.34, 0.18),
        };

        foreach (var (color, phase, speed, yRatio, heightRatio) in ribbons)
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
