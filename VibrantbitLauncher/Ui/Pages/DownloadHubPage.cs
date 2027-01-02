using VibrantbitLauncher.Services;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 下载中心：左侧分类栏 + 右侧内容区。
///
/// <para>
/// 每个分类独占一个页面实例，切换只改 <c>IsVisible</c> ——
/// 反复给同一个容器换内容会把整棵子树卸载重建，是切分类卡顿的根源，
/// 也会把用户正在看的搜索结果与下载进度丢掉。
/// </para>
/// </summary>
public sealed class DownloadHubPage : ShellPage
{
    /// <summary>分类序号（0 起）→ Modrinth 项目类型；2..6 依次是模组 / 整合包 / 数据包 / 资源包 / 光影。</summary>
    private static readonly string[] ResourceTypes =
    {
        ModrinthSearchService.TypeMod,
        ModrinthSearchService.TypeModpack,
        ModrinthSearchService.TypeDatapack,
        ModrinthSearchService.TypeResourcePack,
        ModrinthSearchService.TypeShader
    };

    private const int DiscoverIndex = 0;
    private const int MinecraftIndex = 1;
    private const int ResourceStartIndex = 2;
    private const int JavaCategoryIndex = 7;

    private readonly Dictionary<int, ShellPage> _pages = new();
    private readonly Dictionary<int, NavItem> _items = new();

    /// <summary>分类栏的错开淡入驱动器（0 尺寸，挂在页根上）。</summary>
    private readonly NavFade _navFade = new();

    /// <summary>右栏换分区时的淡入 + 上浮（同上，0 尺寸挂在页根上）。</summary>
    private readonly ContentFade _fade = new();

    /// <summary>首屏那一次不播内部淡入：外壳已经在做整页进场，叠起来会慢半拍。</summary>
    private bool _built;

    private StackPanel _categoryHost = null!;
    private Border _host = null!;

    private int _current = -1;

    /// <summary>
    /// 上次停在哪个分类。下载中心每次进页面都会新建（页面实例不缓存），
    /// 没有它的话，从「光影」点进资源详情再按返回，会掉回「Minecraft 版本」——
    /// 用户得重新点一遍分类，搜索词也丢了。
    /// </summary>
    private static int _lastCategory;

    /// <summary>全部子分类，顺序与 <see cref="Groups"/> 展开后一致。</summary>
    private static readonly (string Text, string Icon)[] Categories =
    {
        ("主页", IconPaths.Home),
        ("Minecraft", IconPaths.Globe),
        ("模组", IconPaths.Apps),
        ("整合包", IconPaths.Box),
        ("数据包", IconPaths.Code),
        ("资源包", IconPaths.Page),
        ("光影", IconPaths.Preview),
        ("Java", IconPaths.Code)
    };

    /// <summary>
    /// 子导航的两层结构：分组标题 + 该组下的分类序号。
    /// 上半是「发现 / 游戏版本」，中间是「社区资源」（五项），底部是「工具」。
    /// </summary>
    private static readonly (string Title, int[] Items)[] Groups =
    {
        ("发现", new[] { DiscoverIndex }),
        ("游戏版本", new[] { MinecraftIndex }),
        ("社区资源", new[] { ResourceStartIndex, ResourceStartIndex + 1, ResourceStartIndex + 2, ResourceStartIndex + 3, ResourceStartIndex + 4 }),
        ("工具", new[] { JavaCategoryIndex })
    };

    public DownloadHubPage()
    {
        Load("Ui.Pages.DownloadHubPage.xaml");

        _categoryHost = Find<StackPanel>("CategoryHost");
        _host = Find<Border>("Host");

        // 从别处直达某个分类（启动页的「装整合包」就是这条）优先于"上次停在哪"。
        if (AppNavigation.PendingDownloadCategory is int pending)
        {
            AppNavigation.PendingDownloadCategory = null;
            _lastCategory = Math.Clamp(pending, 0, Categories.Length - 1);
        }

        BuildCategories();
        Select(Math.Clamp(_lastCategory, 0, Categories.Length - 1));

        // 驱动器挂在页根上：它是 0 尺寸、不参与命中，只借全树的 Tick 推进透明度。
        if (Root is Grid root)
        {
            root.Add(_navFade);
            root.Add(_fade);
        }

        _built = true;
    }

    public override void OnShown()
    {
        // 每次进页面，分类栏整体淡入一次（只动透明度，不动位置）。
        _navFade.Play(_items.OrderBy(pair => pair.Key).Select(pair => (Element)pair.Value).ToList());

        // 每次进入下载中心刷新当前分类：用户刚从别处装完东西回来，列表应当是最新的。
        if (_pages.TryGetValue(_current, out var page))
        {
            if (page is DownloadPage download)
                download.RefreshVersions();
            else if (page is DownloadResourcesPage resources)
                resources.RefreshData();
        }
    }

    /// <summary>当前分类页里的「主页」（发现页）实例；自检探针用。</summary>
    internal DiscoverPage? Discover => _pages.TryGetValue(DiscoverIndex, out var page) ? page as DiscoverPage : null;

    public override void OnHidden()
    {
        foreach (var page in _pages.Values)
            page.OnHidden();
    }

    private void BuildCategories()
    {
        foreach (var (title, indices) in Groups)
        {
            if (_categoryHost.Count > 0)
                _categoryHost.Add(new Border { Height = 8 });

            _categoryHost.Add(new TextBlock(title, 11, true)
            {
                Foreground = Theme.Current.TextTertiary,
                Margin = new Thickness(10, 2, 0, 4)
            });

            foreach (var index in indices)
            {
                var (text, icon) = Categories[index];
                var captured = index;

                var item = new NavItem(text) { IconData = icon, Height = 36 };
                item.Click += () => Select(captured);

                _items[index] = item;
                _categoryHost.Add(item);
            }
        }
    }

    private void Select(int index)
    {
        if (_current == index)
            return;

        if (_pages.TryGetValue(_current, out var previous))
        {
            previous.OnHidden();
            previous.Root.IsVisible = false;
        }

        _current = index;
        _lastCategory = index;

        foreach (var (key, item) in _items)
        {
            item.IsActive = key == index;
            item.InvalidateRender();
        }

        var page = Resolve(index);

        foreach (var other in _pages.Values)
        {
            if (!ReferenceEquals(other, page))
                other.Root.IsVisible = false;
        }

        if (!ReferenceEquals(_host.Child, page.Root))
            _host.Child = page.Root;

        page.Root.IsVisible = true;
        page.OnShown();

        // 换分区 = 换一整屏内容，没有这一步就是"啪"地跳过去，
        // 和旁边有转场的页面摆在一起像漏做了动效。首屏那次交给外壳的整页进场。
        if (_built)
            _fade.Play(page.Root);
    }

    private ShellPage Resolve(int index)
    {
        if (_pages.TryGetValue(index, out var cached))
            return cached;

        ShellPage page;

        if (index == DiscoverIndex)
        {
            var discover = new DiscoverPage();
            discover.OpenCategory = OpenCategory;
            page = discover;
        }
        else if (index == MinecraftIndex)
        {
            page = new DownloadPage();
        }
        else if (index == JavaCategoryIndex)
        {
            page = new JavaDownloadPage();
        }
        else
        {
            var resources = new DownloadResourcesPage();
            resources.SetProjectType(ResourceTypeFor(index));
            page = resources;
        }

        _pages[index] = page;
        return page;
    }

    private static string ResourceTypeFor(int index)
        => index >= ResourceStartIndex && index < ResourceStartIndex + ResourceTypes.Length
            ? ResourceTypes[index - ResourceStartIndex]
            : ResourceTypes[0];

    private static int IndexForProjectType(string projectType) => projectType switch
    {
        ModrinthSearchService.TypeModpack => ResourceStartIndex + 1,
        ModrinthSearchService.TypeDatapack => ResourceStartIndex + 2,
        ModrinthSearchService.TypeResourcePack => ResourceStartIndex + 3,
        ModrinthSearchService.TypeShader => ResourceStartIndex + 4,
        _ => ResourceStartIndex
    };

    /// <summary>发现页点「查看全部 →」或提交搜索：切到对应资源分类，可选把搜索词带过去。</summary>
    private void OpenCategory(string projectType, string? query)
    {
        var index = IndexForProjectType(projectType);
        Select(index);

        if (string.IsNullOrWhiteSpace(query))
            return;

        if (_pages.TryGetValue(index, out var page) && page is DownloadResourcesPage resources)
            resources.ApplySearch(query!);
    }
}
