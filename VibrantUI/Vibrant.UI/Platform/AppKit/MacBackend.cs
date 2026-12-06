using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;

namespace Vibrant.UI.Platform.AppKit;

/// <summary>
/// macOS 窗口后端。直接对着 libobjc + AppKit 说话：运行时注册一个 NSView 子类，
/// 把 drawRect / mouse / key 这些回调接到 C# 委托上；像素先画进一块 BGRA 缓冲，
/// 再用 CGImage 交给 CoreGraphics 上屏。
///
/// <para>
/// 输入法走 <c>interpretKeyEvents:</c>，并实现了 NSTextInputClient 里必需的几个方法
/// （setMarkedText / unmarkText / hasMarkedText / markedRange / selectedRange / firstRect），
/// 否则中文输入法连候选窗都不会出来。
/// </para>
/// </summary>
public sealed class MacBackend : WindowBackend
{
    private const string Objc = "/usr/lib/libobjc.A.dylib";
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    private static MacBackend? _instance;

    // ===== Objective-C 运行时 =====

    [StructLayout(LayoutKind.Sequential)]
    private struct NSRect
    {
        public double X;
        public double Y;
        public double Width;
        public double Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NSSize
    {
        public double Width;
        public double Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NSPoint
    {
        public double X;
        public double Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGRect
    {
        public double X;
        public double Y;
        public double Width;
        public double Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NSRange
    {
        public ulong Location;
        public ulong Length;
    }

    [DllImport(Objc)]
    private static extern IntPtr objc_getClass(string name);

    [DllImport(Objc)]
    private static extern IntPtr sel_registerName(string name);

    [DllImport(Objc)]
    private static extern IntPtr objc_allocateClassPair(IntPtr superclass, string name, IntPtr extraBytes);

    [DllImport(Objc)]
    private static extern void objc_registerClassPair(IntPtr cls);

    [DllImport(Objc)]
    private static extern bool class_addMethod(IntPtr cls, IntPtr sel, IntPtr imp, string types);

    [DllImport(Objc)]
    private static extern IntPtr object_getClass(IntPtr obj);

    [DllImport(Objc, EntryPoint = "sel_getName")]
    private static extern IntPtr sel_getName(IntPtr sel);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr self, IntPtr sel);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendPtr(IntPtr self, IntPtr sel, IntPtr arg);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendLong(IntPtr self, IntPtr sel, long arg);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendDouble(IntPtr self, IntPtr sel, double arg);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendBool(IntPtr self, IntPtr sel, [MarshalAs(UnmanagedType.I1)] bool arg);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBoolRet(IntPtr self, IntPtr sel);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBoolArg(IntPtr self, IntPtr sel, IntPtr arg);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendInitWindow(
        IntPtr self, IntPtr sel, NSRect rect, ulong styleMask, ulong backing, [MarshalAs(UnmanagedType.I1)] bool defer);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendInitView(IntPtr self, IntPtr sel, NSRect rect);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendSetSize(IntPtr self, IntPtr sel, NSSize size);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendEvent4(
        IntPtr self, IntPtr sel, ulong mask, IntPtr date, IntPtr mode, [MarshalAs(UnmanagedType.I1)] bool dequeue);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern NSPoint SendPointRet(IntPtr self, IntPtr sel);

    [DllImport(Objc, EntryPoint = "objc_msgSend_stret")]
    private static extern void SendPointStret(out NSPoint result, IntPtr self, IntPtr sel);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern NSRange SendRangeRet(IntPtr self, IntPtr sel);

    [DllImport(Objc, EntryPoint = "objc_msgSend_stret")]
    private static extern void SendRangeStret(out NSRange result, IntPtr self, IntPtr sel);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern double SendDoubleRet(IntPtr self, IntPtr sel);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern ulong SendULongRet(IntPtr self, IntPtr sel);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern long SendLongRet(IntPtr self, IntPtr sel);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern NSRect SendRectRet(IntPtr self, IntPtr sel, NSRange range, IntPtr actualRange);

    [DllImport(Objc, EntryPoint = "objc_msgSend_stret")]
    private static extern void SendRectStret(out NSRect result, IntPtr self, IntPtr sel, NSRange range, IntPtr actualRange);

    // ===== CoreGraphics =====

    [DllImport(CoreGraphics)]
    private static extern IntPtr CGColorSpaceCreateDeviceRGB();

    [DllImport(CoreGraphics)]
    private static extern void CGColorSpaceRelease(IntPtr space);

    [DllImport(CoreGraphics)]
    private static extern IntPtr CGDataProviderCreateWithData(IntPtr info, IntPtr data, UIntPtr size, IntPtr releaseData);

    [DllImport(CoreGraphics)]
    private static extern void CGDataProviderRelease(IntPtr provider);

    [DllImport(CoreGraphics)]
    private static extern IntPtr CGImageCreate(
        UIntPtr width, UIntPtr height, UIntPtr bitsPerComponent, UIntPtr bitsPerPixel,
        UIntPtr bytesPerRow, IntPtr colorSpace, uint bitmapInfo, IntPtr provider,
        IntPtr decode, [MarshalAs(UnmanagedType.I1)] bool shouldInterpolate, int intent);

    [DllImport(CoreGraphics)]
    private static extern void CGImageRelease(IntPtr image);

    [DllImport(CoreGraphics)]
    private static extern void CGContextSaveGState(IntPtr ctx);

    [DllImport(CoreGraphics)]
    private static extern void CGContextRestoreGState(IntPtr ctx);

    [DllImport(CoreGraphics)]
    private static extern void CGContextTranslateCTM(IntPtr ctx, double tx, double ty);

    [DllImport(CoreGraphics)]
    private static extern void CGContextScaleCTM(IntPtr ctx, double sx, double sy);

    [DllImport(CoreGraphics)]
    private static extern void CGContextDrawImage(IntPtr ctx, CGRect rect, IntPtr image);

    [DllImport("/usr/lib/libSystem.dylib")]
    private static extern IntPtr dlopen(string path, int mode);

    [DllImport("/usr/lib/libSystem.dylib")]
    private static extern IntPtr dlsym(IntPtr handle, string symbol);

    // ===== 状态 =====

    private readonly string _title;
    private readonly double _initialWidth;
    private readonly double _initialHeight;
    private readonly ChromeStyle _chrome;
    private readonly double _scale;

    private IntPtr _app;
    private IntPtr _window;
    private IntPtr _view;
    private IntPtr _image;
    private IntPtr _provider;
    private IntPtr _pixels;
    private SKSurface? _surface;

    private int _pixelWidth;
    private int _pixelHeight;
    private bool _closed;
    private bool _dirty = true;
    private bool _maximized;
    private double _viewHeight;
    private CursorKind _cursor = CursorKind.Arrow;
    private IntPtr _defaultMode;
    private string _composition = string.Empty;

    public MacBackend(string title, double width, double height, ChromeStyle chrome)
    {
        _title = title;
        _initialWidth = width;
        _initialHeight = height;
        _chrome = chrome;
        _scale = 1;
    }

    public override double Scaling => _scale;

    public override double CaptionInsetLeft => _chrome == ChromeStyle.Custom ? 78 : 0;

    public override bool IsMaximized => _maximized;

    public override bool HasNativeCaptionButtons => true;

    private static IntPtr Sel(string name) => sel_registerName(name);

    private static IntPtr Cls(string name) => objc_getClass(name);

    private static IntPtr NsString(string text)
    {
        var pointer = Marshal.StringToHGlobalAnsi(text);
        return SendPtr(Cls("NSString"), Sel("stringWithUTF8String:"), pointer);
    }

    private static NSPoint LocationInWindow(IntPtr evt)
    {
        var sel = Sel("locationInWindow");
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
            return SendPointRet(evt, sel);

        SendPointStret(out var point, evt, sel);
        return point;
    }

    private static NSRange RangeOf(IntPtr target, string selector)
    {
        var sel = Sel(selector);
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
            return SendRangeRet(target, sel);

        SendRangeStret(out var range, target, sel);
        return range;
    }

    // ===== 启动 =====

    public override void Show()
    {
        if (_instance is not null)
            throw new InvalidOperationException("同一进程只允许一个窗口后端");

        _instance = this;

        _app = Send(Cls("NSApplication"), Sel("sharedApplication"));
        SendLong(_app, Sel("setActivationPolicy:"), 0); // Regular：出现在 Dock 里、能拿焦点

        var viewClass = BuildViewClass();

        var style = 1UL | 2UL | 4UL | 8UL; // Titled | Closable | Miniaturizable | Resizable
        if (_chrome == ChromeStyle.Custom)
            style |= 1UL << 15; // FullSizeContentView

        var rect = new NSRect { X = 0, Y = 0, Width = _initialWidth, Height = _initialHeight };
        var allocated = Send(Cls("NSWindow"), Sel("alloc"));
        _window = SendInitWindow(allocated, Sel("initWithContentRect:styleMask:backing:defer:"), rect, style, 2, false);

        if (_window == IntPtr.Zero)
            throw new InvalidOperationException("NSWindow 创建失败");

        SendBool(_window, Sel("setReleasedWhenClosed:"), false);
        SendPtr(_window, Sel("setTitle:"), NsString(_title));
        SendBool(_window, Sel("setAcceptsMouseMovedEvents:"), true);

        if (_chrome == ChromeStyle.Custom)
        {
            SendBool(_window, Sel("setTitlebarAppearsTransparent:"), true);
            SendLong(_window, Sel("setTitleVisibility:"), 1); // 隐藏标题文字，只留红绿灯
        }

        var viewAlloc = Send(viewClass, Sel("alloc"));
        _view = SendInitView(viewAlloc, Sel("initWithFrame:"), rect);
        SendPtr(_window, Sel("setContentView:"), _view);
        SendPtr(_window, Sel("makeFirstResponder:"), _view);

        Send(_window, Sel("center"));
        SendPtr(_window, Sel("makeKeyAndOrderFront:"), IntPtr.Zero);
        SendBool(_app, Sel("activateIgnoringOtherApps:"), true);

        _defaultMode = LoadRunLoopMode();

        CreateSurface((int)Math.Round(_initialWidth), (int)Math.Round(_initialHeight));
        ClientSize = new Size(_initialWidth, _initialHeight);
        RaiseResized(ClientSize, _scale);
    }

    private static IntPtr _viewClass;

    private static IntPtr BuildViewClass()
    {
        if (_viewClass != IntPtr.Zero)
            return _viewClass;

        var cls = objc_allocateClassPair(Cls("NSView"), "VUIView", IntPtr.Zero);

        Add(cls, "drawRect:", DrawRectCallback, "v@:{CGRect={CGPoint=dd}{CGSize=dd}}");
        Add(cls, "acceptsFirstResponder", AcceptsFirstResponderCallback, "c@:");
        Add(cls, "isFlipped", IsFlippedCallback, "c@:");
        Add(cls, "mouseDown:", MouseDownCallback, "v@:@");
        Add(cls, "mouseDragged:", MouseDraggedCallback, "v@:@");
        Add(cls, "mouseUp:", MouseUpCallback, "v@:@");
        Add(cls, "rightMouseDown:", MouseDownCallback, "v@:@");
        Add(cls, "rightMouseUp:", MouseUpCallback, "v@:@");
        Add(cls, "mouseMoved:", MouseMovedCallback, "v@:@");
        Add(cls, "scrollWheel:", ScrollWheelCallback, "v@:@");
        Add(cls, "keyDown:", KeyDownCallback, "v@:@");
        Add(cls, "keyUp:", KeyUpCallback, "v@:@");
        Add(cls, "insertText:", InsertTextCallback, "v@:@");
        Add(cls, "doCommandBySelector:", DoCommandCallback, "v@::");

        // NSTextInputClient 必需项，中文输入法靠这几个方法拿候选窗位置
        Add(cls, "setMarkedText:selectedRange:replacementRange:", SetMarkedTextCallback, "v@:@{NSRange=QQ}{NSRange=QQ}");
        Add(cls, "unmarkText", UnmarkTextCallback, "v@:");
        Add(cls, "hasMarkedText", HasMarkedTextCallback, "c@:");
        Add(cls, "markedRange", MarkedRangeCallback, "{NSRange=QQ}@:");
        Add(cls, "selectedRange", SelectedRangeCallback, "{NSRange=QQ}@:");
        Add(cls, "firstRectForCharacterRange:actualRange:", FirstRectCallback, "{CGRect={CGPoint=dd}{CGSize=dd}}@:{NSRange=QQ}^{NSRange=QQ}");

        objc_registerClassPair(cls);
        _viewClass = cls;
        return cls;
    }

    private static void Add(IntPtr cls, string selector, Delegate callback, string types)
    {
        var pointer = Marshal.GetFunctionPointerForDelegate(callback);
        class_addMethod(cls, Sel(selector), pointer, types);
    }

    private static IntPtr LoadRunLoopMode()
    {
        try
        {
            var handle = dlopen(CoreFoundation, 2);
            var symbol = dlsym(handle, "kCFRunLoopDefaultMode");
            if (symbol != IntPtr.Zero)
            {
                var value = Marshal.ReadIntPtr(symbol);
                if (value != IntPtr.Zero)
                    return value;
            }
        }
        catch (Exception)
        {
            // 忽略：退回字符串常量
        }

        return NsString("kCFRunLoopDefaultMode");
    }

    // ===== 回调（全部包 try/catch：异常穿过 native 栈会直接崩进程） =====

    private delegate void DrawRectDelegate(IntPtr self, IntPtr cmd, CGRect rect);
    private delegate bool BoolDelegate(IntPtr self, IntPtr cmd);
    private delegate void EventDelegate(IntPtr self, IntPtr cmd, IntPtr evt);
    private delegate void SelectorDelegate(IntPtr self, IntPtr cmd, IntPtr sel);
    private delegate void MarkedTextDelegate(IntPtr self, IntPtr cmd, IntPtr text, NSRange selected, NSRange replacement);
    private delegate void VoidDelegate(IntPtr self, IntPtr cmd);
    private delegate NSRange RangeDelegate(IntPtr self, IntPtr cmd);
    private delegate CGRect FirstRectDelegate(IntPtr self, IntPtr cmd, NSRange range, IntPtr actualRange);

    private static readonly DrawRectDelegate DrawRectCallback = DrawRect;
    private static readonly BoolDelegate AcceptsFirstResponderCallback = AcceptsFirstResponder;
    private static readonly BoolDelegate IsFlippedCallback = IsFlipped;
    private static readonly BoolDelegate HasMarkedTextCallback = HasMarkedText;
    private static readonly EventDelegate MouseDownCallback = MouseDown;
    private static readonly EventDelegate MouseDraggedCallback = MouseDragged;
    private static readonly EventDelegate MouseUpCallback = MouseUp;
    private static readonly EventDelegate MouseMovedCallback = MouseMoved;
    private static readonly EventDelegate ScrollWheelCallback = ScrollWheel;
    private static readonly EventDelegate KeyDownCallback = KeyDown;
    private static readonly EventDelegate KeyUpCallback = KeyUp;
    private static readonly EventDelegate InsertTextCallback = InsertText;
    private static readonly MarkedTextDelegate SetMarkedTextCallback = SetMarkedText;
    private static readonly VoidDelegate UnmarkTextCallback = UnmarkText;
    private static readonly RangeDelegate MarkedRangeCallback = MarkedRange;
    private static readonly RangeDelegate SelectedRangeCallback = SelectedRange;
    private static readonly FirstRectDelegate FirstRectCallback = FirstRect;
    private static readonly SelectorDelegate DoCommandCallback = DoCommand;

    private static void DrawRect(IntPtr self, IntPtr cmd, CGRect rect)
    {
        try
        {
            var backend = _instance;
            if (backend is null)
                return;

            backend._viewHeight = rect.Height;

            var context = Send(Send(Cls("NSGraphicsContext"), Sel("currentContext")), Sel("CGContext"));
            if (context == IntPtr.Zero || backend._image == IntPtr.Zero)
                return;

            CGContextSaveGState(context);
            // NSView 原点在左下，我们的坐标系原点在左上：翻一次再把图正过来
            CGContextTranslateCTM(context, 0, rect.Height);
            CGContextScaleCTM(context, 1, -1);
            CGContextDrawImage(context, new CGRect { X = 0, Y = 0, Width = rect.Width, Height = rect.Height }, backend._image);
            CGContextRestoreGState(context);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"drawRect 异常：{ex}");
        }
    }

    private static bool AcceptsFirstResponder(IntPtr self, IntPtr cmd) => true;

    private static bool IsFlipped(IntPtr self, IntPtr cmd) => false;

    private static void MouseDown(IntPtr self, IntPtr cmd, IntPtr evt)
    {
        try
        {
            var backend = _instance;
            if (backend is null)
                return;

            var point = backend.EventPoint(evt);
            var count = (int)SendLongRet(evt, Sel("clickCount"));

            if (backend._chrome == ChromeStyle.Custom)
            {
                var region = backend.ChromeHitTest?.Invoke(point) ?? ChromeRegion.Client;
                if (region == ChromeRegion.Caption)
                {
                    SendPtr(backend._window, Sel("performWindowDragWithEvent:"), evt);
                    return;
                }
            }

            backend.RaisePointerPressed(point, true, Math.Max(1, count));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"mouseDown 异常：{ex}");
        }
    }

    private static void MouseDragged(IntPtr self, IntPtr cmd, IntPtr evt)
    {
        try
        {
            _instance?.RaisePointerMoved(_instance.EventPoint(evt), true, false);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"mouseDragged 异常：{ex}");
        }
    }

    private static void MouseUp(IntPtr self, IntPtr cmd, IntPtr evt)
    {
        try
        {
            _instance?.RaisePointerReleased(_instance.EventPoint(evt), true);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"mouseUp 异常：{ex}");
        }
    }

    private static void MouseMoved(IntPtr self, IntPtr cmd, IntPtr evt)
    {
        try
        {
            _instance?.RaisePointerMoved(_instance.EventPoint(evt), false, false);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"mouseMoved 异常：{ex}");
        }
    }

    private static void ScrollWheel(IntPtr self, IntPtr cmd, IntPtr evt)
    {
        try
        {
            var backend = _instance;
            if (backend is null)
                return;

            var delta = SendDoubleRet(evt, Sel("scrollingDeltaY"));
            var precise = SendBoolRet(evt, Sel("hasPreciseScrollingDeltas"));
            var lines = precise ? delta / 30.0 : delta;
            backend.RaisePointerWheel(backend.EventPoint(evt), Math.Clamp(lines, -3, 3));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"scrollWheel 异常：{ex}");
        }
    }

    private static void KeyDown(IntPtr self, IntPtr cmd, IntPtr evt)
    {
        try
        {
            // 交给 KeyBinding 体系：可打印字符会走 insertText:，方向 / 删除会走 doCommandBySelector:
            var array = SendPtr(Cls("NSArray"), Sel("arrayWithObject:"), evt);
            SendPtr(self, Sel("interpretKeyEvents:"), array);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"keyDown 异常：{ex}");
        }
    }

    private static void KeyUp(IntPtr self, IntPtr cmd, IntPtr evt)
    {
        // 全部按键都在 keyDown / doCommandBySelector 里处理，这里留空即可
    }

    private static void InsertText(IntPtr self, IntPtr cmd, IntPtr text)
    {
        try
        {
            var backend = _instance;
            if (backend is null || text == IntPtr.Zero)
                return;

            var plain = SendBoolArg(text, Sel("isKindOfClass:"), Cls("NSString"));
            var source = plain ? text : Send(text, Sel("string"));
            var utf8 = Send(source, Sel("UTF8String"));
            if (utf8 == IntPtr.Zero)
                return;

            var value = Marshal.PtrToStringUTF8(utf8) ?? string.Empty;
            if (value.Length == 0)
                return;

            backend._composition = string.Empty;
            backend.RaiseTextInput(value);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"insertText 异常：{ex}");
        }
    }

    private static void DoCommand(IntPtr self, IntPtr cmd, IntPtr selector)
    {
        try
        {
            var backend = _instance;
            if (backend is null)
                return;

            var name = Marshal.PtrToStringAnsi(sel_getName(selector)) ?? string.Empty;
            var key = name switch
            {
                "deleteBackward:" => Key.Back,
                "deleteForward:" => Key.Delete,
                "moveLeft:" => Key.Left,
                "moveRight:" => Key.Right,
                "moveUp:" => Key.Up,
                "moveDown:" => Key.Down,
                "moveToBeginningOfLine:" => Key.Home,
                "moveToEndOfLine:" => Key.End,
                "moveToBeginningOfDocument:" => Key.PageUp,
                "moveToEndOfDocument:" => Key.PageDown,
                "insertNewline:" => Key.Enter,
                "insertTab:" => Key.Tab,
                "cancelOperation:" => Key.Escape,
                "insertBacktab:" => Key.Tab,
                _ => Key.None
            };

            if (key == Key.None)
                return;

            backend.RaiseKeyDown(new KeyEventArgs { Key = key, Shift = name == "insertBacktab:" });
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"doCommand 异常：{ex}");
        }
    }

    private static void SetMarkedText(IntPtr self, IntPtr cmd, IntPtr text, NSRange selected, NSRange replacement)
    {
        try
        {
            var backend = _instance;
            if (backend is null || text == IntPtr.Zero)
                return;

            var plain = SendBoolArg(text, Sel("isKindOfClass:"), Cls("NSString"));
            var source = plain ? text : Send(text, Sel("string"));
            var utf8 = Send(source, Sel("UTF8String"));
            backend._composition = utf8 == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUTF8(utf8) ?? string.Empty;
            backend.RaiseComposition(backend._composition);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"setMarkedText 异常：{ex}");
        }
    }

    private static void UnmarkText(IntPtr self, IntPtr cmd)
    {
        if (_instance is null)
            return;

        _instance._composition = string.Empty;
        _instance.RaiseComposition(string.Empty);
    }

    private static bool HasMarkedText(IntPtr self, IntPtr cmd) => _instance?._composition.Length > 0;

    private static NSRange MarkedRange(IntPtr self, IntPtr cmd)
        => _instance is { _composition.Length: > 0 } backend
            ? new NSRange { Location = 0, Length = (ulong)backend._composition.Length }
            : new NSRange { Location = 0x7FFFFFFFFFFFFFFF, Length = 0 };

    private static NSRange SelectedRange(IntPtr self, IntPtr cmd)
        => new() { Location = 0x7FFFFFFFFFFFFFFF, Length = 0 };

    private static CGRect FirstRect(IntPtr self, IntPtr cmd, NSRange range, IntPtr actualRange)
    {
        try
        {
            var backend = _instance;
            if (backend is null)
                return new CGRect();

            // 返回窗口客户区底部一小块：候选窗会贴着它出现
            return new CGRect
            {
                X = backend._imeCaret.X / backend._scale,
                Y = backend._viewHeight - backend._imeCaret.Y / backend._scale,
                Width = 2,
                Height = 18
            };
        }
        catch (Exception)
        {
            return new CGRect();
        }
    }

    // ===== 渲染 =====

    private void CreateSurface(int width, int height)
    {
        _pixelWidth = width;
        _pixelHeight = height;

        ReleaseSurface();

        var stride = width * 4;
        _pixels = Marshal.AllocHGlobal(stride * height);

        _provider = CGDataProviderCreateWithData(IntPtr.Zero, _pixels, (UIntPtr)(stride * height), IntPtr.Zero);
        var space = CGColorSpaceCreateDeviceRGB();

        // PremultipliedFirst + 32LittleEndian = 内存里 B,G,R,A，和 SKColorType.Bgra8888 一致
        const uint bitmapInfo = 2 | (2u << 12);

        _image = CGImageCreate(
            (UIntPtr)width, (UIntPtr)height, 8, 32, (UIntPtr)stride,
            space, bitmapInfo, _provider, IntPtr.Zero, false, 0);

        CGColorSpaceRelease(space);

        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        _surface = SKSurface.Create(info, _pixels, stride);

        ClientSize = new Size(width / _scale, height / _scale);
    }

    private void ReleaseSurface()
    {
        _surface?.Dispose();
        _surface = null;

        if (_image != IntPtr.Zero)
        {
            CGImageRelease(_image);
            _image = IntPtr.Zero;
        }

        if (_provider != IntPtr.Zero)
        {
            CGDataProviderRelease(_provider);
            _provider = IntPtr.Zero;
        }

        if (_pixels != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_pixels);
            _pixels = IntPtr.Zero;
        }
    }

    private void RenderFrame()
    {
        if (_surface is null)
            return;

        var canvas = _surface.Canvas;
        canvas.Clear(new SKColor(255, 255, 255));
        canvas.Save();
        canvas.Scale((float)_scale);
        RaisePaint(canvas, _scale);
        canvas.Restore();
        canvas.Flush();

        SendBool(_view, Sel("setNeedsDisplay:"), true);
        _dirty = false;
    }

    public override void Run(Func<bool> idle)
    {
        var mask = unchecked((ulong)-1);

        while (!_closed)
        {
            var date = SendDouble(Cls("NSDate"), Sel("dateWithTimeIntervalSinceNow:"), 0.008);

            var evt = SendEvent4(
                _app, Sel("nextEventMatchingMask:untilDate:inMode:dequeue:"),
                mask, date, _defaultMode, true);

            if (evt != IntPtr.Zero)
                SendPtr(_app, Sel("sendEvent:"), evt);

            var wantsFrame = idle();

            if (_dirty || wantsFrame)
                RenderFrame();

            if (!SendBoolRet(_window, Sel("isVisible")))
            {
                RaiseCloseRequested();
                _closed = true;
            }
        }

        ReleaseSurface();
    }

    public override void Close()
    {
        _closed = true;

        if (_window != IntPtr.Zero)
            SendPtr(_window, Sel("close"), IntPtr.Zero);
    }

    public override void Invalidate() => _dirty = true;

    public override void SetTitle(string title) => SendPtr(_window, Sel("setTitle:"), NsString(title));

    public override void SetCursor(CursorKind cursor) => _cursor = cursor;

    public override void SetImeCaret(Point clientPoint) => _imeCaret = clientPoint;

    private Point _imeCaret;

    public override void ToggleMaximize()
    {
        _maximized = !_maximized;
        Send(_window, Sel("zoom:")); // zoom: 本身就是"最大化 / 还原"的切换
    }

    public override void Minimize() => SendPtr(_window, Sel("miniaturize:"), IntPtr.Zero);

    public override string? GetClipboardText() => TryRun("pbpaste", null);

    public override void SetClipboardText(string text) => TryRun("pbcopy", text);

    private static string? TryRun(string file, string? stdin)
    {
        try
        {
            var info = new ProcessStartInfo(file)
            {
                RedirectStandardOutput = true,
                RedirectStandardInput = stdin is not null,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(info);
            if (process is null)
                return null;

            if (stdin is not null)
            {
                process.StandardInput.Write(stdin);
                process.StandardInput.Close();
            }

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(1500);
            return process.HasExited && process.ExitCode == 0 ? output : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private Point EventPoint(IntPtr evt)
    {
        var point = LocationInWindow(evt);
        return new Point(point.X / _scale, (_viewHeight - point.Y) / _scale);
    }
}
