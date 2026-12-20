using SkiaSharp;

namespace VibrantbitLauncher;

/// <summary>
/// 启动页的主按钮：「▶ 启动游戏 / 当前游戏：xxx | ⌃」—— 一整颗强调色按钮，
/// 主字下方压一行当前游戏的小字，右侧用细竖线隔出一段下拉箭头。
/// 点任意位置都会在按钮上方展开版本列表（由页面负责弹层），外观与原来的「启动游戏」主按钮同源。
/// </summary>
public sealed class LaunchComboButton : Element
{
    private const string PlayPath = "M8 5 L19 12 L8 19 Z";
    private const string ChevronPath = "M6 14.5 L12 8.5 L18 14.5";
    private const string CurrentGamePrefix = "当前游戏：";
    private const double SubFontSize = 11;

    private TextLayout? _layout;
    private string? _key;
    private TextLayout? _subLayout;
    private string? _subKey;
    private string _currentGame = string.Empty;
    private double _hover;
    private double _press;
    private bool _hovered;
    private bool _pressed;

    public LaunchComboButton()
    {
        Focusable = true;
        IsInteractive = true;
        Cursor = CursorKind.Hand;
        Height = 52;
        MinWidth = 196;
    }

    public string Text { get; set; } = "启动游戏";

    public double FontSize { get; set; } = 16;

    public bool Bold { get; set; } = true;

    /// <summary>没有可用版本时置灰：不再弹出列表，也点不动。</summary>
    public bool HasVersions { get; set; } = true;

    /// <summary>「当前游戏」后面的实例名；空着显示一条短横线。</summary>
    public string CurrentGame
    {
        get => _currentGame;
        set
        {
            value ??= string.Empty;
            if (_currentGame == value)
                return;

            _currentGame = value;
            InvalidateMeasure();
            InvalidateRender();
        }
    }

    public event Action? Click;

    private TextLayout Layout()
    {
        var text = TextTranslate.Apply(Text);
        var key = $"{text}\u0001{FontSize}\u0001{Bold}";
        if (_layout is not null && _key == key)
            return _layout;

        _layout = TextLayout.Build(text, FontSize, Bold, 0, TextWrap.NoWrap);
        _key = key;
        return _layout;
    }

    private TextLayout SubLayout()
    {
        var text = TextTranslate.Apply(CurrentGamePrefix)
                   + (string.IsNullOrEmpty(_currentGame) ? "—" : _currentGame);
        var key = $"{text}\u0001{SubFontSize}";
        if (_subLayout is not null && _subKey == key)
            return _subLayout;

        _subLayout = TextLayout.Build(text, SubFontSize, false, 0, TextWrap.NoWrap);
        _subKey = key;
        return _subLayout;
    }

    private double TextBlockWidth => Math.Max(Layout().Width, SubLayout().Width);

    private double ContentWidth => 20 + 18 + 8 + TextBlockWidth + 14 + 1 + 14 + 16 + 16;

    protected override Size MeasureCore(Size available)
        => new(Math.Max(MinWidth, ContentWidth), 52);

    public override bool Tick(double dt)
    {
        var alive = false;
        if (Anim.Approach(ref _hover, _hovered && HasVersions ? 1 : 0, dt, 12))
        {
            InvalidateRender();
            alive = true;
        }

        if (Anim.Approach(ref _press, _pressed && HasVersions ? 1 : 0, dt, 24))
        {
            InvalidateRender();
            alive = true;
        }

        return alive;
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        _hovered = true;
        RequestFrame();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _hovered = false;
        _pressed = false;
        RequestFrame();
    }

    protected override void OnPointerPressed(PointerEventArgs e)
    {
        if (!e.IsLeftButton || !HasVersions)
            return;

        Focus();
        _pressed = true;
        RequestFrame();
    }

    protected override void OnPointerReleased(PointerEventArgs e)
    {
        var wasPressed = _pressed;
        _pressed = false;

        if (wasPressed && HasVersions && new Rect(0, 0, Bounds.Width, Bounds.Height).Contains(e.Position))
            Click?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && HasVersions)
        {
            e.IsHandled = true;
            Click?.Invoke();
        }
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var width = Bounds.Width;
        var height = Bounds.Height;

        if (Motion.AnimationEnabled && _press > 0.003)
        {
            var s = 1 - 0.015 * _press;
            ctx.Push(width * (1 - s) / 2, height * (1 - s) / 2, s);
            Draw(ctx, theme, width, height);
            ctx.Pop();
        }
        else
        {
            Draw(ctx, theme, width, height);
        }

        DrawFocusRing(ctx, theme.RadiusM);
    }

    private void Draw(RenderContext ctx, Theme theme, double width, double height)
    {
        var rect = new Rect(0, 0, width, height);
        var radius = theme.RadiusM;

        var fill = theme.Accent
            .Blend(theme.AccentHover, _hover)
            .Blend(theme.AccentPressed, _press * 0.6);

        var foreground = theme.OnAccent;

        if (!HasVersions)
        {
            fill = theme.Sunken;
            foreground = theme.TextDisabled;
        }

        ctx.FillRoundRect(rect, radius, fill);

        var layout = Layout();
        var sub = SubLayout();
        var contentWidth = ContentWidth;
        var x = (width - contentWidth) / 2;
        var centerY = height / 2;

        var iconColor = HasVersions ? foreground : theme.TextDisabled;
        Icon.DrawStatic(ctx, PlayPath, new Rect(Math.Round(x), Math.Round(centerY - 9), 18, 18), iconColor, 0);
        x += 18 + 8;

        // 主字 + 一行小字：整块垂直居中，左对齐
        const double subGap = 2;
        var textTop = Math.Round(centerY - (layout.Height + subGap + sub.Height) / 2);
        layout.Draw(ctx, Math.Round(x), textTop, foreground);
        sub.Draw(ctx, Math.Round(x), textTop + layout.Height + subGap,
            HasVersions ? foreground.Fade(0.78) : theme.TextDisabled);
        x += TextBlockWidth;

        // 竖线 + 下拉箭头：窄窄一段，读起来是「一颗按钮，右边能展开」
        x += 14;
        var divider = foreground.Fade(HasVersions ? 0.34 : 0.5);
        ctx.FillRoundRect(new Rect(Math.Round(x), Math.Round(centerY - 13), 1, 26), 0.5, divider);
        x += 1 + 12;

        Icon.DrawStatic(ctx, ChevronPath, new Rect(Math.Round(x), Math.Round(centerY - 8), 16, 16), foreground, 1.8);
    }
}
