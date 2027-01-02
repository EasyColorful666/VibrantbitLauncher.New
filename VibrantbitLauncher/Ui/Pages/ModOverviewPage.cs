using Vibrant.UI;
using Vibrant.UI.Fluent;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 资源概览页：在「资源列表 → 文件列表」之间插入的一屏介绍。
///
/// <para>
/// 横幅封面 / 图标 / 标题 / 作者 / 下载量 / 简介 / 图库全部来自 Modrinth 项目详情接口
/// （<see cref="ModrinthApi.GetProjectDetailAsync"/>）。英文简介在后台交给
/// <see cref="TranslateService.TranslateMarkdownAsync"/> 翻译后回填到正文，译文未到之前
/// 先显示原文，不阻塞页面。
/// </para>
///
/// <para>
/// 只有点横幅右下角的「下载」才真正进入文件列表页（选版本 / 加载器 / 安装或另存）；
/// 其余操作（收藏、复制链接、在 Modrinth 打开、切换简介 / 图库）都停留在本页。
/// </para>
/// </summary>
public sealed class ModOverviewPage : ShellPage
{
    private const string CurseForgeSource = CurseForgeApi.SourceTag;

    private string _projectId = string.Empty;
    private string _projectType = ModrinthSearchService.TypeMod;
    private string _source = string.Empty;
    private string _author = string.Empty;

    private ModrinthApi.ProjectDetail? _detail;

    private bool _hintWanted;
    private int _requestSerial;

    private OverviewBanner _banner = null!;
    private Grid _bannerHost = null!;
    private CircleIconButton _favButton = null!;
    private CircleIconButton _shareButton = null!;
    private Grid _tabsRow = null!;
    private PillTabs _tabs = null!;
    private Button _openButton = null!;
    private TextBlock _hint = null!;
    private Border _bodyCard = null!;
    private MarkdownView _markdown = null!;
    private WrapPanel _gallery = null!;
    private TextBlock _galleryEmpty = null!;
    private TextBlock _status = null!;
    private Button _retry = null!;

    /// <summary>0 加载中 / 1 已显示 / 2 失败（自检用）。</summary>
    public int LoadState { get; private set; }

    /// <summary>自检用：项目详情已经回填到界面。</summary>
    public bool IsReady => LoadState == 1;

    /// <summary>自检用：简介翻译（或判定无需翻译）是否已经结束。</summary>
    public bool TranslationDone { get; private set; }

    public ModOverviewPage()
    {
        var theme = Theme.Current;

        var root = new Grid("Auto,*");
        root.Margin = new Thickness(40, 32, 40, 36);

        var back = new Button("返回", ButtonKind.Subtle, OnBack)
        {
            IconData = "M15 5 L8 12 L15 19",
            IconSize = 16,
            HorizontalAlignment = HAlign.Left
        };
        Grid.SetRow(back, 0);
        root.Add(back);

        var content = new StackPanel { Spacing = 0 };

        _banner = new OverviewBanner { Height = 216 };
        _bannerHost = new Grid { Height = 216, IsVisible = false };
        _bannerHost.Add(_banner);

        _favButton = new CircleIconButton { IconData = IconPaths.Heart, Size = 40, ToolTip = "收藏" };
        _favButton.Click += OnFavorite;

        _shareButton = new CircleIconButton { IconData = IconPaths.Share, Size = 40, ToolTip = "复制链接" };
        _shareButton.Click += OnShare;

        var download = new Button("下载", ButtonKind.Primary, OnDownload)
        {
            IconData = IconPaths.Download,
            IconSize = 16,
            CornerRadius = 20,
            Padding = new Thickness(18, 9),
            Bold = true
        };

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HAlign.Right,
            VerticalAlignment = VAlign.Bottom,
            Margin = new Thickness(0, 0, 18, 16)
        };
        actions.Add(_favButton);
        actions.Add(_shareButton);
        actions.Add(download);
        _bannerHost.Add(actions);
        content.Add(_bannerHost);

        _tabs = new PillTabs { HorizontalAlignment = HAlign.Left, VerticalAlignment = VAlign.Center };
        _tabs.SelectedChanged += OnTabChanged;

        _openButton = new Button("在 Modrinth 打开", ButtonKind.Subtle, OnOpenModrinth)
        {
            IconData = IconPaths.External,
            IconSize = 14,
            FontSize = 13,
            VerticalAlignment = VAlign.Center
        };

        _tabsRow = new Grid("Auto", "*,Auto") { Margin = new Thickness(0, 14, 0, 0), IsVisible = false };
        Grid.SetColumn(_tabs, 0);
        Grid.SetColumn(_openButton, 1);
        _tabsRow.Add(_tabs);
        _tabsRow.Add(_openButton);
        content.Add(_tabsRow);

        _hint = new TextBlock("正在翻译简介…", 12)
        {
            Foreground = theme.TextTertiary,
            Margin = new Thickness(0, 10, 0, 0),
            IsVisible = false
        };
        content.Add(_hint);

        _markdown = new MarkdownView();
        _bodyCard = new Border
        {
            Background = theme.Surface,
            CornerRadius = 12,
            Padding = new Thickness(20),
            Margin = new Thickness(0, 12, 0, 0),
            Child = _markdown,
            IsVisible = false
        };
        content.Add(_bodyCard);

        _gallery = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalSpacing = 12,
            VerticalSpacing = 12,
            Margin = new Thickness(0, 12, 0, 0),
            IsVisible = false
        };
        content.Add(_gallery);

        _galleryEmpty = new TextBlock("这个项目还没有上传图库截图", 13)
        {
            Foreground = theme.TextSecondary,
            Margin = new Thickness(0, 16, 0, 0),
            IsVisible = false
        };
        content.Add(_galleryEmpty);

        _status = new TextBlock("正在加载资源详情…", 13)
        {
            Foreground = theme.TextSecondary,
            HorizontalAlignment = HAlign.Center,
            Margin = new Thickness(0, 90, 0, 0)
        };
        content.Add(_status);

        _retry = new Button("重试", ButtonKind.Standard, OnRetryClick)
        {
            HorizontalAlignment = HAlign.Center,
            Margin = new Thickness(0, 12, 0, 0),
            IsVisible = false
        };
        content.Add(_retry);

        var scroll = new ScrollViewer { Child = content, Step = 72, Margin = new Thickness(0, 8, 0, 0) };
        Grid.SetRow(scroll, 1);
        root.Add(scroll);

        Root = root;
    }

    // ==================== 入口 ====================

    /// <summary>由资源列表 / 发现页调用：打开某个项目的概览。</summary>
    public async Task LoadForProject(string projectId, string? projectType = null, string? source = null)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            return;

        var serial = ++_requestSerial;
        _projectId = projectId;
        _projectType = string.IsNullOrWhiteSpace(projectType) ? ModrinthSearchService.TypeMod : projectType!;
        _source = source ?? string.Empty;
        _detail = null;
        _author = string.Empty;
        _hintWanted = false;
        TranslationDone = false;
        LoadState = 0;
        ShowLoading();

        // CurseForge 条目没有统一的公开详情接口，直接把用户送到文件列表
        if (string.Equals(_source, CurseForgeSource, StringComparison.OrdinalIgnoreCase))
        {
            AppServices.Shell?.ShowModDetail(projectId, _projectType, _source);
            return;
        }

        try
        {
            var detail = await ModrinthApi.GetProjectDetailAsync(projectId);
            if (serial != _requestSerial)
                return;

            if (detail is null)
            {
                ShowError("没有找到这个资源，它可能已被作者下架或设为私有。");
                return;
            }

            _detail = detail;
            ApplyDetail(detail);
            LoadState = 1;

            // 作者与翻译互不依赖，各自后台补齐；失败都只是"少一行信息 / 显示原文"
            _ = FillAuthorAsync(detail, serial);
            _ = FillTranslationAsync(detail, serial);
        }
        catch (Exception ex)
        {
            if (serial != _requestSerial)
                return;

            Serilog.Log.Warning(ex, "加载资源概览失败：{Id}", projectId);
            ShowError("加载失败：" + ModrinthSearchService.DescribeError(ex));
        }
    }

    private void OnRetryClick() => _ = LoadForProject(_projectId, _projectType, _source);

    private void ShowLoading()
    {
        LoadState = 0;
        _bannerHost.IsVisible = false;
        _tabsRow.IsVisible = false;
        _hint.IsVisible = false;
        _bodyCard.IsVisible = false;
        _gallery.IsVisible = false;
        _galleryEmpty.IsVisible = false;
        _status.Text = "正在加载资源详情…";
        _status.IsVisible = true;
        _retry.IsVisible = false;
    }

    private void ShowError(string message)
    {
        LoadState = 2;
        _bannerHost.IsVisible = false;
        _tabsRow.IsVisible = false;
        _hint.IsVisible = false;
        _bodyCard.IsVisible = false;
        _gallery.IsVisible = false;
        _galleryEmpty.IsVisible = false;
        _status.Text = message;
        _status.IsVisible = true;
        _retry.IsVisible = true;
    }

    private void ApplyDetail(ModrinthApi.ProjectDetail detail)
    {
        _banner.SetData(detail.Title, BuildMeta(string.Empty), detail.CoverUrl, detail.IconUrl);
        _bannerHost.IsVisible = true;
        _tabsRow.IsVisible = true;

        _tabs.SelectedIndex = 0;
        _tabs.SetLabels("简介", detail.Gallery.Count > 0 ? $"图库 {detail.Gallery.Count}" : "图库");

        _markdown.Text = detail.Body ?? string.Empty;

        _gallery.Clear();
        foreach (var image in detail.Gallery)
        {
            if (string.IsNullOrWhiteSpace(image.Url))
                continue;

            var caption = string.IsNullOrWhiteSpace(image.Title) ? image.Description : image.Title;
            var tile = new GalleryTile(image.Url, caption ?? string.Empty);
            tile.Opened += ShellActions.OpenUrl;
            _gallery.Add(tile);
        }

        _status.IsVisible = false;
        _retry.IsVisible = false;
        _hintWanted = false;

        OnTabChanged(_tabs.SelectedIndex);
    }

    private string BuildMeta(string author)
    {
        var count = _detail is null ? "0" : DiscoverItem.FormatCount(_detail.Downloads);
        var downloads = string.Format(TextTranslate.Apply("{0}次下载"), count);
        return string.IsNullOrWhiteSpace(author) ? downloads : $"{author} · {downloads}";
    }

    private async Task FillAuthorAsync(ModrinthApi.ProjectDetail detail, int serial)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(detail.TeamId))
                return;

            var names = await ModrinthApi.GetTeamMemberNamesAsync(detail.TeamId);
            if (serial != _requestSerial || !ReferenceEquals(_detail, detail) || names.Count == 0)
                return;

            _author = string.Join(", ", names.Take(3));
            _banner.SetMeta(BuildMeta(_author));
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "加载资源作者失败");
        }
    }

    private async Task FillTranslationAsync(ModrinthApi.ProjectDetail detail, int serial)
    {
        var body = detail.Body ?? string.Empty;
        if (!TranslateService.LooksEnglish(body))
        {
            TranslationDone = true;
            return;
        }

        _hintWanted = true;
        _hint.Text = "正在翻译简介…";
        _hint.IsVisible = _tabs.SelectedIndex == 0;

        try
        {
            var translated = await TranslateService.TranslateMarkdownAsync(body);
            if (serial != _requestSerial || !ReferenceEquals(_detail, detail))
                return;

            if (string.IsNullOrWhiteSpace(translated))
            {
                _hintWanted = false;
                _hint.IsVisible = false;
            }
            else
            {
                _markdown.Text = translated;
                _hint.Text = "简介由机器翻译，可能存在偏差";
                _hintWanted = true;
                _hint.IsVisible = _tabs.SelectedIndex == 0;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "翻译资源简介失败");
            if (serial == _requestSerial)
            {
                _hintWanted = false;
                _hint.IsVisible = false;
            }
        }
        finally
        {
            if (serial == _requestSerial)
                TranslationDone = true;
        }
    }

    private void OnTabChanged(int index)
    {
        if (_detail is null)
            return;

        var showBody = index == 0;
        _bodyCard.IsVisible = showBody;
        _hint.IsVisible = showBody && _hintWanted;
        _gallery.IsVisible = !showBody && _gallery.Count > 0;
        _galleryEmpty.IsVisible = !showBody && _gallery.Count == 0;
    }

    // ==================== 操作 ====================

    private void OnBack()
    {
        if (AppServices.Shell is { } shell)
            _ = shell.GoBack();
    }

    private void OnFavorite()
    {
        _favButton.Active = !_favButton.Active;
        AppServices.Notifications?.Show(_favButton.Active ? "已收藏" : "已取消收藏");
    }

    private void OnShare()
    {
        var url = ModrinthUrl();
        if (url.Length == 0)
            return;

        if (ShellActions.SetClipboard(url))
            AppServices.Notifications?.Show("链接已复制到剪贴板");
    }

    private void OnOpenModrinth()
    {
        var url = ModrinthUrl();
        if (url.Length > 0)
            ShellActions.OpenUrl(url);
    }

    private void OnDownload()
    {
        if (_detail is null)
            return;

        AppServices.Shell?.ShowModDetail(_detail.Id, _projectType, "Modrinth");
    }

    private string ModrinthUrl()
    {
        if (_detail is null || string.IsNullOrWhiteSpace(_detail.Slug))
            return string.Empty;

        var route = _projectType switch
        {
            ModrinthSearchService.TypeModpack => "modpack",
            ModrinthSearchService.TypeResourcePack => "resourcepack",
            ModrinthSearchService.TypeShader => "shader",
            ModrinthSearchService.TypeDatapack => "datapack",
            _ => "mod",
        };

        return $"https://modrinth.com/{route}/{_detail.Slug}";
    }
}
