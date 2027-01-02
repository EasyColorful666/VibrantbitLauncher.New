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

    /// <summary>正在重建标签下拉：期间选中项的变化不算用户操作。</summary>
    private bool _refillingTags;

    /// <summary>已经排了一次重建，别重复排队。</summary>
    private bool _tagsRefillQueued;

    /// <summary>已经排了一次列表同步，别重复排队。</summary>
    private bool _syncQueued;
    private NotifyCollectionChangedEventArgs? _pendingChange;
    private bool _visible = true;
    private bool _bound = true;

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

        // 标签候选是「来源 + 分类」的函数：换来源会整批换掉（CurseForge 的分类名和
        // Modrinth 的 slug 完全不是一套），所以下拉框要跟着重建，不能只填一次。
        _vm.Tags.CollectionChanged += OnTagsChanged;

        _tag.SelectionChanged += index =>
        {
            // RefillTags 里的 Clear/Add 会短暂把选中项置成 -1，别把越界索引喂给 VM
            if (_refillingTags || index < 0 || index >= _vm.Tags.Count)
                return;

            _vm.SelectedTag = _vm.Tags[index];
        };
        _sort.SelectionChanged += index => _vm.SelectedSort = _vm.Sorts[index];
        _version.SelectionChanged += index => _vm.SelectedVersion = _vm.MinecraftVersions[index];
        _loader.SelectionChanged += index => _vm.SelectedLoader = _vm.Loaders[index];

        _list.SelectionChanged += OnRowSelected;

        _vm.ModrinthMods.CollectionChanged += OnItemsChanged;
        _vm.PropertyChanged += OnVmChanged;
    }

    public void SetProjectType(string projectType) => _vm.SetProjectType(projectType);

    /// <summary>从下载中心主页带搜索词跳过来：把词填进搜索框并立刻搜一次。</summary>
    public void ApplySearch(string query)
    {
        _search.Text = query ?? string.Empty;
        _vm.SearchText = _search.Text;
        _vm.SearchCommand.Execute(null);
    }

    public override void OnShown()
    {
        _visible = true;
        if (!_bound)
        {
            _vm.ModrinthMods.CollectionChanged += OnItemsChanged;
            _vm.Tags.CollectionChanged += OnTagsChanged;
            _vm.PropertyChanged += OnVmChanged;
            _bound = true;
        }

        _ = _vm.RefreshAllAsync();
    }

    public override void OnHidden()
    {
        _visible = false;
        if (_bound)
        {
            _vm.ModrinthMods.CollectionChanged -= OnItemsChanged;
            _vm.Tags.CollectionChanged -= OnTagsChanged;
            _vm.PropertyChanged -= OnVmChanged;
            _bound = false;
        }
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

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // 一页 20~40 条会连发几十次 Add，逐条 Clear+Add+Refresh 是 O(n²) 且反复重启
        // 入场动效，加载下一页时直接卡帧。合并到下一帧只同步一次。
        if (_syncQueued)
        {
            if (e.Action != NotifyCollectionChangedAction.Add
                || _pendingChange is null
                || _pendingChange.Action != NotifyCollectionChangedAction.Add)
                _pendingChange = new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset);

            return;
        }

        _syncQueued = true;
        _pendingChange = e;
        Ui.Dispatcher.Post(() =>
        {
            _syncQueued = false;
            var change = _pendingChange;
            _pendingChange = null;
            if (_visible)
                SyncList(change);
        });
    }

    private void OnTagsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RefillTags();

    /// <summary>重建「标签」下拉（VM 换了来源或分类时会整批替换候选项）。</summary>
    private void RefillTags()
    {
        // 一次重建会连着发 Reset + N 个 Add，逐个都重建的话 40 个分类就要重填 40 遍。
        // 合并到下一帧做一次就够 —— 中间那些半成品状态本来也没人看得到。
        if (_tagsRefillQueued)
            return;

        _tagsRefillQueued = true;
        Ui.Dispatcher.Post(() =>
        {
            _tagsRefillQueued = false;
            if (!_visible)
                return;

            _refillingTags = true;
            try
            {
                Fill(_tag, _vm.Tags);
                _tag.SelectedIndex = _vm.Tags.Count > 0 ? 0 : -1;
            }
            finally
            {
                _refillingTags = false;
            }
        });
    }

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

            // 加载失败 / 缺密钥 / 该来源没有这个分区：这些都不是「筛选太窄」，
            // 空状态必须把原因原样透出来，否则用户改半天筛选也试不出来。
            case nameof(DownloadResourcesViewModel.HasError):
            case nameof(DownloadResourcesViewModel.ErrorText):
                SyncStatus();
                break;
        }
    }

    private void SyncList(NotifyCollectionChangedEventArgs? change)
    {
        // 分页加载的续体会在后台追加上一页，这里同样取快照再同步，
        // 免得和「追加第 2 页」撞在一起抛 Collection was modified。
        var snapshot = _vm.ModrinthMods.ToList();
        var oldCount = _list.Items.Count;

        // 纯追加：只把新条目接在末尾，保留已实化行容器、滚动位置和入场进度
        var appendOnly = change?.Action == NotifyCollectionChangedAction.Add
            && oldCount > 0
            && oldCount < snapshot.Count
            && ReferenceEquals(_list.Items[0], snapshot[0]);

        if (appendOnly)
        {
            _list.AppendItems(snapshot.Skip(oldCount));
        }
        else
        {
            _list.Items.Clear();
            foreach (var mod in snapshot)
                _list.Items.Add(mod);

            _list.Refresh();
        }

        SyncStatus();
    }

    private void SyncStatus()
    {
        _count.Text = _vm.CountText;

        var empty = _list.Items.Count == 0 && !_vm.IsLoading;
        _empty.IsVisible = empty;
        _loading.IsVisible = _vm.IsLoading && _list.Items.Count == 0;
        _retry.IsVisible = empty;

        // 空状态下把「为什么空」写出来：网络失败、缺密钥、来源没有这个分区各有各的说法
        if (empty && !string.IsNullOrWhiteSpace(_vm.ErrorText) && _vm.HasError)
            _emptyText.Text = _vm.ErrorText;
        else if (empty)
            _emptyText.Text = "没有匹配的资源，换个关键词或筛选条件试试";
    }

    /// <summary>
    /// 点一行资源：先进「资源概览」页（封面、作者、翻译后的简介、图库），
    /// 在概览里点「下载」才进入文件列表页。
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

        // 来源一起带过去：CurseForge 的条目会自动跳过概览直接进文件列表
        AppServices.Shell?.ShowModOverview(mod.ProjectId, _vm.ProjectType, mod.Source);
    }

    private void OnSearch()
    {
        _vm.SearchText = _search.Text ?? string.Empty;
        _vm.SearchCommand.Execute(null);
    }

    private void OnRefresh() => _ = _vm.RefreshAllAsync();
}

/// <summary>
/// 兼容旧版 Vibrant.UI.dll 的追加条目兜底。
///
/// <para>
/// C# 优先绑定实例方法：新版 <c>Vibrant.UI.ListView</c> 自带 <c>AppendItems</c> 时，
/// <c>_list.AppendItems(...)</c> 会命中实例方法，保留已实化行与滚动位置；
/// 若构建环境误引用了尚未包含该方法的旧 DLL，则退化为这个扩展方法，
/// 保证发布照样能编译通过（只是分页会重刷一次列表）。
/// </para>
/// </summary>
internal static class ListViewAppendCompat
{
    public static void AppendItems(this ListView view, System.Collections.IEnumerable items)
    {
        foreach (var item in items)
            view.Items.Add(item);

        view.Refresh();
    }
}
