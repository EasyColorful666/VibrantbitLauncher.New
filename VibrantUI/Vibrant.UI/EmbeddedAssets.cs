using System.Reflection;

namespace Vibrant.UI;

/// <summary>
/// 包里带的图片 / 字体：优先读磁盘上的同名文件，找不到再去程序集的嵌入资源里翻。
///
/// <para>
/// 发布成单文件时，<c>Assets/</c> 整个目录会嵌进 exe —— 旁边只留一个 exe 才是「单文件」。
/// 开发期仍然走磁盘（改了图不用重编译），两条路对调用方完全一样。
/// </para>
/// </summary>
public static class EmbeddedAssets
{
    private static readonly Dictionary<string, string> Index =
        new(StringComparer.OrdinalIgnoreCase);

    private static bool _indexed;
    private static readonly object Gate = new();

    /// <summary>
    /// 外部资源提供者：在嵌入资源里找不到时问它一次。
    ///
    /// <para>
    /// 应用把资源压进了自己的载荷（见 VibrantbitLauncher 的 <c>Payload</c>），
    /// 那些字节不在 manifest 里，只能由应用挂一个回调过来。返回 null 表示"我也没有"。
    /// </para>
    /// </summary>
    public static Func<string, Stream?>? Provider { get; set; }

    /// <summary>打开一个内嵌资源；不存在返回 null。</summary>
    public static Stream? Open(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var key = Normalize(path);

        lock (Gate)
        {
            if (!_indexed)
            {
                Index.Clear();
                foreach (var name in assembly.GetManifestResourceNames())
                    Index[Normalize(name)] = name;

                _indexed = true;
            }
        }

        if (Index.TryGetValue(key, out var resource))
            return assembly.GetManifestResourceStream(resource);

        return Provider?.Invoke(key);
    }

    /// <summary>
    /// 统一分隔符与大小写：MSBuild 的 <c>%(RecursiveDir)</c> 展开成反斜杠，
    /// 而 XAML 里写的是正斜杠，比较前先归一化。
    /// </summary>
    private static string Normalize(string path)
        => path.Replace('\\', '/').TrimStart('/');
}
