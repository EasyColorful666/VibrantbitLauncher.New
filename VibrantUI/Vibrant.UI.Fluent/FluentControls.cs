namespace Vibrant.UI.Fluent;

/// <summary>
/// 卡片：白底、12 圆角、1px 描边、20 内边距。
/// 这是启动器里出现次数最多的容器 —— 列表、信息面板、运行环境都建在它上面。
/// </summary>
public class Card : Border
{
    public Card(Element? child = null, double padding = 20) : base(child, padding, 12)
    {
        var theme = Theme.Current;
        Background = theme.Surface;
        BorderBrush = theme.Hairline;
        BorderThickness = new Thickness(1);
    }
}

/// <summary>小标签（版本号、类型这类短文本）。</summary>
public class Chip : Border
{
    public Chip(string text, double fontSize = 12) : base(
        new TextBlock(text, fontSize) { Foreground = Theme.Current.TextSecondary },
        0,
        999)
    {
        var theme = Theme.Current;
        Padding = new Thickness(9, 4, 9, 4);
        Background = theme.SurfaceAlt;
        BorderBrush = theme.Hairline;
        BorderThickness = new Thickness(1);
        Text = text;
    }

    private string _text = string.Empty;

    /// <summary>标签文字。改它会直接改里面那个 TextBlock，XAML 里可以直接写 Text="Fabric"。</summary>
    public string Text
    {
        get => _text;
        set
        {
            _text = value ?? string.Empty;
            if (Child is TextBlock label)
                label.Text = _text;
        }
    }
}

/// <summary>一条 1 像素分隔线，上下各留 16。</summary>
public class Divider : Border
{
    public Divider(double verticalMargin = 16, double inset = 0) : base(null)
    {
        Height = 1;
        Background = Theme.Current.Hairline;
        Margin = new Thickness(0, verticalMargin, 0, verticalMargin);
        if (inset > 0)
            Margin = new Thickness(inset, verticalMargin, inset, verticalMargin);
    }
}

/// <summary>纯占位。</summary>
public class Spacer : Border
{
    public Spacer(double height) : base(null)
    {
        Height = height;
    }
}

/// <summary>
/// 侧栏导航项，外观照 Avalonia 版 NavigationView 定制过来的那一套：
///
/// <para>
/// 选中 = 比轨道亮一档的白底胶囊 + 1px 细边 + 左侧 2px 强调色指示条 + 深色文字。
/// 不做整块强调色底：侧栏是"位置"，不是"操作"，一块 168×40 的蓝色太抢。
/// 未选中 = 透明底 + 次级灰文字/图标，悬停浮出浅灰。
/// </para>
///
/// <para>紧凑模式（<see cref="Compact"/>）只留 48 宽、图标居中，文字收起。</para>
/// </summary>
public class NavItem : Element
{
    private bool _compact;
    private bool _hovered;
    private bool _pressed;

    // hover / 按下的插值进度：玻璃胶囊淡入淡出，不是硬切。
    // 悬停收敛慢一点（更"顺滑"），按下快一点（反馈要先到）。
    private double _hoverAnim;
    private double _pressAnim;

    public NavItem(string text, bool isActive = false)
    {
        Text = text;
        IsActive = isActive;
        Height = 40;
    }

    public string Text { get; set; }

    /// <summary>左侧图标 path（24×24 坐标系），为空则只显示文字。</summary>
    public string? IconData { get; set; }

    public bool IsActive { get; set; }

    /// <summary>紧凑模式：宽度 48，只画图标。</summary>
    public bool Compact
    {
        get => _compact;
        set
        {
            if (_compact == value)
                return;

            _compact = value;
            InvalidateMeasure();
        }
    }

    /// <summary>紧凑模式下的宽度。</summary>
    public double CompactWidth { get; set; } = 48;

    /// <summary>
    /// 展开 ↔ 紧凑的过渡进度：0 = 展开（图标在左、文字可见），1 = 紧凑（只有居中的图标）。
    ///
    /// <para>
    /// 侧栏宽度是逐帧插值的，文字不能等宽度收窄才"啪"一下消失，否则要么漏出半个字、
    /// 要么图标在最后一帧横跳一次。这里把图标横坐标和文字透明度都按进度插值，
    /// 收放过程中图标是平滑滑到中间的，文字同步淡出。
    /// </para>
    /// </summary>
    public double CompactProgress { get; set; }

    public event Action? Click;

    private TextLayout? _layout;
    private string? _key;

    private TextLayout Layout()
    {
        var text = TextTranslate.Apply(Text);
        var key = $"{text}\u0001{IsActive}";
        if (_layout is not null && _key == key)
            return _layout;

        _layout = TextLayout.Build(text, 14, false, 0, TextWrap.NoWrap);
        _key = key;
        return _layout;
    }

    protected override Size MeasureCore(Size available)
    {
        Layout();
        var width = Compact
            ? Math.Min(CompactWidth, double.IsInfinity(available.Width) ? CompactWidth : available.Width)
            : (double.IsInfinity(available.Width) ? 160 : available.Width);

        // 高 40 是导航项的标准行高；紧凑态做成 40×40 的方形热区
        if (Compact)
            width = Math.Min(width, 40);

        return new Size(width, 40);
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        _hovered = true;
        InvalidateRender();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _hovered = false;
        _pressed = false;
        InvalidateRender();
    }

    protected override void OnPointerPressed(PointerEventArgs e)
    {
        if (e.IsLeftButton)
        {
            _pressed = true;
            InvalidateRender();
        }
    }

    protected override void OnPointerReleased(PointerEventArgs e)
    {
        var wasPressed = _pressed;
        _pressed = false;
        InvalidateRender();

        // 同 Button / CheckBox：判抬起点，不判 hover，否则指针快速移入时第一下点击会丢
        if (wasPressed && IsEnabled && new Rect(0, 0, Bounds.Width, Bounds.Height).Contains(e.Position))
            Click?.Invoke();
    }

    /// <summary>撤销按下态且不触发 Click（拖拽松手走这条路，导航项当把手用时不切页）。</summary>
    public void CancelPress()
    {
        if (!_pressed)
            return;

        _pressed = false;
        InvalidateRender();
    }

    public override bool Tick(double dt)
    {
        var alive = false;

        if (Anim.Approach(ref _hoverAnim, _hovered && !IsActive ? 1 : 0, dt, 16))
            alive = true;

        if (Anim.Approach(ref _pressAnim, _pressed ? 1 : 0, dt, 26))
            alive = true;

        return alive;
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);

        if (IsActive)
        {
            // 选中项是一颗"浮在侧栏玻璃上的玻璃胶囊"：底色半透，上沿高光，
            // 边缘亮线比侧栏本身更实 —— 层次就是这么分出来的，不靠加深底色。
            Glass.Paint(
                ctx,
                rect,
                theme.RadiusS,
                GlassSpec.Control(0.55, theme.RadiusS) with { Sheen = 0.45, Rim = 0.95 },
                theme.Surface.WithAlpha(150));

            if (theme.Hairline.A > 0)
                ctx.StrokeRoundRect(rect, theme.RadiusS, theme.Hairline, 1);

            // 左侧 2px 指示条：18 高，圆角胶囊，贴左边缘居中
            ctx.FillRoundRect(new Rect(0, Math.Round((Bounds.Height - 18) / 2), 2, 18), 1, theme.Accent);
        }

        // 悬停胶囊淡入；按下的胶囊盖在悬停上面（画在后 = 层在上）
        if (_hoverAnim > 0.003)
        {
            Glass.Paint(
                ctx,
                rect,
                theme.RadiusS,
                GlassSpec.Control(0.24, theme.RadiusS) with { Sheen = 0.20, Rim = 0.40 },
                theme.SurfaceHover.Fade(_hoverAnim));
        }

        if (_pressAnim > 0.003)
        {
            Glass.Paint(
                ctx,
                rect,
                theme.RadiusS,
                GlassSpec.Control(0.30, theme.RadiusS),
                theme.SurfacePressed.Fade(_pressAnim));
        }

        // 悬停时文字/图标向主色靠拢一点：非选中项从次级灰"醒"过来，但不跳到纯黑
        var restColor = theme.TextSecondary.Blend(theme.TextPrimary, _hoverAnim * 0.6);
        var iconColor = IsActive ? theme.TextPrimary : restColor;
        var textColor = IsActive ? theme.TextPrimary : restColor;
        var layout = Layout();

        // 收放过渡：0 = 展开，1 = 紧凑。紧凑态是终态，直接取 1。
        var progress = Compact ? 1 : Math.Clamp(CompactProgress, 0, 1);
        var iconX = 12 + ((Bounds.Width - 16) / 2 - 12) * progress;

        if (!string.IsNullOrEmpty(IconData))
        {
            Icon.DrawStatic(
                ctx,
                IconData!,
                new Rect(Math.Round(iconX), Math.Round((Bounds.Height - 16) / 2), 16, 16),
                iconColor,
                1.4);
        }

        if (progress >= 0.999)
            return;

        // 展开态：文字 x=40（Avalonia 版 NavigationViewItem 的 16 + 12 间距）；没图标就贴左边
        var textX = string.IsNullOrEmpty(IconData) ? 12 : 40;
        var textAlpha = (byte)Math.Round(255 * (1 - progress));
        var faded = new Color(textAlpha, textColor.R, textColor.G, textColor.B);
        layout.Draw(ctx, textX, Math.Round((Bounds.Height - layout.Height) / 2), faded);
    }
}
