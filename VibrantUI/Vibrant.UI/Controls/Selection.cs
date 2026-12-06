using SkiaSharp;

namespace Vibrant.UI;

/// <summary>勾选框。方框 + 勾，标签在右边。</summary>
public class CheckBox : Element
{
    private const double BoxSize = 18;
    private const string CheckPath = "M4.5 9.2 L7.6 12.3 L13.5 6.4";

    private bool _checked;
    private double _progress;
    private double _hover;
    private bool _hovered;
    private bool _pressed;

    public CheckBox()
    {
        Focusable = true;
        IsInteractive = true;
        Cursor = CursorKind.Hand;
    }

    public CheckBox(string text, bool isChecked = false) : this()
    {
        Text = text;
        _checked = isChecked;
        _progress = isChecked ? 1 : 0;
    }

    public string Text { get; set; } = string.Empty;

    public double FontSize { get; set; } = 14;

    /// <summary>
    /// 胶囊筛选模式：整块画成胶囊，选中 = 强调色底 + 白字。
    /// 下载页的「正式版 / 测试版 / 远古版 / 愚人节版」是**可叠加**的筛选条件，
    /// 语义上必须是 CheckBox，外形又要和启动页的分段胶囊同一套语言。
    /// </summary>
    public bool Chip { get; set; }

    /// <summary>胶囊左右内边距（仅 Chip 模式）。</summary>
    public double ChipPadding { get; set; } = 12;

    public bool IsChecked
    {
        get => _checked;
        set
        {
            if (_checked == value)
                return;

            _checked = value;
            RequestFrame();
            InvalidateRender();
            Changed?.Invoke(value);
        }
    }

    public event Action<bool>? Changed;

    private TextLayout? _layout;
    private string? _key;

    private TextLayout Layout()
    {
        var text = TextTranslate.Apply(Text);
        var key = $"{text}\u0001{FontSize}";
        if (_layout is not null && _key == key)
            return _layout;

        _layout = TextLayout.Build(text, FontSize, false, 0, TextWrap.NoWrap);
        _key = key;
        return _layout;
    }

    protected override Size MeasureCore(Size available)
    {
        var text = Layout();

        if (Chip)
        {
            return new Size(
                Math.Min(text.Width + ChipPadding * 2, double.IsInfinity(available.Width) ? double.MaxValue : available.Width),
                30);
        }

        var width = BoxSize + (text.Width > 0 ? 10 + text.Width : 0);
        return new Size(
            Math.Min(width, double.IsInfinity(available.Width) ? width : available.Width),
            Math.Max(BoxSize, text.Height));
    }

    public override bool Tick(double dt)
    {
        var alive = false;
        if (Anim.Approach(ref _progress, _checked ? 1 : 0, dt, 22))
        {
            InvalidateRender();
            alive = true;
        }

        if (Anim.Approach(ref _hover, _hovered ? 1 : 0, dt, 14))
        {
            InvalidateRender();
            alive = true;
        }

        return alive;
    }

    protected internal override void OnPointerEntered(PointerEventArgs e)
    {
        _hovered = true;
        RequestFrame();
    }

    protected internal override void OnPointerExited(PointerEventArgs e)
    {
        _hovered = false;
        _pressed = false;
        RequestFrame();
    }

    protected internal override void OnPointerPressed(PointerEventArgs e)
    {
        if (!e.IsLeftButton)
            return;

        _pressed = true;
        Focus();
        InvalidateRender();
    }

    protected internal override void OnPointerReleased(PointerEventArgs e)
    {
        var wasPressed = _pressed;
        _pressed = false;

        // 判"抬起点还在框里"，不判"是否收到过 hover"：窗口刚激活、指针快速移入就按下时，
        // hover 事件可能还没到，那样这一下点击会被吞掉（按空格能用、鼠标点不动）。
        if (wasPressed && IsEnabled
            && new Rect(0, 0, Bounds.Width, Bounds.Height).Contains(e.Position))
            IsChecked = !IsChecked;
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter)
        {
            e.IsHandled = true;
            IsChecked = !IsChecked;
        }
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;

        if (Chip)
        {
            var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);

            var background = _checked
                ? (_hovered ? theme.AccentHover : theme.Accent)
                : (_hovered ? theme.Sunken.Blend(theme.TextTertiary, 0.07) : theme.Sunken);

            if (!IsEnabled)
                background = background.Fade(0.5);

            ctx.FillRoundRect(bounds, 999, background);

            var label = Layout();
            label.Draw(
                ctx,
                Math.Round((Bounds.Width - label.Width) / 2),
                Math.Round((Bounds.Height - label.Height) / 2),
                _checked ? theme.OnAccent : theme.TextSecondary);

            if (IsFocused)
                ctx.StrokeRoundRect(bounds, 999, theme.FocusRing.Fade(0.6), 1.5);

            return;
        }

        var box = new Rect(0, Math.Round((Bounds.Height - BoxSize) / 2), BoxSize, BoxSize);
        var fill = _checked
            ? theme.Accent.Blend(theme.AccentHover, _hover * 0.0)
            : theme.Surface.Blend(theme.SurfaceHover, _hover);

        if (!IsEnabled)
            fill = _checked ? theme.TextDisabled : theme.SurfaceHover;

        ctx.FillRoundRect(box, 4, fill);

        if (!_checked)
            ctx.StrokeRoundRect(box, 4, _hovered ? theme.HairlineStrong : theme.TextTertiary.Fade(0.55), 1);

        if (_progress > 0.02)
        {
            var path = new SKPath();
            path.MoveTo((float)(box.X + 4.5), (float)(box.Y + 9.2));
            path.LineTo((float)(box.X + 7.6), (float)(box.Y + 12.3));
            path.LineTo((float)(box.X + 13.5), (float)(box.Y + 6.4));

            ctx.DrawPath(path, theme.OnAccent.Fade(_progress), stroke: true, strokeWidth: 2);
            path.Dispose();
        }

        var layout = Layout();
        if (layout.Width > 0)
        {
            layout.Draw(
                ctx,
                BoxSize + 10,
                Math.Round((Bounds.Height - layout.Height) / 2),
                IsEnabled ? theme.TextPrimary : theme.TextDisabled);
        }

        if (IsFocused)
        {
            ctx.StrokeRoundRect(
                new Rect(box.X - 3, box.Y - 3, BoxSize + 6, BoxSize + 6),
                6,
                theme.FocusRing.Fade(0.55),
                1.5);
        }
    }
}

/// <summary>单选框。同一父级下同 <see cref="GroupName"/> 的互斥。</summary>
public class RadioButton : Element
{
    private const double DotSize = 18;

    private bool _checked;
    private double _progress;
    private double _hover;
    private bool _hovered;

    public RadioButton()
    {
        Focusable = true;
        IsInteractive = true;
        Cursor = CursorKind.Hand;
    }

    public RadioButton(string text, string groupName = "default") : this()
    {
        Text = text;
        GroupName = groupName;
    }

    public string Text { get; set; } = string.Empty;

    public string GroupName { get; set; } = "default";

    public double FontSize { get; set; } = 14;

    /// <summary>
    /// 分段胶囊模式：去掉圆点，整块画成胶囊里的一个选项（选中 = 白底 + 细边）。
    /// 启动页右栏的「亮色 / 暗色」就是它 —— 语义上仍是二选一，视觉上不再多一个圆点。
    /// </summary>
    public bool Segment { get; set; }

    /// <summary>胶囊左右内边距（仅 Segment 模式）。</summary>
    public double SegmentPadding { get; set; } = 12;

    public bool IsChecked
    {
        get => _checked;
        set
        {
            if (_checked == value)
                return;

            _checked = value;
            RequestFrame();
            InvalidateRender();
            Changed?.Invoke(value);

            if (value && Parent is not null)
            {
                // 同父级、同组名 → 只留一个
                var siblings = Parent is Panel panel ? panel.Children : Array.Empty<Element>();
                foreach (var sibling in siblings)
                {
                    if (!ReferenceEquals(sibling, this)
                        && sibling is RadioButton other
                        && other.GroupName == GroupName
                        && other._checked)
                    {
                        other.IsChecked = false;
                    }
                }
            }
        }
    }

    public event Action<bool>? Changed;

    private TextLayout? _layout;
    private string? _key;

    private TextLayout Layout()
    {
        var text = TextTranslate.Apply(Text);
        var key = $"{text}\u0001{FontSize}";
        if (_layout is not null && _key == key)
            return _layout;

        _layout = TextLayout.Build(text, FontSize, false, 0, TextWrap.NoWrap);
        _key = key;
        return _layout;
    }

    protected override Size MeasureCore(Size available)
    {
        var text = Layout();
        var width = DotSize + (text.Width > 0 ? 10 + text.Width : 0);
        return new Size(
            Math.Min(width, double.IsInfinity(available.Width) ? width : available.Width),
            Math.Max(DotSize, text.Height));
    }

    public override bool Tick(double dt)
    {
        var alive = false;
        if (Anim.Approach(ref _progress, _checked ? 1 : 0, dt, 22))
        {
            InvalidateRender();
            alive = true;
        }

        if (Anim.Approach(ref _hover, _hovered ? 1 : 0, dt, 14))
        {
            InvalidateRender();
            alive = true;
        }

        return alive;
    }

    protected internal override void OnPointerEntered(PointerEventArgs e)
    {
        _hovered = true;
        RequestFrame();
    }

    protected internal override void OnPointerExited(PointerEventArgs e) => _hovered = false;

    protected internal override void OnPointerReleased(PointerEventArgs e)
    {
        if (!e.IsLeftButton || !IsEnabled)
            return;

        IsChecked = true;
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter)
        {
            e.IsHandled = true;
            IsChecked = true;
        }
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;

        if (Segment)
        {
            var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);
            ctx.FillRoundRect(rect, 999, _checked ? theme.Surface : Colors.Transparent);

            if (_checked)
                ctx.StrokeRoundRect(rect, 999, theme.HairlineStrong, 1);
            else if (_hovered)
                ctx.FillRoundRect(rect, 999, theme.Sunken);

            var segment = Layout();
            segment.Draw(
                ctx,
                Math.Round((Bounds.Width - segment.Width) / 2),
                Math.Round((Bounds.Height - segment.Height) / 2),
                _checked ? theme.TextPrimary : theme.TextSecondary);

            return;
        }

        var center = new Point(DotSize / 2, Math.Round(Bounds.Height / 2));
        var radius = DotSize / 2;

        ctx.FillCircle(center, radius, theme.Surface.Blend(theme.SurfaceHover, _hover));
        ctx.FillCircle(center, radius, Colors.Transparent);

        var ring = _progress > 0.01 ? theme.Accent : theme.TextTertiary.Fade(0.55 + _hover * 0.2);
        ctx.StrokeRoundRect(
            new Rect(0, center.Y - radius, DotSize, DotSize),
            radius,
            ring,
            1.2);

        if (_progress > 0.01)
            ctx.FillCircle(center, 4.5 * _progress, theme.Accent);

        var layout = Layout();
        if (layout.Width > 0)
        {
            layout.Draw(
                ctx,
                DotSize + 10,
                Math.Round((Bounds.Height - layout.Height) / 2),
                IsEnabled ? theme.TextPrimary : theme.TextDisabled);
        }

        if (IsFocused)
        {
            ctx.StrokeRoundRect(
                new Rect(-3, center.Y - radius - 3, DotSize + 6, DotSize + 6),
                12,
                theme.FocusRing.Fade(0.55),
                1.5);
        }
    }
}

/// <summary>水平滑块。拖动 / 方向键改值，值变化时回调。</summary>
public class Slider : Element
{
    private const double TrackHeight = 4;
    private const double ThumbSize = 18;

    private double _value = 50;
    private double _hover;
    private double _drag;
    private bool _dragging;
    private bool _hovered;

    public Slider()
    {
        Focusable = true;
        IsInteractive = true;
        Height = 24;
    }

    public double Minimum { get; set; }

    public double Maximum { get; set; } = 100;

    public double Step { get; set; } = 1;

    public double Value
    {
        get => _value;
        set
        {
            var clamped = Math.Clamp(value, Minimum, Maximum);
            if (Math.Abs(clamped - _value) < 0.0001)
                return;

            _value = clamped;
            InvalidateRender();
            ValueChanged?.Invoke(_value);
        }
    }

    public event Action<double>? ValueChanged;

    private double Ratio => Maximum - Minimum <= 0 ? 0 : (_value - Minimum) / (Maximum - Minimum);

    protected override Size MeasureCore(Size available)
        => new(double.IsInfinity(available.Width) ? 180 : available.Width, 24);

    public override bool Tick(double dt)
    {
        var alive = false;
        if (Anim.Approach(ref _hover, _hovered || _dragging ? 1 : 0, dt, 16))
        {
            InvalidateRender();
            alive = true;
        }

        if (Anim.Approach(ref _drag, _dragging ? 1 : 0, dt, 24))
        {
            InvalidateRender();
            alive = true;
        }

        return alive;
    }

    protected internal override void OnPointerEntered(PointerEventArgs e)
    {
        _hovered = true;
        RequestFrame();
    }

    protected internal override void OnPointerExited(PointerEventArgs e) => _hovered = false;

    protected internal override void OnPointerPressed(PointerEventArgs e)
    {
        if (!e.IsLeftButton || !IsEnabled)
            return;

        _dragging = true;
        Focus();
        UpdateFromPoint(e.Position.X);
        RequestFrame();
    }

    protected internal override void OnPointerMoved(PointerEventArgs e)
    {
        if (_dragging)
            UpdateFromPoint(e.Position.X);
    }

    protected internal override void OnPointerReleased(PointerEventArgs e) => _dragging = false;

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Left:
                e.IsHandled = true;
                Value -= Step;
                break;
            case Key.Right:
                e.IsHandled = true;
                Value += Step;
                break;
            case Key.Home:
                e.IsHandled = true;
                Value = Minimum;
                break;
            case Key.End:
                e.IsHandled = true;
                Value = Maximum;
                break;
        }
    }

    private void UpdateFromPoint(double x)
    {
        var travel = Math.Max(1, Bounds.Width - ThumbSize);
        var ratio = Math.Clamp((x - ThumbSize / 2) / travel, 0, 1);
        var raw = Minimum + ratio * (Maximum - Minimum);

        if (Step > 0)
            raw = Math.Round(raw / Step) * Step;

        Value = raw;
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var trackY = Math.Round((Bounds.Height - TrackHeight) / 2);
        var travel = Math.Max(1, Bounds.Width - ThumbSize);
        var thumbX = Ratio * travel;
        var activeWidth = thumbX + ThumbSize / 2;

        var track = new Rect(0, trackY, Bounds.Width, TrackHeight);
        ctx.FillRoundRect(track, TrackHeight / 2, theme.SurfacePressed);

        var filled = new Rect(0, trackY, activeWidth, TrackHeight);
        ctx.FillRoundRect(filled, TrackHeight / 2, IsEnabled ? theme.Accent : theme.TextDisabled);

        var thumbCenter = new Point(thumbX + ThumbSize / 2, Bounds.Height / 2);
        var radius = ThumbSize / 2 + _hover * 1.5 + _drag * 2;

        if (_dragging || _hover > 0.01)
            ctx.FillCircle(thumbCenter, radius + 6, theme.Accent.Fade(0.12 * _hover));

        ctx.FillCircle(thumbCenter, radius, IsEnabled ? theme.Surface : theme.SurfaceHover);
        ctx.StrokeRoundRect(
            new Rect(thumbCenter.X - radius, thumbCenter.Y - radius, radius * 2, radius * 2),
            radius,
            IsEnabled ? theme.Accent : theme.TextDisabled,
            1.5);

        if (IsFocused)
            ctx.StrokeRoundRect(new Rect(thumbCenter.X - radius - 3, thumbCenter.Y - radius - 3, radius * 2 + 6, radius * 2 + 6), radius + 3, theme.FocusRing.Fade(0.5), 1.5);
    }
}

/// <summary>进度条。不确定态用一条循环扫光。</summary>
public class ProgressBar : Element
{
    private double _value;
    private double _indeterminatePhase;
    private double _shown;

    public ProgressBar()
    {
        Height = 4;
    }

    public double Minimum { get; set; }

    public double Maximum { get; set; } = 100;

    public double Value
    {
        get => _value;
        set
        {
            var clamped = Math.Clamp(value, Minimum, Maximum);
            if (Math.Abs(clamped - _value) < 0.0001)
                return;

            _value = clamped;
            RequestFrame();
            InvalidateRender();
        }
    }

    public bool IsIndeterminate { get; set; }

    public Color? Foreground { get; set; }

    public double CornerRadius { get; set; } = 2;

    private double Ratio => Maximum - Minimum <= 0 ? 0 : Math.Clamp((_value - Minimum) / (Maximum - Minimum), 0, 1);

    protected override Size MeasureCore(Size available)
        => new(double.IsInfinity(available.Width) ? 200 : available.Width, Math.Max(2, Height is double.NaN ? 4 : Height));

    public override bool Tick(double dt)
    {
        if (!IsIndeterminate)
        {
            var alive = Anim.Approach(ref _shown, Ratio, dt, 10);
            if (alive)
                InvalidateRender();
            return alive;
        }

        _indeterminatePhase += dt * 0.55;
        if (_indeterminatePhase > 1)
            _indeterminatePhase -= 1;

        InvalidateRender();
        return true;
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var color = Foreground ?? theme.Accent;
        var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var radius = Math.Min(CornerRadius, Bounds.Height / 2);

        ctx.FillRoundRect(rect, radius, theme.SurfacePressed);

        if (IsIndeterminate)
        {
            var width = Math.Max(48, Bounds.Width * 0.32);
            var travel = Bounds.Width + width;
            var x = -width + travel * _indeterminatePhase;
            var band = new Rect(x, 0, width, Bounds.Height);

            ctx.PushClip(rect);
            ctx.FillRoundRect(band, radius, color.Fade(0.85));
            ctx.Pop();
            return;
        }

        var filled = Bounds.Width * Math.Clamp(_shown, 0, 1);
        if (filled > 0.5)
            ctx.FillRoundRect(new Rect(0, 0, filled, Bounds.Height), radius, color);
    }
}

/// <summary>
/// Fluent 开关。轨道 40×20、滑块 14，切换时位置与颜色一起插值。
/// </summary>
public class ToggleSwitch : Element
{
    private bool _isOn;
    private double _progress;
    private bool _hovered;

    public ToggleSwitch(bool isOn = false)
    {
        _isOn = isOn;
        _progress = isOn ? 1 : 0;
    }

    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (_isOn == value)
                return;

            _isOn = value;
            RequestFrame();
            InvalidateRender();
            Toggled?.Invoke(value);
        }
    }

    public event Action<bool>? Toggled;

    private const double TrackWidth = 40;
    private const double TrackHeight = 20;
    private const double KnobSize = 14;
    private const double KnobInset = 3;

    protected override Size MeasureCore(Size available) => new(TrackWidth, TrackHeight);

    protected internal override void OnPointerEntered(PointerEventArgs e)
    {
        _hovered = true;
        InvalidateRender();
    }

    protected internal override void OnPointerExited(PointerEventArgs e)
    {
        _hovered = false;
        InvalidateRender();
    }

    protected internal override void OnPointerReleased(PointerEventArgs e)
    {
        if (e.IsLeftButton)
            IsOn = !IsOn;
    }

    public override bool Tick(double dt)
    {
        var target = _isOn ? 1.0 : 0.0;
        if (Math.Abs(target - _progress) < 0.004)
        {
            if (_progress != target)
            {
                _progress = target;
                InvalidateRender();
            }

            return false;
        }

        _progress += (target - _progress) * Math.Min(1, dt * 20);
        InvalidateRender();
        return true;
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var track = _hovered ? theme.SurfacePressed : theme.SurfaceHover;
        var fill = track.Blend(theme.Accent, _progress);

        var trackRect = new Rect(0, (Bounds.Height - TrackHeight) / 2, TrackWidth, TrackHeight);
        Glass.Paint(ctx, trackRect, TrackHeight / 2, GlassSpec.Control(0.14, TrackHeight / 2), fill);

        if (_progress < 0.5)
            ctx.StrokeRoundRect(trackRect, TrackHeight / 2, theme.Hairline, 1);

        var travel = TrackWidth - KnobSize - KnobInset * 2;
        var knobX = KnobInset + travel * _progress;
        var knobY = (Bounds.Height - KnobSize) / 2;

        // 滑钮也是玻璃：跟着底色走一点点，捏在手里像颗小珠子
        Glass.Paint(
            ctx,
            new Rect(knobX, knobY, KnobSize, KnobSize),
            KnobSize / 2,
            GlassSpec.Control(0.30, KnobSize / 2) with { Sheen = 0.42, Rim = 0.75 },
            Colors.White);
    }
}
