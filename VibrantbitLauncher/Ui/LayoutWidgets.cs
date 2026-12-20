using VibrantbitLauncher.Services;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 布局模式画布里的一张卡片：静态预览（不跑真实交互），按住可以拖动，
/// 右上角 × 移除。拖完松手把新坐标写回 <see cref="RatioX"/> / <see cref="Y"/> 并更新画布槽位。
/// </summary>
public sealed class LayoutCard : Border
{
    private const string ClosePath = "M6 6 L18 18 M18 6 L6 18";

    private readonly LayoutCanvas _canvas;

    private bool _dragging;
    private double _startPointerX;
    private double _startPointerY;
    private double _startPixelX;
    private double _startPixelY;

    public LayoutCard(HomeCardPreset preset, LayoutCanvas canvas)
    {
        Preset = preset;
        _canvas = canvas;

        var theme = Theme.Current;

        Width = HomeCardLayout.CardWidth;
        Height = HomeCardLayout.CardHeight;
        Padding = new Thickness(16);
        ClipToBounds = true;
        CornerRadius = theme.RadiusM;
        Background = theme.Surface;
        BorderBrush = theme.Hairline;
        BorderThickness = new Thickness(1);
        IsInteractive = true;
        Focusable = false;
        Cursor = CursorKind.Hand;

        var iconBox = new Border(
            new IconView { IconData = preset.Icon, Size = 22, Foreground = theme.TextSecondary },
            0, theme.RadiusS)
        {
            Width = 44,
            Height = 44,
            HorizontalAlignment = HAlign.Left,
            Background = theme.Sunken
        };

        var name = new TextBlock(preset.Name, 15, true) { Foreground = theme.TextPrimary };
        var desc = new TextBlock(preset.Description, 12)
        {
            Wrap = TextWrap.Wrap,
            MaxLines = 2,
            Ellipsis = true,
            Foreground = theme.TextSecondary
        };

        var stack = new StackPanel { Spacing = 8, VerticalAlignment = VAlign.Center };
        stack.Add(iconBox);
        stack.Add(name);
        stack.Add(desc);

        var remove = new Button(string.Empty, ButtonKind.Subtle, () => RemoveRequested?.Invoke(this))
        {
            IconData = ClosePath,
            IconSize = 12,
            Padding = new Thickness(6),
            HorizontalAlignment = HAlign.Right,
            VerticalAlignment = VAlign.Top,
            ToolTip = "移除这张卡片"
        };

        var grid = new Grid();
        grid.Add(stack);
        grid.Add(remove);
        Child = grid;
    }

    public HomeCardPreset Preset { get; }

    public string CardId => Preset.Id;

    /// <summary>横向占比（0..1），与 <see cref="LayoutCanvas"/> 的槽位同一口径。</summary>
    public double RatioX { get; set; }

    /// <summary>纵向像素（0..424）。</summary>
    public double Y { get; set; }

    /// <summary>松手提交新位置后触发。</summary>
    public event Action<LayoutCard>? DragCompleted;

    /// <summary>点了右上角 ×。</summary>
    public event Action<LayoutCard>? RemoveRequested;

    protected override void OnPointerPressed(PointerEventArgs e)
    {
        if (!e.IsLeftButton)
            return;

        _dragging = true;
        _startPointerX = e.Position.X;
        _startPointerY = e.Position.Y;
        _startPixelX = Bounds.X;
        _startPixelY = Bounds.Y;
        _canvas.BringToFront(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (!_dragging)
            return;

        // Bounds 在拖动期间保持不动，指针局部坐标的位移就是真实位移；
        // 视觉跟随走 RenderOffset（只动绘制，不改命中与布局），松手时才提交到画布坐标。
        var dx = e.Position.X - _startPointerX;
        var dy = e.Position.Y - _startPointerY;

        var targetX = Math.Clamp(_startPixelX + dx, 0, _canvas.MaxPixelX);
        var targetY = LayoutCanvas.ClampY(_startPixelY + dy);

        RenderOffset = new Point(Math.Round(targetX - _startPixelX), Math.Round(targetY - _startPixelY));
        InvalidateRender();
    }

    protected override void OnPointerReleased(PointerEventArgs e)
    {
        if (!_dragging)
            return;

        _dragging = false;

        var offset = RenderOffset;
        RenderOffset = new Point(0, 0);

        if (offset.X == 0 && offset.Y == 0)
        {
            InvalidateRender();
            return;
        }

        var finalX = Math.Clamp(_startPixelX + offset.X, 0, _canvas.MaxPixelX);
        var finalY = LayoutCanvas.ClampY(_startPixelY + offset.Y);
        var maxX = _canvas.MaxPixelX;

        RatioX = maxX > 0.5 ? Math.Min(1, finalX / maxX) : 0;
        Y = finalY;

        // 槽位必须一起更新：ArrangeCore 按槽位摆卡片，只改自己的属性会被旧槽位拉回原位
        _canvas.SetSlot(this, RatioX, Y);
        InvalidateRender();
        DragCompleted?.Invoke(this);
    }
}

/// <summary>
/// 布局模式底栏的一颗预设控件：正常时点一下直接放进空位，按住拖进画布；
/// 已经摆进画布后置灰、不再响应（想换位置去画布里拖那张卡）。
/// </summary>
public sealed class PaletteChip : Element
{
    private const double ChipHeight = 36;
    private const double IconSize = 16;
    private const double TextSize = 13;

    private TextLayout? _layout;
    private string? _layoutKey;
    private bool _hovered;
    private bool _pressed;
    private bool _dragging;
    private bool _inLayout;
    private Point _pressAt;

    public PaletteChip(HomeCardPreset preset)
    {
        Preset = preset;
        IsInteractive = true;
        Focusable = false;
        Cursor = CursorKind.Hand;
        Height = ChipHeight;
    }

    public HomeCardPreset Preset { get; }

    public bool InLayout
    {
        get => _inLayout;
        set
        {
            if (_inLayout == value)
                return;

            _inLayout = value;
            Cursor = value ? CursorKind.Arrow : CursorKind.Hand;
            InvalidateRender();
        }
    }

    /// <summary>拖动开始（已越过 4px 阈值），参数是 chip 里的局部坐标。</summary>
    public event Action<PaletteChip, Point>? DragStarted;

    public event Action<PaletteChip, Point>? DragMoved;

    /// <summary>松手：<see cref="Action{T1, T2}"/> 第二个参数是松手时的局部坐标（用来判落在画布内外）。</summary>
    public event Action<PaletteChip, Point>? DragEnded;

    /// <summary>按下后没拖动就松手：当成点击。</summary>
    public event Action<PaletteChip>? Clicked;

    private TextLayout Layout()
    {
        var text = TextTranslate.Apply(Preset.Name);
        var key = $"{text}\u0001{TextSize}";
        if (_layout is not null && _layoutKey == key)
            return _layout;

        _layout = TextLayout.Build(text, TextSize, false, 0, TextWrap.NoWrap);
        _layoutKey = key;
        return _layout;
    }

    protected override Size MeasureCore(Size available)
        => new(12 + IconSize + 8 + Layout().Width + 12, ChipHeight);

    protected override void OnPointerPressed(PointerEventArgs e)
    {
        if (!e.IsLeftButton || InLayout)
            return;

        _pressed = true;
        _dragging = false;
        _pressAt = e.Position;
        InvalidateRender();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (!_pressed || InLayout)
            return;

        if (!_dragging)
        {
            var dx = e.Position.X - _pressAt.X;
            var dy = e.Position.Y - _pressAt.Y;
            if (dx * dx + dy * dy < 16)
                return;

            _dragging = true;
            DragStarted?.Invoke(this, e.Position);
            return;
        }

        DragMoved?.Invoke(this, e.Position);
    }

    protected override void OnPointerReleased(PointerEventArgs e)
    {
        if (!_pressed)
            return;

        _pressed = false;

        if (_dragging)
        {
            _dragging = false;
            DragEnded?.Invoke(this, e.Position);
        }
        else if (!InLayout)
        {
            Clicked?.Invoke(this);
        }

        InvalidateRender();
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
        _dragging = false;
        InvalidateRender();
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);

        var enabled = !InLayout;

        Color background;
        if (!enabled)
            background = theme.Sunken;
        else if (_dragging)
            background = theme.SurfaceHover;
        else if (_hovered)
            background = theme.Sunken;
        else
            background = theme.Surface;

        ctx.FillRoundRect(rect, 10, background);
        ctx.StrokeRoundRect(rect, 10, theme.Hairline, 1);

        var iconColor = enabled ? theme.TextSecondary : theme.TextTertiary;
        Icon.DrawStatic(
            ctx,
            Preset.Icon,
            new Rect(12, Math.Round((Bounds.Height - IconSize) / 2), IconSize, IconSize),
            iconColor,
            0);

        var layout = Layout();
        layout.Draw(
            ctx,
            12 + IconSize + 8,
            Math.Round((Bounds.Height - layout.Height) / 2),
            enabled ? theme.TextPrimary : theme.TextTertiary);
    }
}
