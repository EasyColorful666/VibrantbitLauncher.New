using System.Windows.Input;
using VibrancyLink;
using VibrantbitLauncher.Helpers;
using VibrantbitLauncher.Services;

namespace VibrantbitLauncher.ViewModels.Pages;

/// <summary>
/// P2P 直连联机页（VibrancyLink）：打洞直连，不走虚拟网卡、不用管理员。
///
/// <para>
/// 与「多人」（EasyTier）页并列，两种联机方式各管各的页面：
/// 房主生成 V/ 联机码 → 启动 → 游戏里「对局域网开放」；房客填码 → 启动 → 服务器列表里进房。
/// </para>
///
/// <para>
/// 只做打洞。打洞失败（对称 NAT 等网络环境）时页面引导切到 EasyTier 联机 ——
/// 那条路有中继兜底，就是不挑网络。
/// </para>
/// </summary>
public partial class VibrancyLinkPageViewModel : ObservableObject
{
    private readonly VibrancyLinkService _service;
    private bool _attached;

    /// <summary>「局域网联机模组」快捷安装卡片（与「多人联机」页共用同一套安装逻辑）。</summary>
    public LanModInstallViewModel LanMod { get; } = new();

    // ===== 输入 =====
    private bool _isHostMode = true;
    private string _hostCode = string.Empty;
    private string _guestCode = string.Empty;
    private string _signalingServer = SettingsService.Current.P2pSignalingServer;

    // ===== 运行状态（由服务推送） =====
    private bool _isRunning;
    private string _statusMessage = "未启动";
    private string _statusLevel = "Idle";
    private bool _punchFailed;
    private string _localAddress = string.Empty;

    public VibrancyLinkPageViewModel(VibrancyLinkService service)
    {
        _service = service;
        _service.Changed += OnServiceChanged;

        var settings = SettingsService.Current;
        _isHostMode = settings.P2pIsHost;
        _hostCode = settings.P2pHostCode;
        _guestCode = settings.P2pGuestCode;

        StartCommand = new RelayCommand(async () => await StartAsync());
        StopCommand = new RelayCommand(async () => await StopAsync());
        RegenerateCodeCommand = new RelayCommand(RegenerateCode);
        CopyCodeCommand = new RelayCommand(CopyCode);
        PasteCodeCommand = new RelayCommand(PasteCode);
        CopyLocalAddressCommand = new RelayCommand(CopyLocalAddress);
        GoEasyTierCommand = new RelayCommand(() => AppNavigation.Navigate("multiplayer"));

        // 页面每次切换都会重建，这里必须立刻把常驻服务的真实运行状态拉回来，
        // 否则界面显示「未启动」，再点启动会把正在跑的房间停掉重开。
        Attach();
    }

    /// <summary>挂上服务状态订阅并立刻同步一次（页面显示时调用）。</summary>
    public void Attach()
    {
        if (_attached)
            return;

        _attached = true;
        _service.Changed += OnServiceChanged;
        PullStateFromService();
    }

    /// <summary>摘掉服务状态订阅（页面隐藏/销毁时调用，避免旧页面实例不断累积）。</summary>
    public void Detach()
    {
        if (!_attached)
            return;

        _attached = false;
        _service.Changed -= OnServiceChanged;
    }

    public RelayCommand StartCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand RegenerateCodeCommand { get; }
    public RelayCommand CopyCodeCommand { get; }
    public RelayCommand PasteCodeCommand { get; }
    public RelayCommand CopyLocalAddressCommand { get; }

    /// <summary>打洞失败后引导切回 EasyTier 页（那条路有中继兜底）。</summary>
    public ICommand GoEasyTierCommand { get; }

    // ===== 输入属性 =====

    public bool IsHostMode
    {
        get => _isHostMode;
        set
        {
            if (!SetProperty(ref _isHostMode, value))
                return;

            SettingsService.Current.P2pIsHost = value;
            SettingsService.Save();

            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanSwitchRole));
        }
    }

    public string HostCode
    {
        get => _hostCode;
        set
        {
            if (!SetProperty(ref _hostCode, value))
                return;

            SettingsService.Current.P2pHostCode = value;
            SettingsService.Save();
        }
    }

    public string GuestCode
    {
        get => _guestCode;
        set
        {
            if (!SetProperty(ref _guestCode, value))
                return;

            SettingsService.Current.P2pGuestCode = value;
            SettingsService.Save();
        }
    }

    public string SignalingServer
    {
        get => _signalingServer;
        set
        {
            if (!SetProperty(ref _signalingServer, value))
                return;

            SettingsService.Current.P2pSignalingServer = value.Trim();
            SettingsService.Save();
        }
    }

    // ===== 运行状态 =====

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (!SetProperty(ref _isRunning, value))
                return;

            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanSwitchRole));
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(CanStop));
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    /// <summary>Idle / Busy / Ready / Danger，页面据此给状态圆点着色。</summary>
    public string StatusLevel
    {
        get => _statusLevel;
        private set => SetProperty(ref _statusLevel, value);
    }

    public bool PunchFailed
    {
        get => _punchFailed;
        private set => SetProperty(ref _punchFailed, value);
    }

    public string LocalAddress
    {
        get => _localAddress;
        private set
        {
            if (!SetProperty(ref _localAddress, value))
                return;

            OnPropertyChanged(nameof(HasLocalAddress));
        }
    }

    public bool HasLocalAddress => _localAddress.Length > 0;

    // ===== 派生的按钮可用性 =====

    public bool CanEdit => !_isRunning;

    public bool CanSwitchRole => !_isRunning;

    public bool CanStart => !_isRunning;

    public bool CanStop => _isRunning;

    public bool CanRegenerateCode => _isHostMode && !_isRunning;

    // ===== 命令 =====

    private void RegenerateCode()
    {
        if (!CanRegenerateCode)
            return;

        HostCode = VRoomCode.Generate().Code;
    }

    private async Task StartAsync()
    {
        if (!CanStart)
            return;

        var code = _isHostMode ? _hostCode : _guestCode;

        // 房主没填码就自动生成一条（第一次进来不至于对着空框发愣）
        if (_isHostMode && string.IsNullOrWhiteSpace(code))
        {
            RegenerateCode();
            code = _hostCode;
        }

        // 信令服务器留空时走内置固定地址（见 VibrancyLinkService.DefaultSignalingServer）
        PunchFailed = false;
        LocalAddress = string.Empty;

        await _service.StartAsync(_isHostMode, code);
        PullStateFromService();
    }

    private async Task StopAsync()
    {
        await _service.StopAsync();
        PunchFailed = false;
        LocalAddress = string.Empty;
        PullStateFromService();
    }

    private void CopyCode()
    {
        var code = _isHostMode ? _hostCode : _guestCode;
        if (string.IsNullOrWhiteSpace(code))
            return;

        ShellActions.SetClipboard(code);
    }

    private void PasteCode()
    {
        if (!CanEdit)
            return;

        var text = ShellActions.GetClipboard();
        if (string.IsNullOrWhiteSpace(text))
            return;

        GuestCode = text.Trim();
    }

    private void CopyLocalAddress()
    {
        if (_localAddress.Length > 0)
            ShellActions.SetClipboard(_localAddress);
    }

    // ===== 服务状态同步 =====

    private void OnServiceChanged()
    {
        if (!_attached)
            return;

        var dispatcher = Ui.Dispatcher;
        if (dispatcher is null)
            return;

        if (dispatcher.CheckAccess())
            PullStateFromService();
        else
            dispatcher.Post(PullStateFromService);
    }

    private void PullStateFromService()
    {
        IsRunning = _service.IsRunning;
        StatusMessage = _service.StatusText;
        StatusLevel = _service.StatusLevel;
        PunchFailed = _service.PunchFailed;

        LocalAddress = _service.LocalPort > 0
            ? $"127.0.0.1:{_service.LocalPort}"
            : string.Empty;

        OnPropertyChanged(nameof(RttText));
    }

    /// <summary>延迟文案，给状态行末尾显示。</summary>
    public string RttText => _service.RttText;
}
