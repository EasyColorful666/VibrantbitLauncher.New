using System.Net.Http;
using CommunityToolkit.Mvvm.Messaging;
using VibrantbitLauncher.Helpers;
using VibrantbitLauncher.Models;
using VibrantbitLauncher.Services;
using VibrantbitLauncher.Services.Download;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 资源详情（「模组文件」页）：把一个项目下的所有可下载文件列出来，
/// 选好游戏版本 / 加载器 / 目标实例后直接装进实例、装成新实例，或另存到任意位置。
///
/// <para>
/// 模组 / 整合包 / 数据包 / 资源包 / 光影五种资源共用这一页，抬头文案、是否显示加载器筛选、
/// 有没有「添加到实例」入口，都由资源类型决定（见 <see cref="ApplyProjectTypeChrome"/>）。
/// </para>
/// </summary>
public sealed class ModDetailPage : ShellPage
{
    /// <summary>两个筛选下拉里代表「不筛选」的条目文字。</summary>
    private const string AllOption = "全部";

    private string _projectId = string.Empty;
    private string _projectType = ModrinthSearchService.TypeMod;
    private string _source = string.Empty;

    /// <summary>来源标记（与 <c>ModrinthMod.Source</c> 同值）。空串 = Modrinth。</summary>
    private const string CurseForgeSource = CurseForgeApi.SourceTag;

    /// <summary>当前这一页是不是 CurseForge 的条目 —— 两条链路的接口、字段、地址规则都不同。</summary>
    private bool IsCurseForge => string.Equals(_source, CurseForgeSource, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 当前类型在实例内的子目录（mods / resourcepacks / shaderpacks）。
    /// 不能直接放进实例的类型（整合包、数据包）为 null，此时不提供「添加到实例」入口。
    /// </summary>
    private string? _instanceSubfolder;

    /// <summary>本地已安装实例，顺序与目标实例下拉框一一对应。</summary>
    private List<GameInstance> _instances = new();

    /// <summary>该项目下的全部文件（未筛选）。筛选只重建列表，不改这个集合。</summary>
    private readonly List<ModFileEntry> _all = new();

    private bool _isDownloading;

    private PageHeader _header = null!;
    private ComboBox _versionBox = null!;
    private ComboBox _loaderBox = null!;
    private ComboBox _instanceBox = null!;
    private TextBlock _loaderLabel = null!;
    private TextBlock _instanceHint = null!;
    private StackPanel _instancePanel = null!;
    private ListView _list = null!;
    private TextBlock _loading = null!;

    public ModDetailPage()
    {
        Load("Ui.Pages.ModDetailPage.xaml");

        _header = Find<PageHeader>("header");
        _versionBox = Find<ComboBox>("versionBox");
        _loaderBox = Find<ComboBox>("loaderBox");
        _instanceBox = Find<ComboBox>("instanceBox");
        _loaderLabel = Find<TextBlock>("loaderLabel");
        _instanceHint = Find<TextBlock>("instanceHint");
        _instancePanel = Find<StackPanel>("instancePanel");
        _list = Find<ListView>("fileList");
        _loading = Find<TextBlock>("loadingText");

        // 加载器候选固定这几个：Modrinth 的加载器标签就这四种 + 「全部」
        _loaderBox.Items.Add(AllOption);
        _loaderBox.Items.Add("Fabric");
        _loaderBox.Items.Add("Forge");
        _loaderBox.Items.Add("NeoForge");
        _loaderBox.Items.Add("Quilt");
        _loaderBox.SelectedIndex = 0;
    }

    /// <summary>当前列表里的文件条数（自检用）。</summary>
    public int FileCount => _list.Items.Count;

    // ==================== 入口 ====================

    /// <summary>由下载中心的资源列表调用：指定要展开的项目、它的类型与来源。</summary>
    public async Task LoadForProject(string projectId, string? projectType = null, string? source = null)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            return;

        _projectId = projectId;
        _projectType = string.IsNullOrWhiteSpace(projectType) ? ModrinthSearchService.TypeMod : projectType;
        _source = source ?? string.Empty;
        _instanceSubfolder = InstanceSubfolder(_projectType);

        ApplyProjectTypeChrome();

        // 先扫实例再拉文件列表：卡片上「添加到实例」是否出现，取决于此刻有没有匹配的实例
        RefreshInstances();

        await LoadFilesAsync(projectId);
    }

    /// <summary>
    /// 按资源类型调整这一页的外观。
    /// 五种资源共用一页，抬头写着「模组文件」而内容其实是光影，用户会以为点错了地方。
    /// </summary>
    private void ApplyProjectTypeChrome()
    {
        var (title, subtitle, filterLabel, needsLoaderFilter) = _projectType switch
        {
            ModrinthSearchService.TypeModpack => (
                "整合包文件",
                "选一个版本下载安装；整合包会新建一个实例，自动装好 Minecraft、加载器与包内模组",
                "模组加载器", true),

            ModrinthSearchService.TypeResourcePack => (
                "资源包文件",
                "选择游戏版本查看可下载的资源包；可添加到任意实例（资源包与加载器无关）",
                string.Empty, false),

            ModrinthSearchService.TypeShader => (
                "光影文件",
                "选择游戏版本查看可下载的光影；可添加到任意实例（光影与加载器无关，需 Iris / OptiFine）",
                string.Empty, false),

            ModrinthSearchService.TypeDatapack => (
                "数据包文件",
                "选择游戏版本查看可下载的数据包；数据包要放进具体存档，请使用「另存为」",
                string.Empty, false),

            _ => (
                "模组文件",
                "选择游戏版本与加载器，查看可下载的模组文件；只有加载器匹配的实例才能直接添加",
                "模组加载器", true),
        };

        _header.Title = title;
        _header.Subtitle = subtitle;
        _loaderLabel.Text = filterLabel;
        _loaderLabel.IsVisible = needsLoaderFilter;
        _loaderBox.IsVisible = needsLoaderFilter;
    }

    /// <summary>
    /// 项目类型 → 实例内的子目录。
    /// 整合包要解包安装、数据包要放进具体存档，都不是「拷一个文件进实例」能表达的动作。
    /// </summary>
    private static string? InstanceSubfolder(string projectType) => projectType switch
    {
        ModrinthSearchService.TypeMod => "mods",
        ModrinthSearchService.TypeResourcePack => "resourcepacks",
        ModrinthSearchService.TypeShader => "shaderpacks",
        _ => null
    };

    /// <summary>只有「模组」需要挑加载器：资源包 / 光影由游戏或 Iris 读取，与加载器无关。</summary>
    private bool RequiresLoaderMatch => _projectType == ModrinthSearchService.TypeMod;

    // ==================== 目标实例 ====================

    private void RefreshInstances()
    {
        _instances = GameInstanceHelper.GetInstances();

        _instanceBox.Items.Clear();
        foreach (var instance in _instances)
            _instanceBox.Items.Add(instance.DisplayName);

        var showPanel = _instances.Count > 0 && _instanceSubfolder is not null;
        _instancePanel.IsVisible = showPanel;

        if (showPanel && _instanceBox.SelectedIndex < 0)
            _instanceBox.SelectedIndex = 0;

        UpdateInstanceHint();
        RefreshInstanceCompat();
    }

    /// <summary>当前选中的实例；没选中或越界时为 null。</summary>
    private GameInstance? SelectedInstance
    {
        get
        {
            var index = _instanceBox.SelectedIndex;
            return index >= 0 && index < _instances.Count ? _instances[index] : null;
        }
    }

    private void OnInstanceChanged(int index)
    {
        UpdateInstanceHint();
        RefreshInstanceCompat();
    }

    /// <summary>
    /// 刷新落点提示：把「加载器」与「版本隔离」两个判断结果直接写出来，
    /// 用户不必猜文件到底进了哪个实例、哪个目录。
    /// </summary>
    private void UpdateInstanceHint()
    {
        if (_instanceSubfolder is null)
        {
            _instanceHint.Text = string.Empty;
            return;
        }

        var instance = SelectedInstance;
        if (instance is null)
        {
            _instanceHint.Text = "尚未选择实例";
            return;
        }

        var isolation = GameInstanceHelper.IsVersionIsolated ? "版本隔离：开" : "版本隔离：关";
        var target = GameInstanceHelper.DescribeInstanceFolder(instance.Id, _instanceSubfolder);
        _instanceHint.Text = $"{instance.LoaderName} · {isolation} → {target}";
    }

    /// <summary>
    /// 这个文件能不能装进当前选中的实例。
    /// 模组必须加载器匹配；原版实例（没有加载器）只能「另存为」。资源包 / 光影不受限。
    /// </summary>
    private bool CanAddToInstance(ModFileEntry item)
    {
        if (_instanceSubfolder is null)
            return false;

        var instance = SelectedInstance;
        if (instance is null)
            return false;

        if (!RequiresLoaderMatch)
            return true;

        return ModLoaderHelper.CanLoad(instance, item.RequiredLoaders);
    }

    private void RefreshInstanceCompat()
    {
        foreach (var item in _all)
            item.ShowInstanceButton = CanAddToInstance(item);
    }

    /// <summary>
    /// 挑一个默认实例：优先选「能装上其中至少一个文件」的。
    /// 否则默认选中第一个（很可能是原版），整页按钮全灭，用户会以为坏了。
    /// </summary>
    private void SelectDefaultInstance()
    {
        if (_instances.Count == 0)
            return;

        var index = 0;

        if (RequiresLoaderMatch && _all.Count > 0)
        {
            var matched = _instances.FindIndex(instance =>
                _all.Any(item => ModLoaderHelper.CanLoad(instance, item.RequiredLoaders)));
            if (matched >= 0)
                index = matched;
        }

        if (_instanceBox.SelectedIndex != index)
            _instanceBox.SelectedIndex = index;
    }

    // ==================== 文件列表 ====================

    private async Task LoadFilesAsync(string projectId)
    {
        _loading.IsVisible = true;
        _loading.Text = "正在加载文件列表…";
        _list.Items.Clear();
        _list.Refresh();
        _all.Clear();

        try
        {
            // 两个来源的文件模型不一样（Modrinth 一次给齐 url/哈希，CurseForge 可能不给地址），
            // 但落到 _all 里都是同一种 ModFileEntry —— 下游的筛选、下载、装实例完全不用分叉。
            var problem = IsCurseForge
                ? await FillCurseForgeEntriesAsync(projectId)
                : await FillModrinthEntriesAsync(projectId);

            if (problem is not null)
            {
                _loading.Text = problem;
                return;
            }

            await FillVersionOptionsAsync();

            SelectDefaultInstance();
            RefreshInstanceCompat();
            ApplyFilter();

            _loading.IsVisible = false;
        }
        catch (Exception ex)
        {
            _loading.Text = FriendlyError.Describe(ex);
            Serilog.Log.Warning(ex, "加载资源文件列表失败：{ProjectId}", projectId);
        }
    }

    /// <summary>Modrinth：一个 version 一份主文件。</summary>
    private async Task<string?> FillModrinthEntriesAsync(string projectId)
    {
        var versions = await ModrinthApi.GetProjectVersionsAsync(projectId);

        if (versions.Count == 0)
            return "这个项目还没有发布任何文件";

        // 一次批量取所有必需依赖的项目名，卡片上直接显示「必需依赖：Fabric API、Cloth Config」，
        // 而不是一串看不懂的 project id；联网失败时退回 id 显示，不影响文件列表。
        var depProjects = new Dictionary<string, ModrinthApi.ProjectInfo>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var depIds = versions.SelectMany(v => v.Dependencies)
                .Where(d => d.IsRequired && !string.IsNullOrWhiteSpace(d.ProjectId))
                .Select(d => d.ProjectId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (depIds.Count > 0)
                foreach (var kv in await ModrinthApi.GetProjectsAsync(depIds))
                    depProjects[kv.Key] = kv.Value;
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "资源详情页：查询依赖项目名称失败，改用项目 id 显示");
        }

        foreach (var version in versions)
        {
            var file = version.PrimaryFile;
            if (file is null || string.IsNullOrWhiteSpace(file.Url))
                continue;

            var entry = new ModFileEntry
            {
                Name = string.IsNullOrWhiteSpace(version.Name) ? file.FileName : version.Name,
                DownloadUrl = file.Url,
                FileName = file.FileName,
                Size = file.Size,
                Sha1 = string.IsNullOrWhiteSpace(file.Sha1) ? null : file.Sha1,
                RequiredLoaders = version.Loaders,
                GameVersions = version.GameVersions,
                RequiredDependencies = version.Dependencies.Where(d => d.IsRequired).ToList(),

                // 加载器标注：只有模组需要（整合包也要，因为装它要选对加载器）
                LoaderHint = RequiresLoaderMatch
                    ? ModLoaderHelper.DescribeRequired(version.Loaders)
                    : string.Empty,
                ShowLoaderHint = RequiresLoaderMatch,

                // 整合包走「安装整合包」而不是「添加到实例」：它的语义是新建实例
                ShowInstallModpackButton = _projectType == ModrinthSearchService.TypeModpack,
            };

            ApplyVersionHint(entry);
            ApplyDependencyHint(entry, depProjects);
            _all.Add(entry);
        }

        return _all.Count == 0 ? "这个项目没有可下载的文件" : null;
    }

    /// <summary>
    /// CurseForge：一个 file 一份（没有「版本」这一层）。
    ///
    /// <para>
    /// <c>downloadUrl</c> 可能为空 —— 作者在项目设置里关掉了第三方分发。
    /// 这类文件仍然列出来（网页上还能下），等用户点下载时再去 <c>/download-url</c> 问一次；
    /// 那次也不给就明确告诉他只能去网页手动下，不装作成功。
    /// </para>
    /// </summary>
    private async Task<string?> FillCurseForgeEntriesAsync(string projectId)
    {
        if (!CurseForgeApi.IsConfigured)
            return "这个版本没有内置 CurseForge 密钥，看不到这个项目的文件列表";

        if (!int.TryParse(projectId, out var modId) || modId <= 0)
            return "这个项目的编号不是 CurseForge 的格式";

        // 近 150 个文件够挑：老模组的文件可能上百个，全拉一遍纯属浪费配额
        var files = await CurseForgeApi.GetFilesAsync(modId);

        if (files.Count == 0)
            return "这个项目还没有发布任何文件";

        var withoutUrl = 0;

        foreach (var file in files)
        {
            var (versions, loaders) = CurseForgeApi.SplitGameVersions(file.GameVersions);

            var releaseTag = string.IsNullOrEmpty(file.ReleaseLabel) ? string.Empty : $"（{file.ReleaseLabel}）";

            var entry = new ModFileEntry
            {
                Name = (string.IsNullOrWhiteSpace(file.DisplayName) ? file.FileName : file.DisplayName) + releaseTag,
                DownloadUrl = file.DownloadUrl ?? string.Empty,
                FileName = file.FileName,
                Size = file.FileLength,
                Sha1 = file.Sha1,
                RequiredLoaders = loaders,
                GameVersions = versions,
                Source = CurseForgeSource,
                CurseForgeProjectId = modId,
                CurseForgeFileId = file.Id,

                LoaderHint = RequiresLoaderMatch ? ModLoaderHelper.DescribeRequired(loaders) : string.Empty,
                ShowLoaderHint = RequiresLoaderMatch,
                ShowInstallModpackButton = _projectType == ModrinthSearchService.TypeModpack,
            };

            if (string.IsNullOrWhiteSpace(entry.DownloadUrl))
                withoutUrl++;

            ApplyVersionHint(entry);
            _all.Add(entry);
        }

        if (withoutUrl > 0)
            Serilog.Log.Information("CurseForge：{Count} 个文件没有直接下载地址，点下载时现取", withoutUrl);

        return null;
    }

    /// <summary>
    /// 游戏版本下拉：用全局版本清单（与下载页同源），失败时退回「只从文件自己声明的版本里凑」——
    /// 网络不通也不至于让筛选栏空着。
    /// </summary>
    private async Task FillVersionOptionsAsync()
    {
        var options = new List<string> { AllOption };

        try
        {
            var manifest = await MinecraftVersionCache.GetAsync();
            foreach (var entry in manifest)
            {
                if (!string.IsNullOrWhiteSpace(entry.Id) && !options.Contains(entry.Id))
                    options.Add(entry.Id);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "资源详情页：Minecraft 版本清单拉取失败，改用文件自带的版本号");
        }

        if (options.Count <= 1)
        {
            foreach (var version in _all.SelectMany(item => item.GameVersions))
            {
                if (!options.Contains(version))
                    options.Add(version);
            }
        }

        _versionBox.Items.Clear();
        foreach (var option in options)
            _versionBox.Items.Add(option);

        _versionBox.SelectedIndex = 0;
    }

    /// <summary>
    /// 把文件声明的游戏版本压成卡片上的一行字。
    /// ≤5 个全列，多了只列前 3 个 + 「等 N 个」；完整清单挂在悬停提示上。
    /// </summary>
    private static void ApplyVersionHint(ModFileEntry item)
    {
        var versions = item.GameVersions
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        item.ShowVersionHint = true;

        if (versions.Count == 0)
        {
            item.VersionHint = "游戏版本：未标注";
            item.VersionTooltip = "Modrinth 没有给出这个文件支持的游戏版本";
            return;
        }

        const int inlineLimit = 5;

        item.VersionHint = versions.Count <= inlineLimit
            ? "游戏版本：" + string.Join(" / ", versions)
            : "游戏版本：" + string.Join(" / ", versions.Take(3)) + $" 等 {versions.Count} 个";

        item.VersionTooltip = $"支持的游戏版本（共 {versions.Count} 个）：" + string.Join("、", versions);
    }

    /// <summary>把 Modrinth 声明的必需依赖压成卡片上的一行可读名字。</summary>
    private static void ApplyDependencyHint(
        ModFileEntry item, IReadOnlyDictionary<string, ModrinthApi.ProjectInfo> projects)
    {
        if (item.RequiredDependencies.Count == 0)
        {
            item.ShowDependencyHint = false;
            return;
        }

        var names = item.RequiredDependencies
            .Select(d => projects.TryGetValue(d.ProjectId, out var info) && !string.IsNullOrWhiteSpace(info.Title)
                ? info.Title
                : (string.IsNullOrWhiteSpace(d.ProjectId) ? "未知依赖" : d.ProjectId))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        item.ShowDependencyHint = true;
        item.DependencyHint = $"必需依赖：{string.Join("、", names.Take(3))}"
            + (names.Count > 3 ? $" 等 {names.Count} 个" : string.Empty);
        item.DependencyTooltip = "必需依赖：" + string.Join("、", names);
    }

    /// <summary>
    /// 按游戏版本 + 加载器筛选。两个条件都作用在同一批对象上（不重建对象），
    /// 否则筛选后新造出来的行会丢掉当前的「添加到实例」显隐状态。
    /// </summary>
    private void ApplyFilter()
    {
        // 构造函数里给加载器下拉设初值时也会走到这里，那时还没有项目可筛。
        // 没有让它直接返回的话，页面一打开就会写着「这个条件下没有文件」。
        if (_all.Count == 0 && string.IsNullOrEmpty(_projectId))
            return;

        var version = _versionBox.SelectedItem;
        if (version == AllOption)
            version = null;

        var loader = ModLoaderHelper.ParseName(_loaderBox.SelectedItem);

        var view = _all
            .Where(item => MatchesVersion(item, version) && MatchesLoader(item, loader))
            .ToList();

        _list.Items.Clear();
        foreach (var item in view)
            _list.Items.Add(item);

        _list.Refresh();

        if (view.Count == 0)
        {
            _loading.Text = "这个筛选条件下没有文件，换个游戏版本或加载器试试";
            _loading.IsVisible = true;
        }
        else
        {
            _loading.IsVisible = false;
        }
    }

    /// <summary>
    /// 游戏版本筛选：优先用 Modrinth 标注的 <c>game_versions</c>，
    /// 取不到时才退回「文件名里含这个版本号」的旧做法。
    /// </summary>
    private static bool MatchesVersion(ModFileEntry item, string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return true;

        if (item.GameVersions.Count > 0)
            return item.GameVersions.Any(v => string.Equals(v, version, StringComparison.OrdinalIgnoreCase));

        return item.FileName.Contains(version, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesLoader(ModFileEntry item, ModLoaderKind? loader)
    {
        if (loader is null)
            return true;

        return ModLoaderHelper.ParseAll(item.RequiredLoaders).Contains(loader.Value);
    }

    private void OnVersionChanged(int index) => ApplyFilter();

    private void OnLoaderChanged(int index) => ApplyFilter();

    // ==================== 导航 ====================

    /// <summary>返回上一页；返回栈空了就回下载中心，保证按钮在任何进入路径下都有反应。</summary>
    private void OnBack()
    {
        if (AppNavigation.GoBack())
            return;

        AppNavigation.Navigate("downloadHub");
    }

    // ==================== 下载 ====================

    private static ModFileEntry? EntryOf(Element sender)
        => sender.ResolveDataContext() as ModFileEntry;

    /// <summary>
    /// 确保手上有下载地址。
    ///
    /// <para>
    /// CurseForge 的文件如果作者关掉了第三方分发，列表接口里的 <c>downloadUrl</c> 就是 null。
    /// 这种时候再去 <c>/download-url</c> 问一次 —— 作者后来打开过开关的话这里能拿到。
    /// 仍然拿不到就只能提示去网页，绝不假装成功。
    /// </para>
    /// </summary>
    private static async Task<bool> EnsureDownloadUrlAsync(ModFileEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.DownloadUrl))
            return true;

        if (entry.CurseForgeProjectId <= 0 || entry.CurseForgeFileId <= 0)
            return false;

        try
        {
            var url = await CurseForgeApi.GetDownloadUrlAsync(entry.CurseForgeProjectId, entry.CurseForgeFileId);
            if (string.IsNullOrWhiteSpace(url))
                return false;

            entry.DownloadUrl = url;
            return true;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(
                ex, "取 CurseForge 下载地址失败：{Project}/{File}",
                entry.CurseForgeProjectId, entry.CurseForgeFileId);
            return false;
        }
    }

    /// <summary>没有下载地址时给一句分得清情况的提示。</summary>
    private static void WarnNoUrl(ModFileEntry entry)
    {
        AppServices.Notifications?.Warning(
            entry.CurseForgeProjectId > 0
                ? "作者没有开放这个文件的第三方下载，只能到 CurseForge 网页上手动下载"
                : "该文件没有有效的下载链接");
    }

    private async void OnSaveAs(Element sender)
    {
        if (EntryOf(sender) is not { } entry)
        {
            AppServices.Notifications?.Error("无法获取文件下载链接");
            return;
        }

        await SaveAsAsync(entry);
    }

    private async void OnAddToInstance(Element sender)
    {
        if (EntryOf(sender) is not { } entry)
        {
            AppServices.Notifications?.Error("无法获取文件下载链接");
            return;
        }

        await AddToInstanceAsync(entry);
    }

    private async void OnInstallModpack(Element sender)
    {
        if (EntryOf(sender) is not { } entry)
        {
            AppServices.Notifications?.Error("无法获取文件下载链接");
            return;
        }

        await InstallModpackAsync(entry);
    }

    /// <summary>「另存为」：走系统保存对话框，位置由用户决定。</summary>
    private async Task SaveAsAsync(ModFileEntry entry)
    {
        if (!await EnsureDownloadUrlAsync(entry))
        {
            WarnNoUrl(entry);
            return;
        }

        if (_isDownloading)
        {
            AppServices.Notifications?.Warning("已有下载任务正在进行，请稍候");
            return;
        }

        if (AppServices.FilePicker is null)
        {
            AppServices.Notifications?.Error("文件保存对话框不可用");
            return;
        }

        // 扩展名由下载链接决定，不给用户改：选错类型会存出扩展名与内容不符的文件
        var extension = GetDownloadExtension(entry.DownloadUrl);
        var suggested = string.IsNullOrWhiteSpace(entry.FileName)
            ? GetDownloadFileName(entry.DownloadUrl)
            : entry.FileName;

        var savePath = await AppServices.FilePicker.PickSaveFileAsync(
            "保存文件", suggested, extension.TrimStart('.'));
        if (string.IsNullOrWhiteSpace(savePath))
            return;

        _isDownloading = true;
        try
        {
            await DownloadFileAsync(entry, savePath, Path.GetFileName(savePath));
        }
        finally
        {
            _isDownloading = false;
        }
    }

    /// <summary>
    /// 「添加到实例」：直接下到所选实例的对应目录，不弹保存对话框。
    /// 落点由「版本隔离」决定：开启 → versions/&lt;版本&gt;/mods，关闭 → .minecraft/mods。
    /// </summary>
    private async Task AddToInstanceAsync(ModFileEntry entry, bool? installDependencies = null)
    {
        if (!await EnsureDownloadUrlAsync(entry))
        {
            WarnNoUrl(entry);
            return;
        }

        if (_isDownloading)
        {
            AppServices.Notifications?.Warning("已有下载任务正在进行，请稍候");
            return;
        }

        if (_instanceSubfolder is null)
        {
            AppServices.Notifications?.Warning("该类型的资源不能直接添加到实例，请使用「另存为」");
            return;
        }

        var instance = SelectedInstance;
        if (instance is null)
        {
            AppServices.Notifications?.Warning("没有可用的 Minecraft 实例，请先在下载中心装一个版本");
            return;
        }

        // 按钮已经隐藏了，这里再挡一次：选中实例可能在下载开始前被改掉
        if (!CanAddToInstance(entry))
        {
            AppServices.Notifications?.Warning(
                $"{instance.Id} 是{instance.LoaderName}实例，装不了需要「{ModLoaderHelper.DescribeRequired(entry.RequiredLoaders)}」的文件，" +
                "请换一个加载器匹配的实例，或使用「另存为」");
            return;
        }

        // 算一遍必需依赖：已装齐就不打扰，缺了才弹确认，避免「装完打不开游戏」。
        ModDependencyPlan? depPlan = null;
        if (_projectType == ModrinthSearchService.TypeMod && entry.RequiredDependencies.Count > 0)
        {
            try
            {
                depPlan = await ModDependencyInstaller.PlanAsync(instance.Id, entry.RequiredDependencies);
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "计算模组必需依赖失败");
            }
        }

        if (depPlan is { Missing.Count: > 0 } && installDependencies is null)
        {
            var names = string.Join("、", depPlan.Missing.Select(d =>
                string.IsNullOrWhiteSpace(d.Title) ? d.ModId : d.Title).Take(4));
            var extra = depPlan.Missing.Count > 4 ? $" 等 {depPlan.Missing.Count} 个" : string.Empty;
            var unresolved = depPlan.Unresolved.Count > 0
                ? $"\n另有 {depPlan.Unresolved.Count} 个依赖暂时找不到下载地址，需要手动安装。"
                : string.Empty;

            Dialog.Show(
                "检测到缺失依赖",
                $"这个模组需要 {depPlan.Missing.Count} 个尚未安装的必需依赖：{names}{extra}。\n"
                + $"选「自动补全依赖」会一并下载装进同一个实例；也可以只装本体。{unresolved}",
                result => _ = AddToInstanceAsync(entry, result == DialogResult.Primary),
                new DialogButton("只装本体", DialogResult.Cancel, ButtonKind.Standard),
                new DialogButton("自动补全依赖", DialogResult.Primary, ButtonKind.Primary));
            return;
        }

        string targetPath;
        try
        {
            var folder = GameInstanceHelper.ResolveInstanceFolder(instance.Id, _instanceSubfolder);
            Directory.CreateDirectory(folder);

            var fileName = string.IsNullOrWhiteSpace(entry.FileName)
                ? GetDownloadFileName(entry.DownloadUrl)
                : SanitizeFileName(entry.FileName);

            targetPath = BuildUniquePath(folder, fileName);
        }
        catch (Exception ex)
        {
            AppServices.Notifications?.Error($"无法定位实例目录：{ex.Message}");
            return;
        }

        _isDownloading = true;
        try
        {
            var shown = GameInstanceHelper.DescribeInstanceFolder(instance.Id, _instanceSubfolder);

            var ok = await DownloadFileAsync(
                entry,
                targetPath,
                entry.Name,
                $"已添加到 {instance.Id}：{shown}/{Path.GetFileName(targetPath)}");

            if (ok && installDependencies == true && depPlan is not null)
            {
                AppServices.Notifications?.Show("正在补全必需依赖…", "自动补全依赖", NotificationSeverity.Informational);
                var (installed, failures) = await ModDependencyInstaller.InstallAsync(
                    depPlan, name => AppServices.Notifications?.Show(name, "自动补全依赖", NotificationSeverity.Informational));

                if (failures.Count == 0)
                    AppServices.Notifications?.Success($"已补全 {installed} 个必需依赖", "自动补全依赖");
                else
                    AppServices.Notifications?.Warning(
                        $"补全了 {installed} 个依赖，{failures.Count} 个失败：{string.Join("；", failures.Take(2))}",
                        "自动补全依赖");
            }
        }
        finally
        {
            _isDownloading = false;
        }
    }

    /// <summary>
    /// 「安装整合包」：下载 .mrpack 到临时目录，再交给协调器新建实例。
    /// 整合包必须先完整下载到本地才能解包，装完就删临时文件（不留在用户机器上占地）。
    /// </summary>
    private async Task InstallModpackAsync(ModFileEntry entry)
    {
        if (!await EnsureDownloadUrlAsync(entry))
        {
            WarnNoUrl(entry);
            return;
        }

        if (ModpackInstallCoordinator.IsRunning)
        {
            AppServices.Notifications?.Warning("已有整合包正在安装，请等它完成后再试");
            return;
        }

        if (_isDownloading)
        {
            AppServices.Notifications?.Warning("已有下载任务正在进行，请稍候");
            return;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "VibrantbitLauncher", "modpacks");
        string tempFile;
        try
        {
            Directory.CreateDirectory(tempDir);
            var name = string.IsNullOrWhiteSpace(entry.FileName)
                ? GetDownloadFileName(entry.DownloadUrl)
                : SanitizeFileName(entry.FileName);

            if (!name.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)
                && !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                name = Path.GetFileNameWithoutExtension(name) + ".mrpack";
            }

            tempFile = Path.Combine(tempDir, name);
        }
        catch (Exception ex)
        {
            AppServices.Notifications?.Error($"无法创建临时目录：{ex.Message}");
            return;
        }

        // 临时目录里可能残留同名包（进程被杀）：直接删掉，别让「已存在」判定把它当新包
        TryDelete(tempFile);

        _isDownloading = true;
        bool ok;
        try
        {
            ok = await DownloadFileAsync(entry, tempFile, entry.Name, "下载完成，开始安装");
        }
        finally
        {
            _isDownloading = false;
        }

        if (!ok)
        {
            TryDelete(tempFile);
            return;
        }

        try
        {
            var instanceId = await ModpackInstallCoordinator.InstallAsync(tempFile, "下载中心");
            if (instanceId is not null)
                WeakReferenceMessenger.Default.Send<InstancesChangedMessage, string>(new(), "InstancesChanged");
        }
        finally
        {
            // 安装器已经把内容解包进实例了，临时包留着只会白占几百 MB
            TryDelete(tempFile);
        }
    }

    /// <summary>
    /// 下载核心：三条路径（另存为 / 添加到实例 / 整合包本体）共用。
    /// 走统一下载内核：分块并行、断点续传、失败换源，落盘是先临时文件再改名。
    /// </summary>
    private static async Task<bool> DownloadFileAsync(
        ModFileEntry entry, string savePath, string displayName, string? successMessage = null)
    {
        var tasks = AppServices.DownloadTasks;
        var task = tasks.CreateTask(Path.GetFileName(savePath), DownloadTaskType.ModDownload);

        AppServices.Notifications?.Show(
            $"开始下载「{displayName}」", "资源下载", NotificationSeverity.Informational);

        try
        {
            var item = new DownloadItem(
                entry.DownloadUrl,
                savePath,
                ExpectedSize: entry.Size,
                Sha1: entry.Sha1,
                DisplayName: Path.GetFileName(savePath));

            var clock = System.Diagnostics.Stopwatch.StartNew();
            var lastReportMs = 0L;

            await FileDownloader.DownloadAsync(item, onProgress: (received, total) =>
            {
                // 每 200ms 刷一次，避免分块进度把 UI 线程打满
                if (clock.ElapsedMilliseconds - lastReportMs < 200)
                    return;
                lastReportMs = clock.ElapsedMilliseconds;

                var percent = total > 0 ? (int)(received * 100 / total) : 0;
                var sizeText = total > 0
                    ? $"{DownloadSpeedometer.FormatBytes(received)}/{DownloadSpeedometer.FormatBytes(total)}"
                    : DownloadSpeedometer.FormatBytes(received);

                tasks.UpdateProgress(task, percent, DownloadSpeedometer.FormatSpeed(), sizeText);
            });

            tasks.CompleteTask(task, $"已保存到：{savePath}");
            AppServices.Notifications?.Success(successMessage ?? $"文件已保存到：{savePath}", "资源下载");
            return true;
        }
        catch (OperationCanceledException)
        {
            tasks.CancelTask(task, "已取消");
            AppServices.Notifications?.Show($"已取消下载「{displayName}」", "资源下载");
            return false;
        }
        catch (Exception ex)
        {
            var message = DescribeDownloadError(ex);
            tasks.FailTask(task, message);
            AppServices.Notifications?.Error(message, "资源下载");
            return false;
        }
    }

    /// <summary>把下载异常翻成中文：文件系统类错误优先，其次 HTTP 状态码与超时。</summary>
    private static string DescribeDownloadError(Exception ex)
    {
        // 内核已经把这几种情况翻成中文了，再包一层前缀只会变成「下载失败：下载失败（…）」
        if (ex is DownloadFailedException or DownloadIntegrityException)
            return ex.Message;

        var fileSystem = DownloadErrors.DescribeFileSystem(ex);
        if (fileSystem is not null)
            return fileSystem;

        if (ex is HttpRequestException { StatusCode: not null } httpEx)
            return $"下载失败：服务器返回 {(int)httpEx.StatusCode!.Value}，请稍后重试";

        if (ex is OperationCanceledException or TimeoutException)
            return "下载超时，请检查网络后重试";

        if (ex is HttpRequestException)
            return "网络错误，请检查网络或代理设置后重试";

        return $"下载失败：{ex.Message}";
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // 删不掉也无妨，不能因为清理失败再抛一次
        }
    }

    // ==================== 文件名 ====================

    /// <summary>
    /// 从下载链接推文件名：去掉查询串与片段后取最后一段，清洗非法字符，
    /// 没带扩展名时补上推断出来的扩展名。
    /// </summary>
    private static string GetDownloadFileName(string url)
    {
        try
        {
            var path = url;
            var cut = path.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0)
                path = path[..cut];

            var name = SanitizeFileName(Path.GetFileName(path));
            if (string.IsNullOrEmpty(Path.GetExtension(name)))
                name += GetDownloadExtension(url);

            return name;
        }
        catch
        {
            return "resource" + GetDownloadExtension(url);
        }
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "resource";

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray())
            .Trim()
            .TrimEnd('.');

        return string.IsNullOrEmpty(cleaned) ? "resource" : cleaned;
    }

    /// <summary>目标文件已存在时追加 (1) (2)…，绝不覆盖玩家已有的文件。</summary>
    private static string BuildUniquePath(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        if (!File.Exists(path))
            return path;

        var name = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);

        for (var i = 1; i < 1000; i++)
        {
            var candidate = Path.Combine(folder, $"{name} ({i}){ext}");
            if (!File.Exists(candidate))
                return candidate;
        }

        return Path.Combine(folder, $"{name} ({Guid.NewGuid():N}){ext}");
    }

    /// <summary>
    /// 从下载链接取扩展名（小写、带点）。
    /// 识别不出来的一律按 .jar 处理 —— Modrinth 上这几类资源绝大多数是 .jar / .zip。
    /// </summary>
    private static string GetDownloadExtension(string url)
    {
        try
        {
            var path = url;
            var cut = path.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0)
                path = path[..cut];

            var extension = Path.GetExtension(path);
            if (string.IsNullOrWhiteSpace(extension) || extension.Length < 3)
                return ".jar";

            var name = extension[1..];
            if (!char.IsLetter(name[0]) || !name.All(char.IsLetterOrDigit))
                return ".jar";

            // 常见扩展名最长 6 个字符（mcpack / mcworld）；更长的当路径段处理
            return name.Length <= 6 ? extension.ToLowerInvariant() : ".jar";
        }
        catch
        {
            return ".jar";
        }
    }
}
