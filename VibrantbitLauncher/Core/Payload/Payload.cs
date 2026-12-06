using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;

namespace VibrantbitLauncher;

/// <summary>
/// 压缩载荷：把「托管依赖 + 原生库 + 资源」装进 exe 里的一层 Brotli，运行时再解开。
///
/// <para>
/// <b>为什么需要这一层</b>：框架依赖（SelfContained=false）的单文件发布不允许压缩
/// （MSBuild 直接报 NETSDK1176），于是 10.9 MB 的 libSkiaSharp、几 MB 的中文字体与壁纸
/// 只能原样躺在 exe 里。既然框架不给压，就自己压：编译前把这几类文件打成 <c>payload.bin</c>
/// 嵌进程序集，并把它们从发布列表里摘掉。
/// </para>
///
/// <para>
/// <b>运行时怎么接</b>：
/// 托管程序集 → <see cref="AssemblyLoadContext.Default"/> 的 Resolving 事件，按名字从内存加载；
/// 原生库 → 落到 <c>%LOCALAPPDATA%\VibrantbitLauncher\runtime\&lt;载荷散列&gt;\</c>，再用
/// DllImportResolver 指过去（SkiaSharp 的 DllImport 只写死了 "libSkiaSharp"，磁盘上必须真有一个文件）；
/// 资源（图片 / 字体）→ 挂在 <see cref="Vibrant.UI.EmbeddedAssets.Provider"/> 上，按名字直接给流。
/// </para>
///
/// <para>
/// 载荷不存在时（比如直接跑 bin 下的旧产物）什么都不做，程序照常按普通多文件方式运行。
/// </para>
/// </summary>
internal static class Payload
{
    private const string ResourceName = "payload.bin";

    private const byte KindAssembly = 0;
    private const byte KindNative = 1;
    private const byte KindAsset = 2;

    private static readonly Dictionary<string, byte[]> Assemblies = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, byte[]> Assets = new(StringComparer.OrdinalIgnoreCase);

    private static string? _nativePath;
    private static bool _installed;

    /// <summary>载荷是否已装好（自检 / 排障用）。</summary>
    public static bool IsInstalled => _installed;

    /// <summary>
    /// 装载荷。必须在碰任何第三方类型（SkiaSharp / Serilog / MinecraftLaunch）之前调用，
    /// 所以它出现在 <c>Main</c> 的第一行。
    /// </summary>
    public static void Install()
    {
        if (_installed)
            return;

        try
        {
            var assembly = typeof(Payload).Assembly;
            using var resource = assembly.GetManifestResourceStream(ResourceName);

            if (resource is null)
                return;

            using var buffered = new MemoryStream();
            resource.CopyTo(buffered);
            var compressed = buffered.ToArray();

            var cacheKey = Convert.ToHexString(SHA256.HashData(compressed))[..16].ToLowerInvariant();

            using var decompressed = new MemoryStream();
            using (var brotli = new BrotliStream(new MemoryStream(compressed), CompressionMode.Decompress))
                brotli.CopyTo(decompressed);

            decompressed.Position = 0;
            using var reader = new BinaryReader(decompressed, Encoding.UTF8);

            var magic = reader.ReadBytes(4);
            if (magic.Length != 4 || magic[0] != (byte)'V' || magic[1] != (byte)'B'
                || magic[2] != (byte)'L' || magic[3] != (byte)'P')
            {
                Log("载荷魔数不对，跳过");
                return;
            }

            var version = reader.ReadByte();
            if (version != 1)
            {
                Log($"载荷版本 {version} 不认识，跳过");
                return;
            }

            var count = reader.ReadInt32();
            var nativeBytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < count; i++)
            {
                var kind = reader.ReadByte();

                // MSBuild 的 %(RecursiveDir) 展开成反斜杠，资源键统一按正斜杠存。
                var name = reader.ReadString().Replace('\\', '/');
                var length = reader.ReadInt32();
                var bytes = reader.ReadBytes(length);

                switch (kind)
                {
                    case KindAssembly:
                        Assemblies[name] = bytes;
                        break;

                    case KindNative:
                        nativeBytes[name] = bytes;
                        break;

                    case KindAsset:
                        Assets[name] = bytes;
                        break;
                }
            }

            AssemblyLoadContext.Default.Resolving += OnResolving;

            ExtractNative(nativeBytes, cacheKey);

            _installed = true;
            Log($"载荷已装载：程序集 {Assemblies.Count} 个，资源 {Assets.Count} 个，原生库 {(nativeBytes.Count > 0 ? "已解出" : "无")}");
        }
        catch (Exception ex)
        {
            // 载荷坏了不该让启动器直接躺下：退回普通多文件加载，让真正的问题在别处暴露。
            Log("载荷装载失败：" + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// 把资源钩子挂到框架上（图片 / 字体从此走载荷）。
    ///
    /// <para>
    /// <b>为什么单独一个方法</b>：JIT 会把方法内出现的类型记号全部解析掉，
    /// 而 <see cref="Install"/> 是在第三方 dll 还只存在于载荷里的时候跑的 ——
    /// 只要它里面出现 <c>Vibrant.UI.EmbeddedAssets</c>，还没解压就先抛
    /// <c>Could not load file or assembly 'Vibrant.UI'</c>。
    /// 所以这一句必须待在"载荷装完之后才 JIT"的方法里，由启动链第 2 步调用。
    /// </para>
    /// </summary>
    public static void HookAssets()
    {
        if (_installed)
            Vibrant.UI.EmbeddedAssets.Provider = OpenAsset;
    }

    /// <summary>按名字取资源（键形如 <c>Assets/bg1.jpg</c>）；没有就返回 null。</summary>
    public static Stream? OpenAsset(string path)
    {
        var key = path.Replace('\\', '/').TrimStart('/');
        return Assets.TryGetValue(key, out var bytes) ? new MemoryStream(bytes, writable: false) : null;
    }

    private static Assembly? OnResolving(AssemblyLoadContext context, AssemblyName name)
    {
        if (string.IsNullOrEmpty(name.Name))
            return null;

        var key = name.Name.Contains(',') ? name.Name : name.Name + ".dll";
        if (!Assemblies.TryGetValue(key, out var bytes))
            return null;

        using var stream = new MemoryStream(bytes, writable: false);
        return context.LoadFromStream(stream);
    }

    /// <summary>
    /// 原生库文件名按平台不同：Windows 是 libSkiaSharp.dll，Linux 是 libSkiaSharp.so。
    /// 只判前缀，别写死扩展名 —— 写死的话 Linux 包解得出 .so 却挂不上解析器，
    /// SkiaSharp 的 DllImport("libSkiaSharp") 会直接在缓存目录之外找库然后崩掉。
    /// </summary>
    private static bool IsSkiaNative(string name)
        => name.StartsWith("libSkiaSharp.", StringComparison.OrdinalIgnoreCase);

    /// <summary>原生库落盘 + 给 SkiaSharp 挂 DllImportResolver。</summary>
    private static void ExtractNative(Dictionary<string, byte[]> nativeBytes, string cacheKey)
    {
        if (nativeBytes.Count == 0)
            return;

        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VibrantbitLauncher",
            "runtime",
            cacheKey);

        Directory.CreateDirectory(directory);

        string? skiaPath = null;

        foreach (var (name, bytes) in nativeBytes)
        {
            var target = Path.Combine(directory, name);

            // 大小一致就认为已经解过：缓存目录带载荷散列，内容变了会换目录。
            if (File.Exists(target) && new FileInfo(target).Length == bytes.Length)
            {
                if (IsSkiaNative(name))
                    skiaPath = target;
                continue;
            }

            var temporary = target + ".tmp";
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, target, overwrite: true);

            if (IsSkiaNative(name))
                skiaPath = target;
        }

        if (skiaPath is null)
            return;

        _nativePath = skiaPath;

        try
        {
            // 先把 SkiaSharp 拉起来（走上面的 Resolving），才能给它挂解析器。
            var skia = AssemblyLoadContext.Default.Assemblies
                .FirstOrDefault(a => a.GetName().Name == "SkiaSharp")
                ?? Assembly.Load(new AssemblyName("SkiaSharp"));

            // 只接管 "libSkiaSharp" 这一个名字，其他必须交回给运行时默认解析。
            // 返回 IntPtr.Zero = "我不管，你按常规找"。若一律返回 libSkiaSharp，
            // SkiaSharp 内部对 Kernel32（InitializeCriticalSectionEx）这类 P/Invoke 也会被劫走，
            // 表现成启动即 EntryPointNotFoundException。
            NativeLibrary.SetDllImportResolver(skia, (name, _, _) =>
                name.Contains("SkiaSharp", StringComparison.OrdinalIgnoreCase)
                    ? NativeLibrary.Load(skiaPath)
                    : IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Log("原生库解析器挂载失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 载荷相关的日志。引导阶段 Serilog 还没起来（文件名就是它自己的依赖），
    /// 所以这里只在设了环境变量时写到 stderr，平时完全静默。
    /// </summary>
    private static void Log(string message)
    {
        if (Environment.GetEnvironmentVariable("VBL_PAYLOAD_LOG") == "1")
            Console.Error.WriteLine("[payload] " + message);
    }
}
