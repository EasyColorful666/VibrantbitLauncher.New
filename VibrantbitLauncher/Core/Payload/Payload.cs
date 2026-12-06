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
/// <b>为什么全程走磁盘、不在内存里摊开</b>：早先的实现是一边解 Brotli 一边把整包
/// （解开后近 20 MB）灌进 MemoryStream，再逐条读出来复制进字典 —— 启动瞬间峰值能到
/// 六七十 MB，而且那几块大数组直接进大对象堆（LOH），之后一直挂在进程上
/// （实测 LOH 常驻 45 MB、碎片 8 MB）。现在改成：
/// 资源流 → 临时文件（顺便算散列）→ 逐条解到缓存目录 → 只保留「名字 → 文件路径」。
/// 托管程序集用 <c>LoadFromAssemblyPath</c> 映射加载，资源按需开文件流，
/// 进程里不再有任何一份载荷数据的副本。
/// </para>
///
/// <para>
/// <b>运行时怎么接</b>：
/// 托管程序集 → <see cref="AssemblyLoadContext.Default"/> 的 Resolving 事件，按名字从缓存目录加载；
/// 原生库 → 落在 <c>%LOCALAPPDATA%\VibrantbitLauncher\runtime\&lt;载荷散列&gt;\</c>，再用
/// DllImportResolver 指过去（SkiaSharp 的 DllImport 只写死了 "libSkiaSharp"，磁盘上必须真有一个文件）；
/// 资源（图片 / 字体）→ 挂在 <see cref="Vibrant.UI.EmbeddedAssets.Provider"/> 上，按名字开文件流。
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

    /// <summary>解包目录里的索引文件：一行一条「类型 \t 名字」。</summary>
    private const string IndexFileName = "payload.idx";

    private static readonly Dictionary<string, string> AssemblyFiles = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> AssetFiles = new(StringComparer.OrdinalIgnoreCase);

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

        string? tempFile = null;

        try
        {
            var assembly = typeof(Payload).Assembly;
            using var resource = assembly.GetManifestResourceStream(ResourceName);

            // 多文件构建（或者别的形态）没有载荷：磁盘上就有 dll，正常加载即可。
            if (resource is null)
                return;

            // ① 资源流 → 临时文件，边写边算散列。不在这里 ToArray()：
            //    压缩包本身 6 MB，摊进内存就是一块直接进 LOH 的大数组。
            tempFile = Path.Combine(Path.GetTempPath(), $"vbl-payload-{Environment.ProcessId}.bin");

            string cacheKey;
            using (var sha = SHA256.Create())
            {
                using (var target = File.Create(tempFile))
                using (var crypto = new CryptoStream(target, sha, CryptoStreamMode.Write, leaveOpen: true))
                {
                    resource.CopyTo(crypto);
                    crypto.FlushFinalBlock();
                }

                cacheKey = Convert.ToHexString(sha.Hash!)[..16].ToLowerInvariant();
            }

            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "VibrantbitLauncher",
                "runtime",
                cacheKey);

            var indexFile = Path.Combine(directory, IndexFileName);

            if (!TryReadIndex(indexFile, directory))
            {
                Extract(tempFile, directory, indexFile);
                if (!TryReadIndex(indexFile, directory))
                    throw new InvalidOperationException("解包后的索引文件读不出来");
            }
            else
            {
                Log("复用上次解好的载荷目录");
            }

            AssemblyLoadContext.Default.Resolving += OnResolving;

            HookNative();

            _installed = true;
            Log($"载荷已装载：程序集 {AssemblyFiles.Count} 个，资源 {AssetFiles.Count} 个，"
                + $"原生库 {(string.IsNullOrEmpty(_nativePath) ? "无" : "已就绪")}");
        }
        catch (Exception ex)
        {
            // 载荷坏了不该让启动器直接躺下：退回普通多文件加载，让真正的问题在别处暴露。
            Log("载荷装载失败：" + ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            // 压缩包已经解开，临时文件用完就删；删不掉也不影响运行。
            if (tempFile is not null)
            {
                try { File.Delete(tempFile); } catch { /* 被占用就算了 */ }
            }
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
        if (!AssetFiles.TryGetValue(key, out var file))
            return null;

        try
        {
            return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex)
        {
            Log($"资源打不开（{key}）：{ex.GetType().Name}");
            return null;
        }
    }

    /// <summary>
    /// 把载荷逐条解到 <paramref name="directory"/> 下。
    ///
    /// <para>
    /// 用 80 KB 的共享缓冲一块块搬，<b>不</b> <c>ReadBytes(length)</c>：
    /// 那样每条都要新分配一块和条目等长的数组（libSkiaSharp 一份就 10.9 MB，直接进 LOH）。
    /// </para>
    /// </summary>
    private static void Extract(string payloadFile, string directory, string indexFile)
    {
        Directory.CreateDirectory(directory);

        using var file = File.OpenRead(payloadFile);
        using var brotli = new BrotliStream(file, CompressionMode.Decompress);
        using var reader = new BinaryReader(brotli, Encoding.UTF8);

        var magic = reader.ReadBytes(4);
        if (magic.Length != 4 || magic[0] != (byte)'V' || magic[1] != (byte)'B'
            || magic[2] != (byte)'L' || magic[3] != (byte)'P')
        {
            throw new InvalidDataException("载荷魔数不对");
        }

        var version = reader.ReadByte();
        if (version != 1)
            throw new InvalidDataException($"载荷版本 {version} 不认识");

        var count = reader.ReadInt32();
        var buffer = new byte[81920];
        var index = new StringBuilder(count * 48);

        for (var i = 0; i < count; i++)
        {
            var kind = reader.ReadByte();

            // MSBuild 的 %(RecursiveDir) 展开成反斜杠，资源键统一按正斜杠存。
            var name = reader.ReadString().Replace('\\', '/');
            var length = reader.ReadInt32();

            var target = TargetFile(directory, kind, name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            using (var output = File.Create(target, length > 0 ? Math.Min(length, 1 << 16) : 8192))
            {
                var remaining = length;
                while (remaining > 0)
                {
                    var read = reader.Read(buffer, 0, Math.Min(buffer.Length, remaining));
                    if (read <= 0)
                        throw new EndOfStreamException("载荷被截断");

                    output.Write(buffer, 0, read);
                    remaining -= read;
                }
            }

            index.Append((char)('0' + kind)).Append('\t').Append(name).Append('\n');

            if (kind == KindNative && IsSkiaNative(name))
                _nativePath = target;
        }

        File.WriteAllText(indexFile, index.ToString());
    }

    /// <summary>读索引文件，把「名字 → 路径」装回字典。目录里东西不全就返回 false（触发重新解包）。</summary>
    private static bool TryReadIndex(string indexFile, string directory)
    {
        AssemblyFiles.Clear();
        AssetFiles.Clear();

        if (!File.Exists(indexFile))
            return false;

        try
        {
            foreach (var line in File.ReadLines(indexFile))
            {
                var tab = line.IndexOf('\t');
                if (tab <= 0)
                    continue;

                var kind = line[0];
                var name = line[(tab + 1)..];
                var path = TargetFile(directory, (byte)(kind - '0'), name);

                if (!File.Exists(path))
                    return false;

                switch (kind)
                {
                    case '0':
                        AssemblyFiles[name] = path;
                        break;

                    case '1':
                        if (IsSkiaNative(name))
                            _nativePath = path;
                        break;

                    case '2':
                        AssetFiles[name] = path;
                        break;
                }
            }

            // 索引存在但一条都没认出来（比如被截断成空文件）：当作没解过。
            return AssemblyFiles.Count > 0 || AssetFiles.Count > 0;
        }
        catch (Exception ex)
        {
            Log("读索引失败：" + ex.GetType().Name);
            return false;
        }
    }

    /// <summary>条目落在缓存目录下的哪个文件。目录分三类，名字里的 <c>/</c> 摊成子目录。</summary>
    private static string TargetFile(string directory, byte kind, string name)
    {
        var folder = kind switch
        {
            KindAssembly => "asm",
            KindNative => "nat",
            _ => "asset"
        };

        var relative = name.Replace('/', Path.DirectorySeparatorChar);
        var root = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;
        var target = Path.GetFullPath(Path.Combine(root, folder, relative));

        // 防 zip slip：载荷是自家构建产出的，但路径拼接这一步不该给"../"留口子。
        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("载荷条目路径越界：" + name);

        return target;
    }

    private static Assembly? OnResolving(AssemblyLoadContext context, AssemblyName name)
    {
        if (string.IsNullOrEmpty(name.Name))
            return null;

        var key = name.Name.Contains(',') ? name.Name : name.Name + ".dll";
        if (!AssemblyFiles.TryGetValue(key, out var path))
            return null;

        // 映射加载：程序集镜像由系统管，托管堆里不留副本（对比 LoadFromStream 要一整块 byte[]）。
        return context.LoadFromAssemblyPath(path);
    }

    private static bool IsSkiaNative(string name)
        => name.StartsWith("libSkiaSharp.", StringComparison.OrdinalIgnoreCase);

    /// <summary>给 SkiaSharp 挂 DllImportResolver，指到解出来的那份原生库。</summary>
    private static void HookNative()
    {
        if (_nativePath is null)
            return;

        var skiaPath = _nativePath;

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
