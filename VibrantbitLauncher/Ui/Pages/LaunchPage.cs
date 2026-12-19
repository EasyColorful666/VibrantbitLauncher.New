using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using MinecraftLaunch.Base.Models.Authentication;
using MinecraftLaunch.Base.Models.Game;
using MinecraftLaunch.Utilities;
using VibrantbitLauncher.Helpers;
using VibrantbitLauncher.Models;
using VibrantbitLauncher.Services;
using VibrantbitLauncher.ViewModels.Pages;
using VibrantbitLauncher.ViewModels.Windows;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 启动页：左侧选实例 + 启动，右侧当前实例与运行环境。
///
/// <para>
/// 版式、文案、入口都属于原版 <c>LaunchPage.axaml</c> 的直译。
/// 区别在于空状态：原版会把左栏整列收起、引导区铺满整页；
/// 那会让整页从两栏塌成一栏，卡片宽度、字号观感全变，切换版本时像换了个页面。
/// 这里空状态**保留同一套两栏骨架**，只把左栏「列表卡」那一块换成三个创建入口，
/// 右栏（身份 / 当前实例 / 运行环境）在两种状态下逐像素一致。
/// </para>
/// </summary>
public sealed class LaunchPage : ShellPage
{
    private readonly RunPageViewModel _vm = AppServices.Launch;

    /// <summary>快捷设置里 Java 下拉的数据源（下拉只吃字符串，索引回指真实条目）。</summary>
    private readonly ObservableCollection<JavaEntry> _quickJavas = new();

    private ListView _list = null!;
    private Grid _listHeader = null!;
    private Border _versionListCard = null!;
    private StackPanel _launchActions = null!;
    private Border _launchStage = null!;
    private StackPanel _emptyGuide = null!;
    private StackPanel _recentRow = null!;
    private StackPanel _recentHost = null!;
    private TextBlock _emptyTitle = null!;
    private TextBlock _emptyHint = null!;
    private TextBlock _stageVersion = null!;
    private TextBlock _stageVersionChip = null!;
    private TextBlock _quickJavaText = null!;
    private TextBlock _quickMcFolderText = null!;
    private ComboBox _quickJavaCombo = null!;
    private RadioButton _themeLight = null!;
    private RadioButton _themeDark = null!;
    private Border _avatarRing = null!;
    private Border _presenceDot = null!;
    private Button _addButton = null!;

    /// <summary>正在把配置回填到控件：此时控件事件不应反写配置。</summary>
    private bool _refreshing;

    /// <summary>左列表当前内容指纹（版本号用 | 拼起来）。变了才重建行。</summary>
    private string _versionFingerprint = string.Empty;

    public LaunchPage()
    {
        Load("Ui.Pages.LaunchPage.xaml", _vm);

        _list = Find<ListView>("launchList");
        _listHeader = Find<Grid>("listHeader");
        _versionListCard = Find<Border>("versionListCard");
        _launchActions = Find<StackPanel>("launchActions");
        _launchStage = Find<Border>("launchStage");
        _emptyGuide = Find<StackPanel>("emptyGuide");
        _recentRow = Find<StackPanel>("recentRow");
        _recentHost = Find<StackPanel>("recentHost");
        _emptyTitle = Find<TextBlock>("emptyTitle");
        _emptyHint = Find<TextBlock>("emptyHint");
        _stageVersion = Find<TextBlock>("stageVersion");
        _stageVersionChip = Find<TextBlock>("stageVersionChip");
        _quickJavaText = Find<TextBlock>("quickJavaText");
        _quickMcFolderText = Find<TextBlock>("quickMcFolderText");
        _quickJavaCombo = Find<ComboBox>("quickJavaCombo");
        _themeLight = Find<RadioButton>("quickThemeLight");
        _themeDark = Find<RadioButton>("quickThemeDark");
        _avatarRing = Find<Border>("avatarRing");
        _presenceDot = Find<Border>("presenceDot");
        _addButton = Find<Button>("addButton");

        _list.SelectionChanged += OnSelectionChanged;
        _quickJavaCombo.SelectionChanged += OnQuickJavaSelected;
        _themeLight.Changed += _ => OnThemeChanged(_themeLight);
        _themeDark.Changed += _ => OnThemeChanged(_themeDark);

        // 版本列表是异步扫盘填进去的：页面刚建好时集合必然还是空的，
        // 只在那时判一次「有没有版本」会把空状态一直挂在有版本的页面上。
        _vm.MinecraftVersions.CollectionChanged += OnVersionListChanged;
        _vm.PropertyChanged += OnViewModelChanged;
    }

    public override void OnShown()
    {
        _vm.LoadCommand.Execute(null);
        UpdateEmptyStates();
        RefreshQuickSettings();
    }

    public override void OnHidden()
    {
        // 页面每次切换都会重建，事件必须在这里摘掉，否则旧页面会被 VM 一直牵着
        // （VM 是单例，越积越多时每次扫盘都要更新一堆已经不在屏幕上的控件）。
        _vm.MinecraftVersions.CollectionChanged -= OnVersionListChanged;
        _vm.PropertyChanged -= OnViewModelChanged;
    }

    private void OnVersionListChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => UpdateEmptyStates();

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(RunPageViewModel.IsRefreshing):
            case nameof(RunPageViewModel.MinecraftVersions):
            case nameof(RunPageViewModel.ShowLaunchCard):
                UpdateEmptyStates();
                break;

            case nameof(RunPageViewModel.DetectedJavas):
                // Java 扫描是后台完成的：扫完要把结果补进快捷设置的下拉框
                RefreshQuickSettings();
                break;

            case nameof(RunPageViewModel.AccountAvatarPath):
            case nameof(RunPageViewModel.HasAccount):
                PaintIdentity();
                break;
        }
    }

    /// <summary>
    /// 在「有实例」与「一个都没有」之间切换。
    ///
    /// <para>
    /// <b>只换内容，不换版式</b>：两栏骨架（左列表 / 右舞台）、列宽、行跨、卡片内边距
    /// 在两种状态下完全一致，变的只有「左栏列表区里装什么」和舞台上的那一行版本号。
    /// 以前空状态会改写列宽并把右栏横跨两列，整页塌成单栏 —— 一眼看过去像另一个页面，
    /// 有版本和没版本之间来回切时跳得厉害。
    /// </para>
    /// </summary>
    private void UpdateEmptyStates()
    {
        SyncVersionList();

        var hasInstances = _vm.MinecraftVersions.Count > 0;

        // 列表卡与创建入口共用左栏同一块地方，同一时刻只露一个。
        _versionListCard.IsVisible = hasInstances;
        _emptyGuide.IsVisible = !hasInstances;

        // 左栏标题与操作条两种状态都在：位置固定，空状态只是按钮点了会提示"先选一个版本"。
        _listHeader.IsVisible = true;
        _launchActions.IsVisible = true;

        // 舞台只看用户的「显示游戏卡片」开关，不再因为没实例就整块消失 ——
        // 空状态里它显示「未安装 / 0 已安装」，跟装好之后是同一个框、同一个位置。
        _launchStage.IsVisible = _vm.ShowLaunchCard;

        SetHeaderSubtitle(hasInstances
            ? "左边挑一个实例，右边直接开始游戏。"
            : "先把一个游戏版本装进来。");

        if (!hasInstances)
        {
            var scanning = _vm.IsRefreshing;
            _emptyTitle.Text = scanning ? "正在扫描本地版本…" : "还没有可用的游戏版本";
            _emptyHint.IsVisible = !scanning;

            _stageVersion.Text = scanning ? "正在扫描…" : "未安装";
            _stageVersionChip.Text = "—";

            SyncRecent();
            return;
        }

        // 扫完盘先替用户选中第一个实例：右侧舞台不该停在「未选择实例」上。
        if (_list.SelectedIndex < 0)
            _list.SelectedIndex = 0;

        SyncRecent();
        UpdateStage();
    }

    private void SetHeaderSubtitle(string subtitle)
    {
        if (Root is Grid && Xaml.Find<PageHeader>(Root, "pageHeader") is { } header)
            header.Subtitle = subtitle;
    }

    /// <summary>
    /// 把扫到的实例同步进左侧列表。
    ///
    /// <para>
    /// <c>ListView.Items</c> 是普通集合，不会自己跟着 <c>ObservableCollection</c> 变。
    /// 之前只订阅了 <c>CollectionChanged</c> 去切空状态，忘了把数据塞进列表 ——
    /// 现象就是右侧写着「已安装 1」，左边一片空白。这里按内容指纹比对，真变了才重建，
    /// 免得每次扫盘都把滚动位置和选中项重置一遍。
    /// </para>
    /// </summary>
    private void SyncVersionList()
    {
        var fingerprint = string.Join('|', _vm.MinecraftVersions.Select(v => v.Version));
        if (fingerprint == _versionFingerprint && _list.Items.Count == _vm.MinecraftVersions.Count)
            return;

        var keepIndex = _list.SelectedIndex;
        _versionFingerprint = fingerprint;

        _list.Items.Clear();
        foreach (var version in _vm.MinecraftVersions)
            _list.Items.Add(version);

        _list.Refresh();

        if (keepIndex >= 0 && keepIndex < _list.Items.Count)
            _list.SelectedIndex = keepIndex;
    }

    private void SyncRecent()
    {
        _recentHost.Clear();

        foreach (var recent in _vm.RecentInstances)
        {
            var label = new TextBlock(recent.Id, 12) { Foreground = Theme.Current.TextSecondary };
            var chip = new Border(label, 8, 999)
            {
                Padding = new Thickness(8, 2),
                Background = Theme.Current.Sunken
            };

            var button = new Button { Content = chip, Kind = ButtonKind.Subtle, Padding = new Thickness(0) };
            button.ToolTip = recent.TimeText;

            var id = recent.Id;
            button.Click += () =>
            {
                var index = _vm.MinecraftVersions.ToList().FindIndex(v => v.Version == id);
                if (index >= 0)
                    _list.SelectedIndex = index;
            };

            _recentHost.Add(button);
        }

        // 按「真的加进去几个 chip」判断，而不是看 VM 说有没有最近记录：
        // 两者不一致时会留下一个孤零零的「最近」标签，右边空白 —— 比整行不显示更糟。
        _recentRow.IsVisible = _vm.ShowRecent && _recentHost.Children.Count > 0;
    }

    private void OnSelectionChanged(int index)
    {
        if (index < 0 || index >= _vm.MinecraftVersions.Count)
        {
            _vm.SelectedVersion = string.Empty;
            UpdateStage();
            return;
        }

        _vm.SelectedVersion = _vm.MinecraftVersions[index].Version;
        UpdateStage();
    }

    private void UpdateStage()
    {
        var version = SelectedVersion();
        var text = string.IsNullOrEmpty(version) ? "未选择实例" : version;
        var chip = string.IsNullOrEmpty(version) ? "—" : version;

        // 版本号变了才重播换装动效：同一个值反复刷新（扫盘、回填）不该闪一下
        if (_stageVersion.Text != text && AppServices.Shell is { } shell)
        {
            _stageVersion.Text = text;
            _stageVersionChip.Text = chip;
            shell.MotionFx.PlaySwap(_stageVersion);
            return;
        }

        _stageVersion.Text = text;
        _stageVersionChip.Text = chip;
    }

    private string? SelectedVersion()
        => _list.SelectedIndex >= 0 && _list.SelectedIndex < _vm.MinecraftVersions.Count
            ? _vm.MinecraftVersions[_list.SelectedIndex].Version
            : null;

    private LocalVersion? SelectedRow()
        => _list.SelectedIndex >= 0 && _list.SelectedIndex < _vm.MinecraftVersions.Count
            ? _vm.MinecraftVersions[_list.SelectedIndex]
            : null;

    //  ==================== 主操作  ====================

    private void OnRefresh() => _vm.LoadCommand.Execute(null);

    private void OnLaunchClick()
    {
        if (SelectedRow() is not { } version)
        {
            AppServices.Notifications?.Warning("请先选择一个版本", "提示");
            return;
        }

        version.RunCommand?.Execute(version.Version);
    }

    /// <summary>「版本设置」：带着版本号进版本管理页，直接展开这个实例。</summary>
    private void OnVersionSettingsClick()
    {
        if (SelectedRow() is not { } version)
        {
            AppServices.Notifications?.Warning("请先选择一个版本", "提示");
            return;
        }

        AppServices.Shell?.ShowVersions(version.Version);
    }

    private void OnToolsClick()
    {
        if (SelectedRow() is not { } version)
        {
            AppServices.Notifications?.Warning("请先选择一个版本", "提示");
            return;
        }

        AppServices.Shell?.ShowInstanceTools(version.Version);
    }

    /// <summary>
    /// 「添加」菜单：装模组 / 装整合包 / 配装码。
    /// 原来在列表底下排三行按钮，把左栏压得很满，也抢了列表的注意力。
    /// </summary>
    private void OnAddClick()
    {
        var menu = new Menu();

        menu.AddItem("装模组", () => _vm.OpenModDownloadCommand.Execute(null));
        menu.AddItem("装整合包", () => _vm.OpenModpackDownloadCommand.Execute(null));
        menu.AddSeparator();
        menu.AddItem("用配装码添加", OnLoadoutCodeClick);

        var popup = new Popup
        {
            Child = menu,
            Anchor = _addButton,
            Placement = Placement.Bottom,
            CornerRadius = 10
        };

        Application.Current?.ShowPopup(popup);
    }

    private void OnOpenDownloadClick() => AppNavigation.Navigate("downloadHub");

    private void OnAddModpackClick() => _vm.OpenModpackDownloadCommand.Execute(null);

    /// <summary>
    /// 「配装码」：粘贴一串分享码，从零装出一个完整实例。
    /// 这个入口不依赖任何已有实例 —— 刚拿到新电脑时恰恰最需要它。
    /// </summary>
    private void OnLoadoutCodeClick() => AppServices.Shell?.ShowLoadoutImport();

    //  ==================== Java 自动安装条  ====================

    private void OnCancelJavaSetup() => _vm.CancelJavaSetupCommand.Execute(null);

    private void OnDismissJavaSetup() => _vm.DismissJavaSetupCommand.Execute(null);

    private void OnOpenJavaDownload() => _vm.OpenJavaDownloadCommand.Execute(null);

    //  ==================== 快捷设置  ====================

    /// <summary>
    /// 把当前配置反映到右栏：游戏目录、Java（下拉 + 当前值）、亮暗主题。
    /// 回填期间用 <c>_refreshing</c> 掐断控件事件，否则写 IsChecked 会反过来再写一遍配置。
    /// </summary>
    private void RefreshQuickSettings()
    {
        _refreshing = true;
        try
        {
            _quickMcFolderText.Text = SettingsService.ResolveMinecraftFolder();

            _quickJavas.Clear();
            _quickJavaCombo.Items.Clear();

            if (_vm.DetectedJavas is { } detected)
            {
                foreach (var java in detected)
                {
                    _quickJavas.Add(java);
                    _quickJavaCombo.Items.Add(DescribeJava(java));
                }
            }

            // 用户手动指定的 Java 也要在下拉里出现，否则「当前值」对不上任何一项，
            // 下拉会显示空白，看起来像没设置。
            var custom = MainWindowViewModel.MainModel.JavaPath;
            if (!string.IsNullOrWhiteSpace(custom)
                && _quickJavas.All(j => !string.Equals(j.JavaPath, custom, StringComparison.OrdinalIgnoreCase)))
            {
                var manual = new JavaEntry { JavaPath = custom, JavaVersion = "（手动指定）", Is64bit = true };
                _quickJavas.Add(manual);
                _quickJavaCombo.Items.Add(DescribeJava(manual));
            }

            var index = string.IsNullOrWhiteSpace(custom)
                ? -1
                : _quickJavas.ToList().FindIndex(j =>
                    string.Equals(j.JavaPath, custom, StringComparison.OrdinalIgnoreCase));

            _quickJavaCombo.SelectedIndex = index;
            _quickJavaText.Text = string.IsNullOrWhiteSpace(custom)
                ? "未设置，启动时自动选择"
                : custom;

            var dark = string.Equals(SettingsService.Current.Theme, "Dark", StringComparison.OrdinalIgnoreCase);
            _themeDark.IsChecked = dark;
            _themeLight.IsChecked = !dark;
        }
        finally
        {
            _refreshing = false;
        }

        PaintIdentity();
    }

    private static string DescribeJava(JavaEntry java)
        => string.IsNullOrWhiteSpace(java.JavaVersion)
            ? java.JavaPath
            : $"{java.JavaVersion} · {java.JavaPath}";

    /// <summary>身份卡的圈与点：有账户才亮强调色，没账户退成一条灰线。</summary>
    private void PaintIdentity()
    {
        var theme = Theme.Current;
        var has = _vm.HasAccount;

        _avatarRing.BorderBrush = has ? theme.Accent : theme.Hairline;
        _presenceDot.Background = has ? theme.Accent : theme.TextTertiary;
    }

    private void OnQuickJavaSelected(int index)
    {
        if (_refreshing)
            return;

        if (index >= 0 && index < _quickJavas.Count && !string.IsNullOrWhiteSpace(_quickJavas[index].JavaPath))
            ApplyQuickJava(_quickJavas[index].JavaPath);
    }

    /// <summary>改游戏目录：写完立刻重扫版本列表，左侧马上反映新目录里的实例。</summary>
    private async void OnQuickMcFolderClick()
    {
        try
        {
            if (AppServices.FilePicker is not { } picker)
                return;

            var folder = await picker.PickFolderAsync("选择 Minecraft 文件夹");
            if (string.IsNullOrWhiteSpace(folder))
                return;

            SettingsService.SetMinecraftFolder(folder);
            SettingsService.Save();

            RefreshQuickSettings();
            _vm.LoadCommand.Execute(null);

            AppServices.Notifications?.Success("已切换到新的 Minecraft 文件夹", "快捷设置");
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "切换 Minecraft 文件夹失败");
            AppServices.Notifications?.Error("切换文件夹失败：" + FriendlyError.Describe(ex));
        }
    }

    /// <summary>手动挑一个 java.exe（可以是设置里没扫到的路径）。</summary>
    private async void OnQuickJavaBrowseClick()
    {
        try
        {
            if (AppServices.FilePicker is not { } picker)
                return;

            // Linux / macOS 的 java 没有扩展名，按 *.exe 过滤会把整个目录滤空。
            var path = OperatingSystem.IsWindows()
                ? await picker.PickFileAsync("选择 Java 可执行文件", "exe")
                : await picker.PickFileAsync("选择 Java 可执行文件");

            if (string.IsNullOrWhiteSpace(path))
                return;

            if (!JavaHelper.IsUsableJava(path))
            {
                AppServices.Notifications?.Warning(
                    "这个文件不是可用的 Java（没找到对应的 Java 运行时）", "快捷设置");
                return;
            }

            ApplyQuickJava(path);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "选择 Java 失败");
            AppServices.Notifications?.Error("选择 Java 失败：" + FriendlyError.Describe(ex));
        }
    }

    private void ApplyQuickJava(string path)
    {
        MainWindowViewModel.MainModel.JavaPath = path;
        SettingsService.Current.JavaPath = path;
        SettingsService.Save();

        RefreshQuickSettings();
        AppServices.Notifications?.Success($"已切换 Java：{path}", "快捷设置");
    }

    /// <summary>亮色 / 暗色切换，立即生效。</summary>
    private void OnThemeChanged(RadioButton source)
    {
        if (_refreshing || !source.IsChecked)
            return;

        var theme = ReferenceEquals(source, _themeDark) ? "Dark" : "Light";
        if (string.Equals(SettingsService.Current.Theme, theme, StringComparison.OrdinalIgnoreCase))
            return;

        SettingsService.Current.Theme = theme;

        // 走统一入口：切主题时一并刷新窗口底色、背景遮罩与主题色。
        SettingsService.ApplyTheme();
        SettingsService.Save();
    }
}
