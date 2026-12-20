using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MinecraftLaunch.Base.Enums;
using MinecraftLaunch.Base.Models.Game;
using MinecraftLaunch.Components.Logging;
using VibrantbitLauncher.Helpers;

namespace VibrantbitLauncher.Services;

/// <summary>一条崩溃分析结论。</summary>
public sealed class CrashFinding
{
    /// <summary>一句话结论（标题，已走翻译）。</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>为什么这么判、接下来怎么做。</summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>从日志 / 崩溃报告里摘出来的原始证据行。</summary>
    public string? Evidence { get; init; }
}

/// <summary>一次崩溃分析的完整结果。</summary>
public sealed class CrashAnalysisResult
{
    public IReadOnlyList<CrashFinding> Findings { get; init; } = Array.Empty<CrashFinding>();
    public IReadOnlyList<string> SuspiciousMods { get; init; } = Array.Empty<string>();
    public IReadOnlyCollection<CrashReasons> Reasons { get; init; } = Array.Empty<CrashReasons>();
    public string CrashReportFolder { get; init; } = string.Empty;
    public string? ReportPath { get; init; }
    public string? LogPath { get; init; }
    public string Summary { get; init; } = string.Empty;
}

/// <summary>
/// 崩溃日志分析：把「崩溃报告 + latest.log + LogAnalyzer」三路信息合成玩家看得懂、能落地的结论。
///
/// <para>
/// <see cref="LogAnalyzer"/> 覆盖的是已知的崩溃原因枚举；这里额外补上它不产出的
/// <b>证据行</b>（例如到底哪个类文件版本不对、缺的是哪个前置、哪个 jar 损坏），
/// 并把结论与 <see cref="CrashRepairService"/> 的修复动作共用同一组
/// <see cref="CrashReasons"/>，避免「说是一个原因、修的是另一个」。
/// </para>
/// </summary>
public static class CrashLogAnalyzer
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Compiled;

    private const int MaxScanChars = 256 * 1024;

    public static CrashAnalysisResult Analyze(MinecraftEntry? entry, string instanceId, int exitCode)
    {
        var reasons = new List<CrashReasons>();
        var suspicious = new List<string>();
        var findings = new List<CrashFinding>();

        // ---------- 1. 库自带的崩溃分析（原因枚举 + 可疑模组） ----------
        if (entry is not null)
        {
            try
            {
                var analyzed = new LogAnalyzer(entry).Analyze();
                if (analyzed?.CrashReasons is { } rs)
                    reasons.AddRange(rs);
                if (analyzed?.SuspiciousMods is { } sm)
                    suspicious.AddRange(sm.Where(s => !string.IsNullOrWhiteSpace(s)));
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "LogAnalyzer 分析失败，继续走文本分析");
            }
        }

        // ---------- 2. 收集崩溃报告与日志 ----------
        var mcFolder = SafeMinecraftFolder();
        var crashFolder = ResolveCrashFolder(mcFolder, instanceId);
        var reportPath = FindNewestReport(crashFolder) ?? FindNewestReport(SafeCombine(mcFolder, "crash-reports"));
        var logPath = ResolveLatestLog(mcFolder, instanceId);

        var reportText = reportPath is null ? null : ReadHead(reportPath, MaxScanChars);
        var logText = logPath is null ? null : ReadTail(logPath, MaxScanChars);
        var text = string.Join("\n", new[] { reportText, logText }.Where(t => !string.IsNullOrWhiteSpace(t)));

        // LogAnalyzer 自己给出的原因先留一份快照：下面文本规则会往 reasons 里补条目，
        // 那些条目已经对应各自的结论，不能再用 Describe() 重复生成一条空泛的 Finding。
        var libraryReasons = reasons.Distinct().ToList();

        // ---------- 3. 基于文本的实质性规则 ----------
        // 顺序即「越具体、越能直接修」越靠前；同类只出一条。
        AddIf(findings, reasons, AnalyzeMemory(text));
        AddIf(findings, reasons, AnalyzeJavaClassVersion(text));
        AddIf(findings, reasons, AnalyzeMissingDependency(text));
        AddIf(findings, reasons, AnalyzeDuplicateMods(text));
        AddIf(findings, reasons, AnalyzeMixin(text));
        AddIf(findings, reasons, AnalyzeCorruptFile(text));
        AddIf(findings, reasons, AnalyzeGraphics(text));
        AddIf(findings, reasons, AnalyzeMissingClassOrMethod(text));
        AddIf(findings, reasons, AnalyzeModLoading(text));
        AddIf(findings, reasons, AnalyzeNativeCrash(text, exitCode));

        // ---------- 4. LogAnalyzer 给出的原因（上面没覆盖到的补成结论） ----------
        foreach (var reason in libraryReasons)
        {
            var title = CrashRepairService.Describe(reason);
            if (findings.Any(f => string.Equals(f.Title, title, StringComparison.Ordinal)))
                continue;

            findings.Add(new CrashFinding
            {
                Title = title,
                Detail = "自动分析在崩溃堆栈 / 日志里匹配到了这个已知问题。",
            });
        }

        // ---------- 5. 可疑模组 ----------
        foreach (var mod in ExtractModsFromText(text))
            suspicious.Add(mod);

        var mods = suspicious
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToList();

        // ---------- 6. 兜底结论 ----------
        if (findings.Count == 0)
        {
            findings.Add(new CrashFinding
            {
                Title = "未能自动识别出明确原因，请查看崩溃报告文件。",
                Detail = "日志里没有出现已知的报错特征。可以打开崩溃报告，搜索 «Caused by» 看第一处真正的异常。",
            });
        }

        var summary = $"最可能的原因：{findings[0].Title}";

        return new CrashAnalysisResult
        {
            Findings = findings,
            SuspiciousMods = mods,
            Reasons = reasons.Distinct().ToList(),
            CrashReportFolder = crashFolder,
            ReportPath = reportPath,
            LogPath = logPath,
            Summary = summary,
        };
    }

    // ==================== 规则 ====================

    private static CrashFinding? AnalyzeMemory(string text)
    {
        var m = Regex.Match(text,
            @"java\.lang\.OutOfMemoryError[^\r\n]*|OutOfMemoryError[^\r\n]*|Could not reserve enough space for object heap[^\r\n]*|GC overhead limit exceeded[^\r\n]*|There is insufficient memory for the Java Runtime Environment[^\r\n]*",
            Opts);
        if (!m.Success)
            return null;

        return new CrashFinding
        {
            Title = CrashRepairService.Describe(CrashReasons.InsufficientMemory),
            Detail = "日志里出现了内存分配失败的异常。通常是最大内存设得太小、本机内存紧张，或分配时被其它程序占满；可以在下面的「一键修复」里直接调大最大内存。",
            Evidence = Clip(m.Value),
        };
    }

    private static CrashFinding? AnalyzeJavaClassVersion(string text)
    {
        var m = Regex.Match(text,
            @"UnsupportedClassVersionError[^\r\n]*|\(class file version (\d+)(?:\.\d+)?\)|compiled by a more recent version of the Java Runtime \(class file version (\d+)(?:\.\d+)?\)",
            Opts);
        if (!m.Success)
            return null;

        var raw = Regex.Match(m.Value, @"class file version (\d+)", Opts);
        var version = raw.Success && int.TryParse(raw.Groups[1].Value, out var cv) ? cv : 0;
        var javaMajor = JavaMajorFromClassVersion(version);

        var detail = javaMajor > 0
            ? $"检测到类文件版本 {version}（由 Java {javaMajor} 编译），说明当前启动用的 Java 版本太低或与模组不匹配。可以用下面的「一键修复」切到合适的 Java {javaMajor}。"
            : "Java 版本与模组 / 游戏不匹配（类文件版本错误）。可以用下面的「一键修复」自动切换到匹配的 Java。";

        return new CrashFinding
        {
            Title = CrashRepairService.Describe(CrashReasons.UnsupportedJavaClassVersionError),
            Detail = detail,
            Evidence = Clip(m.Value),
        };
    }

    private static CrashFinding? AnalyzeMissingDependency(string text)
    {
        var missing = new List<string>();

        // NeoForge / Forge 1.13+：「Missing or unsupported mandatory dependencies:」下面的 Mod ID 行
        foreach (Match m in Regex.Matches(text,
                     @"Mod ID:\s*'([^']+)',\s*Requested by:\s*'([^']+)'[^\r\n]*?Actual version:\s*'([^']*)'", Opts))
        {
            var id = m.Groups[1].Value.Trim();
            var by = m.Groups[2].Value.Trim();
            var actual = m.Groups[3].Value.Trim();
            if (id.Length == 0 || id.Equals("minecraft", StringComparison.OrdinalIgnoreCase)
                || id.Equals("neoforge", StringComparison.OrdinalIgnoreCase)
                || id.Equals("forge", StringComparison.OrdinalIgnoreCase))
                continue;

            missing.Add(actual.Length == 0 || actual.Contains("MISSING", StringComparison.OrdinalIgnoreCase)
                ? $"{id}（被 {by} 需要）"
                : $"{id} 版本不对（{by} 要求，当前 {actual}）");
        }

        // 老式 Forge：「Mod X requires Y」
        foreach (Match m in Regex.Matches(text,
                     @"(?:^|\n)\s*Mod\s+(?:File\s+)?([^\r\n]{1,80}?)\s+(?:requires|needs)\s+([^\r\n]{1,120}?)(?:\r?\n|$)", Opts))
        {
            var need = m.Groups[2].Value.Trim(' ', '.', '"', '\'');
            if (need.Length == 0 || need.Contains("java", StringComparison.OrdinalIgnoreCase))
                continue;

            missing.Add(need);
        }

        if (missing.Count == 0)
            return null;

        var list = string.Join("、", missing.Distinct(StringComparer.OrdinalIgnoreCase).Take(6));

        return new CrashFinding
        {
            Title = "缺少前置模组或版本不匹配",
            Detail = $"整合包 / 模组要求的这些前置没有安装或版本不对：{list}。补装对应前置（或升级到要求的版本）后重试。",
            Evidence = Clip(missing[0]),
        };
    }

    private static CrashFinding? AnalyzeDuplicateMods(string text)
    {
        var m = Regex.Match(text,
            @"Duplicate mods?[^\r\n]*|duplicate mod[^\r\n]*|Attempted to register a mod with the same id[^\r\n]*|Mod\s+[^\r\n]{1,80}\s+already\s+(?:loaded|registered)[^\r\n]*",
            Opts);
        if (!m.Success)
            return null;

        var bracket = Regex.Match(m.Value, @"\[([^\]]+)\]");
        var noise = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "duplicate", "mods", "mod", "found", "already", "loaded", "registered",
            "same", "id", "attempted", "to", "register", "a", "with", "the", "is",
            "following", "detected", "modid", "and", "exists", "present",
        };

        IEnumerable<string> raw = bracket.Success
            ? bracket.Groups[1].Value.Split(new[] { ',', ';', ' ', '&' }, StringSplitOptions.RemoveEmptyEntries)
            : Regex.Matches(m.Value, @"[a-z0-9_.-]{2,}", Opts).Select(x => x.Value);

        var ids = raw
            .Select(x => x.Trim())
            .Where(x => x.Length > 1 && !noise.Contains(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .ToList();
        var extra = string.Join("、", ids);
        var detail = extra.Length > 0
            ? $"日志显示同一个模组装了多份或在重复注册：{extra}。保留一份、把多余的副本移出 mods 目录即可。"
            : "日志显示同一个模组装了多份。加载器不允许两份同名模组，把多余的副本移出 mods 目录即可。";

        return new CrashFinding
        {
            Title = CrashRepairService.Describe(CrashReasons.ModInstalledRepeatedly),
            Detail = detail,
            Evidence = Clip(m.Value),
        };
    }

    private static CrashFinding? AnalyzeMixin(string text)
    {
        var m = Regex.Match(text,
            @"(?:(?:Mixin apply failed|InvalidMixinException|MixinTransformerError|InjectionError|MixinApplyError)[^\r\n]*|Mixin target [^\r\n]{1,120}could not be found[^\r\n]*)",
            Opts);
        if (!m.Success)
            return null;

        var root = ExtractMixinRoot(text);
        var detail = root.Length > 0
            ? $"模组 {root} 的 Mixin 注入失败：通常是它和同功能模组冲突（两个都修改了同一处逻辑），或与当前游戏 / 加载器版本不兼容。可以先参考下面的可疑模组逐个禁用排查。"
            : "某个模组的 Mixin 注入失败：通常是它和同功能模组冲突，或与当前游戏 / 加载器版本不兼容。可以先参考下面的可疑模组逐个禁用排查。";

        return new CrashFinding
        {
            Title = CrashRepairService.Describe(CrashReasons.ModMixinFailed),
            Detail = detail,
            Evidence = Clip(m.Value),
        };
    }

    private static CrashFinding? AnalyzeCorruptFile(string text)
    {
        var m = Regex.Match(text,
            @"(?:ZipException[^\r\n]*|invalid LOC header[^\r\n]*|error in opening zip file[^\r\n]*|Invalid or corrupted (?:jar|zip|file)[^\r\n]*|Corrupt (?:jar|zip)[^\r\n]*|Error loading (?:file|mod)[^\r\n]*\.jar[^\r\n]*)",
            Opts);
        if (!m.Success)
            return null;

        var file = Regex.Match(m.Value, @"[^\s:""']+\.(?:jar|zip)", Opts).Value;
        if (file.Length == 0)
            file = Regex.Match(text, @"[^\s:""']+\.(?:jar|zip)", Opts).Value;

        var detail = file.Length > 0
            ? $"读到损坏的文件：{file}。通常是下载不完整或写入时被中断，重新下载这个文件即可。"
            : "读到损坏的 jar / zip 文件。通常是下载不完整或写入时被中断，重新下载对应的模组或本体即可。";

        return new CrashFinding
        {
            Title = "文件损坏或下载不完整",
            Detail = detail,
            Evidence = Clip(m.Value),
        };
    }

    private static CrashFinding? AnalyzeGraphics(string text)
    {
        var m = Regex.Match(text,
            @"(?:Pixel format not accelerated[^\r\n]*|The driver does not appear to support OpenGL[^\r\n]*|GL_INVALID_[A-Z_]+[^\r\n]*|GLFW error[^\r\n]*|Failed to create (?:GLFW )?window[^\r\n]*|WGL:[^\r\n]*|OpenGL [^\r\n]{0,40}not supported[^\r\n]*|Fatal error in LWJGL[^\r\n]*)",
            Opts);
        if (!m.Success)
            return null;

        return new CrashFinding
        {
            Title = CrashRepairService.Describe(CrashReasons.GraphicsCardDoesNotSupportOpenGL),
            Detail = "日志里有 OpenGL / 显卡初始化失败的记录。常见于显卡驱动过旧（核显也要更新）、用了远程桌面 / 虚拟机，或光影 / 高清资源包超出显卡能力。",
            Evidence = Clip(m.Value),
        };
    }

    private static CrashFinding? AnalyzeMissingClassOrMethod(string text)
    {
        var m = Regex.Match(text,
            @"(?:NoClassDefFoundError|NoSuchMethodError|NoSuchFieldError|ClassNotFoundException|AbstractMethodError)[^\r\n]*",
            Opts);
        if (!m.Success)
            return null;

        var symbol = Regex.Match(m.Value, @":\s*([^\s\r\n]+)").Groups[1].Value;
        var detail = symbol.Length > 0
            ? $"日志里出现找不到类 / 方法的异常：{symbol}。通常是某个模组与当前游戏版本或加载器版本不匹配，检查对应模组是否支持这个版本。"
            : "日志里出现找不到类 / 方法的异常。通常是某个模组与当前游戏 / 加载器版本不匹配，检查可疑模组是否支持当前版本。";

        return new CrashFinding
        {
            Title = "模组与游戏或加载器版本不匹配",
            Detail = detail,
            Evidence = Clip(m.Value),
        };
    }

    private static CrashFinding? AnalyzeModLoading(string text)
    {
        var m = Regex.Match(text,
            @"(?:ModLoadingException[^\r\n]*|Failed to create mod instance[^\r\n]*|Error during pre-loading[^\r\n]*|Failed to load mod[^\r\n]*|Exception caught during firing event[^\r\n]*)",
            Opts);
        if (!m.Success)
            return null;

        var mod = Regex.Match(m.Value, @"modid\s*[:=]?\s*['""]?([a-z0-9_.-]{2,40})", Opts).Groups[1].Value;
        if (mod.Length == 0)
            mod = Regex.Match(m.Value, @"Failed to load mod\s+['""]?([a-z0-9_.-]{2,40})", Opts).Groups[1].Value;
        var detail = mod.Length > 0
            ? $"模组 {mod} 在加载或初始化阶段报错。可以对照下面的可疑模组逐个禁用排查，必要时升级或移除它。"
            : "某个模组在加载或初始化阶段报错。请对照下面的可疑模组逐个排查，必要时升级或移除它。";

        return new CrashFinding
        {
            Title = CrashRepairService.Describe(CrashReasons.ModInitializationFailed),
            Detail = detail,
            Evidence = Clip(m.Value),
        };
    }

    private static CrashFinding? AnalyzeNativeCrash(string text, int exitCode)
    {
        // 先找具体的异常 / 崩溃帧（能带出是哪个本地库），没有才退回 fatal error 头一行
        var specific = Regex.Match(text,
            @"(?:EXCEPTION_ACCESS_VIOLATION[^\r\n]*|EXCEPTION_STACK_OVERFLOW[^\r\n]*|SIGSEGV[^\r\n]*|hs_err_pid[^\r\n]*|Problematic frame:(?:\r?\n[^\r\n]*){0,2})",
            Opts);
        var generic = Regex.Match(text, @"A fatal error has been detected by the Java Runtime[^\r\n]*", Opts);
        var m = specific.Success ? specific : generic;

        var isAccessViolation = unchecked((uint)exitCode) == 0xC0000005u;
        var isStackOverflow = unchecked((uint)exitCode) == 0xC00000FDu;

        if (!m.Success && !isAccessViolation && !isStackOverflow)
            return null;

        var detail = isAccessViolation
            ? "进程以 0xC0000005（访问冲突）退出：JVM 访问了非法内存。常见于显卡驱动、输入法 / 覆盖层注入，或 LWJGL / 模组原生库不兼容。"
            : "JVM 报告了本地崩溃（访问冲突 / 栈溢出等），或进程被系统直接结束。常见于显卡驱动、输入法 / 覆盖层注入，或本地库不兼容。";

        return new CrashFinding
        {
            Title = "JVM 本地崩溃或进程被系统终止",
            Detail = detail,
            Evidence = m.Success ? Clip(m.Value) : $"退出代码 0x{unchecked((uint)exitCode):X8}",
        };
    }

    // ==================== 提取辅助 ====================

    private static void AddIf(List<CrashFinding> findings, List<CrashReasons> reasons, CrashFinding? finding)
    {
        if (finding is null)
            return;

        if (findings.Any(f => string.Equals(f.Title, finding.Title, StringComparison.Ordinal)))
            return;

        // 已经命中更具体的规则（Mixin / 加载器 / 损坏 / 显卡等）时，
        // 不再追加这条由异常名反推的泛化结论 —— 例如 Mixin 失败堆栈里的 NoSuchFieldError。
        if (finding.Title == "模组与游戏或加载器版本不匹配" && findings.Count > 0)
            return;

        findings.Add(finding);

        // 按标题反查原因枚举，保证「结论」与下面「一键修复」用的是同一组信号
        if (ReasonForFinding(finding.Title) is { } reason)
            reasons.Add(reason);
    }

    private static CrashReasons? ReasonForFinding(string title)
    {
        if (title == CrashRepairService.Describe(CrashReasons.InsufficientMemory))
            return CrashReasons.InsufficientMemory;
        if (title == CrashRepairService.Describe(CrashReasons.UnsupportedJavaClassVersionError))
            return CrashReasons.UnsupportedJavaClassVersionError;
        if (title == CrashRepairService.Describe(CrashReasons.ModInstalledRepeatedly))
            return CrashReasons.ModInstalledRepeatedly;
        if (title == CrashRepairService.Describe(CrashReasons.ModMixinFailed))
            return CrashReasons.ModMixinFailed;
        if (title == CrashRepairService.Describe(CrashReasons.GraphicsCardDoesNotSupportOpenGL))
            return CrashReasons.GraphicsCardDoesNotSupportOpenGL;
        if (title == CrashRepairService.Describe(CrashReasons.ModInitializationFailed))
            return CrashReasons.ModInitializationFailed;

        return title switch
        {
            "缺少前置模组或版本不匹配" => CrashReasons.ModLoaderError,
            "文件损坏或下载不完整" => CrashReasons.FileOrContentCheckFailed,
            "模组与游戏或加载器版本不匹配" => null,
            _ => null,
        };
    }

    private static string ExtractMixinRoot(string text)
    {
        var patterns = new[]
        {
            @"Mod File:?\s*([^\r\n]+?\.jar)",
            @"from mod\s+([a-z0-9_.-]+)",
            @"mixin config\s+([a-z0-9_.-]+)\.mixins",
            @"([a-z0-9_.-]+)\.mixins\.json",
            @"modid\s*[:=]\s*['""]?([a-z0-9_.-]+)",
        };

        foreach (var pattern in patterns)
        {
            var m = Regex.Match(text, pattern, Opts);
            if (m.Success && m.Groups[1].Value.Trim().Length > 0)
                return m.Groups[1].Value.Trim();
        }

        return string.Empty;
    }

    private static IEnumerable<string> ExtractModsFromText(string text)
    {
        foreach (Match m in Regex.Matches(text, @"Mod File:?\s*([^\r\n]+?\.jar)", Opts))
            yield return Path.GetFileNameWithoutExtension(m.Groups[1].Value.Trim());

        foreach (Match m in Regex.Matches(text, @"Middleware mod\s+['""]?([^\s'""]+)|Failed to load mod\s+['""]?([^\s'""]+)", Opts))
        {
            var v = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (!string.IsNullOrWhiteSpace(v))
                yield return v.Trim();
        }
    }

    /// <summary>类文件主版本号（52 = Java 8、61 = Java 17、65 = Java 21…）换算成 Java 主版本；未知返回 0。</summary>
    public static int JavaMajorFromClassVersion(int classVersion) => classVersion switch
    {
        45 => 1, 46 => 2, 47 => 3, 48 => 4, 49 => 5, 50 => 6, 51 => 7, 52 => 8,
        53 => 9, 54 => 10, 55 => 11, 56 => 12, 57 => 13, 58 => 14, 59 => 15,
        60 => 16, 61 => 17, 62 => 18, 63 => 19, 64 => 20, 65 => 21, 66 => 22,
        67 => 23, 68 => 24, 69 => 25, 70 => 26,
        _ => 0,
    };

    private static string Clip(string value)
    {
        var line = Regex.Replace(value.Trim(), @"\s*\r?\n\s*", " ｜ ");
        return line.Length <= 240 ? line : line[..240] + "…";
    }

    // ==================== 文件 ====================

    private static string SafeMinecraftFolder()
    {
        try { return SettingsService.ResolveMinecraftFolder(); }
        catch { return string.Empty; }
    }

    private static string SafeCombine(string a, string b)
    {
        try { return Path.Combine(a, b); }
        catch { return string.Empty; }
    }

    private static string ResolveCrashFolder(string mcFolder, string instanceId)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(instanceId))
                return GameInstanceHelper.ResolveInstanceFolder(instanceId, "crash-reports");
        }
        catch
        {
            // 落回根目录
        }

        return string.IsNullOrWhiteSpace(mcFolder) ? string.Empty : Path.Combine(mcFolder, "crash-reports");
    }

    private static string? FindNewestReport(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return null;

        try
        {
            return new DirectoryInfo(folder)
                .GetFiles("*.txt")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault()?.FullName;
        }
        catch
        {
            return null;
        }
    }

    private static string? ResolveLatestLog(string mcFolder, string instanceId)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(instanceId))
            {
                var isolated = GameInstanceHelper.ResolveInstanceFolder(instanceId, Path.Combine("logs", "latest.log"));
                if (File.Exists(isolated))
                    return isolated;
            }

            if (!string.IsNullOrWhiteSpace(mcFolder))
            {
                var root = Path.Combine(mcFolder, "logs", "latest.log");
                if (File.Exists(root))
                    return root;
            }

            // 版本隔离实例的日志也可能只写在实例目录下（按构造路径兜底）
            if (!string.IsNullOrWhiteSpace(mcFolder) && !string.IsNullOrWhiteSpace(instanceId))
            {
                var inst = Path.Combine(mcFolder, "versions", instanceId, "logs", "latest.log");
                if (File.Exists(inst))
                    return inst;
            }
        }
        catch
        {
            // 日志缺失不影响分析
        }

        return null;
    }

    private static string ReadHead(string path, int maxChars)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var len = (int)Math.Min(maxChars, stream.Length);
            var buffer = new byte[len];
            var read = stream.Read(buffer, 0, len);
            return Encoding.UTF8.GetString(buffer, 0, read);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ReadTail(string path, int maxChars)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var len = (int)Math.Min(maxChars, stream.Length);
            stream.Seek(-len, SeekOrigin.End);
            var buffer = new byte[len];
            var read = stream.Read(buffer, 0, len);
            return Encoding.UTF8.GetString(buffer, 0, read);
        }
        catch
        {
            return string.Empty;
        }
    }
}
