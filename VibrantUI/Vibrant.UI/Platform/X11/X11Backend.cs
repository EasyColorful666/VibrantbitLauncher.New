using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;
using static Vibrant.UI.Platform.X11.X11Native;

namespace Vibrant.UI.Platform.X11;

/// <summary>
/// X11 窗口后端。窗口、事件、像素三件事全部直接走 libX11：
/// 一块 malloc 的 XImage 当后备缓冲，Skia 直接画进它的 data，然后 XPutImage 推上去。
///
/// <para>
/// 输入法走 XIM（<c>XIMPreeditNothing</c>）：候选窗由输入法自己画，我们只收上屏结果，
/// 和 Win32 上"不接管候选窗"的策略一致。剪贴板交给 xclip / wl-clipboard：
/// 自己实现 selection 协议要维护事件循环里的增量传输，代价远大于收益。
/// </para>
/// </summary>
public sealed class X11Backend : WindowBackend
{
    private const int EventSize = 192;

    // XEvent 里各字段的偏移（LP64）。注释就是 struct 里的第几个字。
    private const int OffsetType = 0;
    private const int OffsetTime = 56;

    // ButtonPress / MotionNotify 的窗口内坐标（XButtonEvent.x / .y）
    private const int OffsetX = 64;
    private const int OffsetY = 68;

    // ButtonPress / MotionNotify 的根窗口坐标（XButtonEvent.x_root / .y_root）。
    // _NET_WM_MOVERESIZE 只认根坐标：传窗口内坐标会让窗口在按下瞬间跳到错误位置，
    // 表现就是「标题栏拖不动」。
    private const int OffsetRootX = 72;
    private const int OffsetRootY = 76;

    // XConfigureEvent.width / .height —— 注意不是 72/76（那是 above/override_redirect）。
    // 读错这两个字段会让窗口尺寸变化后不重建绘制面，最大化看起来「没反应」。
    private const int OffsetConfigureWidth = 56;
    private const int OffsetConfigureHeight = 60;

    private const int OffsetState = 80;
    private const int OffsetButton = 84;
    private const int OffsetKeyCode = 84;

    private readonly string _title;
    private readonly double _initialWidth;
    private readonly double _initialHeight;
    private readonly ChromeStyle _chrome;
    private readonly double _scale;

    private IntPtr _display;
    private IntPtr _window;
    private IntPtr _root;
    private IntPtr _visual;
    private IntPtr _gc;
    private IntPtr _image;
    private IntPtr _pixels;
    private SKSurface? _surface;
    private IntPtr _event;

    private IntPtr _wmDelete;
    private IntPtr _netWmState;
    private IntPtr _netWmStateMaxVert;
    private IntPtr _netWmStateMaxHorz;
    private IntPtr _netWmMoveResize;

    private IntPtr _xim;
    private IntPtr _xic;

    private int _pixelWidth;
    private int _pixelHeight;
    private int _screen;
    private int _depth;
    private bool _closed;
    private bool _dirty = true;
    private bool _maximized;
    private CursorKind _cursor = CursorKind.Arrow;
    private IntPtr _cursorHandle;

    public X11Backend(string title, double width, double height, ChromeStyle chrome)
    {
        _title = title;
        _initialWidth = width;
        _initialHeight = height;
        _chrome = chrome;
        _scale = double.TryParse(Environment.GetEnvironmentVariable("VUI_SCALE"), out var s) && s > 0 ? s : 1;
    }

    public override double Scaling => _scale;

    public override bool IsMaximized => _maximized;

    public override void Show()
    {
        _display = XOpenDisplay(null);
        if (_display == IntPtr.Zero)
            throw new InvalidOperationException(
                "连不上 X 服务器：DISPLAY 没设置，或者当前是纯 Wayland 会话（Wayland 下需要 XWayland）。");

        _screen = XDefaultScreen(_display);
        _root = XRootWindow(_display, _screen);
        _visual = XDefaultVisual(_display, _screen);
        _depth = XDefaultDepth(_display, _screen);

        var width = Math.Max(320, (int)Math.Round(_initialWidth * _scale));
        var height = Math.Max(240, (int)Math.Round(_initialHeight * _scale));

        var screenWidth = XDisplayWidth(_display, _screen);
        var screenHeight = XDisplayHeight(_display, _screen);

        _window = XCreateSimpleWindow(
            _display, _root,
            Math.Max(0, (screenWidth - width) / 2),
            Math.Max(0, (screenHeight - height) / 2),
            (uint)width, (uint)height,
            0, XBlackPixel(_display, _screen), XBlackPixel(_display, _screen));

        if (_window == IntPtr.Zero)
            throw new InvalidOperationException("X11 窗口创建失败");

        XSelectInput(_display, _window,
            KeyPressMask | KeyReleaseMask | ButtonPressMask | ButtonReleaseMask |
            EnterWindowMask | LeaveWindowMask | PointerMotionMask |
            ExposureMask | StructureNotifyMask | FocusChangeMask);

        _wmDelete = XInternAtom(_display, "WM_DELETE_WINDOW", false);
        var protocols = _wmDelete;
        XSetWMProtocols(_display, _window, ref protocols, 1);
        XStoreName(_display, _window, _title);

        _netWmState = XInternAtom(_display, "_NET_WM_STATE", false);
        _netWmStateMaxVert = XInternAtom(_display, "_NET_WM_STATE_MAXIMIZED_VERT", false);
        _netWmStateMaxHorz = XInternAtom(_display, "_NET_WM_STATE_MAXIMIZED_HORZ", false);
        _netWmMoveResize = XInternAtom(_display, "_NET_WM_MOVERESIZE", false);

        if (_chrome == ChromeStyle.Custom)
            ApplyBorderlessHints();

        _gc = XCreateGC(_display, _window, 0, IntPtr.Zero);
        _event = Marshal.AllocHGlobal(EventSize);

        CreateSurface(width, height);

        XMapWindow(_display, _window);
        XFlush(_display);

        OpenInputMethod();
        ApplyCursor();

        ClientSize = new Size(width / _scale, height / _scale);
        RaiseResized(ClientSize, _scale);
    }

    /// <summary>去掉窗口管理器画的边框（标题栏交给界面自绘时用）。</summary>
    private void ApplyBorderlessHints()
    {
        var motif = XInternAtom(_display, "_MOTIF_WM_HINTS", false);
        var hints = Marshal.AllocHGlobal(5 * sizeof(long));
        try
        {
            // flags = MWM_HINTS_DECORATIONS, functions = 0, decorations = 0
            Marshal.WriteInt64(hints, 0, 2);
            Marshal.WriteInt64(hints, 8, 0);
            Marshal.WriteInt64(hints, 16, 0);
            Marshal.WriteInt64(hints, 24, 0);
            Marshal.WriteInt64(hints, 32, 0);
            XChangeProperty(_display, _window, motif, motif, 32, 0, hints, 5);
        }
        finally
        {
            Marshal.FreeHGlobal(hints);
        }
    }

    private void OpenInputMethod()
    {
        try
        {
            XSetLocaleModifiers("@im=");

            _xim = XOpenIM(_display, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (_xim == IntPtr.Zero)
                return;

            var styleName = Marshal.StringToHGlobalAnsi("inputStyle");
            var clientName = Marshal.StringToHGlobalAnsi("clientWindow");
            var focusName = Marshal.StringToHGlobalAnsi("focusWindow");

            _xic = XCreateIC(
                _xim,
                styleName, new IntPtr(XIMPreeditNothing | XIMStatusNothing),
                clientName, _window,
                focusName, _window,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"XIM 初始化失败，退到 XLookupString：{ex.Message}");
            _xic = IntPtr.Zero;
        }
    }

    private void CreateSurface(int width, int height)
    {
        DestroySurface();

        _pixelWidth = width;
        _pixelHeight = height;

        var stride = width * 4;
        _pixels = Marshal.AllocHGlobal(stride * height);

        _image = XCreateImage(
            _display, _visual, (uint)_depth, ZPixmap, 0,
            _pixels, (uint)width, (uint)height, 32, stride);

        if (_image == IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_pixels);
            _pixels = IntPtr.Zero;
            throw new InvalidOperationException($"XCreateImage 失败（depth={_depth}）");
        }

        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        _surface = SKSurface.Create(info, _pixels, stride);
    }

    private void DestroySurface()
    {
        _surface?.Dispose();
        _surface = null;

        if (_image == IntPtr.Zero)
            return;

        // XDestroyImage 是宏，真正的函数在 XImage->f.destroy_image（偏移 72），
        // 它负责 free(data)，所以 _pixels 不能自己再释放一次。
        var destroy = Marshal.ReadIntPtr(_image, 72);
        if (destroy != IntPtr.Zero)
        {
            var fn = Marshal.GetDelegateForFunctionPointer<DestroyImageDelegate>(destroy);
            fn(_image);
        }

        _image = IntPtr.Zero;
        _pixels = IntPtr.Zero;
    }

    public override SKSurface? FrameSurface => FrameSurfaceHold ?? _surface;

    private void RenderFrame()
    {
        if (_surface is null || _image == IntPtr.Zero)
            return;

        var canvas = _surface.Canvas;
        canvas.Clear(new SKColor(255, 255, 255));
        canvas.Save();
        canvas.Scale((float)_scale);
        RaisePaint(canvas, _scale);
        canvas.Restore();
        canvas.Flush();

        XPutImage(_display, _window, _gc, _image, 0, 0, 0, 0, (uint)_pixelWidth, (uint)_pixelHeight);
        XFlush(_display);
        _dirty = false;
    }

    public override void Run(Func<bool> idle)
    {
        var fds = new PollFd[1];

        while (!_closed)
        {
            var processed = 0;
            while (XPending(_display) > 0)
            {
                XNextEvent(_display, _event);
                HandleEvent(_event);
                processed++;

                if (_closed)
                    break;
            }

            if (_closed)
                break;

            var wantsFrame = idle();

            if (_dirty || wantsFrame)
                RenderFrame();

            if (!wantsFrame && processed == 0)
            {
                fds[0] = new PollFd { fd = XConnectionNumber(_display), events = 1 };
                Poll(fds, 1, 16);
            }
        }

        if (_event != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_event);
            _event = IntPtr.Zero;
        }
    }

    public override void Close()
    {
        if (_closed)
            return;

        _closed = true;

        if (_display == IntPtr.Zero)
            return;

        if (_window != IntPtr.Zero)
            XDestroyWindow(_display, _window);

        XFlush(_display);
        XCloseDisplay(_display);
        _display = IntPtr.Zero;
    }

    public override void Invalidate() => _dirty = true;

    public override void SetTitle(string title) => XStoreName(_display, _window, title);

    public override void SetCursor(CursorKind cursor)
    {
        if (_cursor == cursor)
            return;

        _cursor = cursor;
        ApplyCursor();
    }

    private void ApplyCursor()
    {
        if (_display == IntPtr.Zero || _window == IntPtr.Zero)
            return;

        var shape = _cursor switch
        {
            CursorKind.Hand => XC_hand2,
            CursorKind.IBeam => XC_xterm,
            CursorKind.SizeNS => XC_sb_v_double_arrow,
            CursorKind.SizeWE => XC_sb_h_double_arrow,
            CursorKind.SizeNWSE => XC_bottom_right_corner,
            CursorKind.SizeNESW => XC_bottom_left_corner,
            CursorKind.SizeAll => XC_fleur,
            _ => XC_left_ptr
        };

        _cursorHandle = XCreateFontCursor(_display, (uint)shape);
        XDefineCursor(_display, _window, _cursorHandle);
        XFlush(_display);
    }

    public override void SetImeCaret(Point clientPoint)
    {
        // XIM 用 PreeditNothing：候选窗位置由输入法自己决定，这里只保证有焦点
        if (_xic != IntPtr.Zero)
            XSetICFocus(_xic);
    }

    public override void ToggleMaximize()
    {
        // 先问 WM 当前状态，再决定 add / remove。本地 _maximized 只是自己翻的，
        // 用户双击标题栏、Aero Snap、键盘快捷键改的状态它一概不知道 —— 拿它当真值，
        // 就会出现「已经最大化了还发 add」，WM 直接无视，看起来就是按钮失灵。
        if (_display != IntPtr.Zero && _window != IntPtr.Zero)
            _maximized = ReadMaximizedState();

        _maximized = !_maximized;
        SendStateMessage(_maximized ? 1 : 0);
    }

    /// <summary>从 _NET_WM_STATE 属性读窗口当前是否被最大化。</summary>
    private bool ReadMaximizedState()
    {
        var actualType = IntPtr.Zero;
        var actualFormat = 0;
        var itemCount = IntPtr.Zero;
        var bytesAfter = IntPtr.Zero;
        var data = IntPtr.Zero;
        try
        {
            if (XGetWindowProperty(_display, _window, _netWmState, IntPtr.Zero, new IntPtr(4), false,
                    new IntPtr(4) /* ANY_PROPERTY_TYPE */, out actualType, out actualFormat,
                    out itemCount, out bytesAfter, out data) != 0 || data == IntPtr.Zero)
                return false;

            for (var i = 0; i < itemCount.ToInt64(); i++)
            {
                // format=32 的属性在 64 位 Xlib 里每个元素占 8 字节
                var atom = (IntPtr)Marshal.ReadInt64(data, i * 8);
                if (atom == _netWmStateMaxVert || atom == _netWmStateMaxHorz)
                    return true;
            }

            return false;
        }
        finally
        {
            if (data != IntPtr.Zero)
                XFree(data);
        }
    }

    private void SendStateMessage(int action)
    {
        if (_display == IntPtr.Zero)
            return;

        var buffer = Marshal.AllocHGlobal(EventSize);
        try
        {
            for (var i = 0; i < EventSize; i += 8)
                Marshal.WriteInt64(buffer, i, 0);

            Marshal.WriteInt32(buffer, OffsetType, ClientMessage);
            Marshal.WriteIntPtr(buffer, 32, _window);
            Marshal.WriteIntPtr(buffer, 40, _netWmState);
            Marshal.WriteInt32(buffer, 48, 32);
            Marshal.WriteInt64(buffer, 56, action);
            Marshal.WriteInt64(buffer, 64, (long)_netWmStateMaxVert);
            Marshal.WriteInt64(buffer, 72, (long)_netWmStateMaxHorz);
            Marshal.WriteInt32(buffer, 80, 1);

            XSendEvent(_display, _root, false,
                SubstructureRedirectMask | SubstructureNotifyMask, buffer);
            XFlush(_display);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public override void Minimize() => XIconifyWindow(_display, _window, _screen);

    // ===== 剪贴板（xclip / wl-clipboard） =====

    public override string? GetClipboardText()
    {
        return TryRun("wl-paste", new[] { "--no-newline" }, null)
               ?? TryRun("xclip", new[] { "-selection", "clipboard", "-o" }, null)
               ?? TryRun("xsel", new[] { "-b" }, null);
    }

    public override void SetClipboardText(string text)
    {
        if (TryRun("wl-copy", Array.Empty<string>(), text) is not null)
            return;

        if (TryRun("xclip", new[] { "-selection", "clipboard", "-i" }, text) is not null)
            return;

        TryRun("xsel", new[] { "-b", "-i" }, text);
    }

    private static string? TryRun(string file, string[] args, string? stdin)
    {
        try
        {
            var info = new ProcessStartInfo(file)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = stdin is not null,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            foreach (var arg in args)
                info.ArgumentList.Add(arg);

            using var process = Process.Start(info);
            if (process is null)
                return null;

            // 输出必须异步抽干：xclip 写入后会 fork 一个持有选区的守护进程，
            // 守护进程继承 stdout —— 同步 ReadToEnd 会一直等到守护进程退出（永不），
            // 表现为「复制设备码时整个登录流程卡死」。
            var output = process.StandardOutput.ReadToEndAsync();

            if (stdin is not null)
            {
                process.StandardInput.Write(stdin);
                process.StandardInput.Close();
            }

            if (!process.WaitForExit(1500))
            {
                // 没退出 = 守护进程型工具（wl-copy / xclip 常驻持有选区）拿到了数据，
                // 留着继续跑是正确行为，别 kill —— 杀掉选区就没了。写入成功返回空串。
                return stdin is not null ? string.Empty : null;
            }

            return process.ExitCode == 0 ? output.GetAwaiter().GetResult() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ===== 事件 =====

    private Point ToLogical(int x, int y) => new(x / _scale, y / _scale);

    private void HandleEvent(IntPtr evt)
    {
        var type = Marshal.ReadInt32(evt, OffsetType);

        switch (type)
        {
            case Expose:
                _dirty = true;
                break;

            case ConfigureNotify:
            {
                var width = Marshal.ReadInt32(evt, OffsetConfigureWidth);
                var height = Marshal.ReadInt32(evt, OffsetConfigureHeight);
                if (width <= 0 || height <= 0)
                    break;

                if (width != _pixelWidth || height != _pixelHeight)
                {
                    CreateSurface(width, height);
                    ClientSize = new Size(width / _scale, height / _scale);
                    RaiseResized(ClientSize, _scale);
                    _dirty = true;
                }

                break;
            }

            case ClientMessage:
            {
                var messageType = Marshal.ReadIntPtr(evt, 40);
                var data = Marshal.ReadIntPtr(evt, 56);
                if (messageType == _wmDelete || data == _wmDelete)
                {
                    // 和 Win32 一样：先让上层决定要不要关，收进托盘时窗口只是藏起来。
                    CloseHandledByApp = false;
                    RaiseCloseRequested();

                    if (!CloseHandledByApp)
                        Close();
                }

                break;
            }

            case LeaveNotify:
                RaisePointerLeft();
                break;

            case MotionNotify:
            {
                var state = Marshal.ReadInt32(evt, OffsetState);
                var left = (state & (1 << 8)) != 0;
                var right = (state & (1 << 10)) != 0;
                RaisePointerMoved(
                    ToLogical(Marshal.ReadInt32(evt, OffsetX), Marshal.ReadInt32(evt, OffsetY)),
                    left, right);
                break;
            }

            case ButtonPress:
            {
                var button = Marshal.ReadInt32(evt, OffsetButton);
                var x = Marshal.ReadInt32(evt, OffsetX);
                var y = Marshal.ReadInt32(evt, OffsetY);
                var point = ToLogical(x, y);

                if (button == 4)
                {
                    RaisePointerWheel(point, 1);
                    break;
                }

                if (button == 5)
                {
                    RaisePointerWheel(point, -1);
                    break;
                }

                if (button == 1 && _chrome == ChromeStyle.Custom)
                {
                    var region = ChromeHitTest?.Invoke(point) ?? ChromeRegion.Client;
                    if (region != ChromeRegion.Client)
                    {
                        // _NET_WM_MOVERESIZE 要的是根窗口坐标（x_root/y_root）；
                        // 传 x/y（窗口内坐标）会让窗口在按下瞬间跳到错误位置，看起来像拖不动。
                        SendMoveResize(
                            Marshal.ReadInt32(evt, OffsetRootX),
                            Marshal.ReadInt32(evt, OffsetRootY),
                            region);
                        break;
                    }
                }

                RaisePointerPressed(point, button == 1, 1);
                break;
            }

            case ButtonRelease:
            {
                var button = Marshal.ReadInt32(evt, OffsetButton);
                if (button is 1 or 3)
                {
                    RaisePointerReleased(
                        ToLogical(Marshal.ReadInt32(evt, OffsetX), Marshal.ReadInt32(evt, OffsetY)),
                        button == 1);
                }

                break;
            }

            case KeyPress:
                HandleKey(evt);
                break;

            case KeyRelease:
            {
                if (_xic == IntPtr.Zero)
                    break;

                var keysym = XLookupKeysym(evt, 0);
                var key = MapKeysym(keysym);
                if (key != Key.None)
                    RaiseKeyUp(BuildKeyArgs(evt, key));
                break;
            }

            case FocusIn:
                if (_xic != IntPtr.Zero)
                    XSetICFocus(_xic);
                break;

            case FocusOut:
                RaiseComposition(string.Empty);
                break;
        }
    }

    private KeyEventArgs BuildKeyArgs(IntPtr evt, Key key)
    {
        var state = Marshal.ReadInt32(evt, OffsetState);
        return new KeyEventArgs
        {
            Key = key,
            Shift = (state & ShiftMask) != 0,
            Control = (state & ControlMask) != 0,
            Alt = (state & Mod1Mask) != 0,
            Meta = (state & Mod4Mask) != 0
        };
    }

    private void HandleKey(IntPtr evt)
    {
        if (XFilterEvent(evt, IntPtr.Zero) != 0)
            return;

        var buffer = new byte[64];
        uint keysym;
        var status = 0;
        var count = 0;

        if (_xic != IntPtr.Zero)
        {
            count = (int)Xutf8LookupString(_xic, evt, buffer, buffer.Length, out keysym, out status);
        }
        else
        {
            count = XLookupString(evt, buffer, buffer.Length, out keysym, IntPtr.Zero);
        }

        var state = Marshal.ReadInt32(evt, OffsetState);
        var control = (state & ControlMask) != 0;

        var key = MapKeysym(keysym);
        if (key != Key.None)
        {
            var args = BuildKeyArgs(evt, key);
            RaiseKeyDown(args);
            if (args.IsHandled)
                return;
        }

        if (count > 0 && !control && status != XLookupNone)
        {
            var text = Encoding.UTF8.GetString(buffer, 0, count).TrimEnd('\0');
            if (text.Length > 0 && !char.IsControl(text[0]))
                RaiseTextInput(text);
        }
        else if (count > 0 && !control && _xic == IntPtr.Zero)
        {
            var text = Encoding.Latin1.GetString(buffer, 0, count).TrimEnd('\0');
            if (text.Length > 0 && !char.IsControl(text[0]))
                RaiseTextInput(text);
        }
    }

    private static Key MapKeysym(uint keysym)
    {
        if (keysym >= 'a' && keysym <= 'z')
            return Key.A + (int)(keysym - 'a');
        if (keysym >= 'A' && keysym <= 'Z')
            return Key.A + (int)(keysym - 'A');
        if (keysym >= '0' && keysym <= '9')
            return Key.D0 + (int)(keysym - '0');

        return keysym switch
        {
            XK_BackSpace => Key.Back,
            XK_Tab => Key.Tab,
            XK_Return or 0xff8d => Key.Enter,
            XK_Escape => Key.Escape,
            ' ' => Key.Space,
            XK_Left => Key.Left,
            XK_Up => Key.Up,
            XK_Right => Key.Right,
            XK_Down => Key.Down,
            XK_Home => Key.Home,
            XK_End => Key.End,
            XK_Delete => Key.Delete,
            XK_Insert => Key.Insert,
            XK_Page_Up => Key.PageUp,
            XK_Page_Down => Key.PageDown,
            XK_Shift_L or 0xffe2 => Key.Shift,
            XK_Control_L or 0xffe4 => Key.Control,
            XK_Alt_L or 0xffea => Key.Alt,
            XK_Super_L or 0xffec => Key.Meta,
            >= XK_F1 and <= 0xffc9 => Key.F1 + (int)(keysym - XK_F1),
            _ => Key.None
        };
    }

    private void SendMoveResize(int xRoot, int yRoot, ChromeRegion region)
    {
        var direction = region switch
        {
            ChromeRegion.TopLeft => 0,
            ChromeRegion.Top => 1,
            ChromeRegion.TopRight => 2,
            ChromeRegion.Right => 3,
            ChromeRegion.BottomRight => 4,
            ChromeRegion.Bottom => 5,
            ChromeRegion.BottomLeft => 6,
            ChromeRegion.Left => 7,
            _ => 8
        };

        var buffer = Marshal.AllocHGlobal(EventSize);
        try
        {
            for (var i = 0; i < EventSize; i += 8)
                Marshal.WriteInt64(buffer, i, 0);

            Marshal.WriteInt32(buffer, OffsetType, ClientMessage);
            Marshal.WriteIntPtr(buffer, 32, _window);
            Marshal.WriteIntPtr(buffer, 40, _netWmMoveResize);
            Marshal.WriteInt32(buffer, 48, 32);
            Marshal.WriteInt64(buffer, 56, xRoot);
            Marshal.WriteInt64(buffer, 64, yRoot);
            Marshal.WriteInt64(buffer, 72, direction);
            Marshal.WriteInt64(buffer, 80, 1);
            Marshal.WriteInt64(buffer, 88, 1);

            XSendEvent(_display, _root, false,
                SubstructureRedirectMask | SubstructureNotifyMask, buffer);
            XFlush(_display);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("libX11.so.6")]
    private static extern int XDisplayWidth(IntPtr display, int screen);

    [DllImport("libX11.so.6")]
    private static extern int XDisplayHeight(IntPtr display, int screen);

    [DllImport("libX11.so.6")]
    private static extern int XCloseDisplay(IntPtr display);
}
