using System.Collections.ObjectModel;
using System.Windows.Input;
using VibrantbitLauncher.Helpers;
using VibrantbitLauncher.Services;

namespace VibrantbitLauncher.ViewModels.Pages;

/// <summary>
/// 「局域网联机模组（LAN World Plug-n-Play / mcwifipnp）」快捷安装卡片的数据上下文。
///
/// <para>
/// 与「多人联机」页那张卡片共用同一套 <see cref="LanModInstaller"/> 与文案，
/// 供 P2P 直连页直接嵌入，两个页面互不干扰。
/// </para>
/// </summary>
public sealed class LanModInstallViewModel : ObservableObject
{
    private readonly INotificationService _notification = AppServices.Notifications!;

    private GameInstance? _selectedInstance;
    private bool _isInstallingLanMod;
    private bool _lanModInstalled;
    private string _lanModStatus = string.Empty;
    private string _lanModStatusLevel = "Idle";
    private string _lanModGuide = string.Empty;

    public LanModInstallViewModel()
    {
        InstallLanModCommand = new RelayCommand(async () => await InstallLanModAsync());
        Refresh();
    }

    public RelayCommand InstallLanModCommand { get; }

    public ObservableCollection<GameInstance> Instances { get; } = new();

    public GameInstance? SelectedInstance
    {
        get => _selectedInstance;
        set
        {
            if (!SetProperty(ref _selectedInstance, value))
                return;

            OnPropertyChanged(nameof(CanInstallLanMod));
            OnPropertyChanged(nameof(LanModDetailText));
            RefreshLanModState();

            if (value is not null)
                PersistLanModInstance(value.Id);
        }
    }

    public bool HasInstances => Instances.Count > 0;
    public bool HasNoInstances => Instances.Count == 0;

    public bool IsInstallingLanMod
    {
        get => _isInstallingLanMod;
        private set
        {
            if (!SetProperty(ref _isInstallingLanMod, value))
                return;

            OnPropertyChanged(nameof(CanInstallLanMod));
            OnPropertyChanged(nameof(LanModButtonText));
        }
    }

    public bool CanInstallLanMod => !_isInstallingLanMod && _selectedInstance is not null;

    public bool LanModInstalled
    {
        get => _lanModInstalled;
        private set
        {
            if (!SetProperty(ref _lanModInstalled, value))
                return;

            OnPropertyChanged(nameof(LanModButtonText));
            OnPropertyChanged(nameof(IsLanModMissing));
        }
    }

    public bool IsLanModMissing => !_lanModInstalled;

    public string LanModButtonText
    {
        get
        {
            if (_isInstallingLanMod) return "安装中…";
            return _lanModInstalled ? "重新安装" : "一键安装";
        }
    }

    public string LanModStatusText
    {
        get => _lanModStatus;
        private set => SetProperty(ref _lanModStatus, value);
    }

    public string LanModStatusLevel
    {
        get => _lanModStatusLevel;
        private set => SetProperty(ref _lanModStatusLevel, value);
    }

    public string LanModDetailText
    {
        get
        {
            var instance = _selectedInstance;
            if (instance is null)
                return "没有可用的实例";

            var version = InstanceIntegrityChecker.ResolveRootVersion(
                GameInstanceHelper.GetMinecraftFolder(), instance.Id);

            var target = GameInstanceHelper.DescribeInstanceFolder(instance.Id, "mods");
            var isolation = GameInstanceHelper.IsVersionIsolated ? "版本隔离开" : "版本隔离关";

            return $"{instance.LoaderName} · MC {version} · {isolation} → {target}";
        }
    }

    public string LanModGuide
    {
        get => _lanModGuide;
        private set
        {
            if (SetProperty(ref _lanModGuide, value))
                OnPropertyChanged(nameof(HasLanModGuide));
        }
    }

    public bool HasLanModGuide => !string.IsNullOrWhiteSpace(_lanModGuide);

    /// <summary>页面显示时重新枚举实例并刷新状态（mods 目录可能刚被别的页改过）。</summary>
    public void Refresh()
    {
        var keepId = _selectedInstance?.Id;
        if (string.IsNullOrWhiteSpace(keepId))
            keepId = SettingsService.Current.LanModInstanceId;

        var instances = GameInstanceHelper.GetInstances();

        Instances.Clear();
        foreach (var instance in instances)
            Instances.Add(instance);

        OnPropertyChanged(nameof(HasInstances));
        OnPropertyChanged(nameof(HasNoInstances));

        GameInstance? pick = null;
        if (!string.IsNullOrWhiteSpace(keepId))
        {
            pick = Instances.FirstOrDefault(x =>
                string.Equals(x.Id, keepId, StringComparison.OrdinalIgnoreCase));
        }

        pick ??= Instances.FirstOrDefault(x =>
                    x.Loader is not (ModLoaderKind.Vanilla or ModLoaderKind.Unknown))
                ?? Instances.FirstOrDefault();

        // ItemsSource 被清空时 ComboBox 会把 SelectedItem 写回 null，所以赋值放在重建之后。
        SelectedInstance = pick;

        if (pick is null)
        {
            LanModInstalled = false;
            LanModStatusText = "还没有安装任何 Minecraft 实例，请先在「下载」页装一个版本";
            LanModStatusLevel = "Warn";
        }
        else
        {
            RefreshLanModState();
        }
    }

    private void RefreshLanModState()
    {
        if (_isInstallingLanMod)
            return;

        var instance = _selectedInstance;
        if (instance is null)
        {
            LanModInstalled = false;
            LanModStatusText = "没有选择实例";
            LanModStatusLevel = "Warn";
            OnPropertyChanged(nameof(LanModDetailText));
            return;
        }

        var state = LanModInstaller.Detect(instance.Id);
        LanModInstalled = state.IsInstalled;

        if (state.IsInstalled)
        {
            LanModStatusText = state.Kind == LanModKind.McWifiPnp
                ? $"已安装 {state.DisplayName}，开房后按下面的说明操作即可"
                : $"已安装 {state.DisplayName}（旧方案），点一键安装会换成 LAN World Plug-n-Play";

            LanModStatusLevel = "Ready";
        }
        else
        {
            switch (instance.Loader)
            {
                case ModLoaderKind.Vanilla:
                    LanModStatusText = "这个实例是原版，没有加载器 —— 模组装进去也不会被加载";
                    LanModStatusLevel = "Warn";
                    break;

                case ModLoaderKind.Unknown:
                    LanModStatusText = "读不出这个实例的加载器（版本 JSON 可能损坏），建议先做一次体检";
                    LanModStatusLevel = "Warn";
                    break;

                case ModLoaderKind.LiteLoader:
                    LanModStatusText = "LiteLoader 没有可用的局域网联机模组";
                    LanModStatusLevel = "Warn";
                    break;

                default:
                    LanModStatusText = $"尚未安装（{instance.LoaderName} 实例，可以一键装好）";
                    LanModStatusLevel = "Idle";
                    break;
            }
        }

        OnPropertyChanged(nameof(LanModDetailText));
    }

    private async Task InstallLanModAsync()
    {
        if (_isInstallingLanMod)
            return;

        var instance = _selectedInstance;
        if (instance is null)
        {
            _notification.Warning("请先从下拉框选择一个实例", "提示");
            return;
        }

        IsInstallingLanMod = true;
        LanModStatusLevel = "Busy";
        LanModStatusText = "正在准备…";
        LanModGuide = string.Empty;

        try
        {
            // 进度回调在后台线程发出来，绑定属性必须在 UI 线程改
            var result = await LanModInstaller.InstallAsync(instance, text =>
                Ui.Dispatcher.Post(() => LanModStatusText = text));

            if (result.Success)
            {
                _notification.Success(result.Message, $"{result.Title} 已安装");
                LanModGuide = result.Guide;
            }
            else
            {
                _notification.Warning(result.Message, "装不了联机模组");
            }
        }
        catch (OperationCanceledException)
        {
            _notification.Show("已取消安装", "提示");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "安装局域网联机模组时发生异常");
            _notification.Error($"安装联机模组出错：{ex.Message}", "失败");
        }
        finally
        {
            IsInstallingLanMod = false;
            RefreshLanModState();
        }
    }

    private static void PersistLanModInstance(string instanceId)
    {
        if (string.Equals(SettingsService.Current.LanModInstanceId, instanceId, StringComparison.Ordinal))
            return;

        SettingsService.Current.LanModInstanceId = instanceId;
        SettingsService.Save();
    }
}
