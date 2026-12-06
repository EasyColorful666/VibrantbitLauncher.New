using System.Runtime.InteropServices;

namespace Vibrant.UI.Platform.X11;

/// <summary>
/// libX11 的最小 P/Invoke 集合。
///
/// <para>
/// 所有事件都用一块 192 字节的裸内存 + 固定偏移读写，不定义 XEvent 联合体结构 ——
/// XEvent 是 24 个 long 的 union，平台间偏移容易写错，读错一个字段就是随机崩溃，
/// 而错的字段名在编译期不会报错。裸偏移至少能在代码里一眼看出"我在读第几个字"。
/// </para>
/// </summary>
internal static class X11Native
{
    private const string Lib = "libX11.so.6";

    // 事件类型
    public const int KeyPress = 2;
    public const int KeyRelease = 3;
    public const int ButtonPress = 4;
    public const int ButtonRelease = 5;
    public const int MotionNotify = 6;
    public const int EnterNotify = 7;
    public const int LeaveNotify = 8;
    public const int FocusIn = 9;
    public const int FocusOut = 10;
    public const int Expose = 12;
    public const int ConfigureNotify = 22;
    public const int ClientMessage = 33;

    // 事件掩码
    public const long KeyPressMask = 1L << 0;
    public const long KeyReleaseMask = 1L << 1;
    public const long ButtonPressMask = 1L << 2;
    public const long ButtonReleaseMask = 1L << 3;
    public const long EnterWindowMask = 1L << 4;
    public const long LeaveWindowMask = 1L << 5;
    public const long PointerMotionMask = 1L << 6;
    public const long ExposureMask = 1L << 15;
    public const long StructureNotifyMask = 1L << 17;
    public const long FocusChangeMask = 1L << 21;
    public const long SubstructureRedirectMask = 1L << 20;
    public const long SubstructureNotifyMask = 1L << 19;

    public const int ZPixmap = 2;
    public const int LSBFirst = 0;

    public const int ShiftMask = 1;
    public const int ControlMask = 4;
    public const int Mod1Mask = 8;
    public const int Mod4Mask = 64;

    public const uint XIMPreeditNothing = 0x0008;
    public const uint XIMStatusNothing = 0x0400;

    // keysym
    public const uint XK_BackSpace = 0xff08;
    public const uint XK_Tab = 0xff09;
    public const uint XK_Return = 0xff0d;
    public const uint XK_Escape = 0xff1b;
    public const uint XK_Home = 0xff50;
    public const uint XK_Left = 0xff51;
    public const uint XK_Up = 0xff52;
    public const uint XK_Right = 0xff53;
    public const uint XK_Down = 0xff54;
    public const uint XK_Page_Up = 0xff55;
    public const uint XK_Page_Down = 0xff56;
    public const uint XK_End = 0xff57;
    public const uint XK_Insert = 0xff63;
    public const uint XK_Delete = 0xffff;
    public const uint XK_F1 = 0xffbe;
    public const uint XK_Shift_L = 0xffe1;
    public const uint XK_Control_L = 0xffe3;
    public const uint XK_Alt_L = 0xffe9;
    public const uint XK_Super_L = 0xffeb;

    // 光标形状
    public const int XC_left_ptr = 68;
    public const int XC_hand2 = 60;
    public const int XC_xterm = 152;
    public const int XC_sb_h_double_arrow = 108;
    public const int XC_sb_v_double_arrow = 116;
    public const int XC_fleur = 52;
    public const int XC_bottom_right_corner = 14;
    public const int XC_bottom_left_corner = 12;

    public const int XBufferOverflow = -1;
    public const int XLookupNone = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int fd;
        public short events;
        public short revents;
    }

    public delegate IntPtr DestroyImageDelegate(IntPtr image);

    [DllImport("libc", EntryPoint = "poll")]
    public static extern int Poll([In, Out] PollFd[] fds, uint count, int timeout);

    [DllImport(Lib)]
    public static extern IntPtr XOpenDisplay(string? display);

    [DllImport(Lib)]
    public static extern int XDefaultScreen(IntPtr display);

    [DllImport(Lib)]
    public static extern IntPtr XRootWindow(IntPtr display, int screen);

    [DllImport(Lib)]
    public static extern int XDefaultDepth(IntPtr display, int screen);

    [DllImport(Lib)]
    public static extern IntPtr XDefaultVisual(IntPtr display, int screen);

    [DllImport(Lib)]
    public static extern ulong XBlackPixel(IntPtr display, int screen);

    [DllImport(Lib)]
    public static extern ulong XWhitePixel(IntPtr display, int screen);

    [DllImport(Lib)]
    public static extern IntPtr XCreateSimpleWindow(
        IntPtr display, IntPtr parent, int x, int y, uint width, uint height,
        uint borderWidth, ulong border, ulong background);

    [DllImport(Lib)]
    public static extern int XSelectInput(IntPtr display, IntPtr window, long eventMask);

    [DllImport(Lib)]
    public static extern IntPtr XInternAtom(IntPtr display, string name, bool onlyIfExists);

    [DllImport(Lib)]
    public static extern int XSetWMProtocols(IntPtr display, IntPtr window, ref IntPtr protocols, int count);

    [DllImport(Lib)]
    public static extern int XStoreName(IntPtr display, IntPtr window, string name);

    [DllImport(Lib)]
    public static extern int XMapWindow(IntPtr display, IntPtr window);

    [DllImport(Lib)]
    public static extern int XUnmapWindow(IntPtr display, IntPtr window);

    [DllImport(Lib)]
    public static extern int XFlush(IntPtr display);

    [DllImport(Lib)]
    public static extern int XPending(IntPtr display);

    [DllImport(Lib)]
    public static extern int XNextEvent(IntPtr display, IntPtr evt);

    [DllImport(Lib)]
    public static extern int XSendEvent(IntPtr display, IntPtr window, bool propagate, long eventMask, IntPtr evt);

    [DllImport(Lib)]
    public static extern int XFilterEvent(IntPtr evt, IntPtr window);

    [DllImport(Lib)]
    public static extern int XConnectionNumber(IntPtr display);

    [DllImport(Lib)]
    public static extern int XDestroyWindow(IntPtr display, IntPtr window);

    [DllImport(Lib)]
    public static extern IntPtr XCreateGC(IntPtr display, IntPtr drawable, ulong valueMask, IntPtr values);

    [DllImport(Lib)]
    public static extern int XFreeGC(IntPtr display, IntPtr gc);

    [DllImport(Lib)]
    public static extern IntPtr XCreateImage(
        IntPtr display, IntPtr visual, uint depth, int format, int offset,
        IntPtr data, uint width, uint height, int bitmapPad, int bytesPerLine);

    [DllImport(Lib)]
    public static extern int XPutImage(
        IntPtr display, IntPtr drawable, IntPtr gc, IntPtr image,
        int srcX, int srcY, int destX, int destY, uint width, uint height);

    [DllImport(Lib)]
    public static extern int XIconifyWindow(IntPtr display, IntPtr window, int screen);

    [DllImport(Lib)]
    public static extern int XDefineCursor(IntPtr display, IntPtr window, IntPtr cursor);

    [DllImport(Lib)]
    public static extern IntPtr XCreateFontCursor(IntPtr display, uint shape);

    [DllImport(Lib)]
    public static extern int XChangeProperty(
        IntPtr display, IntPtr window, IntPtr property, IntPtr type,
        int format, int mode, IntPtr data, int elements);

    [DllImport(Lib)]
    public static extern int XGetWindowProperty(
        IntPtr display, IntPtr window, IntPtr property, IntPtr longOffset, IntPtr longLength,
        bool delete, IntPtr reqType, out IntPtr actualType, out int actualFormat,
        out IntPtr itemCount, out IntPtr bytesAfter, out IntPtr data);

    [DllImport(Lib)]
    public static extern int XFree(IntPtr data);

    [DllImport(Lib)]
    public static extern int XSetLocaleModifiers(string modifiers);

    [DllImport(Lib)]
    public static extern IntPtr XOpenIM(IntPtr display, IntPtr rdb, IntPtr resName, IntPtr resClass);

    [DllImport(Lib)]
    public static extern IntPtr XCreateIC(IntPtr im,
        IntPtr a1, IntPtr a2, IntPtr a3, IntPtr a4, IntPtr a5,
        IntPtr a6, IntPtr a7, IntPtr a8, IntPtr a9);

    [DllImport(Lib)]
    public static extern void XSetICFocus(IntPtr ic);

    [DllImport(Lib)]
    public static extern void XUnsetICFocus(IntPtr ic);

    [DllImport(Lib)]
    public static extern uint Xutf8LookupString(
        IntPtr ic, IntPtr keyEvent, byte[] buffer, int bufferSize,
        out uint keysym, out int status);

    [DllImport(Lib)]
    public static extern uint XLookupKeysym(IntPtr keyEvent, int index);

    [DllImport(Lib)]
    public static extern int XLookupString(
        IntPtr keyEvent, byte[] buffer, int bufferSize, out uint keysym, IntPtr composeStatus);
}
