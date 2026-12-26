using SkiaSharp;

namespace Vibrant.UI;

/// <summary>
/// 字体与文本排版。
///
/// <para>
/// 不做完整的 HarfBuzz 整形（CJK 界面不需要连字与上下文替换），但做两件必须做的事：
/// 一是**字体回退**（系统没中文字体时顶内置字体，否则整屏方块），
/// 二是**按宽度断行**（中文逐字断，西文按词断，超长词硬切）。
/// </para>
/// </summary>
public static class Fonts
{
    private static readonly string[] CandidateFamilies =
    {
        "HarmonyOS Sans SC",
        "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI Variable Text", "Segoe UI",
        "Noto Sans CJK SC", "Noto Sans SC", "Source Han Sans SC", "Source Han Sans CN",
        "PingFang SC", "Hiragino Sans GB", "WenQuanYi Micro Hei", "DejaVu Sans", "Arial"
    };

    private static readonly Dictionary<(bool Bold, string Family), SKTypeface> Cache = new();

    /// <summary>
    /// 按"这段文字里的第一个汉字"记住最终选中的字体。
    ///
    /// <para>
    /// 只按族名缓存是不够的：同一个族名（比如候选表全军覆没时退回的
    /// <see cref="SKTypeface.Default"/>）对英文能画、对汉字就整片方块。
    /// 所以真正决定用谁的是**这段文字的第一个汉字**，按它缓存。
    /// </para>
    /// </summary>
    private static readonly Dictionary<(bool Bold, char Probe), SKTypeface> TextCache = new();

    private static SKTypeface? _bundled;
    private static SKTypeface? _bundledBold;
    private static string[]? _installedFamilies;

    /// <summary>强制指定字体族（为空则按候选表挑）。设为 null 恢复自动。</summary>
    public static string? OverrideFamily { get; private set; }

    /// <summary>内置兜底字体是否已注入（排查"整屏方块"时看这一条）。</summary>
    public static bool HasBundled => _bundled is not null;

    /// <summary>强制只用内置字体（<c>VBL_FONT=builtin</c>，排查"系统字体不对劲"时用）。</summary>
    public static bool PreferBundled { get; private set; }

    public static void SetPreferBundled(bool value)
    {
        if (PreferBundled == value)
            return;

        PreferBundled = value;
        ResetCache();
    }

    /// <summary>
    /// 应用可以注入一个随包发布的字体（无中文字体的机器上靠它兜底）。
    /// 传 null 取消注入。
    /// </summary>
    public static void SetBundledTypeface(SKTypeface? regular, SKTypeface? bold = null)
    {
        _bundled = regular;
        _bundledBold = bold;
        ResetCache();
    }

    /// <summary>从文件注入内置字体（单文件发布 + 内嵌资源的场景）。</summary>
    public static bool LoadBundled(string path)
    {
        if (!File.Exists(path))
            return false;

        var regular = SKTypeface.FromFile(path);
        if (regular is null)
            return false;

        SetBundledTypeface(regular);
        return true;
    }

    public static void SetOverrideFamily(string? family)
    {
        OverrideFamily = string.IsNullOrWhiteSpace(family) ? null : family;
        ResetCache();
    }

    private static void ResetCache()
    {
        Cache.Clear();
        TextCache.Clear();
    }

    /// <summary>
    /// 取一个能画汉字的字体；系统一份都没有时用注入的内置字体。
    ///
    /// <para>
    /// <b>必须在每一条退路上都真的验一遍字形</b>，不能只信"族名匹配成功"：
    /// 精简版 Windows / 只装了部分字体包的机器上，<see cref="SKTypeface.FromFamilyName"/>
    /// （GDI 那套，会做字体替换）会说"我有中文字体"，而排版用的
    /// <see cref="SKFontManager.MatchFamily"/>（DirectWrite 那套，严格）什么都挑不到，
    /// 于是最后落到 <see cref="SKTypeface.Default"/>，英文正常、汉字整片方块。
    /// </para>
    /// </summary>
    public static SKTypeface GetTypeface(bool bold = false)
    {
        var key = (bold, OverrideFamily ?? string.Empty);
        if (Cache.TryGetValue(key, out var cached))
            return cached;

        SKTypeface? result = null;
        var style = bold ? SKFontStyle.Bold : SKFontStyle.Normal;

        // 排障：强制只用内置字体（系统字体装得乱七八糟时用来确认"是不是字体的问题"）
        if (PreferBundled && _bundled is not null)
        {
            var forced = bold ? _bundledBold ?? _bundled : _bundled;
            Cache[key] = forced;
            return forced;
        }

        if (OverrideFamily is { Length: > 0 } family)
        {
            result = SKFontManager.Default.MatchFamily(family, style);
        }

        if (result is null)
        {
            foreach (var candidate in CandidateFamilies)
            {
                var tf = SKFontManager.Default.MatchFamily(candidate, style);
                if (tf is not null && CanRenderChinese(tf))
                {
                    result = tf;
                    break;
                }

                tf?.Dispose();
            }
        }

        // 候选表全军覆没：让字体管理器按字符找一次
        if (result is null)
            result = SKFontManager.Default.MatchCharacter('中');

        // 还是不认字：把装了的族逐个试一遍（Linux 发行版的中文字体族名五花八门）
        if (result is null || !CanRenderChinese(result))
        {
            var scanned = ScanInstalledFamilies(style);
            if (scanned is not null)
            {
                result?.Dispose();
                result = scanned;
            }
        }

        if ((result is null || !CanRenderChinese(result)) && _bundled is not null)
        {
            result?.Dispose();
            result = bold ? _bundledBold ?? _bundled : _bundled;
        }

        result ??= SKTypeface.Default;
        Cache[key] = result;
        return result;
    }

    /// <summary>
    /// 按「这段文字自己」挑字体：主字体画不出这段里的汉字时，换内置字体。
    ///
    /// <para>
    /// 这是整屏方块的最后一道保险 —— 上面那套是给"整窗"挑字体，
    /// 这里是给"这一行字"验一遍。主字体漏字（子集字体缺字、系统字体是替换来的假货）
    /// 时立刻改用内置字体，而不是画出方块。
    /// </para>
    /// </summary>
    public static SKTypeface GetTypefaceFor(bool bold, string? text)
    {
        var primary = GetTypeface(bold);
        if (PreferBundled && _bundled is not null)
            return bold ? _bundledBold ?? _bundled : _bundled;

        // 逐字验一遍：只看第一个汉字会漏掉「下载中心」里主字体缺「载」这类情况
        var missing = PickMissingProbe(primary, text);
        if (missing == '\0')
            return primary;

        var key = (bold, missing);
        if (TextCache.TryGetValue(key, out var cached))
            return cached;

        var resolved = ResolveFallback(bold, missing) ?? primary;
        TextCache[key] = resolved;
        return resolved;
    }

    /// <summary>主字体漏字时的退路：内置字体 → 已安装的族逐个试。</summary>
    private static SKTypeface? ResolveFallback(bool bold, char probe)
    {
        var bundled = bold ? _bundledBold ?? _bundled : _bundled;
        if (bundled is not null && CanRender(bundled, probe))
            return bundled;

        var style = bold ? SKFontStyle.Bold : SKFontStyle.Normal;
        foreach (var name in InstalledFamilies())
        {
            var tf = SKFontManager.Default.MatchFamily(name, style);
            if (tf is null)
                continue;

            if (CanRender(tf, probe))
                return tf;

            tf.Dispose();
        }

        // 都没有这个字：别换，免得把能画的字也换成另一种字体
        return null;
    }

    private static SKTypeface? ScanInstalledFamilies(SKFontStyle style)
    {
        foreach (var name in InstalledFamilies())
        {
            var tf = SKFontManager.Default.MatchFamily(name, style);
            if (tf is null)
                continue;

            if (CanRenderChinese(tf))
                return tf;

            tf.Dispose();
        }

        return null;
    }

    private static string[] InstalledFamilies()
    {
        if (_installedFamilies is not null)
            return _installedFamilies;

        try
        {
            _installedFamilies = SKFontManager.Default.FontFamilies
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            _installedFamilies = Array.Empty<string>();
        }

        return _installedFamilies;
    }

    /// <summary>这段文字里主字体画不出的第一个汉字；都能画返回 <c>\0</c>。</summary>
    private static char PickMissingProbe(SKTypeface primary, string? text)
    {
        if (string.IsNullOrEmpty(text))
            return '\0';

        using var font = new SKFont(primary, 16);
        foreach (var ch in text)
        {
            if (IsIdeograph(ch) && font.GetGlyph(ch) == 0)
                return ch;
        }

        return '\0';
    }

    /// <summary>汉字 / 中文标点：这些字必须由中文字体出。</summary>
    private static bool IsIdeograph(char ch)
        => (ch >= 0x2E80 && ch <= 0x9FFF)
           || (ch >= 0xF900 && ch <= 0xFAFF)
           || (ch >= 0xFE30 && ch <= 0xFE4F)
           || (ch >= 0xFF00 && ch <= 0xFF60)
           || (ch >= 0xFFE0 && ch <= 0xFFE6);

    private static bool CanRender(SKTypeface typeface, char ch)
    {
        using var font = new SKFont(typeface, 16);
        return font.GetGlyph(ch) != 0;
    }

    /// <summary>当前实际使用的字体族名（日志里写一行，排查方块字用）。</summary>
    public static string Describe(bool bold = false)
    {
        var tf = GetTypeface(bold);
        return tf.FamilyName ?? "未知";
    }

    /// <summary>汉字在不在这个字体的字形表里。</summary>
    public static bool CanRenderChinese(SKTypeface typeface)
    {
        using var font = new SKFont(typeface, 16);
        return font.GetGlyph('中') != 0;
    }

    /// <summary>
    /// 造字体。<c>Subpixel</c> 是"亚像素定位"（保留小数前进宽度），
    /// <c>Edging</c> 才是抗锯齿方式。
    ///
    /// <para>
    /// 抗锯齿固定用**灰度**（<see cref="SKFontEdging.Antialias"/>），不用 LCD 子像素：
    /// 子像素渲染要求"不透明背景 + 画布未缩放"，而这里是自绘界面 ——
    /// 卡片里的文字半透明、页面切换走 SaveLayer、高 DPI 下画布还整体缩放过，
    /// 三个条件一破，字形就会被拆成彩色分量错位叠加，看起来就是"文字有重影"。
    /// WinUI 3 / Flutter / Chrome 现在也都是灰度。
    /// </para>
    /// </summary>
    public static SKFont CreateFont(double size, bool bold = false, string? text = null)
        => new(text is null ? GetTypeface(bold) : GetTypefaceFor(bold, text), (float)size)
        {
            Subpixel = true,
            Edging = SKFontEdging.Antialias,
            Hinting = SKFontHinting.Slight
        };
}

public enum TextWrap
{
    NoWrap,
    Wrap
}

public enum TextAlignment
{
    Left,
    Center,
    Right
}

/// <summary>一次排版的结果：断好的行 + 总尺寸。文本变化时重建，绘制时零分配。</summary>
public sealed class TextLayout
{
    internal readonly List<Line> Result = new();

    private TextLayout(SKFont font, double lineHeight, double baselineOffset, bool truncated)
    {
        Font = font;
        LineHeight = lineHeight;
        BaselineOffset = baselineOffset;
        IsTruncated = truncated;
    }

    internal readonly record struct Line(string Text, float Width);

    public SKFont Font { get; }

    public double LineHeight { get; }

    /// <summary>第一行基线相对行框顶部的距离。</summary>
    public double BaselineOffset { get; }

    /// <summary>因为行数上限或宽度被截断（末尾有省略号）。</summary>
    public bool IsTruncated { get; }

    public int LineCount => Result.Count;

    public IReadOnlyList<string> Lines
    {
        get
        {
            var list = new List<string>(Result.Count);
            foreach (var line in Result)
                list.Add(line.Text);
            return list;
        }
    }

    public double Width { get; private set; }

    public double Height => Result.Count * LineHeight;

    /// <summary>
    /// 尺寸缓存键：内容、字号、加粗、最大宽度、换行策略共同决定排版结果。
    /// 调用方自己拼 key 缓存，比每次重建快得多（列表滚动时每帧都会问尺寸）。
    /// </summary>
    public static TextLayout Build(
        string text,
        double fontSize,
        bool bold,
        double maxWidth,
        TextWrap wrap = TextWrap.Wrap,
        int maxLines = 0,
        bool ellipsis = false)
    {
        // 按"这段文字自己的汉字"挑字体：主字体漏字时换内置字体，别画方块。
        var font = Fonts.CreateFont(fontSize, bold, text);
        var metrics = font.Metrics;
        var ascent = -metrics.Ascent;
        var glyphHeight = metrics.Descent + ascent;

        // 行高不直接用字体度量：CJK 字体的 ascent + descent 常有 1.45em 以上，
        // 一行 14px 的文字会被撑成 21~25px，列表和导航项立刻变得很松。
        // 统一按 1.45 倍字号，再把基线放在行框中线 —— 观感更接近 Fluent。
        var lineHeight = Math.Round(fontSize * 1.45, 2);
        var baselineOffset = (lineHeight - glyphHeight) / 2 + ascent;
        var layout = new TextLayout(font, lineHeight, baselineOffset, false);

        if (string.IsNullOrEmpty(text))
        {
            layout.Result.Add(new Line(string.Empty, 0));
            return layout;
        }

        var limit = maxWidth > 0 ? maxWidth : double.PositiveInfinity;
        var truncated = false;

        if (wrap == TextWrap.NoWrap)
        {
            foreach (var paragraph in SplitParagraphs(text))
            {
                var lineText = paragraph;
                var width = font.MeasureText(lineText);

                if (ellipsis && maxWidth > 0 && width > maxWidth + 0.01)
                {
                    lineText = TrimToWidth(font, lineText, maxWidth);
                    width = font.MeasureText(lineText);
                    truncated = true;
                }

                layout.Result.Add(new Line(lineText, width));
                layout.Width = Math.Max(layout.Width, width);
            }
        }
        else
        {
            var line = new System.Text.StringBuilder();
            var lineWidth = 0f;

            foreach (var token in Tokenize(text))
            {
                if (token == "\n")
                {
                    layout.Flush(line, ref lineWidth);
                    continue;
                }

                var tokenWidth = font.MeasureText(token);

                // 单 token 比整行还宽（超长英文 / 没有空格的串）：逐字符硬切
                if (tokenWidth > limit)
                {
                    foreach (var ch in token)
                    {
                        var w = font.MeasureText(ch.ToString());
                        if (lineWidth + w > limit && line.Length > 0)
                            layout.Flush(line, ref lineWidth);

                        line.Append(ch);
                        lineWidth += w;
                    }

                    continue;
                }

                if (lineWidth + tokenWidth > limit && line.Length > 0)
                    layout.Flush(line, ref lineWidth);

                // 行首的空格不要（换行处留下的空白会把中文对齐顶歪）
                if (line.Length == 0 && token == " ")
                    continue;

                line.Append(token);
                lineWidth += tokenWidth;
            }

            layout.Flush(line, ref lineWidth);

            if (maxLines > 0 && layout.Result.Count > maxLines)
            {
                layout.Result.RemoveRange(maxLines, layout.Result.Count - maxLines);
                truncated = true;
            }

            if (truncated && ellipsis && maxWidth > 0 && layout.Result.Count > 0)
            {
                var last = layout.Result[^1];
                var trimmed = TrimToWidth(font, last.Text, maxWidth);
                if (trimmed != last.Text)
                    layout.Result[^1] = new Line(trimmed, font.MeasureText(trimmed));
            }

            layout.Width = 0;
            foreach (var item in layout.Result)
                layout.Width = Math.Max(layout.Width, item.Width);
        }

        if (layout.Result.Count == 0)
            layout.Result.Add(new Line(string.Empty, 0));

        return layout;
    }

    private static IEnumerable<string> SplitParagraphs(string text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n')
                continue;

            yield return text.Substring(start, i - start).TrimEnd('\r');
            start = i + 1;
        }

        yield return text.Substring(start).TrimEnd('\r');
    }

    private static string TrimToWidth(SKFont font, string text, double limit)
    {
        const string tail = "…";
        var tailWidth = font.MeasureText(tail);
        if (limit <= tailWidth)
            return tail;

        var width = 0f;
        var cut = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var s = rune.ToString();
            var w = font.MeasureText(s);
            if (width + w + tailWidth > limit)
                break;

            width += w;
            cut += s.Length;
        }

        return text[..cut].TrimEnd() + tail;
    }

    private void Flush(System.Text.StringBuilder line, ref float lineWidth)
    {
        var s = line.ToString().TrimEnd();
        Result.Add(new Line(s, lineWidth));
        Width = Math.Max(Width, lineWidth);
        line.Clear();
        lineWidth = 0;
    }

    /// <summary>
    /// 切词：连续的非 CJK 字符算一个词，CJK / 全角标点逐字，空格单独成 token。
    /// 中文没有词边界，逐字断行才不会在句子中间空一大截。
    /// </summary>
    private static IEnumerable<string> Tokenize(string text)
    {
        var word = new System.Text.StringBuilder();

        foreach (var ch in text)
        {
            if (ch == '\r')
                continue;

            if (ch == '\n')
            {
                if (word.Length > 0)
                {
                    yield return word.ToString();
                    word.Clear();
                }

                yield return "\n";
                continue;
            }

            if (ch == ' ')
            {
                if (word.Length > 0)
                {
                    yield return word.ToString();
                    word.Clear();
                }

                yield return " ";
                continue;
            }

            if (IsWide(ch))
            {
                if (word.Length > 0)
                {
                    yield return word.ToString();
                    word.Clear();
                }

                yield return ch.ToString();
                continue;
            }

            word.Append(ch);
        }

        if (word.Length > 0)
            yield return word.ToString();
    }

    /// <summary>需要逐字断行的字符（CJK、全角标点、假名）。</summary>
    private static bool IsWide(char ch)
    {
        if (ch < 0x1100)
            return false;

        return ch <= 0x115F
               || (ch >= 0x2E80 && ch <= 0xA4CF)
               || (ch >= 0xAC00 && ch <= 0xD7A3)
               || (ch >= 0xF900 && ch <= 0xFAFF)
               || (ch >= 0xFE30 && ch <= 0xFE6F)
               || (ch >= 0xFF00 && ch <= 0xFF60)
               || (ch >= 0xFFE0 && ch <= 0xFFE6);
    }

    public void Draw(RenderContext ctx, double x, double y, Color color)
    {
        var baseline = y + BaselineOffset;
        foreach (var line in Result)
        {
            if (line.Text.Length > 0)
                ctx.DrawText(line.Text, x, Math.Round(baseline), Font, color);

            baseline += LineHeight;
        }
    }

    /// <summary>在给定矩形里垂直居中 + 按 <paramref name="align"/> 水平对齐。</summary>
    public void DrawIn(RenderContext ctx, Rect rect, TextAlignment align, Color color)
    {
        var baseline = rect.Y + (rect.Height - Height) / 2 + BaselineOffset;

        foreach (var line in Result)
        {
            if (line.Text.Length > 0)
            {
                var x = align switch
                {
                    TextAlignment.Center => rect.X + (rect.Width - line.Width) / 2,
                    TextAlignment.Right => rect.Right - line.Width,
                    _ => rect.X
                };

                ctx.DrawText(line.Text, Math.Round(x), Math.Round(baseline), Font, color);
            }

            baseline += LineHeight;
        }
    }
}

/// <summary>
/// 逐字符前进宽度。输入框定位光标 / 画选区要用：只需要在文本变化时算一次。
/// 代理对按一个字宽算，避免 emoji 把它后面的光标位置全推歪。
/// </summary>
internal static class TextMetrics
{
    /// <summary>累计宽度，长度 = 文本长度 + 1。<c>result[i]</c> 是第 i 个字符左边的 x。</summary>
    public static float[] Build(SKFont font, string text)
    {
        var result = new float[text.Length + 1];
        var x = 0f;

        for (var i = 0; i < text.Length; i++)
        {
            result[i] = x;

            var length = 1;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                length = 2;

            var advance = font.MeasureText(text.Substring(i, length));
            if (length == 2)
            {
                result[i + 1] = x + advance / 2;
                x += advance;
                i++;
                result[i + 1] = x;
            }
            else
            {
                x += advance;
            }
        }

        result[text.Length] = x;
        return result;
    }

    /// <summary>给定 x 落在哪个字符边界（0..text.Length）。</summary>
    public static int HitTest(float[] advances, double x)
    {
        if (advances.Length <= 1)
            return 0;

        for (var i = 0; i < advances.Length - 1; i++)
        {
            var mid = (advances[i] + advances[i + 1]) / 2;
            if (x < mid)
                return i;
        }

        return advances.Length - 1;
    }
}
