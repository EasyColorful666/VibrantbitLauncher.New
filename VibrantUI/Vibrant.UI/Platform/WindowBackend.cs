using SkiaSharp;

namespace Vibrant.UI.Platform;

/// <summary>窗口装饰方式。<see cref="Custom"/> 表示无系统边框，标题栏由界面自己画。</summary>
public enum ChromeStyle
{
    Native,
    Custom
}

/// <summary>无边框窗口的命中分区，后端据此交给系统做拖动 / 缩放。</summary>
public enum ChromeRegion
{
    Client,
    Caption,
    Left,
    Right,
    Top,
    Bottom,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight
}

/// <summary>
/// 窗口后端。把"开窗、收事件、出像素"三件事和平台解耦：
/// 上层只认这个类型，Windows 走 Win32、Linux 走 X11、macOS 走 AppKit。
/// </summary>
public abstract class WindowBackend
{
    public Size ClientSize { get; protected set; }

    public abstract double Scaling { get; }

    /// <summary>系统在左上角占掉的宽度（macOS 红绿灯）。标题栏布局要让出来。</summary>
    public virtual double CaptionInsetLeft => 0;

    public abstract bool IsMaximized { get; }

    /// <summary>系统自带标题栏按钮（macOS 红绿灯）。为 true 时界面不要画最小化 / 关闭。</summary>
    public virtual bool HasNativeCaptionButtons => false;

    /// <summary>无边框窗口问上层"这个点算客户区还是标题栏"。</summary>
    public Func<Point, ChromeRegion>? ChromeHitTest { get; set; }

    /// <summary>
    /// 窗口被要求关闭时的拦截钩子。返回 true 表示"我处理了"（比如收进托盘），
    /// 后端就不销毁窗口。返回 false / 未设置才真正关闭。
    /// </summary>
    /// <remarks>
    /// 钩子由 <see cref="Application"/> 统一调用一次，结果写进 <see cref="CloseHandledByApp"/>；
    /// 后端只看那个标记，不要再自己调一遍 —— 否则"收进托盘"会被执行两次。
    /// </remarks>
    public Func<bool>? CloseIntercept { get; set; }

    /// <summary>
    /// 上层是否已经接管了这次关闭（<see cref="CloseIntercept"/> 返回了 true）。
    /// 后端在 <c>WM_CLOSE</c> 里看到它为 true 就只把窗口藏起来，不销毁。
    /// </summary>
    public bool CloseHandledByApp { get; set; }

    /// <summary>当前平台后端能不能做系统托盘。做不到时应用层要退化成"关闭即退出"。</summary>
    public virtual bool SupportsTray => false;

    /// <summary>点托盘图标（左键单击 / 双击）时触发，应用层据此把窗口叫回来。</summary>
    public event Action? TrayActivated;

    /// <summary>点了托盘菜单里某一项，参数是 <see cref="TrayMenuItem.Id"/>。</summary>
    public event Action<string>? TrayCommandInvoked;

    protected void RaiseTrayActivated() => TrayActivated?.Invoke();

    protected void RaiseTrayCommand(string id) => TrayCommandInvoked?.Invoke(id);

    /// <summary>
    /// 放一个托盘图标。<paramref name="icoBytes"/> 是 .ico 文件内容（Windows 只认这个格式）。
    /// </summary>
    public virtual void SetTrayIcon(byte[] icoBytes, string tooltip) { }

    /// <summary>帧循环里给托盘挂图失败时的低频重试机会（默认无操作）。</summary>
    public virtual void TickTray() { }

    /// <summary>托盘图标是否真的挂上了（Shell_NotifyIcon 成功过）。排查"图标没出现"用。</summary>
    public virtual bool TrayAttached => false;

    /// <summary>设置 / 重建托盘右键菜单（每次右键时也可重新调用）。</summary>
    public virtual void SetTrayMenu(IReadOnlyList<TrayMenuItem> items) { }

    public virtual void RemoveTrayIcon() { }

    /// <summary>从托盘图标弹一条提示（Windows 上是系统通知 / 气泡，别的平台没有）。</summary>
    public virtual void ShowTrayBalloon(string title, string message) { }

    /// <summary>把窗口收进托盘（隐藏，不销毁）。</summary>
    public virtual void HideToTray() { }

    /// <summary>从托盘叫回窗口：还原最小化状态并提到前台。</summary>
    public virtual void ShowFromTray() { }

    public event Action<SKCanvas, double>? Paint;

    /// <summary>离屏重画（截图）期间临时挂上的表面；正常绘制时各后端用自己的后备缓冲。</summary>
    private protected SKSurface? FrameSurfaceHold;

    /// <summary>
    /// 这一帧正在画的那块表面。磨砂玻璃要从它上面回读背后的像素；
    /// 返回 null 表示这个后端给不出像素，玻璃退化成只有染色与高光。
    /// </summary>
    public virtual SKSurface? FrameSurface => FrameSurfaceHold;

    public event Action<Size, double>? Resized;

    public event Action<Point, bool, bool>? PointerMoved;

    /// <summary>参数：位置、是否左键、连击次数。</summary>
    public event Action<Point, bool, int>? PointerPressed;

    public event Action<Point, bool>? PointerReleased;

    public event Action<Point, double>? PointerWheel;

    public event Action? PointerLeft;

    public event Action<KeyEventArgs>? KeyDown;

    public event Action<KeyEventArgs>? KeyUp;

    public event Action<TextInputEventArgs>? TextInput;

    public event Action<string>? CompositionChanged;

    public event Action? CloseRequested;

    protected void RaisePaint(SKCanvas canvas, double scale) => Paint?.Invoke(canvas, scale);

    protected void RaiseResized(Size size, double scale) => Resized?.Invoke(size, scale);

    protected void RaisePointerMoved(Point p, bool left, bool right) => PointerMoved?.Invoke(p, left, right);

    protected void RaisePointerPressed(Point p, bool left, int clickCount = 1) => PointerPressed?.Invoke(p, left, clickCount);

    protected void RaisePointerReleased(Point p, bool left) => PointerReleased?.Invoke(p, left);

    protected void RaisePointerWheel(Point p, double delta) => PointerWheel?.Invoke(p, delta);

    protected void RaisePointerLeft() => PointerLeft?.Invoke();

    protected void RaiseKeyDown(KeyEventArgs e) => KeyDown?.Invoke(e);

    protected void RaiseKeyUp(KeyEventArgs e) => KeyUp?.Invoke(e);

    protected void RaiseTextInput(string text) => TextInput?.Invoke(new TextInputEventArgs { Text = text });

    protected void RaiseComposition(string text) => CompositionChanged?.Invoke(text);

    protected void RaiseCloseRequested() => CloseRequested?.Invoke();

    public abstract void Show();

    /// <summary>
    /// 窗口出场动效（飞入 + 淡入）。由 <see cref="Application"/> 在窗口显示之后调一次。
    ///
    /// <para>
    /// 做在窗口层而不是界面层：动的是窗口在屏幕上的位置与整窗透明度，
    /// 界面树完全不用知道这件事，也就不必为"每一页"再写一遍进场。
    /// 后端做不到（X11 / 离屏）时就什么也不发生。
    /// </para>
    /// </summary>
    public virtual void PlayIntro() { }

    /// <summary>推进出场动效，返回 true 表示还要下一帧。</summary>
    public virtual bool TickIntro(double dt) => false;

    /// <summary>出场动效是否还在播。</summary>
    public virtual bool IntroActive => false;

    /// <summary>消息循环。<paramref name="idle"/> 每轮调一次，返回 true 表示马上还要一帧。</summary>
    public abstract void Run(Func<bool> idle);

    public abstract void Close();

    public abstract void Invalidate();

    /// <summary>
    /// 只叫醒消息循环，不要求立刻重画。后台线程 Post 动作用它 —— 用 Invalidate 叫醒的话，
    /// 窗口会在动作执行前先把旧画面重画一遍，白白多出一整帧开销。
    /// </summary>
    public virtual void Wake() => Invalidate();

    public abstract void SetTitle(string title);

    public abstract void SetCursor(CursorKind cursor);

    public abstract void SetImeCaret(Point clientPoint);

    public abstract void ToggleMaximize();

    public abstract void Minimize();

    /// <summary>改客户区尺寸（逻辑像素）。默认不支持，后端自己覆盖。</summary>
    public virtual void SetClientSize(double width, double height) { }

    public abstract string? GetClipboardText();

    public abstract void SetClipboardText(string text);

    /// <summary>离屏重画一帧并写成 PNG。自检 / 文档截图用，不需要窗口真的可见。</summary>
    public virtual bool SaveScreenshot(string path)
    {
        try
        {
            var size = ClientSize;
            var scale = Scaling;
            var w = Math.Max(1, (int)Math.Round(size.Width * scale));
            var h = Math.Max(1, (int)Math.Round(size.Height * scale));

            using var bitmap = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);

            // 走 surface 而不是裸 canvas：磨砂玻璃要回读像素，SKCanvas 没有这个接口。
            // surface 直接架在 bitmap 的像素上，不额外占内存。
            using var surface = SKSurface.Create(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes);

            if (surface is null)
                return false;

            FrameSurfaceHold = surface;

            try
            {
                var canvas = surface.Canvas;
                canvas.Clear(new SKColor(255, 255, 255));
                canvas.Scale((float)scale);
                RaisePaint(canvas, scale);
                canvas.Flush();
            }
            finally
            {
                FrameSurfaceHold = null;
            }

            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            if (data is null)
                return false;

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllBytes(path, data.ToArray());
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"截图失败：{ex}");
            return false;
        }
    }

    /// <summary>窗口允许被拖到的最小客户区尺寸（逻辑像素）。后端不支持时忽略。</summary>
    public Size MinClientSize { get; set; } = new(760, 520);

    /// <summary>抓窗口里**真正画出来**的像素（而不是离屏重画一遍）。
    /// 排查"离屏截图正常、屏幕上位置不对"这类问题时，两张图一叠就清楚了。</summary>
    public virtual bool SaveWindowCapture(string path) => false;

    /// <summary>抓屏幕上那块客户区像素（桌面合成后的最终结果，不是我们的后备缓冲）。</summary>
    public virtual bool SaveScreenCapture(string path) => false;

    /// <summary>让窗口管理器交出这个窗口合成后的位图（Win32 走 PrintWindow，最接近"用户看到的"）。</summary>
    public virtual bool SaveCompositedCapture(string path) => false;

    /// <summary>窗口累计重绘次数。后端不支持时返回 -1。</summary>
    public virtual int PaintCount => -1;

    /// <summary>
    /// 诊断：拿一个客户区坐标去问系统"这里是客户区还是标题栏"（Win32 走真正的 WM_NCHITTEST）。
    /// 自定义标题栏出问题时，这是唯一能分清"元素树没命中"和"系统把点击吃成拖动"的办法。
    /// </summary>
    public virtual string ProbeHitTest(double x, double y) => string.Empty;

    /// <summary>诊断：往窗口里注入一次真实的按下+抬起（走完整消息路径），用来验证按钮到底点不点得动。</summary>
    public virtual bool ProbeClick(double x, double y) => false;

    private protected static bool EncodeBitmap(SKBitmap bitmap, string path)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        if (data is null)
            return false;

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        File.WriteAllBytes(path, data.ToArray());
        return true;
    }
}
