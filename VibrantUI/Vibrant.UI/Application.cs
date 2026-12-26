using System.Diagnostics;
using SkiaSharp;
using Vibrant.UI.Platform;

namespace Vibrant.UI;

/// <summary>窗口根。一个窗口一棵树。浮层挂在 <see cref="Overlays"/> 上，永远画在内容之上。</summary>
public sealed class VisualRoot : Element
{
    private bool _needsFrame;
    private readonly List<Element> _overlays = new();

    public Element? Content
    {
        get => _content;
        set
        {
            _content = value;
            if (value is not null)
                value.Parent = this;

            InvalidateMeasure();
        }
    }

    private Element? _content;

    public Color Background { get; set; } = Theme.Current.Canvas;

    public IReadOnlyList<Element> Overlays => _overlays;

    public void RequestFrame() => _needsFrame = true;

    public bool ConsumeFrameRequest()
    {
        var value = _needsFrame;
        _needsFrame = false;
        return value;
    }

    internal void AddOverlay(Element overlay)
    {
        overlay.Parent = this;
        _overlays.Add(overlay);
        InvalidateMeasure();
    }

    internal bool RemoveOverlay(Element overlay)
    {
        if (!_overlays.Remove(overlay))
            return false;

        overlay.Parent = null;
        InvalidateMeasure();
        return true;
    }

    protected override IEnumerable<Element> VisualChildren
    {
        get
        {
            if (_content is not null)
                yield return _content;

            foreach (var overlay in _overlays)
                yield return overlay;
        }
    }

    protected override Size MeasureCore(Size available)
    {
        _content?.Measure(available);

        foreach (var overlay in _overlays)
            overlay.Measure(available);

        return available;
    }

    /// <summary>
    /// 整棵树的动画驱动器。容器自己不实现 Tick，这里统一递归下去，
    /// 免得每个面板都要抄一遍"遍历子元素"。少了这个递归，
    /// 按钮的 hover、列表的滚动缓动、滑块过渡全都不会动。
    /// </summary>
    public override bool Tick(double dt)
    {
        var alive = false;

        // 从子元素开始递归：对自己调用会再进一次 Tick，直接栈溢出
        if (_content is not null)
            TickTree(_content, dt, ref alive);

        foreach (var overlay in _overlays)
            TickTree(overlay, dt, ref alive);

        return alive;
    }

    private static void TickTree(Element element, double dt, ref bool alive)
    {
        foreach (var child in element.TraverseChildren)
            TickTree(child, dt, ref alive);

        if (element.Tick(dt))
            alive = true;
    }

    protected override void ArrangeCore(Rect content)
    {
        _content?.Arrange(content);

        foreach (var overlay in _overlays)
            overlay.Arrange(content);
    }

    protected override void RenderCore(RenderContext ctx)
    {
        if (Background.A > 0)
            ctx.FillRect(new Rect(0, 0, Bounds.Width, Bounds.Height), Background);

        _content?.Render(ctx);

        foreach (var overlay in _overlays)
            overlay.Render(ctx);
    }

    public override Element? HitTest(Point point)
    {
        if (!IsVisible)
            return null;

        // 浮层优先，最后加的在最上面
        for (var i = _overlays.Count - 1; i >= 0; i--)
        {
            var hit = _overlays[i].HitTest(point);
            if (hit is not null)
                return hit;
        }

        return _content?.HitTest(point);
    }
}

/// <summary>
/// 应用宿主：窗口、输入路由、帧循环、焦点、浮层。
///
/// <para>
/// 输入路由只做四件事：找最深的命中元素、维护 hover/捕获、把坐标换成元素局部坐标、
/// 把键盘事件从焦点元素往上冒泡。不做路由事件系统 —— 启动器里没有需要
/// 多层拦截 + 隧道的场景，省下的复杂度换成更少的 bug。
/// </para>
/// </summary>
public sealed class Application
{
    private readonly WindowBackend _window;
    private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _posted = new();
    private readonly List<Popup> _popups = new();

    private Element? _hovered;
    private Element? _captured;
    private bool _painting;
    private Element? _focused;
    private bool _animating;
    private long _lastTick;
    private bool _running;

    private string? _tooltipText;
    private Element? _tooltipOwner;
    private Point _tooltipPoint;
    private double _tooltipTimer;

    public Application(string title, double width = 1000, double height = 680, ChromeStyle chrome = ChromeStyle.Native)
    {
        Current = this;
        Chrome = chrome;

        _window = BackendFactory.Create(title, width, height, chrome);
        _window.Paint += OnPaint;
        _window.Resized += OnResized;
        _window.PointerMoved += OnPointerMoved;
        _window.PointerPressed += OnPointerPressed;
        _window.PointerReleased += OnPointerReleased;
        _window.PointerWheel += OnPointerWheel;
        _window.PointerLeft += OnPointerLeft;
        _window.KeyDown += OnKeyDown;
        _window.KeyUp += OnKeyUp;
        _window.TextInput += OnTextInput;
        _window.CompositionChanged += OnCompositionChanged;
        _window.ChromeHitTest = HitTestChromeRegion;
        _window.CloseRequested += () =>
        {
            // 先问应用层要不要真的关。收进托盘时根节点必须原样留着 ——
            // 以前这里不设防地 Root = null，窗口是藏起来了，但从托盘叫回来只剩一块空白，
            // 用户看到的就是"点了叉，程序好像死了"。
            if (_window.CloseIntercept?.Invoke() == true)
            {
                _window.CloseHandledByApp = true;
                return;
            }

            _window.CloseHandledByApp = false;
            CloseAllPopups();
            Root = null;
        };

        _window.TrayActivated += () => TrayActivated?.Invoke();
        _window.TrayCommandInvoked += id => TrayCommandInvoked?.Invoke(id);

        Theme.Changed += OnThemeChanged;
    }

    public static Application? Current { get; private set; }

    public VisualRoot? Root { get; private set; }

    private int _uiThreadId = -1;

    /// <summary>
    /// 当前线程是不是消息循环所在的那条线程。
    /// 消息循环还没起来时视为 UI 线程（构造阶段都在主线程上，不该阻塞）。
    /// </summary>
    public bool IsUiThread => _uiThreadId < 0 || Environment.CurrentManagedThreadId == _uiThreadId;

    public WindowBackend Window => _window;

    /// <summary>当前平台能不能做系统托盘（Windows 可以，X11 后端暂时没有）。</summary>
    public bool SupportsTray => _window.SupportsTray;

    /// <summary>点托盘图标时触发（应用层把窗口叫回来）。</summary>
    public event Action? TrayActivated;

    /// <summary>点了托盘菜单某一项，参数是菜单项的 Id。</summary>
    public event Action<string>? TrayCommandInvoked;

    /// <summary>
    /// 关窗拦截：返回 true 表示应用自己处理了（收进托盘），框架不销毁窗口。
    /// 后端不支持托盘时设置它没有意义，调用方应先看 <see cref="SupportsTray"/>。
    /// </summary>
    public Func<bool>? CloseIntercept
    {
        get => _window.CloseIntercept;
        set => _window.CloseIntercept = value;
    }

    /// <summary>放托盘图标并挂菜单。<paramref name="icoBytes"/> 为 .ico 文件内容。</summary>
    public void EnableTray(byte[] icoBytes, string tooltip, IReadOnlyList<TrayMenuItem> items)
    {
        _window.SetTrayIcon(icoBytes, tooltip);
        _window.SetTrayMenu(items);
    }

    /// <summary>托盘图标是否真的挂上了（后端不支持托盘时永远是 false）。</summary>
    public bool TrayAttached => _window.TrayAttached;

    /// <summary>从托盘图标弹一条提示。挂不上图标时什么都不做。</summary>
    public void ShowTrayBalloon(string title, string message)
        => _window.ShowTrayBalloon(title, message);

    public void HideToTray() => _window.HideToTray();

    public void ShowFromTray() => _window.ShowFromTray();

    public ChromeStyle Chrome { get; }

    /// <summary>无边框窗口在左侧给系统按钮预留的宽度（macOS 红绿灯）。</summary>
    public double CaptionInsetLeft => _window.CaptionInsetLeft;

    public double Scaling => _window.Scaling;

    public Size ClientSize => _window.ClientSize;

    public Element? FocusedElement => _focused;

    public Element? HoveredElement => _hovered;

    public bool HasPopups => _popups.Count > 0;

    /// <summary>最近一帧的耗时（毫秒），用来做性能自检。</summary>
    public double LastFrameMs { get; private set; }

    public bool IsMaximized => _window.IsMaximized;

    /// <summary>
    /// 窗口真正显示出来之后触发一次。
    ///
    /// <para>
    /// 依赖窗口句柄的东西（托盘图标、剪贴板、任务栏进度）必须等到这时候才做：
    /// <see cref="Run"/> 之前的窗口只是一个还没建出来的壳，后端 <c>_hwnd</c> 还是 0，
    /// 托盘会静默失败。
    /// </para>
    /// </summary>
    public event Action? Shown;

    public void Run(VisualRoot root)
    {
        Root = root;

        // 先把根元素按当前客户区排一遍再让窗口出现。少这一步的话，第一帧可能是
        // "还没排版的半成品"，而后面没有动画时又不会再触发重绘，画面就那样停住。
        Relayout();

        _window.Show();
        _window.Invalidate();

        // 主窗口出场动效：动的是窗口在屏幕上的位置和整窗透明度，界面树不需要配合。
        // 性能模式 /「减少动效」档在后端里就被挡掉了，这里不用判断。
        _window.PlayIntro();

        Shown?.Invoke();

        _uiThreadId = Environment.CurrentManagedThreadId;

        // 让 await 的续体回到这条线程。没有它，续体落在线程池上，
        // 后台拉完数据直接改 ObservableCollection 就会和 UI 线程的遍历撞车。
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new UiSynchronizationContext(this));

        _lastTick = Stopwatch.GetTimestamp();
        _running = true;
        try
        {
            _window.Run(OnFrame);
        }
        finally
        {
            _running = false;
            SynchronizationContext.SetSynchronizationContext(previousContext);
            _uiThreadId = -1;
        }
    }

    /// <summary>按当前客户区尺寸重新测量 / 排布整棵树。</summary>
    public void Relayout()
    {
        if (Root is null)
            return;

        var size = ClientSize;
        Root.InvalidateMeasure();
        Root.Measure(size);
        Root.InvalidateArrange();
        Root.Arrange(new Rect(0, 0, size.Width, size.Height));
    }

    /// <summary>
    /// 布局只在"脏了"的时候跑，靠每个元素自己的 measure/arrange 缓存把代价压到很低。
    /// 少了这一步，控件在 Tick 或绘制里改出来的尺寸/位置要等到窗口 resize 才会生效。
    /// </summary>
    private void UpdateLayout()
    {
        if (Root is null)
            return;

        var size = ClientSize;

        // 客户区尺寸和根元素实际排出来的尺寸对不上，说明中途漏了一次 resize（跨屏 DPI
        // 变化、系统缩放调整都会这样）。这里直接整棵重排一次，画面不用等用户拖窗口才正常。
        if (Math.Abs(Root.Bounds.Width - size.Width) > 0.5 || Math.Abs(Root.Bounds.Height - size.Height) > 0.5)
        {
            Relayout();
            return;
        }

        if (Root.IsMeasureValid && Root.IsArrangeValid)
            return;

        Root.Measure(size);
        Root.InvalidateArrange();
        Root.Arrange(new Rect(0, 0, size.Width, size.Height));
    }

    public void Exit()
    {
        if (!_running)
        {
            _window.Close();
            return;
        }

        _running = false;
        _window.Close();
    }

    public void SetTitle(string title) => _window.SetTitle(title);

    public void Minimize() => _window.Minimize();

    public void ToggleMaximize() => _window.ToggleMaximize();

    /// <summary>把窗口客户区改成指定逻辑尺寸。</summary>
    public void ResizeTo(double width, double height) => _window.SetClientSize(width, height);

    /// <summary>窗口允许缩到的最小尺寸。界面按这个宽度排版，再小就不保证不重叠。</summary>
    public Size MinClientSize
    {
        get => _window.MinClientSize;
        set => _window.MinClientSize = value;
    }

    /// <summary>把当前画面存成 PNG（自检用）。</summary>
    public void SaveScreenshot(string path) => _window.SaveScreenshot(path);

    /// <summary>抓窗口里真正显示的像素（离屏截图走的是重画，两者可能不一样）。</summary>
    public bool CaptureWindow(string path) => _window.SaveWindowCapture(path);

    /// <summary>抓屏幕上窗口客户区那块真实像素（用户眼睛看到的最终结果）。</summary>
    public bool CaptureScreen(string path) => _window.SaveScreenCapture(path);

    /// <summary>抓窗口管理器合成后的位图（最接近用户眼睛看到的结果）。</summary>
    public bool CaptureComposited(string path) => _window.SaveCompositedCapture(path);

    /// <summary>窗口累计重绘次数（Win32 后端才有意义）。</summary>
    public int PaintCount => _window.PaintCount;

    /// <summary>诊断：问系统某个客户区坐标算客户区还是标题栏。</summary>
    public string ProbeHitTest(double x, double y) => _window.ProbeHitTest(x, y);

    /// <summary>诊断：注入一次真实鼠标点击（走 Win32 消息），验证按钮是否真的可点。</summary>
    public bool ProbeClick(double x, double y) => _window.ProbeClick(x, y);

    public void InvalidateImmediately() => _window.Invalidate();

    /// <summary>把动作排到 UI 线程执行（后台线程不能直接碰渲染表面）。</summary>
    public void Post(Action action)
    {
        // 没有消息循环（离屏渲染、启动构造阶段）时直接执行：那些场景里没人消费队列，
        // 入队等于把 await 的续体永久挂住 —— 离屏自检会一直等一张永远不出现在列表里的数据。
        if (!_running)
        {
            action();
            return;
        }

        _posted.Enqueue(action);
        _window.Wake();
    }

    // ===== 焦点 =====

    public void SetFocus(Element? element)
    {
        if (ReferenceEquals(_focused, element))
            return;

        if (element is not null && (!element.Focusable || !element.IsVisible || !element.IsEnabled))
            return;

        _focused?.OnLostFocus();
        _focused = element;
        _focused?.OnGotFocus();
        _focused?.InvalidateRender();
    }

    public void ClearFocus() => SetFocus(null);

    private void MoveFocus(bool forward)
    {
        var scope = _popups.Count > 0 ? (Element)_popups[^1] : Root;
        if (scope is null)
            return;

        var list = new List<Element>();
        scope.CollectFocusable(list);
        if (list.Count == 0)
            return;

        var index = _focused is null ? -1 : list.IndexOf(_focused);
        var next = forward
            ? (index + 1) % list.Count
            : (index - 1 + list.Count) % list.Count;

        if (index < 0)
            next = forward ? 0 : list.Count - 1;

        SetFocus(list[next]);
    }

    // ===== 浮层 =====

    public void ShowPopup(Popup popup)
    {
        if (Root is null)
            return;

        popup.Closed += () => { }; // 占位，保证事件不被裁剪
        _popups.Add(popup);
        Root.AddOverlay(popup);

        Root.InvalidateMeasure();
        Root.Measure(ClientSize);
        Root.InvalidateArrange();
        Root.Arrange(new Rect(0, 0, ClientSize.Width, ClientSize.Height));

        // 弹层的进场动画要靠帧循环推进：不主动要一帧，它会停在"几乎全透明"的第一帧
        Root.RequestFrame();
        _window.Invalidate();
    }

    public void ClosePopup(Popup popup)
    {
        if (!_popups.Remove(popup))
            return;

        Root?.RemoveOverlay(popup);
        popup.RaiseClosed();

        if (Root is not null)
        {
            Root.InvalidateMeasure();
            Root.Measure(ClientSize);
            Root.InvalidateArrange();
            Root.Arrange(new Rect(0, 0, ClientSize.Width, ClientSize.Height));
        }

        _window.Invalidate();
    }

    public void CloseAllPopups()
    {
        HideTooltip();

        for (var i = _popups.Count - 1; i >= 0; i--)
        {
            var popup = _popups[i];
            _popups.RemoveAt(i);
            Root?.RemoveOverlay(popup);
            popup.RaiseClosed();
        }

        if (Root is not null && Root.Overlays.Count == 0)
        {
            Root.InvalidateMeasure();
            _window.Invalidate();
        }
    }

    private void CloseTopPopup()
    {
        if (_popups.Count == 0)
            return;

        ClosePopup(_popups[^1]);
    }

    // ===== 剪贴板 / IME =====

    public string? GetClipboardText() => _window.GetClipboardText();

    public void SetClipboardText(string text) => _window.SetClipboardText(text);

    public void ReportImeCaret(Element element, Point localPoint)
    {
        if (!ReferenceEquals(element, _focused))
            return;

        var origin = element.OriginInRoot();
        _window.SetImeCaret(new Point(origin.X + localPoint.X, origin.Y + localPoint.Y));
    }

    // ===== 主题 =====

    private void OnThemeChanged()
    {
        if (Root is null)
            return;

        Root.Background = Theme.Current.Canvas;
        Root.InvalidateMeasure();
        Root.RequestFrame();
        _window.Invalidate();
    }

    // ===== 帧 =====

    private void OnResized(Size size, double scale)
    {
        if (Root is null)
            return;

        HideTooltip();
        Root.Measure(size);
        Root.InvalidateArrange();
        Root.Arrange(new Rect(0, 0, size.Width, size.Height));
        Root.RequestFrame();
        _window.Invalidate();
    }

    private void OnPaint(SKCanvas canvas, double scale)
    {
        if (Root is null)
            return;

        // 画之前再收敛一次布局。首帧的时序是「先 Window.Show() → 立刻 WM_PAINT」，
        // 这时客户区尺寸可能刚被 DPI 换算过一轮（1180 逻辑 ≠ 1475 物理），
        // 而树还是按旧尺寸排的 —— 屏幕上就会停在"内容缩在左上角"的半成品，
        // 非要拖一下窗口触发 WM_SIZE 才好。这里用当前客户区强制对齐，代价只是一次脏检查。
        if (!_painting)
        {
            _painting = true;
            try
            {
                UpdateLayout();
            }
            finally
            {
                _painting = false;
            }
        }

        var background = Root.Background;
        if (background.A < 255)
            background = background.WithAlpha(255);

        canvas.Clear(RenderContext.ToSk(background));

        var rc = new RenderContext(canvas, scale) { Surface = _window.FrameSurface };
        Root.Render(rc);

        if (rc.Depth != 0)
            Console.WriteLine($"[vui] 帧结束 Push/Pop 不配对：depth={rc.Depth}");
    }

    private bool OnFrame()
    {
        while (_posted.TryDequeue(out var action))
            action();

        // 托盘挂图若因任务栏尚未就绪而失败，在这里低频补挂
        _window.TickTray();

        if (Root is null)
            return false;

        var now = Stopwatch.GetTimestamp();
        var dt = Math.Min(0.06, (now - _lastTick) / (double)Stopwatch.Frequency);
        _lastTick = now;

        UpdateTooltip(dt);

        // 窗口出场动效是后端自己在动（挪窗口位置 + 改整窗透明度），
        // 但它要靠这条帧循环推进 —— 不在这里 tick，飞入会停在半路。
        var intro = _window.TickIntro(dt);

        var requested = Root.ConsumeFrameRequest();
        if (!requested && !_animating && !intro)
            return false;

        var started = Stopwatch.GetTimestamp();
        _animating = Root.Tick(dt);

        // 布局必须在绘制之前收敛。控件在 Tick / 绘制里会 InvalidateMeasure（列表实现行、
        // 文本换行变化都会），但以前只有窗口 resize 才会重新 Measure/Arrange ——
        // 所以首帧排出来的位置会一直挂着，直到用户手动拖一下窗口。
        UpdateLayout();

        _window.Invalidate();
        LastFrameMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;

        return _animating || intro || Root.ConsumeFrameRequest();
    }

    // ===== 悬停提示 =====

    private void UpdateTooltip(double dt)
    {
        if (_tooltipOwner is null)
            return;

        _tooltipTimer += dt;
        if (_tooltipTimer < 0.55 || _tooltipText is not null)
            return;

        _tooltipText = TextTranslate.Apply(_tooltipOwner.ToolTip);

        if (string.IsNullOrEmpty(_tooltipText))
        {
            _tooltipOwner = null;
            return;
        }

        var theme = Theme.Current;
        var label = new TextBlock(_tooltipText, theme.FontCaption)
        {
            Foreground = theme.TextPrimary,
            Wrap = TextWrap.NoWrap
        };

        var card = new Border(label, 0, 6)
        {
            Background = theme.OverlaySurface,
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 5)
        };

        var popup = new Popup
        {
            Child = card,
            AnchorPoint = new Point(_tooltipPoint.X + 14, _tooltipPoint.Y + 18),
            Placement = Placement.Pointer,
            HitTestMode = HitTestMode.None,
            LightDismiss = false,
            CornerRadius = 6,
            ShowShadow = true,

            // 提示是跟着指针走的，再给它加位移会显得一直在抖，只淡入
            Intro = PopupIntro.Fade
        };

        ShowPopup(popup);
        _tooltipPopup = popup;
    }

    private Popup? _tooltipPopup;

    private void HideTooltip()
    {
        _tooltipOwner = null;
        _tooltipTimer = 0;
        _tooltipText = null;

        if (_tooltipPopup is null)
            return;

        var popup = _tooltipPopup;
        _tooltipPopup = null;
        ClosePopup(popup);
    }

    // ===== 输入 =====

    private static Point ToLocal(Element element, Point rootPoint)
    {
        double x = rootPoint.X, y = rootPoint.Y;
        for (var cur = element; cur is not null; cur = cur.Parent)
        {
            x -= cur.Bounds.X;
            y -= cur.Bounds.Y;
        }

        return new Point(x, y);
    }

    private void UpdateHover(Element? hit, Point point, Element? tooltipOwner = null)
    {
        if (ReferenceEquals(hit, _hovered))
        {
            // 悬停目标没变，但提示可能挂在更里层（按钮里的某行文字）—— 顺手更新
            if (tooltipOwner is not null && !string.IsNullOrEmpty(tooltipOwner.ToolTip))
                _tooltipOwner = tooltipOwner;
            return;
        }

        _hovered?.OnPointerExited(new PointerEventArgs());
        _hovered = hit;

        HideTooltip();

        if (hit is null)
            return;

        hit.OnPointerEntered(new PointerEventArgs { Position = ToLocal(hit, point) });
        _window.SetCursor(hit.Cursor);

        var owner = !string.IsNullOrEmpty(tooltipOwner?.ToolTip) ? tooltipOwner : hit;

        if (!string.IsNullOrEmpty(owner.ToolTip))
        {
            _tooltipOwner = owner;
            _tooltipPoint = point;
            _tooltipTimer = 0;
            Root?.RequestFrame();
        }
    }

    private void OnPointerMoved(Point point, bool left, bool right)
    {
        var root = Root;
        if (root is null)
            return;

        if (_captured is not null)
        {
            _captured.OnPointerMoved(new PointerEventArgs
            {
                Position = ToLocal(_captured, point),
                IsLeftButton = left,
                IsRightButton = right
            });
            return;
        }

        var hit = root.HitTest(point);

        // 命中的永远是最深的那一层（卡片里的一行文字、一个图标）。事件要交给
        // 最近的可交互祖先 —— 否则「透明底 + 内容」的按钮只有没被内容盖住的边缘能点，
        // 中间点上去毫无反应（图标 + 两行文字的身份选项就是这样点不中的）。
        var target = InteractiveTarget(hit);

        UpdateHover(target ?? hit, point, hit);
        hit?.OnPointerMoved(new PointerEventArgs
        {
            Position = ToLocal(hit, point),
            IsLeftButton = left,
            IsRightButton = right
        });
    }

    /// <summary>
    /// 从命中元素往上找最近的可交互控件（按钮 / 输入框 / 列表）。不越过弹层与窗口根。
    /// </summary>
    public static Element? InteractiveTarget(Element? hit)
    {
        for (var element = hit; element is not null; element = element.Parent)
        {
            if (element.IsInteractive && element.IsEnabled)
                return element;

            if (element is Popup or VisualRoot)
                break;
        }

        return null;
    }

    private void OnPointerPressed(Point point, bool left, int clickCount)
    {
        var root = Root;
        if (root is null)
            return;

        var rawHit = root.HitTest(point);

        // 点在弹层外面：轻关闭
        if (rawHit is Popup popup)
        {
            if (popup.LightDismiss)
            {
                ClosePopup(popup);
                UpdateHover(null, point);
            }

            return;
        }

        // 内容里的文字 / 图标只是"画"，真正该收事件的控件在它们上层
        var hit = InteractiveTarget(rawHit) ?? rawHit;

        // 内容区的点击要先关掉轻量弹层（菜单点外面就消失）
        if (_popups.Count > 0 && hit is not null && hit.FindAncestor<Popup>() is null)
        {
            CloseAllLightDismissPopups();
        }

        _captured = hit;

        if (hit is not null)
        {
            // 点到可聚焦的元素就移动焦点；点空白处保留原焦点（输入框失焦太容易丢内容）
            if (hit.Focusable)
                SetFocus(hit);

            hit.OnPointerPressed(new PointerEventArgs
            {
                Position = ToLocal(hit, point),
                IsLeftButton = left,
                IsRightButton = !left,
                ClickCount = clickCount
            });
        }
    }

    private void CloseAllLightDismissPopups()
    {
        for (var i = _popups.Count - 1; i >= 0; i--)
        {
            if (_popups[i].LightDismiss)
                ClosePopup(_popups[i]);
        }
    }

    private void OnPointerReleased(Point point, bool left)
    {
        var target = _captured;
        _captured = null;

        target?.OnPointerReleased(new PointerEventArgs
        {
            Position = ToLocal(target, point),
            IsLeftButton = left,
            IsRightButton = !left
        });
    }

    private void OnPointerWheel(Point point, double delta)
    {
        var hit = Root?.HitTest(point);
        if (hit is null)
            return;

        // 滚轮要冒泡：指针多半落在 TextBlock 上，滚动容器是它的祖先。
        // 每一层都拿到"相对自己"的坐标，谁处理了（IsHandled）就停。
        for (var element = hit; element is not null; element = element.Parent)
        {
            var args = new PointerEventArgs
            {
                Position = ToLocal(element, point),
                Delta = new Point(0, delta)
            };

            element.OnPointerWheel(args);
            if (args.IsHandled)
                break;
        }
    }

    private void OnPointerLeft()
    {
        HideTooltip();
        UpdateHover(null, Point.Zero);
    }

    private void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _popups.Count > 0)
        {
            CloseTopPopup();
            e.IsHandled = true;
            return;
        }

        if (e.Key == Key.Tab)
        {
            MoveFocus(!e.Shift);
            e.IsHandled = true;
            return;
        }

        for (var element = _focused; element is not null; element = element.Parent)
        {
            element.OnKeyDown(e);
            if (e.IsHandled)
                return;
        }
    }

    private void OnKeyUp(KeyEventArgs e)
    {
        for (var element = _focused; element is not null; element = element.Parent)
        {
            element.OnKeyUp(e);
            if (e.IsHandled)
                return;
        }
    }

    private void OnTextInput(TextInputEventArgs e)
    {
        if (_focused is null)
            return;

        _focused.OnTextInput(e);
    }

    private void OnCompositionChanged(string text)
    {
        _focused?.OnCompositionChanged(text);
    }

    // ===== 无边框窗口 =====

    private ChromeRegion HitTestChromeRegion(Point point)
    {
        var root = Root;
        if (root is null)
            return ChromeRegion.Client;

        var hit = root.HitTest(point);
        if (hit is null)
            return ChromeRegion.Client;

        if (hit.IsInteractive)
            return ChromeRegion.Client;

        for (var cur = hit; cur is not null; cur = cur.Parent)
        {
            if (cur.IsWindowDragHandle)
                return ChromeRegion.Caption;
        }

        return ChromeRegion.Client;
    }
}
