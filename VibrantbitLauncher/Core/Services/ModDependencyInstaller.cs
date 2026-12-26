using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VibrantbitLauncher.Helpers;
using VibrantbitLauncher.Models;
using VibrantbitLauncher.Services.Download;

namespace VibrantbitLauncher.Services;

/// <summary>一次「依赖补全」的计划：哪些已装、哪些缺、哪些下载到了、哪些找不到。</summary>
public sealed class ModDependencyPlan
{
    /// <summary>确实缺失、且已在 Modrinth 找到可下载文件的依赖。</summary>
    public List<DependencyCandidate> Missing { get; } = new();

    /// <summary>本地已经装好的依赖名称（展示用）。</summary>
    public List<string> AlreadyInstalled { get; } = new();

    /// <summary>缺失但找不到下载地址的依赖，值是给玩家看的原因。</summary>
    public List<string> Unresolved { get; } = new();

    /// <summary>目标实例与游戏版本，供安装阶段使用。</summary>
    public string InstanceId { get; init; } = string.Empty;
    public ModLoaderKind Loader { get; init; }
    public string GameVersion { get; init; } = string.Empty;

    public int RequiredCount => Missing.Count + AlreadyInstalled.Count + Unresolved.Count;

    public string Summary()
    {
        if (RequiredCount == 0)
            return "没有声明必需依赖";

        var parts = new List<string>();
        if (Missing.Count > 0) parts.Add($"缺 {Missing.Count} 个");
        if (AlreadyInstalled.Count > 0) parts.Add($"已装 {AlreadyInstalled.Count} 个");
        if (Unresolved.Count > 0) parts.Add($"{Unresolved.Count} 个找不到下载地址");
        return string.Join("，", parts);
    }
}

/// <summary>
/// 模组依赖的「展示 + 自动补全」统一入口。
///
/// <para>
/// 三处共用同一套口径：模组详情页（下载时显示依赖并一键补全）、启动前体检（缺依赖时一键修）、
/// 同玩一键开房（按房主清单补齐房客缺的模组）。
/// </para>
///
/// <para>
/// 计划阶段只读本地 mods 与 Modrinth 元数据，绝不写文件；安装阶段才落盘，
/// 且任何单项失败都会被收集进 <see cref="InstallAsync"/> 的失败列表，不影响其它项。
/// </para>
/// </summary>
public static class ModDependencyInstaller
{
    /// <summary>
    /// 针对 Modrinth 某个版本声明的 <c>required</c> 依赖，算出目标实例还缺什么。
    /// </summary>
    public static async Task<ModDependencyPlan> PlanAsync(
        string instanceId,
        IReadOnlyList<ModrinthApi.VersionDependency> required,
        CancellationToken ct = default)
    {
        var plan = new ModDependencyPlan
        {
            InstanceId = instanceId,
            Loader = GameInstanceHelper.DetectLoader(
                Path.Combine(GameInstanceHelper.GetMinecraftFolder(), "versions"), instanceId),
            GameVersion = ModDependencyResolver.TryGetGameVersion(instanceId),
        };

        var deps = required.Where(d => d.IsRequired && !string.IsNullOrWhiteSpace(d.ProjectId)).ToList();
        if (deps.Count == 0)
            return plan;

        var index = await BuildInstalledIndexAsync(instanceId, ct).ConfigureAwait(false);
        var projectIds = deps.Select(d => d.ProjectId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var projects = await ModrinthApi.GetProjectsAsync(projectIds, ct).ConfigureAwait(false);

        foreach (var dep in deps)
        {
            ct.ThrowIfCancellationRequested();

            projects.TryGetValue(dep.ProjectId, out var info);
            var slug = string.IsNullOrWhiteSpace(info?.Slug) ? dep.ProjectId : info!.Slug;
            var display = string.IsNullOrWhiteSpace(info?.Title) ? slug : info!.Title;

            var normSlug = ModMetadataReader.NormalizeId(slug);
            var normId = ModMetadataReader.NormalizeId(dep.ProjectId);

            if (index.Projects.Contains(dep.ProjectId)
                || (normSlug.Length > 0 && index.ModIds.Contains(normSlug))
                || (normId.Length > 0 && index.ModIds.Contains(normId)))
            {
                if (!plan.AlreadyInstalled.Contains(display))
                    plan.AlreadyInstalled.Add(display);
                continue;
            }

            var missing = new MissingDependency
            {
                ModId = slug,
                ProjectId = dep.ProjectId,
                Title = info?.Title ?? string.Empty,
                RequiredBy = new List<string> { "当前模组" },
            };

            var candidate = await ModDependencyResolver.ResolveAsync(
                missing, plan.Loader, plan.GameVersion, ct).ConfigureAwait(false);

            if (candidate.HasDownload)
                plan.Missing.Add(candidate);
            else
                plan.Unresolved.Add($"{display}：{candidate.FailureReason}");
        }

        return plan;
    }

    /// <summary>
    /// 针对体检报告里已经算出来的「缺失依赖」，直接解析下载地址。
    /// </summary>
    public static async Task<ModDependencyPlan> PlanForMissingAsync(
        string instanceId,
        IReadOnlyList<MissingDependency> missing,
        CancellationToken ct = default)
    {
        var plan = new ModDependencyPlan
        {
            InstanceId = instanceId,
            Loader = GameInstanceHelper.DetectLoader(
                Path.Combine(GameInstanceHelper.GetMinecraftFolder(), "versions"), instanceId),
            GameVersion = ModDependencyResolver.TryGetGameVersion(instanceId),
        };

        foreach (var item in missing)
        {
            ct.ThrowIfCancellationRequested();
            var candidate = await ModDependencyResolver.ResolveAsync(
                item, plan.Loader, plan.GameVersion, ct).ConfigureAwait(false);

            if (candidate.HasDownload)
                plan.Missing.Add(candidate);
            else
                plan.Unresolved.Add($"{candidate.Title}：{candidate.FailureReason}");
        }

        return plan;
    }

    /// <summary>
    /// 把计划里的依赖全部下载到实例 mods 目录。返回（成功数，失败说明列表）。
    /// 已经存在同文件名 / 同 SHA1 的 jar 会直接跳过，不重复下载。
    /// </summary>
    public static async Task<(int Installed, List<string> Failures)> InstallAsync(
        ModDependencyPlan plan,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        var failures = new List<string>();
        if (plan.Missing.Count == 0)
            return (0, failures);

        string modsFolder;
        try
        {
            modsFolder = GameInstanceHelper.ResolveInstanceFolder(plan.InstanceId, "mods");
            Directory.CreateDirectory(modsFolder);
        }
        catch (Exception ex)
        {
            failures.Add("无法定位模组目录：" + ex.Message);
            return (0, failures);
        }

        var installed = 0;
        var tasks = AppServices.DownloadTasks;

        foreach (var candidate in plan.Missing)
        {
            ct.ThrowIfCancellationRequested();
            var name = string.IsNullOrWhiteSpace(candidate.Title) ? candidate.ModId : candidate.Title;
            onProgress?.Invoke($"正在补全依赖：{name}");

            // Modrinth 与 CurseForge 并行解析时互为备选：主链接下载失败就自动换另一个平台。
            var sources = new List<DependencyCandidate> { candidate };
            sources.AddRange(candidate.Alternatives);

            Exception? lastError = null;
            var succeeded = false;

            foreach (var source in sources)
            {
                DownloadTaskItem? task = null;
                try
                {
                    var fileName = SanitizeFileName(string.IsNullOrWhiteSpace(source.FileName)
                        ? source.Slug + ".jar"
                        : source.FileName);
                    var target = BuildUniquePath(modsFolder, fileName);

                    if (source.Sha1.Length > 0 && HasSameSha1(modsFolder, source.Sha1))
                    {
                        succeeded = true;
                        break;
                    }

                    task = tasks?.CreateTask(fileName, DownloadTaskType.ModDownload);
                    var item = new DownloadItem(
                        source.Url,
                        target,
                        ExpectedSize: source.Size,
                        Sha1: string.IsNullOrWhiteSpace(source.Sha1) ? null : source.Sha1,
                        DisplayName: name);

                    await FileDownloader.DownloadAsync(item).ConfigureAwait(false);
                    if (task is not null)
                        tasks?.CompleteTask(task, $"已补全依赖：{name}");
                    succeeded = true;
                    break;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    if (task is not null)
                        tasks?.FailTask(task, ex.Message);
                    Serilog.Log.Warning(ex, "自动补全依赖失败：{Id}（来源 {Source}）",
                        candidate.ModId, source.Source);
                }
            }

            if (succeeded)
                installed++;
            else
                failures.Add($"{name}：{lastError?.Message ?? "所有来源都下载失败"}");
        }

        return (installed, failures);
    }

    /// <summary>一次请求批量认领本地 mods 目录里的文件，拿到已装项目 id 与模组 id。</summary>
    private static async Task<(HashSet<string> Projects, HashSet<string> ModIds)> BuildInstalledIndexAsync(
        string instanceId, CancellationToken ct)
    {
        var projects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var modIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folder = GameInstanceHelper.ResolveInstanceFolder(instanceId, "mods");
        var all = ModMetadataReader.ReadAll(folder);

        var byHash = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in all)
        {
            modIds.Add(ModMetadataReader.NormalizeId(mod.ModId));
            foreach (var nested in mod.NestedIds)
                modIds.Add(ModMetadataReader.NormalizeId(nested));

            try
            {
                using var stream = File.OpenRead(mod.FilePath);
                using var sha1 = System.Security.Cryptography.SHA1.Create();
                byHash[Convert.ToHexString(sha1.ComputeHash(stream)).ToLowerInvariant()] = mod.FilePath;
            }
            catch
            {
                // 读不到的文件不参与哈希认领
            }
        }

        if (byHash.Count > 0)
        {
            var versions = await ModrinthApi.GetVersionsByHashesAsync(byHash.Keys.ToList(), ct)
                .ConfigureAwait(false);
            foreach (var version in versions.Values)
                if (!string.IsNullOrWhiteSpace(version.ProjectId))
                    projects.Add(version.ProjectId);
        }

        return (projects, modIds);
    }

    private static bool HasSameSha1(string folder, string sha1)
    {
        try
        {
            foreach (var jar in Directory.GetFiles(folder, "*.jar"))
            {
                using var stream = File.OpenRead(jar);
                using var hash = System.Security.Cryptography.SHA1.Create();
                if (string.Equals(Convert.ToHexString(hash.ComputeHash(stream)), sha1, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch
        {
            // 读不动就当没有，重试下载
        }

        return false;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return string.IsNullOrEmpty(cleaned) ? "dependency.jar" : cleaned;
    }

    private static string BuildUniquePath(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        if (!File.Exists(path))
            return path;

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var i = 1; i < 1000; i++)
        {
            var candidate = Path.Combine(folder, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate))
                return candidate;
        }

        return Path.Combine(folder, $"{stem} ({Guid.NewGuid():N}){ext}");
    }
}
