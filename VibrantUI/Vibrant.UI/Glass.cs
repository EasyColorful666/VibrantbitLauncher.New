using SkiaSharp;

namespace Vibrant.UI;

/// <summary>
/// 一块玻璃的配方。
///
/// <para>
/// 分两层意思：<b>磨砂</b>（<see cref="Frost"/>，真的去读背后的像素再糊掉）和<b>玻璃感</b>
/// （<see cref="Tint"/> 染色 + <see cref="Sheen"/> 顶部高光 + <see cref="Rim"/> 边缘亮线）。
/// 前者贵，只有大面板吃得消；小控件一律只做后者 —— 在纯白页面上，磨砂一层白布本来也看不出来。
/// </para>
/// </summary>
public readonly record struct GlassSpec
{
    /// <summary>染色不透明度（0~1）。浅色主题染白、深色主题染底色。</summary>
    public double Tint { get; init; }

    /// <summary>磨砂强度（0~1）。0 表示不读背后像素，只画染色与高光。</summary>
    public double Frost { get; init; }

    /// <summary>背景放大比例：玻璃是有厚度的透镜，边缘会把背后的东西微微放大。</summary>
    public double Refraction { get; init; }

    /// <summary>顶部高光强度（0~1）：光从上方来，玻璃上半截更亮。</summary>
    public double Sheen { get; init; }

    /// <summary>边缘亮线强度（0~1）：上沿最亮、两侧次之、下沿留一点反光。</summary>
    public double Rim { get; init; }

    /// <summary>外投影不透明度（0~1）。只有浮起来的玻璃才需要。</summary>
    public double Shadow { get; init; }

    /// <summary>覆盖元素自己的圆角（0 = 用元素给的）。</summary>
    public double Radius { get; init; }

    /// <summary>
    /// 染色层的上下渐变强度（0~1）。玻璃有厚度、光从上方来，
    /// 上沿比下沿亮一点点才会有"一块料"的实感 —— 纯平的色块永远像纸不像玻璃。
    /// </summary>
    public double Gradient { get; init; }

    public bool IsEmpty => Tint <= 0 && Frost <= 0 && Sheen <= 0 && Rim <= 0 && Shadow <= 0;

    /// <summary>大面板：标题栏、侧栏。真磨砂，但染色轻，让背后的壁纸透出来。</summary>
    public static GlassSpec Panel(double tint = 0.45, double radius = 0) => new()
    {
        Tint = tint,
        Frost = 1,
        Refraction = 0.02,
        Sheen = 0.45,
        Rim = 0.80,
        Shadow = 0.10,
        Gradient = 0.9,
        Radius = radius
    };

    /// <summary>浮层：对话框、通知条、菜单。磨砂更厚 + 投影。</summary>
    public static GlassSpec Floating(double tint = 0.62, double radius = 20) => new()
    {
        Tint = tint,
        Frost = 1,
        Refraction = 0.03,
        Sheen = 0.50,
        Rim = 1.0,
        Shadow = 0.16,
        Gradient = 0.6,
        Radius = radius
    };

    /// <summary>跟元素自己的圆角走的浮层（对话框这类由 Border 决定圆角的地方用这个）。</summary>
    public static GlassSpec Overlay(double tint = 0.70) => Floating(tint) with { Radius = 0 };

    /// <summary>
    /// 页内的独立玻璃卡片（设置页左栏那种）：真的磨砂一块，但比浮层薄一档 ——
    /// 它是"平放在纸上的一块料"，不是弹出来的对话框，投影要轻，投影重了就成了悬浮窗。
    /// </summary>
    public static GlassSpec Card(double tint = 0.55, double radius = 20) => new()
    {
        Tint = tint,
        Frost = 1,
        Refraction = 0.015,
        Sheen = 0.40,
        Rim = 0.85,
        Shadow = 0.10,
        Gradient = 0.9,
        Radius = radius
    };

    /// <summary>控件：按钮、输入框、开关。只做玻璃感，不读背后像素。</summary>
    public static GlassSpec Control(double tint = 0.52, double radius = 0) => new()
    {
        Tint = tint,
        Sheen = 0.26,
        Rim = 0.55,
        Gradient = 0.45,
        Radius = radius
    };
}

/// <summary>
/// 液态玻璃的绘制。
///
/// <para>
/// 磨砂的做法是<b>回读自己这块背后的像素</b>（<see cref="RenderContext.CaptureBackdrop"/>），
/// 压到 1/4 再放大画回来 —— 一比十六的采样量，比在整幅分辨率上做高斯模糊便宜两个数量级，
/// 而且"糊"得刚好是磨砂该有的样子。
/// </para>
///
/// <para>
/// 关掉：环境变量 <c>VBL_GLASS=0</c>（老机器 / 排查掉帧时用），界面会退回纯色面板。
/// </para>
/// </summary>
public static class Glass
{
    /// <summary>总开关。关掉后所有 <see cref="Paint"/> 直接返回，元素自己的纯色底照旧。</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>背后的像素压到几分之一。4 已经足够糊，再大就成马赛克了。</summary>
    private const int Downscale = 4;

    // 同样不能用 MipmapMode.Linear：每次给整块背景现建 mipmap 比磨砂本身还贵。
    private static readonly SKSamplingOptions Smooth = new(SKFilterMode.Linear);

    /// <summary>缩小用的临时表面。尺寸就那几种，不缓存的话每帧都在分配 20 多个 surface。</summary>
    private static readonly Dictionary<(int W, int H), SKSurface> Pool = new();

    /// <summary>背后像素的提鲜滤镜（饱和度 1.7）。建一次就够，别每帧 CreateColorMatrix。</summary>
    private static SKColorFilter? _vibrance;

    private static SKColorFilter Vibrance => _vibrance ??= BuildVibrance(1.7f);

    private static SKColorFilter BuildVibrance(float s)
    {
        const float lr = 0.2126f, lg = 0.7152f, lb = 0.0722f;
        var inv = 1 - s;

        return SKColorFilter.CreateColorMatrix(new[]
        {
            s + inv * lr, inv * lg, inv * lb, 0, 0,
            inv * lr, s + inv * lg, inv * lb, 0, 0,
            inv * lr, inv * lg, s + inv * lb, 0, 0,
            0, 0, 0, 1, 0
        });
    }

    /// <summary>
    /// 画一块玻璃。<paramref name="fill"/> 给了就用它当染色层（保持控件原来的配色），
    /// 否则用主题色 + <see cref="GlassSpec.Tint"/>。顺序固定：投影 → 磨砂 → 染色 → 高光 → 亮线，
    /// 染色压在高光下面，高光才不会把文字底下的底色盖掉。
    /// </summary>
    public static void Paint(RenderContext ctx, Rect rect, double radius, GlassSpec spec, Color? fill = null)
    {
        if (spec.IsEmpty || rect.Width < 4 || rect.Height < 4)
            return;

        var theme = Theme.Current;
        var r = Math.Clamp(spec.Radius > 0 ? spec.Radius : radius, 0, Math.Min(rect.Width, rect.Height) / 2);

        // 关掉玻璃时不能"什么都不画"：元素原本的底色是挂在材质上的，
        // 直接返回就变成一块透明区域（侧栏会整个消失）。退回纯色面板。
        if (!Enabled)
        {
            if (fill is { A: > 0 } solid)
                ctx.FillRoundRect(rect, r, solid);
            else if (spec.Tint > 0)
                ctx.FillRoundRect(rect, r, (theme.IsDark ? theme.SurfaceAlt : Colors.White).WithAlpha(Alpha(spec.Tint)));

            return;
        }

        if (spec.Shadow > 0)
            ctx.DrawSoftShadow(rect, r, 16, theme.Shadow.WithAlpha(Alpha(spec.Shadow)));

        if (spec.Frost > 0)
            Frost(ctx, rect, r, spec);

        if (fill is { A: > 0 } custom)
            Tint(ctx, rect, r, custom, spec.Gradient);
        else if (spec.Tint > 0)
            Tint(ctx, rect, r, (theme.IsDark ? theme.SurfaceAlt : Colors.White).WithAlpha(Alpha(spec.Tint)), spec.Gradient);

        Sheen(ctx, rect, r, spec);
        Rim(ctx, rect, r, spec);
    }

    /// <summary>染色层。给了渐变就上浅下深，不给就是一块平色。</summary>
    private static void Tint(RenderContext ctx, Rect rect, double r, Color color, double gradient)
    {
        if (gradient <= 0.001)
        {
            ctx.FillRoundRect(rect, r, color);
            return;
        }

        var top = color.WithAlpha((byte)Math.Clamp(color.A * (1 - 0.32 * gradient), 0, 255));
        var bottom = color.WithAlpha((byte)Math.Clamp(color.A * (1 + 0.22 * gradient), 0, 255));

        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(0, (float)rect.Y),
            new SKPoint(0, (float)rect.Bottom),
            new[] { RenderContext.ToSk(top), RenderContext.ToSk(bottom) },
            new[] { 0f, 1f },
            SKShaderTileMode.Clamp);

        using var paint = new SKPaint { IsAntialias = true, Shader = shader };
        var rr = (float)Math.Min(r, Math.Min(rect.Width, rect.Height) / 2);
        if (rr <= 0.01f)
            ctx.Canvas.DrawRect(RenderContext.ToSk(rect), paint);
        else
            ctx.Canvas.DrawRoundRect(RenderContext.ToSk(rect), rr, rr, paint);
    }

    private static void Frost(RenderContext ctx, Rect rect, double r, in GlassSpec spec)
    {
        using var shot = ctx.CaptureBackdrop(rect);
        if (shot is null)
            return;

        var w = Math.Max(1, shot.Width / Downscale);
        var h = Math.Max(1, shot.Height / Downscale);

        var surface = Rent(w, h);
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        canvas.DrawImage(shot, new SKRect(0, 0, w, h), Smooth, null);

        using var image = surface.Snapshot();
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(255, 255, 255, Alpha(spec.Frost)),

            // 玻璃会把背后的颜色"提亮提鲜"（vibrancy）：
            // 只是糊一层灰白的话，一整块面板会显得脏，加饱和度才像彩色玻璃。
            ColorFilter = Vibrance
        };

        // 透镜：把背景以自身中心放大一点点，边缘就会出现"透过厚玻璃看"的位移
        var grow = Math.Clamp(spec.Refraction, 0, 0.2);
        var dest = new Rect(
            rect.X - rect.Width * grow / 2,
            rect.Y - rect.Height * grow / 2,
            rect.Width * (1 + grow),
            rect.Height * (1 + grow));

        ctx.PushClipRound(rect, r);
        ctx.Canvas.DrawImage(image, RenderContext.ToSk(dest), Smooth, paint);
        ctx.Pop();
    }

    private static void Sheen(RenderContext ctx, Rect rect, double r, in GlassSpec spec)
    {
        if (spec.Sheen <= 0)
            return;

        // 高光只铺上沿，而且是**条状**而不是按比例：侧栏有 700 高，
        // 按 45% 铺就是半块白色渐变幕布（深色主题下整条侧栏会变成亮灰）。
        var h = Math.Clamp(rect.Height * 0.45, 4, 64);

        // 深色底的反射光要弱一档，否则就是"顶上一片雾"
        var strength = spec.Sheen * (Theme.Current.IsDark ? 0.45 : 1.0);

        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(0, (float)rect.Y),
            new SKPoint(0, (float)(rect.Y + h)),
            new[] { new SKColor(255, 255, 255, Alpha(strength)), new SKColor(255, 255, 255, 0) },
            new[] { 0f, 1f },
            SKShaderTileMode.Clamp);

        using var paint = new SKPaint { IsAntialias = true, Shader = shader };

        ctx.PushClipRound(rect, r);
        ctx.Canvas.DrawRect(
            SKRect.Create((float)rect.X, (float)rect.Y, (float)rect.Width, (float)h + 1),
            paint);
        ctx.Pop();
    }

    private static void Rim(RenderContext ctx, Rect rect, double r, in GlassSpec spec)
    {
        if (spec.Rim <= 0)
            return;

        var theme = Theme.Current;
        var scale = theme.IsDark ? 0.55 : 1.0;

        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(0, (float)rect.Y),
            new SKPoint(0, (float)rect.Bottom),
            new[]
            {
                new SKColor(255, 255, 255, Alpha(spec.Rim * scale)),
                new SKColor(255, 255, 255, Alpha(spec.Rim * 0.18)),
                new SKColor(255, 255, 255, Alpha(spec.Rim * 0.42 * scale))
            },
            new[] { 0f, 0.55f, 1f },
            SKShaderTileMode.Clamp);

        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1,
            Shader = shader
        };

        // 内缩半个像素：1px 描边压在边界上会糊成两像素灰边
        var inset = new Rect(rect.X + 0.5, rect.Y + 0.5, rect.Width - 1, rect.Height - 1);
        var rr = (float)Math.Max(0, r - 0.5);
        ctx.Canvas.DrawRoundRect(RenderContext.ToSk(inset), rr, rr, paint);
    }

    private static SKSurface Rent(int w, int h)
    {
        if (Pool.TryGetValue((w, h), out var surface) && surface is not null)
            return surface;

        // 尺寸种类不多，但不能无限长：超过就整池清掉（只在改窗口尺寸时才会触发）
        if (Pool.Count > 24)
        {
            foreach (var value in Pool.Values)
                value.Dispose();

            Pool.Clear();
        }

        surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        Pool[(w, h)] = surface;
        return surface;
    }

    private static byte Alpha(double value) => (byte)Math.Clamp(Math.Round(value * 255), 0, 255);
}
