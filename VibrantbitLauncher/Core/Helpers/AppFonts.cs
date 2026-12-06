using SkiaSharp;

namespace VibrantbitLauncher.Helpers;

/// <summary>
/// 包内字体兜底。
///
/// <para>
/// Windows 10 起中日韩字体是「可选功能」，英文版 / 精简版系统上一个中文字体都没有，
/// 现象是整窗中文变方块、英文正常。所以随包带一份裁到 GBK 全量的 Noto Sans SC，
/// 系统缺中文字体时顶上；系统有就用系统的（更贴合各平台观感）。
/// </para>
///
/// <para>
/// <b>不能拿「系统有没有中文字体」来决定要不要加载这一份</b>：
/// <c>SKTypeface.FromFamilyName</c> 走 GDI（会做字体替换），排版用的是
/// <c>SKFontManager.MatchFamily</c>（DirectWrite，严格）—— 在只装了部分字体包的机器上，
/// 前者说"我有微软雅黑"，后者一个都挑不到，最后落到 Segoe UI，整屏方块。
/// 现在改成**无条件加载**，由 <see cref="Vibrant.UI.Fonts.GetTypeface"/> 逐字形验证后决定用谁：
/// 系统字体真能画汉字就用系统的，画不出才换这一份。多占 1.6 MB 内存，换"绝不方块"。
/// </para>
///
/// <para>
/// 排障开关：<c>VBL_FONT=builtin</c> 强制用内置，<c>VBL_FONT=system</c> 强制用系统。
/// </para>
/// </summary>
public static class AppFonts
{
    private const string BundledFile = "NotoSansSC-Subset.otf";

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
            SKTypeface? typeface;

            if (File.Exists(path))
            {
                typeface = SKTypeface.FromFile(path);
            }
            else
            {
                // 单文件发布：字体嵌在 exe 里，磁盘上没有这个文件
                using var stream = EmbeddedAssets.Open($"Assets/Fonts/{BundledFile}");
                typeface = stream is null ? null : Parse(stream);
            }

            if (typeface is null)
            {
                Serilog.Log.Warning("内置字体无法解析：{Path}", path);
                return;
            }

            if (!Fonts.CanRenderChinese(typeface))
                Serilog.Log.Warning("内置字体不含汉字字形，中文仍可能显示为方块");

            Fonts.SetBundledTypeface(typeface, typeface);
            Fonts.SetPreferBundled(string.Equals(mode, "builtin", StringComparison.OrdinalIgnoreCase));

            Serilog.Log.Information(
                "界面字体：{Family}（内置兜底已加载；系统探测：{System}）",
                Fonts.Describe(),
                HasSystemChineseFont() ? "有中文字体" : "无中文字体");
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "加载内置中文字体失败");
        }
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
