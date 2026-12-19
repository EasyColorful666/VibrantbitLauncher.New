using System.Collections.Concurrent;
using SkiaSharp;

namespace VibrantbitLauncher.Helpers;

/// <summary>
/// 从壁纸里"认出"主题色。
///
/// <para>
/// 做法很朴素：把图片按网格采样（几十乘几十个点），把每个点拆成色相 / 饱和度 / 亮度，
/// 按「色相分桶、饱和度与明暗居中程度打分」，得票最高的那一桶取加权平均就是主色。
/// 灰白灰黑的像素（饱和度低）几乎不投票，所以一张晚霞照片会识别成橙红，而不是平均出来的灰。
/// </para>
///
/// <para>
/// 识别出来的颜色要当强调色用，所以最后会把饱和度和明度夹进一个「按钮上白字读得清、
/// 浅色深色主题都站得住」的区间 —— 壁纸本身偏灰、偏暗也还能得到一枚可用的颜色。
/// </para>
/// </summary>
public static class WallpaperTheme
{
    /// <summary>识别结果缓存：同一张壁纸反复应用背景时不重复解码。</summary>
    private static readonly ConcurrentDictionary<string, Color?> Cache = new(StringComparer.OrdinalIgnoreCase);

    private const int SampleGrid = 64;

    /// <summary>
    /// 从壁纸取主色。<paramref name="source"/> 可以是本地图片的绝对路径、内置资源 URI（<c>/Assets/…</c>），
    /// 或 <c>dynamic:&lt;id&gt;</c>（内置动态壁纸，按它的一帧样张取色）。识别不出来返回 <c>null</c>。
    /// </summary>
    public static Color? Extract(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return null;

        if (Cache.TryGetValue(source, out var cached))
            return cached;

        Color? result = null;
        try
        {
            result = ExtractCore(source);
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "壁纸取色失败：{Source}", source);
        }

        Cache[source] = result;
        return result;
    }

    /// <summary>清掉缓存（换壁纸文件 / 调色板改了之后用）。</summary>
    public static void ClearCache() => Cache.Clear();

    private static Color? ExtractCore(string source)
    {
        const string dynamicPrefix = "dynamic:";
        if (source.StartsWith(dynamicPrefix, StringComparison.OrdinalIgnoreCase))
        {
            // 内置动态壁纸：把一帧样张画出来再从像素里认颜色 —— 和真正显示在窗口后面的一致
            using var sample = DynamicArt.RenderSample(source[dynamicPrefix.Length..]);
            return sample is null ? null : Analyze(sample);
        }

        using var stream = OpenSource(source);
        if (stream is null)
            return null;

        using var bitmap = SKBitmap.Decode(stream);
        return bitmap is null ? null : Analyze(bitmap);
    }

    /// <summary>打开一个壁纸来源：磁盘文件优先，其次程序内嵌资源。</summary>
    public static Stream? OpenSource(string path)
    {
        // "/Assets/..." 这种根相对路径在 Windows 上会被当成当前盘符根目录下的绝对路径，
        // 磁盘与内嵌两边都接不住；按「程序目录相对」再试一次（与图片壁纸的解析一致）。
        if (!string.IsNullOrEmpty(path) && (path[0] == '/' || path[0] == '\\') && !File.Exists(path))
        {
            try
            {
                var rebased = Path.Combine(AppContext.BaseDirectory, path.TrimStart('/', '\\'));
                if (File.Exists(rebased))
                    return File.OpenRead(rebased);
            }
            catch (Exception)
            {
                // 拼不出来就继续走内嵌资源
            }
        }

        try
        {
            if (File.Exists(path))
                return File.OpenRead(path);
        }
        catch (Exception)
        {
            // 读不了磁盘就继续试内嵌资源
        }

        try
        {
            return EmbeddedAssets.Open(path);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>直接从一张位图里认主色（动态壁纸样张、测试都用这条）。</summary>
    public static Color? Analyze(SKBitmap bitmap)
    {
        if (bitmap.Width < 2 || bitmap.Height < 2)
            return null;

        const int Buckets = 36; // 每 10° 一桶
        var weight = new double[Buckets];
        var satSum = new double[Buckets];
        var litSum = new double[Buckets];
        var hueX = new double[Buckets];
        var hueY = new double[Buckets];

        var stepX = Math.Max(1, bitmap.Width / SampleGrid);
        var stepY = Math.Max(1, bitmap.Height / SampleGrid);

        for (var y = stepY / 2; y < bitmap.Height; y += stepY)
        {
            for (var x = stepX / 2; x < bitmap.Width; x += stepX)
            {
                var px = bitmap.GetPixel(x, y);
                if (px.Alpha < 128)
                    continue;

                var (h, s, l) = ToHsl(px.Red, px.Green, px.Blue);

                // 灰白 / 纯黑几乎没资格当主题色：饱和度低、明度离开中段都会压低权重，
                // 但给一点底噪，免得整张灰图一个桶都没有。
                var w = s * (1 - Math.Abs(l - 0.55) * 1.5);
                if (w < 0.03)
                    w = 0.03;

                var b = (int)(h / (360.0 / Buckets)) % Buckets;
                weight[b] += w;
                satSum[b] += s * w;
                litSum[b] += l * w;
                var rad = h * Math.PI / 180;
                hueX[b] += Math.Cos(rad) * w * s;
                hueY[b] += Math.Sin(rad) * w * s;
            }
        }

        // 相邻两桶算一半票：主色常落在两桶交界，只取整桶会把色相带偏
        var best = -1;
        var bestScore = 0.0;
        for (var i = 0; i < Buckets; i++)
        {
            var score = weight[i] + 0.5 * (weight[(i + Buckets - 1) % Buckets] + weight[(i + 1) % Buckets]);
            if (score > bestScore)
            {
                bestScore = score;
                best = i;
            }
        }

        if (best < 0 || bestScore <= 0.5)
            return null;

        // 主桶 ± 1 一起取加权平均（桶是环形的）
        double wTotal = 0, sTotal = 0, lTotal = 0, xTotal = 0, yTotal = 0;
        for (var d = -1; d <= 1; d++)
        {
            var i = (best + d + Buckets) % Buckets;
            var w = weight[i] * (d == 0 ? 1 : 0.5);
            wTotal += w;
            sTotal += satSum[i] * (d == 0 ? 1 : 0.5);
            lTotal += litSum[i] * (d == 0 ? 1 : 0.5);
            xTotal += hueX[i];
            yTotal += hueY[i];
        }

        if (wTotal <= 0)
            return null;

        var hue = Math.Atan2(yTotal, xTotal) * 180 / Math.PI;
        if (hue < 0)
            hue += 360;

        var sat = Math.Clamp(sTotal / wTotal * 1.25, 0.46, 0.80);
        var lit = Math.Clamp(lTotal / wTotal, 0.38, 0.56);

        // 极端色相（接近 0° / 360° 的红）在深色底上偏暗：稍微提一点亮度
        if (hue < 20 || hue > 335)
            lit = Math.Max(lit, 0.46);

        return FromHsl(hue, sat, lit);
    }

    private static (double H, double S, double L) ToHsl(byte r8, byte g8, byte b8)
    {
        double r = r8 / 255.0, g = g8 / 255.0, b = b8 / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        var d = max - min;

        if (d < 1e-6)
            return (0, 0, l);

        var s = d / (1 - Math.Abs(2 * l - 1));
        double h;
        if (max == r)
            h = 60 * (((g - b) / d) % 6);
        else if (max == g)
            h = 60 * ((b - r) / d + 2);
        else
            h = 60 * ((r - g) / d + 4);

        if (h < 0)
            h += 360;

        return (h, s, l);
    }

    private static Color FromHsl(double h, double s, double l)
    {
        h = ((h % 360) + 360) % 360;
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = l - c / 2;

        double r, g, b;
        if (h < 60) (r, g, b) = (c, x, 0);
        else if (h < 120) (r, g, b) = (x, c, 0);
        else if (h < 180) (r, g, b) = (0, c, x);
        else if (h < 240) (r, g, b) = (0, x, c);
        else if (h < 300) (r, g, b) = (x, 0, c);
        else (r, g, b) = (c, 0, x);

        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round((r + m) * 255), 0, 255),
            (byte)Math.Clamp(Math.Round((g + m) * 255), 0, 255),
            (byte)Math.Clamp(Math.Round((b + m) * 255), 0, 255));
    }
}
