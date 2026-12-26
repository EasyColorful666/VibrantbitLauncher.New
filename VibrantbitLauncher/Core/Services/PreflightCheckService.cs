using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VibrantbitLauncher.Helpers;

namespace VibrantbitLauncher.Services;

/// <summary>一项可由启动前体检自动执行的修复动作。</summary>
public enum PreflightFixKind
{
    None,
    Assets,
    Memory,
    Dependencies,
}

/// <summary>启动前体检发现的一条问题。</summary>
public sealed class PreflightIssue
{
    public string Title { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;

    /// <summary><c>error</c> = 缺了就起不来，必须修；<c>warning</c> = 可能出问题，玩家可选继续。</summary>
    public string Severity { get; init; } = "warning";

    public PreflightFixKind Fix { get; init; } = PreflightFixKind.None;
    public bool CanAutoFix => Fix != PreflightFixKind.None;
}

/// <summary>一次启动前体检的完整结果。</summary>
public sealed class PreflightReport
{
    public string InstanceId { get; init; } = string.Empty;
    public string McVersion { get; init; } = string.Empty;

    public List<PreflightIssue> Issues { get; } = new();

    /// <summary>资源完整性原始报告（修复时要交给 <see cref="AssetRepairService"/>）。</summary>
    public IntegrityReport? Integrity { get; set; }

    /// <summary>模组依赖补全计划（可为空；只有真的缺依赖时才联网解析）。</summary>
    public ModDependencyPlan? DependencyPlan { get; set; }

    public bool IsHealthy => Issues.Count == 0;

    /// <summary>存在必须修复的错误；这类情况不允许「仍然启动」。</summary>
    public bool BlocksLaunch => Issues.Any(i => i.Severity == "error");

    public bool HasAutoFix => Issues.Any(i => i.CanAutoFix);

    public string Summary()
    {
        if (IsHealthy)
            return "体检通过，可以启动";

        var errors = Issues.Count(i => i.Severity == "error");
        var warnings = Issues.Count - errors;
        var parts = new List<string>();
        if (errors > 0) parts.Add($"{errors} 项必须修复");
        if (warnings > 0) parts.Add($"{warnings} 项提醒");
        return string.Join("，", parts);
    }
}

/// <summary>
/// 启动前体检：把原本散落在启动流程里的「资源完整性检查」，扩展成一份玩家看得懂的清单 ——
/// 游戏文件、Java 匹配、内存分配、模组依赖与冲突、磁盘剩余空间。
///
/// <para>
/// 设计原则：<b>快</b>（本地 IO 为主，只有真缺依赖时才联网查一次下载地址）、
/// <b>不误拦</b>（拿不准的一律 warning，允许玩家仍然启动）、
/// <b>能修就修</b>（资源缺失、内存不合理、缺依赖都有一键动作）。
/// </para>
/// </summary>
public static class PreflightCheckService
{
    private const long MinFreeDiskBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>做一次体检；任何单项异常都降级成提醒，绝不让体检本身拦住启动。</summary>
    public static async Task<PreflightReport> CheckAsync(
        string instanceId, string? javaVersion, CancellationToken ct = default)
    {
        var report = new PreflightReport
        {
            InstanceId = instanceId,
            McVersion = instanceId,
        };

        // ① 游戏文件完整性（几百上千次 File.Exists，丢线程池）
        IntegrityReport? integrity = null;
        try
        {
            integrity = await Task.Run(
                () => InstanceIntegrityChecker.Check(GameInstanceHelper.GetMinecraftFolder(), instanceId), ct);
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "启动前体检：资源完整性检查失败");
        }

        report.Integrity = integrity;
        if (integrity is { IsHealthy: false })
        {
            report.Issues.Add(new PreflightIssue
            {
                Title = "游戏文件不完整",
                Detail = integrity.Summary(),
                Severity = "error",
                Fix = PreflightFixKind.Assets,
            });
        }

        // ② Java 版本与可用性
        try
        {
            var requiredMajor = JavaRequirement.Resolve(GameInstanceHelper.GetMinecraftFolder(), instanceId);
            var major = JavaHelper.MajorOf(javaVersion);
            if (major <= 0)
            {
                report.Issues.Add(new PreflightIssue
                {
                    Title = "没找到可用的 Java",
                    Detail = $"这个版本需要 Java {requiredMajor}，当前没有选中可用的 Java。",
                    Severity = "warning",
                });
            }
            else if (requiredMajor > 0 && major < requiredMajor)
            {
                report.Issues.Add(new PreflightIssue
                {
                    Title = "Java 版本偏低",
                    Detail = $"当前是 Java {major}，这个版本需要 Java {requiredMajor} 或更高，建议点「重新扫描」或安装对应 Java。",
                    Severity = "warning",
                });
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "启动前体检：Java 检查失败");
        }

        // ③ 内存分配
        try
        {
            var settings = SettingsService.Current;
            var totalMb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024L * 1024L);
            var maxMb = settings.MaxMemoryMb;

            if (totalMb > 0 && maxMb > totalMb * 0.75)
            {
                var suggested = (int)Math.Clamp(totalMb * 0.5, 1024, 12288);
                suggested = (suggested / 256) * 256;
                report.Issues.Add(new PreflightIssue
                {
                    Title = "内存分配偏大",
                    Detail = $"最大内存设为 {maxMb} MB，超过本机可用内存的 75%（约 {totalMb:0} MB），可能导致系统卡顿或 JVM 起不来；建议 {suggested} MB。",
                    Severity = "warning",
                    Fix = PreflightFixKind.Memory,
                });
            }
            else if (maxMb < 512)
            {
                report.Issues.Add(new PreflightIssue
                {
                    Title = "内存分配偏小",
                    Detail = $"最大内存只有 {maxMb} MB，装了模组时容易反复卡顿或报内存不足；建议 2048 MB 以上。",
                    Severity = "warning",
                    Fix = PreflightFixKind.Memory,
                });
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "启动前体检：内存检查失败");
        }

        // ④ 模组依赖 / 重复 / 加载器不匹配
        try
        {
            var mods = ModDependencyResolver.Analyze(instanceId);
            if (mods.Missing.Count == 0 && mods.Conflicts.Count == 0 && mods.Incompatible.Count == 0)
            {
                // 健康：不打扰
            }
            else
            {
                if (mods.Missing.Count > 0)
                {
                    var names = string.Join("、", mods.Missing.Take(3).Select(m => m.Describe()));
                    var extra = mods.Missing.Count > 3 ? $" 等 {mods.Missing.Count} 个" : string.Empty;
                    ModDependencyPlan? plan = null;
                    var timedOut = false;
                    try
                    {
                        plan = await ModDependencyInstaller.PlanForMissingAsync(instanceId, mods.Missing, ct)
                            .WaitAsync(TimeSpan.FromSeconds(6), ct)
                            .ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        timedOut = true;
                    }

                    report.DependencyPlan = plan;
                    report.Issues.Add(new PreflightIssue
                    {
                        Title = "缺少模组依赖",
                        Detail = $"{names}{extra}。" + (timedOut
                            ? "联网查询下载地址超时，可以稍后点一键修复重试。"
                            : plan is not null && plan.Unresolved.Count > 0
                                ? $"其中 {plan.Unresolved.Count} 个找不到下载地址，需要手动安装。"
                                : "可以一键自动补全。"),
                        Severity = "warning",
                        Fix = plan is { Missing.Count: > 0 } ? PreflightFixKind.Dependencies : PreflightFixKind.None,
                    });
                }

                if (mods.Conflicts.Count > 0)
                {
                    var names = string.Join("、", mods.Conflicts.Take(3).Select(c => c.ModId));
                    report.Issues.Add(new PreflightIssue
                    {
                        Title = "存在重复模组",
                        Detail = $"{names} 装了多份，可能引发加载失败；请在模组管理里保留其中一个。",
                        Severity = "warning",
                    });
                }

                if (mods.Incompatible.Count > 0)
                {
                    report.Issues.Add(new PreflightIssue
                    {
                        Title = "有模组加载器不匹配",
                        Detail = $"{mods.Incompatible.Count} 个模组不属于这个实例使用的加载器，不会生效，建议移除或换成对应版本。",
                        Severity = "warning",
                    });
                }
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "启动前体检：模组检查失败");
        }

        // ⑤ 磁盘剩余空间
        try
        {
            var folder = GameInstanceHelper.GetMinecraftFolder();
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady && drive.AvailableFreeSpace < MinFreeDiskBytes)
                {
                    report.Issues.Add(new PreflightIssue
                    {
                        Title = "磁盘空间不足",
                        Detail = $"{root} 仅剩 {DiskUsageService.FormatSize(drive.AvailableFreeSpace)}，下载依赖或写入存档可能失败。",
                        Severity = "warning",
                    });
                }
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "启动前体检：磁盘检查失败");
        }

        Serilog.Log.Information("启动前体检：{Id} → {Summary}", instanceId, report.Summary());
        return report;
    }

    /// <summary>执行体检报告里所有可自动修复项，返回给玩家看的一句话结果。</summary>
    public static async Task<string> FixAsync(PreflightReport report, CancellationToken ct = default)
    {
        var done = new List<string>();
        var failed = new List<string>();

        if (report.HasAutoFix && report.Integrity is { IsHealthy: false })
        {
            try
            {
                done.Add(await AssetRepairService.RepairAsync(report.Integrity));
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "启动前体检：补全游戏文件失败");
                failed.Add("补全游戏文件失败：" + ex.Message);
            }
        }

        if (report.Issues.Any(i => i.Fix == PreflightFixKind.Memory))
        {
            try
            {
                var settings = SettingsService.Current;
                var totalMb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024L * 1024L);
                var suggested = totalMb > 0
                    ? (int)Math.Clamp(totalMb * 0.5, 1024, 12288)
                    : 2048;
                settings.MaxMemoryMb = (suggested / 256) * 256;
                settings.MinMemoryMb = Math.Min(settings.MinMemoryMb, settings.MaxMemoryMb / 2);
                SettingsService.Save();
                done.Add($"内存已调整为 {settings.MaxMemoryMb} MB");
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "启动前体检：调整内存失败");
                failed.Add("调整内存失败：" + ex.Message);
            }
        }

        if (report.Issues.Any(i => i.Fix == PreflightFixKind.Dependencies) && report.DependencyPlan is not null)
        {
            try
            {
                var (installed, errors) = await ModDependencyInstaller.InstallAsync(report.DependencyPlan, ct: ct);
                done.Add($"补全了 {installed} 个依赖");
                if (errors.Count > 0)
                    failed.Add($"{errors.Count} 个依赖未能自动补全");
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "启动前体检：补全依赖失败");
                failed.Add("补全依赖失败：" + ex.Message);
            }
        }

        if (failed.Count > 0)
            return string.Join("；", done.Concat(failed));

        return done.Count > 0 ? string.Join("；", done) : "没有需要自动修复的项目";
    }
}
