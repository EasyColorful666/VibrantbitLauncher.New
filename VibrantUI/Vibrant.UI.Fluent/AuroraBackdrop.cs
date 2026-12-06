namespace Vibrant.UI.Fluent;

/// <summary>
/// 极淡的环境光背景：几团大范围柔光，给"液态玻璃"提供可以折射的东西。
///
/// <para>
/// 玻璃要能看出是玻璃，背后必须有明暗和颜色 —— 白纸上的磨砂层永远是白的，
/// 看起来就只是"没画完"。所以整窗铺一层几乎看不见的冷暖渐变（最大 10% 不透明度），
/// 侧栏、标题栏这些磨砂面板叠上去之后才有"玻璃下面是光"的感觉。
/// </para>
///
/// <para>
/// 用径向渐变近似而不是真做模糊：三团光斑，一次绘制，不吃帧率。
/// 关闭 <see cref="Glass.Enabled"/> 时整层不画，界面退回纯平底色。
/// </para>
/// </summary>
public class AuroraBackdrop : Element
{
    public AuroraBackdrop()
    {
        // 纯装饰层，不能吃掉任何点击
        HitTestMode = HitTestMode.None;
    }

    /// <summary>光斑的颜色，默认取主题强调色。</summary>
    public Color? Tint { get; set; }

    /// <summary>整体强度系数（0 = 不画）。</summary>
    public double Intensity { get; set; } = 1;

    protected override void RenderCore(RenderContext ctx)
    {
        if (!Glass.Enabled || Intensity <= 0.001)
            return;

        var w = Bounds.Width;
        var h = Bounds.Height;

        if (w < 8 || h < 8)
            return;

        var theme = Theme.Current;
        var tint = Tint ?? theme.Accent;

        // 深色主题要更亮一点才看得见，浅色主题再压一档才不脏
        var scale = (theme.IsDark ? 1.6 : 1.0) * Intensity;

        Glow(ctx, new Point(w * 0.16, h * 0.02), w * 0.62, tint, 0.10 * scale);
        Glow(ctx, new Point(w * 0.94, h * 0.08), w * 0.44, tint, 0.055 * scale);
        Glow(ctx, new Point(w * 0.52, h * 1.06), w * 0.52, tint, 0.045 * scale);
    }

    private void Glow(RenderContext ctx, Point center, double radius, Color color, double alpha)
    {
        if (radius <= 1 || alpha <= 0)
            return;

        var a = (byte)Math.Clamp(Math.Round(alpha * 255), 0, 255);
        if (a == 0)
            return;

        using var shader = SkiaSharp.SKShader.CreateRadialGradient(
            new SkiaSharp.SKPoint((float)center.X, (float)center.Y),
            (float)radius,
            new[]
            {
                new SkiaSharp.SKColor(color.R, color.G, color.B, a),
                new SkiaSharp.SKColor(color.R, color.G, color.B, (byte)(a / 3)),
                new SkiaSharp.SKColor(color.R, color.G, color.B, (byte)0)
            },
            new[] { 0f, 0.55f, 1f },
            SkiaSharp.SKShaderTileMode.Clamp);

        using var paint = new SkiaSharp.SKPaint { IsAntialias = true, Shader = shader };
        ctx.Canvas.DrawRect(
            SkiaSharp.SKRect.Create(0, 0, (float)Bounds.Width, (float)Bounds.Height),
            paint);
    }
}
