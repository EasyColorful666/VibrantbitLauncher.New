using System.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using VibrantbitLauncher.Localization;
using VibrantbitLauncher.ViewModels.Pages;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 安装页：整页三步向导「游戏版本 → 加载器与版本 → 安装预览」。
///
/// <para>
/// 第一步（游戏版本）是从下载页带进来的，进来时已完成；当前停在第二步：
/// 左边是版本信息 + 五张加载器卡片（Forge / NeoForge / Fabric / Quilt / 原版，单选），
/// 右边是说明卡与加载器版本列表。点「下一步」进入安装预览：汇总要装的内容，
/// 下方是下载进度（进度条 / 百分比 / 当前步骤 / 速度），右下角「开始安装」。
/// </para>
///
/// <para>
/// 安装是后台任务，离开页面不会中断；回到这个版本（或从任务中心点「详情」）时
/// 如果那次安装还在跑，会直接落到预览步显示实时进度。
/// </para>
/// </summary>
public sealed class InstallPage : ShellPage
{
    private enum Loader
    {
        Vanilla,
        Forge,
        Fabric,
        Neoforge,
        Quilt
    }

    private const int StepGame = 0;      // 已完成的「游戏版本」步，只用于步骤条的状态
    private const int StepLoader = 1;    // 加载器与版本
    private const int StepPreview = 2;   // 安装预览 + 下载进度

    private const string BackChevron = "M15 5 L8 12 L15 19";

    private static readonly Loader[] LoaderChoices = { Loader.Forge, Loader.Neoforge, Loader.Fabric, Loader.Quilt };
    private static readonly List<string> NoVersions = new();

    private InstallPageViewModel? _vm;

    private int _step = StepLoader;
    private Loader _loader = Loader.Vanilla;
    private string _version = string.Empty;

    /// <summary>正在把页面状态写回 VM：期间 VM 冒出来的属性变化不再反推回来，避免自己兜圈。</summary>
    private bool _syncing;

    /// <summary>截图自检（VBL_INSTALL_FAKE=1）：用假数据展示，不发起在线查询。</summary>
    private bool _probeFake;

    // ===== 页头 / 步骤条 / 内容 =====
    private PageHeader _header = null!;
    private InstallStepBar _stepBar = null!;
    private Grid _contentHost = null!;
    private readonly RevealFx _reveal = new();
    private Element _loaderView = null!;
    private Element _previewView = null!;
    private Element _emptyView = null!;

    // ===== 加载器与版本步 =====
    private readonly Dictionary<Loader, LoaderCard> _cards = new();
    private TextBlock _versionValue = null!;
    private TextBlock _folderText = null!;
    private Button _refreshButton = null!;
    private ListView _versionList = null!;
    private TextBlock _versionCount = null!;
    private TextBlock _versionHint = null!;

    // ===== 安装预览 / 进度步 =====
    private TextBlock _pvTitle = null!;
    private TextBlock _pvLoaderLine = null!;
    private TextBlock _pvFolderLine = null!;
    private TextBlock _pvBadge = null!;
    private TextBlock _dtVersion = null!;
    private TextBlock _dtLoader = null!;
    private TextBlock _dtLoaderVersion = null!;
    private TextBlock _dtFolder = null!;
    private ProgressBar _progress = null!;
    private TextBlock _pvPercent = null!;
    private TextBlock _pvStatus = null!;
    private TextBlock _stepText = null!;
    private TextBlock _speedText = null!;

    // ===== 底栏 =====
    private TextBlock _footerSummary = null!;
    private Button _backButton = null!;
    private Button _nextButton = null!;

    public InstallPage()
    {
        var theme = Theme.Current;

        var root = new Grid("Auto,Auto,*,Auto", "*")
        {
            Margin = theme.PagePadding
        };
        Root = root;

        // ===== 页头 =====
        _header = new PageHeader(Localize.T("安装版本"));

        var backTop = new Button(Localize.T("返回"), ButtonKind.Subtle)
        {
            IconData = BackChevron,
            IconSize = 14,
            FontSize = 13,
            Padding = new Thickness(10, 7)
        };
        backTop.Click += OnBack;

        var headerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VAlign.Center
        };
        headerActions.Add(backTop);
        _header.Actions = headerActions;

        Grid.SetRow(_header, 0);
        root.Add(_header);

        // ===== 步骤条 =====
        _stepBar = new InstallStepBar(new[]
        {
            Localize.T("游戏版本"),
            Localize.T("加载器与版本"),
            Localize.T("安装预览")
        })
        {
            Margin = new Thickness(0, 14, 0, 0),
            HorizontalAlignment = HAlign.Left,
            VerticalAlignment = VAlign.Center
        };
        _stepBar.StepSelected += OnStepBarClicked;
        Grid.SetRow(_stepBar, 1);
        root.Add(_stepBar);

        // ===== 内容区 =====
        _contentHost = new Grid
        {
            Margin = new Thickness(0, 18, 0, 0)
        };
        Grid.SetRow(_contentHost, 2);
        root.Add(_contentHost);

        _emptyView = BuildEmptyView(theme);
        _loaderView = BuildLoaderStep(theme);
        _previewView = BuildPreviewStep(theme);
        _contentHost.Add(_emptyView);
        _contentHost.Add(_loaderView);
        _contentHost.Add(_previewView);

        // ===== 底栏：分隔线 + 摘要 + 上一步 / 下一步 =====
        var footer = new Grid("Auto,Auto", "*,Auto")
        {
            Margin = new Thickness(0, 14, 0, 0),
            RowSpacing = 12
        };

        var rule = new Border { Height = 1, Background = theme.Hairline };
        Grid.SetRow(rule, 0);
        Grid.SetColumnSpan(rule, 2);
        footer.Add(rule);

        _footerSummary = new TextBlock(string.Empty, 12)
        {
            Foreground = theme.TextSecondary,
            VerticalAlignment = VAlign.Center,
            Ellipsis = true
        };
        Grid.SetRow(_footerSummary, 1);
        Grid.SetColumn(_footerSummary, 0);
        footer.Add(_footerSummary);

        _backButton = new Button(Localize.T("上一步"), ButtonKind.Standard)
        {
            IconData = BackChevron,
            IconSize = 15,
            FontSize = 14,
            Padding = new Thickness(16, 9),
            MinWidth = 104,
            HorizontalAlignment = HAlign.Right
        };
        _backButton.Click += OnBackStep;

        _nextButton = new Button(Localize.T("下一步"), ButtonKind.Primary)
        {
            IconData = IconPaths.ArrowRight,
            IconSize = 15,
            FontSize = 14,
            Bold = true,
            Padding = new Thickness(20, 9),
            MinWidth = 120,
            HorizontalAlignment = HAlign.Right
        };
        _nextButton.Click += OnNextStep;

        var footerButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HAlign.Right
        };
        footerButtons.Add(_backButton);
        footerButtons.Add(_nextButton);

        Grid.SetRow(footerButtons, 1);
        Grid.SetColumn(footerButtons, 1);
        footer.Add(footerButtons);

        Grid.SetRow(footer, 3);
        root.Add(footer);

        _reveal.HitTestMode = HitTestMode.None;
        root.Add(_reveal);

        ApplyProbe();

        SyncChrome();

        WeakReferenceMessenger.Default.Register<string, string>(this, "McVersion", (_, message) => SetVersion(message));
    }

    public override void OnShown()
    {
        // 消息在页面构造后立刻发来；这里兜一次「已经指定过版本但没有 VM」的情况
        if (_vm is null && !string.IsNullOrEmpty(ShellPickedVersion))
            SetVersion(ShellPickedVersion);
    }

    /// <summary>外壳在切页前记下的目标版本（供 OnShown 兜底）。</summary>
    public static string ShellPickedVersion { get; set; } = string.Empty;

    // ===== 两个步骤页面的搭建 =====

    private Element BuildLoaderStep(Theme theme)
    {
        var grid = new Grid("*", "*,300") { ColumnSpacing = 20 };

        // ---------- 左栏：版本信息 + 加载器选择 ----------
        var leftStack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 12
        };

        // 版本信息卡：图标 + 版本号 + 安装目录
        var infoIcon = new Border(new IconView { IconData = IconPaths.Cube, Size = 22, Foreground = theme.Accent }, 0, 11)
        {
            Width = 44,
            Height = 44,
            Background = theme.Accent.Fade(0.10),
            VerticalAlignment = VAlign.Center
        };

        _versionValue = new TextBlock("—", 20, bold: true)
        {
            Foreground = theme.TextPrimary,
            Ellipsis = true
        };
        _folderText = new TextBlock(string.Empty, 12)
        {
            Foreground = theme.TextSecondary,
            Ellipsis = true
        };

        var infoText = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 2,
            Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VAlign.Center
        };
        infoText.Add(new TextBlock(Localize.T("游戏版本"), 12) { Foreground = theme.TextSecondary });
        infoText.Add(_versionValue);
        infoText.Add(_folderText);

        var infoGrid = new Grid("Auto", "Auto,*");
        infoGrid.Add(infoIcon);
        Grid.SetColumn(infoText, 1);
        infoGrid.Add(infoText);

        leftStack.Add(new Border(infoGrid, 0, theme.RadiusM)
        {
            Padding = new Thickness(16, 12),
            Background = theme.Surface,
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1)
        });

        // 区块标题：模组加载器 + 刷新图标按钮
        _refreshButton = new Button(string.Empty, ButtonKind.Subtle)
        {
            IconData = IconPaths.Refresh,
            IconSize = 15,
            Padding = new Thickness(8, 6),
            HorizontalAlignment = HAlign.Right,
            VerticalAlignment = VAlign.Center,
            ToolTip = Localize.T("刷新加载器版本")
        };
        _refreshButton.Click += () => _vm?.RefreshCommand.Execute(null);

        var sectionLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VAlign.Center
        };
        sectionLeft.Add(new TextBlock(Localize.T("模组加载器"), 15, bold: true)
        {
            Foreground = theme.TextPrimary,
            VerticalAlignment = VAlign.Center
        });
        sectionLeft.Add(new TextBlock(Localize.T("单选，也可以不装"), 12)
        {
            Foreground = theme.TextSecondary,
            VerticalAlignment = VAlign.Center
        });

        var sectionHeader = new Grid("Auto", "*,Auto");
        sectionHeader.Add(sectionLeft);
        Grid.SetColumn(_refreshButton, 1);
        sectionHeader.Add(_refreshButton);
        leftStack.Add(sectionHeader);

        // 2×2 加载器卡片
        var cardGrid = new Grid("Auto,Auto", "*,*")
        {
            RowSpacing = 10,
            ColumnSpacing = 10
        };
        AddCard(cardGrid, Loader.Forge, "Forge", Localize.T("经典，历史悠久的加载器"), IconPaths.Box, 0, 0, "Assets/Loaders/forge.png");
        AddCard(cardGrid, Loader.Neoforge, "NeoForge", Localize.T("1.20.2 之后的新选择"), IconPaths.Cube, 0, 1, "Assets/Loaders/neoforge.png");
        AddCard(cardGrid, Loader.Fabric, "Fabric", Localize.T("轻量、更新快"), IconPaths.Fabric, 1, 0, "Assets/Loaders/fabric.png");
        AddCard(cardGrid, Loader.Quilt, "Quilt", Localize.T("支持它的模组较少"), IconPaths.ModAdd, 1, 1, "Assets/Loaders/quilt.png");
        leftStack.Add(cardGrid);

        // 不装加载器（原版）
        var vanilla = new LoaderCard(Localize.T("不装加载器（原版）"), Localize.T("只安装原版游戏，不装任何模组加载器"), IconPaths.Layers)
        {
            Height = 58
        };
        vanilla.Click += () => ChooseLoader(Loader.Vanilla);
        _cards[Loader.Vanilla] = vanilla;
        leftStack.Add(vanilla);

        var leftScroll = new ScrollViewer
        {
            Child = leftStack
        };
        Grid.SetColumn(leftScroll, 0);
        grid.Add(leftScroll);

        // ---------- 右栏：说明卡 + 加载器版本列表 ----------
        var explainStack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 6
        };
        explainStack.Add(new TextBlock(Localize.T("如何选择模组加载器"), 14, bold: true)
        {
            Foreground = theme.TextPrimary
        });
        explainStack.Add(new TextBlock(Localize.T("要装模组就选对应的加载器：整合包和模组页面会标注它需要哪种加载器。只玩原版可以不装，之后也能再装。"), 12)
        {
            Foreground = theme.TextSecondary,
            Wrap = TextWrap.Wrap
        });
        explainStack.Add(new TextBlock(Localize.T("加载器版本通常选列表最上面的最新版。"), 12)
        {
            Foreground = theme.TextTertiary,
            Wrap = TextWrap.Wrap
        });
        var explainCard = new Border(explainStack, 0, theme.RadiusM)
        {
            Padding = new Thickness(16, 14),
            Background = theme.CanvasSubtle,
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1)
        };

        // 版本列表卡：标题 + 计数，下面是列表 / 空状态提示
        _versionCount = new TextBlock(string.Empty, 12)
        {
            Foreground = theme.TextSecondary,
            VerticalAlignment = VAlign.Center,
            HorizontalAlignment = HAlign.Right,
            Ellipsis = true
        };

        var versionHeader = new Grid("Auto", "*,Auto");
        versionHeader.Add(new TextBlock(Localize.T("加载器版本"), 14, bold: true)
        {
            Foreground = theme.TextPrimary,
            VerticalAlignment = VAlign.Center
        });
        Grid.SetColumn(_versionCount, 1);
        versionHeader.Add(_versionCount);

        _versionList = new ListView
        {
            ItemHeight = 32,
            Spacing = 2,
            Padding = new Thickness(10, 0, 2, 0),
            ShowScrollBar = true,
            Step = 64
        };
        _versionList.ItemFactory = BuildVersionRow;
        _versionList.SelectionChanged += OnVersionPicked;

        _versionHint = new TextBlock(string.Empty, 12)
        {
            Foreground = theme.TextSecondary,
            Wrap = TextWrap.Wrap,
            Align = TextAlignment.Center,
            HorizontalAlignment = HAlign.Center,
            VerticalAlignment = VAlign.Center,
            MaxWidth = 230,
            IsVisible = false
        };

        var versionBody = new Grid("*", "*");
        versionBody.Add(_versionList);
        versionBody.Add(_versionHint);

        var versionInner = new Grid("Auto,*", "*") { RowSpacing = 8 };
        versionInner.Add(versionHeader);
        Grid.SetRow(versionBody, 1);
        versionInner.Add(versionBody);

        var versionCard = new Border(versionInner, 0, theme.RadiusM)
        {
            Padding = new Thickness(14, 12),
            Background = theme.Surface,
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1)
        };

        var rightGrid = new Grid("Auto,*", "*") { RowSpacing = 12 };
        rightGrid.Add(explainCard);
        Grid.SetRow(versionCard, 1);
        rightGrid.Add(versionCard);

        Grid.SetColumn(rightGrid, 1);
        grid.Add(rightGrid);

        return grid;
    }

    private void AddCard(Grid host, Loader loader, string title, string subtitle, string icon, int row, int column, string? logoPath = null)
    {
        var card = new LoaderCard(title, subtitle, icon, logoPath) { Height = 72 };
        card.Click += () => ChooseLoader(loader);
        _cards[loader] = card;
        Grid.SetRow(card, row);
        Grid.SetColumn(card, column);
        host.Add(card);
    }

    private Element BuildPreviewStep(Theme theme)
    {
        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 12,
            Width = 620,
            HorizontalAlignment = HAlign.Center
        };

        stack.Add(new TextBlock(Localize.T("安装预览"), theme.FontTitle, bold: true)
        {
            Foreground = theme.TextPrimary
        });
        stack.Add(new TextBlock(Localize.T("确认要安装的内容，然后点击右下角开始安装。"), 13)
        {
            Foreground = theme.TextSecondary,
            Wrap = TextWrap.Wrap
        });

        // 预览卡：图标 + 版本 + 摘要行 + 加载器标签
        var tile = new Border(new IconView { IconData = IconPaths.Cube, Size = 26, Foreground = theme.Accent }, 0, 12)
        {
            Width = 52,
            Height = 52,
            Background = theme.Accent.Fade(0.10),
            VerticalAlignment = VAlign.Center
        };

        _pvTitle = new TextBlock("Minecraft", 18, bold: true)
        {
            Foreground = theme.TextPrimary,
            Ellipsis = true
        };
        _pvLoaderLine = new TextBlock(string.Empty, 12)
        {
            Foreground = theme.TextSecondary,
            Ellipsis = true
        };
        _pvFolderLine = new TextBlock(string.Empty, 12)
        {
            Foreground = theme.TextTertiary,
            Ellipsis = true
        };

        var pvText = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 2,
            Margin = new Thickness(14, 0, 12, 0),
            VerticalAlignment = VAlign.Center
        };
        pvText.Add(_pvTitle);
        pvText.Add(_pvLoaderLine);
        pvText.Add(_pvFolderLine);

        _pvBadge = new TextBlock(string.Empty, 12)
        {
            Foreground = theme.Accent,
            VerticalAlignment = VAlign.Center
        };
        var badgePill = new Border(_pvBadge, 0, theme.RadiusPill)
        {
            Padding = new Thickness(10, 3),
            Background = theme.AccentSubtle,
            VerticalAlignment = VAlign.Center,
            HorizontalAlignment = HAlign.Right
        };

        var pvGrid = new Grid("Auto", "Auto,*,Auto");
        pvGrid.Add(tile);
        Grid.SetColumn(pvText, 1);
        pvGrid.Add(pvText);
        Grid.SetColumn(badgePill, 2);
        pvGrid.Add(badgePill);

        stack.Add(new Border(pvGrid, 0, theme.RadiusM)
        {
            Padding = new Thickness(18, 16),
            Background = theme.Surface,
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1)
        });

        // 明细卡：四行「标签 → 值」
        _dtVersion = DetailValue(theme);
        _dtLoader = DetailValue(theme);
        _dtLoaderVersion = DetailValue(theme);
        _dtFolder = DetailValue(theme);
        _dtFolder.Wrap = TextWrap.Wrap;

        var details = new Grid("Auto,Auto,Auto,Auto", "88,*") { RowSpacing = 9 };
        AddDetailRow(details, theme, 0, Localize.T("游戏版本"), _dtVersion);
        AddDetailRow(details, theme, 1, Localize.T("模组加载器"), _dtLoader);
        AddDetailRow(details, theme, 2, Localize.T("加载器版本"), _dtLoaderVersion);
        AddDetailRow(details, theme, 3, Localize.T("安装目录"), _dtFolder);

        stack.Add(new Border(details, 0, theme.RadiusM)
        {
            Padding = new Thickness(18, 14),
            Background = theme.Surface,
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1)
        });

        // 下载进度卡：状态 + 百分比 / 进度条 / 当前步骤 + 速度
        _pvStatus = new TextBlock(string.Empty, 14, bold: true)
        {
            Foreground = theme.TextPrimary,
            VerticalAlignment = VAlign.Center
        };
        _pvPercent = new TextBlock("0%", 14, bold: true)
        {
            Foreground = theme.Accent,
            VerticalAlignment = VAlign.Center,
            HorizontalAlignment = HAlign.Right
        };

        var progressTop = new Grid("Auto", "*,Auto");
        progressTop.Add(_pvStatus);
        Grid.SetColumn(_pvPercent, 1);
        progressTop.Add(_pvPercent);

        _progress = new ProgressBar
        {
            Height = 8,
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            CornerRadius = 4,
            Foreground = theme.Accent
        };

        _stepText = new TextBlock(string.Empty, 12)
        {
            Foreground = theme.TextSecondary,
            Wrap = TextWrap.Wrap,
            VerticalAlignment = VAlign.Center
        };
        _speedText = new TextBlock(string.Empty, 12)
        {
            Foreground = theme.TextSecondary,
            VerticalAlignment = VAlign.Center,
            HorizontalAlignment = HAlign.Right,
            Margin = new Thickness(10, 0, 0, 0)
        };

        var progressBottom = new Grid("Auto", "*,Auto");
        progressBottom.Add(_stepText);
        Grid.SetColumn(_speedText, 1);
        progressBottom.Add(_speedText);

        var progressInner = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 8
        };
        progressInner.Add(progressTop);
        progressInner.Add(_progress);
        progressInner.Add(progressBottom);

        stack.Add(new Border(progressInner, 0, theme.RadiusM)
        {
            Padding = new Thickness(16, 14),
            Background = theme.Surface,
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1)
        });

        return new ScrollViewer { Child = stack };
    }

    private static TextBlock DetailValue(Theme theme) => new("—", 13)
    {
        Foreground = theme.TextPrimary,
        VerticalAlignment = VAlign.Center
    };

    private static void AddDetailRow(Grid grid, Theme theme, int row, string label, TextBlock value)
    {
        var caption = new TextBlock(label, 12)
        {
            Foreground = theme.TextSecondary,
            VerticalAlignment = VAlign.Center
        };
        Grid.SetRow(caption, row);
        Grid.SetColumn(caption, 0);
        grid.Add(caption);

        Grid.SetRow(value, row);
        Grid.SetColumn(value, 1);
        grid.Add(value);
    }

    private Element BuildEmptyView(Theme theme)
    {
        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 8,
            HorizontalAlignment = HAlign.Center,
            VerticalAlignment = VAlign.Center,
            MaxWidth = 420
        };
        stack.Add(new IconView
        {
            IconData = IconPaths.Download,
            Size = 36,
            Foreground = theme.TextTertiary,
            HorizontalAlignment = HAlign.Center
        });
        stack.Add(new TextBlock(Localize.T("还没有选择要安装的版本"), 18, bold: true)
        {
            Foreground = theme.TextPrimary,
            Align = TextAlignment.Center
        });
        stack.Add(new TextBlock(Localize.T("从下载页挑一个版本并点击它，就会来到这个安装页。"), 13)
        {
            Foreground = theme.TextSecondary,
            Wrap = TextWrap.Wrap,
            Align = TextAlignment.Center
        });
        return stack;
    }

    private Element BuildVersionRow(object item, int index)
    {
        var theme = Theme.Current;
        var version = item as string ?? string.Empty;

        var row = new Grid("Auto", "*,Auto") { VerticalAlignment = VAlign.Center };
        row.Add(new TextBlock(version, 13)
        {
            VerticalAlignment = VAlign.Center,
            Foreground = theme.TextPrimary,
            Ellipsis = true
        });

        if (index == 0 && _versionList.Items.Count > 1)
        {
            var tag = new Border(new TextBlock(Localize.T("最新"), 11) { Foreground = theme.Accent }, 0, theme.RadiusPill)
            {
                Padding = new Thickness(7, 1),
                Background = theme.AccentSubtle,
                VerticalAlignment = VAlign.Center,
                HorizontalAlignment = HAlign.Right
            };
            Grid.SetColumn(tag, 1);
            row.Add(tag);
        }

        return row;
    }

    // ===== 版本切换 / 绑定 VM =====

    private async void SetVersion(string version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return;

        version = version.Trim();
        var vm = InstallPageViewModel.GetOrCreate(version, out var created);

        var switched = !ReferenceEquals(vm, _vm);
        if (switched)
        {
            if (_vm is not null)
                _vm.PropertyChanged -= OnVmPropertyChanged;

            _vm = vm;
            vm.PropertyChanged += OnVmPropertyChanged;
        }

        _version = version;
        ShellPickedVersion = version;

        if (switched)
        {
            // 新绑定的 VM 以它身上的选择为准：已经选了加载器的直接带上，否则从原版开始
            _loader = InferLoader(vm);

            // 正在装的版本（从任务中心点「详情」回来）直接落到预览步看进度
            _step = vm.IsInstalling ? StepPreview : StepLoader;
        }

        SyncAll();

        if (created && !_probeFake)
        {
            await vm.Load();
            if (ReferenceEquals(_vm, vm))
                SyncAll();

            AppServices.Notifications?.Show(Localize.Tf("正在准备安装版本 {0}", version), Localize.T("提示"));
        }
    }

    private static Loader InferLoader(InstallPageViewModel vm)
    {
        if (!string.IsNullOrEmpty(vm.SelectForgeVersion)) return Loader.Forge;
        if (!string.IsNullOrEmpty(vm.SelectFabricVersion)) return Loader.Fabric;
        if (!string.IsNullOrEmpty(vm.SelectNeoforgeVersion)) return Loader.Neoforge;
        if (!string.IsNullOrEmpty(vm.SelectQuiltVersion)) return Loader.Quilt;
        return Loader.Vanilla;
    }

    private static List<string> VersionsOf(InstallPageViewModel vm, Loader loader) => loader switch
    {
        Loader.Forge => vm.ForgeVersions,
        Loader.Fabric => vm.FabricVersions,
        Loader.Neoforge => vm.NeoforgeVersions,
        Loader.Quilt => vm.QuiltVersions,
        _ => NoVersions
    };

    private static string SelectionOf(InstallPageViewModel vm, Loader loader) => loader switch
    {
        Loader.Forge => vm.SelectForgeVersion,
        Loader.Fabric => vm.SelectFabricVersion,
        Loader.Neoforge => vm.SelectNeoforgeVersion,
        Loader.Quilt => vm.SelectQuiltVersion,
        _ => string.Empty
    };

    private static void SetSelection(InstallPageViewModel vm, Loader loader, string value)
    {
        switch (loader)
        {
            case Loader.Forge: vm.SelectForgeVersion = value; break;
            case Loader.Fabric: vm.SelectFabricVersion = value; break;
            case Loader.Neoforge: vm.SelectNeoforgeVersion = value; break;
            case Loader.Quilt: vm.SelectQuiltVersion = value; break;
        }
    }

    private static bool IsUsable(InstallPageViewModel vm, Loader loader) => loader switch
    {
        Loader.Forge => vm.ForgeAvailable && vm.ForgeVersions.Count > 0,
        Loader.Fabric => vm.FabricAvailable && vm.FabricVersions.Count > 0,
        Loader.Neoforge => vm.NeoforgeAvailable && vm.NeoforgeVersions.Count > 0,
        Loader.Quilt => vm.QuiltAvailable && vm.QuiltVersions.Count > 0,
        _ => true
    };

    private static string LoaderBrand(Loader loader) => loader switch
    {
        Loader.Forge => "Forge",
        Loader.Fabric => "Fabric",
        Loader.Neoforge => "NeoForge",
        Loader.Quilt => "Quilt",
        _ => string.Empty
    };

    /// <summary>
    /// 把页面的单选结果写回 VM：选中的加载器保留 / 补默认版本，其余三个清空。
    /// 同一实例只能装一个加载器，这里就是那条约束的唯一出口。
    /// </summary>
    private void SyncVmSelection(InstallPageViewModel vm, bool pickDefault)
    {
        _syncing = true;
        try
        {
            foreach (var loader in LoaderChoices)
            {
                var value = string.Empty;
                if (loader == _loader)
                {
                    var list = VersionsOf(vm, loader);
                    var current = SelectionOf(vm, loader);
                    value = current.Length > 0 && list.Contains(current)
                        ? current
                        : pickDefault && list.Count > 0 ? list[0] : string.Empty;
                }

                SetSelection(vm, loader, value);
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void ChooseLoader(Loader loader)
    {
        if (_vm is not { } vm || vm.IsInstalling || vm.IsLoadingVersions)
            return;

        if (loader == _loader)
            return;

        if (loader != Loader.Vanilla && !IsUsable(vm, loader))
            return;

        _loader = loader;
        SyncVmSelection(vm, pickDefault: true);
        SyncAll();
    }

    private void OnVersionPicked(int index)
    {
        if (_syncing || _vm is not { } vm || _loader == Loader.Vanilla)
            return;

        var list = VersionsOf(vm, _loader);
        var value = index >= 0 && index < list.Count ? list[index] : string.Empty;
        if (string.Equals(SelectionOf(vm, _loader), value, StringComparison.Ordinal))
            return;

        SetSelection(vm, _loader, value);
        SyncAll();
    }

    // ===== VM 变化 → 界面 =====

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 页面自己写回 VM 时引起的变化不用反推（SetProperty 是同步触发事件）
        if (_syncing && ReferenceEquals(sender, _vm))
            return;

        Ui.Post(() =>
        {
            if (!ReferenceEquals(sender, _vm))
                return;

            switch (e.PropertyName)
            {
                case nameof(InstallPageViewModel.InstallProgress):
                case nameof(InstallPageViewModel.InstallStep):
                case nameof(InstallPageViewModel.Speed):
                    SyncProgress();
                    break;

                default:
                    SyncAll();
                    break;
            }
        });
    }

    private void SyncAll()
    {
        if (_vm is not { } vm)
        {
            SyncChrome();
            return;
        }

        // 列表变了之后，原来选中的加载器可能已经不可用：收回到原版，别让页面挂着一个装不了的选项
        if (_loader != Loader.Vanilla && !vm.IsLoadingVersions && !IsUsable(vm, _loader))
        {
            _loader = Loader.Vanilla;
            SyncVmSelection(vm, pickDefault: false);
        }

        SyncCards(vm);
        SyncVersionPane(vm);
        SyncPreview(vm);
        SyncProgress();
        SyncChrome();
    }

    private void SyncCards(InstallPageViewModel vm)
    {
        var loading = vm.IsLoadingVersions;
        var busy = vm.IsInstalling;

        foreach (var (loader, card) in _cards)
        {
            var usable = IsUsable(vm, loader);
            card.Selected = loader == _loader;
            card.SetEnabled(!busy && !loading && usable);
            card.Badge = BadgeOf(vm, loader);
            card.ToolTip = usable || loader == Loader.Vanilla ? null
                : loading ? Localize.T("正在加载中…") : Localize.T("该版本暂无可用版本");
        }
    }

    private string BadgeOf(InstallPageViewModel vm, Loader loader)
    {
        if (loader == Loader.Vanilla)
            return string.Empty;

        if (vm.IsLoadingVersions)
            return Localize.T("加载中");

        var count = VersionsOf(vm, loader).Count;
        return count > 0
            ? Localize.Tf("{0} 个版本", count)
            : Localize.T("暂无可用");
    }

    private void SyncVersionPane(InstallPageViewModel vm)
    {
        if (_loader == Loader.Vanilla)
        {
            _versionCount.Text = Localize.T("无需选择");
            ShowVersionHint(Localize.T("已选择原版，不需要选择加载器版本"), showList: false);
            return;
        }

        if (vm.IsLoadingVersions)
        {
            _versionCount.Text = Localize.T("正在加载中…");
            ShowVersionHint(Localize.T("正在加载加载器版本…"), showList: false);
            return;
        }

        var list = VersionsOf(vm, _loader);
        if (!IsUsable(vm, _loader) || list.Count == 0)
        {
            _versionCount.Text = Localize.T("该版本暂无可用版本");
            ShowVersionHint(Localize.T("该版本暂无可用版本，换个加载器或直接安装原版"), showList: false);
            return;
        }

        _versionCount.Text = Localize.Tf("{0} 个版本", list.Count);
        ShowVersionHint(string.Empty, showList: true);
        FillList(_versionList, list, SelectionOf(vm, _loader), enabled: !vm.IsInstalling);
    }

    private void ShowVersionHint(string text, bool showList)
    {
        _versionHint.Text = text;
        _versionHint.IsVisible = !showList;
        _versionList.IsVisible = showList;
        if (showList)
            _versionList.IsEnabled = _vm is { IsInstalling: false };
    }

    private void FillList(ListView list, List<string> items, string selected, bool enabled)
    {
        list.IsEnabled = enabled;

        var index = string.IsNullOrEmpty(selected) ? -1 : items.IndexOf(selected);

        // 列表没变就不重建：每次属性变化都重建会把滚动位置打回去
        var same = list.Items.Count == items.Count;
        if (same)
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (!string.Equals(list.Items[i] as string, items[i], StringComparison.Ordinal))
                {
                    same = false;
                    break;
                }
            }
        }

        _syncing = true;
        try
        {
            if (!same)
            {
                list.Items.Clear();
                foreach (var item in items)
                    list.Items.Add(item);

                list.Refresh();
            }

            if (list.SelectedIndex != index)
                list.SelectedIndex = index;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SyncPreview(InstallPageViewModel vm)
    {
        var folder = SettingsService.ResolveMinecraftFolder();
        var loaderText = LoaderText(vm);

        _versionValue.Text = _version;
        _folderText.Text = Localize.Tf("安装目录：{0}", folder);

        _pvTitle.Text = $"Minecraft {_version}";
        _pvLoaderLine.Text = Localize.Tf("将安装：{0}", loaderText);
        _pvFolderLine.Text = Localize.Tf("安装目录：{0}", folder);
        _pvBadge.Text = _loader == Loader.Vanilla ? Localize.T("原版") : LoaderBrand(_loader);

        _dtVersion.Text = _version;
        _dtLoader.Text = _loader == Loader.Vanilla ? Localize.T("不装加载器（原版）") : LoaderBrand(_loader);

        var selected = SelectionOf(vm, _loader);
        _dtLoaderVersion.Text = selected.Length > 0 ? selected : "—";
        _dtFolder.Text = folder;
    }

    private string LoaderText(InstallPageViewModel vm)
    {
        if (_loader == Loader.Vanilla)
            return Localize.T("原版");

        var brand = LoaderBrand(_loader);
        var selected = SelectionOf(vm, _loader);
        return selected.Length > 0 ? $"{brand} {selected}" : brand;
    }

    private void SyncProgress()
    {
        if (_vm is not { } vm)
            return;

        var value = Math.Clamp(vm.InstallProgress, 0, 100);
        var installing = vm.IsInstalling;
        var finished = !installing && value >= 100;

        _progress.Value = value;
        _pvPercent.Text = $"{value}%";

        _pvStatus.Text = installing ? Localize.T("正在安装…")
            : finished ? Localize.T("安装完成")
            : value > 0 ? Localize.T("安装未完成")
            : Localize.T("准备就绪");

        if (installing)
        {
            _stepText.Text = string.IsNullOrEmpty(vm.InstallStep) ? Localize.T("准备中…") : vm.InstallStep;
            _speedText.Text = vm.Speed ?? string.Empty;
        }
        else
        {
            _stepText.Text = finished
                ? Localize.T("可以在启动页看到新安装的版本。")
                : value > 0
                    ? Localize.T("可以再次点击右下角重试安装。")
                    : Localize.T("点击右下角「开始安装」，下载与安装会自动完成。");
            _speedText.Text = string.Empty;
        }
    }

    // ===== 步骤切换 / 底栏状态 =====

    private void OnStepBarClicked(int index)
    {
        if (_vm is null || _vm.IsInstalling || index >= _step)
            return;

        // 点已完成的「游戏版本」= 回上一页重新挑版本
        if (index <= StepGame)
        {
            OnBack();
            return;
        }

        GoToStep(index, -1);
    }

    private void GoToStep(int target, int dir)
    {
        target = Math.Clamp(target, StepLoader, StepPreview);
        if (target == _step)
            return;

        _step = target;
        SyncChrome();

        if (_vm is not null)
            _reveal.Play(target == StepPreview ? _previewView : _loaderView, dir);
    }

    private void OnNextStep()
    {
        if (_vm is not { } vm)
            return;

        if (_step == StepPreview)
        {
            if (vm.CanInstall)
                vm.InstallCommand.Execute(null);
            return;
        }

        if (!CanProceed(vm))
            return;

        GoToStep(StepPreview, 1);
    }

    private void OnBackStep()
    {
        if (_step == StepPreview)
        {
            if (_vm is { IsInstalling: true })
                return;

            GoToStep(StepLoader, -1);
            return;
        }

        OnBack();
    }

    private bool CanProceed(InstallPageViewModel vm)
    {
        if (vm.IsInstalling)
            return false;

        if (_loader == Loader.Vanilla)
            return true;

        // 加载器版本还在拉：这时候「下一步」会把一个没有版本的加载器带进预览
        if (vm.IsLoadingVersions)
            return false;

        return IsUsable(vm, _loader) && !string.IsNullOrEmpty(SelectionOf(vm, _loader));
    }

    private string BuildSummary()
    {
        if (_vm is not { } vm || string.IsNullOrEmpty(_version))
            return string.Empty;

        return Localize.Tf("将安装 {0}（{1}）", _version, LoaderText(vm));
    }

    private void SyncChrome()
    {
        var vm = _vm;
        var hasVm = vm is not null;
        var installing = vm?.IsInstalling == true;

        _emptyView.IsVisible = !hasVm;
        _loaderView.IsVisible = hasVm && _step == StepLoader;
        _previewView.IsVisible = hasVm && _step == StepPreview;

        _stepBar.IsVisible = hasVm;
        _stepBar.Step = hasVm ? _step : StepGame;

        _refreshButton.IsEnabled = vm?.CanRefresh == true;
        _refreshButton.InvalidateRender();

        _footerSummary.Text = BuildSummary();
        _footerSummary.InvalidateMeasure();

        _backButton.IsEnabled = !(installing && _step == StepPreview);
        _backButton.InvalidateRender();

        if (_step == StepPreview && hasVm)
        {
            var value = Math.Clamp(vm!.InstallProgress, 0, 100);
            var finished = !installing && value >= 100;

            _nextButton.Text = installing ? Localize.T("正在安装…")
                : finished ? Localize.T("重新安装")
                : Localize.T("开始安装");
            _nextButton.IconData = IconPaths.Download;
            _nextButton.IsEnabled = vm.CanInstall;
        }
        else
        {
            _nextButton.Text = Localize.T("下一步");
            _nextButton.IconData = IconPaths.ArrowRight;
            _nextButton.IsEnabled = hasVm && CanProceed(vm!);
        }

        _nextButton.InvalidateMeasure();
        _nextButton.InvalidateRender();
    }

    // ===== 按钮 =====

    private void OnBack() => AppNavigation.GoBack();

    // ===== 截图自检 =====

    /// <summary>
    /// 离屏截图用：<c>VBL_INSTALL_VERSION=1.20.4</c> 指定版本，<c>VBL_INSTALL_FAKE=1</c> 喂假列表
    /// （不联网），<c>VBL_INSTALL_LOADER=fabric|forge|neoforge|vanilla</c> 预选加载器，
    /// <c>VBL_INSTALL_STEP=2</c> 停到预览步，<c>VBL_INSTALL_PROGRESS=57</c> + <c>VBL_INSTALL_INSTALLING=1</c>
    /// 看安装中的进度样式。
    /// </summary>
    private void ApplyProbe()
    {
        var version = Environment.GetEnvironmentVariable("VBL_INSTALL_VERSION");
        if (string.IsNullOrWhiteSpace(version))
            return;

        _probeFake = Environment.GetEnvironmentVariable("VBL_INSTALL_FAKE") == "1";
        if (_probeFake)
        {
            var vm = InstallPageViewModel.GetOrCreate(version, out _);
            vm.ForgeVersions = new List<string> { "47.2.0", "47.1.0", "47.0.1", "46.0.1" };
            vm.FabricVersions = new List<string> { "0.16.9", "0.16.8", "0.15.11" };
            vm.NeoforgeVersions = new List<string> { "21.1.72", "21.1.66" };
            vm.QuiltVersions = new List<string>();

            switch ((Environment.GetEnvironmentVariable("VBL_INSTALL_LOADER") ?? string.Empty).ToLowerInvariant())
            {
                case "forge": vm.SelectForgeVersion = "47.2.0"; break;
                case "fabric": vm.SelectFabricVersion = "0.16.9"; break;
                case "neoforge": vm.SelectNeoforgeVersion = "21.1.72"; break;
            }

            if (int.TryParse(Environment.GetEnvironmentVariable("VBL_INSTALL_PROGRESS"), out var progress))
            {
                vm.InstallProgress = progress;
                vm.InstallStep = "下载 libraries（32/84）";
                vm.Speed = "3.4 MB/s";
                if (Environment.GetEnvironmentVariable("VBL_INSTALL_INSTALLING") == "1")
                    vm.IsInstalling = true;
            }
        }

        SetVersion(version);

        if (int.TryParse(Environment.GetEnvironmentVariable("VBL_INSTALL_STEP"), out var step))
        {
            _step = Math.Clamp(step, StepLoader, StepPreview);
            SyncChrome();
        }
    }
}
