using SkiaSharp;

namespace VibrantbitLauncher.Helpers;

/// <summary>
/// 包内字体：只内置 HarmonyOS Sans SC（鸿蒙 SC），不依赖系统安装中文字体。
///
/// <para>
/// Windows 10 起中日韩字体是「可选功能」，英文版 / 精简版 / 只装了部分字体包的系统上
/// 会出现「下载中心」里的「载」变方块这类缺字现象。随包只带一份裁到 GB2312 全量 +
/// 界面全部文案字符的 HarmonyOS Sans SC（Regular / Bold），并默认优先使用它，
/// 保证任何电脑上中文观感一致且绝不缺字。
/// </para>
///
/// <para>
/// 排障开关：<c>VBL_FONT=system</c> 回退到系统字体；<c>VBL_FONT=builtin</c> 等同默认。
/// </para>
/// </summary>
public static class AppFonts
{
    private const string BundledFile = "HarmonyOS_Sans_SC_Regular.ttf";
    private const string BundledBoldFile = "HarmonyOS_Sans_SC_Bold.ttf";

    /// <summary>按需把包内字体注入渲染层。找不到文件时静默跳过。</summary>
    public static void LoadBundled()
    {
        var mode = Environment.GetEnvironmentVariable("VBL_FONT");
        var forceSystem = string.Equals(mode, "system", StringComparison.OrdinalIgnoreCase);

        if (forceSystem)
        {
            Fonts.SetBundledTypeface(null);
            Serilog.Log.Information("字体：强制使用系统字体（VBL_FONT=system）");
            return;
        }

        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", BundledFile);

        try
        {
            var regular = LoadTypeface(BundledFile);
            var bold = LoadTypeface(BundledBoldFile);

            if (regular is null)
            {
                Serilog.Log.Warning("内置字体无法解析：{Path}", path);
                return;
            }

            if (!Fonts.CanRenderChinese(regular))
                Serilog.Log.Warning("内置字体不含汉字字形，中文仍可能显示为方块");

            Fonts.SetBundledTypeface(regular, bold ?? regular);
            // 默认优先内置鸿蒙 SC：系统字体缺字 / 字体替换是朋友电脑上「下□中心」的根源
            Fonts.SetPreferBundled(true);

            Serilog.Log.Information(
                "界面字体：{Family}（内置鸿蒙 SC 已加载；系统探测：{System}）",
                Fonts.Describe(),
                HasSystemChineseFont() ? "有中文字体" : "无中文字体");
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "加载内置中文字体失败");
        }
    }

    private static SKTypeface? LoadTypeface(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", fileName);
        if (File.Exists(path))
            return SKTypeface.FromFile(path);

        // 单文件发布：字体嵌在 exe 里，磁盘上没有这个文件
        using var stream = EmbeddedAssets.Open($"Assets/Fonts/{fileName}");
        return stream is null ? null : Parse(stream);
    }

    /// <summary>
    /// 从流解析字体。先直接交给 Skia；失败就整块拷进内存再解析 ——
    /// 有些自定义流不满足 <c>FromStream</c> 对可定位流的要求。
    /// </summary>
    private static SKTypeface? Parse(Stream stream)
    {
        try
        {
            var direct = SKTypeface.FromStream(stream);
            if (direct is not null)
                return direct;
        }
        catch
        {
            // 落到下面用字节重试
        }

        try
        {
            if (stream.CanSeek)
                stream.Position = 0;

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            using var data = SKData.CreateCopy(buffer.ToArray());
            return SKTypeface.FromData(data);
        }
        catch
        {
            return null;
        }
    }

    private static readonly string[] PreferredFamilies =
    {
        "Microsoft YaHei UI", "Microsoft YaHei", "Noto Sans CJK SC", "Noto Sans SC",
        "Source Han Sans SC", "PingFang SC", "Hiragino Sans GB", "WenQuanYi Micro Hei",
    };

    /// <summary>系统里有没有能画汉字的中文字体。</summary>
    private static bool HasSystemChineseFont()
    {
        try
        {
            foreach (var family in PreferredFamilies)
            {
                var typeface = SKTypeface.FromFamilyName(family);
                if (typeface is null)
                    continue;

                if (typeface.ContainsGlyph('中'))
                    return true;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "探测系统中文字体失败");
        }

        return false;
    }
}
