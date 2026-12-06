using System.Diagnostics;

namespace Vibrant.UI.Platform;

/// <summary>
/// 挑一个当前系统能用的后端。
///
/// <para>
/// 环境变量 <c>VUI_HEADLESS=1</c> 强制离屏（CI 截图、无显示器的机器）；
/// <c>VUI_BACKEND=x11|win32|mac|cocoa</c> 可以强行指定，排障时用。
/// </para>
/// </summary>
public static class BackendFactory
{
    public static WindowBackend Create(string title, double width, double height, ChromeStyle chrome)
    {
        var forced = Environment.GetEnvironmentVariable("VUI_BACKEND")?.ToLowerInvariant();
        var headless = Environment.GetEnvironmentVariable("VUI_HEADLESS") == "1";

        if (headless || forced == "headless")
            return new HeadlessBackend(width, height);

        if (forced is "win32" or "windows")
            return new Vibrant.UI.Platform.Win32.Win32Backend(title, width, height, chrome);

        if (forced is "x11" or "linux")
            return new Vibrant.UI.Platform.X11.X11Backend(title, width, height, chrome);

        if (forced is "mac" or "cocoa" or "osx")
            return new Vibrant.UI.Platform.AppKit.MacBackend(title, width, height, chrome);

        if (OperatingSystem.IsWindows())
            return new Vibrant.UI.Platform.Win32.Win32Backend(title, width, height, chrome);

        if (OperatingSystem.IsMacOS())
            return new Vibrant.UI.Platform.AppKit.MacBackend(title, width, height, chrome);

        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
            return new Vibrant.UI.Platform.X11.X11Backend(title, width, height, chrome);

        Trace.WriteLine($"没有可用的窗口后端（{Environment.OSVersion}），退到离屏。");
        return new HeadlessBackend(width, height);
    }
}

/// <summary>离屏后端：不建窗口，按固定间隔跑帧，用于截图与自动化验证。</summary>
public sealed class HeadlessBackend : WindowBackend
{
    private readonly double _scale;
    private bool _closed;
    private Point _imeCaret;

    public HeadlessBackend(double width, double height)
    {
        ClientSize = new Size(width, height);
        _scale = double.TryParse(Environment.GetEnvironmentVariable("VUI_SCALE"), out var s) && s > 0 ? s : 1;

        var ms = int.TryParse(Environment.GetEnvironmentVariable("VUI_HEADLESS_MS"), out var m) ? m : 2500;
        Lifetime = TimeSpan.FromMilliseconds(ms);
    }

    public TimeSpan Lifetime { get; }

    public override double Scaling => _scale;

    public override bool IsMaximized => false;

    public string? Clipboard { get; set; }

    public override void Show()
    {
        RaiseResized(ClientSize, _scale);
    }

    public override void Run(Func<bool> idle)
    {
        var started = Stopwatch.StartNew();
        var last = Stopwatch.GetTimestamp();

        while (!_closed)
        {
            var dt = (Stopwatch.GetTimestamp() - last) / (double)Stopwatch.Frequency;
            last = Stopwatch.GetTimestamp();

            if (!idle())
            {
                // 没有动画时也别把 CPU 打满：睡到下一帧
                Thread.Sleep(4);
            }

            if (started.Elapsed > Lifetime)
                break;

            _ = dt;
        }
    }

    public override void Close() => _closed = true;

    public override void Invalidate() { }

    public override void SetTitle(string title) { }

    public override void SetCursor(CursorKind cursor) { }

    public override void SetImeCaret(Point clientPoint) => _imeCaret = clientPoint;

    public Point ImeCaret => _imeCaret;

    public override void ToggleMaximize() { }

    public override void Minimize() { }

    public override string? GetClipboardText() => Clipboard;

    public override void SetClipboardText(string text) => Clipboard = text;
}
