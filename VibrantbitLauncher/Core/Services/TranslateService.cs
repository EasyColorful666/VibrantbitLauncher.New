using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace VibrantbitLauncher.Services;

/// <summary>
/// 资源简介与正文的英译中。
///
/// <para>
/// Modrinth 的 <c>summary</c> / <c>body</c> 基本都是英文，中文用户一屏二十张卡片全是英文
/// 没什么信息量。这里在列表 / 详情加载后**后台翻译**并回填，翻不出来就保留原文，
/// 不阻塞界面、不弹错误。
/// </para>
///
/// <para>
/// <b>翻译端点</b>：优先 MyMemory（对中文的语序处理比谷歌的免密钥端点稳，而且国内可达），
/// 失败时才退回 Google 的 gtx 端点；两者都免密钥，用户不配置任何 Key 也能用。
/// 译文按原文做 key 缓存在内存 + 本地磁盘（<c>%LocalAppData%\VibrantbitLauncher\translate-cache.json</c>），
/// 同一个项目第二次打开不会再打网络请求。
/// </para>
///
/// <para>
/// <b>Markdown</b>：正文是 Markdown。代码块、表格原样保留；标题 / 引用 / 列表只翻文字部分，
/// 段落按块翻译再按原结构拼回去 —— 直接把整篇 markdown 丢给翻译接口会把换行和列表压扁。
/// </para>
/// </summary>
public static class TranslateService
{
    /// <summary>单段最大字符数。MyMemory 单次请求上限约 500 字节，留一点余量。</summary>
    private const int MaxChunkLength = 420;

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(12),
    };

    private static readonly ConcurrentDictionary<string, string> Cache = LoadCache();

    /// <summary>同时在飞的请求数上限：免费端点对并发敏感，打太猛只会全部失败。</summary>
    private static readonly SemaphoreSlim Gate = new(4, 4);

    private static readonly string CacheFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VibrantbitLauncher", "translate-cache.json");

    private static int _dirty;
    private static int _saving;

    // ==================== 对外 ====================

    /// <summary>这段文本「像英文吗」——没有汉字、且至少 3 个拉丁字母。</summary>
    public static bool LooksEnglish(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var letters = 0;
        foreach (var c in text)
        {
            if (c is >= '\u4e00' and <= '\u9fff')
                return false;
            if (c < 128 && char.IsLetter(c))
                letters++;
        }

        return letters >= 3;
    }

    /// <summary>
    /// 翻译成简体中文。返回 <c>null</c> 表示「不用翻 / 翻不出来」，调用方保留原文。
    /// </summary>
    public static async Task<string?> TranslateAsync(string? text, CancellationToken ct = default)
    {
        if (!LooksEnglish(text))
            return null;

        var source = text!.Trim();
        if (Cache.TryGetValue(source, out var cached))
            return cached;

        try
        {
            // 不再在这里抢 Gate：每个 HTTP 请求自己（TranslateOneAsync）抢，避免外层持锁等内层死锁
            var translated = await TranslateChunkedAsync(source, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(translated))
                return null;

            Remember(source, translated);
            return translated;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "简介翻译失败：{Text}", source.Length > 40 ? source[..40] : source);
            return null;
        }
    }

    /// <summary>
    /// 翻译 Markdown 正文：保留标题 / 列表 / 引用 / 代码块结构，只翻文字。
    /// 不需要翻或完全失败时返回 <c>null</c>。
    /// </summary>
    public static async Task<string?> TranslateMarkdownAsync(string? markdown, CancellationToken ct = default)
    {
        if (!LooksEnglish(markdown))
            return null;

        var source = markdown!.Replace("\r\n", "\n").Replace('\r', '\n');
        if (Cache.TryGetValue(MarkdownKey(source), out var cached))
            return cached;

        try
        {
            var result = await TranslateMarkdownCoreAsync(source, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(result) || result == source)
                return null;

            Remember(MarkdownKey(source), result);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "正文翻译失败：{Text}", source.Length > 40 ? source[..40] : source);
            return null;
        }
    }

    // ==================== 普通文本 ====================

    private static async Task<string?> TranslateChunkedAsync(string text, CancellationToken ct)
    {
        var chunks = SplitIntoChunks(text);
        if (chunks.Count == 0)
            return null;

        if (chunks.Count == 1)
            return await TranslateOneAsync(chunks[0], ct).ConfigureAwait(false);

        // 长文本分块并行：免费端点单请求就慢，串行翻一篇长简介要好几秒
        var tasks = chunks.Select(chunk => TranslateOneAsync(chunk, ct)).ToArray();
        var parts = await Task.WhenAll(tasks).ConfigureAwait(false);
        if (parts.Any(p => p is null))
            return null;   // 有一段失败就整条放弃，避免出现「半中文半英文」

        return string.Concat(parts);
    }

    /// <summary>先试 MyMemory，再试 Google 的免密钥端点。</summary>
    private static async Task<string?> TranslateOneAsync(string chunk, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var byMemory = await TryMyMemoryAsync(chunk, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(byMemory))
                return byMemory;

            return await TryGoogleAsync(chunk, ct).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<string?> TryMyMemoryAsync(string chunk, CancellationToken ct)
    {
        try
        {
            var url = "https://api.mymemory.translated.net/get?langpair=en|zh-CN&q="
                      + Uri.EscapeDataString(chunk);

            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);

            if (!doc.RootElement.TryGetProperty("responseData", out var data) ||
                !data.TryGetProperty("translatedText", out var translated))
            {
                return null;
            }

            var value = translated.GetString();
            if (string.IsNullOrWhiteSpace(value))
                return null;

            value = WebUtility.HtmlDecode(value).Trim();

            // 配额用完 / 请求超限时它会把原文原样返回，或回一段 "MYMEMORY WARNING" / "QUERY LENGTH LIMIT EXCEEDED"
            if (string.IsNullOrWhiteSpace(value)
                || value.Contains("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase)
                || value.Contains("QUERY LENGTH LIMIT", StringComparison.OrdinalIgnoreCase)
                || value.Contains("INVALID LANGUAGE PAIR", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, chunk, StringComparison.Ordinal))
            {
                return null;
            }

            return value;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> TryGoogleAsync(string chunk, CancellationToken ct)
    {
        try
        {
            var url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=en&tl=zh-CN&dt=t&q="
                      + Uri.EscapeDataString(chunk);

            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);

            // 形如 [[["译文","原文",null,null,10]],null,"en",...]
            if (doc.RootElement.ValueKind != JsonValueKind.Array ||
                doc.RootElement.GetArrayLength() == 0 ||
                doc.RootElement[0].ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var builder = new StringBuilder();
            foreach (var segment in doc.RootElement[0].EnumerateArray())
            {
                if (segment.ValueKind == JsonValueKind.Array &&
                    segment.GetArrayLength() > 0 &&
                    segment[0].ValueKind == JsonValueKind.String)
                {
                    builder.Append(segment[0].GetString());
                }
            }

            var result = builder.ToString();
            return string.IsNullOrWhiteSpace(result) ? null : result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>按句子切块（尽量在句号 / 换行处断开），保证每块不超过 <see cref="MaxChunkLength"/>。</summary>
    private static List<string> SplitIntoChunks(string text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
            return result;

        if (text.Length <= MaxChunkLength)
        {
            result.Add(text);
            return result;
        }

        var current = new StringBuilder();

        foreach (var piece in SplitSentences(text))
        {
            // 单句本身超长：硬切
            if (piece.Length > MaxChunkLength)
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }

                for (var i = 0; i < piece.Length; i += MaxChunkLength)
                    result.Add(piece.Substring(i, Math.Min(MaxChunkLength, piece.Length - i)));

                continue;
            }

            if (current.Length + piece.Length > MaxChunkLength)
            {
                result.Add(current.ToString());
                current.Clear();
            }

            current.Append(piece);
        }

        if (current.Length > 0)
            result.Add(current.ToString());

        return result.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
    }

    /// <summary>把文本切成句子（保留标点与空格），不追求语言学正确，只要切点合理。</summary>
    private static IEnumerable<string> SplitSentences(string text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var isBreak = c is '.' or '!' or '?' or ';' or '\n';
            if (!isBreak)
                continue;

            // 句号后面紧跟数字（版本号、小数）时不算断句
            if (c == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1]))
                continue;

            var end = i + 1;
            while (end < text.Length && char.IsWhiteSpace(text[end]) && text[end] != '\n')
                end++;

            yield return text[start..end];
            start = end;
            i = end - 1;
        }

        if (start < text.Length)
            yield return text[start..];
    }

    // ==================== Markdown ====================

    private static string MarkdownKey(string source) => "md\u0001" + source;

    /// <summary>一行的结构前缀（标题 / 引用 / 列表）与正文部分。</summary>
    private readonly record struct LineParts(string Prefix, string Content);

    private static LineParts SplitLine(string line)
    {
        // 引用：可能叠好几层 >
        var i = 0;
        while (i < line.Length && line[i] == '>')
        {
            i++;
            if (i < line.Length && line[i] == ' ')
                i++;
        }

        if (i > 0)
            return new LineParts(line[..i], line[i..]);

        // 标题：# 到 ###### 后跟空格
        var hashes = 0;
        while (hashes < line.Length && line[hashes] == '#' && hashes < 7)
            hashes++;
        if (hashes is > 0 and <= 6 && hashes < line.Length && line[hashes] == ' ')
            return new LineParts(line[..(hashes + 1)], line[(hashes + 1)..]);

        // 列表：缩进 + (- / * / + ) 或 (数字.)
        var indent = 0;
        while (indent < line.Length && (line[indent] == ' ' || line[indent] == '\t'))
            indent++;

        if (indent + 2 <= line.Length)
        {
            var c = line[indent];
            if ((c is '-' or '*' or '+') && line[indent + 1] == ' ')
                return new LineParts(line[..(indent + 2)], line[(indent + 2)..]);

            var digits = indent;
            while (digits < line.Length && char.IsDigit(line[digits]))
                digits++;
            if (digits > indent && digits + 1 < line.Length && line[digits] is '.' or ')' && line[digits + 1] == ' ')
                return new LineParts(line[..(digits + 2)], line[(digits + 2)..]);
        }

        return new LineParts(string.Empty, line);
    }

    private static bool IsTableLine(string line)
        => line.TrimStart().StartsWith('|');

    private static bool IsHorizontalRule(string line)
    {
        var t = line.Trim();
        return t.Length >= 3 && (t.All(c => c == '-') || t.All(c => c == '*') || t.All(c => c == '_'));
    }

    private static bool IsFence(string line, out string marker)
    {
        var t = line.TrimStart();
        if (t.StartsWith("```", StringComparison.Ordinal))
        {
            marker = "```";
            return true;
        }

        if (t.StartsWith("~~~", StringComparison.Ordinal))
        {
            marker = "~~~";
            return true;
        }

        marker = string.Empty;
        return false;
    }

    private sealed class MdLine
    {
        /// <summary>原样保留的行（代码块 / 表格 / 分隔线 / 空行）。</summary>
        public string? Raw;
        public string Prefix = string.Empty;
        public string Content = string.Empty;

        /// <summary>被上一段合并消费（软换行）：拼回去时不再单独输出。</summary>
        public bool Consumed;
    }

    private static async Task<string?> TranslateMarkdownCoreAsync(string source, CancellationToken ct)
    {
        var rawLines = source.Split('\n');
        var lines = new List<MdLine>(rawLines.Length);

        // 1) 代码块 / 表格 / 分隔线 / 空行原样保留，其余拆出结构前缀
        var inFence = false;
        var fenceMarker = string.Empty;

        foreach (var raw in rawLines)
        {
            if (IsFence(raw, out var marker))
            {
                if (!inFence)
                {
                    inFence = true;
                    fenceMarker = marker;
                }
                else if (marker == fenceMarker)
                {
                    inFence = false;
                }

                lines.Add(new MdLine { Raw = raw });
                continue;
            }

            if (inFence || string.IsNullOrWhiteSpace(raw) || IsTableLine(raw) || IsHorizontalRule(raw))
            {
                lines.Add(new MdLine { Raw = raw });
                continue;
            }

            var parts = SplitLine(raw);
            lines.Add(new MdLine { Prefix = parts.Prefix, Content = parts.Content });
        }

        // 2) 收集要翻的文本：标题 / 引用 / 列表逐行翻；普通段落把连续软换行并成一段再翻
        var jobs = new List<(int LineIndex, string Text)>();
        var i = 0;
        while (i < lines.Count)
        {
            var line = lines[i];
            if (line.Raw is not null || string.IsNullOrWhiteSpace(line.Content))
            {
                i++;
                continue;
            }

            var content = line.Content.Trim();
            var isList = IsListPrefix(line.Prefix);
            if (isList || line.Prefix.StartsWith('#') || line.Prefix.StartsWith('>'))
            {
                jobs.Add((i, content));
                i++;
                continue;
            }

            var para = new StringBuilder(content);
            var j = i + 1;
            while (j < lines.Count && lines[j].Raw is null && lines[j].Prefix.Length == 0
                   && !string.IsNullOrWhiteSpace(lines[j].Content))
            {
                para.Append(' ').Append(lines[j].Content.Trim());
                lines[j].Consumed = true;
                j++;
            }

            lines[i].Content = para.ToString();
            jobs.Add((i, para.ToString()));
            i = j;
        }

        if (jobs.Count == 0)
            return null;

        // 3) 并行翻译全部片段（Gate 控制并发，保持原顺序）
        var translated = await Task.WhenAll(jobs.Select(job =>
            TranslateLongFragmentAsync(job.Text, ct))).ConfigureAwait(false);

        var any = false;
        for (var n = 0; n < jobs.Count; n++)
        {
            if (translated[n] is { Length: > 0 } text)
            {
                lines[jobs[n].LineIndex].Content = text;
                any = true;
            }
        }

        if (!any)
            return null;

        // 4) 按原结构拼回去
        var output = new List<string>(lines.Count);
        foreach (var line in lines)
        {
            if (line.Consumed)
                continue;

            output.Add(line.Raw ?? (line.Prefix + line.Content.TrimEnd()));
        }

        return string.Join("\n", output);
    }

    private static bool IsListPrefix(string prefix)
    {
        var t = prefix.TrimStart();
        if (t.Length == 0)
            return false;

        return t[0] is '-' or '*' or '+' || char.IsDigit(t[0]);
    }

    private static async Task<string?> TranslateLongFragmentAsync(string text, CancellationToken ct)
    {
        if (!LooksEnglish(text))
            return null;

        if (text.Length <= MaxChunkLength)
            return await TranslateOneAsync(text, ct).ConfigureAwait(false);

        var chunks = SplitIntoChunks(text);
        var parts = await Task.WhenAll(chunks.Select(c => TranslateOneAsync(c, ct))).ConfigureAwait(false);
        if (parts.Any(p => p is null))
            return null;

        return string.Concat(parts);
    }

    // ==================== 缓存 ====================

    private static void Remember(string key, string value)
    {
        Cache[key] = value;
        Interlocked.Exchange(ref _dirty, 1);
        _ = SaveCacheDebouncedAsync();
    }

    private static async Task SaveCacheDebouncedAsync()
    {
        // 连续翻几十条时别每条都写盘：等 3 秒合并成一次
        await Task.Delay(3000).ConfigureAwait(false);
        if (Interlocked.Exchange(ref _saving, 1) == 1)
            return;

        try
        {
            if (Interlocked.Exchange(ref _dirty, 0) == 0)
                return;

            // 只留最近一部分，缓存文件不至于无限长
            Dictionary<string, string> snapshot;
            lock (Cache)
            {
                snapshot = Cache.Count > 4000
                    ? Cache.OrderByDescending(pair => pair.Key.Length).Take(3000).ToDictionary(p => p.Key, p => p.Value)
                    : new Dictionary<string, string>(Cache);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!);
            var json = JsonSerializer.Serialize(snapshot);
            await File.WriteAllTextAsync(CacheFile, json, Encoding.UTF8).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "保存翻译缓存失败");
        }
        finally
        {
            Interlocked.Exchange(ref _saving, 0);
        }
    }

    private static ConcurrentDictionary<string, string> LoadCache()
    {
        try
        {
            if (File.Exists(CacheFile))
            {
                var map = JsonSerializer.Deserialize<Dictionary<string, string>>(
                    File.ReadAllText(CacheFile, Encoding.UTF8));
                if (map is { Count: > 0 })
                    return new ConcurrentDictionary<string, string>(map, StringComparer.Ordinal);
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "读取翻译缓存失败");
        }

        return new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
    }
}
