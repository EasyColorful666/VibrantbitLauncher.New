using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using VibrancyLink;
using VibrantbitLauncher.Helpers;

namespace VibrantbitLauncher.Services;

/// <summary>同玩邀请里的一个模组标识。</summary>
public sealed class PartyMod
{
    [JsonPropertyName("id")] public string ModId { get; set; } = string.Empty;
    [JsonPropertyName("p")] public string ProjectId { get; set; } = string.Empty;
    [JsonPropertyName("n")] public string Name { get; set; } = string.Empty;
}

/// <summary>
/// 同玩邀请载荷：一条 V/ 房间码 + 房主实例的版本 / 加载器 / 模组清单。
///
/// <para>
/// 刻意不放账号、存档、配置文件和下载地址：邀请码只用来「对齐配装并连上房间」，
/// 体积可以压到几百字节，整句复制粘贴不会超过聊天软件的长度限制。
/// </para>
/// </summary>
public sealed class PartyInvite
{
    [JsonPropertyName("f")] public string Format { get; set; } = "vbl-party/1";
    [JsonPropertyName("room")] public string RoomCode { get; set; } = string.Empty;
    [JsonPropertyName("mc")] public string Minecraft { get; set; } = string.Empty;
    [JsonPropertyName("loader")] public string Loader { get; set; } = string.Empty;
    [JsonPropertyName("instance")] public string InstanceName { get; set; } = string.Empty;
    [JsonPropertyName("server")] public string SignalingServer { get; set; } = string.Empty;
    [JsonPropertyName("mods")] public List<PartyMod> Mods { get; set; } = new();
}

/// <summary>房客本地实例与房主邀请的差异。</summary>
public sealed class PartyInviteDiff
{
    public PartyInvite Invite { get; init; } = new();
    public string InstanceId { get; init; } = string.Empty;

    public bool VersionMismatch { get; init; }
    public bool LoaderMismatch { get; init; }

    /// <summary>房客缺的模组（可直接交给 <see cref="ModDependencyInstaller"/> 补全）。</summary>
    public List<MissingDependency> Missing { get; } = new();

    /// <summary>房客多装、房主没有的模组名。</summary>
    public List<string> Extra { get; } = new();

    public bool HasProblem => VersionMismatch || LoaderMismatch || Missing.Count > 0 || Extra.Count > 0;

    public string Describe()
    {
        var lines = new List<string>
        {
            $"房主实例：{Invite.InstanceName}（Minecraft {Invite.Minecraft} · {Invite.Loader} · {Invite.Mods.Count} 个模组）",
            $"你的实例：{InstanceId}",
        };

        if (VersionMismatch)
            lines.Add($"⚠ Minecraft 版本不一致（房主 {Invite.Minecraft}），你们可能进不了同一个世界。");
        if (LoaderMismatch)
            lines.Add($"⚠ 加载器不一致（房主 {Invite.Loader}），模组不会生效。");
        if (Missing.Count > 0)
            lines.Add($"缺少 {Missing.Count} 个模组：{string.Join("、", Missing.Take(5).Select(m => m.Title.Length > 0 ? m.Title : m.ModId))}{(Missing.Count > 5 ? " 等" : "")}");
        if (Extra.Count > 0)
            lines.Add($"多装了 {Extra.Count} 个模组：{string.Join("、", Extra.Take(4))}{(Extra.Count > 4 ? " 等" : "")}");
        if (!HasProblem)
            lines.Add("两边配装完全一致，可以直接连。");

        return string.Join("\n", lines);
    }
}

/// <summary>
/// 同玩一键开房：把「V/ 联机码 + 实例配装对比 + 缺失模组自动补全 + P2P 连接」串成一条路。
///
/// <para>
/// 编码沿用配装码的 GZip + Base64URL，前缀 <c>PARTY1-</c>；
/// <see cref="TryParse"/> 支持从整句聊天文本里把邀请码挑出来。
/// </para>
/// </summary>
public static class PartyInviteService
{
    private const string CodePrefix = "PARTY1-";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // ==================== 编码 ====================

    public static string Encode(PartyInvite invite)
    {
        var json = JsonSerializer.Serialize(invite, JsonOptions);
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            gzip.Write(bytes, 0, bytes.Length);
        }

        return CodePrefix + Convert.ToBase64String(output.ToArray())
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    /// <summary>从任意粘贴文本里解析同玩邀请码；整句粘贴也能认出来。</summary>
    public static bool TryParse(string? text, out PartyInvite? invite, out string? error)
    {
        invite = null;
        error = null;

        var raw = (text ?? string.Empty).Trim();
        var start = raw.IndexOf(CodePrefix, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            error = "这不是同玩邀请码，需要以 PARTY1- 开头。若拿到的是普通 V/ 联机码，请在「我要当房客」里直接粘贴。";
            return false;
        }

        var token = raw[start..].Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?[CodePrefix.Length..];
        if (string.IsNullOrWhiteSpace(token))
        {
            error = "同玩邀请码不完整。";
            return false;
        }

        try
        {
            var base64 = token.Replace('-', '+').Replace('_', '/');
            switch (base64.Length % 4)
            {
                case 2: base64 += "=="; break;
                case 3: base64 += "="; break;
            }

            using var input = new MemoryStream(Convert.FromBase64String(base64));
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            var parsed = JsonSerializer.Deserialize<PartyInvite>(reader.ReadToEnd(), JsonOptions);

            if (parsed is null || string.IsNullOrWhiteSpace(parsed.RoomCode))
            {
                error = "邀请码里没有联机码，可能已经损坏。";
                return false;
            }

            if (!VRoomCode.TryParse(parsed.RoomCode, out var room, out var roomError) || room is null)
            {
                error = "邀请码里的联机码校验不通过：" + (roomError ?? "格式不对");
                return false;
            }

            parsed.RoomCode = room.Code;
            invite = parsed;
            return true;
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "同玩邀请码解析失败");
            error = "同玩邀请码读不出来，请让好友重新复制一份完整的码。";
            return false;
        }
    }

    // ==================== 房主生成 ====================

    /// <summary>
    /// 为本地实例生成同玩邀请：会生成（或沿用）V/ 房间码，并同步写到房主联机码设置里。
    /// </summary>
    public static async Task<PartyInvite> CreateAsync(
        string instanceId, string? roomCode = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            throw new InvalidOperationException("没有选择实例");

        var code = roomCode;
        VRoomCode? parsed = null;
        if (string.IsNullOrWhiteSpace(code)
            || !VRoomCode.TryParse(code, out parsed, out _)
            || parsed is null)
            code = VRoomCode.Generate().Code;
        else
            code = parsed.Code;

        var settings = SettingsService.Current;
        settings.P2pHostCode = code;
        SettingsService.Save();

        var loader = GameInstanceHelper.DetectLoader(
            Path.Combine(GameInstanceHelper.GetMinecraftFolder(), "versions"), instanceId);

        var invite = new PartyInvite
        {
            RoomCode = code,
            Minecraft = ModDependencyResolver.TryGetGameVersion(instanceId),
            Loader = LoaderTag(loader),
            InstanceName = instanceId,
            SignalingServer = settings.P2pSignalingServer ?? string.Empty,
        };

        var modsFolder = GameInstanceHelper.ResolveInstanceFolder(instanceId, "mods");
        var installed = ModMetadataReader.ReadAll(modsFolder);

        // 一次批量哈希查询拿到 Modrinth project id，避免逐文件联网拖慢生成速度。
        var byHash = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in installed)
        {
            try
            {
                using var stream = File.OpenRead(mod.FilePath);
                using var sha1 = System.Security.Cryptography.SHA1.Create();
                byHash[Convert.ToHexString(sha1.ComputeHash(stream)).ToLowerInvariant()] = mod.FilePath;
            }
            catch
            {
                // 读不动的 jar 仍按 mod id 记录
            }
        }

        var versions = byHash.Count > 0
            ? await ModrinthApi.GetVersionsByHashesAsync(byHash.Keys.ToList(), ct)
            : new Dictionary<string, ModrinthApi.VersionInfo>();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in installed)
        {
            ct.ThrowIfCancellationRequested();
            var path = mod.FilePath;
            var sha = byHash.FirstOrDefault(kv => string.Equals(kv.Value, path, StringComparison.OrdinalIgnoreCase)).Key;
            var projectId = sha is not null && versions.TryGetValue(sha, out var v)
                ? v.ProjectId
                : string.Empty;

            var key = string.IsNullOrWhiteSpace(projectId)
                ? ModMetadataReader.NormalizeId(mod.ModId)
                : projectId;
            if (key.Length == 0 || !seen.Add(key))
                continue;

            invite.Mods.Add(new PartyMod
            {
                ModId = mod.ModId,
                ProjectId = projectId,
                Name = string.IsNullOrWhiteSpace(mod.Name) ? mod.FileName : mod.Name,
            });
        }

        return invite;
    }

    // ==================== 房客对比 ====================

    /// <summary>把房主邀请与房客本地实例对比，算出版次 / 加载器 / 模组差异。</summary>
    public static async Task<PartyInviteDiff> CompareAsync(
        PartyInvite invite, string instanceId, CancellationToken ct = default)
    {
        var localLoader = GameInstanceHelper.DetectLoader(
            Path.Combine(GameInstanceHelper.GetMinecraftFolder(), "versions"), instanceId);
        var localVersion = ModDependencyResolver.TryGetGameVersion(instanceId);

        var diff = new PartyInviteDiff
        {
            Invite = invite,
            InstanceId = instanceId,
            VersionMismatch = !string.Equals(localVersion, invite.Minecraft, StringComparison.OrdinalIgnoreCase),
            LoaderMismatch = !string.Equals(LoaderTag(localLoader), invite.Loader, StringComparison.OrdinalIgnoreCase),
        };

        if (invite.Mods.Count == 0)
            return diff;

        var installed = ModMetadataReader.ReadAll(GameInstanceHelper.ResolveInstanceFolder(instanceId, "mods"));
        var modIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var byHash = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var mod in installed)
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
                // 忽略读不动的文件
            }
        }

        var versions = byHash.Count > 0
            ? await ModrinthApi.GetVersionsByHashesAsync(byHash.Keys.ToList(), ct)
            : new Dictionary<string, ModrinthApi.VersionInfo>();

        var installedProjects = new HashSet<string>(
            versions.Values.Select(v => v.ProjectId).Where(id => id.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        foreach (var mod in invite.Mods)
        {
            ct.ThrowIfCancellationRequested();
            var normId = ModMetadataReader.NormalizeId(mod.ModId);

            if ((mod.ProjectId.Length > 0 && installedProjects.Contains(mod.ProjectId))
                || (normId.Length > 0 && modIds.Contains(normId)))
                continue;

            diff.Missing.Add(new MissingDependency
            {
                ModId = mod.ModId,
                ProjectId = mod.ProjectId,
                Title = mod.Name,
                RequiredBy = new List<string> { "房主配装" },
            });
        }

        // 本地多出来的项目：按 project id 差集列名字，最多列几个就够判断
        var hostProjects = new HashSet<string>(
            invite.Mods.Select(m => m.ProjectId).Where(id => id.Length > 0),
            StringComparer.OrdinalIgnoreCase);
        var hostModIds = new HashSet<string>(
            invite.Mods.Select(m => ModMetadataReader.NormalizeId(m.ModId)),
            StringComparer.OrdinalIgnoreCase);

        foreach (var mod in installed)
        {
            var path = mod.FilePath;
            var sha = byHash.FirstOrDefault(kv => string.Equals(kv.Value, path, StringComparison.OrdinalIgnoreCase)).Key;
            var projectId = sha is not null && versions.TryGetValue(sha, out var v) ? v.ProjectId : string.Empty;
            var normId = ModMetadataReader.NormalizeId(mod.ModId);

            if ((projectId.Length > 0 && hostProjects.Contains(projectId))
                || (normId.Length > 0 && hostModIds.Contains(normId)))
                continue;

            diff.Extra.Add(string.IsNullOrWhiteSpace(mod.Name) ? mod.FileName : mod.Name);
        }

        return diff;
    }

    /// <summary>把邀请里的缺失模组解析成可下载的补全计划。</summary>
    public static Task<ModDependencyPlan> BuildInstallPlanAsync(
        PartyInviteDiff diff, CancellationToken ct = default)
        => ModDependencyInstaller.PlanForMissingAsync(diff.InstanceId, diff.Missing, ct);

    private static string LoaderTag(ModLoaderKind loader) => loader switch
    {
        ModLoaderKind.Fabric => "fabric",
        ModLoaderKind.Forge => "forge",
        ModLoaderKind.NeoForge => "neoforge",
        ModLoaderKind.Quilt => "quilt",
        ModLoaderKind.LiteLoader => "liteloader",
        _ => "vanilla",
    };
}
