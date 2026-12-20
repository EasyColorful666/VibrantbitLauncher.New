using SkiaSharp;

namespace VibrantbitLauncher;

/// <summary>
/// 启动页的主按钮：「▶ 启动游戏」—— 一整颗强调色按钮。
/// 可选的下拉小字（当前游戏）与右侧箭头都能关掉；点击行为由页面决定（直接启动或弹版本列表）。
/// </summary>
public sealed class LaunchComboButton : Element
{
    private const string PlayPath = "M8 5 L19 12 L8 19 Z";
    private const string ChevronPath = "M6 14.5 L12 8.5 L18 14.5";
    private const string CurrentGamePrefix = "当前游戏：";
    private const double SubFontSize = 11;

    // 版式按「可见墨迹」算，不按图标框算：DrawStatic 把路径包围盒等比居中放进框里，
    // 播放三角的包围盒是 11×14，放进 18×18 框里左右各空 1.93；箭头包围盒 12×6 放进 16×16 正好撑满宽。
    // 之前直接拿框位置排、又漏加左内边距，导致三角几乎贴左边、箭头离右边空一大截。
    private const double PlayBox = 18;
    private const double PlayInkWidth = PlayBox * 11.0 / 14.0;
    private const double PlayBoxInset = (PlayBox - PlayInkWidth) / 2;
    private const double ChevronBox = 16;
    private const double EdgePadding = 18;     // 胶囊左右两端到可见墨迹的留白（两边相等）
    private const double IconTextGap = 10;     // 播放三角 → 文字
    private const double DividerBefore = 14;   // 文字 → 竖线
    private const double DividerAfter = 12;    // 竖线 → 下拉箭头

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

    /// <summary>
    /// 主字下那一行「当前游戏：xxx」小字。右上舞台已经写着当前实例的页面把它关掉，避免重复。
    /// </summary>
    public bool ShowSubtitle { get; set; } = true;

    /// <summary>
    /// 右侧的竖线 + 下拉箭头。实例改在列表里选的页面把它关掉，按钮只剩「▶ 启动游戏」。
    /// </summary>
    public bool ShowChevron { get; set; } = true;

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

    private double TextBlockWidth => ShowSubtitle ? Math.Max(Layout().Width, SubLayout().Width) : Layout().Width;

    /// <summary>从播放三角左缘到箭头右缘的可见宽度（不含两端留白）。</summary>
    private double InkContentWidth
        => PlayInkWidth + IconTextGap + TextBlockWidth
           + (ShowChevron ? DividerBefore + 1 + DividerAfter + ChevronBox : 0);

    private double ContentWidth => EdgePadding * 2 + InkContentWidth;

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
        var x = (width - InkContentWidth) / 2;   // 可见内容的左边缘：两边留白因此相等
        var centerY = height / 2;

        var iconColor = HasVersions ? foreground : theme.TextDisabled;
        Icon.DrawStatic(ctx, PlayPath,
            new Rect(Math.Round(x - PlayBoxInset), Math.Round(centerY - PlayBox / 2), PlayBox, PlayBox), iconColor, 0);
        x += PlayInkWidth + IconTextGap;

        if (ShowSubtitle)
        {
            // 主字 + 一行小字：整块垂直居中，左对齐
            const double subGap = 2;
            var textTop = Math.Round(centerY - (layout.Height + subGap + SubLayout().Height) / 2);
            layout.Draw(ctx, Math.Round(x), textTop, foreground);
            SubLayout().Draw(ctx, Math.Round(x), textTop + layout.Height + subGap,
                HasVersions ? foreground.Fade(0.78) : theme.TextDisabled);
        }
        else
        {
            // 只有主字：垂直居中
            layout.Draw(ctx, Math.Round(x), Math.Round(centerY - layout.Height / 2), foreground);
        }

        x += TextBlockWidth;

        if (!ShowChevron)
            return;

        // 竖线 + 下拉箭头：窄窄一段，读起来是「一颗按钮，右边能展开」
        x += DividerBefore;
        var divider = foreground.Fade(HasVersions ? 0.34 : 0.5);
        ctx.FillRoundRect(new Rect(Math.Round(x), Math.Round(centerY - 13), 1, 26), 0.5, divider);
        x += 1 + DividerAfter;

        Icon.DrawStatic(ctx, ChevronPath,
            new Rect(Math.Round(x), Math.Round(centerY - ChevronBox / 2), ChevronBox, ChevronBox), foreground, 1.8);
    }
}
