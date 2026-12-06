using System.Runtime.InteropServices;
using System.Text;

namespace VibrantbitLauncher.Services;

/// <summary>
/// 文件选择：Windows 走 comdlg32 / shell32 的系统对话框；
/// 其他平台先用 zenity / kdialog（Linux），都没有就返回 null 并给出提示。
/// </summary>
public sealed class FilePickerService : IFilePickerService
{
    public Task<string?> PickFileAsync(string title, params string[] extensions)
        => Task.FromResult(RunOpen(title, extensions, multi: false).FirstOrDefault());

    public Task<List<string>> PickFilesAsync(string title, params string[] extensions)
        => Task.FromResult(RunOpen(title, extensions, multi: true));

    public Task<string?> PickSaveFileAsync(string title, string suggestedName, params string[] extensions)
        => Task.FromResult(RunSave(title, suggestedName, extensions));

    public Task<string?> PickFolderAsync(string title)
        => Task.FromResult(RunFolder(title));

    // ===== Windows =====

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenFileName
    {
        public int lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public string lpstrFilter;
        public string lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public string lpstrFile;
        public int nMaxFile;
        public string lpstrFileTitle;
        public int nMaxFileTitle;
        public string lpstrInitialDir;
        public string lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        public string lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public string lpTemplateName;
        public IntPtr pvReserved;
        public int dwReserved;
        public int flagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetOpenFileNameW(ref OpenFileName ofn);

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetSaveFileNameW(ref OpenFileName ofn);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHBrowseForFolderW(ref BrowseInfo bi);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SHGetPathFromIDListW(IntPtr pidl, StringBuilder path);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr ptr);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BrowseInfo
    {
        public IntPtr hwndOwner;
        public IntPtr pidlRoot;
        public string pszDisplayName;
        public string lpszTitle;
        public int ulFlags;
        public IntPtr lpfn;
        public IntPtr lParam;
        public int iImage;
    }

    private const int OFN_OVERWRITEPROMPT = 0x00000002;
    private const int OFN_FILEMUSTEXIST = 0x00001000;
    private const int OFN_PATHMUSTEXIST = 0x00000800;
    private const int OFN_ALLOWMULTISELECT = 0x00000200;
    private const int OFN_EXPLORER = 0x00080000;
    private const int BIF_RETURNONLYFSDIRS = 0x0001;
    private const int BIF_NEWDIALOGSTYLE = 0x0040;

    private static List<string> RunOpen(string title, string[] extensions, bool multi)
    {
        if (!OperatingSystem.IsWindows())
            return RunUnixOpen(title, extensions, multi);

        var buffer = new string('\0', 8192);
        var ofn = new OpenFileName
        {
            lStructSize = Marshal.SizeOf<OpenFileName>(),
            lpstrFilter = BuildFilter(extensions),
            lpstrFile = buffer,
            nMaxFile = buffer.Length,
            lpstrTitle = title,
            Flags = OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST
                    | (multi ? OFN_ALLOWMULTISELECT : 0)
        };

        if (!GetOpenFileNameW(ref ofn))
            return new List<string>();

        // 多选返回 "目录\0文件1\0文件2\0\0"
        if (!multi)
        {
            var single = ofn.lpstrFile.Split('\0')[0];
            return string.IsNullOrWhiteSpace(single) ? new List<string>() : new List<string> { single };
        }

        var parts = ofn.lpstrFile.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 1)
            return parts.Length == 1 ? new List<string> { parts[0] } : new List<string>();

        var directory = parts[0];
        return parts.Skip(1).Select(name => Path.Combine(directory, name)).ToList();
    }

    private static string? RunSave(string title, string suggestedName, string[] extensions)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        var buffer = new string('\0', 4096);
        if (!string.IsNullOrEmpty(suggestedName))
        {
            buffer = suggestedName + new string('\0', Math.Max(1, 4096 - suggestedName.Length));
        }

        var extension = extensions.FirstOrDefault()?.TrimStart('*', '.');

        var ofn = new OpenFileName
        {
            lStructSize = Marshal.SizeOf<OpenFileName>(),
            lpstrFilter = BuildFilter(extensions),
            lpstrFile = buffer,
            nMaxFile = buffer.Length,
            lpstrTitle = title,
            lpstrDefExt = extension,
            Flags = OFN_EXPLORER | OFN_OVERWRITEPROMPT | OFN_PATHMUSTEXIST
        };

        if (!GetSaveFileNameW(ref ofn))
            return null;

        var path = ofn.lpstrFile.Split('\0')[0];
        return string.IsNullOrWhiteSpace(path) ? null : path;
    }

    private static string? RunFolder(string title)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        var display = new string('\0', 260);
        var bi = new BrowseInfo
        {
            pszDisplayName = display,
            lpszTitle = title,
            ulFlags = BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE
        };

        var pidl = SHBrowseForFolderW(ref bi);
        if (pidl == IntPtr.Zero)
            return null;

        try
        {
            var path = new StringBuilder(1024);
            return SHGetPathFromIDListW(pidl, path) ? path.ToString() : null;
        }
        finally
        {
            CoTaskMemFree(pidl);
        }
    }

    private static string BuildFilter(string[] extensions)
    {
        if (extensions.Length == 0)
            return "所有文件\0*.*\0\0";

        var patterns = extensions.Select(e => e.StartsWith('*') ? e : "*." + e.TrimStart('.'));
        return $"支持的文件\0{string.Join(";", patterns)}\0所有文件\0*.*\0\0";
    }

    // ===== Linux / macOS =====

    private static List<string> RunUnixOpen(string title, string[] extensions, bool multi)
    {
        try
        {
            var filter = extensions.Select(e => e.StartsWith('*') ? e : "*." + e.TrimStart('.')).ToArray();
            if (File.Exists("/usr/bin/zenity"))
            {
                var args = $"--file-selection --title=\"{title}\" "
                           + (multi ? "--multiple " : string.Empty)
                           + string.Join(" ", filter.Select(f => $"--file-filter=\"{f}\""));

                var output = Capture("/usr/bin/zenity", args);
                return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "文件选择器启动失败");
        }

        return new List<string>();
    }

    private static string Capture(string file, string args)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = file,
            Arguments = args,
            RedirectStandardOutput = true,
            UseShellExecute = false
        });

        if (process is null)
            return string.Empty;

        var text = process.StandardOutput.ReadToEnd();
        process.WaitForExit(120_000);
        return text;
    }
}
