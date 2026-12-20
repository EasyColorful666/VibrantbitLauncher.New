using System.Collections.Specialized;
using System.ComponentModel;
using VibrantbitLauncher.Services;
using VibrantbitLauncher.ViewModels.Pages;
using VibrantbitLauncher.ViewModels.Windows;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 启动页：左上当前身份、中间自定义卡片区、最底下操作栏。
///
/// <para>
/// 原来的左栏版本列表、右栏快捷设置以及右上当前实例卡都撤掉了：
/// 选版本 + 启动合并成底部一颗组合按钮（点开在按钮上方列出版本），
/// Java / 目录 / 外观这些低频项回到设置页；中间留白交给「设置 → 自定义布局」勾选的预设卡片。
/// </para>
/// </summary>
public sealed partial class LaunchPage : ShellPage
{
    private readonly RunPageViewModel _vm = AppServices.Launch;

    private StackPanel _launchActions = null!;
    private Border _avatarRing = null!;
    private Border _presenceDot = null!;
    private LayoutCanvas _customCanvas = null!;
    private ScrollViewer _customScroll = null!;
    private LaunchComboButton _launchCombo = null!;

    /// <summary>当前选中的版本 id。版本列表每次扫盘都会整体重建，所以只记字符串。</summary>
    private string _selectedVersionId = string.Empty;

    /// <summary>一秒一次刷新时钟 / 游玩时长卡片（页面隐藏即停）。</summary>
    private Timer? _ticker;

    public LaunchPage()
    {
        Load("Ui.Pages.LaunchPage.xaml", _vm);

        _launchActions = Find<StackPanel>("launchActions");
        _avatarRing = Find<Border>("avatarRing");
        _presenceDot = Find<Border>("presenceDot");
        _customScroll = Find<ScrollViewer>("customScroll");

        // 自定义卡片画布：布局模式的遮层罩里复用同一个 LayoutCanvas + 同一份坐标
        _customCanvas = new LayoutCanvas();
        _customScroll.Child = _customCanvas;

        // 组合按钮：整颗强调色，右侧一段下拉箭头；列表由页面负责向上弹出。
        _launchCombo = new LaunchComboButton();
        _launchCombo.Click += OnLaunchComboClick;
        _launchActions.Insert(0, _launchCombo);

        // 版本列表是异步扫盘填进去的：只订阅一次集合变化，
        // 扫完盘 / 切换目录后自动重新对应对齐组合按钮与舞台。
        _vm.MinecraftVersions.CollectionChanged += OnVersionListChanged;
        _vm.RecentInstances.CollectionChanged += OnRecentListChanged;
        _vm.PropertyChanged += OnViewModelChanged;

        if (AppServices.GameSession is { } sessions)
            sessions.Changed += OnSessionChanged;

        InitLayoutLayer();
        BuildCustomCards();
    }

    public override void OnShown()
    {
        _vm.LoadCommand.Execute(null);
        SyncVersionState();
        PaintIdentity();
        RefreshDynamicCards();
        StartTicker();

        // 从设置页进来：显示后直接打开布局模式的遮层罩
        if (_enterLayoutOnNextShow)
        {
            _enterLayoutOnNextShow = false;
            EnterLayoutMode();
        }
    }

    public override void OnHidden()
    {
        // 离开页面先收起遮层罩（不保存罩里没提交的改动）
        ExitLayoutMode(save: false);

        // 页面每次切换都会重建，事件必须在这里摘掉，否则旧页面会被 VM 一直牵着。
        _vm.MinecraftVersions.CollectionChanged -= OnVersionListChanged;
        _vm.RecentInstances.CollectionChanged -= OnRecentListChanged;
        _vm.PropertyChanged -= OnViewModelChanged;

        if (AppServices.GameSession is { } sessions)
            sessions.Changed -= OnSessionChanged;

        StopTicker();
    }

    private void OnVersionListChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncVersionState();

    /// <summary>最近游玩的集合变了（扫盘完成时整体重建），「快速开始」卡片重新挑按钮。</summary>
    private void OnRecentListChanged(object? sender, NotifyCollectionChangedEventArgs e) => RefreshQuickStartCard();

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(RunPageViewModel.IsRefreshing):
            case nameof(RunPageViewModel.MinecraftVersions):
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

    private void OnSessionChanged() => Ui.Post(RefreshPlayTimeCard);

    //  ==================== 版本与舞台  ====================

    /// <summary>
    /// 版本列表变化后对齐两处：组合按钮能否点、当前选中的版本。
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

        // 按钮第二行小字跟着当前选中的实例走
        _launchCombo.CurrentGame = SelectedRow()?.Version ?? string.Empty;
    }

    private LocalVersion? SelectedRow()
        => string.IsNullOrEmpty(_selectedVersionId)
            ? null
            : _vm.MinecraftVersions.FirstOrDefault(v => v.Version == _selectedVersionId);

    //  ==================== 主操作  ====================

    /// <summary>
    /// 「启动游戏 ▾」：在按钮上方弹出原来的版本列表；点某一项即选中并启动。
    /// </summary>
    private void OnLaunchComboClick()
    {
        var versions = _vm.MinecraftVersions.ToList();
        if (versions.Count == 0)
        {
            AppServices.Notifications?.Warning("还没有可启动的版本", "启动游戏");
            return;
        }

        // 下拉列表比默认菜单大一档：版本号是这一页最常点的东西，字大、行高，扫一眼就能挑
        var menu = new Menu { Padding = new Thickness(8) };
        foreach (var version in versions)
        {
            var item = new MenuItem(version.Version)
            {
                FontSize = 16,
                Height = 44,
                MinWidth = 200
            };
            if (string.Equals(version.Version, _selectedVersionId, StringComparison.Ordinal))
                item.Shortcut = "当前";

            var picked = version;
            item.Click += () => LaunchVersion(picked);
            menu.AddItem(item);
        }

        Overlay.ShowMenu(menu, _launchCombo, Placement.Top, 6);
    }

    /// <summary>选中某个实例并立刻启动它。</summary>
    private void LaunchVersion(LocalVersion version)
    {
        _selectedVersionId = version.Version;
        _vm.SelectedVersion = version.Version;
        _launchCombo.CurrentGame = version.Version;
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
    /// 「配装码」：粘贴一串分享码，从零装出一个完整实例。
    /// </summary>
    private void OnLoadoutCodeClick() => AppServices.Shell?.ShowLoadoutImport();

    //  ==================== Java 自动安装条  ====================

    private void OnCancelJavaSetup() => _vm.CancelJavaSetupCommand.Execute(null);

    private void OnDismissJavaSetup() => _vm.DismissJavaSetupCommand.Execute(null);

    private void OnOpenJavaDownload() => _vm.OpenJavaDownloadCommand.Execute(null);

    //  ==================== 身份卡配色  ====================

    /// <summary>身份卡的圈与点：有账户才亮强调色，没账户退成一条灰线。</summary>
    private void PaintIdentity()
    {
        var theme = Theme.Current;
        var has = _vm.HasAccount;

        _avatarRing.BorderBrush = has ? theme.Accent : theme.Hairline;
        _presenceDot.Background = has ? theme.Accent : theme.TextTertiary;
    }

    //  ==================== 每秒刷新  ====================

    private void StartTicker()
    {
        StopTicker();
        _ticker = new Timer(_ => Ui.Post(TickCards), null, 1000, 1000);
    }

    private void StopTicker()
    {
        try
        {
            _ticker?.Dispose();
        }
        catch (Exception)
        {
            // 计时器已释放
        }

        _ticker = null;
    }
}
