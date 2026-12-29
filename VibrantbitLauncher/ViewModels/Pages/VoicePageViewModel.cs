using System.Windows.Input;
using VibrancyLink;
using VibrancyLink.Voice;
using VibrantbitLauncher.Helpers;
using VibrantbitLauncher.Services;

namespace VibrantbitLauncher.ViewModels.Pages;

/// <summary>
/// 语音聊天页：支持两种语音模式 ——「语音码直连」（独立 V/ 语音码房间，自己的信令、打洞与加密隧道）
/// 与「EasyTier 虚拟网络」（跟随多人联机的虚拟网，不用语音码也不用打洞）。
/// 两种模式共用同一套音频会话与通话控制，同一时间只允许运行一种。
/// </summary>
public partial class VoicePageViewModel : ObservableObject
{
    private readonly VoiceLinkService _service;
    private readonly EasyTierVoiceService _easyTierVoice;
    private readonly EasyTierService _easyTier;
    private bool _attached;

    private bool _isHostMode = true;
    private string _hostCode = string.Empty;
    private string _guestCode = string.Empty;
    private string _signalingServer = SettingsService.Current.P2pSignalingServer;

    private bool _useEasyTier = SettingsService.Current.VoiceUseEasyTier;
    private bool _isRunning;
    private string _statusMessage = "未启动";
    private string _statusLevel = "Idle";
    private bool _punchFailed;

    public VoicePageViewModel(VoiceLinkService service, EasyTierVoiceService easyTierVoice, EasyTierService easyTier)
    {
        _service = service;
        _easyTierVoice = easyTierVoice;
        _easyTier = easyTier;

        var settings = SettingsService.Current;
        _isHostMode = settings.VoiceIsHost;
        _hostCode = settings.VoiceHostCode;
        _guestCode = settings.VoiceGuestCode;

        StartCommand = new RelayCommand(async () => await StartAsync());
        StopCommand = new RelayCommand(async () => await StopAsync());
        StartEasyTierCommand = new RelayCommand(StartEasyTier);
        StopEasyTierCommand = new RelayCommand(StopEasyTier);
        RegenerateCodeCommand = new RelayCommand(RegenerateCode);
        CopyCodeCommand = new RelayCommand(CopyCode);
        PasteCodeCommand = new RelayCommand(PasteCode);
        ToggleMicCommand = new RelayCommand(ToggleMic);
        ToggleDeafenCommand = new RelayCommand(ToggleDeafen);
        ToggleVoicePowerCommand = new RelayCommand(ToggleVoicePower);

        Attach();
    }

    /// <summary>挂上服务状态订阅并立刻同步一次（页面显示时调用）。</summary>
    public void Attach()
    {
        if (_attached)
            return;

        _attached = true;
        _service.Changed += OnServiceChanged;
        _easyTierVoice.Changed += OnServiceChanged;
        PullStateFromService();
    }

    /// <summary>摘掉服务状态订阅（页面隐藏/销毁时调用，避免旧页面实例不断累积）。</summary>
    public void Detach()
    {
        if (!_attached)
            return;

        _attached = false;
        _service.Changed -= OnServiceChanged;
        _easyTierVoice.Changed -= OnServiceChanged;
    }

    public RelayCommand StartCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand StartEasyTierCommand { get; }
    public RelayCommand StopEasyTierCommand { get; }
    public RelayCommand RegenerateCodeCommand { get; }
    public RelayCommand CopyCodeCommand { get; }
    public RelayCommand PasteCodeCommand { get; }
    public RelayCommand ToggleMicCommand { get; }
    public RelayCommand ToggleDeafenCommand { get; }
    public RelayCommand ToggleVoicePowerCommand { get; }

    // ===== 输入 =====

    public bool IsHostMode
    {
        get => _isHostMode;
        set
        {
            if (!SetProperty(ref _isHostMode, value))
                return;

            SettingsService.Current.VoiceIsHost = value;
            SettingsService.Save();
            OnPropertyChanged(nameof(CanRegenerateCode));
        }
    }

    public string HostCode
    {
        get => _hostCode;
        set
        {
            if (!SetProperty(ref _hostCode, value))
                return;

            SettingsService.Current.VoiceHostCode = value;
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

            SettingsService.Current.VoiceGuestCode = value;
            SettingsService.Save();
        }
    }

    /// <summary>与 P2P 直连共用同一个会合地址配置；房间 ID 由不同 HKDF 盐隔离。</summary>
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

    // ===== 语音模式 =====

    /// <summary>false = 语音码直连；true = EasyTier 虚拟网络。通话进行中不允许切换。</summary>
    public bool UseEasyTier
    {
        get => _useEasyTier;
        set
        {
            if (IsRunning || !SetProperty(ref _useEasyTier, value))
                return;

            SettingsService.Current.VoiceUseEasyTier = value;
            SettingsService.Save();

            OnPropertyChanged(nameof(IsP2PMode));
            OnPropertyChanged(nameof(IsEasyTierMode));
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(CanStartEasyTier));
            PullStateFromService();
        }
    }

    public bool IsP2PMode => !_useEasyTier;
    public bool IsEasyTierMode => _useEasyTier;
    public bool CanSwitchMode => !IsRunning;

    /// <summary>EasyTier 联机服务那一侧的网络状态（EasyTier 语音卡片用）。</summary>
    public string EasyTierNetworkText
    {
        get
        {
            if (!_easyTier.IsRunning)
                return "联机服务未启动：先到「多人」页启动服务";

            var ip = _easyTier.LocalVirtualIp;
            return string.IsNullOrWhiteSpace(ip)
                ? "正在加入虚拟网络…"
                : $"已进入虚拟网络（{ip}）";
        }
    }

    /// <summary>虚拟网络在线人数（含自己）；联机服务没启动时按 0 人显示。</summary>
    public string EasyTierOnlineText
    {
        get
        {
            if (!_easyTier.IsRunning)
                return "0 人在线";

            var peers = _easyTier.Peers.Count(p => !p.IsSelf && !string.IsNullOrWhiteSpace(p.Ipv4));
            return $"{1 + peers} 人在线";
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
            OnPropertyChanged(nameof(CanSwitchMode));
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(CanStop));
            OnPropertyChanged(nameof(CanStartEasyTier));
            OnPropertyChanged(nameof(CanStopEasyTier));
            OnPropertyChanged(nameof(CanRegenerateCode));
            OnPropertyChanged(nameof(CanUseVoice));
        }
    }

    public string StatusMessage
    {
        get => _statusMessage.Length > 0 ? _statusMessage : "未启动";
        private set => SetProperty(ref _statusMessage, value);
    }

    public string StatusLevel
    {
        get => _statusLevel;
        private set => SetProperty(ref _statusLevel, value);
    }

    public bool PunchFailed
    {
        get => _punchFailed;
        private set
        {
            if (!SetProperty(ref _punchFailed, value))
                return;

            OnPropertyChanged(nameof(ShowPunchWarning));
        }
    }

    /// <summary>只在语音码直连模式下提示打洞失败，EasyTier 模式不显示。</summary>
    public bool ShowPunchWarning => !_useEasyTier && _punchFailed;

    public string RttText => _useEasyTier ? _easyTierVoice.RttText : _service.RttText;

    public bool CanEdit => !IsRunning;
    public bool CanSwitchRole => !IsRunning;
    public bool CanStart => !IsRunning && !_useEasyTier;
    public bool CanStop => _service.IsRunning;
    public bool CanStartEasyTier => !IsRunning && _useEasyTier;
    public bool CanStopEasyTier => _easyTierVoice.IsRunning;
    public bool CanRegenerateCode => _isHostMode && !IsRunning;

    // ===== 命令 =====

    private void RegenerateCode()
    {
        if (!CanRegenerateCode)
            return;

        HostCode = VRoomCode.Generate().Code;
    }

    private async Task StartAsync()
    {
        if (!CanStart || _easyTierVoice.IsRunning)
            return;

        var code = _isHostMode ? _hostCode : _guestCode;

        if (_isHostMode && string.IsNullOrWhiteSpace(code))
        {
            RegenerateCode();
            code = _hostCode;
        }

        PunchFailed = false;
        await _service.StartAsync(_isHostMode, code);
        PullStateFromService();
    }

    private async Task StopAsync()
    {
        await _service.StopAsync();
        PunchFailed = false;
        PullStateFromService();
    }

    private void StartEasyTier()
    {
        if (!CanStartEasyTier || _service.IsRunning)
            return;

        _easyTierVoice.Start();
        PullStateFromService();
    }

    private void StopEasyTier()
    {
        _easyTierVoice.Stop();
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

    // ===== 通话控制 =====

    private VoiceSession Voice => _service.Voice;

    public bool CanUseVoice => Voice.IsSupported && (!_useEasyTier || _easyTierVoice.IsRunning);
    public bool MicMuted => Voice.MicMuted;
    public bool Deafened => Voice.Deafened;

    public double VoiceVolume
    {
        get => Voice.OutputVolume * 100;
        set
        {
            Voice.OutputVolume = value / 100;
            OnPropertyChanged(nameof(VoiceVolume));
            OnPropertyChanged(nameof(VoiceVolumeText));
        }
    }

    public double MicGain
    {
        get => Voice.InputGain * 100;
        set
        {
            Voice.InputGain = value / 100;
            OnPropertyChanged(nameof(MicGain));
            OnPropertyChanged(nameof(MicGainText));
        }
    }

    public string VoiceVolumeText => $"{Math.Round(Voice.OutputVolume * 100)}%";
    public string MicGainText => $"{Math.Round(Voice.InputGain * 100)}%";

    public string MicButtonText => Voice.MicMuted ? "取消静音" : "静音麦克风";
    public string DeafenButtonText => Voice.Deafened ? "恢复收听" : "关闭收听";
    public string VoicePowerButtonText => Voice.IsActive ? "关闭语音" : "开启语音";

    public string VoiceStatusText
    {
        get
        {
            if (!Voice.IsSupported)
                return "当前系统暂不支持内置语音（Windows 可用）";
            if (_useEasyTier && !_easyTierVoice.IsRunning)
                return "语音未启动";
            if (Voice.IsSpeaking)
                return "你正在说话";
            if (Voice.PeerSpeaking)
                return "对方正在说话";
            return Voice.StatusText;
        }
    }

    private void ToggleMic()
    {
        Voice.MicMuted = !Voice.MicMuted;
        NotifyVoice();
    }

    private void ToggleDeafen()
    {
        Voice.Deafened = !Voice.Deafened;
        NotifyVoice();
    }

    private void ToggleVoicePower()
    {
        if (!CanUseVoice)
            return;

        if (_useEasyTier)
            _easyTierVoice.SetVoiceEnabled(!Voice.IsActive);
        else
            _service.SetVoiceEnabled(!Voice.IsActive);

        NotifyVoice();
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
        IsRunning = _service.IsRunning || _easyTierVoice.IsRunning;
        StatusMessage = _useEasyTier ? _easyTierVoice.StatusText : _service.StatusText;
        StatusLevel = _useEasyTier ? _easyTierVoice.StatusLevel : _service.StatusLevel;
        PunchFailed = !_useEasyTier && _service.PunchFailed;

        OnPropertyChanged(nameof(RttText));
        OnPropertyChanged(nameof(ShowPunchWarning));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CanStartEasyTier));
        OnPropertyChanged(nameof(CanStopEasyTier));
        OnPropertyChanged(nameof(CanUseVoice));
        OnPropertyChanged(nameof(EasyTierNetworkText));
        OnPropertyChanged(nameof(EasyTierOnlineText));
        NotifyVoice();
    }

    private void NotifyVoice()
    {
        OnPropertyChanged(nameof(MicMuted));
        OnPropertyChanged(nameof(Deafened));
        OnPropertyChanged(nameof(MicButtonText));
        OnPropertyChanged(nameof(DeafenButtonText));
        OnPropertyChanged(nameof(VoicePowerButtonText));
        OnPropertyChanged(nameof(VoiceStatusText));
        OnPropertyChanged(nameof(VoiceVolumeText));
        OnPropertyChanged(nameof(VoiceVolume));
        OnPropertyChanged(nameof(MicGainText));
        OnPropertyChanged(nameof(MicGain));
        OnPropertyChanged(nameof(CanUseVoice));
    }
}
