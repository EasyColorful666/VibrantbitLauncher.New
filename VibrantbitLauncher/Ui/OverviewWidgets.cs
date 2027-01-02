using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using SkiaSharp;
using Vibrant.UI;

namespace VibrantbitLauncher;

/// <summary>
/// 资源概览页顶部的横幅：封面大图 + 底部渐暗 + 左下图标 / 标题 / 作者与下载量。
///
/// <para>
/// 纯展示元素，不接收指针（<see cref="HitTestMode.None"/>）—— 收藏 / 分享 / 下载按钮是
/// 压在它上面的真按钮，不能被横幅抢走命中。
/// </para>
/// </summary>
public sealed class OverviewBanner : Element
{
    private const double Radius = 16;
    private const double TileSize = 64;

    private string _title = string.Empty;
    private string _meta = string.Empty;
    private string _coverUrl = string.Empty;
    private string _iconUrl = string.Empty;

    private SKImage? _cover;
    private SKImage? _icon;

    private TextLayout? _titleLayout;
    private TextLayout? _metaLayout;
    private string _layoutKey = string.Empty;

    public OverviewBanner()
    {
        HitTestMode = HitTestMode.None;
    }

    public void SetData(string title, string meta, string coverUrl, string iconUrl)
    {
        _title = title ?? string.Empty;
        _meta = meta ?? string.Empty;
        _coverUrl = coverUrl ?? string.Empty;
        _iconUrl = iconUrl ?? string.Empty;
        _cover = CoverImages.Peek(_coverUrl, CoverImages.Kind.Banner);
        _icon = CoverImages.Peek(_iconUrl, CoverImages.Kind.Icon);
        _layoutKey = string.Empty;
        _titleLayout = null;
        _metaLayout = null;

        if (!string.IsNullOrWhiteSpace(_coverUrl))
        {
            var url = _coverUrl;
            CoverImages.Request(url, CoverImages.Kind.Banner, () =>
            {
                if (!string.Equals(_coverUrl, url, StringComparison.Ordinal))
                    return;

                _cover = CoverImages.Peek(url, CoverImages.Kind.Banner);
                InvalidateRender();
            });
        }

        if (!string.IsNullOrWhiteSpace(_iconUrl))
        {
            var url = _iconUrl;
            CoverImages.Request(url, CoverImages.Kind.Icon, () =>
            {
                if (!string.Equals(_iconUrl, url, StringComparison.Ordinal))
                    return;

                _icon = CoverImages.Peek(url, CoverImages.Kind.Icon);
                InvalidateRender();
            });
        }

        InvalidateMeasure();
        InvalidateRender();
    }

    /// <summary>补齐作者名后只更新元信息行（标题与封面不动）。</summary>
    public void SetMeta(string meta)
    {
        var next = meta ?? string.Empty;
        if (_meta == next)
            return;

        _meta = next;
        _layoutKey = string.Empty;
        InvalidateRender();
    }

    private void EnsureLayouts(double width)
    {
        var key = $"{_title}\u0001{_meta}\u0001{width:0.##}";
        if (_titleLayout is not null && _metaLayout is not null && _layoutKey == key)
            return;

        _layoutKey = key;
        var textX = 20 + TileSize + 14;
        var textW = Math.Max(80, width - textX - 220);
        _titleLayout = TextLayout.Build(_title, 24, true, textW, TextWrap.NoWrap, 1, true);
        _metaLayout = TextLayout.Build(_meta, 13, false, textW, TextWrap.NoWrap, 1, true);
    }

    protected override Size MeasureCore(Size available)
    {
        var width = double.IsInfinity(available.Width) ? 700 : available.Width;
        EnsureLayouts(width);
        return new Size(width, Height);
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= 0)
            return;

        EnsureLayouts(w);
        var rect = new Rect(0, 0, w, h);
        var fallback = DiscoverPalette.For(_title);

        ctx.FillRoundRect(rect, Radius, fallback);

        if (_cover is not null)
        {
            ctx.PushClipRound(rect, Radius);
            ctx.DrawImageUniform(_cover, rect, crop: true);
            ctx.Pop();
        }
        else
        {
            // 没有画廊图的项目（比如 Fabric API 只传了图标）：用项目取色铺一块斜向渐变，
            // 比纯色底更有层次，也能托住左下角的白字。
            ctx.PushClipRound(rect, Radius);
            DrawFallbackGradient(ctx, rect, fallback);
            ctx.Pop();
        }

        // 底部压暗：白色图标 / 标题在任何亮色封面上都读得清
        ctx.PushClipRound(rect, Radius);
        DrawScrim(ctx, rect);
        ctx.Pop();

        // 左下角图标块
        var tile = new Rect(20, h - 20 - TileSize, TileSize, TileSize);
        ctx.FillRoundRect(tile, 14, Color.FromArgb(238, 255, 255, 255));
        if (_icon is not null)
        {
            var inner = tile.Deflate(6);
            ctx.PushClipRound(inner, 10);
            ctx.DrawImageUniform(_icon, inner, crop: true);
            ctx.Pop();
        }
        else
        {
            var letter = string.IsNullOrEmpty(_title) ? "?" : _title[..1].ToUpperInvariant();
            var layout = TextLayout.Build(letter, 28, true, 0, TextWrap.NoWrap);
            var color = fallback.Blend(Color.FromRgb(0, 0, 0), 0.3);
            layout.Draw(
                ctx,
                Math.Round(tile.X + (tile.Width - layout.Width) / 2),
                Math.Round(tile.Y + (tile.Height - layout.Height) / 2),
                color);
        }

        if (_titleLayout is not null && _metaLayout is not null)
        {
            var textX = 20 + TileSize + 14;
            var metaY = h - 22 - _metaLayout.Height;
            var titleY = metaY - 4 - _titleLayout.Height;
            _titleLayout.Draw(ctx, textX, titleY, Color.FromRgb(255, 255, 255));
            _metaLayout.Draw(ctx, textX, metaY, Color.FromArgb(226, 255, 255, 255));
        }

        ctx.StrokeRoundRect(rect.Deflate(0.5), Radius, Color.FromArgb(38, 255, 255, 255), 1);
    }

    private static void DrawFallbackGradient(RenderContext ctx, Rect rect, Color baseColor)
    {
        var light = baseColor.Blend(Color.FromRgb(255, 255, 255), 0.18);
        var deep = baseColor.Blend(Color.FromRgb(0, 0, 0), 0.52);

        using var paint = new SKPaint { IsAntialias = true };
        using var shader = SKShader.CreateLinearGradient(
            new SKPoint((float)rect.X, (float)rect.Y),
            new SKPoint((float)rect.Right, (float)rect.Bottom),
            new[]
            {
                new SKColor(light.R, light.G, light.B, 255),
                new SKColor(deep.R, deep.G, deep.B, 255)
            },
            null,
            SKShaderTileMode.Clamp);
        paint.Shader = shader;
        ctx.Canvas.DrawRect(
            new SKRect((float)rect.X, (float)rect.Y, (float)rect.Right, (float)rect.Bottom),
            paint);
    }

    private static void DrawScrim(RenderContext ctx, Rect rect)
    {
        var top = (float)(rect.Y + rect.Height * 0.18);
        var bottom = (float)rect.Bottom;
        if (bottom <= top)
            return;

        using var paint = new SKPaint { IsAntialias = true };
        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(0, top),
            new SKPoint(0, bottom),
            new[] { new SKColor(0, 0, 0, 0), new SKColor(0, 0, 0, 230) },
            null,
            SKShaderTileMode.Clamp);
        paint.Shader = shader;
        ctx.Canvas.DrawRect(
            new SKRect((float)rect.X, (float)rect.Y, (float)rect.Right, (float)rect.Bottom),
            paint);
    }
}

/// <summary>文字标签页签：「简介」「图库 N」 —— 选中项加粗 + 底部强调色指示条，悬停稍微提亮。</summary>
public sealed class PillTabs : Element
{
    private string[] _labels = Array.Empty<string>();
    private TextLayout[] _bold = Array.Empty<TextLayout>();
    private TextLayout[] _normal = Array.Empty<TextLayout>();
    private double[] _x = Array.Empty<double>();
    private double[] _hover = Array.Empty<double>();

    private int _selected;
    private int _hoverIndex = -1;

    public event Action<int>? SelectedChanged;

    public PillTabs()
    {
        Height = 36;
        IsInteractive = true;
        Cursor = CursorKind.Hand;
    }

    public int SelectedIndex
    {
        get => _selected;
        set
        {
            var clamped = _labels.Length == 0 ? 0 : Math.Clamp(value, 0, _labels.Length - 1);
            if (_selected == clamped)
                return;

            _selected = clamped;
            InvalidateRender();
        }
    }

    public void SetLabels(params string[] labels)
    {
        _labels = labels ?? Array.Empty<string>();
        _bold = new TextLayout[_labels.Length];
        _normal = new TextLayout[_labels.Length];
        _x = new double[_labels.Length];
        _hover = new double[_labels.Length];
        _hoverIndex = -1;
        _selected = _labels.Length == 0 ? 0 : Math.Clamp(_selected, 0, _labels.Length - 1);

        double x = 0;
        for (var i = 0; i < _labels.Length; i++)
        {
            var text = TextTranslate.Apply(_labels[i]);
            _bold[i] = TextLayout.Build(text, 15, true, 0, TextWrap.NoWrap);
            _normal[i] = TextLayout.Build(text, 15, false, 0, TextWrap.NoWrap);
            _x[i] = x;
            x += _bold[i].Width + 28;
        }

        InvalidateMeasure();
        InvalidateRender();
    }

    protected override Size MeasureCore(Size available)
    {
        var width = _x.Length == 0 ? 0 : _x[^1] + _bold[^1].Width;
        return new Size(width, Height);
    }

    public override bool Tick(double dt)
    {
        var alive = false;
        for (var i = 0; i < _hover.Length; i++)
        {
            var target = i == _hoverIndex && i != _selected ? 1 : 0;
            if (Anim.Approach(ref _hover[i], target, dt, 16))
                alive = true;
        }

        if (alive)
            InvalidateRender();

        return alive;
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var h = Bounds.Height;

        for (var i = 0; i < _bold.Length; i++)
        {
            var selected = i == _selected;
            var layout = selected ? _bold[i] : _normal[i];
            var y = Math.Round((h - layout.Height) / 2) - 2;
            var color = selected
                ? theme.TextPrimary
                : theme.TextSecondary.Blend(theme.TextPrimary, _hover[i] * 0.8);

            layout.Draw(ctx, _x[i], y, color);

            if (selected)
                ctx.FillRoundRect(new Rect(_x[i], h - 6, layout.Width, 2.5), 1.5, theme.Accent);
        }
    }

    private int HitTab(Point p)
    {
        for (var i = 0; i < _bold.Length; i++)
        {
            var w = _bold[i].Width;
            if (p.X >= _x[i] - 6 && p.X <= _x[i] + w + 6)
                return i;
        }

        return -1;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var hit = HitTab(e.Position);
        if (hit == _hoverIndex)
            return;

        _hoverIndex = hit;
        RequestFrame();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _hoverIndex = -1;
        RequestFrame();
    }

    protected override void OnPointerReleased(PointerEventArgs e)
    {
        if (!e.IsLeftButton)
            return;

        var hit = HitTab(e.Position);
        if (hit < 0 || hit == _selected)
            return;

        _selected = hit;
        InvalidateRender();
        SelectedChanged?.Invoke(hit);
    }
}

/// <summary>
/// 轻量 Markdown 阅读视图（Modrinth 项目的 Body）。
///
/// <para>
/// 不做完整 Markdown：只把常见的结构排得像样 —— 标题、段落、列表、引用、代码块、
/// 分隔线、表格压平为等宽块；行内图片 / 链接 / 粗体 / 行内代码 / HTML 标签清理成纯文本。
/// 每行文字还是走 <see cref="TextLayout"/>（自带字体回退与中文断行），
/// 高度随可用宽度重算，放进 XAML 卡片或自建容器都能自适应。
/// </para>
/// </summary>
public sealed class MarkdownView : Element
{
    private enum MdKind
    {
        H1,
        H2,
        H3,
        Paragraph,
        Bullet,
        Quote,
        Code,
        Divider
    }

    private sealed class MdRow
    {
        public MdKind Kind;
        public double X;
        public double Y;
        public double IndentX;
        public TextLayout Layout = Empty!;
        public TextLayout? MarkerLayout;
    }

    private abstract record MdBlock;
    private sealed record MdHeading(int Level, string Text) : MdBlock;
    private sealed record MdParagraph(string Text) : MdBlock;
    private sealed record MdListItem(string Marker, string Text, int Indent) : MdBlock;
    private sealed record MdQuote(string Text) : MdBlock;
    private sealed record MdCode(string Text) : MdBlock;
    private sealed record MdDivider : MdBlock;

    private static readonly TextLayout Empty = TextLayout.Build(string.Empty, 10, false, 0, TextWrap.NoWrap);

    private static readonly Regex ImageRx = new(@"!\[([^\]]*)\]\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex LinkRx = new(@"\[([^\]]+)\]\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex RefLinkRx = new(@"\[([^\]]+)\]\[[^\]]*\]", RegexOptions.Compiled);
    private static readonly Regex CodeSpanRx = new(@"`([^`]*)`", RegexOptions.Compiled);
    private static readonly Regex EmphRx = new(@"(\*\*|__)(.+?)\1", RegexOptions.Compiled);
    private static readonly Regex BrRx = new(@"<br\s*/?>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex TagRx = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex SpacesRx = new(@"[ \t]{2,}", RegexOptions.Compiled);

    private readonly List<MdRow> _rows = new();
    private string _text = string.Empty;
    private string _layoutText = "\u0001";
    private double _layoutWidth = -1;
    private double _height;

    public MarkdownView()
    {
        HitTestMode = HitTestMode.None;
    }

    public string Text
    {
        get => _text;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(_text, next, StringComparison.Ordinal))
                return;

            _text = next;
            _layoutText = "\u0001";
            InvalidateMeasure();
            InvalidateRender();
        }
    }

    protected override Size MeasureCore(Size available)
    {
        var width = double.IsInfinity(available.Width) ? 640 : available.Width;
        EnsureLayout(width);
        return new Size(width, Math.Max(1, _height));
    }

    private void EnsureLayout(double width)
    {
        if (width <= 0)
            width = 640;

        if (Math.Abs(width - _layoutWidth) < 0.5 && string.Equals(_layoutText, _text, StringComparison.Ordinal))
            return;

        _layoutWidth = width;
        _layoutText = _text;
        _rows.Clear();

        var blocks = Parse(_text);
        if (blocks.Count == 0)
        {
            var empty = TextLayout.Build(TextTranslate.Apply("暂无简介"), 14, false, width, TextWrap.Wrap);
            _rows.Add(new MdRow { Kind = MdKind.Paragraph, X = 0, Y = 0, Layout = empty });
            _height = empty.Height;
            return;
        }

        double y = 0;
        var hasPrevious = false;

        foreach (var block in blocks)
        {
            switch (block)
            {
                case MdHeading heading:
                {
                    var (size, top, bottom) = heading.Level switch
                    {
                        1 => (19.0, 16.0, 8.0),
                        2 => (16.5, 14.0, 6.0),
                        _ => (14.5, 12.0, 4.0)
                    };

                    if (hasPrevious)
                        y += top;

                    var layout = TextLayout.Build(heading.Text, size, true, width, TextWrap.Wrap);
                    _rows.Add(new MdRow
                    {
                        Kind = heading.Level == 1 ? MdKind.H1 : heading.Level == 2 ? MdKind.H2 : MdKind.H3,
                        X = 0,
                        Y = y,
                        Layout = layout
                    });
                    y += layout.Height + bottom;
                    break;
                }

                case MdParagraph paragraph:
                {
                    var layout = TextLayout.Build(paragraph.Text, 14, false, width, TextWrap.Wrap);
                    _rows.Add(new MdRow { Kind = MdKind.Paragraph, X = 0, Y = y, Layout = layout });
                    y += layout.Height + 9;
                    break;
                }

                case MdListItem item:
                {
                    var indent = item.Indent * 18.0;
                    var markerLayout = TextLayout.Build(item.Marker, 14, false, 0, TextWrap.NoWrap);
                    var markerWidth = Math.Max(16, markerLayout.Width + 6);
                    var textX = indent + markerWidth;
                    var layout = TextLayout.Build(item.Text, 14, false, Math.Max(40, width - textX), TextWrap.Wrap);
                    _rows.Add(new MdRow
                    {
                        Kind = MdKind.Bullet,
                        X = textX,
                        Y = y,
                        IndentX = indent,
                        Layout = layout,
                        MarkerLayout = markerLayout
                    });
                    y += layout.Height + 4;
                    break;
                }

                case MdQuote quote:
                {
                    y += 4;
                    var layout = TextLayout.Build(quote.Text, 14, false, Math.Max(40, width - 16), TextWrap.Wrap);
                    _rows.Add(new MdRow { Kind = MdKind.Quote, X = 14, Y = y, Layout = layout });
                    y += layout.Height + 8;
                    break;
                }

                case MdCode code:
                {
                    y += 4;
                    var layout = TextLayout.Build(code.Text, 12.5, false, Math.Max(40, width - 24), TextWrap.Wrap);
                    _rows.Add(new MdRow { Kind = MdKind.Code, X = 12, Y = y + 8, Layout = layout });
                    y += layout.Height + 16 + 8;
                    break;
                }

                case MdDivider:
                {
                    y += 4;
                    _rows.Add(new MdRow { Kind = MdKind.Divider, X = 0, Y = y, Layout = Empty });
                    y += 12;
                    break;
                }
            }

            hasPrevious = true;
        }

        _height = y;
    }

    protected override void RenderCore(RenderContext ctx)
    {
        EnsureLayout(Bounds.Width);
        var theme = Theme.Current;

        foreach (var row in _rows)
        {
            switch (row.Kind)
            {
                case MdKind.Divider:
                    ctx.FillRect(new Rect(0, row.Y + 4, Bounds.Width, 1), theme.Hairline);
                    break;

                case MdKind.Quote:
                    ctx.FillRoundRect(
                        new Rect(0, row.Y + 1, 3, Math.Max(12, row.Layout.Height - 2)),
                        1.5,
                        theme.Accent.Fade(0.55));
                    row.Layout.Draw(ctx, row.X, row.Y, theme.TextSecondary);
                    break;

                case MdKind.Code:
                    ctx.FillRoundRect(
                        new Rect(0, row.Y - 8, Bounds.Width, row.Layout.Height + 16),
                        8,
                        theme.Sunken);
                    row.Layout.Draw(ctx, row.X, row.Y, theme.TextSecondary);
                    break;

                case MdKind.Bullet:
                    row.MarkerLayout?.Draw(ctx, row.IndentX + 2, row.Y, theme.TextTertiary);
                    row.Layout.Draw(ctx, row.X, row.Y, theme.TextPrimary);
                    break;

                default:
                    row.Layout.Draw(ctx, row.X, row.Y, theme.TextPrimary);
                    break;
            }
        }
    }

    // ==================== Markdown 解析 ====================

    private static List<MdBlock> Parse(string source)
    {
        var blocks = new List<MdBlock>();
        if (string.IsNullOrWhiteSpace(source))
            return blocks;

        var lines = source.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var paragraph = new List<string>();
        var i = 0;

        void FlushParagraph()
        {
            if (paragraph.Count == 0)
                return;

            var text = CleanInline(string.Join(" ", paragraph));
            paragraph.Clear();
            if (text.Length > 0)
                blocks.Add(new MdParagraph(text));
        }

        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            // 围栏代码块
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                FlushParagraph();
                var fence = trimmed[..3];
                i++;
                var code = new List<string>();
                while (i < lines.Length && !lines[i].Trim().StartsWith(fence, StringComparison.Ordinal))
                {
                    code.Add(lines[i].TrimEnd());
                    i++;
                }

                if (i < lines.Length)
                    i++;

                var body = string.Join("\n", code).TrimEnd();
                if (body.Length > 0)
                    blocks.Add(new MdCode(body));
                continue;
            }

            if (trimmed.Length == 0)
            {
                FlushParagraph();
                i++;
                continue;
            }

            // 标题
            if (trimmed[0] == '#')
            {
                var level = 0;
                while (level < trimmed.Length && trimmed[level] == '#')
                    level++;

                if (level is >= 1 and <= 6 && level < trimmed.Length && char.IsWhiteSpace(trimmed[level]))
                {
                    FlushParagraph();
                    var text = CleanInline(trimmed[(level + 1)..].Trim());
                    if (text.Length > 0)
                        blocks.Add(new MdHeading(level, text));
                    i++;
                    continue;
                }
            }

            // 分隔线
            if (IsRule(trimmed))
            {
                FlushParagraph();
                blocks.Add(new MdDivider());
                i++;
                continue;
            }

            // 引用
            if (trimmed[0] == '>')
            {
                FlushParagraph();
                var quote = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>'))
                {
                    var q = lines[i].TrimStart()[1..].Trim();
                    if (q.Length > 0)
                        quote.Add(q);
                    i++;
                }

                var text = CleanInline(string.Join(" ", quote));
                if (text.Length > 0)
                    blocks.Add(new MdQuote(text));
                continue;
            }

            // 表格：逐行压平成等宽块（不追求列对齐，能读就行）
            if (trimmed[0] == '|' && trimmed.Length > 1 && trimmed.EndsWith('|'))
            {
                FlushParagraph();
                var rows = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('|'))
                {
                    var row = lines[i].Trim();
                    i++;
                    if (IsTableSeparator(row))
                        continue;

                    var cells = row.Trim('|').Split('|')
                        .Select(cell => CleanInline(cell.Trim()))
                        .Where(cell => cell.Length > 0)
                        .ToList();

                    if (cells.Count > 0)
                        rows.Add(string.Join("   ", cells));
                }

                if (rows.Count > 0)
                    blocks.Add(new MdCode(string.Join("\n", rows)));
                continue;
            }

            // 列表项
            var item = MatchListItem(line);
            if (item is not null)
            {
                FlushParagraph();
                blocks.Add(item);
                i++;
                continue;
            }

            paragraph.Add(trimmed);
            i++;
        }

        FlushParagraph();
        return blocks;
    }

    private static MdListItem? MatchListItem(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.Length == 0)
            return null;

        var indentLevel = line.Length - trimmed.Length >= 2 ? 1 : 0;

        // 无序：- / * / + 后跟空白
        if (trimmed.Length > 1 && trimmed[0] is '-' or '*' or '+' && char.IsWhiteSpace(trimmed[1]))
        {
            var text = CleanInline(trimmed[2..].Trim());
            return text.Length == 0 ? null : new MdListItem("•", text, indentLevel);
        }

        // 有序：数字 + . / ) 后跟空白
        var j = 0;
        while (j < trimmed.Length && char.IsDigit(trimmed[j]))
            j++;

        if (j > 0 && j + 1 < trimmed.Length && trimmed[j] is '.' or ')' && char.IsWhiteSpace(trimmed[j + 1]))
        {
            var marker = trimmed[..(j + 1)];
            var text = CleanInline(trimmed[(j + 1)..].Trim());
            return text.Length == 0 ? null : new MdListItem(marker, text, indentLevel);
        }

        return null;
    }

    private static bool IsRule(string trimmed)
    {
        if (trimmed.Length < 3)
            return false;

        var first = trimmed[0];
        if (first is not ('-' or '*' or '_'))
            return false;

        var count = 0;
        foreach (var ch in trimmed)
        {
            if (ch == first)
            {
                count++;
                continue;
            }

            if (char.IsWhiteSpace(ch))
                continue;

            return false;
        }

        return count >= 3;
    }

    private static bool IsTableSeparator(string row)
    {
        var inner = row.Trim('|').Replace(" ", string.Empty).Replace(":", string.Empty);
        if (inner.Length == 0)
            return false;

        foreach (var ch in inner)
        {
            if (ch is not ('-' or '|'))
                return false;
        }

        return inner.Contains('-');
    }

    private static string CleanInline(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        var s = raw;
        s = ImageRx.Replace(s, "$1");
        s = LinkRx.Replace(s, "$1");
        s = RefLinkRx.Replace(s, "$1");
        s = CodeSpanRx.Replace(s, "$1");
        s = EmphRx.Replace(s, "$2");
        s = BrRx.Replace(s, " ");
        s = TagRx.Replace(s, string.Empty);
        s = WebUtility.HtmlDecode(s);
        s = SpacesRx.Replace(s, " ");
        return s.Trim();
    }
}

/// <summary>概览页「图库」里的缩略图：圆角封面 + 底部标题，点击在浏览器里看大图。</summary>
public sealed class GalleryTile : Element
{
    private const double ThumbHeight = 132;

    private readonly string _url;
    private readonly string _caption;
    private SKImage? _image;
    private bool _hovered;
    private double _hover;

    public event Action<string>? Opened;

    public GalleryTile(string url, string caption)
    {
        _url = url ?? string.Empty;
        _caption = caption ?? string.Empty;

        Width = 236;
        Height = ThumbHeight + (string.IsNullOrWhiteSpace(_caption) ? 0 : 22);
        IsInteractive = true;
        Cursor = CursorKind.Hand;
        _image = CoverImages.Peek(_url, CoverImages.Kind.Thumb);

        if (!string.IsNullOrWhiteSpace(_url))
        {
            CoverImages.Request(_url, CoverImages.Kind.Thumb, () =>
            {
                _image = CoverImages.Peek(_url, CoverImages.Kind.Thumb);
                InvalidateRender();
            });
        }
    }

    protected override Size MeasureCore(Size available) => new(Width, Height);

    public override bool Tick(double dt)
    {
        if (!Anim.Approach(ref _hover, _hovered ? 1 : 0, dt, 16))
            return false;

        InvalidateRender();
        return true;
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var rect = new Rect(0, 0, Bounds.Width, ThumbHeight);

        ctx.FillRoundRect(rect, 12, DiscoverPalette.For(_url));

        if (_image is not null)
        {
            ctx.PushClipRound(rect, 12);
            ctx.DrawImageUniform(_image, rect, crop: true);
            ctx.Pop();
        }
        else
        {
            Icon.DrawStatic(
                ctx,
                IconPaths.Page,
                new Rect(rect.X + rect.Width / 2 - 16, rect.Y + ThumbHeight / 2 - 16, 32, 32),
                Color.FromRgb(255, 255, 255).Fade(0.5),
                1.4);
        }

        if (_hover > 0.02)
            ctx.StrokeRoundRect(rect.Deflate(1), 11, theme.Accent.Fade(_hover * 0.9), 2);

        if (!string.IsNullOrWhiteSpace(_caption))
        {
            var layout = TextLayout.Build(_caption, 12, false, Math.Max(20, Bounds.Width - 4), TextWrap.NoWrap, 1, true);
            layout.Draw(ctx, 2, ThumbHeight + 4, theme.TextSecondary);
        }
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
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
        if (e.IsLeftButton && !string.IsNullOrWhiteSpace(_url))
            Opened?.Invoke(_url);
    }
}
