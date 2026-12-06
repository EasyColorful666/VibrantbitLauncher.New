using System.Diagnostics;

namespace VibrantbitLauncher;

/// <summary>外壳层的小动作：开目录、开链接。</summary>
public static class ShellActions
{
    public static void OpenFolder(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = OperatingSystem.IsWindows() ? "explorer.exe" : OperatingSystem.IsMacOS() ? "open" : "xdg-open",
                    Arguments = $"\"{path}\"",
                    UseShellExecute = true
                });
                return;
            }

            AppServices.Notifications?.Warning("目录不存在：" + path);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "打开目录失败：{Path}", path);
            AppServices.Notifications?.Error("无法打开目录");
        }
    }

    public static bool SetClipboard(string text)
    {
        try
        {
            Application.Current?.SetClipboardText(text);
            return true;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "写剪贴板失败");
            return false;
        }
    }

    public static string? GetClipboard()
    {
        try
        {
            return Application.Current?.GetClipboardText();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "读剪贴板失败");
            return null;
        }
    }

    public static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "打开链接失败：{Url}", url);
        }
    }
}
