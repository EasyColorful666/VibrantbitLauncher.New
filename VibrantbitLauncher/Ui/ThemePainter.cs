namespace VibrantbitLauncher;

/// <summary>
/// 把原版 <c>Styles/Controls.axaml</c> 里的语义类刷到元素上。
///
/// <para>
/// 框架没有样式选择器，页面 XAML 里只写结构与 <c>Classes</c>（group / hero / caption …），
/// 具体的字号、颜色、圆角、内边距由这里按当前主题给。
/// 类名与语义和 Avalonia 版保持一一对应，所以页面标记可以几乎原样搬过来。
/// </para>
///
/// <para>
/// 顺序很重要：先按 class 套通用外观，最后才让显式写死的值留下来 ——
/// 页面代码偶尔会在建好之后再改某个元素的属性，那种改动发生在 Apply 之后，不会被覆盖。
/// </para>
/// </summary>
public static class ThemePainter
{
    public static void Apply(Element root)
    {
        var theme = Theme.Current;
        Paint(root, theme);

        foreach (var child in root.TraverseChildrenPublic())
            Apply(child);
    }

    private static void Paint(Element element, Theme theme)
    {
        switch (element)
        {
            case TextBlock text:
                PaintText(text, theme);
                break;

            case Button button:
                PaintButton(button, theme);
                break;

            case Chip chip:
                chip.Background = theme.Sunken;
                chip.BorderBrush = null;
                break;

            case Border border:
                PaintBorder(border, theme);
                break;

            case IconView icon:
                icon.Foreground = icon.HasClass("onAccent") ? theme.OnAccent
                    : icon.HasClass("accent") ? theme.Accent
                    : icon.HasClass("danger") ? theme.Danger
                    : icon.HasClass("warning") ? theme.Warning
                    : icon.HasClass("success") ? theme.Success
                    : icon.HasClass("tertiary") ? theme.TextTertiary
                    : icon.HasClass("primary") ? theme.TextPrimary
                    : theme.TextSecondary;
                break;

            case Separator separator:
                separator.Brush ??= theme.Hairline;
                break;

            case NavItem nav:
                nav.InvalidateRender();
                break;

            case ProgressBar bar:
                bar.Foreground ??= theme.Accent;
                break;
        }

        // 页面边距：原版靠 Grid 的 .page 类给 padding，这里同一套值。
        if (element.HasClass("page"))
            element.Margin = theme.PagePadding;
    }

    //  ==================== 文本  ====================

    private static void PaintText(TextBlock text, Theme theme)
    {
        // 尺寸 / 字重 / 颜色三者一起定，对应原版 Controls.axaml 的九种文本类。
        if (text.HasClass("display"))
        {
            text.FontSize = theme.FontDisplay;
            text.Bold = true;
            text.Foreground = theme.TextPrimary;
        }
        else if (text.HasClass("number"))
        {
            text.FontSize = theme.FontDisplay;
            text.Bold = true;
            text.Foreground = theme.TextPrimary;
        }
        else if (text.HasClass("value"))
        {
            text.FontSize = theme.FontTitle;
            text.Bold = true;
            text.Foreground = theme.TextPrimary;
        }
        else if (text.HasClass("title"))
        {
            text.FontSize = theme.FontTitle;
            text.Bold = true;
            text.Foreground = theme.TextPrimary;
        }
        else if (text.HasClass("sectionTitle"))
        {
            text.FontSize = theme.FontSection;
            text.Bold = true;
            text.Foreground = theme.TextPrimary;
        }
        else if (text.HasClass("subtitle"))
        {
            text.FontSize = theme.FontSubtitle;
            text.Foreground = theme.TextPrimary;
        }
        else if (text.HasClass("body"))
        {
            text.FontSize = theme.FontBody;
            text.Foreground = theme.TextPrimary;
        }
        else if (text.HasClass("secondary"))
        {
            text.FontSize = theme.FontBody;
            text.Foreground = theme.TextSecondary;
        }
        else if (text.HasClass("caption"))
        {
            text.FontSize = theme.FontCaption;
            text.Foreground = theme.TextSecondary;
        }
        else if (text.HasClass("eyebrow"))
        {
            text.FontSize = theme.FontCaption;
            text.Bold = true;
            text.Foreground = theme.TextTertiary;
        }
        else
        {
            // 只有颜色类时不动字号，保留 XAML / 代码给的尺寸。
            if (text.FontSize <= 0)
                text.FontSize = theme.FontBody;
        }

        if (text.HasClass("onAccent"))
            text.Foreground = theme.OnAccent;
        else if (text.HasClass("tertiary"))
            text.Foreground = theme.TextTertiary;
        else if (text.HasClass("muted"))
            text.Foreground = theme.TextSecondary;
        else if (text.HasClass("accent"))
            text.Foreground = theme.Accent;
        else if (text.HasClass("danger"))
            text.Foreground = theme.Danger;
        else if (text.HasClass("success"))
            text.Foreground = theme.Success;
        else if (text.HasClass("warning"))
            text.Foreground = theme.Warning;
        else if (text.HasClass("primary") && text.Foreground is null)
            text.Foreground = theme.TextPrimary;

        // 默认色：没有任何颜色类时按主文字色，避免继承到上一次主题的旧色。
        text.Foreground ??= theme.TextPrimary;
    }

    //  ==================== 按钮  ====================

    private static void PaintButton(Button button, Theme theme)
    {
        button.Kind = button.HasClass("danger") ? ButtonKind.Danger
            : button.HasClass("primary") || button.HasClass("accent") || button.HasClass("launch")
                ? ButtonKind.Primary
            : button.HasClass("subtle") || button.HasClass("ghost") ? ButtonKind.Subtle
            : ButtonKind.Standard;

        // 启动按钮是页面上唯一的"主角按钮"：52 高、够宽、带颗图标。
        if (button.HasClass("launch"))
        {
            button.MinHeight = 52;
            button.MinWidth = 176;
            button.FontSize = theme.FontSubtitle;
            button.Bold = true;
            button.CornerRadius = theme.RadiusM;
            button.Padding = new Thickness(20, 0);
            button.IconSize = 18;
        }

        // 空状态磁贴：左对齐三行（图标 / 标题 / 说明），高度靠内容撑。
        if (button.HasClass("tile"))
        {
            button.MinHeight = 98;
            button.Padding = new Thickness(16, 13);
            button.CornerRadius = theme.RadiusM;
        }
    }

    //  ==================== 容器  ====================

    private static void PaintBorder(Border border, Theme theme)
    {
        if (border.HasClass("card"))
        {
            Fill(border, theme.Surface, theme.Hairline, theme.RadiusM);
            return;
        }

        // 分组卡：一卡多行，内边距比普通卡片大一点
        if (border.HasClass("group"))
        {
            Fill(border, theme.Surface, theme.Hairline, theme.RadiusL);
            if (border.Padding.Horizontal == 0 && border.Padding.Vertical == 0)
                border.Padding = new Thickness(20, 18);
            return;
        }

        // 主视觉面板：比卡片略暖的底，视线钉在这里
        if (border.HasClass("hero"))
        {
            Fill(border, theme.CanvasSubtle, theme.Hairline, theme.RadiusL);
            if (border.Padding.Horizontal == 0 && border.Padding.Vertical == 0)
                border.Padding = new Thickness(24, 22);
            return;
        }

        // 浮层 / 通知条：整窗最厚的一块玻璃，背后是页面内容，磨砂才立得起来
        if (border.HasClass("glass"))
        {
            border.Material = GlassSpec.Floating(0.62, theme.RadiusL) with { Shadow = 0 };
            border.BorderBrush = theme.Hairline;
            border.BorderThickness = new Thickness(1);
            return;
        }

        if (border.HasClass("soft"))
        {
            Fill(border, theme.CardSoft, theme.Hairline, theme.RadiusS);
            return;
        }

        if (border.HasClass("sunken"))
        {
            border.Background = theme.Sunken;
            if (border.CornerRadius <= 0)
                border.CornerRadius = theme.RadiusM;
            return;
        }

        // 元信息小胶囊
        if (border.HasClass("chip"))
        {
            border.Background = theme.Sunken;
            border.BorderBrush = null;
            border.CornerRadius = theme.RadiusPill;
            if (border.Padding.Horizontal == 0 && border.Padding.Vertical == 0)
                border.Padding = new Thickness(8, 3);
            return;
        }

        // 1px 分隔线
        if (border.HasClass("hr") || border.HasClass("divider"))
        {
            border.Background = theme.Hairline;
            border.Height = 1;
            return;
        }

        if (border.HasClass("rail"))
        {
            // 标题栏 / 侧栏：整窗唯一的"液态磨砂"底。
            // 染色压得很轻（0.34）—— 压重了就退回成一块白板，壁纸的颜色透不出来，玻璃感全无。
            // 圆角交给元素自己（侧栏是直角，页内的导航轨是 12）。
            border.Material = GlassSpec.Panel(0.45, border.CornerRadius);

            // 染色层比纸面暗一点点、冷一点点：白纸上的玻璃只能靠这点色差和上亮下暗的
            // 渐变读出来，纯白染色铺在白纸上是完全看不见的。
            border.Background = theme.Rail.Blend(theme.TextSecondary, 0.05).WithAlpha(200);

            // 投影要能溢出边界才像"浮在纸上的一块玻璃"；侧栏和标题栏里没有会溢出的子元素，
            // 关掉裁剪不影响内容。
            border.ClipToBounds = false;
            return;
        }

        // 页内玻璃卡片：一块平放在纸上的磨砂料（设置页左栏的搜索 + 分类）。
        // 与 rail 的区别只在于它是"独立的一件东西"：四周都有边，要有圆角、要有投影，
        // 而 rail 是贴着窗口边缘的整条带子。
        if (border.HasClass("glassCard"))
        {
            var radius = border.CornerRadius > 0 ? border.CornerRadius : theme.RadiusL;
            border.CornerRadius = radius;
            border.Material = GlassSpec.Card(0.55, radius);

            // 卡片底色也是"比纸暗一点、冷一点"：白纸 + 白卡片 = 什么都没有。
            border.Background = theme.SurfaceAlt.Blend(theme.TextSecondary, 0.045).WithAlpha(206);
            border.BorderBrush = null;
            border.BorderThickness = default;
            border.ClipToBounds = false;
            return;
        }

        if (border.HasClass("accent-soft"))
        {
            border.Background = theme.AccentSubtle;
            if (border.CornerRadius <= 0)
                border.CornerRadius = theme.RadiusS;
            return;
        }

        if (border.HasClass("danger-soft"))
        {
            border.Background = theme.DangerSubtle;
            if (border.CornerRadius <= 0)
                border.CornerRadius = theme.RadiusS;
            return;
        }

        // 提示条：还没到"出错"的程度，用暖色而不是危险红
        if (border.HasClass("warn-soft"))
        {
            border.Background = theme.Warning.Fade(0.12);
            if (border.CornerRadius <= 0)
                border.CornerRadius = theme.RadiusM;
            return;
        }

        // 成功条：已经就绪 / 可以照着做的那种说明
        if (border.HasClass("success-soft"))
        {
            border.Background = theme.Success.Fade(0.12);
            if (border.CornerRadius <= 0)
                border.CornerRadius = theme.RadiusM;
            return;
        }

        // 强调色短横
        if (border.HasClass("accentRule"))
        {
            border.Background = theme.Accent;
            border.Width = 20;
            border.Height = 3;
            border.CornerRadius = theme.RadiusPill;
        }
    }

    private static void Fill(Border border, Color background, Color borderBrush, double radius)
    {
        border.Background = background;
        border.BorderBrush = borderBrush;
        border.BorderThickness = new Thickness(1);
        if (border.CornerRadius <= 0)
            border.CornerRadius = radius;
    }
}
