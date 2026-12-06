using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Serilog;
using VibrantbitLauncher.Localization.Translations;

namespace VibrantbitLauncher.Localization;

/// <summary>界面语言。</summary>
public enum AppLanguage
{
    Chinese,
    English
}

/// <summary>
/// 运行时翻译。
///
/// <para>
/// <b>为什么用中文原文当键：</b>这个项目所有界面文案本来就是写死的中文，
/// 若改成「键 → 译文」，几百个 XAML 属性全要重写一遍，改错一处就是空白界面。
/// 反过来把中文原文当键，XAML 一个字都不用动，词典只是「中文 → English」的对照表。
/// </para>
///
/// <para>
/// <b>怎么覆盖到界面：</b>Vibrant.UI 的控件在写入文案属性时统一过一道
/// <see cref="TextTranslate.Transform"/>，译文在值写入的那一刻就替换掉，
/// 运行期才赋值的状态文字也自动包含在内。切换语言时外壳重建当前页面。
/// </para>
/// </summary>
public static class Localize
{
    private static readonly Dictionary<string, string> Exact = new(StringComparer.Ordinal);
    private static readonly List<PatternEntry> Patterns = new();

    /// <summary>已经算过的动态文案，避免同一句话反复走正则。</summary>
    private static readonly Dictionary<string, string> Cache = new(StringComparer.Ordinal);

    private static bool _ready;

    /// <summary>当前语言。</summary>
    public static AppLanguage Current { get; private set; } = AppLanguage.Chinese;

    public static bool IsEnglish => Current == AppLanguage.English;

    /// <summary>语言变了（界面已经重算完）。托盘菜单之类自己建文字的地方要跟着刷新。</summary>
    public static event Action? Changed;

    // ============================ 对外 ============================

    /// <summary>启动时调一次：定下语言并把文本钩子挂上。</summary>
    public static void Initialize()
    {
        if (_ready)
            return;

        Current = ResolveLanguage(SettingsService.Current.Language);

        TranslationTable.Load();

        var patterns = new List<PatternEntry>();
        foreach (var (zh, en) in TranslationTable.En)
        {
            if (zh.Length == 0)
                continue;

            if (zh.Contains('{'))
                patterns.Add(PatternEntry.Create(zh, en));
            else
                Exact[zh] = en;
        }

        // 字面量长的先试：「约 {0} 秒」和「{0} 秒」都能套住「约 42 秒」，
        // 短的先命中就会得到「约 42 s」这种半中半英。
        patterns.Sort((a, b) => b.LiteralLength.CompareTo(a.LiteralLength));
        Patterns.AddRange(patterns);

        TextTranslate.Transform = T;
        _ready = true;

        Log.Information("界面语言：{Lang}（词条 {Exact} 条 + 模式 {Patterns} 条）",
            Current, Exact.Count, Patterns.Count);
    }

    /// <summary>切换语言。外壳订阅 <see cref="Changed"/> 后重建页面。</summary>
    public static void SetLanguage(AppLanguage language)
    {
        if (!_ready || language == Current)
            return;

        Current = language;
        Cache.Clear();

        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "语言切换通知发出失败");
        }
    }

    /// <summary>取译文；没有对应词条时返回原文。</summary>
    public static string T(string? text)
    {
        if (string.IsNullOrEmpty(text) || Current == AppLanguage.Chinese || !_ready)
            return text ?? string.Empty;

        if (Exact.TryGetValue(text, out var hit))
            return hit;

        if (Cache.TryGetValue(text, out var cached))
            return cached;

        var translated = MatchPattern(text);
        if (translated is not null)
        {
            Cache[text] = translated;
            return translated;
        }

        // 记下「查过了、没有」，下次不必再跑一遍正则
        Cache[text] = text;
        return text;
    }

    /// <summary>先翻译带占位符的模板，再把参数填进去。</summary>
    public static string Tf(string format, params object?[] args)
    {
        try
        {
            return string.Format(CultureInfo.CurrentCulture, T(format), args);
        }
        catch (FormatException)
        {
            // 译文里占位符写错了也不能让界面崩，退回原文
            return string.Format(CultureInfo.CurrentCulture, format, args);
        }
    }

    /// <summary>只有一个占位符时的简写。</summary>
    public static string Tf(string format, object? arg) => Tf(format, new[] { arg });

    // ============================ 内部 ============================

    /// <summary>把带 <c>{0}</c> 的键当正则去套一句实际文案，套中了返回填好的译文。</summary>
    private static string? MatchPattern(string text)
    {
        foreach (var pattern in Patterns)
        {
            var match = pattern.Regex.Match(text);
            if (match.Success)
                return pattern.Render(match);
        }

        return null;
    }

    private static AppLanguage ResolveLanguage(string? configured)
    {
        if (string.Equals(configured, "en-US", StringComparison.OrdinalIgnoreCase))
            return AppLanguage.English;

        if (string.Equals(configured, "zh-CN", StringComparison.OrdinalIgnoreCase))
            return AppLanguage.Chinese;

        return DetectSystemLanguage();
    }

    /// <summary>
    /// 没选过语言时按系统猜。只看「当前区域名是不是以 zh 开头」——
    /// 比读注册表简单，也不会因为系统是「中文（新加坡）」这类给判错。
    /// </summary>
    public static AppLanguage DetectSystemLanguage()
    {
        try
        {
            var name = CultureInfo.CurrentUICulture.Name;
            return name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                ? AppLanguage.Chinese
                : AppLanguage.English;
        }
        catch
        {
            return AppLanguage.Chinese;
        }
    }

    /// <summary>一条「带占位符的词条」：键换成正则，译文按捕获组填空。</summary>
    private sealed class PatternEntry
    {
        private readonly string _english;
        private readonly int[] _holes;

        private PatternEntry(Regex regex, string english, int[] holes, int literalLength)
        {
            Regex = regex;
            _english = english;
            _holes = holes;
            LiteralLength = literalLength;
        }

        public Regex Regex { get; }

        /// <summary>键里除去占位符剩下多少个字 —— 越具体（越长）的模式越该先匹配。</summary>
        public int LiteralLength { get; }

        public static PatternEntry Create(string chinese, string english)
        {
            var holes = new List<int>();
            var builder = new StringBuilder("^");

            for (var i = 0; i < chinese.Length; i++)
            {
                var c = chinese[i];

                if (c == '{' && i + 2 < chinese.Length && char.IsDigit(chinese[i + 1]) && chinese[i + 2] == '}')
                {
                    holes.Add(chinese[i + 1] - '0');
                    builder.Append("(.*?)");
                    i += 2;
                    continue;
                }

                builder.Append(Regex.Escape(c.ToString()));
            }

            builder.Append('$');

            return new PatternEntry(
                new Regex(builder.ToString(), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)),
                english,
                holes.ToArray(),
                chinese.Length - holes.Count * 3);
        }

        public string Render(Match match)
        {
            var result = new StringBuilder(_english);

            for (var i = 0; i < _holes.Length; i++)
            {
                var value = i + 1 < match.Groups.Count ? match.Groups[i + 1].Value : string.Empty;
                result.Replace("{" + _holes[i] + "}", value);
            }

            return result.ToString();
        }
    }
}
