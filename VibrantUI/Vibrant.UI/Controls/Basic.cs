using SkiaSharp;

namespace Vibrant.UI;

/// <summary>纯文本。按可用宽度自动换行（可关），支持省略号与行数上限。</summary>
public class TextBlock : Element
{
    private TextLayout? _layout;
    private string? _key;
    private string _text = string.Empty;

    /// <summary>
    /// 文字。必须走 setter 触发度量失效：以前是自动属性，运行时改文字（安装进度、
    /// 速度、下载计数）时 Bounds 还停在旧内容上，StackPanel 把第二行排到第一行里，
    /// 屏幕上就是两行字重影在一起。
    /// </summary>
    public string Text
    {
        get => _text;
        set
        {
            if (string.Equals(_text, value, StringComparison.Ordinal))
                return;

            _text = value ?? string.Empty;
            _key = null;
            InvalidateMeasure();
            InvalidateRender();
        }
    }

    public double FontSize { get; set; } = 14;

    public bool Bold { get; set; }

    public Color? Foreground { get; set; }

    /// <summary>
    /// 换行策略。默认 <see cref="TextWrap.NoWrap"/> —— 与 WPF / Avalonia 的
    /// <c>TextWrapping</c> 默认值一致，长文案要自己写 <c>Wrap="Wrap"</c>。
    /// 反过来（默认折行）会让"Auto 列里的短标签"被父级约束宽度挤成两行。
    /// </summary>
    public TextWrap Wrap { get; set; } = TextWrap.NoWrap;

    /// <summary>0 表示不限。超出时如果 <see cref="Ellipsis"/> 为 true 会补一个省略号。</summary>
    public int MaxLines { get; set; }

    public bool Ellipsis { get; set; } = true;

    public TextAlignment Align { get; set; } = TextAlignment.Left;

    public TextBlock() { }

    public TextBlock(string text, double fontSize = 14, bool bold = false)
    {
        Text = text;
        FontSize = fontSize;
        Bold = bold;
    }

    private TextLayout Layout(double availableWidth)
    {
        // 宽度只在两种情况下有用：折行（要算断点）和 NoWrap + 省略号（要算裁到哪）。
        var bounded = availableWidth > 0 && !double.IsInfinity(availableWidth);
        var width = bounded && (Wrap == TextWrap.Wrap || Ellipsis) ? availableWidth : 0;
        var text = TextTranslate.Apply(Text);
        var key = $"{text}\u0001{FontSize:0.##}\u0001{Bold}\u0001{width:0.##}\u0001{Wrap}\u0001{MaxLines}\u0001{Ellipsis}";

        if (_layout is not null && _key == key)
            return _layout;

        _layout = TextLayout.Build(text, FontSize, Bold, width, Wrap, MaxLines, Ellipsis);
        _key = key;
        return _layout;
    }

    protected override Size MeasureCore(Size available)
    {
        var layout = Layout(available.Width);

        // 宽度向上取整：排布时槽位会被 Math.Round 成整数，向下舍掉 0.4px 就会让
        // RenderCore 里的排版判定"放不下"，一个刚好塞满的短标签突然变成 "512…"。
        var width = Math.Ceiling(layout.Width);
        return new Size(
            Math.Min(width, double.IsInfinity(available.Width) ? width : available.Width),
            layout.Height);
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var color = IsEnabled ? Foreground ?? Theme.Current.TextPrimary : Theme.Current.TextDisabled;
        var layout = Layout(Bounds.Width);
        var x = Align switch
        {
            TextAlignment.Center => Math.Max(0, (Bounds.Width - layout.Width) / 2),
            TextAlignment.Right => Math.Max(0, Bounds.Width - layout.Width),
            _ => 0
        };

        layout.Draw(ctx, x, 0, color);
    }
}

/// <summary>
/// 线稿图标（Glyphs 的 path，24×24 视框）。TextBlock 只会画文字，
/// path 数据交给它画 —— 否则「M12 3 A9 9…」会原样出现在界面上。
/// </summary>
public class IconView : Element
{
    public string IconData { get; set; } = string.Empty;

    public double Size { get; set; } = 16;

    public Color? Foreground { get; set; }

    public IconView()
    {
        Width = double.NaN;

        // 图标是"点"不是"面"：默认按自身尺寸居中占位。
        // 早先默认 Stretch，父容器（40×40 的头像格）把 Bounds 拉满，
        // 而绘制又固定画在左上角 (0,0,Size,Size) —— 于是图标缩在格子的左上角。
        HorizontalAlignment = HAlign.Center;
        VerticalAlignment = VAlign.Center;
    }

    protected override Size MeasureCore(Size available)
        => new(double.IsInfinity(available.Width) ? Size : Math.Min(Size, available.Width), Size);

    protected override void RenderCore(RenderContext ctx)
    {
        if (string.IsNullOrEmpty(IconData))
            return;

        var color = Foreground ?? Theme.Current.TextPrimary;

        // 按实际 Bounds 居中绘制：即使被父级拉伸成方块，图标也在正中，
        // 而不是贴着左上角。
        var size = Math.Min(Size, Math.Min(Bounds.Width, Bounds.Height));
        if (size <= 0)
            return;

        var box = new Rect(
            (Bounds.Width - size) / 2,
            (Bounds.Height - size) / 2,
            size,
            size);

        Icon.DrawStatic(ctx, IconData, box, color);
    }
}

/// <summary>背景 / 圆角 / 描边 / 内边距，包一个子元素。</summary>
public class Border : Element
{    private Element? _child;

    public Element? Child
    {
        get => _child;
        set
        {
            _child = value;
            if (value is not null)
            {
                value.Parent = this;
                InvalidateMeasure();
            }
        }
    }

    public Color? Background { get; set; }

    /// <summary>
    /// 液态玻璃材质。设了就以玻璃为底（<see cref="Background"/> 当染色层用），
    /// 没设就还是原来的纯色面板。
    ///
    /// <para>
    /// 这是"一部分区域"和"所有区域"的分界线：标题栏、侧栏、浮层走磨砂，
    /// 卡片走薄玻璃，页脚一类的小装饰保持纯色 —— 整窗都磨砂会失去层次，
    /// 也会把低端机的帧率吃光。
    /// </para>
    /// </summary>
    public GlassSpec? Material { get; set; }

    public Color? BorderBrush { get; set; }

    public Thickness BorderThickness { get; set; }

    public double CornerRadius { get; set; }

    private Thickness _padding;

    /// <summary>内边距。写入即重排：侧栏 184→48 时 padding 跟着从 8 变 4。</summary>
    public Thickness Padding
    {
        get => _padding;
        set
        {
            if (_padding == value)
                return;

            _padding = value;
            InvalidateMeasure();
        }
    }

    public Border()
    {
        // 盒子默认裁住内容：圆角卡片里横向溢出的标签不该画到卡片外面。
        ClipToBounds = true;
    }

    public Border(Element? child, double padding = 0, double cornerRadius = 0) : this()
    {
        Child = child;
        Padding = new Thickness(padding);
        CornerRadius = cornerRadius;
    }

    protected override IEnumerable<Element> VisualChildren
        => Child is null ? Array.Empty<Element>() : new[] { Child };

    protected override Size MeasureCore(Size available)
    {
        if (Child is null)
            return new Size(
                BorderThickness.Left + BorderThickness.Right,
                BorderThickness.Top + BorderThickness.Bottom);

        var innerW = Math.Max(0, available.Width - Padding.Left - Padding.Right
            - BorderThickness.Left - BorderThickness.Right);
        var innerH = Math.Max(0, available.Height - Padding.Top - Padding.Bottom
            - BorderThickness.Top - BorderThickness.Bottom);

        Child.Measure(new Size(innerW, innerH));

        return new Size(
            Child.DesiredSize.Width + Padding.Left + Padding.Right + BorderThickness.Left + BorderThickness.Right,
            Child.DesiredSize.Height + Padding.Top + Padding.Bottom + BorderThickness.Top + BorderThickness.Bottom);
    }

    protected override void ArrangeCore(Rect content)
    {
        if (Child is null)
            return;

        var inner = content.Deflate(Padding).Deflate(BorderThickness);
        var w = double.IsNaN(Child.Width) ? inner.Width : Math.Min(Child.Width, inner.Width);
        var h = double.IsNaN(Child.Height) ? inner.Height : Math.Min(Child.Height, inner.Height);

        // 子元素自己写死了比内框小的尺寸时**居中放**（与 Avalonia 的 Stretch 语义一致）。
        // 早先一律贴左上角：44 的图标框里放一张 36 的图，图就偏到左上，
        // 右下多出一条空白 —— 看上去像"图标少画了一块"。
        var x = Child.HorizontalAlignment switch
        {
            HAlign.Left => inner.X,
            HAlign.Right => inner.Right - w,
            _ => inner.X + (inner.Width - w) / 2
        };

        var y = Child.VerticalAlignment switch
        {
            VAlign.Top => inner.Y,
            VAlign.Bottom => inner.Bottom - h,
            _ => inner.Y + (inner.Height - h) / 2
        };

        Child.Arrange(new Rect(
            Math.Round(x), Math.Round(y), Math.Max(0, Math.Round(w)), Math.Max(0, Math.Round(h))));
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);

        if (Material is { } material && !material.IsEmpty)
        {
            // 玻璃自己负责底色（Background 降级成它的染色层），画完再补描边
            Glass.Paint(ctx, rect, CornerRadius, material, Background);
        }
        else if (Background is { A: > 0 } bg)
        {
            ctx.FillRoundRect(rect, CornerRadius, bg);
        }

        if (BorderBrush is { A: > 0 } brush && BorderThickness.Left > 0)
        {
            ctx.StrokeRoundRect(
                new Rect(0, 0, Bounds.Width, Bounds.Height),
                CornerRadius,
                brush,
                BorderThickness.Left);
        }

        if (Child is null)
            return;

        if (ClipToBounds)
        {
            ctx.Push(0, 0);
            ctx.ClipRoundRect(new Rect(0, 0, Bounds.Width, Bounds.Height), CornerRadius);
            Child.Render(ctx);
            ctx.Pop();
        }
        else
        {
            Child.Render(ctx);
        }
    }

    // Child 已通过 VisualChildren 暴露给 Application.TickTree，由它统一 tick；
    // 这里不能再 tick 一遍（会翻倍速），见 Panel.Tick 处的注释。
}

public enum ImageStretch
{
    /// <summary>拉伸填满，可能变形。</summary>
    Fill,

    /// <summary>等比缩放，完整显示并留白。</summary>
    Uniform,

    /// <summary>等比缩放，填满并裁掉多余部分。</summary>
    UniformToFill,

    /// <summary>原始像素尺寸，居中。</summary>
    None
}

/// <summary>位图。图标、封面、头像。</summary>
public class Image : Element
{
    private SKBitmap? _bitmap;
    private SKImage? _image;

    public SKBitmap? Source
    {
        get => _bitmap;
        set
        {
            if (ReferenceEquals(_bitmap, value))
                return;

            _image?.Dispose();
            _image = null;
            _bitmap = value;
            if (value is not null)
                _image = SKImage.FromBitmap(value);

            UpdateLayout();
        }
    }

    public ImageStretch Stretch { get; set; } = ImageStretch.Uniform;

    /// <summary>
    /// 从磁盘/资源目录加载图片的简写（XAML 里写 <c>SourcePath="Assets/steve.png"</c>）。
    /// 相对路径按程序目录找；文件不在时静默留空 —— 缺一张图不该让整窗起不来。
    /// </summary>
    public string? SourcePath
    {
        get => _sourcePath;
        set
        {
            _sourcePath = value;
            Source = LoadBitmap(value);
        }
    }

    private string? _sourcePath;

    private static SKBitmap? LoadBitmap(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            // "/Assets/bg1.jpg" 这类根相对路径在 Windows 上会被 Path.IsPathRooted 判成 rooted，
            // 直接 File.Exists 永远是假（落在当前盘符根目录），结果磁盘和内嵌两条路都接不住。
            // 约定：以 / 或 \ 开头的路径一律按「程序目录相对」处理；真正的绝对路径（C:\、\\server）照旧。
            string full;
            if (path[0] is '/' or '\\')
                full = Path.Combine(AppContext.BaseDirectory, path.TrimStart('/', '\\'));
            else if (Path.IsPathRooted(path))
                full = path;
            else
                full = Path.Combine(AppContext.BaseDirectory, path);

            if (File.Exists(full))
                return SKBitmap.Decode(full);
        }
        catch (Exception)
        {
            // 磁盘路径不合法就往下走内嵌资源
        }

        // 单文件发布时 Assets 是嵌在 exe 里的，磁盘上没有这个文件
        try
        {
            using var stream = EmbeddedAssets.Open(path);
            return stream is null ? null : SKBitmap.Decode(stream);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>圆角裁剪（头像用）。</summary>
    public double CornerRadius { get; set; }

    public Image() { }

    public Image(SKBitmap bitmap) => Source = bitmap;

    protected override Size MeasureCore(Size available)
        => _bitmap is null
            ? Size.Empty
            : new Size(
                Math.Min(_bitmap.Width, double.IsInfinity(available.Width) ? _bitmap.Width : available.Width),
                Math.Min(_bitmap.Height, double.IsInfinity(available.Height) ? _bitmap.Height : available.Height));

    protected override void RenderCore(RenderContext ctx)
    {
        if (_image is null)
            return;

        var dest = new Rect(0, 0, Bounds.Width, Bounds.Height);

        if (CornerRadius > 0)
        {
            // 走圆角裁剪而不是矩形裁剪：头像要的是正圆，
            // 半径给到短边一半时 Skia 自己会收成圆，写 999 也不会画出畸形。
            ctx.Push(0, 0);
            ctx.ClipRoundRect(dest, Math.Min(CornerRadius, Math.Min(dest.Width, dest.Height) / 2));
        }

        switch (Stretch)
        {
            case ImageStretch.Fill:
                ctx.DrawImage(_image, dest);
                break;
            case ImageStretch.None:
                ctx.DrawImage(_image, new Rect(
                    (Bounds.Width - _image.Width) / 2,
                    (Bounds.Height - _image.Height) / 2,
                    _image.Width,
                    _image.Height));
                break;
            default:
                ctx.DrawImageUniform(_image, dest, Stretch == ImageStretch.UniformToFill);
                break;
        }

        if (CornerRadius > 0)
            ctx.Pop();
    }
}

/// <summary>
/// 矢量图标。吃 SVG path 的 <c>d</c> 属性（24×24 视框），按 <see cref="Size"/> 等比缩放。
/// 用路径而不是字体图标：不依赖系统装了什么字体，体积也小。
/// </summary>
public class Icon : Element
{
    private static readonly Dictionary<string, SKPath> Cache = new();

    private string _data = string.Empty;
    private SKPath? _path;

    public string Data
    {
        get => _data;
        set
        {
            _data = value;
            _path = null;
            UpdateLayout();
        }
    }

    public double Size { get; set; } = 20;

    public Color? Foreground { get; set; }

    /// <summary>线宽。<see cref="Glyphs"/> 全是线图标，默认描边；实心图标把它设成 0。</summary>
    public double StrokeWidth { get; set; } = 1.5;

    protected override Size MeasureCore(Size available) => new(Size, Size);

    private SKPath? Build()
    {
        if (_path is not null)
            return _path;

        if (string.IsNullOrWhiteSpace(_data))
            return null;

        if (!Cache.TryGetValue(_data, out var source))
        {
            source = SKPath.ParseSvgPathData(_data);
            Cache[_data] = source;
        }

        var bounds = source.Bounds;
        var boundsWidth = bounds.Width > 0.01f ? bounds.Width : 1f;
        var boundsHeight = bounds.Height > 0.01f ? bounds.Height : 1f;

        var scale = (float)Math.Min(Size / boundsWidth, Size / boundsHeight);

        // 按包围盒"_中点_对齐"，退化轴（纯水平线 / 纯竖线）才会落在像素中心，
        // 用 left/top + 半宽的老写法会偏半像素，细线看起来就发灰。
        var tx = (float)(Size / 2 - (bounds.Left + bounds.Right) / 2 * scale);
        var ty = (float)(Size / 2 - (bounds.Top + bounds.Bottom) / 2 * scale);

        _path = new SKPath(source);
        _path.Transform(SKMatrix.CreateScaleTranslation(scale, scale, tx, ty));
        return _path;
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var path = Build();
        if (path is null)
            return;

        var theme = Theme.Current;
        var color = Foreground ?? (IsEnabled ? theme.TextPrimary : theme.TextDisabled);
        ctx.DrawPath(path, color, StrokeWidth > 0, StrokeWidth);
    }

    /// <summary>不进元素树也能画一个图标（按钮、菜单项、标题栏按钮共用）。<paramref name="strokeWidth"/> 为 0 表示实心填充。</summary>
    public static void DrawStatic(RenderContext ctx, string data, Rect box, Color color, double strokeWidth = 1.5)
    {
        if (string.IsNullOrWhiteSpace(data) || box.Width <= 0 || box.Height <= 0)
            return;

        if (!Cache.TryGetValue(data, out var source))
        {
            source = SKPath.ParseSvgPathData(data);
            Cache[data] = source;
        }

        var bounds = source.Bounds;

        // 纯水平线（"M4 12 H20"）的包围盒高度是 0，纯竖线宽度是 0：
        // 直接按包围盒缩放会除零，之前这两种图标会被整条丢掉（最小化按钮就是"画不出来"）。
        // 退化方向补成 1，让线按长度方向缩放、另一个方向居中。
        var boundsWidth = bounds.Width > 0.01f ? bounds.Width : 1f;
        var boundsHeight = bounds.Height > 0.01f ? bounds.Height : 1f;

        var scale = (float)Math.Min(box.Width / boundsWidth, box.Height / boundsHeight);
        var tx = (float)(box.X + box.Width / 2 - (bounds.Left + bounds.Right) / 2 * scale);
        var ty = (float)(box.Y + box.Height / 2 - (bounds.Top + bounds.Bottom) / 2 * scale);

        using var path = new SKPath(source);
        path.Transform(SKMatrix.CreateScaleTranslation(scale, scale, tx, ty));
        ctx.DrawPath(path, color, strokeWidth > 0, strokeWidth);
    }
}

/// <summary>1 像素分隔线。</summary>
public class Separator : Element
{
    public bool Vertical { get; set; }

    public double Length { get; set; } = double.NaN;

    public Color? Brush { get; set; }

    protected override Size MeasureCore(Size available)
        => Vertical
            ? new Size(1, double.IsNaN(Length) ? available.Height : Length)
            : new Size(double.IsNaN(Length) ? available.Width : Length, 1);

    protected override void RenderCore(RenderContext ctx)
    {
        var color = Brush ?? Theme.Current.Hairline;

        if (Vertical)
        {
            var x = Math.Round(Bounds.Width / 2);
            ctx.StrokeLine(new Point(x, 0), new Point(x, Bounds.Height), color, 1);
        }
        else
        {
            var y = Math.Round(Bounds.Height / 2);
            ctx.StrokeLine(new Point(0, y), new Point(Bounds.Width, y), color, 1);
        }
    }
}

public enum ButtonKind
{
    /// <summary>实心强调色，用于主操作。</summary>
    Primary,

    /// <summary>透明底，hover 才显出浅灰，用于次级操作。</summary>
    Subtle,

    /// <summary>白底 + 细描边，用于卡片内的普通操作。</summary>
    Standard,

    /// <summary>红字透明底，用于删除 / 危险操作。</summary>
    Danger
}

/// <summary>
/// 按钮。hover / 按下用时间插值做渐变，而不是瞬间换色 ——
/// 瞬间换色在 60Hz 上会"跳"，插值之后是 100~150ms 的过渡。
/// </summary>
public class Button : Element
{
    private TextLayout? _layout;
    private string? _key;
    private double _hover;
    private double _press;
    private bool _isHovered;
    private bool _isPressed;

    /// <summary>悬停进度 0~1（带过渡）。子类要自绘外观时读这个，别自己再存一份。</summary>
    protected double Hover => _hover;

    /// <summary>按下进度 0~1（带过渡）。</summary>
    protected double Press => _press;

    public Button()
    {
        Focusable = true;
        IsInteractive = true;
        Cursor = CursorKind.Hand;
    }

    public Button(string text, ButtonKind kind = ButtonKind.Standard, Action? onClick = null) : this()
    {
        Text = text;
        Kind = kind;
        if (onClick is not null)
            Click += onClick;
    }

    public string Text { get; set; } = string.Empty;

    public ButtonKind Kind { get; set; } = ButtonKind.Standard;

    public double FontSize { get; set; } = 14;

    public bool Bold { get; set; }

    public double CornerRadius { get; set; } = 8;

    public Thickness Padding { get; set; } = new(16, 9);

    /// <summary>图标 path（24×24 视框），画在文字左边。</summary>
    public string? IconData { get; set; }

    public double IconSize { get; set; } = 16;

    /// <summary>主按钮的强调色覆盖；空则用主题色。</summary>
    public Color? AccentOverride { get; set; }

    private Element? _content;

    /// <summary>
    /// 按钮内容。给空状态磁贴这类"图标 + 标题 + 一行说明"的复合按钮用：
    /// 有内容时按内容的自然尺寸撑开，文字与图标走自己的绘制路径。
    /// </summary>
    public Element? Content
    {
        get => _content;
        set
        {
            if (ReferenceEquals(_content, value))
                return;

            if (_content is not null)
                _content.Parent = null;

            _content = value;
            if (value is not null)
                value.Parent = this;

            InvalidateMeasure();
            RequestFrame();
        }
    }

    protected override IEnumerable<Element> VisualChildren
        => _content is null ? Array.Empty<Element>() : new[] { _content };

    protected override void ArrangeCore(Rect content)
    {
        if (_content is null)
            return;

        var inner = content.Deflate(Padding);
        _content.Measure(inner.Size);
        _content.Arrange(new Rect(inner.X, inner.Y, inner.Width, inner.Height));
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

    protected override Size MeasureCore(Size available)
    {
        if (_content is not null)
        {
            var inner = new Size(
                double.IsInfinity(available.Width) ? available.Width : Math.Max(0, available.Width - Padding.Left - Padding.Right),
                double.IsInfinity(available.Height) ? available.Height : Math.Max(0, available.Height - Padding.Top - Padding.Bottom));

            _content.Measure(inner);
            var size = _content.DesiredSize;

            return new Size(
                Math.Max(MinWidth, size.Width + Padding.Left + Padding.Right),
                Math.Max(MinHeight, size.Height + Padding.Top + Padding.Bottom));
        }

        var text = Layout();
        var icon = string.IsNullOrEmpty(IconData) ? 0 : IconSize + (text.Width > 0 ? 8 : 0);

        return new Size(
            Math.Max(MinWidth, text.Width + icon + Padding.Left + Padding.Right),
            Math.Max(MinHeight, Math.Max(text.Height, string.IsNullOrEmpty(IconData) ? 0 : IconSize) + Padding.Top + Padding.Bottom));
    }

    public override bool Tick(double dt)
    {
        var alive = false;

        if (Math.Abs((_isHovered ? 1 : 0) - _hover) > 0.004)
        {
            _hover = _isHovered ? Math.Min(1, _hover + dt * 12) : Math.Max(0, _hover - dt * 14);
            alive = true;
        }
        else
        {
            _hover = _isHovered ? 1 : 0;
        }

        if (Math.Abs((_isPressed ? 1 : 0) - _press) > 0.004)
        {
            _press = _isPressed ? Math.Min(1, _press + dt * 24) : Math.Max(0, _press - dt * 28);
            alive = true;
        }
        else
        {
            _press = _isPressed ? 1 : 0;
        }

        if (alive)
            InvalidateRender();

        return alive;
    }

    private void SetHover(bool value)
    {
        if (_isHovered == value)
            return;

        _isHovered = value;
        RequestFrame();
        InvalidateRender();
    }

    private void SetPressed(bool value)
    {
        if (_isPressed == value)
            return;

        _isPressed = value;
        RequestFrame();
        InvalidateRender();
    }

    protected internal override void OnPointerEntered(PointerEventArgs e) => SetHover(true);

    protected internal override void OnPointerExited(PointerEventArgs e)
    {
        SetHover(false);
        SetPressed(false);
    }

    protected internal override void OnPointerPressed(PointerEventArgs e)
    {
        if (!e.IsLeftButton)
            return;

        Focus();
        SetPressed(true);
    }

    protected internal override void OnPointerReleased(PointerEventArgs e)
    {
        var wasPressed = _isPressed;
        SetPressed(false);

        // 用"抬起点是否还在按钮里"判断，而不是"是否收到过 hover"：
        // 窗口刚激活、或者指针从别处快速移过来就按下时，hover 事件可能还没到，
        // 之前那样会把这一下点击直接丢掉。
        if (wasPressed && new Rect(0, 0, Bounds.Width, Bounds.Height).Contains(e.Position))
            Activate();
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space)
        {
            e.IsHandled = true;
            Activate();
        }
    }

    private void Activate()
    {
        if (!IsEnabled)
            return;

        Click?.Invoke();
    }

    protected override void RenderCore(RenderContext ctx)
    {
        // 按住回缩 1.5%（原版动效规范）：缩放不挤邻居，位移才会。
        // 低权重按钮（subtle）太小，缩放会让字发虚，照原版不参与。
        if (Motion.AnimationEnabled && Kind != ButtonKind.Subtle && _press > 0.003)
        {
            var s = 1 - 0.015 * _press;
            var w = Bounds.Width * (1 - s) / 2;
            var h = Bounds.Height * (1 - s) / 2;
            ctx.Push(w, h, s);
            DrawButton(ctx);
            ctx.Pop();
            return;
        }

        DrawButton(ctx);
    }

    private void DrawButton(RenderContext ctx)
    {
        var theme = Theme.Current;
        var radius = CornerRadius;
        var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);

        Color fill;
        Color foreground;
        Color? stroke = null;

        switch (Kind)
        {
            case ButtonKind.Primary:
            {
                var baseColor = AccentOverride ?? theme.Accent;
                fill = baseColor
                    .Blend(theme.AccentHover, _hover)
                    .Blend(theme.AccentPressed, _press * 0.6);
                foreground = theme.OnAccent;
                break;
            }
            case ButtonKind.Subtle:
                fill = theme.SubtleHover.Blend(theme.SubtlePressed, _press).Fade(_hover * (1 + _press * 0.2));
                foreground = theme.TextPrimary;
                break;
            case ButtonKind.Danger:
                fill = theme.DangerSubtle.Fade(_hover);
                foreground = theme.Danger;
                break;
            default:
                fill = theme.Surface
                    .Blend(theme.SurfaceHover, _hover)
                    .Blend(theme.SurfacePressed, _press);
                foreground = theme.TextPrimary;
                stroke = theme.HairlineStrong.Blend(theme.Accent, _hover * 0.15);
                break;
        }

        if (!IsEnabled)
        {
            // 禁用态不能只把原色淡一半：主按钮是实心强调色，淡一半之后上面压着的
            // 白字基本看不见（界面上就是"按钮消失了，只剩几个淡灰的字"）。
            // 统一压成中性灰底 + 三级灰字，任何 Kind 都还能看出这是个按钮。
            fill = Kind == ButtonKind.Danger ? theme.DangerSubtle.Fade(0.6) : theme.Sunken;
            foreground = theme.TextDisabled;
            stroke = Kind == ButtonKind.Standard ? theme.Hairline : null;

            ctx.FillRoundRect(rect, radius, fill);
        }
        else if (Kind == ButtonKind.Standard)
        {
            // 普通按钮 = 一块玻璃：白底压到半透明，磨砂层才透得出来；
            // 越悬停越透 —— 亮起来的是边缘高光，不是底色。
            var glass = GlassSpec.Control(tint: 0.30 - 0.10 * _hover, radius: radius) with
            {
                Sheen = 0.22 + 0.18 * _hover,
                Rim = 0.50 + 0.30 * _hover
            };

            Glass.Paint(ctx, rect, radius, glass, fill.WithAlpha((byte)Math.Round(215 - 55 * _hover)));
        }
        else if (Kind == ButtonKind.Subtle)
        {
            // 低调按钮静止时保持全透明（原来的观感），指针进来才浮出一层薄玻璃。
            // 常驻染色会把整排图标按钮变成"一串白药丸"，比没有玻璃还难看。
            var lift = _hover * (1 + _press * 0.2);

            if (lift > 0.004)
            {
                var glass = GlassSpec.Control(tint: 0.26 * lift, radius: radius) with
                {
                    Sheen = 0.20 * lift,
                    Rim = 0.45 * lift
                };

                Glass.Paint(ctx, rect, radius, glass, fill);
            }
        }
        else
        {
            ctx.FillRoundRect(rect, radius, fill);
        }

        if (stroke is { } s && s.A > 0)
            ctx.StrokeRoundRect(rect, radius, s, 1);

        if (_content is not null)
        {
            _content.Render(ctx);
            DrawFocusRing(ctx, radius);
            return;
        }

        var layout = Layout();
        var hasIcon = !string.IsNullOrEmpty(IconData);
        var contentWidth = layout.Width + (hasIcon ? IconSize + (layout.Width > 0 ? 8 : 0) : 0);
        var x = (Bounds.Width - contentWidth) / 2;
        var centerY = Bounds.Height / 2;

        if (hasIcon)
        {
            DrawInlineIcon(ctx, IconData!, new Rect(Math.Round(x), Math.Round(centerY - IconSize / 2), IconSize, IconSize), foreground);
            x += IconSize + 8;
        }

        layout.Draw(ctx, Math.Round(x), Math.Round(centerY - layout.Height / 2), foreground);
        DrawFocusRing(ctx, radius);
    }

    public static void DrawInlineIcon(RenderContext ctx, string data, Rect box, Color color)
        => Icon.DrawStatic(ctx, data, box, color);
}
