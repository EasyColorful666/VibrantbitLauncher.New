using System.Collections;

namespace Vibrant.UI;

/// <summary>
/// 虚拟化列表。只给可见区域 + 两行缓冲建容器，滚出去就丢掉，滚回来重建。
///
/// <para>
/// 行高固定（<see cref="ItemHeight"/>）：启动器的实例 / 版本 / 任务列表都是等高行，
/// 固定行高可以把"第 i 项在哪"算成一次乘法，滚动时不用测量整张表。
/// </para>
/// </summary>
public class ListView : Element
{
    private readonly Dictionary<int, Element> _cache = new();
    private readonly List<(int Index, Element Element)> _ordered = new();
    private double _offset;
    private double _target;
    private int _selectedIndex = -1;

    private double _flyInElapsed = -1;

    /// <summary>上一次 Refresh 时的行数，用来识别"空 → 有内容"这一跳。</summary>
    private int _lastItemCount;

    /// <summary>
    /// 飞入时每行的上移距离（px）。默认 32。
    ///
    /// <para>
    /// 设成 0 就只淡入不位移 —— 常驻在页面侧边的分类栏/子导航用这个：
    /// 那是"位置"不是"内容"，整列往上滑一下会让人以为整块在重新加载。
    /// </para>
    /// </summary>
    public double FlyInOffset { get; set; } = 32;

    /// <summary>逐项入场：每行的错开间隔（秒）。</summary>
    private const double FlyInStagger = 0.03;

    /// <summary>逐项入场：单行落定时长（秒）。</summary>
    private const double FlyInDuration = 0.35;

    /// <summary>
    /// 列表逐项入场：进页面时行按 30ms 间隔依次落定（32px 上移淡入，350ms，最多错开 12 行）。
    /// 由 Shell 在每次进场时调 PlayFlyIn() 启动；Motion.MovementEnabled 为 false 时不播。
    /// </summary>
    public void PlayFlyIn()
    {
        _flyInElapsed = Motion.MovementEnabled ? 0 : -1;
        if (_flyInElapsed == 0)
            RequestFrame();
    }

    private bool _draggingThumb;
    private double _hover;

    /// <summary>选中底色的淡入进度（0~1）。换选中项时从 0 开始，100ms 走到 1。</summary>
    private double _selectionFade = 1;
    private int _pendingEnsure = -1;

    public ListView()
    {
        Focusable = true;
        IsInteractive = true;
    }

    public IList<object> Items { get; } = new List<object>();

    /// <summary>建行容器。<paramref name="index"/> 用来做交替底色 / 序号。</summary>
    public Func<object, int, Element>? ItemFactory { get; set; }

    /// <summary>XAML 行模板。item 会作为行的 DataContext，<c>{Binding Name}</c> 直接可用。</summary>
    public DataTemplate? ItemTemplate { get; set; }

    public double ItemHeight { get; set; } = 64;

    public double Spacing { get; set; } = 8;

    /// <summary>列表四周的留白（给卡片内边距用）。</summary>
    public Thickness Padding { get; set; }

    public bool ShowScrollBar { get; set; } = true;

    public double Step { get; set; } = 72;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            var next = Items.Count == 0 ? -1 : Math.Clamp(value, -1, Items.Count - 1);
            if (next == _selectedIndex)
                return;

            _selectedIndex = next;
            SelectionChanged?.Invoke(next);

            // 选中底色淡入：动效关掉时直接落定，别留一帧空白
            _selectionFade = Motion.AnimationEnabled && !Motion.Instant ? 0 : 1;

            // 让选中项进入可视区（键盘上下移动时）
            if (next >= 0)
                EnsureVisible(next);

            InvalidateRender();
        }
    }

    public object? SelectedItem
        => _selectedIndex >= 0 && _selectedIndex < Items.Count ? Items[_selectedIndex] : null;

    public event Action<int>? SelectionChanged;

    /// <summary>数据换了。不重建整个控件，只是把所有容器丢掉。</summary>
    public void Refresh()
    {
        var wasEmpty = _lastItemCount == 0;
        _lastItemCount = Items.Count;

        ResetCache();
        _offset = 0;
        _target = 0;
        _selectedIndex = Math.Min(_selectedIndex, Items.Count - 1);

        // 这里不能把 _selectionFade 归 1：设置页换分类时是「选中变了 → 回调里 Refresh 重建行」，
        // 归位会把刚起头的高亮淡入按回终态，看着还是硬切。
        UpdateLayout();

        // 空 → 有内容，补一次飞入。
        //
        // 页面进场那一刻列表通常还是空的（版本列表、搜索结果都是异步拉回来的），
        // 那一次入场动效根本没有行可播；数据到位后是"啪"地糊上来一整页。
        // 追加分页（本来就有行）不重播，否则每次翻页都要晃一遍。
        if (wasEmpty && Items.Count > 0 && !Motion.Instant)
            PlayFlyIn();
    }

    /// <summary>
    /// 只在末尾追加条目：保留已实化行、滚动位置与当前入场进度，不重播飞入动效。
    /// 分页加载用它代替 <see cref="Refresh"/>，避免每来一页都把整张表推倒重建。
    /// </summary>
    public void AppendItems(IEnumerable items)
    {
        var wasEmpty = _lastItemCount == 0;
        foreach (var item in items)
            Items.Add(item);

        _lastItemCount = Items.Count;
        UpdateLayout();

        if (wasEmpty && Items.Count > 0 && !Motion.Instant)
            PlayFlyIn();
    }

    private void ResetCache()
    {
        foreach (var (_, element) in _ordered)
            element.Parent = null;

        _cache.Clear();
        _ordered.Clear();
    }

    private double RowExtent => ItemHeight + Spacing;

    private double ContentHeight => Items.Count == 0 ? 0 : Items.Count * RowExtent - Spacing + Padding.Vertical;

    private double ViewportHeight => Math.Max(0, Bounds.Height - Padding.Vertical);

    private double MaxOffset => Math.Max(0, ContentHeight - Bounds.Height);

    private double _columns = 1;

    protected override IEnumerable<Element> VisualChildren => _ordered.Select(pair => pair.Element);

    protected override Size MeasureCore(Size available)
    {
        // 宽度交给父级（撑满），高度按内容但不超过可用高度
        var height = Items.Count == 0
            ? 0
            : Math.Min(ContentHeight, double.IsInfinity(available.Height) ? ContentHeight : available.Height);

        return new Size(
            double.IsInfinity(available.Width) ? 320 : available.Width,
            double.IsInfinity(available.Height) ? height : Math.Max(height, 0));
    }

    private int IndexAtY(double y)
    {
        var local = y - Padding.Top + _offset;
        if (local < 0)
            return -1;

        var index = (int)(local / RowExtent);
        return index >= 0 && index < Items.Count ? index : -1;
    }

    private void Realize()
    {
        if ((ItemFactory is null && ItemTemplate is null) || Bounds.Width <= 0)
            return;

        var first = Math.Max(0, (int)Math.Floor((_offset - Padding.Top) / RowExtent) - 1);
        var visible = (int)Math.Ceiling(ViewportHeight / RowExtent) + 3;
        var last = Math.Min(Items.Count - 1, first + visible);

        // 丢掉滚出去的
        var stale = new List<int>();
        foreach (var (index, _) in _cache)
        {
            if (index < first || index > last)
                stale.Add(index);
        }

        foreach (var index in stale)
        {
            _cache[index].Parent = null;
            _cache.Remove(index);
        }

        // 建新进来的
        for (var i = first; i <= last; i++)
        {
            if (_cache.ContainsKey(i))
                continue;

            var element = ItemFactory is not null
                ? ItemFactory(Items[i], i)
                : ItemTemplate!.Build(Items[i]);

            if (element is null)
                continue;

            element.Parent = this;
            element.Measure(new Size(Math.Max(0, Bounds.Width - Padding.Horizontal), ItemHeight));
            _cache[i] = element;
        }

        _ordered.Clear();
        foreach (var pair in _cache.OrderBy(p => p.Key))
            _ordered.Add((pair.Key, pair.Value));
    }

    protected override void ArrangeCore(Rect content)
    {
        // 选中项可能在第一次排版之前就设好了（构造里直接 SelectedIndex = 0）。
        // 那时 Bounds 还是 0，EnsureVisible 会算出 `bottom - 0 > 0` 把列表顶下去半屏，
        // 所以排完版再滚。
        if (_pendingEnsure >= 0)
        {
            var index = _pendingEnsure;
            _pendingEnsure = -1;
            EnsureVisible(index);
        }

        Realize();

        var width = Math.Max(0, content.Width - Padding.Horizontal);

        foreach (var (index, element) in _ordered)
        {
            // 每帧按当前宽度重测一遍。Measure 自己会比对上次的可用尺寸，
            // 没变就是白拿一次早退；变了（窗口被拖宽/拖窄、侧栏收放）必须重测，
            // 否则行里的 Grid 还按老列宽排，内容会跑出行框。
            element.Measure(new Size(width, ItemHeight));

            var y = Padding.Top + index * RowExtent - _offset;
            if (_flyInElapsed >= 0)
            {
                // 逐项落定：每行 30ms 错开、350ms 落定，位移上限 FlyInOffset。
                var p = System.Math.Clamp((_flyInElapsed - System.Math.Min(index, 12) * FlyInStagger) / FlyInDuration, 0, 1);
                var eased = 1 - System.Math.Pow(1 - p, 3);
                y += (1 - eased) * FlyInOffset;
            }
            element.Arrange(new Rect(
                Padding.Left,
                y,
                width,
                ItemHeight));
        }
    }

    protected override void RenderCore(RenderContext ctx)
    {
        ctx.PushClip(new Rect(0, 0, Bounds.Width, Bounds.Height));

        // 选中底色由列表画，行模板不用自己感知选中状态（XAML 模板尤其需要这个）。
        // 用"浅灰底 + 左侧 2px 强调条"而不是整块浅蓝：列表要长时间挂在屏幕上，
        // 蓝底会把注意力一直吸在选中行上（Avalonia 版同款处理）。
        if (SelectedIndex >= 0 && SelectedIndex < Items.Count && _selectionFade > 0.01)
        {
            var y = Padding.Top + SelectedIndex * RowExtent - _offset;
            if (y + ItemHeight > 0 && y < Bounds.Height)
            {
                var rowY = Math.Round(y);
                var theme = Theme.Current;
                var alpha = (byte)Math.Clamp(Math.Round(255 * _selectionFade), 0, 255);

                // 换选中项时底色从 0 淡进来（100ms）：硬切会让"点到了哪一行"像闪一下，
                // 淡入反而更像高亮跟着手指浮上来。
                ctx.FillRoundRect(
                    new Rect(0, rowY, Bounds.Width, ItemHeight),
                    theme.RadiusS,
                    theme.Sunken.WithAlpha(alpha));

                ctx.FillRoundRect(
                    new Rect(0, rowY + Math.Round((ItemHeight - 18) / 2), 2, 18),
                    1,
                    theme.Accent.WithAlpha(alpha));
            }
        }

        foreach (var (index, element) in _ordered)
        {
            if (_flyInElapsed >= 0)
            {
                var p = System.Math.Clamp((_flyInElapsed - System.Math.Min(index, 12) * FlyInStagger) / FlyInDuration, 0, 1);
                if (p <= 0)
                    continue;
                if (p < 1)
                    ctx.PushOpacity(1 - System.Math.Pow(1 - p, 3));
                element.Render(ctx);
                if (p < 1)
                    ctx.Pop();
            }
            else
            {
                element.Render(ctx);
            }
        }

        if (ShowScrollBar && ContentHeight > Bounds.Height + 1)
        {
            var trackHeight = Bounds.Height;
            var thumbHeight = Math.Max(28, trackHeight * Bounds.Height / ContentHeight);
            var ratio = MaxOffset <= 0 ? 0 : _offset / MaxOffset;
            var thumbY = (trackHeight - thumbHeight) * ratio;

            ctx.FillRoundRect(
                new Rect(Bounds.Width - 4, thumbY, 3, thumbHeight),
                2,
                Theme.Current.TextTertiary.Fade(0.3 + _hover * 0.25));
        }

        ctx.Pop();
    }

    public override Element? HitTest(Point point)
    {
        if (!IsVisible || !IsEnabled)
            return null;

        if (!Bounds.Contains(point))
            return null;

        var local = new Point(point.X - Bounds.X, point.Y - Bounds.Y);
        if (local.X < 0 || local.Y < 0 || local.X >= Bounds.Width || local.Y >= Bounds.Height)
            return null;

        // 行内的按钮 / 输入框优先；普通区域交给自己（用来做选中）
        foreach (var (_, element) in _ordered)
        {
            var hit = element.HitTest(local);
            if (hit is null)
                continue;

            for (var cur = hit; cur is not null && !ReferenceEquals(cur, this); cur = cur.Parent)
            {
                if (cur.IsInteractive)
                    return hit;
            }
        }

        return this;
    }

    protected internal override void OnPointerEntered(PointerEventArgs e)
    {
        _hover = 1;
        InvalidateRender();
    }

    protected internal override void OnPointerExited(PointerEventArgs e)
    {
        _hover = 0;
        InvalidateRender();
    }

    protected internal override void OnPointerPressed(PointerEventArgs e)
    {
        if (!e.IsLeftButton)
            return;

        Focus();

        // 右侧 12px 是滚动条区域：拖动它不改变选中
        if (ShowScrollBar && ContentHeight > Bounds.Height + 1 && e.Position.X > Bounds.Width - 14)
        {
            _draggingThumb = true;
            ScrollToRatio(e.Position.Y / Math.Max(1, Bounds.Height));
            return;
        }

        var index = IndexAtY(e.Position.Y);
        if (index >= 0)
            SelectedIndex = index;
    }

    protected internal override void OnPointerMoved(PointerEventArgs e)
    {
        if (_draggingThumb)
            ScrollToRatio(e.Position.Y / Math.Max(1, Bounds.Height));
    }

    protected internal override void OnPointerReleased(PointerEventArgs e) => _draggingThumb = false;

    private void ScrollToRatio(double ratio)
    {
        _target = Math.Clamp(ratio, 0, 1) * MaxOffset;
        _offset = _target;
        InvalidateArrange();
        InvalidateRender();
    }

    protected internal override void OnPointerWheel(PointerEventArgs e)
    {
        if (ContentHeight <= Bounds.Height + 1)
            return;

        e.IsHandled = true;
        _target = Math.Clamp(_target - e.Delta.Y * Step, 0, MaxOffset);
        RequestFrame();
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                e.IsHandled = true;
                SelectedIndex = Math.Min(Items.Count - 1, _selectedIndex + 1);
                break;
            case Key.Up:
                e.IsHandled = true;
                SelectedIndex = Math.Max(0, _selectedIndex - 1);
                break;
            case Key.PageDown:
                e.IsHandled = true;
                SelectedIndex = Math.Min(Items.Count - 1, _selectedIndex + Math.Max(1, (int)(ViewportHeight / RowExtent)));
                break;
            case Key.PageUp:
                e.IsHandled = true;
                SelectedIndex = Math.Max(0, _selectedIndex - Math.Max(1, (int)(ViewportHeight / RowExtent)));
                break;
            case Key.Home:
                e.IsHandled = true;
                SelectedIndex = 0;
                break;
            case Key.End:
                e.IsHandled = true;
                SelectedIndex = Items.Count - 1;
                break;
        }
    }

    private void EnsureVisible(int index)
    {
        if (Bounds.Height <= 0)
        {
            _pendingEnsure = index;
            return;
        }

        var top = Padding.Top + index * RowExtent;
        var bottom = top + ItemHeight;

        if (top - _offset < 0)
            _target = Math.Max(0, top);
        else if (bottom - _offset > Bounds.Height)
            _target = Math.Min(MaxOffset, bottom - Bounds.Height);

        _offset = _target;
        InvalidateArrange();
    }

    public override bool Tick(double dt)
    {
        // 行容器的动画由 VisualRoot 的全树遍历驱动，这里管滚动缓动 + 逐项入场
        var alive = false;

        if (_selectionFade < 1)
        {
            _selectionFade = Math.Min(1, _selectionFade + dt * Motion.SpeedFactor * 10);
            InvalidateRender();
            alive = true;
        }

        if (_flyInElapsed >= 0)
        {
            var max = System.Math.Min(Items.Count - 1, 12) * FlyInStagger + FlyInDuration;
            _flyInElapsed += dt;
            if (_flyInElapsed >= max)
                _flyInElapsed = -1;
            InvalidateArrange();
            InvalidateRender();
            alive = true;
        }

        if (Math.Abs(_target - _offset) > 0.4)
        {
            _offset += (_target - _offset) * Math.Min(1, dt * 20);
            InvalidateArrange();
            InvalidateRender();
            alive = true;
        }
        else if (_offset != _target)
        {
            _offset = _target;
            InvalidateArrange();
            InvalidateRender();
        }

        return alive;
    }
}

/// <summary>下拉选择。点开是一个浮层菜单，键盘上下也能选。</summary>
public class ComboBox : Element
{
    private const string ChevronPath = "M6 9 L10 13 L14 9";
    private const string CheckPath = "M4.5 9.2 L7.6 12.3 L13.5 6.4";

    private int _selectedIndex = -1;
    private bool _hovered;
    private double _hover;

    public ComboBox()
    {
        Focusable = true;
        IsInteractive = true;
        Cursor = CursorKind.Hand;
        Height = 34;
    }

    public IList<string> Items { get; } = new List<string>();

    public string Placeholder { get; set; } = "请选择";

    public double FontSize { get; set; } = 14;

    public Thickness Padding { get; set; } = new Thickness(12, 0);

    public double CornerRadius { get; set; } = 6;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            var next = Items.Count == 0 ? -1 : Math.Clamp(value, -1, Items.Count - 1);
            if (next == _selectedIndex)
                return;

            _selectedIndex = next;
            InvalidateRender();
            SelectionChanged?.Invoke(next);
        }
    }

    public string? SelectedItem
        => _selectedIndex >= 0 && _selectedIndex < Items.Count ? Items[_selectedIndex] : null;

    public event Action<int>? SelectionChanged;

    private TextLayout? _layout;
    private string? _key;

    private TextLayout Layout()
    {
        var text = SelectedItem ?? Placeholder;

        // 文本必须在右侧箭头之前收住：Java 路径这类长文本超出框宽时以省略号截断，
        // 否则会直接压出描边、盖到旁边按钮上。Bounds 在排版后才有值，取不到时先不截。
        var limit = Bounds.Width > 0 ? Math.Max(0, Bounds.Width - Padding.Left - 30) : 0;
        var key = $"{text}\u0001{FontSize}\u0001{limit:0.##}";
        if (_layout is not null && _key == key)
            return _layout;

        _layout = TextLayout.Build(text, FontSize, false, limit, TextWrap.NoWrap, 0, limit > 0);
        _key = key;
        return _layout;
    }

    protected override Size MeasureCore(Size available)
        => new(double.IsInfinity(available.Width) ? 180 : available.Width, 34);

    public override bool Tick(double dt)
    {
        if (Anim.Approach(ref _hover, _hovered ? 1 : 0, dt, 14))
        {
            InvalidateRender();
            return true;
        }

        return false;
    }

    protected internal override void OnPointerEntered(PointerEventArgs e) => _hovered = true;

    protected internal override void OnPointerExited(PointerEventArgs e) => _hovered = false;

    protected internal override void OnPointerReleased(PointerEventArgs e)
    {
        if (e.IsLeftButton)
            Open();
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                e.IsHandled = true;
                SelectedIndex = Math.Min(Items.Count - 1, _selectedIndex + 1);
                break;
            case Key.Up:
                e.IsHandled = true;
                SelectedIndex = Math.Max(0, _selectedIndex - 1);
                break;
            case Key.Enter:
            case Key.Space:
                e.IsHandled = true;
                Open();
                break;
        }
    }

    private void Open()
    {
        if (Items.Count == 0)
            return;

        var menu = new Menu { MinWidth = Math.Max(160, Bounds.Width) };

        for (var i = 0; i < Items.Count; i++)
        {
            var index = i;
            var item = new MenuItem(Items[i])
            {
                IconData = index == _selectedIndex ? CheckPath : null
            };

            item.Click += () => SelectedIndex = index;
            menu.Add(item);
        }

        Overlay.ShowMenu(menu, this, Placement.Bottom, 4);
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var focused = IsFocused;

        // 下拉框和输入框同一套材质：薄玻璃 + 细描边
        Glass.Paint(
            ctx,
            rect,
            CornerRadius,
            GlassSpec.Control(0.16),
            theme.SurfaceAlt.Blend(theme.SurfaceHover, _hover * 0.6));
        ctx.StrokeRoundRect(
            rect,
            CornerRadius,
            focused ? theme.Accent : theme.HairlineStrong,
            1);

        if (focused)
            ctx.StrokeRoundRect(rect.Inflate(2), CornerRadius + 2, theme.AccentSubtle, 2);

        var layout = Layout();
        layout.Draw(
            ctx,
            Padding.Left,
            Math.Round((Bounds.Height - layout.Height) / 2),
            SelectedItem is null ? theme.TextTertiary : theme.TextPrimary);

        Button.DrawInlineIcon(
            ctx,
            ChevronPath,
            new Rect(Bounds.Width - 28, Math.Round((Bounds.Height - 16) / 2), 16, 16),
            theme.TextSecondary);

        DrawFocusRing(ctx, CornerRadius, -1);
    }
}
