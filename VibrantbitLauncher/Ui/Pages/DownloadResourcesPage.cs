using System.Collections.Specialized;
using System.ComponentModel;
using VibrantbitLauncher.Services;
using VibrantbitLauncher.ViewModels.Pages;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// Modrinth 资源页：搜索 + 来源 / 标签 / 排序 / 版本 / 加载器筛选 + 分页加载。
///
/// <para>
/// 一个分类一个实例：筛选条件、分页游标、搜索结果都是页面自己的状态，
/// 五个分类共用一份会互相串数据。
/// </para>
/// </summary>
public sealed class DownloadResourcesPage : ShellPage
{
    private DownloadResourcesViewModel _vm = new();

    private TextBox _search = null!;
    private ComboBox _source = null!;
    private ComboBox _tag = null!;
    private ComboBox _sort = null!;
    private ComboBox _version = null!;
    private ComboBox _loader = null!;
    private TextBlock _count = null!;
    private ListView _list = null!;
    private TextBlock _loading = null!;
    private StackPanel _empty = null!;
    private TextBlock _emptyText = null!;
    private Button _retry = null!;

    public DownloadResourcesPage()
    {
        Load("Ui.Pages.DownloadResourcesPage.xaml", _vm);

        _search = Find<TextBox>("searchBox");
        _source = Find<ComboBox>("sourceBox");
        _tag = Find<ComboBox>("tagBox");
        _sort = Find<ComboBox>("sortBox");
        _version = Find<ComboBox>("versionBox");
        _loader = Find<ComboBox>("loaderBox");
        _count = Find<TextBlock>("countText");
        _list = Find<ListView>("resourceList");
        _loading = Find<TextBlock>("loadingText");
        _empty = Find<StackPanel>("emptyPanel");
        _emptyText = Find<TextBlock>("emptyText");
        _retry = Find<Button>("emptyRetry");

        Fill(_source, _vm.Sources);
        Fill(_tag, _vm.Tags);
        Fill(_sort, _vm.Sorts);
        Fill(_version, _vm.MinecraftVersions);
        Fill(_loader, _vm.Loaders);

        _source.SelectedIndex = 0;
        _tag.SelectedIndex = 0;
        _sort.SelectedIndex = 0;
        _version.SelectedIndex = 0;
        _loader.SelectedIndex = 0;

        _search.Submitted += () => _vm.SearchCommand.Execute(null);
        _source.SelectionChanged += index => _vm.SelectedSource = _vm.Sources[index];
        _tag.SelectionChanged += index => _vm.SelectedTag = _vm.Tags[index];
        _sort.SelectionChanged += index => _vm.SelectedSort = _vm.Sorts[index];
        _version.SelectionChanged += index => _vm.SelectedVersion = _vm.MinecraftVersions[index];
        _loader.SelectionChanged += index => _vm.SelectedLoader = _vm.Loaders[index];

        _list.SelectionChanged += OnRowSelected;

        _vm.ModrinthMods.CollectionChanged += OnItemsChanged;
        _vm.PropertyChanged += OnVmChanged;
    }

    public void SetProjectType(string projectType) => _vm.SetProjectType(projectType);

    public override void OnShown() => _ = _vm.RefreshAllAsync();

    public override void OnHidden()
    {
        _vm.ModrinthMods.CollectionChanged -= OnItemsChanged;
        _vm.PropertyChanged -= OnVmChanged;
    }

    /// <summary>切回本分类 / 进下载中心时刷新一次数据。</summary>
    public void RefreshData() => _ = _vm.RefreshAllAsync();

    /// <summary>
    /// 把候选项灌进下拉框。
    ///
    /// <para>
    /// 先取快照再遍历：候选项来自 ViewModel 的 ObservableCollection，而初始化是异步的，
    /// 后台补齐版本列表时会改它。直接 <c>foreach</c> 原集合，撞上并发修改就抛
    /// <c>Collection was modified</c>（切分类时必现）。
    /// </para>
    /// </summary>
    private static void Fill(ComboBox box, IEnumerable<string> items)
    {
        var snapshot = items as IList<string> ?? items.ToList();
        var copy = new List<string>(snapshot.Count);
        for (var i = 0; i < snapshot.Count; i++)
            copy.Add(snapshot[i]);

        box.Items.Clear();
        foreach (var item in copy)
            box.Items.Add(item);
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncList();

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DownloadResourcesViewModel.IsLoading):
            case nameof(DownloadResourcesViewModel.IsLoadingMore):
                SyncStatus();
                break;

            case nameof(DownloadResourcesViewModel.CountText):
                _count.Text = _vm.CountText;
                break;
        }
    }

    private void SyncList()
    {
        // 分页加载的续体会在后台追加上一页，这里同样取快照再同步，
        // 免得和「追加第 2 页」撞在一起抛 Collection was modified。
        var snapshot = _vm.ModrinthMods.ToList();

        _list.Items.Clear();
        foreach (var mod in snapshot)
            _list.Items.Add(mod);

        _list.Refresh();
        SyncStatus();
    }

    private void SyncStatus()
    {
        _count.Text = _vm.CountText;

        var empty = _list.Items.Count == 0 && !_vm.IsLoading;
        _empty.IsVisible = empty;
        _loading.IsVisible = _vm.IsLoading && _list.Items.Count == 0;
        _retry.IsVisible = empty;
    }

    /// <summary>
    /// 点一行资源：进「文件列表」页（选游戏版本与加载器、挑一个具体文件、直接装进实例或另存）。
    ///
    /// <para>
    /// 这一层是原版的关键路径 —— 搜索结果只是「项目」，真正能下载的是项目下的某个文件。
    /// 之前这里直接拿浏览器打开项目主页，等于把下载这件事丢回给用户手动做。
    /// </para>
    /// </summary>
    private void OnRowSelected(int index)
    {
        if (index < 0 || index >= _list.Items.Count)
            return;

        if (_list.Items[index] is not ModrinthMod mod)
            return;

        if (string.IsNullOrWhiteSpace(mod.ProjectId))
        {
            AppServices.Notifications?.Warning($"资源「{mod.Name}」没有有效的项目 ID");
            return;
        }

        // 先把选中态清掉：从详情页返回后再点同一行还能再次进入
        _list.SelectedIndex = -1;

        AppServices.Shell?.ShowModDetail(mod.ProjectId, _vm.ProjectType);
    }

    private void OnSearch()
    {
        _vm.SearchText = _search.Text ?? string.Empty;
        _vm.SearchCommand.Execute(null);
    }

    private void OnRefresh() => _ = _vm.RefreshAllAsync();
}
