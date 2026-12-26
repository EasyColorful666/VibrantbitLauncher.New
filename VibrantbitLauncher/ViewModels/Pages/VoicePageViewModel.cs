using System.Windows.Input;
using VibrancyLink;
using VibrancyLink.Voice;
using VibrantbitLauncher.Helpers;
using VibrantbitLauncher.Services;

namespace VibrantbitLauncher.ViewModels.Pages;

/// <summary>
/// 独立 P2P 语音页：与「P2P 直连」并列但完全解耦 ——
/// 自己一套 V/ 语音码、信令报名、UDP 打洞与 AES-GCM 加密隧道，
/// 不开游戏联机房也能单独开麦，两个房间同时开也互不抢槽位。
/// </summary>
public partial class VoicePageViewModel : ObservableObject
{
    private readonly VoiceLinkService _service;
    private bool _attached;

    private bool _isHostMode = true;
    private string _hostCode = string.Empty;
    private string _guestCode = string.Empty;
    private string _signalingServer = SettingsService.Current.P2pSignalingServer;

    private bool _isRunning;
    private string _statusMessage = "未启动";
    private string _statusLevel = "Idle";
    private bool _punchFailed;

    public VoicePageViewModel(VoiceLinkService service)
    {
        _service = service;

        var settings = SettingsService.Current;
        _isHostMode = settings.VoiceIsHost;
        _hostCode = settings.VoiceHostCode;
        _guestCode = settings.VoiceGuestCode;

        StartCommand = new RelayCommand(async () => await StartAsync());
        StopCommand = new RelayCommand(async () => await StopAsync());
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
            OnPropertyChanged(nameof(CanRegenerateCode));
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
        private set => SetProperty(ref _punchFailed, value);
    }

    public string RttText => _service.RttText;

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

    public bool CanUseVoice => Voice.IsSupported;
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
        IsRunning = _service.IsRunning;
        StatusMessage = _service.StatusText;
        StatusLevel = _service.StatusLevel;
        PunchFailed = _service.PunchFailed;

        OnPropertyChanged(nameof(RttText));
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
    }
}
