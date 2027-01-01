using SkiaSharp;

namespace Vibrant.UI;

public enum Placement
{
    /// <summary>贴在锚点下方，放不下自动翻到上方。</summary>
    Bottom,

    /// <summary>贴在锚点上方，放不下翻到下方。</summary>
    Top,

    Right,
    Left,

    /// <summary>窗口居中（对话框）。</summary>
    Center,

    /// <summary>跟随给定位��（右键菜单、提示）。</summary>
    Pointer
}

/// <summary>
/// 浮层进场方式。
///
/// <para>
/// 默认是 <see cref="Fly"/>：所有对话框、菜单、抽屉一出现就自带"从上往下飞入 + 淡入 +
/// 落定回弹"。写在各处业务代码里的弹窗不必知道这件事 —— 动效统一在
/// <see cref="Popup"/> 里做，才不会出现"这个窗口有动画、那个没有"。
/// </para>
/// </summary>
public enum PopupIntro
{
    /// <summary>不动，直接出现。</summary>
    None,

    /// <summary>只淡入（跟着指针走的提示气泡用这个，位移会显得晃）。</summary>
    Fade,

    /// <summary>飞入 + 淡入 + 回弹。</summary>
    Fly
}

/// <summary>
/// 浮层容器。自己铺满整个窗口（这样"点外面"能被它吃到），内部把子元素摆到锚点旁边。
///
/// <para>
/// 不放进内容树而是由 <see cref="Application"/> 挂在 <see cref="VisualRoot.Overlays"/> 上：
/// 放到内容树里会被祖先的裁剪与滚动偏移带歪，弹层必须相对窗口定位。
/// </para>
/// </summary>
public class Popup : Element
{
    private Element? _child;
    private readonly ModalCloseButton _close;

    public Popup()
    {
        _close = new ModalCloseButton();
        _close.Parent = this;
        _close.Click += () => Application.Current?.ClosePopup(this);
    }

    /// <summary>
    /// 右上角关闭叉号。null = 自动：带遮罩的居中模态弹窗都显示（提示气泡 / 下拉菜单不显示）。
    /// 显式设 true / false 可覆盖自动判断。
    /// </summary>
    public bool? ShowCloseButton { get; set; }

    private bool CloseVisible => (ShowCloseButton ?? (Scrim is not null && Placement == Placement.Center)) && _child is not null;

    /// <summary>进场动画的时长（秒）。加上回弹，比"进场 250ms"多一点点。</summary>
    private const double IntroSeconds = 0.26;

    /// <summary>进场进度 0..1。1 = 已落定。</summary>
    private double _introT = 0.001;

    public Element? Child
    {
        get => _child;
        set
        {
            _child = value;
            if (value is not null)
                value.Parent = this;

            InvalidateMeasure();
        }
    }

    /// <summary>锚定元素；为空时用 <see cref="AnchorPoint"/>。</summary>
    public Element? Anchor { get; set; }

    public Point AnchorPoint { get; set; }

    public Placement Placement { get; set; } = Placement.Bottom;

    public double Gap { get; set; } = 6;

    /// <summary>点空白处是否关闭。</summary>
    public bool LightDismiss { get; set; } = true;

    /// <summary>遮罩色。设了就是模态（点外面不关闭，只吃事件）。</summary>
    public Color? Scrim { get; set; }

    public bool ShowShadow { get; set; } = true;

    public double CornerRadius { get; set; } = 10;

    /// <summary>离窗口边缘的最小距离。</summary>
    public double EdgePadding { get; set; } = 8;

    /// <summary>进场方式。默认飞入 + 回弹；提示气泡那种跟随指针的改成 <see cref="PopupIntro.Fade"/>。</summary>
    public PopupIntro Intro { get; set; } = PopupIntro.Fly;

    public event Action? Closed;

    internal void RaiseClosed() => Closed?.Invoke();

    protected override IEnumerable<Element> VisualChildren
    {
        get
        {
            if (_child is not null)
                yield return _child;

            if (CloseVisible)
                yield return _close;
        }
    }

    protected override Size MeasureCore(Size available)
    {
        if (_child is null)
            return available;

        _child.Measure(new Size(
            Math.Max(0, available.Width - EdgePadding * 2),
            Math.Max(0, available.Height - EdgePadding * 2)));

        return available;
    }

    protected override void ArrangeCore(Rect content)
    {
        if (_child is null)
            return;

        var childSize = new Size(
            double.IsNaN(_child.Width) ? _child.DesiredSize.Width : _child.Width,
            double.IsNaN(_child.Height) ? _child.DesiredSize.Height : _child.Height);

        var anchor = Anchor is not null
            ? Anchor.BoundsInRoot()
            : new Rect(AnchorPoint.X, AnchorPoint.Y, 0, 0);

        double x, y;

        switch (Placement)
        {
            case Placement.Center:
                x = (content.Width - childSize.Width) / 2;
                y = (content.Height - childSize.Height) / 2;
                break;
            case Placement.Pointer:
                x = anchor.X;
                y = anchor.Y;
                if (y + childSize.Height > content.Height - EdgePadding)
                    y = anchor.Y - childSize.Height;
                if (x + childSize.Width > content.Width - EdgePadding)
                    x = content.Width - childSize.Width - EdgePadding;
                break;
            case Placement.Top:
                x = anchor.X;
                y = anchor.Y - childSize.Height - Gap;
                if (y < EdgePadding)
                    y = anchor.Bottom + Gap;
                break;
            case Placement.Right:
                x = anchor.Right + Gap;
                y = anchor.Y;
                break;
            case Placement.Left:
                x = anchor.X - childSize.Width - Gap;
                y = anchor.Y;
                break;
            default:
                x = anchor.X;
                y = anchor.Bottom + Gap;
                if (y + childSize.Height > content.Height - EdgePadding)
                    y = Math.Max(EdgePadding, anchor.Y - childSize.Height - Gap);
                break;
        }

        x = Math.Clamp(x, EdgePadding, Math.Max(EdgePadding, content.Width - childSize.Width - EdgePadding));
        y = Math.Clamp(y, EdgePadding, Math.Max(EdgePadding, content.Height - childSize.Height - EdgePadding));

        _child.Arrange(new Rect(Math.Round(x), Math.Round(y), Math.Round(childSize.Width), Math.Round(childSize.Height)));

        if (CloseVisible)
        {
            // 叉号压在卡片右上角（卡片本身有 14~28 内边距，不会盖住标题）
            const double size = 28;
            const double inset = 10;
            _close.Arrange(new Rect(
                Math.Round(x + childSize.Width - size - inset),
                Math.Round(y + inset),
                size, size));
        }
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var progress = EnterProgress();
        var alpha = progress >= 1 ? 1 : Math.Clamp(progress / 0.5, 0, 1);

        // 遮罩不跟着位移走：整块平移会在窗口上下留出一条没被盖住的缝
        if (Scrim is { A: > 0 } scrim)
        {
            ctx.FillRect(
                new Rect(0, 0, Bounds.Width, Bounds.Height),
                alpha < 1 ? scrim.WithAlpha((byte)Math.Round(scrim.A * alpha)) : scrim);
        }

        if (_child is null)
            return;

        var dy = progress < 1 && Intro == PopupIntro.Fly && Motion.MovementEnabled
            ? FlyOffset(progress)
            : 0;

        var moved = dy != 0;

        if (moved)
            ctx.Push(0, dy);

        if (alpha < 1)
            ctx.PushOpacity(alpha);

        if (ShowShadow)
        {
            ctx.DrawSoftShadow(
                new Rect(_child.Bounds.X, _child.Bounds.Y + 2, _child.Bounds.Width, _child.Bounds.Height),
                CornerRadius,
                10,
                Theme.Current.Shadow);
        }

        _child.Render(ctx);

        if (CloseVisible)
            _close.Render(ctx);

        if (alpha < 1)
            ctx.Pop();

        if (moved)
            ctx.Pop();
    }

    /// <summary>
    /// 进场进度。关闭动效 / 离屏截图时恒为 1，界面直接是落定态 ——
    /// 截图只排一两次版就拍，播到一半的弹窗会以半透明出现在图里。
    /// </summary>
    private double EnterProgress()
        => Intro == PopupIntro.None || !Motion.AnimationEnabled || Motion.Instant ? 1 : _introT;

    /// <summary>
    /// 飞入偏移：前 70% 从上方 18px 落到位置，剩下 30% 往下弹 4px 再收回来。
    ///
    /// <para>
    /// 回弹是单独一段而不是套 easeOutBack：easeOutBack 的过冲量跟距离绑死，
    /// 距离一小（18px）就只剩一两像素的"抖"，看着像卡顿而不是弹跳。
    /// </para>
    /// </summary>
    private static double FlyOffset(double progress)
    {
        if (progress <= 0.7)
            return -18 * (1 - Anim.EaseOut(progress / 0.7));

        return 4 * Math.Sin((progress - 0.7) / 0.3 * Math.PI);
    }

    public override Element? HitTest(Point point)
    {
        if (!IsVisible || !IsEnabled)
            return null;

        var local = new Point(point.X - Bounds.X, point.Y - Bounds.Y);

        // 叉号在 child 右上角，必须先于 child 命中，否则点击会被卡片吃掉
        if (CloseVisible)
        {
            var closeHit = _close.HitTest(local);
            if (closeHit is not null)
                return closeHit;
        }

        if (_child is not null)
        {
            if (_child.Bounds.Contains(local))
            {
                var hit = _child.HitTest(local);
                if (hit is not null)
                    return hit;
            }
        }

        // 空白处也返回自己：Application 靠这个做"点外面关闭"
        return HitTestMode == HitTestMode.None ? null : this;
    }

    /// <summary>
    /// 推进进场动画。返回 true 就还有下一帧 —— 少了这个返回值，
    /// 弹窗会停在第一帧的"半透明 + 偏移"状态上，看着像个画错的控件。
    /// </summary>
    public override bool Tick(double dt)
    {
        // _child 已通过 VisualChildren 暴露给 Application.TickTree，由它统一 tick；
        // 这里只管自己的进场动画，再 tick 子树就是翻倍速。
        var alive = false;

        if (Intro != PopupIntro.None && Motion.AnimationEnabled && !Motion.Instant && _introT < 1)
        {
            var duration = Math.Max(0.10, IntroSeconds / Math.Max(0.25, Motion.SpeedFactor));
            _introT = Math.Min(1, _introT + dt / duration);
            InvalidateRender();
            alive = true;
        }

        return alive;
    }
}

/// <summary>模态弹窗右上角的关闭叉号。作为真实元素进命中树，点得到、悬停有反馈。</summary>
internal sealed class ModalCloseButton : Button
{
    public ModalCloseButton()
    {
        Text = string.Empty;
        Padding = new Thickness(0);
        CornerRadius = 6;
        Width = 28;
        Height = 28;
        ToolTip = "关闭";
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var hover = Hover * (1 - Press * 0.15);

        if (hover > 0.01)
            ctx.FillRoundRect(rect, CornerRadius, theme.SubtleHover.Fade(hover));

        Icon.DrawStatic(
            ctx,
            "M5 5 L19 19 M19 5 L5 19",
            rect.Inflate(-7),
            Hover > 0.5 ? theme.TextPrimary : theme.TextSecondary.Fade(0.75 + hover * 0.25),
            1.4);
    }
}

/// <summary>菜单项。左侧图标、文字、右侧快捷键。</summary>
public class MenuItem : Element
{
    private bool _hovered;

    public MenuItem()
    {
        IsInteractive = true;
        Cursor = CursorKind.Hand;
    }

    public MenuItem(string text, Action? onClick = null) : this()
    {
        Text = text;
        if (onClick is not null)
            Click += onClick;
    }

    public string Text { get; set; } = string.Empty;

    public string? Shortcut { get; set; }

    public string? IconData { get; set; }

    public bool IsDanger { get; set; }

    public double FontSize { get; set; } = 14;

    public event Action? Click;

    private TextLayout? _layout;
    private string? _key;

    private double ShortcutWidth()
    {
        if (string.IsNullOrEmpty(Shortcut))
            return 0;

        _shortcutLayout ??= TextLayout.Build(Shortcut, 12, false, 0, TextWrap.NoWrap);
        return 18 + _shortcutLayout.Width;
    }

    private TextLayout Layout(double limit)
    {
        var text = TextTranslate.Apply(Text);
        var key = $"{text}\u0001{FontSize}\u0001{limit:0.##}";
        if (_layout is not null && _key == key)
            return _layout;

        _layout = TextLayout.Build(text, FontSize, false, limit, TextWrap.NoWrap, 0, limit > 0);
        _key = key;
        return _layout;
    }

    private TextLayout? _shortcutLayout;

    protected override Size MeasureCore(Size available)
    {
        var iconWidth = IconData is { Length: > 0 } ? 22 : 0;
        var shortcutWidth = ShortcutWidth();
        var chrome = 24 + iconWidth + shortcutWidth;
        var limit = double.IsInfinity(available.Width) ? 0 : Math.Max(0, available.Width - chrome);
        var text = Layout(limit);
        var width = 12 + iconWidth + text.Width + 12 + shortcutWidth;

        return new Size(Math.Max(150, width), 32);
    }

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
        if (!e.IsLeftButton || !IsEnabled)
            return;

        Click?.Invoke();

        var popup = FindAncestor<Popup>();
        if (popup is not null)
            Application.Current?.ClosePopup(popup);
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;

        if (_hovered)
        {
            var hover = IsDanger ? theme.DangerSubtle : theme.SurfaceHover;
            ctx.FillRoundRect(new Rect(0, 0, Bounds.Width, Bounds.Height), 6, hover);
        }

        var color = IsDanger ? theme.Danger : theme.TextPrimary;
        var x = 12.0;

        if (IconData is { Length: > 0 } data)
        {
            Button.DrawInlineIcon(ctx, data, new Rect(x, (Bounds.Height - 16) / 2, 16, 16), color);
            x += 22;
        }

        var iconWidth = IconData is { Length: > 0 } ? 22 : 0;
        var shortcutWidth = ShortcutWidth();
        var limit = Bounds.Width > 0 ? Math.Max(0, Bounds.Width - 24 - iconWidth - shortcutWidth) : 0;
        var layout = Layout(limit);
        layout.Draw(ctx, x, Math.Round((Bounds.Height - layout.Height) / 2), color);

        if (!string.IsNullOrEmpty(Shortcut) && _shortcutLayout is not null)
        {
            var w = _shortcutLayout.Width;
            _shortcutLayout.Draw(
                ctx,
                Math.Round(Bounds.Width - 12 - w),
                Math.Round((Bounds.Height - _shortcutLayout.Height) / 2),
                theme.TextTertiary);
        }
    }
}

/// <summary>下拉菜单容器。自带白底、圆角、描边与内边距。</summary>
public class Menu : Panel
{
    public Menu()
    {
        Padding = new Thickness(6);
    }

    public Thickness Padding { get; set; }

    public Menu AddItem(string text, Action? onClick = null)
    {
        Add(new MenuItem(text, onClick));
        return this;
    }

    public Menu AddItem(MenuItem item)
    {
        Add(item);
        return this;
    }

    public Menu AddSeparator(double margin = 4)
    {
        Add(new Separator { Margin = new Thickness(8, margin, 8, margin) });
        return this;
    }

    protected override Size MeasureCore(Size available)
    {
        double w = 0, h = 0;

        // 宽度受限时把上限传给子项，让长文本（例如下拉框里的完整路径）以省略号收住，
        // 而不是量出超宽文本后被容器宽度裁掉、直接画到菜单外面。
        var childWidth = double.IsInfinity(available.Width)
            ? double.PositiveInfinity
            : Math.Max(0, available.Width - Padding.Horizontal);

        foreach (var child in Children)
        {
            if (!child.IsVisible)
                continue;

            child.Measure(new Size(childWidth, double.PositiveInfinity));
            w = Math.Max(w, child.DesiredSize.Width);
            h += child.DesiredSize.Height;
        }

        var width = w + Padding.Horizontal;
        var height = h + Padding.Vertical;

        return new Size(
            double.IsInfinity(available.Width) ? width : Math.Min(width, available.Width),
            double.IsInfinity(available.Height) ? height : Math.Min(height, available.Height));
    }

    protected override void ArrangeCore(Rect content)
    {
        var y = Padding.Top;
        var inner = Math.Max(0, content.Width - Padding.Horizontal);

        foreach (var child in Children)
        {
            if (!child.IsVisible)
                continue;

            child.Arrange(new Rect(Padding.Left, y, inner, child.DesiredSize.Height));
            y += child.DesiredSize.Height;
        }
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);

        ctx.FillRoundRect(rect, 10, theme.OverlaySurface);
        ctx.StrokeRoundRect(rect, 10, theme.Hairline, 1);

        base.RenderCore(ctx);
    }
}

/// <summary>浮层的统一入口。所有弹层都挂到窗口最上层的 Overlay 列表里。</summary>
public static class Overlay
{
    public static Popup ShowMenu(Menu menu, Element anchor, Placement placement = Placement.Bottom, double gap = 6)
    {
        var popup = new Popup
        {
            Child = menu,
            Anchor = anchor,
            Placement = placement,
            Gap = gap,
            CornerRadius = 10
        };

        Application.Current?.ShowPopup(popup);
        return popup;
    }

    public static Popup ShowContextMenu(Menu menu, Point clientPoint)
    {
        var popup = new Popup
        {
            Child = menu,
            AnchorPoint = clientPoint,
            Placement = Placement.Pointer,
            CornerRadius = 10
        };

        Application.Current?.ShowPopup(popup);
        return popup;
    }

    public static Popup ShowFlyout(Element content, Element anchor, Placement placement = Placement.Bottom, double gap = 6)
    {
        var popup = new Popup
        {
            Child = content,
            Anchor = anchor,
            Placement = placement,
            Gap = gap
        };

        Application.Current?.ShowPopup(popup);
        return popup;
    }

    public static void CloseAll() => Application.Current?.CloseAllPopups();
}

public enum DialogResult
{
    None,
    Primary,
    Secondary,
    Cancel
}

public sealed class DialogButton
{
    public DialogButton(
        string text,
        DialogResult result = DialogResult.Primary,
        ButtonKind kind = ButtonKind.Primary,
        Action? onClick = null)
    {
        Text = text;
        Result = result;
        Kind = kind;
        OnClick = onClick;
    }

    public string Text { get; }

    public DialogResult Result { get; }

    public ButtonKind Kind { get; }

    /// <summary>点完这个按钮后额外要做的事（比如「去登录」顺手跳页）。</summary>
    public Action? OnClick { get; }
}

/// <summary>内容对话框：遮罩 + 居中卡片 + 右下角按钮。</summary>
public static class Dialog
{
    /// <summary>
    /// 单行输入对话框。返回填的内容；取消返回 null。
    ///
    /// <para>
    /// 用在「手填一个路径」「粘贴一个码」这种场景。做的是最小可用版：
    /// 标题 + 说明 + 一个输入框 + 取消/确定，回车等同确定。
    /// </para>
    /// </summary>
    public static Task<string?> PromptAsync(
        string title,
        string message,
        string placeholder = "",
        string initial = "")
    {
        var completion = new TaskCompletionSource<string?>();
        var theme = Theme.Current;

        var stack = new StackPanel { Spacing = 10 };
        stack.Add(new TextBlock(title, theme.FontSubtitle, bold: true) { Wrap = TextWrap.Wrap });
        stack.Add(new TextBlock(message, theme.FontBody)
        {
            Foreground = theme.TextSecondary,
            Wrap = TextWrap.Wrap,
            Margin = new Thickness(0, 2, 0, 4)
        });

        var input = new TextBox(initial)
        {
            PlaceholderText = placeholder,
            Height = 38
        };
        stack.Add(input);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HAlign.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };

        Popup? popup = null;

        void Finish(string? value)
        {
            // 顺序不能反：关浮层会触发 Closed，而 Closed 的兜底是「返回 null」。
            // 先关再设结果的话，用户点「确定」拿到的永远是 null ——
            // 表现出来就是「离线登录点了确定、没报错、账户却没加上」。
            completion.TrySetResult(value);

            if (popup is not null)
                Application.Current?.ClosePopup(popup);
        }

        actions.Add(new Button("取消", ButtonKind.Standard) { MinWidth = 84 }
            .WithClick(() => Finish(null)));

        actions.Add(new Button("确定", ButtonKind.Primary) { MinWidth = 84, Bold = true }
            .WithClick(() => Finish(input.Text)));

        input.Submitted += () => Finish(input.Text);

        stack.Add(actions);

        var card = new Border(stack, 24, 14)
        {
            Background = theme.OverlaySurface,
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1),
            MaxWidth = 520,
            MinWidth = 360,
            HorizontalAlignment = HAlign.Center,
            VerticalAlignment = VAlign.Center
        };

        popup = new Popup
        {
            Child = card,
            Placement = Placement.Center,
            Scrim = theme.Scrim,
            LightDismiss = false,
            CornerRadius = 14,
            EdgePadding = 24
        };

        popup.Closed += () => completion.TrySetResult(null);
        Application.Current?.ShowPopup(popup);

        return completion.Task;
    }

    public static void Show(
        string title,
        string message,
        Action<DialogResult>? onResult = null,
        params DialogButton[] buttons)
    {
        if (buttons.Length == 0)
            buttons = new[] { new DialogButton("确定", DialogResult.Primary) };

        var theme = Theme.Current;

        var stack = new StackPanel { Spacing = 10 };
        stack.Add(new TextBlock(title, theme.FontSubtitle, bold: true) { Wrap = TextWrap.Wrap });
        stack.Add(new TextBlock(message, theme.FontBody)
        {
            Foreground = theme.TextSecondary,
            Margin = new Thickness(0, 2, 0, 6)
        });

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HAlign.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };

        Popup? popup = null;

        // 关窗只是"用户把对话框关掉了"，不代表点了取消。
        // 用 settled 兜住：按钮先报结果，之后 Closed 再进来就什么都不做。
        var settled = false;

        void Report(DialogResult result)
        {
            if (settled)
                return;

            settled = true;
            onResult?.Invoke(result);
        }

        foreach (var button in buttons)
        {
            var local = button;
            actions.Add(new Button(local.Text, local.Kind)
            {
                MinWidth = 84,
                Bold = local.Kind == ButtonKind.Primary
            }.WithClick(() =>
            {
                // 同样先报结果再关窗，否则按钮的结果会被 Closed 的「取消」盖掉。
                Report(local.Result);
                local.OnClick?.Invoke();

                if (popup is not null)
                    Application.Current?.ClosePopup(popup);
            }));
        }

        stack.Add(actions);

        var card = new Border(stack, 24, 14)
        {
            Background = theme.OverlaySurface,
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1),
            MaxWidth = 460,
            MinWidth = 320,
            HorizontalAlignment = HAlign.Center,
            VerticalAlignment = VAlign.Center
        };

        popup = new Popup
        {
            Child = card,
            Placement = Placement.Center,
            Scrim = theme.Scrim,
            LightDismiss = false,
            CornerRadius = 14,
            EdgePadding = 24
        };

        popup.Closed += () => Report(DialogResult.Cancel);
        Application.Current?.ShowPopup(popup);
    }
}

internal static class ButtonExtensions
{
    public static Button WithClick(this Button button, Action action)
    {
        button.Click += action;
        return button;
    }
}
