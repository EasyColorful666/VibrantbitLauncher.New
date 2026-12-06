namespace Vibrant.UI.Fluent;

/// <summary>常用图标的 path（24×24 视框，线稿风格，描边绘制）。</summary>
public static class Glyphs
{
    public const string Minimize = "M4 12 H20";
    public const string Maximize = "M5 5 H19 V19 H5 Z";
    public const string Restore = "M5 9 H15 V19 H5 Z M9 9 V5 H19 V15 H15";
    public const string Close = "M5 5 L19 19 M19 5 L5 19";
    public const string Check = "M4.5 9.2 L7.6 12.3 L13.5 6.4";
    public const string ChevronDown = "M6 9 L10 13 L14 9";
    public const string ChevronRight = "M9 6 L13 10 L9 14";
    public const string Info = "M12 3 A9 9 0 1 1 11.99 3 M12 11 V16 M12 7.6 V8";
    public const string Warning = "M12 4 L21 19 H3 Z M12 10 V14 M12 16.4 V17";
    public const string Success = "M12 3 A9 9 0 1 1 11.99 3 M8 12.2 L11 15.2 L16 9.6";
    public const string Error = "M12 3 A9 9 0 1 1 11.99 3 M9 9 L15 15 M15 9 L9 15";
    public const string Play = "M8 5 L19 12 L8 19 Z";
    public const string Folder = "M3 7 H10 L12 9 H21 V18 H3 Z";
    public const string Gear = "M12 8.4 A3.6 3.6 0 1 1 11.99 8.4 M12 3 V5 M12 19 V21 M3 12 H5 M19 12 H21 M5.6 5.6 L7 7 M17 17 L18.4 18.4 M18.4 5.6 L17 7 M7 17 L5.6 18.4";
    public const string User = "M12 4 A4 4 0 1 1 11.99 4 M4 20 C4 16.4 7.6 14 12 14 S20 16.4 20 20";
    public const string Download = "M12 4 V15 M7.5 10.5 L12 15 L16.5 10.5 M4 19 H20";
    public const string Plus = "M12 5 V19 M5 12 H19";
    public const string Box = "M4 8 L12 4 L20 8 V16 L12 20 L4 16 Z M4 8 L12 12 L20 8 M12 12 V20";
    public const string Clock = "M12 3 A9 9 0 1 1 11.99 3 M12 7.5 V12 L15.5 14";
    public const string Cloud = "M6.5 18 H17 A3.5 3.5 0 0 0 17.4 11 A5.5 5.5 0 0 0 6.9 9.3 A3.8 3.8 0 0 0 6.5 18";
    public const string Globe = "M12 3 A9 9 0 1 1 11.99 3 M3.5 12 H20.5 M12 3 C8 7 8 17 12 21 C16 17 16 7 12 3";
    public const string Trash = "M5 7 H19 M9 7 V4.5 H15 V7 M7.5 7 L8.5 20 H15.5 L16.5 7 M10.5 10.5 V16.5 M13.5 10.5 V16.5";
    public const string Users = "M9 11.5 A3.5 3.5 0 1 1 8.99 11.5 M3 20 C3 17 5.5 15 9 15 C12.5 15 15 17 15 20 M15.5 5 A3.2 3.2 0 0 1 15.5 11 M17.5 15.2 C19.6 15.9 21 17.5 21 20";
    public const string Home = "M4 11 L12 4 L20 11 M6.5 9.5 V19 H17.5 V9.5 M10 19 V13.5 H14 V19";
    public const string Edit = "M4 20 H8 L19.5 8.5 L15.5 4.5 L4 16 Z M14 6 L18 10";
    public const string Code = "M8.5 4 C6.5 4 6.5 6 6.5 7.5 C6.5 9.5 5.5 10.5 4 12 C5.5 13.5 6.5 14.5 6.5 16.5 C6.5 18 6.5 20 8.5 20 M15.5 4 C17.5 4 17.5 6 17.5 7.5 C17.5 9.5 18.5 10.5 20 12 C18.5 13.5 17.5 14.5 17.5 16.5 C17.5 18 17.5 20 15.5 20";
    public const string Help = "M12 3 A9 9 0 1 1 11.99 3 M12 16.8 V17.2 M9.3 9.3 A2.7 2.7 0 1 1 12 12 L12 14.2";
}

/// <summary>
/// 自绘标题栏。无边框窗口的拖动区 + 最小化 / 最大化 / 关闭。
/// macOS 上保留系统红绿灯（<see cref="Platform.WindowBackend.HasNativeCaptionButtons"/>），
/// 左侧自动让出 78px。
/// </summary>
/// <summary>
/// 标题栏上的最小化 / 最大化 / 关闭按钮。
/// 必须是真正的元素（而不是在标题栏里画三个方块）：Win32 的 WM_NCHITTEST 只看元素命中结果，
/// 画出来但不在元素树里的按钮会整块落进 HTCAPTION —— 系统把点击当成拖动，
/// 按钮永远收不到 WM_LBUTTONDOWN，表现就是"点不动"。
/// </summary>
public class CaptionButton : Button
{
    public CaptionButton(string glyph, bool danger)
    {
        Glyph = glyph;
        Danger = danger;
        Kind = ButtonKind.Subtle;
        Text = string.Empty;
        Padding = new Thickness(0);
        CornerRadius = 6;
        Width = 46;
        Height = 32;
        IconSize = 12;
    }

    public string Glyph { get; set; }

    /// <summary>关闭按钮：悬停时整块变红、图标转白。</summary>
    public bool Danger { get; }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var hover = Hover * (1 - Press * 0.15);

        if (hover > 0.01)
            ctx.FillRoundRect(rect, CornerRadius, (Danger ? theme.Danger : theme.SubtleHover).Fade(hover));

        var color = Danger && Hover > 0.5 ? Colors.White : theme.TextSecondary;
        var box = IconSize;

        // 放在半像素上、用 1px 描边：细线图标（最小化）才会是一条实色线，而不是两行半透明灰
        Icon.DrawStatic(
            ctx,
            Glyph,
            new Rect(Math.Round((Bounds.Width - box) / 2) + 0.5, Math.Round((Bounds.Height - box) / 2) + 0.5, box, box),
            color,
            1);
    }
}

public class TitleBar : Element
{
    private readonly CaptionButton _minButton;
    private readonly CaptionButton _maxButton;
    private readonly CaptionButton _closeButton;
    private bool _maxStateKnown;
    private bool _maxState;

    public TitleBar()
    {
        // 与 Avalonia 版同高：44 是标题栏带上 16px 图标后的舒适高度
        Height = 44;
        IsWindowDragHandle = true;

        _minButton = new CaptionButton(Glyphs.Minimize, false) { ToolTip = "最小化" };
        _maxButton = new CaptionButton(Glyphs.Maximize, false) { ToolTip = "最大化" };
        _closeButton = new CaptionButton(Glyphs.Close, true) { ToolTip = "关闭" };

        // 父链必须接上：命中测试靠树遍历能找到按钮，但"抬起点在不在按钮里"要把根坐标
        // 沿 Parent 链换算成按钮局部坐标。链一断就少减了标题栏自己的偏移，算出来的点落在
        // 按钮外面 —— 三个窗口按钮点了没有任何反应。悬停高亮、滚轮冒泡、布局向上失效都走这条链。
        foreach (var button in new Element[] { _minButton, _maxButton, _closeButton })
            button.Parent = this;

        _minButton.Click += () => Application.Current?.Minimize();
        _maxButton.Click += () => Application.Current?.ToggleMaximize();
        _closeButton.Click += () => Application.Current?.Exit();
    }

    public string Title { get; set; } = string.Empty;

    /// <summary>标题左边的品牌块 / 图标。</summary>
    public Element? Leading
    {
        get => _leading;
        set
        {
            if (ReferenceEquals(_leading, value))
                return;

            if (_leading is not null)
                _leading.Parent = null;

            _leading = value;

            if (_leading is not null)
                _leading.Parent = this;

            InvalidateMeasure();
        }
    }

    private Element? _leading;

    public bool ShowCaptionButtons { get; set; } = true;

    private const double ButtonWidth = 40;
    private const double ButtonHeight = 32;
    private const double ButtonGap = 2;
    private const double ButtonInsetRight = 8;

    private Application? App => Application.Current;

    private double InsetLeft => App?.CaptionInsetLeft ?? 0;

    private bool CaptionsVisible => ShowCaptionButtons && App?.Window.HasNativeCaptionButtons != true;

    protected override IEnumerable<Element> VisualChildren
    {
        get
        {
            if (_leading is not null)
                yield return _leading;

            if (!CaptionsVisible)
                yield break;

            yield return _minButton;
            yield return _maxButton;
            yield return _closeButton;
        }
    }

    protected override Size MeasureCore(Size available)
    {
        _leading?.Measure(new Size(200, 40));

        if (CaptionsVisible)
        {
            _minButton.Measure(new Size(ButtonWidth, ButtonHeight));
            _maxButton.Measure(new Size(ButtonWidth, ButtonHeight));
            _closeButton.Measure(new Size(ButtonWidth, ButtonHeight));
        }

        return new Size(
            double.IsInfinity(available.Width) ? 400 : available.Width,
            44);
    }

    protected override void ArrangeCore(Rect content)
    {
        if (_leading is not null)
        {
            var width = Math.Min(_leading.DesiredSize.Width, 240);
            var height = Math.Max(16, _leading.DesiredSize.Height);
            _leading.Arrange(new Rect(InsetLeft + 8, Math.Round((content.Height - height) / 2), width, height));
        }

        if (!CaptionsVisible)
            return;

        // 三个系统按钮靠右排，间距 2，最右留 8（Avalonia 版的最终值）
        var y = Math.Round((content.Height - ButtonHeight) / 2);
        var right = content.Width - ButtonInsetRight;

        _closeButton.Arrange(new Rect(right - ButtonWidth, y, ButtonWidth, ButtonHeight));
        _maxButton.Arrange(new Rect(right - ButtonWidth * 2 - ButtonGap, y, ButtonWidth, ButtonHeight));
        _minButton.Arrange(new Rect(right - ButtonWidth * 3 - ButtonGap * 2, y, ButtonWidth, ButtonHeight));
    }

    public override bool Tick(double dt)
    {
        // 最大化状态可能被系统改（Aero Snap、双击标题栏），图标要跟着换
        var maximized = App?.IsMaximized ?? false;
        if (maximized != _maxState || !_maxStateKnown)
        {
            _maxState = maximized;
            _maxStateKnown = true;
            _maxButton.Glyph = maximized ? Glyphs.Restore : Glyphs.Maximize;
            _maxButton.ToolTip = maximized ? "还原" : "最大化";
            _maxButton.InvalidateRender();
        }

        return base.Tick(dt);
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var inset = InsetLeft;

        _leading?.Render(ctx);

        if (CaptionsVisible)
        {
            _minButton.Render(ctx);
            _maxButton.Render(ctx);
            _closeButton.Render(ctx);
        }

        if (string.IsNullOrEmpty(Title))
            return;

        // 窗口标题是"身份标识"，不是页面标题：12px、次级灰，不跟页头抢注意力
        var layout = TextLayout.Build(Title, 12, false, 0, TextWrap.NoWrap);
        var x = inset + 8 + (_leading is null ? 0 : _leading.Bounds.Width + 10);
        layout.Draw(ctx, Math.Round(x), Math.Round((Bounds.Height - layout.Height) / 2), theme.TextSecondary);
    }
}

/// <summary>页头：大标题 + 说明 + 右侧操作区。</summary>
public class PageHeader : Element
{
    private Element? _actions;

    public PageHeader(string title, string? subtitle = null)
    {
        Title = title;
        Subtitle = subtitle;
    }

    public string Title { get; set; }

    public string? Subtitle { get; set; }

    public Element? Actions
    {
        get => _actions;
        set
        {
            _actions = value;
            if (value is not null)
                value.Parent = this;

            InvalidateMeasure();
        }
    }

    protected override IEnumerable<Element> VisualChildren
        => _actions is null ? Array.Empty<Element>() : new[] { _actions };

    private TextLayout? _titleLayout;
    private TextLayout? _subtitleLayout;

    protected override Size MeasureCore(Size available)
    {
        _titleLayout = TextLayout.Build(TextTranslate.Apply(Title), 30, true, 0, TextWrap.NoWrap);
        _subtitleLayout = string.IsNullOrEmpty(Subtitle)
            ? null
            : TextLayout.Build(TextTranslate.Apply(Subtitle), 12, false, Math.Max(0, available.Width - 40), TextWrap.Wrap);

        _actions?.Measure(new Size(available.Width, 40));

        var subtitleHeight = _subtitleLayout?.Height ?? 0;
        var height = _titleLayout.Height + (subtitleHeight > 0 ? 4 + subtitleHeight : 0);
        var actionHeight = _actions?.DesiredSize.Height ?? 0;

        return new Size(
            double.IsInfinity(available.Width) ? 480 : available.Width,
            Math.Max(height, actionHeight));
    }

    protected override void ArrangeCore(Rect content)
    {
        if (_actions is null)
            return;

        var width = _actions.DesiredSize.Width;
        var height = _actions.DesiredSize.Height;
        _actions.Arrange(new Rect(content.Width - width, (content.Height - height) / 2, width, height));
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;

        _titleLayout?.Draw(ctx, 0, 0, theme.TextPrimary);
        _subtitleLayout?.Draw(ctx, 0, (_titleLayout?.Height ?? 0) + 4, theme.TextSecondary);

        _actions?.Render(ctx);
    }
}

/// <summary>
/// 设置行：左边标题 + 说明，右边控件。整行可点，hover 时浮出浅底。
/// 卡片里多行堆叠时，行与行之间用 <see cref="Divider"/> 分隔。
/// </summary>
public class SettingRow : Element
{
    private Element? _content;
    private bool _hovered;
    private double _hover;

    public SettingRow(string title, string? description = null, Element? content = null)
    {
        Title = title;
        Description = description;
        Content = content;
    }

    public string Title { get; set; }

    public string? Description { get; set; }

    public Element? Content
    {
        get => _content;
        set
        {
            _content = value;
            if (value is not null)
                value.Parent = this;

            InvalidateMeasure();
        }
    }

    public bool IsClickable { get; set; }

    /// <summary>
    /// 控件放到标题下面另起一行，占满整行宽度。
    /// 给「右边放不下」的宽控件用：色板、多行输入、一段统计结果。
    /// 默认 false = 控件右对齐，与标题同一行。
    /// </summary>
    public bool Stacked { get; set; }

    public event Action? Click;

    protected override IEnumerable<Element> VisualChildren
        => _content is null ? Array.Empty<Element>() : new[] { _content };

    private TextLayout? _titleLayout;
    private TextLayout? _descriptionLayout;
    private string? _key;

    protected override Size MeasureCore(Size available)
    {
        // 右侧控件先量：文字能用的宽度要扣掉它，否则说明文字会钻到控件底下去
        //（340 宽的输入框 + 两个按钮，左边只剩一百来像素，两行说明会横着穿到框里）。
        var contentWidth = 0.0;
        var contentHeight = 0.0;

        if (_content is not null)
        {
            _content.Measure(Stacked
                ? new Size(available.Width, double.PositiveInfinity)
                : new Size(available.Width, 80));

            contentWidth = _content.DesiredSize.Width;
            contentHeight = _content.DesiredSize.Height;
        }

        var textWidth = double.IsInfinity(available.Width) ? 360
            : Stacked ? available.Width
            : Math.Max(96, available.Width - contentWidth - 24);

        var key = $"{Title}\u0001{Description}\u0001{textWidth:0.##}";
        if (_key != key)
        {
            _titleLayout = TextLayout.Build(TextTranslate.Apply(Title), 14, false, textWidth, TextWrap.Wrap);
            _descriptionLayout = string.IsNullOrEmpty(Description)
                ? null
                : TextLayout.Build(TextTranslate.Apply(Description), 12, false, textWidth, TextWrap.Wrap);
            _key = key;
        }

        var textHeight = (_titleLayout?.Height ?? 0) + (_descriptionLayout is null ? 0 : 2 + _descriptionLayout.Height);
        var width = double.IsInfinity(available.Width) ? 360 : available.Width;

        var height = Stacked
            ? textHeight + (contentHeight > 0 ? 10 + contentHeight : 0)
            : Math.Max(textHeight, contentHeight);

        return new Size(width, height + 12);
    }

    protected override void ArrangeCore(Rect content)
    {
        if (_content is null)
            return;

        if (Stacked)
        {
            var textHeight = (_titleLayout?.Height ?? 0) + (_descriptionLayout is null ? 0 : 2 + _descriptionLayout.Height);
            _content.Arrange(new Rect(0, Math.Round(textHeight + 10), content.Width, Math.Min(_content.DesiredSize.Height, content.Height)));
            return;
        }

        var width = Math.Min(_content.DesiredSize.Width, content.Width);
        var height = Math.Min(_content.DesiredSize.Height, content.Height);
        var x = content.Width - width;

        var y = _content.VerticalAlignment switch
        {
            VAlign.Top => 6.0,
            VAlign.Bottom => content.Height - height - 6,
            _ => (content.Height - height) / 2
        };

        _content.Arrange(new Rect(x, Math.Round(y), width, height));
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        _hovered = true;
        RequestFrame();
        if (IsClickable)
            Cursor = CursorKind.Hand;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _hovered = false;
        RequestFrame();
    }

    protected override void OnPointerReleased(PointerEventArgs e)
    {
        if (e.IsLeftButton && IsClickable)
            Click?.Invoke();
    }

    public override bool Tick(double dt)
    {
        var alive = Anim.Approach(ref _hover, _hovered && IsClickable ? 1 : 0, dt, 14);
        if (alive)
            InvalidateRender();

        return (_content?.Tick(dt) ?? false) || alive;
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;

        if (_hover > 0.01)
            ctx.FillRoundRect(new Rect(-8, 0, Bounds.Width + 16, Bounds.Height), 6, theme.SubtleHover.Fade(_hover));

        _titleLayout?.Draw(ctx, 0, 6, theme.TextPrimary);

        if (_descriptionLayout is not null)
            _descriptionLayout.Draw(ctx, 0, 6 + (_titleLayout?.Height ?? 0) + 2, theme.TextTertiary);

        _content?.Render(ctx);
    }
}

public enum InfoBarSeverity
{
    Info,
    Success,
    Warning,
    Error
}

/// <summary>
/// 信息条：图标 + 标题 + 说明 + 可选进度 + 右侧操作。
/// 「Java 正在自动安装」那条通知就是它（进度可见，失败后切成 Error 并给出重试）。
/// </summary>
public class InfoBar : Element
{
    private Element? _action;
    private bool _closable = true;
    private double _hoverClose;
    private bool _closeHovered;
    private double _appear;
    private bool _visible = true;

    public InfoBar(string title, string? message = null, InfoBarSeverity severity = InfoBarSeverity.Info)
    {
        Title = title;
        Message = message;
        Severity = severity;
    }

    public string Title { get; set; }

    public string? Message { get; set; }

    public InfoBarSeverity Severity { get; set; }

    /// <summary>0~1；负数表示不显示进度条，<see cref="IsIndeterminate"/> 为 true 时显示循环条。</summary>
    public double Progress { get; set; } = -1;

    public bool IsIndeterminate { get; set; }

    public Element? Action
    {
        get => _action;
        set
        {
            _action = value;
            if (value is not null)
                value.Parent = this;
            InvalidateMeasure();
        }
    }

    public bool IsClosable
    {
        get => _closable;
        set
        {
            _closable = value;
            InvalidateMeasure();
        }
    }

    public event Action? Closed;

    protected override IEnumerable<Element> VisualChildren
    {
        get
        {
            if (_action is not null)
                yield return _action;
        }
    }

    // 进度条作为内部元素，单独绘制（不需要参与命中）
    private readonly ProgressBar _bar = new();

    private TextLayout? _titleLayout;
    private TextLayout? _messageLayout;
    private string? _key;

    private Color AccentColor => Severity switch
    {
        InfoBarSeverity.Success => Theme.Current.Success,
        InfoBarSeverity.Warning => Theme.Current.Warning,
        InfoBarSeverity.Error => Theme.Current.Danger,
        _ => Theme.Current.Accent
    };

    private string Glyph => Severity switch
    {
        InfoBarSeverity.Success => Glyphs.Success,
        InfoBarSeverity.Warning => Glyphs.Warning,
        InfoBarSeverity.Error => Glyphs.Error,
        _ => Glyphs.Info
    };

    private double CloseWidth => _closable ? 28 : 0;

    protected override Size MeasureCore(Size available)
    {
        var actionWidth = 0.0;
        if (_action is not null)
        {
            _action.Measure(new Size(available.Width, 40));
            actionWidth = _action.DesiredSize.Width + 12;
        }

        var textWidth = Math.Max(0, available.Width - 40 - actionWidth - CloseWidth);
        var key = $"{Title}\u0001{Message}\u0001{textWidth:0.##}";

        if (_key != key)
        {
            _titleLayout = TextLayout.Build(TextTranslate.Apply(Title), 14, true, textWidth, TextWrap.Wrap);
            _messageLayout = string.IsNullOrEmpty(Message)
                ? null
                : TextLayout.Build(TextTranslate.Apply(Message), 13, false, textWidth, TextWrap.Wrap);
            _key = key;
        }

        _bar.Measure(new Size(textWidth, 4));

        var height = Math.Max(40, (_titleLayout?.Height ?? 0) + (_messageLayout is null ? 0 : 2 + _messageLayout.Height));
        if (Progress >= 0 || IsIndeterminate)
            height += 12;

        return new Size(double.IsInfinity(available.Width) ? 420 : available.Width, height + 20);
    }

    protected override void ArrangeCore(Rect content)
    {
        var actionWidth = _action?.DesiredSize.Width ?? 0;
        if (_action is not null)
        {
            _action.Arrange(new Rect(
                content.Width - CloseWidth - actionWidth,
                Math.Round((content.Height - _action.DesiredSize.Height) / 2),
                actionWidth,
                _action.DesiredSize.Height));
        }

        if (Progress >= 0 || IsIndeterminate)
        {
            var width = Math.Max(0, content.Width - 40 - actionWidth - CloseWidth);
            _bar.Arrange(new Rect(38, content.Height - 16, width, 4));
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var close = _closable && e.Position.X >= Bounds.Width - 28 && e.Position.Y < Bounds.Height;
        if (close == _closeHovered)
            return;

        _closeHovered = close;
        RequestFrame();
        InvalidateRender();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _closeHovered = false;
        InvalidateRender();
    }

    protected override void OnPointerReleased(PointerEventArgs e)
    {
        if (e.IsLeftButton && _closable && e.Position.X >= Bounds.Width - 28)
        {
            IsVisible = false;
            Closed?.Invoke();
        }
    }

    public override bool Tick(double dt)
    {
        var alive = false;

        if (IsVisible && _appear < 1)
        {
            if (Anim.Approach(ref _appear, 1, dt, 12))
            {
                InvalidateRender();
                alive = true;
            }
        }

        if (Anim.Approach(ref _hoverClose, _closeHovered ? 1 : 0, dt, 16))
        {
            InvalidateRender();
            alive = true;
        }

        if (_bar.IsVisible)
        {
            _bar.IsIndeterminate = IsIndeterminate;
            _bar.Value = Math.Clamp(Progress, 0, 1) * 100;
            alive |= _bar.Tick(dt);
        }

        return alive;
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var color = AccentColor;

        // 轻提示是"浮起来的玻璃条"：背后是页面内容，磨砂才有意义
        Glass.Paint(
            ctx,
            rect,
            10,
            GlassSpec.Floating(0.66, 10) with { Shadow = 0.14 },
            theme.Surface);
        ctx.StrokeRoundRect(rect, 10, color.Fade(0.32), 1);

        // 左侧色条
        ctx.FillRoundRect(new Rect(0, 8, 3, Math.Max(0, Bounds.Height - 16)), 2, color);

        Icon.DrawStatic(ctx, Glyph, new Rect(16, 16, 18, 18), color, 1.4);

        var textX = 38.0;
        var y = 10.0;

        if (_titleLayout is not null)
        {
            _titleLayout.Draw(ctx, textX, y, theme.TextPrimary);
            y += _titleLayout.Height + 2;
        }

        if (_messageLayout is not null)
            _messageLayout.Draw(ctx, textX, y, theme.TextSecondary);

        if (Progress >= 0 || IsIndeterminate)
        {
            _bar.IsVisible = true;
            _bar.IsIndeterminate = IsIndeterminate;
            _bar.Value = Math.Clamp(Progress, 0, 1) * 100;
            _bar.Render(ctx);
        }

        if (_closable)
        {
            var closeRect = new Rect(Bounds.Width - 28, 10, 18, 18);
            if (_hoverClose > 0.01)
                ctx.FillRoundRect(closeRect.Inflate(4), 5, theme.SubtleHover.Fade(_hoverClose));

            Icon.DrawStatic(ctx, Glyphs.Close, closeRect, theme.TextSecondary.Fade(0.6 + _hoverClose * 0.4), 1.2);
        }

        _action?.Render(ctx);
    }
}

/// <summary>只有一个图标的正方形按钮（标题栏、工具条用）。</summary>
public class IconButton : Button
{
    public IconButton(string iconData, Action? onClick = null, double size = 32)
    {
        IconData = iconData;
        Text = string.Empty;
        Kind = ButtonKind.Subtle;
        Padding = new Thickness(0);
        CornerRadius = 6;
        Width = size;
        Height = size;
        IconSize = size * 0.5;

        if (onClick is not null)
            Click += onClick;
    }
}
