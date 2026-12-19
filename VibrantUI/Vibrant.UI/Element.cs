namespace Vibrant.UI;

/// <summary>指针事件的载荷。位置相对**收到事件的那个元素**。</summary>
public sealed class PointerEventArgs
{
    public Point Position { get; init; }

    /// <summary>相对于上一次事件的位移（滚轮事件里是滚动量）。</summary>
    public Point Delta { get; init; }

    public bool IsLeftButton { get; init; }
    public bool IsRightButton { get; init; }

    /// <summary>连续点击次数：1 单击、2 双击。</summary>
    public int ClickCount { get; init; } = 1;

    public bool IsHandled { get; set; }
}

public enum HitTestMode
{
    /// <summary>命中自己与子元素。</summary>
    Default,

    /// <summary>跳过自己，直接问子元素（透明容器用）。</summary>
    ChildrenOnly,

    /// <summary>自己不可命中，子元素也不可命中。</summary>
    None
}

/// <summary>鼠标指针形状。后端翻译成平台常量。</summary>
public enum CursorKind
{
    Arrow,
    Hand,
    IBeam,
    SizeNS,
    SizeWE,
    SizeNWSE,
    SizeNESW,
    SizeAll
}

/// <summary>
/// 所有可视元素的基类：负责布局（测量 / 排布）、绘制、命中测试、焦点与指针状态。
///
/// <para>
/// 坐标约定：<see cref="Bounds"/> 相对**直接父级**；<see cref="Render"/> 会先把画布平移到
/// 自己的位置再调 <see cref="RenderCore"/>，所以子类里画的都是"自己的局部坐标"。
/// </para>
/// </summary>
public abstract class Element
{
    private bool _measureValid;
    private bool _arrangeValid;
    private Size _lastAvailable;
    private Rect _lastFinal;

    private double _width = double.NaN;
    private double _height = double.NaN;
    private double _minWidth;
    private double _minHeight;
    private double _maxWidth = double.PositiveInfinity;
    private double _maxHeight = double.PositiveInfinity;
    private Thickness _margin;
    private HAlign _horizontalAlignment = HAlign.Stretch;
    private VAlign _verticalAlignment = VAlign.Stretch;
    private bool _isVisible = true;

    public Element? Parent { get; set; }

    /// <summary>相对父级的最终位置与尺寸。由布局系统写入。</summary>
    public Rect Bounds { get; private set; }

    public Size DesiredSize { get; private set; }

    /// <summary>显式宽度；NaN 表示由内容决定。</summary>
    public double Width
    {
        get => _width;
        set => SetLayout(ref _width, value);
    }

    public double Height
    {
        get => _height;
        set => SetLayout(ref _height, value);
    }

    public double MinWidth
    {
        get => _minWidth;
        set => SetLayout(ref _minWidth, value);
    }

    public double MinHeight
    {
        get => _minHeight;
        set => SetLayout(ref _minHeight, value);
    }

    public double MaxWidth
    {
        get => _maxWidth;
        set => SetLayout(ref _maxWidth, value);
    }

    public double MaxHeight
    {
        get => _maxHeight;
        set => SetLayout(ref _maxHeight, value);
    }

    public Thickness Margin
    {
        get => _margin;
        set => SetLayout(ref _margin, value);
    }

    public HAlign HorizontalAlignment
    {
        get => _horizontalAlignment;
        set => SetLayout(ref _horizontalAlignment, value);
    }

    public VAlign VerticalAlignment
    {
        get => _verticalAlignment;
        set => SetLayout(ref _verticalAlignment, value);
    }

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isVisible == value)
                return;

            _isVisible = value;
            InvalidateMeasure();
            InvalidateRender();
        }
    }

    /// <summary>把子元素 / 自身绘制裁在自己的矩形里。盒子类容器应当打开。</summary>
    public bool ClipToBounds { get; set; }

    /// <summary>禁用后不参与命中测试，也不会获得焦点。</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>可以接受键盘焦点（Tab 会停在它上面）。</summary>
    public bool Focusable { get; set; }

    /// <summary>指针进入时建议的鼠标形状。</summary>
    public CursorKind Cursor { get; set; } = CursorKind.Arrow;

    /// <summary>整体不透明度。0 完全不画也不可命中。</summary>
    public double Opacity { get; set; } = 1;

    private Point _renderOffset;
    private double _renderScale = 1;

    /// <summary>渲染偏移（不参与布局与命中）。入场动效每帧回写，结束归零。</summary>
    public Point RenderOffset
    {
        get => _renderOffset;
        set
        {
            if (_renderOffset != value)
            {
                _renderOffset = value;
                InvalidateRender();
            }
        }
    }

    /// <summary>以自身中心缩放的渲染比例（壁纸呼吸 / 按下回缩）。1 为原样。</summary>
    public double RenderScale
    {
        get => _renderScale;
        set
        {
            if (Math.Abs(_renderScale - value) > 0.0005)
            {
                _renderScale = value;
                InvalidateRender();
            }
        }
    }

    /// <summary>悬停提示。600ms 后浮出。</summary>
    public string? ToolTip { get; set; }

    /// <summary>数据上下文。绑定按"最近的非空祖先"解析。</summary>
    public object? DataContext { get; set; }

    private HashSet<string>? _classes;

    /// <summary>样式类名（XAML 的 Classes="primary large"）。视觉上由控件自己解释。</summary>
    public IReadOnlyCollection<string> Classes
        => (IReadOnlyCollection<string>?)_classes ?? Array.Empty<string>();

    public bool HasClass(string name) => _classes?.Contains(name) == true;

    public void AddClass(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        _classes ??= new HashSet<string>(StringComparer.Ordinal);
        _classes.Add(name.Trim());
    }

    /// <summary>向上找最近一个设置了 DataContext 的祖先。</summary>
    public object? ResolveDataContext()
    {
        for (var cur = this; cur is not null; cur = cur.Parent)
        {
            if (cur.DataContext is not null)
                return cur.DataContext;
        }

        return null;
    }

    /// <summary>遍历用（XAML 绑定需要走完整棵树，但 VisualChildren 是 protected）。</summary>
    internal IEnumerable<Element> TraverseChildren => VisualChildren;

    /// <summary>诊断用：外部遍历子元素。</summary>
    public IEnumerable<Element> TraverseChildrenPublic() => VisualChildren;

    /// <summary>无边框窗口里，这块区域按住可以拖动窗口（标题栏用）。</summary>
    public bool IsWindowDragHandle { get; set; }

    /// <summary>会吃掉指针的元素。标题栏判断"点是否落在按钮上"要看这个。</summary>
    public bool IsInteractive { get; protected set; }

    public HitTestMode HitTestMode { get; set; } = HitTestMode.Default;

    public bool IsMeasureValid => _measureValid;
    public bool IsArrangeValid => _arrangeValid;

    public bool IsFocused => ReferenceEquals(Application.Current?.FocusedElement, this);

    public bool IsHovered => ReferenceEquals(Application.Current?.HoveredElement, this);

    /// <summary>子元素。布局容器覆盖它。</summary>
    protected virtual IEnumerable<Element> VisualChildren => Array.Empty<Element>();

    /// <summary>深度优先遍历全部视觉后代（含模板内容）。应用层用它找页面里的一类控件。</summary>
    public IEnumerable<Element> GetDescendants()
    {
        foreach (var child in VisualChildren)
        {
            yield return child;
            foreach (var inner in child.GetDescendants())
                yield return inner;
        }
    }

    // ===== 布局 =====

    /// <summary>
    /// 改了尺寸 / 边距 / 对齐这类布局属性后调用。
    ///
    /// <para>
    /// **必须同时往下清**：<see cref="Measure"/> 的缓存键只有"可用尺寸"一项，
    /// 父级把可用尺寸改小、但子树拿到的可用尺寸恰好没变时（典型：侧栏 184→48，
    /// 里面的 DockPanel 拿到的仍是整窗尺寸），子树会因为"尺寸没变"直接复用旧结果，
    /// 表现成"改了 Width 不生效，点一下里面的子元素才刷新"。所以先整棵子树标脏，
    /// 再由父级重新测量 —— 子级的脏标记保证它一定会重算。
    /// </para>
    /// </summary>
    public void InvalidateMeasure()
    {
        if (!_measureValid && !_arrangeValid)
            return;

        InvalidateMeasureSubtree();
        Parent?.InvalidateMeasure();
        RequestFrame();
    }

    private void InvalidateMeasureSubtree()
    {
        _measureValid = false;
        _arrangeValid = false;

        foreach (var child in VisualChildren)
        {
            if (child._measureValid || child._arrangeValid)
                child.InvalidateMeasureSubtree();
        }
    }

    /// <summary>布局属性写入：值没变就不做任何事，变了把子树一起标脏。</summary>
    private void SetLayout<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;

        field = value;
        InvalidateMeasure();
    }

    public void InvalidateArrange()
    {
        if (!_arrangeValid)
            return;

        _arrangeValid = false;

        // 向上传播：父级不重新 Arrange，这个元素的新位置永远用不上。
        Parent?.InvalidateArrange();
        RequestFrame();
    }

    public void InvalidateRender() => RequestFrame();

    /// <summary>改完属性统一调这个：既重排也重绘。</summary>
    protected void UpdateLayout()
    {
        InvalidateMeasure();
        InvalidateRender();
    }

    public void Measure(Size available)
    {
        var margin = Margin;
        var avail = new Size(
            double.IsNaN(Width) ? Math.Max(0, available.Width - margin.Left - margin.Right) : Width,
            double.IsNaN(Height) ? Math.Max(0, available.Height - margin.Top - margin.Bottom) : Height);

        // MaxWidth / MaxHeight 必须参与测量，不能等测完再截断：
        // 折行文本（Wrap="Wrap"）拿到的可用宽度如果是整行宽，就永远算不出断点，
        // 结果 DesiredSize 被截成 220 而排版仍是 900 宽的一行 —— 看起来像"没换行还溢出"。
        if (!double.IsPositiveInfinity(MaxWidth))
            avail = avail with { Width = Math.Min(avail.Width, Math.Max(0, MaxWidth)) };
        if (!double.IsPositiveInfinity(MaxHeight))
            avail = avail with { Height = Math.Min(avail.Height, Math.Max(0, MaxHeight)) };

        if (_measureValid && _lastAvailable == avail)
            return;

        _lastAvailable = avail;
        var content = MeasureCore(avail);

        if (!double.IsNaN(Width))
            content = content with { Width = Width };
        if (!double.IsNaN(Height))
            content = content with { Height = Height };

        var w = Math.Max(MinWidth, content.Width + margin.Left + margin.Right);
        var h = Math.Max(MinHeight, content.Height + margin.Top + margin.Bottom);

        DesiredSize = new Size(Math.Min(w, MaxWidth), Math.Min(h, MaxHeight));
        _measureValid = true;
    }

    protected virtual Size MeasureCore(Size available) => Size.Empty;

    public void Arrange(Rect slot)
    {
        // slot 是父容器分给"这个元素 + 它的外边距"的位置；Bounds 只装内容区。
        // margin 留在槽位里、不进 Bounds —— 这样 Render 平移 Bounds 就是内容起点，
        // 不会再出现"分隔线带着 16px margin 一起被涂成灰条"的问题。
        var rect = Align(slot.Deflate(Margin));
        Bounds = rect;

        if (_arrangeValid && _lastFinal == slot)
            return;

        _lastFinal = slot;

        // 传给 ArrangeCore 的是本元素自己的坐标系（左上角 0,0）
        ArrangeCore(new Rect(0, 0, rect.Width, rect.Height));
        _arrangeValid = true;
    }

    /// <summary>
    /// 把槽位收成元素真正占的矩形：显式 Width/Height 优先，其次按对齐方式取 DesiredSize。
    /// 少了这一步，XAML 里写 <c>Width="208"</c> 或 <c>VerticalAlignment="Top"</c> 都不生效
    /// （父容器分多大就占多大），DockPanel 里的侧栏会撑满整个窗口。
    /// </summary>
    private Rect Align(Rect slot)
    {
        var width = double.IsNaN(Width)
            ? HorizontalAlignment == HAlign.Stretch
                ? slot.Width
                : Math.Min(DesiredSize.Width, slot.Width)
            : Math.Min(Width, slot.Width);

        var height = double.IsNaN(Height)
            ? VerticalAlignment == VAlign.Stretch
                ? slot.Height
                : Math.Min(DesiredSize.Height, slot.Height)
            : Math.Min(Height, slot.Height);

        width = Math.Max(0, width);
        height = Math.Max(0, height);

        var x = slot.X + HorizontalAlignment switch
        {
            HAlign.Center => (slot.Width - width) / 2,
            HAlign.Right => slot.Width - width,
            _ => 0
        };

        var y = slot.Y + VerticalAlignment switch
        {
            VAlign.Center => (slot.Height - height) / 2,
            VAlign.Bottom => slot.Height - height,
            _ => 0
        };

        return new Rect(x, y, width, height);
    }

    protected virtual void ArrangeCore(Rect content) { }

    /// <summary>把一个还没被排布过的元素按"内容尺寸"排在自己的左上角（容器兜底用）。</summary>
    protected void ArrangeChild(Element child, Rect slot)
    {
        // 显式 Width/Height 是"内容尺寸"，DesiredSize 已经把它和外边距加在一起；
        // 槽位同样必须包含外边距 —— 否则下面的 Arrange 一扣 Margin 就把元素本身裁短
        // （导航舱 Width=64 + 左边距 12 会被排成 52 宽，而测量时仍按 64 算，内部列宽对不上）。
        var marginW = child.Margin.Left + child.Margin.Right;
        var marginH = child.Margin.Top + child.Margin.Bottom;
        var w = double.IsNaN(child.Width)
            ? Math.Min(child.DesiredSize.Width, slot.Width)
            : child.Width + marginW;
        var h = double.IsNaN(child.Height)
            ? Math.Min(child.DesiredSize.Height, slot.Height)
            : child.Height + marginH;

        if (child.HorizontalAlignment == HAlign.Stretch && double.IsNaN(child.Width))
            w = slot.Width;
        if (child.VerticalAlignment == VAlign.Stretch && double.IsNaN(child.Height))
            h = slot.Height;

        var x = child.HorizontalAlignment switch
        {
            HAlign.Center => slot.X + (slot.Width - w) / 2,
            HAlign.Right => slot.Right - w,
            _ => slot.X
        };

        var y = child.VerticalAlignment switch
        {
            VAlign.Center => slot.Y + (slot.Height - h) / 2,
            VAlign.Bottom => slot.Bottom - h,
            _ => slot.Y
        };

        child.Arrange(new Rect(Math.Round(x), Math.Round(y), Math.Max(0, Math.Round(w)), Math.Max(0, Math.Round(h))));
    }

    // ===== 绘制 =====

    /// <summary>诊断用：发现 Push/Pop 不配对时把元素类型喊出来。</summary>
    internal static Action<string>? RenderImbalance;

    public void Render(RenderContext ctx)
    {
        if (!IsVisible || Opacity <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var depth = ctx.Depth;
        var opacity = Opacity;

        // RenderOffset 只动绘制、不动布局与命中：入场动效（页面滑入 / 列表落定）
        // 每帧回写它，动画结束归零，不残留状态。
        ctx.Push(Bounds.X + _renderOffset.X, Bounds.Y + _renderOffset.Y);

        if (opacity < 1)
            ctx.PushOpacity(opacity);

        // RenderScale 以自身中心缩放（壁纸呼吸、按下回缩都走这条）。
        if (_renderScale != 1)
            ctx.Push(Bounds.Width * (1 - _renderScale) / 2, Bounds.Height * (1 - _renderScale) / 2, _renderScale);

        // 裁剪是可选的：卡片、滚动容器这类"盒子"必须裁住内容，否则窄窗口下
        // 横向排列的子元素会直接画到盒子外面去（看着就是"文字/标签溢出到别处"）。
        var clipped = ClipToBounds;
        if (clipped)
            ctx.PushClip(new Rect(0, 0, Bounds.Width, Bounds.Height));

        RenderCore(ctx);

        if (clipped)
            ctx.Pop();

        if (_renderScale != 1)
            ctx.Pop();

        if (opacity < 1)
            ctx.Pop();

        ctx.Pop();

        if (ctx.Depth != depth)
            RenderImbalance?.Invoke($"{GetType().Name} depth {depth} -> {ctx.Depth}");
    }

    protected virtual void RenderCore(RenderContext ctx) { }

    /// <summary>在自己的坐标系里画焦点框（键盘 Tab 走到时用）。</summary>
    protected void DrawFocusRing(RenderContext ctx, double radius, double inset = 1)
    {
        if (!IsFocused)
            return;

        ctx.StrokeRoundRect(
            new Rect(inset, inset, Math.Max(0, Bounds.Width - inset * 2), Math.Max(0, Bounds.Height - inset * 2)),
            radius,
            Theme.Current.FocusRing,
            2);
    }

    // ===== 命中测试 =====

    /// <summary><paramref name="point"/> 是相对本元素父级的坐标。</summary>
    public virtual Element? HitTest(Point point)
    {
        if (!IsVisible || !IsEnabled || Opacity <= 0 || HitTestMode == HitTestMode.None)
            return null;

        if (!Bounds.Contains(point))
            return null;

        if (HitTestMode == HitTestMode.Default)
        {
            var local = new Point(point.X - Bounds.X, point.Y - Bounds.Y);
            foreach (var child in VisualChildren)
            {
                // 兜底：出现在我的 VisualChildren 里却没接父链的，在这里接上。
                // 父链断掉的后果很隐蔽 —— 命中没问题，但抬起点换算、滚轮冒泡、向上失效全都停在这一层。
                child.Parent ??= this;
                var hit = child.HitTest(local);
                if (hit is not null)
                    return hit;
            }

            return this;
        }

        var childPoint = new Point(point.X - Bounds.X, point.Y - Bounds.Y);
        foreach (var child in VisualChildren)
        {
            child.Parent ??= this;
            var hit = child.HitTest(childPoint);
            if (hit is not null)
                return hit;
        }

        return null;
    }

    /// <summary>本元素左上角在窗口坐标系里的位置（弹层定位、IME 光标定位要用）。</summary>
    public Point OriginInRoot()
    {
        double x = 0, y = 0;
        for (var cur = this; cur is not null; cur = cur.Parent)
        {
            x += cur.Bounds.X;
            y += cur.Bounds.Y;
        }

        return new Point(x, y);
    }

    public Rect BoundsInRoot()
    {
        var origin = OriginInRoot();
        return new Rect(origin.X, origin.Y, Bounds.Width, Bounds.Height);
    }

    public T? FindAncestor<T>() where T : Element
    {
        for (var cur = Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is T match)
                return match;
        }

        return null;
    }

    internal void CollectFocusable(List<Element> list)
    {
        if (!IsVisible || !IsEnabled)
            return;

        if (Focusable && HitTestMode != HitTestMode.None)
            list.Add(this);

        foreach (var child in VisualChildren)
            child.CollectFocusable(list);
    }

    // ===== 焦点 =====

    public void Focus() => Application.Current?.SetFocus(this);

    protected internal virtual void OnGotFocus() { }

    protected internal virtual void OnLostFocus() { }

    // ===== 指针状态（由输入系统调用）=====

    protected internal virtual void OnPointerEntered(PointerEventArgs e) { }
    protected internal virtual void OnPointerExited(PointerEventArgs e) { }
    protected internal virtual void OnPointerMoved(PointerEventArgs e) { }
    protected internal virtual void OnPointerPressed(PointerEventArgs e) { }
    protected internal virtual void OnPointerReleased(PointerEventArgs e) { }

    /// <summary>滚轮：<paramref name="e"/>.Delta.Y 为正表示向上滚（内容上移）。</summary>
    protected internal virtual void OnPointerWheel(PointerEventArgs e) { }

    // ===== 键盘 =====

    protected internal virtual void OnKeyDown(KeyEventArgs e) { }

    protected internal virtual void OnKeyUp(KeyEventArgs e) { }

    protected internal virtual void OnTextInput(TextInputEventArgs e) { }

    /// <summary>输入法组合串（未上屏的预览文本）。空串表示组合结束。</summary>
    protected internal virtual void OnCompositionChanged(string text) { }

    // ===== 动画 =====

    /// <summary>
    /// 每帧调用一次。<paramref name="dt"/> 单位秒。返回 true 表示"还要下一帧"。
    /// 元素开始动画时调 <see cref="RequestFrame"/> 启动帧循环，结束后不再返回 true 即可停表。
    /// </summary>
    public virtual bool Tick(double dt) => false;

    /// <summary>请求下一帧（动画期间每帧都要调用）。</summary>
    protected void RequestFrame()
    {
        var root = this;
        while (root.Parent is not null)
            root = root.Parent;

        (root as VisualRoot)?.RequestFrame();
    }
}

/// <summary>时间插值的小工具。所有控件用它做 hover / 展开 / 滑块过渡。</summary>
public static class Anim
{
    /// <summary>
    /// 指数逼近目标值，返回是否还在动。
    /// <paramref name="speed"/> 是"每秒收敛倍数"，16 约等于 100ms 到位。
    /// </summary>
    public static bool Approach(ref double value, double target, double dt, double speed = 16, double epsilon = 0.002)
    {
        if (Math.Abs(target - value) <= epsilon)
        {
            var changed = value != target;
            value = target;
            return changed;
        }

        value += (target - value) * Math.Min(1, dt * speed);
        return true;
    }

    public static double EaseOut(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);

    public static double Clamp01(double t) => Math.Clamp(t, 0, 1);
}
