using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using VibrantbitLauncher.Helpers;

namespace VibrantbitLauncher.Services;

/// <summary>一个源模组迁移到目标实例后的状态。</summary>
public enum ModMigrationStatus
{
    /// <summary>已经在目标版本 / 加载器下找到兼容版本，可以下载安装。</summary>
    Ready,

    /// <summary>目标实例里已经有同一个模组（按 Modrinth 项目 id 或模组 id 认领）。</summary>
    AlreadyInstalled,

    /// <summary>Modrinth 上找不到支持目标游戏版本与加载器的发布。</summary>
    NoCompatibleVersion,

    /// <summary>连项目都没认出来（自制库 / 未收录在 Modrinth），需要手动处理。</summary>
    Unknown,
}

/// <summary>迁移清单里的一条。</summary>
public sealed class ModMigrationItem
{
    public string SourceModId { get; init; } = string.Empty;
    public string SourceName { get; init; } = string.Empty;
    public string SourceVersion { get; init; } = string.Empty;
    public string SourceFileName { get; init; } = string.Empty;
    public string ProjectId { get; init; } = string.Empty;
    public ModMigrationStatus Status { get; init; }

    /// <summary>目标实例将要安装的那个兼容版本号。</summary>
    public string TargetVersionNumber { get; init; } = string.Empty;

    /// <summary>不能迁移时的说明。</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>可下载候选，直接交给 <see cref="ModDependencyInstaller.InstallAsync"/>。</summary>
    public DependencyCandidate? Candidate { get; init; }

    /// <summary>解析出来的 Modrinth 版本，用来继续补它的必需依赖。</summary>
    public ModrinthApi.VersionInfo? ResolvedVersion { get; init; }

    public string DisplayName =>
        string.IsNullOrWhiteSpace(SourceName) ? SourceFileName : SourceName;
}

/// <summary>一份「A 实例 → B 实例」的跨版本模组迁移计划。</summary>
public sealed class ModMigrationPlan
{
    public string SourceInstanceId { get; init; } = string.Empty;
    public string TargetInstanceId { get; init; } = string.Empty;
    public string TargetGameVersion { get; init; } = string.Empty;
    public string TargetLoaderTag { get; init; } = string.Empty;
    public List<ModMigrationItem> Items { get; } = new();

    public int ReadyCount => Items.Count(i => i.Status == ModMigrationStatus.Ready);
    public int AlreadyCount => Items.Count(i => i.Status == ModMigrationStatus.AlreadyInstalled);
    public int BlockedCount => Items.Count(i => i.Status is ModMigrationStatus.NoCompatibleVersion or ModMigrationStatus.Unknown);

    public string Summary()
    {
        if (Items.Count == 0)
            return "源实例里没有识别到模组。";

        var parts = new List<string>();
        if (ReadyCount > 0) parts.Add($"可下载 {ReadyCount} 个");
        if (AlreadyCount > 0) parts.Add($"目标已装 {AlreadyCount} 个");
        if (BlockedCount > 0) parts.Add($"{BlockedCount} 个无兼容版本");
        return string.Join("，", parts);
    }

    /// <summary>把逐条状态渲染成给玩家看的清单。</summary>
    public string Describe()
    {
        var lines = new List<string>
        {
            $"从 {SourceInstanceId} 迁移到 {TargetInstanceId}（目标：Minecraft {TargetGameVersion} · {TargetLoaderTag}）",
            Summary(),
        };

        foreach (var item in Items)
        {
            var tag = item.Status switch
            {
                ModMigrationStatus.Ready => $"可装 → {item.TargetVersionNumber}",
                ModMigrationStatus.AlreadyInstalled => "已装，跳过",
                ModMigrationStatus.NoCompatibleVersion => "无兼容版：",
                ModMigrationStatus.Unknown => "未收录：",
                _ => string.Empty,
            };
            var detail = item.Status is ModMigrationStatus.NoCompatibleVersion or ModMigrationStatus.Unknown
                ? item.Reason
                : $"{item.SourceModId}（源版本 {item.SourceVersion}）";
            lines.Add($"· {item.DisplayName} — {tag}{detail}");
        }

        return string.Join("\n", lines);
    }
}

/// <summary>
/// 跨实例、跨 Minecraft 版本的模组迁移。
///
/// <para>
/// 关键约束：<b>不能把源实例的 jar 直接复制到目标实例</b>。1.21.11 的模组放进 26.3
/// 会直接被加载器拒绝或崩溃，所以这里只按「源实例用了哪些模组」认出 Modrinth 项目，
/// 再逐个查询<b>目标游戏版本 + 目标加载器</b>下真正兼容的发布版本，重新下载安装。
/// 找不到兼容版本的会如实列出来，绝不拿旧版本的 jar 硬塞。
/// </para>
///
/// <para>
/// 全程复用 <see cref="ModrinthApi"/> 的批量哈希认领与 <see cref="ModDependencyInstaller"/>
/// 的下载安装链路，含 SHA1 校验、下载任务登记、依赖自动补全。
/// </para>
/// </summary>
public static class ModMigrationService
{
    /// <summary>只读地算出迁移计划，不下载、不写任何文件。</summary>
    public static async Task<ModMigrationPlan> PlanAsync(
        string sourceInstanceId,
        string targetInstanceId,
        Action<int, int, string>? onProgress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourceInstanceId) || string.IsNullOrWhiteSpace(targetInstanceId))
            throw new InvalidOperationException("请选择源实例和目标实例");

        if (string.Equals(sourceInstanceId, targetInstanceId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("源实例和目标实例不能是同一个");

        var loader = GameInstanceHelper.DetectLoader(
            Path.Combine(GameInstanceHelper.GetMinecraftFolder(), "versions"), targetInstanceId);
        var loaderTag = ModLoaderHelperRef.NormalizeLoader(loader.ToString());
        var targetGameVersion = ModDependencyResolver.TryGetGameVersion(targetInstanceId);

        var plan = new ModMigrationPlan
        {
            SourceInstanceId = sourceInstanceId,
            TargetInstanceId = targetInstanceId,
            TargetGameVersion = targetGameVersion,
            TargetLoaderTag = loaderTag ?? string.Empty,
        };

        if (string.IsNullOrWhiteSpace(loaderTag) || string.IsNullOrWhiteSpace(targetGameVersion))
            return plan;

        var sourceMods = ModMetadataReader.ReadAll(
            GameInstanceHelper.ResolveInstanceFolder(sourceInstanceId, "mods"));
        var targetMods = ModMetadataReader.ReadAll(
            GameInstanceHelper.ResolveInstanceFolder(targetInstanceId, "mods"));

        if (sourceMods.Count == 0)
            return plan;

        // 源 + 目标的所有 jar 合并成一次哈希请求，直接认领 Modrinth 项目 id。
        var shaByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in sourceMods.Concat(targetMods))
        {
            var sha = TrySha1(mod.FilePath);
            if (sha.Length > 0)
                shaByPath[mod.FilePath] = sha;
        }

        var byHash = shaByPath.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var versions = byHash.Count > 0
            ? await ModrinthApi.GetVersionsByHashesAsync(byHash, ct).ConfigureAwait(false)
            : new Dictionary<string, ModrinthApi.VersionInfo>();

        var targetModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targetProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in targetMods)
        {
            AddNormalized(targetModIds, mod.ModId);
            foreach (var nested in mod.NestedIds)
                AddNormalized(targetModIds, nested);

            if (shaByPath.TryGetValue(mod.FilePath, out var sha)
                && versions.TryGetValue(sha, out var v)
                && !string.IsNullOrWhiteSpace(v.ProjectId))
                targetProjects.Add(v.ProjectId);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var total = sourceMods.Count;

        for (var i = 0; i < total; i++)
        {
            ct.ThrowIfCancellationRequested();
            var mod = sourceMods[i];
            onProgress?.Invoke(i + 1, total, mod.Name);

            var projectId = shaByPath.TryGetValue(mod.FilePath, out var sha)
                            && versions.TryGetValue(sha, out var known)
                ? known.ProjectId
                : string.Empty;

            // 哈希没认出来的常见情况：源 jar 来自其它下载站、或版本被 Modrinth 下架。
            // 再按 mod id 搜项目（按目标加载器筛，不按游戏版本筛，否则「没出过目标版」的项目会被直接漏掉）。
            ModrinthApi.ProjectInfo? project = null;
            if (projectId.Length > 0)
            {
                var projects = await ModrinthApi.GetProjectsAsync(new[] { projectId }, ct).ConfigureAwait(false);
                projects.TryGetValue(projectId, out project);
            }
            else
            {
                project = await ModrinthApi.FindProjectByModIdAsync(mod.ModId, loaderTag, null, ct)
                    .ConfigureAwait(false);
                if (project is not null)
                    projectId = project.ProjectId.Length > 0 ? project.ProjectId : project.Slug;
            }

            var key = projectId.Length > 0
                ? projectId
                : ModMetadataReader.NormalizeId(mod.ModId);
            if (key.Length == 0 || !seen.Add(key))
                continue;

            var normId = ModMetadataReader.NormalizeId(mod.ModId);
            var already = (projectId.Length > 0 && targetProjects.Contains(projectId))
                          || (normId.Length > 0 && targetModIds.Contains(normId));

            if (already)
            {
                plan.Items.Add(new ModMigrationItem
                {
                    SourceModId = mod.ModId,
                    SourceName = mod.Name,
                    SourceVersion = mod.Version,
                    SourceFileName = mod.FileName,
                    ProjectId = projectId,
                    Status = ModMigrationStatus.AlreadyInstalled,
                });
                continue;
            }

            if (project is null)
            {
                plan.Items.Add(new ModMigrationItem
                {
                    SourceModId = mod.ModId,
                    SourceName = mod.Name,
                    SourceVersion = mod.Version,
                    SourceFileName = mod.FileName,
                    Status = ModMigrationStatus.Unknown,
                    Reason = "Modrinth 上找不到对应项目，请手动寻找目标版本",
                });
                continue;
            }

            // 严格按「目标游戏版本 + 目标加载器」双重过滤，绝不用 ResolveAsync 的兜底逻辑
            // 去拿一个不兼容的旧版本塞进目标实例。
            var targetVersions = await ModrinthApi.GetProjectVersionsAsync(
                projectId, loaderTag, targetGameVersion, ct).ConfigureAwait(false);

            var compatible = targetVersions.FirstOrDefault(v =>
                v.GameVersions.Any(g => string.Equals(g, targetGameVersion, StringComparison.OrdinalIgnoreCase))
                && v.Loaders.Any(l => string.Equals(l, loaderTag, StringComparison.OrdinalIgnoreCase))
                && v.PrimaryFile is { } f && !string.IsNullOrWhiteSpace(f.Url));

            var displayName = string.IsNullOrWhiteSpace(project.Title) ? mod.Name : project.Title;

            if (compatible?.PrimaryFile is not { } file)
            {
                plan.Items.Add(new ModMigrationItem
                {
                    SourceModId = mod.ModId,
                    SourceName = displayName,
                    SourceVersion = mod.Version,
                    SourceFileName = mod.FileName,
                    ProjectId = projectId,
                    Status = ModMigrationStatus.NoCompatibleVersion,
                    Reason = $"Modrinth 暂无支持 {targetGameVersion} / {loaderTag} 的版本",
                });
                continue;
            }

            plan.Items.Add(new ModMigrationItem
            {
                SourceModId = mod.ModId,
                SourceName = displayName,
                SourceVersion = mod.Version,
                SourceFileName = mod.FileName,
                ProjectId = projectId,
                Status = ModMigrationStatus.Ready,
                TargetVersionNumber = compatible.VersionNumber,
                ResolvedVersion = compatible,
                Candidate = new DependencyCandidate
                {
                    ModId = mod.ModId,
                    RequiredBy = sourceInstanceId,
                    Slug = project.Slug,
                    Title = displayName,
                    VersionNumber = compatible.VersionNumber,
                    FileName = string.IsNullOrWhiteSpace(file.FileName)
                        ? $"{project.Slug}.jar"
                        : file.FileName,
                    Url = file.Url,
                    Sha1 = file.Sha1,
                    Size = file.Size,
                },
            });
        }

        return plan;
    }

    /// <summary>把计划里可迁移的模组下载到目标实例，并自动补全它们的必需依赖。</summary>
    public static async Task<(int Installed, List<string> Failures)> InstallAsync(
        ModMigrationPlan plan,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        var failures = new List<string>();
        var ready = plan.Items
            .Where(i => i.Status == ModMigrationStatus.Ready && i.Candidate is not null)
            .ToList();

        if (ready.Count == 0)
            return (0, failures);

        var loader = GameInstanceHelper.DetectLoader(
            Path.Combine(GameInstanceHelper.GetMinecraftFolder(), "versions"), plan.TargetInstanceId);

        var mainPlan = new ModDependencyPlan
        {
            InstanceId = plan.TargetInstanceId,
            Loader = loader,
            GameVersion = plan.TargetGameVersion,
        };
        foreach (var item in ready)
            mainPlan.Missing.Add(item.Candidate!);

        var (installed, mainFailures) = await ModDependencyInstaller.InstallAsync(
            mainPlan, onProgress, ct).ConfigureAwait(false);
        failures.AddRange(mainFailures);

        // 再走一轮依赖补全：源模组在目标版本下的新版本可能换过前置模组。
        var required = ready
            .SelectMany(i => i.ResolvedVersion?.Dependencies ?? new List<ModrinthApi.VersionDependency>())
            .Where(d => d.IsRequired && !string.IsNullOrWhiteSpace(d.ProjectId))
            .GroupBy(d => d.ProjectId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        if (required.Count > 0)
        {
            try
            {
                var depPlan = await ModDependencyInstaller.PlanAsync(
                    plan.TargetInstanceId, required, ct).ConfigureAwait(false);
                var (depInstalled, depFailures) = await ModDependencyInstaller.InstallAsync(
                    depPlan, onProgress, ct).ConfigureAwait(false);
                installed += depInstalled;
                failures.AddRange(depFailures);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "迁移后补全依赖失败");
                failures.Add("补全前置模组失败：" + ex.Message);
            }
        }

        return (installed, failures);
    }

    private static void AddNormalized(HashSet<string> set, string id)
    {
        var norm = ModMetadataReader.NormalizeId(id);
        if (norm.Length > 0)
            set.Add(norm);
    }

    private static string TrySha1(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA1.Create();
            return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
        }
        catch
        {
            return string.Empty;
        }
    }
}
