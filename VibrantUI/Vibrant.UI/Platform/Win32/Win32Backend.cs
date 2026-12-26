using System.Runtime.InteropServices;
using SkiaSharp;
using static Vibrant.UI.Platform.Win32.NativeMethods;

namespace Vibrant.UI.Platform.Win32;

/// <summary>
/// Win32 窗口 + GDI DIB 后备缓冲。
///
/// <para>
/// 渲染路径刻意选了"CPU 位图 + BitBlt"而不是 GPU：启动器这类界面以文字和小色块为主，
/// Skia 的 CPU 光栅化在这个量级上比 D3D/OpenGL 交换链更省事、启动更快，
/// 而且没有显卡驱动兼容问题（低端本 / 虚拟机 / 远程桌面全都一样）。
/// </para>
/// <para>
/// 无边框模式走 WM_NCCALCSIZE 归零 + WM_NCHITTEST 自己判边界：
/// 保留 WS_THICKFRAME 才能拿到系统的拖边缩放与 DWM 阴影，只是把标题栏交给界面去画。
/// </para>
/// </summary>
public sealed class Win32Backend : WindowBackend
{
    private const string ClassName = "VibrantUI.HostWindow";
    private static readonly WndProc ProcDelegate = WindowProc;
    private static Win32Backend? _instance;
    private static bool _classRegistered;
    private static IntPtr _arrowCursor;

    private readonly string _title;
    private readonly double _initialWidth;
    private readonly double _initialHeight;
    private readonly ChromeStyle _chrome;

    private IntPtr _hwnd;
    private IntPtr _memDc;
    private IntPtr _dib;
    private IntPtr _oldBitmap;
    private IntPtr _bits;

    /// <summary>从 exe 里取出来的大小两枚窗口图标。留着不释放，见 <see cref="ApplyWindowIcons"/>。</summary>
    private IntPtr _iconLarge;
    private IntPtr _iconSmall;
    private SKSurface? _surface;
    private int _pixelWidth;
    private int _pixelHeight;
    private double _scale = 1;
    private bool _closed;
    private bool _trackingLeave;
    private bool _cornerRegionApplied;
    private CursorKind _cursor = CursorKind.Arrow;
    private Point _imeCaret;

    private long _lastClickTicks;
    private Point _lastClickPoint;
    private int _clickCount;
    private int _diagLines;
    private int _paintCount;

    // ===== 托盘 =====
    private const uint TrayCallbackMessage = WM_APP + 1;
    private const uint TrayIconId = 1;

    private IntPtr _trayIcon;
    private bool _trayAdded;
    private string _trayTooltip = "Vibrantbit Launcher";
    private IReadOnlyList<TrayMenuItem> _trayMenu = Array.Empty<TrayMenuItem>();

    /// <summary>图标/菜单已经给了，但窗口句柄还没建出来（Shell_Start 早于建窗）。</summary>
    private bool _trayPending;
    private string? _trayIconFile;
    private long _lastTrayRetry;

    /// <summary>通知区域重建广播（<c>TaskbarCreated</c>）。0 表示还没问系统要过。</summary>
    private static uint _taskbarCreatedMessage;

    // ===== 出场动效 =====
    private bool _introActive;
    private bool _introLayered;
    private double _introT;
    private RECT _introFrom;
    private RECT _introTo;

    /// <summary>自检用：窗口一共真正重绘过几次。小于 2 说明画面很可能停在首帧半成品上。</summary>
    public override int PaintCount => _paintCount;

    public override string ProbeHitTest(double x, double y)
    {
        if (_hwnd == IntPtr.Zero)
            return "no-hwnd";

        var screen = new POINT { X = (int)Math.Round(x * _scale), Y = (int)Math.Round(y * _scale) };
        ClientToScreen(_hwnd, ref screen);

        var lParam = new IntPtr((screen.Y << 16) | (screen.X & 0xFFFF));
        var code = SendMessage(_hwnd, WM_NCHITTEST, IntPtr.Zero, lParam).ToInt64();

        return code switch
        {
            HTCLIENT => "HTCLIENT(1)",
            HTCAPTION => "HTCAPTION(2)",
            HTLEFT => "HTLEFT(10)",
            HTRIGHT => "HTRIGHT(11)",
            HTTOP => "HTTOP(12)",
            HTBOTTOM => "HTBOTTOM(15)",
            _ => $"HT{code}"
        };
    }

    public override bool ProbeClick(double x, double y)
    {
        if (_hwnd == IntPtr.Zero)
            return false;

        // WM_LBUTTONDOWN/UP 的 lParam 是客户区物理像素（不是屏幕坐标，也不是逻辑坐标）
        var clientX = (int)Math.Round(x * _scale);
        var clientY = (int)Math.Round(y * _scale);
        var lParam = new IntPtr((clientY << 16) | (clientX & 0xFFFF));

        // 先走一次移动，和真实鼠标一样（hover 状态、tooltip 都靠它）
        SendMessage(_hwnd, WM_MOUSEMOVE, IntPtr.Zero, lParam);
        SendMessage(_hwnd, WM_LBUTTONDOWN, new IntPtr(1), lParam);
        SendMessage(_hwnd, WM_LBUTTONUP, IntPtr.Zero, lParam);
        return true;
    }

    public Win32Backend(string title, double width, double height, ChromeStyle chrome)
    {
        _title = title;
        _initialWidth = width;
        _initialHeight = height;
        _chrome = chrome;
    }

    public override double Scaling => _scale;

    public override bool IsMaximized => _hwnd != IntPtr.Zero && IsZoomed(_hwnd);

    public override void Show()
    {
        if (_instance is not null)
            throw new InvalidOperationException("同一进程只允许一个窗口后端");

        SetProcessDpiAwarenessContext(new IntPtr(-4));

        var hInstance = GetModuleHandle(null);
        if (!_classRegistered)
        {
            _arrowCursor = LoadCursor(IntPtr.Zero, IDC_ARROW);

            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                style = 0x0003, // CS_HREDRAW | CS_VREDRAW
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(ProcDelegate),
                hInstance = hInstance,
                hCursor = _arrowCursor,
                hbrBackground = IntPtr.Zero,
                lpszClassName = ClassName
            };

            RegisterClassEx(ref wc);
            _classRegistered = true;
        }

        var screenW = GetSystemMetrics(SM_CXSCREEN);
        var screenH = GetSystemMetrics(SM_CYSCREEN);

        // 工作区（扣掉任务栏）而不是整块屏幕：窗口按"整屏居中"摆时，
        // 780 逻辑高在 150% 缩放下是 1170 物理像素，比 1080p 屏幕还高，
        // 于是上下都出屏 —— 这正是"界面显示不全、拖一下窗口大小就恢复"的成因。
        var work = GetWorkAreaPx();
        var workW = Math.Max(320, work.Right - work.Left);
        var workH = Math.Max(240, work.Bottom - work.Top);

        // 初始尺寸是逻辑像素：先按系统 DPI 换成物理像素，否则 125% / 150% 的机器上
        // 窗口会比预期小一圈（1080 逻辑变成 864 逻辑）。
        var dpi = GetDpiForSystem();
        if (dpi == 0)
            dpi = 96;

        // VUI_SCALE 只用于排障：强制成 1.25 / 1.5 就能在高 DPI 机器上复现缩放相关的布局问题。
        if (double.TryParse(Environment.GetEnvironmentVariable("VUI_SCALE"), out var forcedScale)
            && forcedScale >= 0.5 && forcedScale <= 4)
            dpi = (uint)Math.Round(96 * forcedScale);

        var scale = Math.Max(1, dpi / 96.0);
        var pxWidth = (int)Math.Round(_initialWidth * scale);
        var pxHeight = (int)Math.Round(_initialHeight * scale);

        // 永远不让窗口首次出现就超出工作区：宁可小一圈，也不能让标题栏和侧栏落到屏幕外面。
        // 留 16 物理像素的边，避免边框/圆角正好贴住屏幕边缘。
        var maxW = Math.Max(320, workW - 16);
        var maxH = Math.Max(240, workH - 40);
        var clamped = pxWidth > maxW || pxHeight > maxH;
        pxWidth = Math.Min(pxWidth, maxW);
        pxHeight = Math.Min(pxHeight, maxH);

        var style = WS_CLIPCHILDREN | (_chrome == ChromeStyle.Custom
            ? WS_POPUP | WS_THICKFRAME | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX
            : WS_OVERLAPPEDWINDOW);

        int winW, winH;
        if (_chrome == ChromeStyle.Custom)
        {
            winW = pxWidth;
            winH = pxHeight;
        }
        else
        {
            var rect = new RECT { Right = pxWidth, Bottom = pxHeight };
            AdjustWindowRectExForDpi(ref rect, (uint)style, false, 0, dpi);
            winW = rect.Right - rect.Left;
            winH = rect.Bottom - rect.Top;
        }

        _instance = this;

        _hwnd = CreateWindowEx(
            0, ClassName, _title, (uint)style,
            work.Left + Math.Max(0, (workW - winW) / 2),
            work.Top + Math.Max(0, (workH - winH) / 2),
            winW, winH, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
            throw new InvalidOperationException($"创建窗口失败，错误码 {Marshal.GetLastWin32Error()}");

        ApplyWindowIcons(hInstance);

        _scale = scale;
        EnsureSurface();
        ApplyWindowCorner();

        ShowWindow(_hwnd, SW_SHOW);
        UpdateWindow(_hwnd);
        SetForegroundWindow(_hwnd);

        // 通知区域被重启后系统会广播这条消息，图标得重新 ADD 一次。
        // 消息号运行时才分配，所以在这里问一次、留在静态字段里给 WndProc 用。
        _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");

        // 托盘是在 Shell.Start() 里挂的，那时窗口还没建（_hwnd 是 0），
        // Shell_NotifyIcon 需要窗口句柄，所以那时候挂不上。窗口一建好就补一次。
        if (_trayPending)
            UpdateTrayIcon();

        // 排障用：把窗口压到最顶层，这样抓屏幕拿到的就是"不被别的窗口遮挡"的真实画面
        if (Environment.GetEnvironmentVariable("VUI_TOPMOST") == "1")
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

        LogDiag($"start sysDpi={dpi} scale={_scale:0.###} req={_initialWidth}x{_initialHeight} "
                + $"win={winW}x{winH} logical={ClientSize} screen={screenW}x{screenH} "
                + $"work={work.Left},{work.Top},{work.Right},{work.Bottom} clamped={clamped}");

        if (Environment.GetEnvironmentVariable("VUI_DEBUG") == "1")
        {
            GetClientRect(_hwnd, out var dbg);

            // 标题一定要读回来确认：任务栏悬停、Alt+Tab 显示的都是窗口标题，
            // 只要有一个字符不对，整个应用在系统眼里就是另一个名字。
            var titleBuf = new System.Text.StringBuilder(256);
            GetWindowTextW(_hwnd, titleBuf, 256);
            var clsBuf = new System.Text.StringBuilder(256);
            GetClassNameW(_hwnd, clsBuf, 256);

            Console.WriteLine($"[vui] sysDpi={dpi} scale={_scale} req={_initialWidth}x{_initialHeight} win={winW}x{winH} client={dbg.Right - dbg.Left}x{dbg.Bottom - dbg.Top} logical={ClientSize}");
            Console.WriteLine($"[vui] title req=[{_title}] len={_title.Length} readback=[{titleBuf}] cls=[{clsBuf}]");
            Console.WriteLine($"[vui] icons large={_iconLarge} small={_iconSmall}");
        }
    }

    public override bool SupportsTray => true;

    // ===== 主窗口出场：飞入 + 淡入 =====

    public override bool IntroActive => _introActive;

    /// <summary>
    /// 从右下斜着飞进来，同时整窗由透变实。
    ///
    /// <para>
    /// 用分层窗口（<c>WS_EX_LAYERED</c> + <c>LWA_ALPHA</c>）做透明度：我们自己的像素是
    /// BitBlt 上去的，系统不参与合成，只有分层窗口能让整块画面统一变淡。
    /// 动的是**窗口在屏幕上的位置**，界面树完全不知情 —— 这样每一页都不必再写一遍进场。
    /// </para>
    /// </summary>
    public override void PlayIntro()
    {
        if (_hwnd == IntPtr.Zero || _closed || _introActive)
            return;

        // 性能模式 / 减少动效 / 离屏截图：直接落定，别留中间态
        if (!Motion.AnimationEnabled || !Motion.MovementEnabled || Motion.Instant)
            return;

        if (!GetWindowRect(_hwnd, out var rect))
            return;

        // 位移按缩放折算：150% 缩放下 40 逻辑像素才是 40，否则只是屏幕上的 27 像素，看不出来
        var dx = (int)Math.Round(44 * Math.Max(1, _scale));
        var dy = (int)Math.Round(34 * Math.Max(1, _scale));

        _introTo = rect;
        _introFrom = new RECT
        {
            Left = rect.Left + dx,
            Top = rect.Top + dy,
            Right = rect.Right + dx,
            Bottom = rect.Bottom + dy
        };

        _introT = 0;
        _introActive = true;
        _introLayered = EnableLayered(true);

        // 先挪到起点、再压到近乎透明，然后才开始计时：顺序反了会先闪一帧全不透明的窗口
        SetWindowPos(_hwnd, IntPtr.Zero, _introFrom.Left, _introFrom.Top, 0, 0,
            SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

        if (_introLayered)
            SetLayeredWindowAttributes(_hwnd, 0, 24, LWA_ALPHA);
    }

    public override bool TickIntro(double dt)
    {
        if (!_introActive)
            return false;

        // 窗口一被最大化 / 拖过尺寸，起点就作废了，直接落定
        if (_hwnd == IntPtr.Zero || _closed || IsZoomed(_hwnd))
        {
            EndIntro();
            return false;
        }

        // 300ms 一档，速度倍率调快时同步缩短
        var duration = Math.Max(0.12, 0.30 / Math.Max(0.25, Motion.SpeedFactor));
        _introT = Math.Min(1, _introT + dt / duration);

        var k = Anim.EaseOut(_introT);

        var x = (int)Math.Round(_introFrom.Left + (_introTo.Left - _introFrom.Left) * k);
        var y = (int)Math.Round(_introFrom.Top + (_introTo.Top - _introFrom.Top) * k);

        SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0,
            SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

        if (_introLayered)
            SetLayeredWindowAttributes(_hwnd, 0, (byte)Math.Clamp(Math.Round(255 * k), 0, 255), LWA_ALPHA);

        if (_introT >= 1)
        {
            EndIntro();
            return false;
        }

        return true;
    }

    private void EndIntro()
    {
        _introActive = false;
        _introT = 1;

        if (_hwnd != IntPtr.Zero && !_closed)
        {
            SetWindowPos(_hwnd, IntPtr.Zero, _introTo.Left, _introTo.Top, 0, 0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

            if (_introLayered)
                SetLayeredWindowAttributes(_hwnd, 0, 255, LWA_ALPHA);
        }

        // 分层样式一定要摘掉：留着的话窗口归 DWM 合成，ClearType 全没了，文字会发灰
        if (_introLayered)
        {
            EnableLayered(false);
            _introLayered = false;
        }
    }

    private bool EnableLayered(bool on)
    {
        if (_hwnd == IntPtr.Zero)
            return false;

        var style = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        var wanted = on
            ? style | WS_EX_LAYERED
            : style & ~(long)WS_EX_LAYERED;

        if (wanted == style)
            return on;

        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(wanted));
        return on;
    }

    public override void SetTrayIcon(byte[] icoBytes, string tooltip)
    {
        // LoadImage 只认磁盘上的 .ico：写到临时文件再加载，图标本体还是应用自带的那份
        if (icoBytes is { Length: > 0 })
        {
            var file = Path.Combine(Path.GetTempPath(), "vibrantui-tray.ico");
            try
            {
                File.WriteAllBytes(file, icoBytes);
                var icon = LoadImageW(IntPtr.Zero, file, IMAGE_ICON, 0, 0, LR_LOADFROMFILE | LR_DEFAULTSIZE);
                if (icon != IntPtr.Zero)
                {
                    if (_trayIcon != IntPtr.Zero)
                        DestroyIcon(_trayIcon);
                    _trayIcon = icon;
                    _trayIconFile = file;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"托盘图标写入失败：{ex.Message}");
            }
        }

        if (_trayIcon == IntPtr.Zero)
            _trayIcon = LoadIconW(IntPtr.Zero, IDI_APPLICATION);

        _trayTooltip = string.IsNullOrWhiteSpace(tooltip) ? _title : tooltip;

        // 上次进程被强杀 / 资源管理器重建 / 替换 exe 后，通知区域里可能还留着同 uID 的
        // 旧登记（幽灵图标），直接 NIM_ADD 会被系统当成重复项吞掉。先清一遍再挂。
        ClearStaleTrayIcon();

        _trayPending = true;
        UpdateTrayIcon();
    }

    public override bool TrayAttached => _trayAdded;

    /// <summary>清掉同一 (hWnd, uID) 可能残留的旧托盘登记，失败当作没登记过。</summary>
    private void ClearStaleTrayIcon()
    {
        if (_hwnd == IntPtr.Zero)
            return;

        var data = new NOTIFYICONDATA
        {
            hWnd = _hwnd,
            uID = TrayIconId,
            szTip = string.Empty,
            szInfo = string.Empty,
            szInfoTitle = string.Empty
        };
        data.cbSize = Marshal.SizeOf<NOTIFYICONDATA>();
        Shell_NotifyIconW(NIM_DELETE, ref data);
        _trayAdded = false;
    }

    /// <summary>
    /// 挂图标失败（任务栏还没起来、通知区域刚重建）时逐帧低频补挂，
    /// 直到 Shell_NotifyIconW 成功；成功后几乎没有开销。
    /// </summary>
    public override void TickTray()
    {
        if (!_trayPending || _hwnd == IntPtr.Zero || _trayIcon == IntPtr.Zero)
            return;

        var now = Environment.TickCount64;
        if (now - _lastTrayRetry < 400)
            return;

        _lastTrayRetry = now;
        UpdateTrayIcon();
    }

    public override SKSurface? FrameSurface => FrameSurfaceHold ?? _surface;

    public override void SetTrayMenu(IReadOnlyList<TrayMenuItem> items)
        => _trayMenu = items ?? Array.Empty<TrayMenuItem>();

    private void UpdateTrayIcon()
    {
        if (_hwnd == IntPtr.Zero || _trayIcon == IntPtr.Zero)
            return;

        var data = new NOTIFYICONDATA
        {
            hWnd = _hwnd,
            uID = TrayIconId,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = TrayCallbackMessage,
            hIcon = _trayIcon,
            szTip = _trayTooltip.Length > 120 ? _trayTooltip[..120] : _trayTooltip,
            dwState = 0,
            dwStateMask = NIS_HIDDEN,
            szInfo = string.Empty,
            szInfoTitle = string.Empty
        };
        data.cbSize = Marshal.SizeOf<NOTIFYICONDATA>();

        if (Shell_NotifyIconW(_trayAdded ? NIM_MODIFY : NIM_ADD, ref data))
        {
            _trayAdded = true;
            _trayPending = false;
        }
        else
        {
            // 通知区域被资源管理器重建过、或任务栏还没起来时会失败，TickTray 会继续补挂
            _trayPending = true;
            System.Diagnostics.Trace.WriteLine(
                $"Shell_NotifyIcon 失败（{(_trayAdded ? "MODIFY" : "ADD")}），图标可能没出现");
        }
    }

    /// <summary>通知区域重建后把图标重新挂上（图标句柄还在，只是系统那边丢了登记）。</summary>
    private void RecoverTrayIcon()
    {
        if (_trayIcon == IntPtr.Zero)
            return;

        _trayAdded = false;
        UpdateTrayIcon();

        System.Diagnostics.Trace.WriteLine($"通知区域重建，托盘图标{(_trayAdded ? "已重新挂上" : "仍然挂不上")}");
    }

    /// <summary>
    /// 从托盘图标弹一条提示（Win10/11 上是系统通知，Win7 上是气泡）。
    ///
    /// <para>
    /// 专门用来回答"托盘到底挂上没挂上"：Windows 11 默认把新应用的图标收进
    /// 任务栏右下角的 <c>^</c> 里，用户看不到图标就会以为托盘功能没做。
    /// 弹一次提示比在文档里写十遍"它在溢出区"有用。
    /// </para>
    /// </summary>
    public override void ShowTrayBalloon(string title, string message)
    {
        if (_hwnd == IntPtr.Zero || !_trayAdded)
            return;

        var data = new NOTIFYICONDATA
        {
            hWnd = _hwnd,
            uID = TrayIconId,
            uFlags = NIF_INFO,
            szTip = string.Empty,
            szInfo = message.Length > 250 ? message[..250] : message,
            szInfoTitle = title.Length > 60 ? title[..60] : title,
            uTimeout = TrayBalloonTimeout,
            dwInfoFlags = NIIF_INFO
        };
        data.cbSize = Marshal.SizeOf<NOTIFYICONDATA>();

        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    public override void RemoveTrayIcon()
    {
        _trayPending = false;

        if (!_trayAdded)
            return;

        var data = new NOTIFYICONDATA
        {
            hWnd = _hwnd,
            uID = TrayIconId,
            szTip = string.Empty,
            szInfo = string.Empty,
            szInfoTitle = string.Empty
        };
        data.cbSize = Marshal.SizeOf<NOTIFYICONDATA>();
        Shell_NotifyIconW(NIM_DELETE, ref data);
        _trayAdded = false;

        if (_trayIcon != IntPtr.Zero)
        {
            DestroyIcon(_trayIcon);
            _trayIcon = IntPtr.Zero;
        }

        if (_trayIconFile is not null)
        {
            try { File.Delete(_trayIconFile); } catch { /* 临时文件删不掉不影响运行 */ }
            _trayIconFile = null;
        }
    }

    public override void HideToTray()
    {
        if (_hwnd == IntPtr.Zero)
            return;

        ShowWindow(_hwnd, SW_HIDE);
        UpdateTrayIcon();
    }

    public override void ShowFromTray()
    {
        if (_hwnd == IntPtr.Zero)
            return;

        if (IsIconic(_hwnd))
            ShowWindow(_hwnd, SW_RESTORE);
        else
            ShowWindow(_hwnd, SW_SHOW);

        SetForegroundWindow(_hwnd);
        Invalidate();
    }

    /// <summary>右键托盘图标：弹出菜单，选中项通过 TrayCommandInvoked 回调。</summary>
    private void ShowTrayMenu()
    {
        if (_trayMenu.Count == 0)
            return;

        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
            return;

        try
        {
            // 1000 起编：0 在 TrackPopupMenu 里表示"用户没选"
            var index = 0;
            foreach (var item in _trayMenu)
            {
                if (item.IsSeparator)
                {
                    AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
                    continue;
                }

                // 勾选项与灰掉的项都只是菜单标志位：原生菜单没有"控件状态"这一说
                var flags = MF_STRING;
                if (item.Checked)
                    flags |= MF_CHECKED;
                if (!item.IsEnabled)
                    flags |= MF_GRAYED;

                AppendMenuW(menu, flags, (UIntPtr)(uint)(1000 + index), item.Text);
                index++;
            }

            GetCursorPos(out var pt);

            // 菜单弹出前要把窗口提到前台，否则点空白处菜单不会消失
            SetForegroundWindow(_hwnd);
            var picked = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.X, pt.Y, 0, _hwnd, IntPtr.Zero);
            if (picked >= 1000)
            {
                var target = _trayMenu.Where(i => !i.IsSeparator).ElementAtOrDefault(picked - 1000);
                if (target is not null)
                    RaiseTrayCommand(target.Id);
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    /// <summary>
    /// 把程序自带的图标挂到窗口上（大图标给任务栏 / Alt+Tab，小图标给悬停缩略图的角标）。
    ///
    /// <para>
    /// 光写 <c>ApplicationIcon</c>（PE 资源里的图标）只够任务栏用 —— 那是 explorer 自己去
    /// exe 里取的。<b>窗口的 ICON_SMALL 不设</b>，悬停预览左上角和 Alt+Tab 里的小图就会退成
    /// 系统默认的空白文档图标。这里从 exe 里把大小两枚都取出来，用 WM_SETICON 交给窗口。
    /// </para>
    ///
    /// <para>
    /// 句柄故意不 DestroyIcon：窗口销毁时系统会回收。提前释放会让已经画出来的任务栏图标变白块。
    /// </para>
    /// </summary>
    private void ApplyWindowIcons(IntPtr hInstance)
    {
        IntPtr large = IntPtr.Zero;
        IntPtr small = IntPtr.Zero;
        uint count = 0;

        // 优先用进程自己的 exe：单文件发布时图标就在它里面，和任务栏大图标是同一张。
        var path = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(path))
            count = ExtractIconExW(path!, 0, out large, out small, 1);

        if (count == 0)
        {
            // 开发时宿主是 dotnet.exe，取不到我们的图标就退回模块句柄。
            if (ExtractIconExW($"{hInstance}", 0, out large, out small, 1) == 0)
                return;
        }

        _iconLarge = large;
        _iconSmall = small;

        if (large != IntPtr.Zero)
            SendMessage(_hwnd, WM_SETICON, new IntPtr(ICON_BIG), large);

        if (small != IntPtr.Zero)
            SendMessage(_hwnd, WM_SETICON, new IntPtr(ICON_SMALL), small);
    }

    public override void SetTitle(string title) => SetWindowText(_hwnd, title);

    // ===== 窗口圆角 =====

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmcpDoNotRound = 1;
    private const int DwmcpRound = 2;
    private const int CornerRadiusDip = 10;

    /// <summary>
    /// 自绘无边框窗口的圆角：Win11 交给 DWM 做（带抗锯齿，最大化自动变直角），
    /// Win10 没有这条属性，退回用 GDI 圆角区域裁剪。两条路都失败也只当没圆角，不影响窗口。
    /// </summary>
    private void ApplyWindowCorner()
    {
        if (_hwnd == IntPtr.Zero || _chrome != ChromeStyle.Custom)
            return;

        var round = !IsZoomed(_hwnd);
        var pref = round ? DwmcpRound : DwmcpDoNotRound;
        var hr = DwmSetWindowAttribute(_hwnd, DwmwaWindowCornerPreference, ref pref, sizeof(int));

        if (hr == 0)
        {
            // Win11 已经接管；如果之前走过 Win10 的区域裁剪，要摘掉
            if (_cornerRegionApplied)
            {
                SetWindowRgn(_hwnd, IntPtr.Zero, true);
                _cornerRegionApplied = false;
            }

            return;
        }

        if (!round)
        {
            if (_cornerRegionApplied)
            {
                SetWindowRgn(_hwnd, IntPtr.Zero, true);
                _cornerRegionApplied = false;
            }

            return;
        }

        GetWindowRect(_hwnd, out var rect);
        var w = Math.Max(1, rect.Right - rect.Left);
        var h = Math.Max(1, rect.Bottom - rect.Top);
        var radius = Math.Max(4, (int)Math.Round(CornerRadiusDip * Math.Max(1, _scale)));
        var rgn = CreateRoundRectRgn(0, 0, w + 1, h + 1, radius * 2, radius * 2);
        if (rgn == IntPtr.Zero)
            return;

        if (SetWindowRgn(_hwnd, rgn, true) == 0)
        {
            DeleteObject(rgn);
            return;
        }

        _cornerRegionApplied = true;
    }

    public override void Invalidate() => InvalidateRect(_hwnd, IntPtr.Zero, false);

    public override void Wake()
    {
        if (_hwnd != IntPtr.Zero)
            PostMessageW(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
    }

    public override void Run(Func<bool> idle)
    {
        while (!_closed)
        {
            var hadMessage = false;
            while (PeekMessage(out var msg, IntPtr.Zero, 0, 0, PM_REMOVE))
            {
                hadMessage = true;
                if (msg.message == WM_QUIT)
                {
                    _closed = true;
                    break;
                }

                TranslateMessage(ref msg);
                DispatchMessage(ref msg);

                if (msg.message == WM_PAINT)
                    break;
            }

            if (_closed)
                break;

            // 画完一帧就回去跑 idle()（排空投递队列 + 推进动画 + 消费帧请求）。
            // 不能在这里把队列里的消息一口气全处理完：动态壁纸每 40ms 就要一帧，
            // 而一帧画 50ms 时 WM_PAINT 永远排不完，OnFrame 会被饿死 ——
            // 表现就是壁纸时间不前进、页面转场的 Tick 不跑、整页停在 Opacity=0。
            var wantsFrame = idle();
            var timeout = hadMessage || wantsFrame ? 1u : 16u;
            MsgWaitForMultipleObjectsEx(0, IntPtr.Zero, timeout, QS_ALLINPUT, 0);
        }

        ReleaseSurface();
    }

    public override void Close()
    {
        if (_hwnd != IntPtr.Zero)
            DestroyWindow(_hwnd);
    }

    public override void ToggleMaximize()
    {
        if (_hwnd == IntPtr.Zero)
            return;

        ShowWindow(_hwnd, IsZoomed(_hwnd) ? SW_RESTORE : SW_MAXIMIZE);
    }

    public override void Minimize()
    {
        if (_hwnd != IntPtr.Zero)
            ShowWindow(_hwnd, SW_MINIMIZE);
    }

    /// <summary>把客户区改成指定逻辑尺寸（自绘边框下窗口尺寸 == 客户区尺寸）。</summary>
    public override void SetClientSize(double width, double height)
    {
        if (_hwnd == IntPtr.Zero)
            return;

        // 和首次出现同一条规矩：窗口不许比工作区还大，否则界面会被屏幕裁掉一角。
        var work = GetWorkAreaPx();
        var maxW = Math.Max(320, (work.Right - work.Left) - 16) / _scale;
        var maxH = Math.Max(240, (work.Bottom - work.Top) - 40) / _scale;

        width = Math.Min(width, maxW);
        height = Math.Min(height, maxH);

        var pxW = Math.Max(1, (int)Math.Round(width * _scale));
        var pxH = Math.Max(1, (int)Math.Round(height * _scale));
        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, pxW, pxH, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public override void SetCursor(CursorKind cursor)
    {
        if (_cursor == cursor)
            return;

        _cursor = cursor;
        ApplyCursor();
    }

    private void ApplyCursor()
    {
        var id = _cursor switch
        {
            CursorKind.Hand => IDC_HAND,
            CursorKind.IBeam => IDC_IBEAM,
            CursorKind.SizeNS => IDC_SIZENS,
            CursorKind.SizeWE => IDC_SIZEWE,
            CursorKind.SizeNWSE => IDC_SIZENWSE,
            CursorKind.SizeNESW => IDC_SIZENESW,
            CursorKind.SizeAll => IDC_SIZEALL,
            _ => IDC_ARROW
        };

        NativeMethods.SetCursor(LoadCursor(IntPtr.Zero, id));
    }

    public override void SetImeCaret(Point clientPoint)
    {
        _imeCaret = clientPoint;

        if (_hwnd == IntPtr.Zero)
            return;

        var himc = ImmGetContext(_hwnd);
        if (himc == IntPtr.Zero)
            return;

        try
        {
            var form = new COMPOSITIONFORM
            {
                dwStyle = CFS_POINT,
                ptCurrentPos = new POINT
                {
                    X = (int)Math.Round(clientPoint.X * _scale),
                    Y = (int)Math.Round(clientPoint.Y * _scale)
                }
            };

            ImmSetCompositionWindow(himc, ref form);
        }
        finally
        {
            ImmReleaseContext(_hwnd, himc);
        }
    }

    // ===== 剪贴板 =====

    public override string? GetClipboardText()
    {
        if (_hwnd == IntPtr.Zero || !OpenClipboard(_hwnd))
            return null;

        try
        {
            var handle = GetClipboardData(CF_UNICODETEXT);
            if (handle == IntPtr.Zero)
                return null;

            var pointer = GlobalLock(handle);
            if (pointer == IntPtr.Zero)
                return null;

            try
            {
                return Marshal.PtrToStringUni(pointer);
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    public override void SetClipboardText(string text)
    {
        if (_hwnd == IntPtr.Zero || !OpenClipboard(_hwnd))
            return;

        try
        {
            EmptyClipboard();

            var bytes = (text.Length + 1) * 2;
            var handle = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes);
            if (handle == IntPtr.Zero)
                return;

            var pointer = GlobalLock(handle);
            if (pointer == IntPtr.Zero)
                return;

            try
            {
                var chars = text.ToCharArray();
                Marshal.Copy(chars, 0, pointer, chars.Length);
                Marshal.WriteInt16(pointer, chars.Length * 2, 0);
            }
            finally
            {
                GlobalUnlock(handle);
            }

            if (SetClipboardData(CF_UNICODETEXT, handle) == IntPtr.Zero)
                GlobalFree(handle);
        }
        finally
        {
            CloseClipboard();
        }
    }

    // ===== 渲染 =====

    private void EnsureSurface()
    {
        GetClientRect(_hwnd, out var rect);
        var w = Math.Max(1, rect.Right - rect.Left);
        var h = Math.Max(1, rect.Bottom - rect.Top);

        if (_surface is not null && w == _pixelWidth && h == _pixelHeight)
            return;

        ReleaseSurface();

        _pixelWidth = w;
        _pixelHeight = h;

        var screenDc = GetDC(IntPtr.Zero);
        try
        {
            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h, // 负高度 = 自上而下，与 Skia 的行序一致
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };

            _dib = CreateDIBSection(screenDc, ref bmi, DIB_RGB_COLORS, out _bits, IntPtr.Zero, 0);
            _memDc = CreateCompatibleDC(screenDc);
            if (_dib != IntPtr.Zero)
                _oldBitmap = SelectObject(_memDc, _dib);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }

        if (_dib == IntPtr.Zero || _bits == IntPtr.Zero)
            throw new InvalidOperationException("创建 DIB 失败");

        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        _surface = SKSurface.Create(info, _bits, w * 4);

        ClientSize = new Size(w / _scale, h / _scale);
        RaiseResized(ClientSize, _scale);
    }

    private void RenderFrame(IntPtr targetDc)
    {
        _paintCount++;
        RenderToSurface();

        if (targetDc == IntPtr.Zero || _memDc == IntPtr.Zero || _pixelWidth <= 0)
            return;

        // BeginPaint 返回的 DC 被"更新区域"裁着，直接 BitBlt 只会更新那一小块，
        // 其余地方永远是没画过的窗口表面 —— 桌面上其它窗口的内容会直接透出来
        // （现象就是"只有局部控件、位置还错开"）。这里先把裁剪区摘掉，整幅贴。
        SelectClipRgn(targetDc, IntPtr.Zero);
        var ok = BitBlt(targetDc, 0, 0, _pixelWidth, _pixelHeight, _memDc, 0, 0, SRCCOPY);

        if (Environment.GetEnvironmentVariable("VUI_DEBUG") == "1" && _paintCount <= 4)
        {
            GetClientRect(_hwnd, out var cr);
            var vo = new POINT(); var wo = new POINT();
            GetViewportOrgEx(targetDc, out vo);
            GetWindowOrgEx(targetDc, out wo);
            var clip = new RECT(); var clipType = GetClipBox(targetDc, out clip);
            var cs = new POINT(); ClientToScreen(_hwnd, ref cs);
            var wr2 = new RECT(); GetWindowRect(_hwnd, out wr2);
            Console.WriteLine($"[paint] #{_paintCount} client={cr.Right}x{cr.Bottom} surface={_pixelWidth}x{_pixelHeight} dc={(targetDc == IntPtr.Zero ? "null" : "ok")} blt={ok}");
            Console.WriteLine($"[paint] dcOrigin viewport=({vo.X},{vo.Y}) window=({wo.X},{wo.Y}) clip={clipType}:({clip.Left},{clip.Top},{clip.Right},{clip.Bottom}) clientToScreen=({cs.X},{cs.Y}) windowRect=({wr2.Left},{wr2.Top},{wr2.Right},{wr2.Bottom})");
        }
    }

    /// <summary>只把这一帧画进后备缓冲，不碰窗口。</summary>
    private void RenderToSurface()
    {
        EnsureSurface();
        if (_surface is null)
            return;

        var canvas = _surface.Canvas;
        canvas.Save();
        canvas.Scale((float)_scale);
        RaisePaint(canvas, _scale);
        canvas.Restore();
        canvas.Flush();
    }

    /// <summary>
    /// 让 DWM 交出这个窗口"合成后"的位图（PrintWindow + PW_RENDERFULLCONTENT）。
    /// 这是唯一能证明"屏幕上到底显示成什么样"的取样：后备缓冲是我们画的，屏幕 BitBlt 在 RDP/虚拟显示器下不可靠。
    /// </summary>
    public override bool SaveCompositedCapture(string path)
    {
        if (_hwnd == IntPtr.Zero)
            return false;

        var w = _pixelWidth;
        var h = _pixelHeight;
        if (w <= 0 || h <= 0)
            return false;

        // 必须用屏幕 DC 派生：用窗口 DC 派生出来的兼容 DC 会带上"窗口在屏幕上的原点"，
        // PrintWindow 画进去的内容就整体偏移了窗口坐标（看起来像"布局错位"，其实是取样错）。
        var srcDc = GetDC(IntPtr.Zero);
        if (srcDc == IntPtr.Zero)
            return false;

        IntPtr memDc = IntPtr.Zero, dib = IntPtr.Zero, old = IntPtr.Zero, bits = IntPtr.Zero;

        try
        {
            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };

            memDc = CreateCompatibleDC(srcDc);
            dib = CreateDIBSection(srcDc, ref bmi, DIB_RGB_COLORS, out bits, IntPtr.Zero, 0);
            if (memDc == IntPtr.Zero || dib == IntPtr.Zero || bits == IntPtr.Zero)
                return false;

            old = SelectObject(memDc, dib);
            if (!PrintWindow(_hwnd, memDc, PW_RENDERFULLCONTENT))
                return false;

            using var bitmap = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            var bytes = new byte[w * h * 4];
            Marshal.Copy(bits, bytes, 0, bytes.Length);
            Marshal.Copy(bytes, 0, bitmap.GetPixels(), bytes.Length);

            return EncodeBitmap(bitmap, path);
        }
        finally
        {
            if (memDc != IntPtr.Zero && old != IntPtr.Zero)
                SelectObject(memDc, old);
            if (dib != IntPtr.Zero)
                DeleteObject(dib);
            if (memDc != IntPtr.Zero)
                DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, srcDc);
        }
    }

    public override bool SaveWindowCapture(string path)
    {
        if (_hwnd == IntPtr.Zero)
            return false;

        // 先把当前帧画进后备缓冲，再原样存出来 —— 这就是 BitBlt 贴到窗口上的那块像素。
        // 不要去 GetDC(hwnd) 读：DWM 合成下窗口 DC 里读到的是屏幕内容，坐标是屏幕坐标。
        RenderToSurface();

        if (_bits == IntPtr.Zero || _pixelWidth <= 0 || _pixelHeight <= 0)
            return false;

        using var bitmap = new SKBitmap(_pixelWidth, _pixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        var bytes = new byte[_pixelWidth * _pixelHeight * 4];
        Marshal.Copy(_bits, bytes, 0, bytes.Length);
        Marshal.Copy(bytes, 0, bitmap.GetPixels(), bytes.Length);

        return EncodeBitmap(bitmap, path);
    }

    /// <summary>
    /// 抓**屏幕上窗口里那一块**像素。和 <see cref="SaveWindowCapture"/> 的区别是：
    /// 后者读的是我们自己的后备缓冲（一定是最新帧），前者读的是桌面合成后的结果。
    /// 两张图不一样，就说明问题出在上屏环节，而不是布局或绘制。
    /// </summary>
    public override bool SaveScreenCapture(string path)
    {
        if (_hwnd == IntPtr.Zero)
            return false;

        GetClientRect(_hwnd, out var rect);
        var w = rect.Right - rect.Left;
        var h = rect.Bottom - rect.Top;
        if (w <= 0 || h <= 0)
            return false;

        var origin = new POINT { X = 0, Y = 0 };
        if (!ClientToScreen(_hwnd, ref origin))
            return false;

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            return false;

        IntPtr memDc = IntPtr.Zero, dib = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };

            memDc = CreateCompatibleDC(screenDc);
            dib = CreateDIBSection(screenDc, ref bmi, DIB_RGB_COLORS, out var bits, IntPtr.Zero, 0);
            if (memDc == IntPtr.Zero || dib == IntPtr.Zero || bits == IntPtr.Zero)
                return false;

            old = SelectObject(memDc, dib);
            if (!BitBlt(memDc, 0, 0, w, h, screenDc, origin.X, origin.Y, SRCCOPY))
                return false;

            using var bitmap = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            var bytes = new byte[w * h * 4];
            Marshal.Copy(bits, bytes, 0, bytes.Length);
            Marshal.Copy(bytes, 0, bitmap.GetPixels(), bytes.Length);

            return EncodeBitmap(bitmap, path);
        }
        finally
        {
            if (old != IntPtr.Zero)
                SelectObject(memDc, old);
            if (dib != IntPtr.Zero)
                DeleteObject(dib);
            if (memDc != IntPtr.Zero)
                DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void ReleaseSurface()    {
        _surface?.Dispose();
        _surface = null;

        if (_memDc != IntPtr.Zero && _oldBitmap != IntPtr.Zero)
            SelectObject(_memDc, _oldBitmap);

        if (_dib != IntPtr.Zero)
            DeleteObject(_dib);

        if (_memDc != IntPtr.Zero)
            DeleteDC(_memDc);

        _dib = IntPtr.Zero;
        _memDc = IntPtr.Zero;
        _oldBitmap = IntPtr.Zero;
        _bits = IntPtr.Zero;
        _pixelWidth = 0;
        _pixelHeight = 0;
    }

    /// <summary>主显示器工作区（物理像素，已扣掉任务栏）。拿不到时退回整屏。</summary>
    private static RECT GetWorkAreaPx()
    {
        var rect = new RECT();
        if (SystemParametersInfo(SPI_GETWORKAREA, 0, ref rect, 0)
            && rect.Right > rect.Left && rect.Bottom > rect.Top)
            return rect;

        return new RECT { Left = 0, Top = 0, Right = GetSystemMetrics(SM_CXSCREEN), Bottom = GetSystemMetrics(SM_CYSCREEN) };
    }

    private void UpdateClientMetrics()
    {        var dpi = GetDpiForWindow(_hwnd);
        if (dpi > 0)
            _scale = dpi / 96.0;

        // 排障用的强制缩放：UpdateClientMetrics 里也要压住，否则首次 resize 就被覆盖回真实值。
        if (double.TryParse(Environment.GetEnvironmentVariable("VUI_SCALE"), out var forcedScale)
            && forcedScale >= 0.5 && forcedScale <= 4)
            _scale = forcedScale;

        EnsureSurface();
        GetClientRect(_hwnd, out var rect);
        ClientSize = new Size((rect.Right - rect.Left) / _scale, (rect.Bottom - rect.Top) / _scale);
        RaiseResized(ClientSize, _scale);
        Invalidate();

        LogDiag($"client={rect.Right - rect.Left}x{rect.Bottom - rect.Top} logical={ClientSize} scale={_scale:0.###}");
    }

    /// <summary>把尺寸/缩放变化记到 %TEMP%\vui-diag.log，出问题时有据可查（每个进程最多 60 行）。</summary>
    private void LogDiag(string line)
    {
        if (_diagLines >= 60)
            return;

        _diagLines++;
        try
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vui-diag.log");
            System.IO.File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch
        {
            // 日志写不进去不影响运行
        }
    }

    private Point ToLogical(IntPtr lParam)
        => new(GET_X_LPARAM(lParam) / _scale, GET_Y_LPARAM(lParam) / _scale);

    private KeyEventArgs BuildKeyArgs(long vk)
    {
        return new KeyEventArgs
        {
            Key = MapKey(vk),
            Shift = (GetKeyState(VK_SHIFT) & 0x8000) != 0,
            Control = (GetKeyState(VK_CONTROL) & 0x8000) != 0,
            Alt = (GetKeyState(VK_MENU) & 0x8000) != 0,
            Meta = (GetKeyState(VK_LWIN) & 0x8000) != 0 || (GetKeyState(VK_RWIN) & 0x8000) != 0
        };
    }

    private static Key MapKey(long vk) => vk switch
    {
        0x08 => Key.Back,
        0x09 => Key.Tab,
        0x0D => Key.Enter,
        0x1B => Key.Escape,
        0x20 => Key.Space,
        0x21 => Key.PageUp,
        0x22 => Key.PageDown,
        0x23 => Key.End,
        0x24 => Key.Home,
        0x25 => Key.Left,
        0x26 => Key.Up,
        0x27 => Key.Right,
        0x28 => Key.Down,
        0x2D => Key.Insert,
        0x2E => Key.Delete,
        0x10 => Key.Shift,
        0x11 => Key.Control,
        0x12 => Key.Alt,
        >= 0x30 and <= 0x39 => Key.D0 + (int)(vk - 0x30),
        >= 0x41 and <= 0x5A => Key.A + (int)(vk - 0x41),
        >= 0x70 and <= 0x7B => Key.F1 + (int)(vk - 0x70),
        _ => Key.None
    };

    private void PressAt(IntPtr lParam, int forcedCount = 0)
    {
        var point = ToLogical(lParam);

        if (forcedCount > 0)
        {
            _clickCount = forcedCount;
        }
        else
        {
            var now = Environment.TickCount64;
            var dx = point.X - _lastClickPoint.X;
            var dy = point.Y - _lastClickPoint.Y;
            _clickCount = now - _lastClickTicks < 450 && dx * dx + dy * dy < 36 ? _clickCount + 1 : 1;
            _lastClickTicks = now;
            _lastClickPoint = point;
        }

        RaisePointerPressed(point, true, _clickCount);
    }

    // ===== 窗口过程 =====

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        var self = _instance;
        if (self is null)
            return DefWindowProc(hwnd, msg, wParam, lParam);

        // CreateWindowEx 内部就会发 WM_NCCALCSIZE，那时 _hwnd 还没有赋值；
        // 单窗口进程直接认领即可，否则无边框的第一版客户区会少掉标题栏高度。
        if (self._hwnd == IntPtr.Zero)
            self._hwnd = hwnd;
        else if (self._hwnd != hwnd)
            return DefWindowProc(hwnd, msg, wParam, lParam);

        // explorer.exe 重启后通知区域是全新的一份，之前 ADD 过的图标在那边已经不存在了。
        // 不接这条广播，用户看到的就是"启动器明明还在后台跑，托盘里却没有它"。
        if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
        {
            self.RecoverTrayIcon();
            return IntPtr.Zero;
        }

        switch (msg)
        {
            case WM_NCCALCSIZE:
                if (self._chrome != ChromeStyle.Custom)
                    break;

                // wParam = 0 时 lParam 指向的是**屏幕坐标**的拟定窗口矩形（CreateWindowEx 内部只发这一次）。
                // 什么都别改、直接返回 0：客户区 = 整个窗口矩形。
                //
                // 千万别往里写 {0,0,宽,高}：那是按"窗口左上角在屏幕原点"写的，尺寸看着对，
                // 客户区原点却被钉死在屏幕 (0,0)。窗口不在屏幕左上角时，贴图会画到 (0,0)、
                // 只有和真实窗口相交的那一块可见（内容整体向左上偏移、其余透出桌面），
                // 鼠标坐标也整体错位 —— 点标题栏按钮没有任何反应。
                if (wParam == IntPtr.Zero)
                    return IntPtr.Zero;

                if (IsZoomed(hwnd))
                {
                    // 最大化时窗口会比工作区大一圈（看不见的缩放边框），把客户区拉回工作区
                    var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
                    var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                    if (GetMonitorInfo(monitor, ref info))
                    {
                        var p = Marshal.PtrToStructure<NCCALCSIZE_PARAMS>(lParam);
                        p.rgrc0 = info.rcWork;
                        Marshal.StructureToPtr(p, lParam, false);
                    }
                }

                return IntPtr.Zero;

            case WM_NCHITTEST:
            {
                if (self._chrome != ChromeStyle.Custom)
                    break;

                var screen = new POINT { X = GET_X_LPARAM(lParam), Y = GET_Y_LPARAM(lParam) };
                ScreenToClient(hwnd, ref screen);

                GetClientRect(hwnd, out var rect);
                var border = (int)Math.Round(7 * self._scale);

                var left = screen.X < border;
                var right = screen.X >= rect.Right - border;
                var top = screen.Y < border;
                var bottom = screen.Y >= rect.Bottom - border;

                if (top && left)
                    return new IntPtr(HTTOPLEFT);
                if (top && right)
                    return new IntPtr(HTTOPRIGHT);
                if (bottom && left)
                    return new IntPtr(HTBOTTOMLEFT);
                if (bottom && right)
                    return new IntPtr(HTBOTTOMRIGHT);
                if (left)
                    return new IntPtr(HTLEFT);
                if (right)
                    return new IntPtr(HTRIGHT);
                if (top)
                    return new IntPtr(HTTOP);
                if (bottom)
                    return new IntPtr(HTBOTTOM);

                var region = self.ChromeHitTest?.Invoke(
                    new Point(screen.X / self._scale, screen.Y / self._scale)) ?? ChromeRegion.Client;

                if (region == ChromeRegion.Caption)
                    return new IntPtr(HTCAPTION);

                return new IntPtr(HTCLIENT);
            }

            case WM_SIZE:
                self.UpdateClientMetrics();
                self.ApplyWindowCorner();
                return IntPtr.Zero;

            case WM_PAINT:
            {
                // 必须走 BeginPaint / EndPaint：直接用 GetDC 往上贴，Windows 记不到这块
                // 属于本窗口的更新区域，DWM 合成时会把它丢掉 —— 表现就是"只有局部内容、
                // 位置还是错开的"，切一下窗口更明显。
                var ps = new PAINTSTRUCT();
                var paintDc = BeginPaint(hwnd, out ps);
                if (paintDc != IntPtr.Zero)
                {
                    self.RenderFrame(paintDc);
                    EndPaint(hwnd, ref ps);
                }
                else
                {
                    ValidateRect(hwnd, IntPtr.Zero);
                }

                return IntPtr.Zero;
            }

            case WM_ERASEBKGND:
                return new IntPtr(1);

            case WM_SETCURSOR:
                if (LOW_WORD(lParam) == HTCLIENT)
                {
                    self.ApplyCursor();
                    return new IntPtr(1);
                }

                break;

            case WM_MOUSEMOVE:
            {
                if (!self._trackingLeave)
                {
                    var tme = new TRACKMOUSEEVENT
                    {
                        cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(),
                        dwFlags = TME_LEAVE,
                        hwndTrack = hwnd
                    };
                    TrackMouseEvent(ref tme);
                    self._trackingLeave = true;
                }

                var left = ((long)wParam & 0x0001) != 0;
                var right = ((long)wParam & 0x0002) != 0;
                RaisePointerMovedFor(self, self.ToLogical(lParam), left, right);
                return IntPtr.Zero;
            }

            case WM_MOUSELEAVE:
                self._trackingLeave = false;
                self.RaisePointerLeft();
                return IntPtr.Zero;

            case WM_LBUTTONDOWN:
                SetCapture(hwnd);
                self.PressAt(lParam);
                return IntPtr.Zero;

            case WM_LBUTTONDBLCLK:
                self.PressAt(lParam, 2);
                return IntPtr.Zero;

            case WM_LBUTTONUP:
                ReleaseCapture();
                self.RaisePointerReleased(self.ToLogical(lParam), true);
                return IntPtr.Zero;

            case WM_RBUTTONDOWN:
                self.RaisePointerPressed(self.ToLogical(lParam), false, 1);
                return IntPtr.Zero;

            case WM_RBUTTONUP:
                self.RaisePointerReleased(self.ToLogical(lParam), false);
                return IntPtr.Zero;

            case WM_MOUSEWHEEL:
            {
                var delta = GET_WHEEL_DELTA_WPARAM(wParam) / 120.0;
                // 滚轮消息的坐标是屏幕坐标，要换算到客户区
                var screen = new POINT { X = GET_X_LPARAM(lParam), Y = GET_Y_LPARAM(lParam) };
                ScreenToClient(hwnd, ref screen);
                self.RaisePointerWheel(
                    new Point(screen.X / self._scale, screen.Y / self._scale),
                    delta);
                return IntPtr.Zero;
            }

            case WM_KEYDOWN:
            case WM_SYSKEYDOWN:
            {
                var args = self.BuildKeyArgs((long)wParam);
                if (args.Key != Key.None)
                    self.RaiseKeyDown(args);

                return new IntPtr(0);
            }

            case WM_KEYUP:
            case WM_SYSKEYUP:
            {
                var args = self.BuildKeyArgs((long)wParam);
                if (args.Key != Key.None)
                    self.RaiseKeyUp(args);

                return new IntPtr(0);
            }

            case WM_CHAR:
            {
                var code = LOW_WORD(wParam);
                if (code < 0x20)
                    return IntPtr.Zero;

                var ch = (char)code;
                if (char.IsHighSurrogate(ch))
                {
                    self._highSurrogate = ch;
                    return IntPtr.Zero;
                }

                if (char.IsLowSurrogate(ch) && self._highSurrogate is { } high)
                {
                    self._highSurrogate = null;
                    self.RaiseTextInput(new string(new[] { high, ch }));
                    return IntPtr.Zero;
                }

                self.RaiseTextInput(ch.ToString());
                return IntPtr.Zero;
            }

            case WM_IME_CHAR:
            {
                var code = LOW_WORD(wParam);
                if (code >= 0x20)
                    self.RaiseTextInput(((char)code).ToString());

                return IntPtr.Zero;
            }

            case WM_IME_SETCONTEXT:
                if ((long)wParam == 1)
                {
                    var flags = (long)lParam & ~ISC_SHOWUICOMPOSITIONWINDOW;
                    lParam = new IntPtr(flags);
                }

                break;

            case WM_IME_STARTCOMPOSITION:
                self.RaiseComposition(string.Empty);
                return IntPtr.Zero;

            case WM_IME_ENDCOMPOSITION:
                self.RaiseComposition(string.Empty);
                return IntPtr.Zero;

            case WM_IME_COMPOSITION:
            {
                var himc = lParam;
                if (himc == IntPtr.Zero)
                    break;

                const uint gcs = 0x0800;

                if (((long)wParam & gcs) != 0)
                {
                    var committed = ReadCompositionString(himc, GCS_RESULTSTR);
                    if (committed.Length > 0)
                        self.RaiseTextInput(committed);
                }

                if (((long)wParam & GCS_COMPSTR) != 0)
                    self.RaiseComposition(ReadCompositionString(himc, GCS_COMPSTR));

                return IntPtr.Zero;
            }

            case WM_DPICHANGED:
            {
                var dpi = LOW_WORD(wParam);
                if (dpi > 0)
                    self._scale = dpi / 96.0;

                var rect = Marshal.PtrToStructure<RECT>(lParam);
                MoveWindow(hwnd, rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, true);

                // 关键：跨屏 DPI 变化时新窗口矩形常常和原矩形一样大，MoveWindow 不会再发
                // WM_SIZE，于是 _scale 换了、客户区逻辑尺寸却没重算 —— 布局还是旧尺寸、
                // 渲染按新比例放大，画面整体偏移被切，非要手动拖一下窗口才恢复。
                self.UpdateClientMetrics();
                self.ApplyWindowCorner();
                return IntPtr.Zero;
            }

            case WM_CLOSE:
                // 关闭请求原样交给上层：它可能选择"收进托盘"，那种情况下界面必须原样留着。
                self.CloseHandledByApp = false;
                self.RaiseCloseRequested();

                if (self.CloseHandledByApp)
                    return IntPtr.Zero;

                DestroyWindow(hwnd);
                return IntPtr.Zero;

            case TrayCallbackMessage:
            {
                var evt = LOW_WORD(lParam);

                if (evt is (int)WM_LBUTTONUP or (int)WM_LBUTTONDBLCLK)
                    self.RaiseTrayActivated();
                else if (evt == (int)WM_RBUTTONUP)
                    self.ShowTrayMenu();

                return IntPtr.Zero;
            }

            case WM_DESTROY:
                // 窗口没了但程序还活着的话，通知区域里会留一个点不动的幽灵图标
                self.RemoveTrayIcon();
                self._closed = true;
                PostQuitMessage(0);
                return IntPtr.Zero;

            case WM_GETMINMAXINFO:
            {
                var info = Marshal.PtrToStructure<MINMAXINFO>(lParam);

                var minW = (int)(self.MinClientSize.Width * self._scale);
                var minH = (int)(self.MinClientSize.Height * self._scale);

                // 下限不能超过屏幕工作区：1040x660 的逻辑最小尺寸在 1024x768 或高缩放的机器上
                // 根本放不下，硬套这个下限会让窗口必然超出屏幕，用户看到的就是"右边/下面被切掉"。
                var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (monitor != IntPtr.Zero)
                {
                    var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
                    if (GetMonitorInfo(monitor, ref mi))
                    {
                        minW = Math.Min(minW, mi.rcWork.Right - mi.rcWork.Left);
                        minH = Math.Min(minH, mi.rcWork.Bottom - mi.rcWork.Top);
                    }
                }

                // 下限再不能大于"窗口当前尺寸"：Windows 在收到 WM_GETMINMAXINFO 后会把
                // 比下限小的窗口直接撑到下限。高缩放（200%）下 1040 逻辑 = 2080 物理，
                // 一夹到工作区就等于把窗口撑成整屏宽 —— 用户看到的是"界面莫名其妙变大、
                // 右边留白"，而且这次撑大不会自动缩回去。
                GetWindowRect(hwnd, out var current);
                minW = Math.Min(minW, Math.Max(200, current.Right - current.Left));
                minH = Math.Min(minH, Math.Max(160, current.Bottom - current.Top));

                info.ptMinTrackSize.X = minW;
                info.ptMinTrackSize.Y = minH;
                Marshal.StructureToPtr(info, lParam, false);
                return IntPtr.Zero;
            }
        }

        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private static void RaisePointerMovedFor(Win32Backend self, Point point, bool left, bool right)
        => self.RaisePointerMoved(point, left, right);

    private static string ReadCompositionString(IntPtr himc, uint index)
    {
        var bytes = ImmGetCompositionStringW(himc, index, IntPtr.Zero, 0);
        if (bytes <= 0)
            return string.Empty;

        var buffer = Marshal.AllocHGlobal(bytes);
        try
        {
            ImmGetCompositionStringW(himc, index, buffer, bytes);
            return Marshal.PtrToStringUni(buffer, bytes / 2) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private char? _highSurrogate;

    [DllImport("user32.dll")]
    private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int w, int h, bool repaint);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
}
