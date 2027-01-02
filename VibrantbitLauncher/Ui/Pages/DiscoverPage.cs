using Vibrant.UI;
using Vibrant.UI.Fluent;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 下载中心「主页」（发现）：大标题 + 搜索 + 扇形封面卡列 + 热门模组 / 热门整合包网格。
///
/// <para>
/// 数据全部来自 Modrinth 搜索接口：扇形卡列取下载量最高的 6 个模组，下面的网格分别取
/// 关注数最高的 6 个模组与下载量最高的 3 个整合包。三路并行拉取，结果在内存里缓存
/// 10 分钟 —— 下载中心每次进入都会新建页面，不缓存的话来回切页会反复打接口。
/// </para>
///
/// <para>
/// 点任意一张卡 → 资源概览页；「查看全部 →」/ 搜索 → 切到对应分类并把搜索词带过去。
/// </para>
/// </summary>
public sealed class DiscoverPage : ShellPage
{
    private static readonly TimeSpan CacheLife = TimeSpan.FromMinutes(10);
    private static readonly object CacheLock = new();
    private static DateTime _cacheAt = DateTime.MinValue;
    private static List<DiscoverItem>? _cacheHero;
    private static List<DiscoverItem>? _cacheMods;
    private static List<DiscoverItem>? _cachePacks;

    private readonly FanDeck _fan = new();
    private readonly TextBox _search;
    private readonly TextBlock _status;
    private readonly Button _retry;
    private readonly Grid _modHeader;
    private readonly Grid _packHeader;
    private readonly Grid _modGrid = new("Auto,Auto", "*,*,*");
    private readonly Grid _packGrid = new("Auto", "*,*,*");

    private bool _loading;
    private bool _loaded;

    /// <summary>点「查看全部」或提交搜索：第一个参数是项目类型，第二个是可选的搜索词。</summary>
    public Action<string, string?>? OpenCategory;

    /// <summary>自检用：页面是否已经拿到数据并铺好卡片。</summary>
    public bool IsReady => _loaded;

    /// <summary>自检用：首页卡片总数（扇形卡 + 两个网格）。</summary>
    public int CardCount => _fan.ItemCount + _modGrid.Count + _packGrid.Count;

    public DiscoverPage()
    {
        var theme = Theme.Current;

        var content = new StackPanel { Spacing = 0 };

        content.Add(new TextBlock("今天又要玩些什么？", 26, true) { HorizontalAlignment = HAlign.Center });
        content.Add(new TextBlock("从 Modrinth 为你挑选的模组、整合包、资源包与光影", 13)
        {
            Foreground = theme.TextSecondary,
            HorizontalAlignment = HAlign.Center,
            Margin = new Thickness(0, 4, 0, 0)
        });

        _search = new TextBox
        {
            Width = 380,
            Height = 40,
            CornerRadius = 20,
            PlaceholderText = "搜索模组、整合包、资源包…",
            Margin = new Thickness(0, 18, 0, 0)
        };
        _search.Submitted += OnSearch;

        var searchButton = new Button("搜索", ButtonKind.Primary, OnSearch)
        {
            Width = 80,
            Height = 40,
            CornerRadius = 20,
            Padding = new Thickness(0),
            Margin = new Thickness(8, 18, 0, 0)
        };

        var searchRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HAlign.Center,
            Spacing = 0
        };
        searchRow.Add(_search);
        searchRow.Add(searchButton);
        content.Add(searchRow);

        _status = new TextBlock("正在加载精选资源…", 13)
        {
            Foreground = theme.TextSecondary,
            HorizontalAlignment = HAlign.Center,
            Margin = new Thickness(0, 28, 0, 0)
        };
        content.Add(_status);

        _retry = new Button("重试", ButtonKind.Standard, OnRetryClick)
        {
            HorizontalAlignment = HAlign.Center,
            Margin = new Thickness(0, 12, 0, 0),
            IsVisible = false
        };
        content.Add(_retry);

        _fan.Margin = new Thickness(0, 8, 0, 0);
        _fan.Activated += OpenOverview;
        content.Add(_fan);

        _modHeader = BuildSectionHeader("热门模组", ModrinthSearchService.TypeMod);
        _modHeader.IsVisible = false;
        content.Add(_modHeader);

        _modGrid.RowSpacing = 14;
        _modGrid.ColumnSpacing = 14;
        _modGrid.Margin = new Thickness(0, 10, 0, 0);
        _modGrid.IsVisible = false;
        content.Add(_modGrid);

        _packHeader = BuildSectionHeader("热门整合包", ModrinthSearchService.TypeModpack);
        _packHeader.IsVisible = false;
        content.Add(_packHeader);

        _packGrid.ColumnSpacing = 14;
        _packGrid.Margin = new Thickness(0, 10, 0, 0);
        _packGrid.IsVisible = false;
        content.Add(_packGrid);

        content.Add(new Border { Height = 20 });

        Root = new ScrollViewer { Child = content, Step = 72 };
    }

    private Grid BuildSectionHeader(string title, string projectType)
    {
        var grid = new Grid("Auto", "*,Auto") { Margin = new Thickness(0, 24, 0, 0) };

        var label = new TextBlock(title, 17, true) { VerticalAlignment = VAlign.Center };
        Grid.SetColumn(label, 0);

        var more = new Button("查看全部 →", ButtonKind.Subtle, () => OpenCategory?.Invoke(projectType, null))
        {
            FontSize = 13,
            Padding = new Thickness(8, 6)
        };
        Grid.SetColumn(more, 1);

        grid.Add(label);
        grid.Add(more);
        return grid;
    }

    public override void OnShown()
    {
        if (_loading)
            return;

        if (_loaded)
            return;

        lock (CacheLock)
        {
            if (_cacheHero is not null && _cacheMods is not null && _cachePacks is not null
                && DateTime.UtcNow - _cacheAt < CacheLife)
            {
                _loaded = true;
                Apply(_cacheHero, _cacheMods, _cachePacks);
                return;
            }
        }

        _ = LoadAsync();
    }

    private void OnRetryClick() => _ = LoadAsync();

    private void OnSearch()
    {
        var query = (_search.Text ?? string.Empty).Trim();
        OpenCategory?.Invoke(ModrinthSearchService.TypeMod, query.Length == 0 ? null : query);
    }

    private static void OpenOverview(DiscoverItem item)
        => AppServices.Shell?.ShowModOverview(item.ProjectId, item.ProjectType, item.Source);

    private async Task LoadAsync()
    {
        if (_loading)
            return;

        _loading = true;
        _status.Text = "正在加载精选资源…";
        _status.IsVisible = true;
        _retry.IsVisible = false;

        try
        {
            var heroTask = ModrinthSearchService.SearchAsync(ModrinthSearchService.TypeMod, limit: 6, sortIndex: "downloads");
            var trendingTask = ModrinthSearchService.SearchAsync(ModrinthSearchService.TypeMod, limit: 6, sortIndex: "follows");
            var packTask = ModrinthSearchService.SearchAsync(ModrinthSearchService.TypeModpack, limit: 3, sortIndex: "downloads");
            await Task.WhenAll(heroTask, trendingTask, packTask);

            var hero = ToItems(heroTask.Result, ModrinthSearchService.TypeMod);
            var trending = ToItems(trendingTask.Result, ModrinthSearchService.TypeMod);
            var packs = ToItems(packTask.Result, ModrinthSearchService.TypeModpack);

            lock (CacheLock)
            {
                _cacheHero = hero;
                _cacheMods = trending;
                _cachePacks = packs;
                _cacheAt = DateTime.UtcNow;
            }

            _loaded = true;
            Apply(hero, trending, packs);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "加载下载中心主页精选资源失败");
            _status.Text = "无法加载精选资源：" + ModrinthSearchService.DescribeError(ex);
            _status.IsVisible = true;
            _retry.IsVisible = true;
        }
        finally
        {
            _loading = false;
        }
    }

    private static List<DiscoverItem> ToItems(ModrinthSearchService.SearchResult result, string fallbackType)
    {
        var list = new List<DiscoverItem>();
        foreach (var hit in result.Hits)
        {
            if (string.IsNullOrWhiteSpace(hit.ProjectId))
                continue;

            list.Add(DiscoverItem.FromHit(hit, fallbackType));
        }

        return list;
    }

    private void Apply(List<DiscoverItem> hero, List<DiscoverItem> mods, List<DiscoverItem> packs)
    {
        _status.IsVisible = false;
        _retry.IsVisible = false;

        _fan.SetItems(hero);

        _modGrid.Clear();
        for (var i = 0; i < mods.Count && i < 6; i++)
        {
            var card = new DiscoverCard();
            card.SetItem(mods[i]);
            card.Activated += OpenOverview;
            Grid.SetRow(card, i / 3);
            Grid.SetColumn(card, i % 3);
            _modGrid.Add(card);
            card.PlayEntrance(0.16 + i * 0.05);
        }

        _modGrid.IsVisible = _modGrid.Count > 0;

        _packGrid.Clear();
        for (var i = 0; i < packs.Count && i < 3; i++)
        {
            var card = new DiscoverCard();
            card.SetItem(packs[i]);
            card.Activated += OpenOverview;
            Grid.SetRow(card, 0);
            Grid.SetColumn(card, i);
            _packGrid.Add(card);
            card.PlayEntrance(0.28 + i * 0.05);
        }

        _packGrid.IsVisible = _packGrid.Count > 0;
        _modHeader.IsVisible = _modGrid.Count > 0;
        _packHeader.IsVisible = _packGrid.Count > 0;
    }
}
