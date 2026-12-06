using System.Collections.ObjectModel;
using VibrantbitLauncher.Helpers;
using VibrantbitLauncher.Models;
using VibrantbitLauncher.Services;
using VibrantbitLauncher.ViewModels.Pages;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 原版游戏下载页：版本清单 + 版本类型筛选 + 关键词搜索（相关度重排）。
///
/// <para>
/// 点任意一行直接进安装页并带上版本号 —— 与原版一致：
/// 选版本和选加载器是同一条动线，中间不该多一次「下载」点击。
/// </para>
/// </summary>
public sealed class DownloadPage : ShellPage
{
    private readonly DownloadPageViewModel _vm = new();
    private readonly List<McVersion> _all = new();

    private ListView _list = null!;
    private TextBox _search = null!;
    private TextBlock _countText = null!;
    private TextBlock _emptyText = null!;
    private CheckBox _chipRelease = null!;
    private CheckBox _chipSnapshot = null!;
    private CheckBox _chipLegacy = null!;
    private CheckBox _chipAprilFools = null!;

    /// <summary>**已生效**的关键词：只在点搜索 / 回车时写入，打了一半不算数。</summary>
    private string _appliedKeyword = string.Empty;

    private bool _loading;
    private DateTime _lastLoadUtc = DateTime.MinValue;

    /// <summary>自动刷新的最小间隔：挡住「刚建好」和「启动广播」同时到达时的重复请求。</summary>
    private const int RefreshThrottleMs = 800;

    public DownloadPage()
    {
        Load("Ui.Pages.DownloadPage.xaml", _vm);

        _list = Find<ListView>("versionList");
        _search = Find<TextBox>("searchBox");
        _countText = Find<TextBlock>("countText");
        _emptyText = Find<TextBlock>("emptyText");
        _chipRelease = Find<CheckBox>("chipRelease");
        _chipSnapshot = Find<CheckBox>("chipSnapshot");
        _chipLegacy = Find<CheckBox>("chipLegacy");
        _chipAprilFools = Find<CheckBox>("chipAprilFools");

        // 默认只勾「正式版」。必须在订阅之前赋值，否则会被当成一次用户操作白刷一遍。
        _chipRelease.IsChecked = true;

        foreach (var chip in Chips())
            chip.Changed += _ => RefreshView();

        _search.Submitted += ApplySearch;
        _list.SelectionChanged += OnRowSelected;
    }

    public override void OnShown() => _ = LoadAsync();

    public override void OnHidden() { }

    /// <summary>重新拉取版本清单（切回本分类 / 进入下载中心时调用）。</summary>
    public void RefreshVersions()
    {
        if (_loading)
            return;

        if ((DateTime.UtcNow - _lastLoadUtc).TotalMilliseconds < RefreshThrottleMs)
            return;

        _ = LoadAsync();
    }

    private CheckBox[] Chips() => new[] { _chipRelease, _chipSnapshot, _chipLegacy, _chipAprilFools };

    private async Task LoadAsync()
    {
        if (_loading)
            return;

        _lastLoadUtc = DateTime.UtcNow;
        _loading = true;

        try
        {
            var all = await Task.Run(async () =>
            {
                var entries = await MinecraftVersionCache.GetAsync();

                return entries.Select((entry, index) => new McVersion
                {
                    Version = entry.McVersion,
                    Date = entry.ReleaseTime.ToString("yyyy-MM-dd"),
                    Type = entry.Type,
                    // 分类只在这里做：页面与筛选都读 Kind，不各自判 type。
                    Kind = McVersionKindClassifier.Classify(entry.McVersion, entry.Type),
                    Index = index
                }).ToList();
            });

            _all.Clear();
            _all.AddRange(all);

            UpdateChips();
            RefreshView();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "下载页：版本列表加载失败");
            AppServices.Notifications?.Error(FriendlyError.Describe(ex));
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>先按勾选的类型过滤，再按关键词筛 + 相关度重排；计数与空状态一并更新。</summary>
    private void RefreshView()
    {
        var kinds = SelectedKinds();

        // 一个类型都没勾 = 什么都不显示（这比「全显示」更符合勾选框的直觉）
        var scoped = _all.Where(v => kinds.Contains(v.Kind)).ToList();

        IEnumerable<McVersion> result = scoped;

        if (!string.IsNullOrWhiteSpace(_appliedKeyword))
        {
            result = scoped
                .Where(v => VersionSearchMatcher.IsMatch(v.Version, _appliedKeyword))
                .OrderByDescending(v => VersionSearchMatcher.Score(v.Version, _appliedKeyword))
                .ThenBy(v => v.Index);
        }

        _list.Items.Clear();
        foreach (var version in result)
            _list.Items.Add(version);

        _list.Refresh();

        UpdateCountText(scoped.Count, kinds.Count == 0);
    }

    private HashSet<McVersionKind> SelectedKinds()
    {
        var kinds = new HashSet<McVersionKind>();
        if (_chipRelease.IsChecked) kinds.Add(McVersionKind.Release);
        if (_chipSnapshot.IsChecked) kinds.Add(McVersionKind.Snapshot);
        if (_chipLegacy.IsChecked) kinds.Add(McVersionKind.Legacy);
        if (_chipAprilFools.IsChecked) kinds.Add(McVersionKind.AprilFools);
        return kinds;
    }

    /// <summary>胶囊上回填各类版本的总数：勾选前就知道「测试版有 700 多个」。</summary>
    private void UpdateChips()
    {
        var release = 0;
        var snapshot = 0;
        var legacy = 0;
        var aprilFools = 0;

        foreach (var version in _all)
        {
            switch (version.Kind)
            {
                case McVersionKind.Snapshot: snapshot++; break;
                case McVersionKind.Legacy: legacy++; break;
                case McVersionKind.AprilFools: aprilFools++; break;
                default: release++; break;
            }
        }

        _chipRelease.Text = $"正式版  {release}";
        _chipSnapshot.Text = $"测试版  {snapshot}";
        _chipLegacy.Text = $"远古版  {legacy}";
        _chipAprilFools.Text = $"愚人节版  {aprilFools}";
    }

    /// <summary>
    /// 计数文案的分母用「当前勾选范围内的数量」而不是全量：
    /// 只勾正式版再搜「1.20」时，写「3 / 共 920」会让人以为漏了两百个结果。
    /// </summary>
    private void UpdateCountText(int scopedTotal, bool noKindSelected)
    {
        var total = _all.Count;
        var shown = _list.Items.Count;
        var searching = !string.IsNullOrWhiteSpace(_appliedKeyword);

        if (searching)
            _countText.Text = $"匹配 {shown} / {scopedTotal} 个版本";
        else if (shown == total)
            _countText.Text = $"共 {total} 个版本";
        else
            _countText.Text = $"显示 {shown} / 共 {total} 个版本";

        // 列表还没加载出来时不报「空」——那不是筛选造成的空，是还没到货
        _emptyText.IsVisible = shown == 0 && total > 0;

        if (shown > 0 || total == 0)
            return;

        _emptyText.Text = noKindSelected
            ? "一个版本类型都没勾选\n点上面的多选框挑一种玩法吧"
            : searching
                ? "没有匹配的版本\n换个关键词，再点一次「搜索」"
                : "当前筛选条件下没有版本";
    }

    private void OnSearchClick() => ApplySearch();

    private void ApplySearch()
    {
        _appliedKeyword = (_search.Text ?? string.Empty).Trim();
        Serilog.Log.Information("下载页搜索：{Keyword}", _appliedKeyword.Length == 0 ? "(空，显示全部)" : _appliedKeyword);
        RefreshView();
    }

    /// <summary>点一行 = 进入安装页并带上这个版本号。</summary>
    private void OnRowSelected(int index)
    {
        if (index < 0 || index >= _list.Items.Count)
            return;

        if (_list.Items[index] is not McVersion version)
            return;

        _vm.DownloadCommand.Execute(version.Version);
    }
}
