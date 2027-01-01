using SkiaSharp;
using Vibrant.UI;

namespace VibrantbitLauncher;

/// <summary>
/// 安装向导顶部的横向步骤条：圆圈序号 + 步骤名 + 连线。
///
/// <para>
/// 已走过的步骤画成强调色细圈 + 勾，当前步骤是实心强调色圆圈，还没到的步骤是灰圈。
/// 点已到达过的步骤会通过 <see cref="StepSelected"/> 通知页面回跳（页面自己决定哪些步能回）。
/// 步骤少、只在切步时重绘，所以文字排版不缓存、当场算。
/// </para>
/// </summary>
public sealed class InstallStepBar : Element
{
    private const double Circle = 26;
    private const double CircleGap = 8;
    private const double LinkWidth = 46;
    private const double LabelSize = 14;

    private readonly string[] _labels;
    private readonly double[] _labelWidths;
    private readonly double[] _centers;
    private readonly double[] _labelX;

    private bool _metricsReady;

    public InstallStepBar(string[] labels)
    {
        _labels = labels;
        _labelWidths = new double[labels.Length];
        _centers = new double[labels.Length];
        _labelX = new double[labels.Length];

        Height = Circle + 2;
        IsInteractive = true;
        Cursor = CursorKind.Hand;
    }

    private int _step;

    /// <summary>当前停在第几步（0 起），写入即重绘。</summary>
    public int Step
    {
        get => _step;
        set
        {
            if (_step == value)
                return;

            _step = value;
            InvalidateRender();
        }
    }

    public event Action<int>? StepSelected;

    private double TotalWidth => _labelX.Length == 0
        ? 0
        : _labelX[^1] + _labelWidths[^1];

    private void EnsureMetrics()
    {
        if (_metricsReady)
            return;

        _metricsReady = true;
        var x = 0.0;
        for (var i = 0; i < _labels.Length; i++)
        {
            var width = TextLayout.Build(_labels[i], LabelSize, false, 0, TextWrap.NoWrap).Width;
            _centers[i] = x + Circle / 2;
            _labelX[i] = x + Circle + CircleGap;
            _labelWidths[i] = width;
            x += Circle + CircleGap + width + (i < _labels.Length - 1 ? LinkWidth : 0);
        }
    }

    protected override Size MeasureCore(Size available)
    {
        EnsureMetrics();
        return new Size(TotalWidth, Height);
    }

    protected override void RenderCore(RenderContext ctx)
    {
        EnsureMetrics();
        var theme = Theme.Current;
        var cy = Bounds.Height / 2;
        var r = Circle / 2 - 1;

        // 连线：走过的段用强调色，没走到的用灰线
        for (var i = 0; i < _centers.Length - 1; i++)
        {
            var from = new Point(_centers[i] + r + 7, cy);
            var to = new Point(_centers[i + 1] - r - 7, cy);
            ctx.StrokeLine(from, to, i < Step ? theme.Accent.Fade(0.55) : theme.HairlineStrong, 1.5);
        }

        for (var i = 0; i < _centers.Length; i++)
        {
            var cx = _centers[i];
            var center = new Point(cx, cy);
            var done = i < Step;
            var current = i == Step;

            if (done)
            {
                ctx.FillCircle(center, r, theme.Accent.Fade(0.14));
                ctx.StrokeRoundRect(
                    new Rect(cx - r, cy - r, r * 2, r * 2),
                    r,
                    theme.Accent,
                    1.5);
                Icon.DrawStatic(ctx, IconPaths.Check,
                    new Rect(cx - 6.5, cy - 6.5, 13, 13), theme.Accent, 2.2);
            }
            else if (current)
            {
                ctx.FillCircle(center, r, theme.Accent);
                var num = TextLayout.Build((i + 1).ToString(), 13, true, 0, TextWrap.NoWrap);
                num.Draw(ctx, Math.Round(cx - num.Width / 2), Math.Round(cy - num.Height / 2), theme.OnAccent);
            }
            else
            {
                ctx.FillCircle(center, r, theme.Surface);
                ctx.StrokeRoundRect(
                    new Rect(cx - r, cy - r, r * 2, r * 2),
                    r,
                    theme.HairlineStrong,
                    1.5);
                var num = TextLayout.Build((i + 1).ToString(), 13, false, 0, TextWrap.NoWrap);
                num.Draw(ctx, Math.Round(cx - num.Width / 2), Math.Round(cy - num.Height / 2), theme.TextTertiary);
            }

            var label = TextLayout.Build(_labels[i], LabelSize, current, 0, TextWrap.NoWrap);
            label.Draw(ctx, _labelX[i], Math.Round(cy - label.Height / 2),
                done || current ? theme.TextPrimary : theme.TextTertiary);
        }
    }

    protected override void OnPointerReleased(PointerEventArgs e)
    {
        if (!e.IsLeftButton)
            return;

        EnsureMetrics();
        for (var i = 0; i < _labels.Length; i++)
        {
            var left = _labelX[i] - Circle - CircleGap;
            var right = _labelX[i] + _labelWidths[i] + 8;
            if (e.Position.X < left || e.Position.X > right)
                continue;

            StepSelected?.Invoke(i);
            return;
        }
    }
}

/// <summary>
/// 加载器选择卡片：图标 + 标题 + 一行说明 + 右侧版本数 / 选中勾。
///
/// <para>
/// 加载器是单选，所以卡片自带选中态（强调色描边 + 强调色图标 + 右上角勾选圈）；
/// 不可用的加载器整张压灰且不响应点击（由页面通过 <see cref="SetEnabled"/> 控制）。
/// 悬停底色用插值过渡，跟按钮保持同一节奏。
/// </para>
/// </summary>
public sealed class LoaderCard : Element
{
    private const double IconTile = 40;
    private const double PadH = 14;
    private const double CheckRadius = 9;

    private string _title;
    private string _subtitle;
    private string _iconData;
    private string _badge = string.Empty;
    private bool _selected;
    private bool _hovered;
    private double _hover;

    private string _layoutKey = string.Empty;
    private TextLayout? _titleLayout;
    private TextLayout? _subLayout;
    private TextLayout? _badgeLayout;
    private readonly SKImage? _logo;

    /// <param name="iconData">线稿图标（没传 <paramref name="logoPath"/> 时用）。</param>
    /// <param name="logoPath">品牌图标的资源路径（如 Assets/Loaders/forge.png）；传了就用它代替线稿图标。</param>
    public LoaderCard(string title, string subtitle, string iconData, string? logoPath = null)
    {
        _title = title;
        _subtitle = subtitle;
        _iconData = iconData;
        _logo = LoadLogo(logoPath);

        Height = 72;
        IsInteractive = true;
        Cursor = CursorKind.Hand;
    }

    private static SKImage? LoadLogo(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return null;

        try
        {
            using var stream = EmbeddedAssets.Open(path);
            if (stream is null)
                return null;

            using var bmp = SKBitmap.Decode(stream);
            return bmp is null ? null : SKImage.FromBitmap(bmp);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public string Title
    {
        get => _title;
        set
        {
            if (_title == value)
                return;

            _title = value;
            _layoutKey = string.Empty;
            InvalidateMeasure();
            InvalidateRender();
        }
    }

    public string Subtitle
    {
        get => _subtitle;
        set
        {
            if (_subtitle == value)
                return;

            _subtitle = value;
            _layoutKey = string.Empty;
            InvalidateRender();
        }
    }

    public string IconData
    {
        get => _iconData;
        set
        {
            if (_iconData == value)
                return;

            _iconData = value;
            InvalidateRender();
        }
    }

    /// <summary>右上角的小字（版本数等）。选中时让位给勾选圈，不画。</summary>
    public string Badge
    {
        get => _badge;
        set
        {
            if (_badge == value)
                return;

            _badge = value ?? string.Empty;
            _layoutKey = string.Empty;
            InvalidateRender();
        }
    }

    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value)
                return;

            _selected = value;
            InvalidateRender();
        }
    }

    public event Action? Click;

    /// <summary>启用状态写入后要重绘（基类的 IsEnabled 是自动属性，不会自己刷新画面）。</summary>
    public void SetEnabled(bool value)
    {
        IsEnabled = value;
        Cursor = value ? CursorKind.Hand : CursorKind.Arrow;
        if (!value)
        {
            _hovered = false;
            _hover = 0;
        }

        InvalidateRender();
    }

    protected override Size MeasureCore(Size available)
    {
        var width = double.IsInfinity(available.Width) ? 220 : available.Width;
        return new Size(width, Height);
    }

    public override bool Tick(double dt)
    {
        var target = _hovered && IsEnabled ? 1 : 0;
        if (!Anim.Approach(ref _hover, target, dt, 18))
            return false;

        InvalidateRender();
        return true;
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        if (!IsEnabled)
            return;

        _hovered = true;
        RequestFrame();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _hovered = false;
        RequestFrame();
    }

    protected override void OnPointerReleased(PointerEventArgs e)
    {
        if (!e.IsLeftButton || !IsEnabled)
            return;

        if (new Rect(0, 0, Bounds.Width, Bounds.Height).Contains(e.Position))
            Click?.Invoke();
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var w = Bounds.Width;
        var h = Bounds.Height;
        var rect = new Rect(0, 0, w, h);
        const double radius = 12;
        var enabled = IsEnabled;

        // 底：白卡；悬停渐变叠一层浅灰；选中再叠一层强调色调
        ctx.FillRoundRect(rect, radius, theme.Surface);
        if (enabled && _hover > 0.01)
            ctx.FillRoundRect(rect, radius, theme.Sunken.Fade(_hover * 0.9));
        if (_selected)
            ctx.FillRoundRect(rect, radius, theme.AccentSubtle);

        if (_selected)
            ctx.StrokeRoundRect(new Rect(1, 1, Math.Max(0, w - 2), Math.Max(0, h - 2)), radius - 1, theme.Accent, 2);
        else
            ctx.StrokeRoundRect(new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)), radius,
                theme.Hairline.Blend(theme.HairlineStrong, _hover), 1);

        // 左侧图标块
        var tile = Math.Min(IconTile, Math.Max(24, h - 16));
        var tileY = (h - tile) / 2;
        var tileRect = new Rect(PadH, tileY, tile, tile);
        var tileBg = _selected ? theme.Accent.Fade(0.12) : theme.Sunken;
        ctx.FillRoundRect(tileRect, 10, tileBg);

        var iconSize = Math.Round(tile * 0.52);
        if (_logo is not null)
        {
            // 品牌图标是现成的方形图，画成一块圆角图标贴在图标块正中（禁用时整块压淡）
            var logoTile = Math.Round(tile - 8);
            var logoRect = new Rect(
                tileRect.X + (tile - logoTile) / 2,
                tileRect.Y + (tile - logoTile) / 2,
                logoTile,
                logoTile);
            if (!enabled)
                ctx.PushOpacity(0.38);
            ctx.PushClipRound(logoRect, 7);
            ctx.DrawImageUniform(_logo, logoRect);
            ctx.Pop();
            if (!enabled)
                ctx.Pop();
        }
        else
        {
            var iconColor = !enabled ? theme.TextDisabled : _selected ? theme.Accent : theme.TextSecondary;
            Icon.DrawStatic(ctx, _iconData,
                new Rect(tileRect.X + (tile - iconSize) / 2, tileRect.Y + (tile - iconSize) / 2, iconSize, iconSize),
                iconColor, 1.6);
        }

        // 布局按当前宽度 / 选中态 / 角标重算（缓存键变了才重建）
        EnsureLayouts(w);

        // 右侧预留：选中放勾选圈，否则放版本数小字
        var reserve = _selected
            ? CheckRadius * 2 + 4
            : _badgeLayout is not null ? _badgeLayout.Width + 10 : 0;

        var tx = PadH + tile + 12;
        if (w - tx - PadH - reserve >= 12 && _titleLayout is not null && _subLayout is not null)
        {
            var totalH = _titleLayout.Height + 2 + _subLayout.Height;
            var ty = Math.Round((h - totalH) / 2);
            _titleLayout.Draw(ctx, tx, ty, enabled ? theme.TextPrimary : theme.TextDisabled);
            _subLayout.Draw(ctx, tx, ty + _titleLayout.Height + 2, enabled ? theme.TextSecondary : theme.TextDisabled);
        }

        if (_selected)
        {
            var cx = w - PadH - CheckRadius;
            var cy = h / 2;
            ctx.FillCircle(new Point(cx, cy), CheckRadius, enabled ? theme.Accent : theme.TextDisabled);
            Icon.DrawStatic(ctx, IconPaths.Check,
                new Rect(cx - 5.5, cy - 5.5, 11, 11), theme.OnAccent, 2);
        }
        else if (_badgeLayout is not null)
        {
            _badgeLayout.Draw(ctx, Math.Round(w - PadH - _badgeLayout.Width),
                Math.Round((h - _badgeLayout.Height) / 2),
                enabled ? theme.TextTertiary : theme.TextDisabled);
        }
    }

    private void EnsureLayouts(double width)
    {
        var key = $"{_title}\u0001{_subtitle}\u0001{_badge}\u0001{_selected}\u0001{width:0.##}";
        if (_layoutKey == key && _titleLayout is not null && _subLayout is not null)
            return;

        _layoutKey = key;

        // 先量右侧角标，正文宽度才能扣掉它
        _badgeLayout = !_selected && _badge.Length > 0
            ? TextLayout.Build(_badge, 12, false, 0, TextWrap.NoWrap)
            : null;

        var reserve = _selected
            ? CheckRadius * 2 + 4
            : _badgeLayout is not null ? _badgeLayout.Width + 10 : 0;
        var tile = Math.Min(IconTile, Math.Max(24, Height - 16));
        var tx = PadH + tile + 12;
        var textW = Math.Max(0, width - tx - PadH - reserve);

        _titleLayout = TextLayout.Build(_title, 14, true, textW, TextWrap.NoWrap, 1, true);
        _subLayout = TextLayout.Build(_subtitle, 12, false, textW, TextWrap.NoWrap, 1, true);
    }
}

/// <summary>切步骤时的水平滑入：向前从右进，返回从左进；只动绘制偏移，不挤布局。</summary>
public sealed class RevealFx : Element
{
    private const double Duration = 0.24;
    private const double Offset = 24;

    private Element? _target;
    private double _elapsed = -1;
    private int _dir = 1;

    public RevealFx() => HitTestMode = HitTestMode.None;

    public void Play(Element target, int dir)
    {
        Land();
        if (Motion.Instant || !Motion.AnimationEnabled)
            return;

        _target = target;
        _dir = dir;
        _elapsed = 0;
        target.Opacity = 0;
        target.RenderOffset = new Point(Motion.MovementEnabled ? dir * Offset : 0, 0);
        RequestFrame();
    }

    public void Land()
    {
        if (_target is { } target)
        {
            target.Opacity = 1;
            target.RenderOffset = new Point(0, 0);
        }

        _target = null;
        _elapsed = -1;
    }

    public override bool Tick(double dt)
    {
        if (_elapsed < 0 || _target is null)
            return false;

        _elapsed += Math.Min(dt, 0.05) * Motion.SpeedFactor;
        var p = Math.Clamp(_elapsed / Duration, 0, 1);
        var eased = 1 - Math.Pow(1 - p, 3);
        _target.Opacity = eased;
        _target.RenderOffset = new Point(Motion.MovementEnabled ? (1 - eased) * _dir * Offset : 0, 0);

        if (p < 1)
            return true;

        Land();
        return false;
    }
}
