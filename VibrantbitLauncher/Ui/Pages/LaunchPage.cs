using MinecraftLaunch.Base.Models.Game;
using System.Collections.Specialized;
using System.ComponentModel;
using VibrantbitLauncher.Services;
using VibrantbitLauncher.ViewModels.Pages;
using VibrantbitLauncher.ViewModels.Windows;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 启动页：页头 + 左侧实例列表 + 右侧三张卡（当前身份 / 当前实例 / 运行环境）+ 底部操作栏。
///
/// <para>
/// 选实例在左边的列表里点（选中行带强调色底与左缘色条），底部「启动游戏」直接启动选中项；
/// Java 在右下「运行环境」卡里挑，不选则启动前自动匹配。
/// </para>
/// </summary>
public sealed partial class LaunchPage : ShellPage
{
    private readonly RunPageViewModel _vm = AppServices.Launch;

    private PageHeader _header = null!;
    private StackPanel _launchActions = null!;
    private StackPanel _instanceListHost = null!;
    private TextBlock _instanceEmpty = null!;
    private Border _launchStage = null!;
    private StackPanel _recentRow = null!;
    private StackPanel _recentHost = null!;
    private TextBlock _stageVersion = null!;
    private TextBlock _stageVersionChip = null!;
    private Border _avatarRing = null!;
    private Border _presenceDot = null!;
    private ComboBox _javaBox = null!;
    private TextBlock _envHint = null!;
    private TextBlock _folderPath = null!;
    private StackPanel _appearanceHost = null!;
    private LaunchComboButton _launchCombo = null!;

    /// <summary>下拉框里的 Java 列表（与 combo.Items 一一对应）。</summary>
    private readonly List<JavaEntry> _javaEntries = new();
    private bool _javaSyncing;

    /// <summary>当前选中的版本 id。版本列表每次扫盘都会整体重建，所以只记字符串。</summary>
    private string _selectedVersionId = string.Empty;

    public LaunchPage()
    {
        Load("Ui.Pages.LaunchPage.xaml", _vm);

        _header = Find<PageHeader>("header");
        _launchActions = Find<StackPanel>("launchActions");
        _instanceListHost = Find<StackPanel>("instanceListHost");
        _instanceEmpty = Find<TextBlock>("instanceEmpty");
        _launchStage = Find<Border>("launchStage");
        _recentRow = Find<StackPanel>("recentRow");
        _recentHost = Find<StackPanel>("recentHost");
        _stageVersion = Find<TextBlock>("stageVersion");
        _stageVersionChip = Find<TextBlock>("stageVersionChip");
        _avatarRing = Find<Border>("avatarRing");
        _presenceDot = Find<Border>("presenceDot");
        _javaBox = Find<ComboBox>("javaBox");
        _envHint = Find<TextBlock>("envHint");
        _folderPath = Find<TextBlock>("folderPath");
        _appearanceHost = Find<StackPanel>("appearanceHost");

        // 页头右侧：重新扫盘（丢掉 Java 扫描缓存，装完新 JDK 不用重启启动器）
        _header.Actions = new Button("重新扫描", ButtonKind.Subtle, () =>
        {
            _vm.RescanJava();
            _vm.RefreshCommand.Execute(null);
        });

        // 主按钮：实例在左边列表里选好，这颗按钮只负责启动
        _launchCombo = new LaunchComboButton { ShowSubtitle = false, ShowChevron = false };
        _launchCombo.Click += OnLaunchButtonClick;
        _launchActions.Insert(0, _launchCombo);

        // Java 下拉框：选中即写进设置，启动时按这里挑
        InitJavaCombo();

        // 外观分段（亮 / 暗）：与设置页同一套胶囊控件
        BuildAppearanceSegment();

        // 版本列表是异步扫盘填进去的：只订阅一次集合变化，
        // 扫完盘 / 切换目录后自动对齐列表、组合按钮与舞台。
        _vm.MinecraftVersions.CollectionChanged += OnVersionListChanged;
        _vm.RecentInstances.CollectionChanged += OnRecentListChanged;
        _vm.PropertyChanged += OnViewModelChanged;
    }

    public override void OnShown()
    {
        _vm.LoadCommand.Execute(null);
        SyncVersionState();
        PaintIdentity();
        RefreshEnvCard();
    }

    public override void OnHidden()
    {
        // 页面每次切换都会重建，事件必须在这里摘掉，否则旧页面会被 VM 一直牵着。
        _vm.MinecraftVersions.CollectionChanged -= OnVersionListChanged;
        _vm.RecentInstances.CollectionChanged -= OnRecentListChanged;
        _vm.PropertyChanged -= OnViewModelChanged;
    }

    private void OnVersionListChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncVersionState();

    /// <summary>最近游玩的集合变了（扫盘完成时整体重建），「最近」一行重新挑按钮。</summary>
    private void OnRecentListChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncRecent();

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(RunPageViewModel.IsRefreshing):
            case nameof(RunPageViewModel.MinecraftVersions):
            case nameof(RunPageViewModel.ShowLaunchCard):
                SyncVersionState();
                break;

            case nameof(RunPageViewModel.DetectedJavas):
                RefreshEnvCard();
                break;

            case nameof(RunPageViewModel.AccountAvatarPath):
            case nameof(RunPageViewModel.HasAccount):
                PaintIdentity();
                break;
        }
    }

    //  ==================== 实例列表 ====================

    /// <summary>
    /// 版本列表变化后对齐四处：左侧列表、组合按钮能否点、当前选中的版本、右上舞台。
    /// 旧选中 id 如果还在就保留（不要每次扫盘都把用户选的版本跳回第一个）。
    /// </summary>
    private void SyncVersionState()
    {
        var versions = _vm.MinecraftVersions;
        _launchCombo.HasVersions = versions.Count > 0;

        if (versions.Count == 0)
        {
            _selectedVersionId = string.Empty;
            if (!string.IsNullOrEmpty(_vm.SelectedVersion))
                _vm.SelectedVersion = string.Empty;
        }
        else
        {
            var keep = versions.FirstOrDefault(v => v.Version == _selectedVersionId)
                       ?? versions.FirstOrDefault(v => v.Version == _vm.SelectedVersion)
                       ?? versions[0];

            if (!string.Equals(_selectedVersionId, keep.Version, StringComparison.Ordinal))
            {
                _selectedVersionId = keep.Version;
                _vm.SelectedVersion = keep.Version;
            }
        }

        BuildInstanceList();
        SyncRecent();
        UpdateStage();
    }

    /// <summary>按扫描结果重建左侧实例列表；选中的行带强调色底和左缘色条。</summary>
    private void BuildInstanceList()
    {
        _instanceListHost.Clear();

        var versions = _vm.MinecraftVersions;
        var theme = Theme.Current;
        var selectedId = SelectedVersionId();

        foreach (var version in versions)
        {
            var id = version.Version;
            var selected = string.Equals(id, selectedId, StringComparison.Ordinal);

            // 左缘色条：只在选中行出现
            var bar = new Border
            {
                Width = 3,
                Height = 30,
                CornerRadius = 2,
                VerticalAlignment = VAlign.Center,
                Background = theme.Accent,
                IsVisible = selected,
                Margin = new Thickness(2, 0, 4, 0)
            };

            var icon = new IconView { IconData = IconPaths.Box, Size = 22, VerticalAlignment = VAlign.Center };

            var textCol = new StackPanel { Spacing = 2, VerticalAlignment = VAlign.Center };
            textCol.Add(new TextBlock(id, 14, true) { Foreground = theme.TextPrimary });
            textCol.Add(new TextBlock("Minecraft", 12) { Foreground = theme.TextSecondary });

            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star()));
            row.Add(bar);
            Grid.SetColumn(bar, 0);
            row.Add(icon);
            Grid.SetColumn(icon, 1);
            row.Add(textCol);
            Grid.SetColumn(textCol, 2);

            var rowCard = new Border(row, theme.RadiusM)
            {
                Padding = new Thickness(10, 8),
                Background = selected ? theme.Accent.Fade(0.12) : null
            };

            var button = new Button { Content = rowCard, Kind = ButtonKind.Subtle, Padding = new Thickness(0) };
            button.Click += () =>
            {
                if (string.Equals(_selectedVersionId, id, StringComparison.Ordinal))
                    return;

                _selectedVersionId = id;
                _vm.SelectedVersion = id;
                UpdateStage();
                BuildInstanceList();
            };

            _instanceListHost.Add(button);
        }

        _instanceEmpty.IsVisible = versions.Count == 0;
        _instanceEmpty.Text = _vm.IsRefreshing
            ? "正在扫描实例…"
            : "还没有实例，点右上角「添加」下载一个";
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
                if (!_vm.MinecraftVersions.Any(v => v.Version == id))
                    return;

                _selectedVersionId = id;
                _vm.SelectedVersion = id;
                UpdateStage();
                BuildInstanceList();
            };

            _recentHost.Add(button);
        }

        // 按「真的加进去几个 chip」判断，避免留下孤零零的「最近」标签。
        _recentRow.IsVisible = _vm.ShowRecent && _recentHost.Children.Count > 0;
    }

    private void UpdateStage()
    {
        string text;
        string chip;

        if (_vm.MinecraftVersions.Count == 0)
        {
            var scanning = _vm.IsRefreshing;
            text = scanning ? "正在扫描…" : "未安装";
            chip = "—";
        }
        else
        {
            var selected = SelectedVersionId();
            text = selected ?? "未选择实例";
            chip = selected ?? "—";
        }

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

    private string? SelectedVersionId()
        => string.IsNullOrEmpty(_selectedVersionId)
            ? null
            : _vm.MinecraftVersions.Any(v => v.Version == _selectedVersionId) ? _selectedVersionId : null;

    private LocalVersion? SelectedRow()
        => string.IsNullOrEmpty(_selectedVersionId)
            ? null
            : _vm.MinecraftVersions.FirstOrDefault(v => v.Version == _selectedVersionId);

    //  ==================== 主操作 ====================

    /// <summary>启动选中的实例；没选（列表为空）时提示。</summary>
    private void OnLaunchButtonClick()
    {
        if (SelectedRow() is not { } version)
        {
            AppServices.Notifications?.Warning(_vm.IsRefreshing ? "正在扫描实例，稍等一下" : "还没有可启动的版本", "启动游戏");
            return;
        }

        LaunchVersion(version);
    }

    /// <summary>选中某个实例并立刻启动它。</summary>
    private void LaunchVersion(LocalVersion version)
    {
        _selectedVersionId = version.Version;
        _vm.SelectedVersion = version.Version;
        UpdateStage();
        version.RunCommand?.Execute(version.Version);
    }

    /// <summary>「添加」：进下载中心并预选原版分类。</summary>
    private void OnAddInstanceClick() => AppNavigation.NavigateToDownload(0);

    /// <summary>「版本设置」：带着版本号进版本管理页，直接展开这个实例。</summary>
    private void OnVersionSettingsClick()
    {
        if (SelectedRow() is not { } version)
        {
            AppServices.Notifications?.Warning("请先选择一个实例", "提示");
            return;
        }

        AppServices.Shell?.ShowVersions(version.Version);
    }

    private void OnToolsClick()
    {
        if (SelectedRow() is not { } version)
        {
            AppServices.Notifications?.Warning("请先选择一个实例", "提示");
            return;
        }

        AppServices.Shell?.ShowInstanceTools(version.Version);
    }

    /// <summary>
    /// 「配装码」：粘贴一串分享码，从零装出一个完整实例。
    /// </summary>
    private void OnLoadoutCodeClick() => AppServices.Shell?.ShowLoadoutImport();

    //  ==================== 运行环境卡（Java） ====================

    private static string DescribeJava(JavaEntry java)
        => string.IsNullOrWhiteSpace(java.JavaVersion)
            ? java.JavaPath
            : $"{java.JavaVersion} · {java.JavaPath}";

    /// <summary>
    /// 下拉框：选中即写进设置，启动时按这里挑；不选则启动前自动匹配。
    /// 手动选的路径 / 还没扫到的路径也要占一行，否则当前值对不上任何一项，下拉显示空白。
    /// </summary>
    private void InitJavaCombo()
    {
        _javaBox.SelectionChanged += index =>
        {
            if (_javaSyncing || index < 0 || index >= _javaEntries.Count)
                return;

            SettingsService.SetJavaPath(_javaEntries[index].JavaPath);
            SettingsService.Save();
            RefreshEnvHint();
        };
    }

    /// <summary>把检测到的 Java 同步进下拉框（扫描是异步的，每次通知都重填）。</summary>
    private void RefreshEnvCard()
    {
        _folderPath.Text = SettingsService.ResolveMinecraftFolder();

        _javaSyncing = true;
        _javaEntries.Clear();
        _javaBox.Items.Clear();

        foreach (var java in _vm.DetectedJavas)
        {
            _javaEntries.Add(java);
            _javaBox.Items.Add(DescribeJava(java));
        }

        var current = MainWindowViewModel.MainModel.JavaPath;
        if (!string.IsNullOrWhiteSpace(current)
            && _javaEntries.All(j => !string.Equals(j.JavaPath, current, StringComparison.OrdinalIgnoreCase)))
        {
            var manual = new JavaEntry { JavaPath = current, JavaVersion = "（手动指定）", Is64bit = true };
            _javaEntries.Add(manual);
            _javaBox.Items.Add(DescribeJava(manual));
        }

        _javaBox.SelectedIndex = string.IsNullOrWhiteSpace(current)
            ? -1
            : _javaEntries.FindIndex(j => string.Equals(j.JavaPath, current, StringComparison.OrdinalIgnoreCase));

        _javaSyncing = false;
        RefreshEnvHint();
    }

    private void RefreshEnvHint()
        => _envHint.Text = string.IsNullOrWhiteSpace(MainWindowViewModel.MainModel.JavaPath)
            ? "未设置，启动时自动选择"
            : "启动游戏时使用这个 Java";

    /// <summary>「浏览」：手动指定一个 java 可执行文件。</summary>
    private async void OnBrowseJavaClick()
    {
        var path = AppServices.FilePicker is { } picker
            ? await picker.PickFileAsync("选择 java 可执行文件", "*")
            : null;

        if (string.IsNullOrWhiteSpace(path))
            return;

        SettingsService.SetJavaPath(path);
        SettingsService.Save();
        RefreshEnvCard();
    }

    //  ==================== 外观 & Minecraft 文件夹 ====================

    /// <summary>
    /// 「外观」分段：亮 / 暗两档（「跟随系统」在设置页里）。当前是跟随系统时
    /// 先按系统明暗亮着对应的档，点一下就固定成那一档。
    /// </summary>
    private void BuildAppearanceSegment()
    {
        var keys = new[] { "Light", "Dark" };
        var index = Array.FindIndex(keys, k => string.Equals(SettingsService.Current.Theme, k, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
            index = SettingsService.SystemIsDark ? 1 : 0;

        _appearanceHost.Clear();
        _appearanceHost.Add(SettingsPage.Segment(new[] { "亮色", "暗色" }, index,
            i => ApplyThemeKey(keys[i])));
    }

    private static void ApplyThemeKey(string key)
    {
        // 值没变就别再刷一次主题：ApplyTheme 会重建整页，白刷一次白闪
        if (string.Equals(SettingsService.Current.Theme, key, StringComparison.OrdinalIgnoreCase))
            return;

        SettingsService.Current.Theme = key;
        SettingsService.Save();
        SettingsService.ApplyTheme();
    }

    /// <summary>「更改」：换 Minecraft 文件夹，立即生效；实例列表要点「重新扫描」才会跟着换。</summary>
    private async void OnChangeFolderClick()
    {
        var path = AppServices.FilePicker is { } picker
            ? await picker.PickFolderAsync("选择 .minecraft 目录")
            : null;

        if (string.IsNullOrWhiteSpace(path))
            return;

        SettingsService.SetMinecraftFolder(path);
        SettingsService.Save();
        _folderPath.Text = SettingsService.ResolveMinecraftFolder();
        AppServices.Notifications?.Success("游戏目录已更新，可用右上角「重新扫描」刷新实例", "Minecraft 文件夹");
    }

    //  ==================== Java 自动安装条 ====================

    private void OnCancelJavaSetup() => _vm.CancelJavaSetupCommand.Execute(null);

    private void OnDismissJavaSetup() => _vm.DismissJavaSetupCommand.Execute(null);

    private void OnOpenJavaDownload() => _vm.OpenJavaDownloadCommand.Execute(null);

    //  ==================== 身份卡配色 ====================

    /// <summary>身份卡的圈与点：有账户才亮强调色，没账户退成一条灰线。</summary>
    private void PaintIdentity()
    {
        var theme = Theme.Current;
        var has = _vm.HasAccount;

        _avatarRing.BorderBrush = has ? theme.Accent : theme.Hairline;
        _presenceDot.Background = has ? theme.Accent : theme.TextTertiary;
    }
}
