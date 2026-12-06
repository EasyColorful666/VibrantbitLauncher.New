using System.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using VibrantbitLauncher.Services;
using VibrantbitLauncher.ViewModels.Pages;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 安装页：某个原版版本 + 一个加载器（Forge / Fabric / NeoForge / Quilt）。
///
/// <para>
/// 加载器是单选：同一实例只可能装一个，所以勾上一个就把其余清掉、禁用。
/// 这条约束以前写在页面代码里，这里原样保留。
/// </para>
/// </summary>
public sealed class InstallPage : ShellPage
{
    private InstallPageViewModel? _vm;

    private readonly TextBlock _title;
    private readonly CheckBox _checkForge;
    private readonly CheckBox _checkFabric;
    private readonly CheckBox _checkNeoforge;
    private readonly CheckBox _checkQuilt;
    private readonly ListView _forgeList;
    private readonly ListView _fabricList;
    private readonly ListView _neoforgeList;
    private readonly ListView _quiltList;
    private readonly TextBlock _forgeCount;
    private readonly TextBlock _fabricCount;
    private readonly TextBlock _neoforgeCount;
    private readonly TextBlock _quiltCount;
    private readonly TextBlock _forgeEmpty;
    private readonly TextBlock _fabricEmpty;
    private readonly TextBlock _neoforgeEmpty;
    private readonly TextBlock _quiltEmpty;
    private readonly ProgressBar _progress;
    private readonly TextBlock _step;
    private readonly TextBlock _speed;
    private readonly Button _installButton;
    private readonly Button _refreshButton;
    private readonly Border _forgeCard;
    private readonly Border _fabricCard;
    private readonly Border _neoforgeCard;
    private readonly Border _quiltCard;

    private bool _recalculating;

    public InstallPage()
    {
        Load("Ui.Pages.InstallPage.xaml");

        _title = Find<TextBlock>("TitleText");
        _checkForge = Find<CheckBox>("CheckForge");
        _checkFabric = Find<CheckBox>("CheckFabric");
        _checkNeoforge = Find<CheckBox>("CheckNeoforge");
        _checkQuilt = Find<CheckBox>("CheckQuilt");
        _forgeList = Find<ListView>("ForgeList");
        _fabricList = Find<ListView>("FabricList");
        _neoforgeList = Find<ListView>("NeoforgeList");
        _quiltList = Find<ListView>("QuiltList");
        _forgeCount = Find<TextBlock>("ForgeCount");
        _fabricCount = Find<TextBlock>("FabricCount");
        _neoforgeCount = Find<TextBlock>("NeoforgeCount");
        _quiltCount = Find<TextBlock>("QuiltCount");
        _forgeEmpty = Find<TextBlock>("ForgeEmpty");
        _fabricEmpty = Find<TextBlock>("FabricEmpty");
        _neoforgeEmpty = Find<TextBlock>("NeoforgeEmpty");
        _quiltEmpty = Find<TextBlock>("QuiltEmpty");
        _progress = Find<ProgressBar>("InstallProgressBar");
        _step = Find<TextBlock>("StepText");
        _speed = Find<TextBlock>("SpeedText");
        _installButton = Find<Button>("InstallButton");
        _refreshButton = Find<Button>("RefreshButton");
        _forgeCard = Find<Border>("ForgeCard");
        _fabricCard = Find<Border>("FabricCard");
        _neoforgeCard = Find<Border>("NeoforgeCard");
        _quiltCard = Find<Border>("QuiltCard");

        foreach (var box in Boxes())
            box.Changed += _ => OnLoaderToggled(box);

        _forgeList.SelectionChanged += index => OnLoaderPicked(index, _forgeList, v => _vm!.SelectForgeVersion = v);
        _fabricList.SelectionChanged += index => OnLoaderPicked(index, _fabricList, v => _vm!.SelectFabricVersion = v);
        _neoforgeList.SelectionChanged += index => OnLoaderPicked(index, _neoforgeList, v => _vm!.SelectNeoforgeVersion = v);
        _quiltList.SelectionChanged += index => OnLoaderPicked(index, _quiltList, v => _vm!.SelectQuiltVersion = v);

        // 版本行文字：列表本体只画选中底色，行内容要靠行工厂给出来（没有工厂行就是空的）。
        _forgeList.ItemFactory = BuildVersionRow;
        _fabricList.ItemFactory = BuildVersionRow;
        _neoforgeList.ItemFactory = BuildVersionRow;
        _quiltList.ItemFactory = BuildVersionRow;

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

    private CheckBox[] Boxes() => new[] { _checkForge, _checkFabric, _checkNeoforge, _checkQuilt };

    // ===== 版本切换 =====

    private async void SetVersion(string version)
    {
        var vm = InstallPageViewModel.GetOrCreate(version, out var created);

        if (ReferenceEquals(vm, _vm))
        {
            SyncAll();
            return;
        }

        if (_vm is not null)
            _vm.PropertyChanged -= OnVmPropertyChanged;

        _vm = vm;
        ShellPickedVersion = version;
        vm.PropertyChanged += OnVmPropertyChanged;

        _title.Text = $"安装版本 · {version}";
        SyncLoaderSelection(vm);
        SyncAll();

        await vm.Load();

        SyncLoaderSelection(vm);
        SyncAll();

        if (created)
            AppServices.Notifications?.Show($"正在准备安装版本 {version}", "提示");
    }

    private void SyncLoaderSelection(InstallPageViewModel vm)
    {
        _recalculating = true;
        try
        {
            _checkForge.IsChecked = !string.IsNullOrEmpty(vm.SelectForgeVersion);
            _checkFabric.IsChecked = !string.IsNullOrEmpty(vm.SelectFabricVersion);
            _checkNeoforge.IsChecked = !string.IsNullOrEmpty(vm.SelectNeoforgeVersion);
            _checkQuilt.IsChecked = !string.IsNullOrEmpty(vm.SelectQuiltVersion);
        }
        finally
        {
            _recalculating = false;
        }
    }

    /// <summary>勾上一个加载器 → 其余取消并清掉已选版本（单选语义）。</summary>
    private void OnLoaderToggled(CheckBox source)
    {
        if (_recalculating || _vm is not { } vm)
            return;

        _recalculating = true;
        try
        {
            if (source.IsChecked)
            {
                foreach (var box in Boxes())
                {
                    if (!ReferenceEquals(box, source))
                        box.IsChecked = false;
                }
            }

            if (!_checkForge.IsChecked) { vm.SelectForgeVersion = string.Empty; _forgeList.SelectedIndex = -1; }
            if (!_checkFabric.IsChecked) { vm.SelectFabricVersion = string.Empty; _fabricList.SelectedIndex = -1; }
            if (!_checkNeoforge.IsChecked) { vm.SelectNeoforgeVersion = string.Empty; _neoforgeList.SelectedIndex = -1; }
            if (!_checkQuilt.IsChecked) { vm.SelectQuiltVersion = string.Empty; _quiltList.SelectedIndex = -1; }
        }
        finally
        {
            _recalculating = false;
        }

        SyncAll();
    }

    private void OnLoaderPicked(int index, ListView list, Action<string> assign)
    {
        if (_recalculating || _vm is null)
            return;

        assign(index >= 0 && index < list.Items.Count ? list.Items[index] as string ?? string.Empty : string.Empty);
    }

    private Element BuildVersionRow(object item, int index)
    {
        var theme = Theme.Current;
        return new TextBlock(item as string ?? string.Empty, 13)
        {
            VerticalAlignment = VAlign.Center,
            Foreground = theme.TextPrimary
        };
    }

    // ===== 界面同步 =====

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        Ui.Post(() =>
        {
            switch (e.PropertyName)
            {
                case nameof(InstallPageViewModel.InstallProgress):
                    _progress.Value = _vm?.InstallProgress ?? 0;
                    break;
                case nameof(InstallPageViewModel.InstallStep):
                    _step.Text = _vm?.InstallStep ?? string.Empty;
                    break;
                case nameof(InstallPageViewModel.Speed):
                    _speed.Text = _vm?.Speed ?? string.Empty;
                    break;
                case nameof(InstallPageViewModel.IsInstalling):
                case nameof(InstallPageViewModel.IsLoadingVersions):
                    SyncAvailability();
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
            return;

        FillList(_forgeList, vm.ForgeVersions, vm.SelectForgeVersion);
        FillList(_fabricList, vm.FabricVersions, vm.SelectFabricVersion);
        FillList(_neoforgeList, vm.NeoforgeVersions, vm.SelectNeoforgeVersion);
        FillList(_quiltList, vm.QuiltVersions, vm.SelectQuiltVersion);

        _forgeCount.Text = vm.ForgeVersions.Count == 0
            ? (vm.IsLoadingVersions ? "正在加载中" : "该版本暂无可用版本")
            : $"{vm.ForgeVersions.Count} 个版本";
        _fabricCount.Text = vm.FabricVersions.Count == 0
            ? (vm.IsLoadingVersions ? "正在加载中" : "该版本暂无可用版本")
            : $"{vm.FabricVersions.Count} 个版本";
        _neoforgeCount.Text = vm.NeoforgeVersions.Count == 0
            ? (vm.IsLoadingVersions ? "正在加载中" : "该版本暂无可用版本")
            : $"{vm.NeoforgeVersions.Count} 个版本";
        _quiltCount.Text = vm.QuiltVersions.Count == 0
            ? (vm.IsLoadingVersions ? "正在加载中" : "该版本暂无可用版本")
            : $"{vm.QuiltVersions.Count} 个版本";

        _forgeEmpty.IsVisible = vm.ForgeVersions.Count == 0;
        _fabricEmpty.IsVisible = vm.FabricVersions.Count == 0;
        _neoforgeEmpty.IsVisible = vm.NeoforgeVersions.Count == 0;
        _quiltEmpty.IsVisible = vm.QuiltVersions.Count == 0;

        _progress.Value = vm.InstallProgress;
        _step.Text = vm.InstallStep;
        _speed.Text = vm.Speed;

        SyncAvailability();
        SyncCardStates();
    }

    private static void FillList(ListView list, List<string> items, string selected)
    {
        // 列表没变就不重建：每次属性变化都重建会把用户的滚动位置与选中态打回去
        if (list.Items.Count == items.Count)
        {
            var same = true;
            for (var i = 0; i < items.Count; i++)
            {
                if (!string.Equals(list.Items[i] as string, items[i], StringComparison.Ordinal))
                {
                    same = false;
                    break;
                }
            }

            if (same)
                return;
        }

        list.Items.Clear();
        foreach (var item in items)
            list.Items.Add(item);

        list.Refresh();

        list.SelectedIndex = string.IsNullOrEmpty(selected) ? -1 : items.IndexOf(selected);
    }

    private void SyncAvailability()
    {
        if (_vm is not { } vm)
            return;

        _installButton.IsEnabled = vm.CanInstall;
        _refreshButton.IsEnabled = vm.CanRefresh;

        if (vm.IsLoadingVersions)
        {
            foreach (var box in Boxes())
                box.IsEnabled = false;

            _forgeList.IsEnabled = _fabricList.IsEnabled = _neoforgeList.IsEnabled = _quiltList.IsEnabled = false;
            return;
        }

        var forgeUsable = vm.ForgeAvailable && vm.ForgeVersions.Count > 0;
        var fabricUsable = vm.FabricAvailable && vm.FabricVersions.Count > 0;
        var neoUsable = vm.NeoforgeAvailable && vm.NeoforgeVersions.Count > 0;
        var quiltUsable = vm.QuiltAvailable && vm.QuiltVersions.Count > 0;

        _recalculating = true;
        try
        {
            if (_checkForge.IsChecked && !forgeUsable) _checkForge.IsChecked = false;
            if (_checkFabric.IsChecked && !fabricUsable) _checkFabric.IsChecked = false;
            if (_checkNeoforge.IsChecked && !neoUsable) _checkNeoforge.IsChecked = false;
            if (_checkQuilt.IsChecked && !quiltUsable) _checkQuilt.IsChecked = false;
        }
        finally
        {
            _recalculating = false;
        }

        var anyOn = _checkForge.IsChecked || _checkFabric.IsChecked || _checkNeoforge.IsChecked || _checkQuilt.IsChecked;

        _checkForge.IsEnabled = _checkForge.IsChecked || (forgeUsable && !anyOn);
        _checkFabric.IsEnabled = _checkFabric.IsChecked || (fabricUsable && !anyOn);
        _checkNeoforge.IsEnabled = _checkNeoforge.IsChecked || (neoUsable && !anyOn);
        _checkQuilt.IsEnabled = _checkQuilt.IsChecked || (quiltUsable && !anyOn);

        _forgeList.IsEnabled = _checkForge.IsEnabled;
        _fabricList.IsEnabled = _checkFabric.IsEnabled;
        _neoforgeList.IsEnabled = _checkNeoforge.IsEnabled;
        _quiltList.IsEnabled = _checkQuilt.IsEnabled;
    }

    /// <summary>被勾选的加载器卡片描边点亮。</summary>
    private void SyncCardStates()
    {
        SetSelected(_forgeCard, _checkForge.IsChecked);
        SetSelected(_fabricCard, _checkFabric.IsChecked);
        SetSelected(_neoforgeCard, _checkNeoforge.IsChecked);
        SetSelected(_quiltCard, _checkQuilt.IsChecked);
    }

    private static void SetSelected(Border card, bool selected)
    {
        if (selected)
        {
            card.BorderBrush = Theme.Current.Accent;
            card.BorderThickness = new Thickness(2);
        }
        else
        {
            ThemePainter.Apply(card);
        }
    }

    // ===== 按钮 =====

    private void OnBack() => AppNavigation.GoBack();

    private void OnInstall() => _vm?.InstallCommand.Execute(null);

    private void OnRefresh() => _vm?.RefreshCommand.Execute(null);
}
