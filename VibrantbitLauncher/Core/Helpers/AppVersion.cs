using System.Reflection;

namespace VibrantbitLauncher.Helpers;

/// <summary>
/// 程序版本号。四段式（Major.Minor.Build.Revision），从程序集元数据读，
/// 与 csproj 里的 <c>&lt;Version&gt;</c> 一致。
/// </summary>
public static class AppVersion
{
    /// <summary>展示用版本串，读不到时给 "0.0.0.0"。</summary>
    public static string Display
    {
        get
        {
            try
            {
                var assembly = Assembly.GetEntryAssembly();
                return assembly?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                       ?? assembly?.GetName().Version?.ToString()
                       ?? "0.0.0.0";
            }
            catch
            {
                return "0.0.0.0";
            }
        }
    }

    /// <summary>解析成 <see cref="Version"/>；解析不了按 0.0.0.0。</summary>
    public static Version Current =>
        Version.TryParse(Display.Split('+')[0], out var version) ? version : new Version(0, 0, 0, 0);
}
