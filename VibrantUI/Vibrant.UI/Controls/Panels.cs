using System.Runtime.CompilerServices;

namespace Vibrant.UI;

public enum Orientation
{
    Vertical,
    Horizontal
}

/// <summary>有子元素集合的容器基类。</summary>
public class Panel : Element
{
    private readonly List<Element> _children = new();

    public IReadOnlyList<Element> Children => _children;

    public int Count => _children.Count;

    public Element this[int index] => _children[index];

    public void Add(Element child) => _children.Add(Adopt(child));

    public void AddRange(params Element[] children)
    {
        foreach (var child in children)
            Add(child);
    }

    public void Insert(int index, Element child)
    {
        _children.Insert(Math.Clamp(index, 0, _children.Count), Adopt(child));
    }

    public bool Remove(Element child)
    {
        if (!_children.Remove(child))
            return false;

        child.Parent = null;
        InvalidateMeasure();
        return true;
    }

    public void Clear()
    {
        foreach (var child in _children)
            child.Parent = null;

        _children.Clear();
        InvalidateMeasure();
    }

    protected Element Adopt(Element child)
    {
        child.Parent = this;
        InvalidateMeasure();
        return child;
    }

    protected override IEnumerable<Element> VisualChildren => _children;

    protected override Size MeasureCore(Size available)
    {
        foreach (var child in _children)
            child.Measure(available);

        return available;
    }

    protected override void RenderCore(RenderContext ctx)
    {
        foreach (var child in _children)
            child.Render(ctx);
    }

    public override bool Tick(double dt)
    {
        var alive = false;
        foreach (var child in _children)
            alive |= child.Tick(dt);

        return alive;
    }
}

/// <summary>单向堆叠。撑满交叉轴，主轴按内容。</summary>
public class StackPanel : Panel
{
    public Orientation Orientation { get; set; } = Orientation.Vertical;

    public double Spacing { get; set; }

    protected override Size MeasureCore(Size available)
    {
        double main = 0, cross = 0;
        var first = true;

        foreach (var child in Children)
        {
            if (!child.IsVisible)
                continue;

            var childAvail = Orientation == Orientation.Vertical
                ? new Size(available.Width, double.PositiveInfinity)
                : new Size(double.PositiveInfinity, available.Height);

            child.Measure(childAvail);

            var childMain = Orientation == Orientation.Vertical ? child.DesiredSize.Height : child.DesiredSize.Width;
            var childCross = Orientation == Orientation.Vertical ? child.DesiredSize.Width : child.DesiredSize.Height;

            if (!first)
                main += Spacing;

            main += childMain;
            cross = Math.Max(cross, childCross);
            first = false;
        }

        // 交叉轴没有子元素时也不要塌成 0：否则一个空 StackPanel 会从布局里"消失"
        return Orientation == Orientation.Vertical
            ? new Size(double.IsInfinity(available.Width) ? cross : Math.Max(cross, 0), main)
            : new Size(main, double.IsInfinity(available.Height) ? cross : Math.Max(cross, 0));
    }

    protected override void ArrangeCore(Rect content)
    {
        double offset = 0;
        var first = true;

        foreach (var child in Children)
        {
            if (!child.IsVisible)
                continue;

            if (!first)
                offset += Spacing;

            // 主轴一律用 DesiredSize —— 它已经包含显式 Width/Height 和 margin。
            // 用 child.Height 会把 margin 漏掉（分隔线那种 1 像素高的元素会塌成 0 间距）。
            var childWidth = Orientation == Orientation.Vertical ? content.Width : child.DesiredSize.Width;
            var childHeight = Orientation == Orientation.Vertical ? child.DesiredSize.Height : content.Height;

            var slot = Orientation == Orientation.Vertical
                ? new Rect(content.X, content.Y + offset, childWidth, childHeight)
                : new Rect(content.X + offset, content.Y, childWidth, childHeight);

            child.Arrange(slot);

            offset += Orientation == Orientation.Vertical ? slot.Height : slot.Width;
            first = false;
        }
    }
}

public enum Dock
{
    Fill,
    Left,
    Top,
    Right,
    Bottom
}

/// <summary>按边停靠，最后一个没指定 Dock（或 Dock.Fill）的子元素填满剩余区域。</summary>
public class DockPanel : Panel
{
    private static readonly ConditionalWeakTable<Element, StrongBox<Dock>> Docks = new();

    public static void SetDock(Element element, Dock dock)
    {
        Docks.Remove(element);
        Docks.Add(element, new StrongBox<Dock>(dock));
    }

    public static Dock GetDock(Element element)
        => Docks.TryGetValue(element, out var box) ? box.Value : Dock.Fill;

    /// <summary>最后一个子元素是否填满（WPF 的 LastChildFill）。</summary>
    public bool LastChildFill { get; set; } = true;

    protected override Size MeasureCore(Size available)
    {
        double usedWidth = 0, usedHeight = 0;
        double maxWidth = 0, maxHeight = 0;
        var index = 0;

        foreach (var child in Children)
        {
            index++;
            if (!child.IsVisible)
                continue;

            var rest = new Size(
                Math.Max(0, available.Width - usedWidth),
                Math.Max(0, available.Height - usedHeight));

            child.Measure(rest);

            var dock = GetDock(child);
            if (dock == Dock.Fill || (LastChildFill && index == Children.Count))
            {
                maxWidth = Math.Max(maxWidth, child.DesiredSize.Width + usedWidth);
                maxHeight = Math.Max(maxHeight, child.DesiredSize.Height + usedHeight);
                continue;
            }

            switch (dock)
            {
                case Dock.Left:
                case Dock.Right:
                    usedWidth += child.DesiredSize.Width;
                    maxHeight = Math.Max(maxHeight, child.DesiredSize.Height);
                    break;
                case Dock.Top:
                case Dock.Bottom:
                    usedHeight += child.DesiredSize.Height;
                    maxWidth = Math.Max(maxWidth, child.DesiredSize.Width);
                    break;
            }
        }

        return new Size(Math.Max(usedWidth, maxWidth), Math.Max(usedHeight, maxHeight));
    }

    protected override void ArrangeCore(Rect content)
    {
        var rest = content;
        var index = 0;

        foreach (var child in Children)
        {
            index++;
            if (!child.IsVisible)
                continue;

            var dock = GetDock(child);
            if (dock == Dock.Fill || (LastChildFill && index == Children.Count))
                continue; // Fill 留到最后一轮

            switch (dock)
            {
                case Dock.Left:
                {
                    var w = Math.Min(child.DesiredSize.Width, rest.Width);
                    child.Arrange(new Rect(rest.X, rest.Y, w, rest.Height));
                    rest = new Rect(rest.X + w, rest.Y, Math.Max(0, rest.Width - w), rest.Height);
                    break;
                }
                case Dock.Right:
                {
                    var w = Math.Min(child.DesiredSize.Width, rest.Width);
                    child.Arrange(new Rect(rest.Right - w, rest.Y, w, rest.Height));
                    rest = new Rect(rest.X, rest.Y, Math.Max(0, rest.Width - w), rest.Height);
                    break;
                }
                case Dock.Top:
                {
                    var h = Math.Min(child.DesiredSize.Height, rest.Height);
                    child.Arrange(new Rect(rest.X, rest.Y, rest.Width, h));
                    rest = new Rect(rest.X, rest.Y + h, rest.Width, Math.Max(0, rest.Height - h));
                    break;
                }
                case Dock.Bottom:
                {
                    var h = Math.Min(child.DesiredSize.Height, rest.Height);
                    child.Arrange(new Rect(rest.X, rest.Bottom - h, rest.Width, h));
                    rest = new Rect(rest.X, rest.Y, rest.Width, Math.Max(0, rest.Height - h));
                    break;
                }
            }
        }

        foreach (var child in Children)
        {
            if (child.IsVisible)
            {
                var dock = GetDock(child);
                if (dock == Dock.Fill || (LastChildFill && IndexOf(child) == Children.Count - 1))
                    child.Arrange(rest);
            }
        }
    }

    private int IndexOf(Element element)
    {
        for (var i = 0; i < Children.Count; i++)
        {
            if (ReferenceEquals(Children[i], element))
                return i;
        }

        return -1;
    }
}

public enum GridUnitType
{
    Auto,
    Pixel,
    Star
}

/// <summary>一行 / 一列的尺寸：Auto 按内容，Pixel 固定，Star 按权重分剩余空间。</summary>
public readonly struct GridLength
{
    public GridLength(double value, GridUnitType type)
    {
        Value = value;
        Type = type;
    }

    public double Value { get; }

    public GridUnitType Type { get; }

    public static GridLength Auto => new(1, GridUnitType.Auto);

    public static GridLength Pixel(double value) => new(value, GridUnitType.Pixel);

    public static GridLength Star(double weight = 1) => new(weight, GridUnitType.Star);

    public override string ToString() => Type switch
    {
        GridUnitType.Auto => "Auto",
        GridUnitType.Pixel => $"{Value:0.##}",
        _ => $"{Value:0.##}*"
    };
}

public class RowDefinition
{
    public RowDefinition() { }

    public RowDefinition(GridLength height) => Height = height;

    public GridLength Height { get; set; } = GridLength.Star();
}

public class ColumnDefinition
{
    public ColumnDefinition() { }

    public ColumnDefinition(GridLength width) => Width = width;

    public GridLength Width { get; set; } = GridLength.Star();
}

/// <summary>
/// 网格。支持 Auto / 像素 / 星号三种轨道，以及跨行跨列。
///
/// <para>
/// 测量分两轮：第一轮量出 Auto 轨道的自然尺寸（跨轨的子元素把缺口均摊给它跨过的轨道），
/// 第二轮把剩余空间按权重分给星号轨道、再按最终格子尺寸重新量一遍子元素。
/// 两轮足够收敛，标准界面里没有需要三轮的布局。
/// </para>
/// </summary>
public class Grid : Panel
{
    private sealed class Placement
    {
        public int Row;
        public int Column;
        public int RowSpan = 1;
        public int ColumnSpan = 1;
    }

    private static readonly ConditionalWeakTable<Element, Placement> Placements = new();

    private static Placement Of(Element element)
        => Placements.GetValue(element, _ => new Placement());

    public static void SetRow(Element element, int row) => Of(element).Row = Math.Max(0, row);

    public static int GetRow(Element element) => Of(element).Row;

    public static void SetColumn(Element element, int column) => Of(element).Column = Math.Max(0, column);

    public static int GetColumn(Element element) => Of(element).Column;

    public static void SetRowSpan(Element element, int span) => Of(element).RowSpan = Math.Max(1, span);

    public static void SetColumnSpan(Element element, int span) => Of(element).ColumnSpan = Math.Max(1, span);

    public List<RowDefinition> RowDefinitions { get; } = new();

    public List<ColumnDefinition> ColumnDefinitions { get; } = new();

    public double RowSpacing { get; set; }

    public double ColumnSpacing { get; set; }

    private bool _horizontalDefsReady;

    public Grid()
    {
        // 这里**故意不预置**默认行列。
        //
        // 以前构造时补了一根 Row + 一根 Column，本意是"先放东西再补行列"，
        // 但 C# 里手写列的写法几乎总是 `new Grid(); ColumnDefinitions.Add(...)` ——
        // 补进来的那根悄悄留在最左边，于是 [默认*, Auto, *] 变成三列：
        // 内容全掉进那根没人管的默认列，看起来就是"文字被挤成一列竖排"。
        // XAML 那条路本来就会先 Clear，所以删掉它对标记没有影响；
        // 真正没写行列的空 Grid，MeasureCore 开头会补上一根。
    }

    // 便捷构造：new Grid("Auto,*", "*,340")。只给行时列就是一根星号轨。
    public Grid(string rows) : this(rows, "*") { }

    public Grid(string rows, string columns) : this()
    {
        RowDefinitions.Clear();
        ColumnDefinitions.Clear();

        foreach (var part in rows.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            RowDefinitions.Add(new RowDefinition(ParseLength(part)));

        foreach (var part in columns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            ColumnDefinitions.Add(new ColumnDefinition(ParseLength(part)));

        _horizontalDefsReady = true;
    }

    public static GridLength ParseLength(string text)
    {
        text = text.Trim();
        if (text.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return GridLength.Auto;

        if (text.EndsWith('*'))
        {
            var weight = text.Length == 1 ? 1 : double.Parse(text[..^1], System.Globalization.CultureInfo.InvariantCulture);
            return GridLength.Star(weight);
        }

        return GridLength.Pixel(double.Parse(text, System.Globalization.CultureInfo.InvariantCulture));
    }

    private double[] _columns = Array.Empty<double>();
    private double[] _rows = Array.Empty<double>();

    private static int _gridLog;

    private GridLength[] _columnLengths = Array.Empty<GridLength>();
    private GridLength[] _rowLengths = Array.Empty<GridLength>();

    protected override Size MeasureCore(Size available)
    {
        // XAML 里显式声明行列时会先清空构造时补的默认项，这里兜一次空集合
        if (RowDefinitions.Count == 0)
            RowDefinitions.Add(new RowDefinition());
        if (ColumnDefinitions.Count == 0)
            ColumnDefinitions.Add(new ColumnDefinition());

        _columnLengths = ColumnDefinitions.Select(d => d.Width).ToArray();
        _rowLengths = RowDefinitions.Select(d => d.Height).ToArray();

        // ---- 第一轮：Auto 轨道按"不限"量自然尺寸（否则 Auto 列里的换行文本会缩成一团），
        //      像素 / 星号轨道仍按可用尺寸 ——
        foreach (var child in Children)
        {
            // 隐藏的子元素不占轨道：IsVisible=false 却参与测量，Auto 行会被撑出一截空白
            if (!child.IsVisible)
                continue;

            var p = Of(child);
            child.Measure(new Size(
                SpansAuto(p.Column, p.ColumnSpan, _columnLengths) ? double.PositiveInfinity : available.Width,
                SpansAuto(p.Row, p.RowSpan, _rowLengths) ? double.PositiveInfinity : available.Height));
        }

        _columns = ResolveTracks(_columnLengths, available.Width, ColumnSpacing, horizontal: true);
        _rows = ResolveTracks(_rowLengths, available.Height, RowSpacing, horizontal: false);

        // ---- 第二轮：按格子实际尺寸重量一次（换行文本的高度这一轮才准）----
        foreach (var child in Children)
        {
            var cell = CellRect(Of(child), includeSpacing: false);
            child.Measure(new Size(Math.Max(0, cell.Width), Math.Max(0, cell.Height)));
        }

        // 重量后 Auto 行可能因为折行变高，星号行让出差额
        if (GrowAutoRows() && !double.IsInfinity(available.Height))
            DistributeStars(_rowLengths, _rows, available.Height, RowSpacing, horizontal: false);

        if (Environment.GetEnvironmentVariable("VUI_GRID_DEBUG") == "1" && _gridLog++ < 80)
        {
            Console.WriteLine($"[grid] avail={available.Width:0.#}x{available.Height:0.#} "
                              + $"rowLens=[{string.Join(",", _rowLengths.Select(l => l.ToString()))}] "
                              + $"rows=[{string.Join(",", _rows.Select(r => r.ToString("0.#")))}] "
                              + $"colLens=[{string.Join(",", _columnLengths.Select(l => l.ToString()))}] "
                              + $"cols=[{string.Join(",", _columns.Select(c => c.ToString("0.#")))}]");
        }

        double totalW = 0, totalH = 0;
        foreach (var w in _columns)
            totalW += w;
        foreach (var h in _rows)
            totalH += h;

        totalW += ColumnSpacing * Math.Max(0, _columns.Length - 1);
        totalH += RowSpacing * Math.Max(0, _rows.Length - 1);

        // 没有星号轨道的方向按内容报尺寸，这样放进 StackPanel / WrapPanel 里不会被撑满
        return new Size(
            double.IsInfinity(available.Width) || !HasStar(_columnLengths)
                ? totalW
                : Math.Min(totalW, available.Width),
            double.IsInfinity(available.Height) || !HasStar(_rowLengths)
                ? totalH
                : Math.Min(totalH, available.Height));
    }

    private static bool HasStar(GridLength[] lengths)
    {
        foreach (var length in lengths)
        {
            if (length.Type == GridUnitType.Star)
                return true;
        }

        return false;
    }

    private static bool SpansAuto(int start, int span, GridLength[] lengths)
    {
        for (var i = start; i < start + span && i < lengths.Length; i++)
        {
            if (lengths[i].Type == GridUnitType.Auto)
                return true;
        }

        return false;
    }

    /// <summary>单轨子元素对某条轨道的需求。按列号过滤 —— 否则 Auto 列会吃下全表最宽的那个子元素。</summary>
    private double TrackNeed(int index, bool horizontal)
    {
        double need = 0;
        foreach (var child in Children)
        {
            if (!child.IsVisible)
                continue;

            var p = Of(child);
            if ((horizontal ? p.Column : p.Row) != index || (horizontal ? p.ColumnSpan : p.RowSpan) != 1)
                continue;

            var size = horizontal ? child.DesiredSize.Width : child.DesiredSize.Height;
            if (size > need)
                need = size;
        }

        return need;
    }

    private bool GrowAutoRows()
    {
        var grew = false;
        for (var i = 0; i < _rows.Length; i++)
        {
            var type = _rowLengths[Math.Min(i, _rowLengths.Length - 1)].Type;
            if (type == GridUnitType.Pixel)
                continue;

            // 星号行只在"高度无界"那轮用过内容兜底，有界时不该被内容撑开
            if (type == GridUnitType.Star && double.IsFinite(_rows[i]))
                continue;

            var need = TrackNeed(i, horizontal: false);
            if (need <= _rows[i] + 0.5)
                continue;

            _rows[i] = need;
            grew = true;
        }

        return grew;
    }

    private double[] ResolveTracks(GridLength[] lengths, double available, double spacing, bool horizontal)
    {
        var tracks = new double[lengths.Length];

        for (var i = 0; i < lengths.Length; i++)
        {
            switch (lengths[i].Type)
            {
                case GridUnitType.Pixel:
                    tracks[i] = Math.Max(0, lengths[i].Value);
                    break;
                case GridUnitType.Auto:
                    tracks[i] = TrackNeed(i, horizontal);
                    break;
            }
        }

        // 跨轨子元素比跨过的轨道总和还大时，把缺口补给跨度内最后一根 Auto 轨（没有 Auto 就给末轨）
        foreach (var child in Children)
        {
            if (!child.IsVisible)
                continue;

            var p = Of(child);
            var start = horizontal ? p.Column : p.Row;
            var span = horizontal ? p.ColumnSpan : p.RowSpan;
            if (span <= 1 || start + span > lengths.Length)
                continue;

            double sum = spacing * (span - 1);
            for (var i = start; i < start + span; i++)
                sum += tracks[i];

            var need = horizontal ? child.DesiredSize.Width : child.DesiredSize.Height;
            if (need <= sum + 0.01)
                continue;

            var target = start + span - 1;
            for (var i = start; i < start + span; i++)
            {
                if (lengths[i].Type == GridUnitType.Auto)
                    target = i;
            }

            tracks[target] += need - sum;
        }

        DistributeStars(lengths, tracks, available, spacing, horizontal);
        return tracks;
    }

    private void DistributeStars(GridLength[] lengths, double[] tracks, double available, double spacing, bool horizontal)
    {
        double fixedSize = 0, weight = 0;
        for (var i = 0; i < lengths.Length; i++)
        {
            if (lengths[i].Type == GridUnitType.Star)
                weight += Math.Max(0, lengths[i].Value);
            else
                fixedSize += tracks[i];
        }

        if (weight <= 0)
            return;

        var remaining = available - fixedSize - spacing * Math.Max(0, lengths.Length - 1);

        // 这个方向没有边界（放进了滚动容器 / 横向 StackPanel）：星号轨道退回按内容
        if (double.IsInfinity(remaining))
        {
            for (var i = 0; i < lengths.Length; i++)
            {
                if (lengths[i].Type == GridUnitType.Star)
                    tracks[i] = TrackNeed(i, horizontal);
            }

            return;
        }

        var unit = Math.Max(0, remaining) / weight;
        for (var i = 0; i < lengths.Length; i++)
        {
            if (lengths[i].Type == GridUnitType.Star)
                tracks[i] = unit * Math.Max(0, lengths[i].Value);
        }
    }

    private Rect CellRect(Placement placement, bool includeSpacing = true)
    {
        var column = Math.Clamp(placement.Column, 0, _columns.Length - 1);
        var row = Math.Clamp(placement.Row, 0, _rows.Length - 1);

        double x = 0, y = 0;
        for (var i = 0; i < column; i++)
            x += _columns[i] + ColumnSpacing;

        for (var i = 0; i < row; i++)
            y += _rows[i] + RowSpacing;

        double w = 0, h = 0;
        for (var i = 0; i < placement.ColumnSpan && column + i < _columns.Length; i++)
            w += _columns[column + i] + (i > 0 ? ColumnSpacing : 0);

        for (var i = 0; i < placement.RowSpan && row + i < _rows.Length; i++)
            h += _rows[row + i] + (i > 0 ? RowSpacing : 0);

        return new Rect(x, y, w, h);
    }

    protected override void ArrangeCore(Rect content)
    {
        if (_columns.Length == 0)
            _columns = new[] { content.Width };
        if (_rows.Length == 0)
            _rows = new[] { content.Height };

        foreach (var child in Children)
        {
            if (!child.IsVisible)
                continue;

            var cell = CellRect(Of(child));
            ArrangeChild(child, new Rect(content.X + cell.X, content.Y + cell.Y, cell.Width, cell.Height));
        }
    }
}

/// <summary>按行铺开，放不下就换行。标签云、快捷键提示用。</summary>
public class WrapPanel : Panel
{
    public Orientation Orientation { get; set; } = Orientation.Horizontal;

    public double HorizontalSpacing { get; set; }

    public double VerticalSpacing { get; set; }

    protected override Size MeasureCore(Size available)
    {
        double lineMain = 0, lineCross = 0;
        double totalMain = 0, totalCross = 0;
        var hasLine = false;

        foreach (var child in Children)
        {
            if (!child.IsVisible)
                continue;

            child.Measure(new Size(
                Orientation == Orientation.Horizontal ? available.Width : double.PositiveInfinity,
                Orientation == Orientation.Horizontal ? double.PositiveInfinity : available.Height));

            var main = Orientation == Orientation.Horizontal ? child.DesiredSize.Width : child.DesiredSize.Height;
            var cross = Orientation == Orientation.Horizontal ? child.DesiredSize.Height : child.DesiredSize.Width;
            var limit = Orientation == Orientation.Horizontal ? available.Width : available.Height;

            if (hasLine && lineMain + main > limit)
            {
                totalMain = Math.Max(totalMain, lineMain);
                totalCross += lineCross + (Orientation == Orientation.Horizontal ? VerticalSpacing : HorizontalSpacing);
                lineMain = 0;
                lineCross = 0;
            }

            lineMain += main + (Orientation == Orientation.Horizontal ? HorizontalSpacing : VerticalSpacing);
            lineCross = Math.Max(lineCross, cross);
            hasLine = true;
        }

        totalMain = Math.Max(totalMain, lineMain);
        totalCross += lineCross;

        return Orientation == Orientation.Horizontal
            ? new Size(double.IsInfinity(available.Width) ? totalMain : available.Width, totalCross)
            : new Size(totalCross, double.IsInfinity(available.Height) ? totalMain : available.Height);
    }

    protected override void ArrangeCore(Rect content)
    {
        double mainOffset = 0, crossOffset = 0, lineCross = 0;
        var hasLine = false;
        var limit = Orientation == Orientation.Horizontal ? content.Width : content.Height;

        foreach (var child in Children)
        {
            if (!child.IsVisible)
                continue;

            var main = Orientation == Orientation.Horizontal ? child.DesiredSize.Width : child.DesiredSize.Height;
            var cross = Orientation == Orientation.Horizontal ? child.DesiredSize.Height : child.DesiredSize.Width;
            var spacingMain = Orientation == Orientation.Horizontal ? HorizontalSpacing : VerticalSpacing;
            var spacingCross = Orientation == Orientation.Horizontal ? VerticalSpacing : HorizontalSpacing;

            if (hasLine && mainOffset + main > limit)
            {
                mainOffset = 0;
                crossOffset += lineCross + spacingCross;
                lineCross = 0;
            }

            var slot = Orientation == Orientation.Horizontal
                ? new Rect(content.X + mainOffset, content.Y + crossOffset, main, cross)
                : new Rect(content.X + crossOffset, content.Y + mainOffset, cross, main);

            child.Arrange(slot);
            mainOffset += main + spacingMain;
            lineCross = Math.Max(lineCross, cross);
            hasLine = true;
        }
    }
}

/// <summary>绝对定位。Left/Top 用 <see cref="SetLeft"/> 指定，用来做画布式叠放。</summary>
public class Canvas : Panel
{
    private static readonly ConditionalWeakTable<Element, StrongBox<Point>> Positions = new();

    public static void SetLeft(Element element, double left)
    {
        var box = Positions.GetValue(element, _ => new StrongBox<Point>(Point.Zero));
        box.Value = new Point(left, box.Value.Y);
    }

    public static void SetTop(Element element, double top)
    {
        var box = Positions.GetValue(element, _ => new StrongBox<Point>(Point.Zero));
        box.Value = new Point(box.Value.X, top);
    }

    public static Point GetPosition(Element element)
        => Positions.TryGetValue(element, out var box) ? box.Value : Point.Zero;

    protected override Size MeasureCore(Size available)
    {
        double w = 0, h = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var p = GetPosition(child);
            w = Math.Max(w, p.X + child.DesiredSize.Width);
            h = Math.Max(h, p.Y + child.DesiredSize.Height);
        }

        return new Size(
            double.IsInfinity(available.Width) ? w : Math.Max(w, 0),
            double.IsInfinity(available.Height) ? h : Math.Max(h, 0));
    }

    protected override void ArrangeCore(Rect content)
    {
        foreach (var child in Children)
        {
            if (!child.IsVisible)
                continue;

            var p = GetPosition(child);
            var slot = new Rect(
                content.X + p.X,
                content.Y + p.Y,
                double.IsNaN(child.Width) ? child.DesiredSize.Width : child.Width,
                double.IsNaN(child.Height) ? child.DesiredSize.Height : child.Height);

            child.Arrange(slot);
        }
    }
}

/// <summary>等分网格（图标墙、色板）。不指定列数时按 sqrt 自动分。</summary>
public class UniformGrid : Panel
{
    public int Columns { get; set; }

    public int Rows { get; set; }

    protected override Size MeasureCore(Size available)
    {
        var visible = Children.Count(c => c.IsVisible);
        if (visible == 0)
            return Size.Empty;

        var columns = Columns > 0 ? Columns : Math.Max(1, (int)Math.Ceiling(Math.Sqrt(visible)));
        var rows = Rows > 0 ? Rows : (int)Math.Ceiling(visible / (double)columns);
        var cellW = double.IsInfinity(available.Width) ? 0 : available.Width / columns;
        var cellH = double.IsInfinity(available.Height) ? 0 : available.Height / rows;

        double maxW = 0, maxH = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(Math.Max(0, cellW), Math.Max(0, cellH)));
            maxW = Math.Max(maxW, child.DesiredSize.Width);
            maxH = Math.Max(maxH, child.DesiredSize.Height);
        }

        return new Size(
            double.IsInfinity(available.Width) ? maxW * columns : available.Width,
            double.IsInfinity(available.Height) ? maxH * rows : available.Height);
    }

    protected override void ArrangeCore(Rect content)
    {
        var visible = Children.Where(c => c.IsVisible).ToList();
        if (visible.Count == 0)
            return;

        var columns = Columns > 0 ? Columns : Math.Max(1, (int)Math.Ceiling(Math.Sqrt(visible.Count)));
        var rows = Rows > 0 ? Rows : (int)Math.Ceiling(visible.Count / (double)columns);
        var cellW = content.Width / columns;
        var cellH = content.Height / rows;

        for (var i = 0; i < visible.Count; i++)
        {
            var row = i / columns;
            var column = i % columns;
            ArrangeChild(visible[i], new Rect(content.X + column * cellW, content.Y + row * cellH, cellW, cellH));
        }
    }
}
