using System.Collections.Specialized;
using System.ComponentModel;
using VibrantbitLauncher.Services;
using VibrantbitLauncher.ViewModels.Pages;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 模组浏览页：走 Modrinth 搜索，按游戏版本 / 加载器 / 排序筛选。
/// 点某一项在浏览器里打开它的项目页 —— 站内的文件列表下钻页还没有移植过来。
/// </summary>
public sealed class ModsPage : ShellPage
{
    private readonly DownloadResourcesViewModel _vm = new();
    private readonly ListView _list;
    private readonly TextBox _searchBox;
    private readonly TextBlock _countText;
    private readonly TextBlock _errorText;
    private readonly TextBlock _loadingText;
    private readonly ComboBox _sourceCombo;
    private readonly ComboBox _versionCombo;
    private readonly ComboBox _loaderCombo;
    private readonly ComboBox _sortCombo;

    private bool _suppress;

    public ModsPage()
    {
        Load("Ui.Pages.ModsPage.xaml", _vm);

        _list = Find<ListView>("ModList");
        _searchBox = Find<TextBox>("SearchBox");
        _countText = Find<TextBlock>("CountText");
        _errorText = Find<TextBlock>("ErrorText");
        _loadingText = Find<TextBlock>("LoadingText");
        _sourceCombo = Find<ComboBox>("SourceCombo");
        _versionCombo = Find<ComboBox>("VersionCombo");
        _loaderCombo = Find<ComboBox>("LoaderCombo");
        _sortCombo = Find<ComboBox>("SortCombo");

        _vm.ModrinthMods.CollectionChanged += OnItemsChanged;
        _vm.PropertyChanged += OnVmChanged;

        _searchBox.Submitted += OnSearch;

        _sourceCombo.SelectionChanged += index => Pick(index, _sourceCombo, v => _vm.SelectedSource = v);
        _versionCombo.SelectionChanged += index => Pick(index, _versionCombo, v => _vm.SelectedVersion = v);
        _loaderCombo.SelectionChanged += index => Pick(index, _loaderCombo, v => _vm.SelectedLoader = v);
        _sortCombo.SelectionChanged += index => Pick(index, _sortCombo, v => _vm.SelectedSort = v);

        _vm.SetProjectType(ModrinthSearchService.TypeMod);
        SyncFilters();
        SyncList();
        SyncStatus();
    }

    public override void OnShown()
    {
        SyncFilters();
        SyncList();
        SyncStatus();
    }

    public override void OnHidden()
    {
        _vm.PropertyChanged -= OnVmChanged;
    }

    // ===== 同步 =====

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        SyncList();
        SyncStatus();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DownloadResourcesViewModel.SelectedSource)
            or nameof(DownloadResourcesViewModel.SelectedVersion)
            or nameof(DownloadResourcesViewModel.SelectedLoader)
            or nameof(DownloadResourcesViewModel.SelectedSort)
            or nameof(DownloadResourcesViewModel.MinecraftVersions))
        {
            Ui.Post(SyncFilters);
        }

        Ui.Post(SyncStatus);
    }

    private void SyncList()
    {
        // 取快照再灌：分页加载的续体会在后台往后追加，直接 foreach 原集合会撞
        // Collection was modified（切换搜索条件 / 加载下一页时偶发）。
        var snapshot = _vm.ModrinthMods.ToList();

        _list.Items.Clear();
        foreach (var mod in snapshot)
            _list.Items.Add(mod);

        _list.Refresh();
    }

    private void SyncFilters()
    {
        _suppress = true;
        try
        {
            Fill(_sourceCombo, _vm.Sources, _vm.SelectedSource);
            Fill(_versionCombo, _vm.MinecraftVersions, _vm.SelectedVersion);
            Fill(_loaderCombo, _vm.Loaders, _vm.SelectedLoader);
            Fill(_sortCombo, _vm.Sorts, _vm.SelectedSort);
        }
        finally
        {
            _suppress = false;
        }
    }

    private static void Fill(ComboBox combo, IEnumerable<string> items, string selected)
    {
        var list = items as IList<string> ?? items.ToList();

        if (combo.Items.Count == list.Count)
        {
            var same = true;
            for (var i = 0; i < list.Count; i++)
            {
                if (!string.Equals(combo.Items[i], list[i], StringComparison.Ordinal))
                {
                    same = false;
                    break;
                }
            }

            if (same)
            {
                if (combo.SelectedItem != selected)
                    combo.SelectedIndex = list.IndexOf(selected);

                return;
            }
        }

        combo.Items.Clear();
        foreach (var item in list)
            combo.Items.Add(item);

        combo.SelectedIndex = list.IndexOf(selected);
    }

    private void SyncStatus()
    {
        _countText.Text = _vm.CountText;

        _errorText.IsVisible = _vm.HasError;
        _errorText.Text = _vm.ErrorText;

        _loadingText.Text = _vm.IsLoading ? "正在加载…" : _vm.IsLoadingMore ? "正在加载更多…" : string.Empty;
    }

    private void Pick(int index, ComboBox combo, Action<string> assign)
    {
        if (_suppress || index < 0)
            return;

        assign(combo.SelectedItem ?? string.Empty);
    }

    // ===== 交互 =====

    private void OnSearch() => _vm.SearchCommand.Execute(null);

    private void OnRefresh() => _ = _vm.RefreshAllAsync();

    private void OnLoadMore() => _vm.LoadMoreCommand.Execute(null);

    /// <summary>「查看文件」：进资源详情页，直接挑一个文件下载 / 装进实例。</summary>
    private void OnOpenProject(object sender)
    {
        if (sender is not Element element || element.ResolveDataContext() is not ModrinthMod mod)
            return;

        if (string.IsNullOrEmpty(mod.ProjectId))
            return;

        AppServices.Shell?.ShowModOverview(mod.ProjectId, ModrinthSearchService.TypeMod, mod.Source);
    }
}
