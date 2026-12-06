using System.IO.Compression;
using System.Text;

namespace PayloadPacker;

/// <summary>
/// 把「托管依赖 + 原生库 + 资源」压成一个载荷文件（Brotli）。
///
/// <para>
/// 为什么需要它：框架依赖的单文件发布**不支持压缩**（NETSDK1176），
/// 于是 10.9 MB 的 libSkiaSharp.dll、几 MB 的中文字体和壁纸只能原样躺在 exe 里。
/// 这里自己做一层压缩，运行时由 <c>Payload</c> 解压：托管程序集从内存加载、
/// 原生库落到缓存目录、资源按名字直接取流。
/// </para>
///
/// <para>
/// 载荷格式（<b>压缩前</b>，全部小端）：
/// <code>
///   "VBLP"     4 字节魔数
///   1          格式版本
///   int32      条目数
///   每一条：
///     byte     类型（0 = 托管程序集 / 1 = 原生库 / 2 = 资源）
///     string   名字（BinaryWriter 的长度前缀 UTF-8）
///     int32    长度
///     bytes    内容
/// </code>
/// </para>
///
/// <para>用法：<c>PayloadPacker --out payload.bin --list list.txt --quality 11</c>，
/// 清单每行 <c>类型\t名字\t绝对路径</c>。</para>
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        string? output = null;
        string? listPath = null;
        var quality = 11;

        for (var i = 0; i < args.Length - 1; i++)
        {
            switch (args[i])
            {
                case "--out":
                    output = args[++i];
                    break;
                case "--list":
                    listPath = args[++i];
                    break;
                case "--quality":
                    quality = int.Parse(args[++i]);
                    break;
            }
        }

        if (output is null || listPath is null)
        {
            Console.Error.WriteLine("用法：PayloadPacker --out <文件> --list <清单> [--quality 0-11]");
            return 2;
        }

        var entries = ReadList(listPath);
        if (entries.Count == 0)
        {
            Console.Error.WriteLine("清单为空，拒绝生成载荷");
            return 3;
        }

        // 先写到临时文件，成功后再替换：中途失败不会留下半截载荷被当成有效缓存。
        // 临时名带进程号 —— 并发构建（或上次崩溃留下的残骸）不会互相锁住同一个文件。
        var temporary = $"{output}.{Environment.ProcessId}.tmp";

        try
        {
            long rawTotal = 0;
            using (var file = File.Create(temporary))
            using (var brotli = new BrotliStream(file, Quality(quality), leaveOpen: false))
            using (var writer = new BinaryWriter(brotli, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(new byte[] { (byte)'V', (byte)'B', (byte)'L', (byte)'P' });
                writer.Write((byte)1);
                writer.Write(entries.Count);

                foreach (var entry in entries)
                {
                    var bytes = File.ReadAllBytes(entry.Path);
                    rawTotal += bytes.Length;

                    writer.Write((byte)entry.Kind);
                    writer.Write(entry.Name);
                    writer.Write(bytes.Length);
                    writer.Write(bytes);
                }

                writer.Flush();
            }

            File.Move(temporary, output, overwrite: true);

            Console.WriteLine($"[payload] {entries.Count} 个条目  {rawTotal / 1048576.0:0.00} MB → "
                + $"{new FileInfo(output).Length / 1048576.0:0.00} MB");
            return 0;
        }
        catch (Exception ex)
        {
            // 打包失败要说清是哪一步，别甩一串堆栈给 MSBuild 看。
            Console.Error.WriteLine($"[payload] 打包失败：{ex.GetType().Name}: {ex.Message}");

            try { File.Delete(temporary); } catch { /* 删不掉就算了，下次用新名字 */ }
            return 4;
        }
    }

    private readonly record struct Entry(byte Kind, string Name, string Path);

    private static List<Entry> ReadList(string listPath)
    {
        var entries = new List<Entry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var line in File.ReadAllLines(listPath))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var parts = line.Split('\t');
            if (parts.Length < 3)
                continue;

            var kind = parts[0].Trim() switch
            {
                "dll" => (byte)0,
                "native" => (byte)1,
                "asset" => (byte)2,
                _ => (byte)255
            };

            var name = parts[1].Trim();
            var path = parts[2].Trim();

            if (kind == 255 || name.Length == 0 || !File.Exists(path))
                continue;

            // 同名条目只留第一个：MSBuild 偶尔会把同一个 dll 列两次。
            if (!seen.Add($"{kind}:{name}"))
                continue;

            entries.Add(new Entry(kind, name, path));
        }

        return entries;
    }

    private static CompressionLevel Quality(int quality) => quality switch
    {
        >= 11 => CompressionLevel.SmallestSize,
        <= 1 => CompressionLevel.Fastest,
        _ => CompressionLevel.Optimal
    };
}
