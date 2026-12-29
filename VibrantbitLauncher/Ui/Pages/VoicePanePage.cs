using System.ComponentModel;
using VibrantbitLauncher.ViewModels.Pages;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 联机聊天页里的「语音聊天」子页：支持语音码直连与 EasyTier 虚拟网络两种语音模式。
/// 父页 <see cref="VoicePage"/> 负责外侧子侧边栏与本子页的显示切换。
///
/// <para>
/// 文字类状态走绑定；代码只管 TextBox 回填、状态圆点着色、滑条同步与控件事件转命令。
/// </para>
/// </summary>
public sealed class VoicePanePage : ShellPage
{
    private readonly VoicePageViewModel _vm;

    private readonly TextBox _serverBox;
    private readonly TextBox _hostCodeBox;
    private readonly TextBox _guestCodeBox;
    private readonly RadioButton _hostRadio;
    private readonly RadioButton _guestRadio;
    private readonly RadioButton _p2pModeRadio;
    private readonly RadioButton _easyTierModeRadio;
    private readonly Border _statusDot;
    private readonly Slider _voiceVolumeSlider;
    private readonly Slider _micGainSlider;

    /// <summary>正在回填控件：这时控件事件不该反写 ViewModel。</summary>
    private bool _syncing;

    public VoicePanePage()
    {
        _vm = new VoicePageViewModel(
            AppServices.VoiceLink ?? throw new InvalidOperationException("语音聊天服务未就绪"),
            AppServices.EasyTierVoice ?? throw new InvalidOperationException("EasyTier 语音服务未就绪"),
            AppServices.EasyTier ?? throw new InvalidOperationException("联机内核服务未就绪"));

        Load("Ui.Pages.VoicePane.xaml", _vm);

        _serverBox = Find<TextBox>("ServerBox");
        _hostCodeBox = Find<TextBox>("hostCodeBox");
        _guestCodeBox = Find<TextBox>("guestCodeBox");
        _hostRadio = Find<RadioButton>("hostRadio");
        _guestRadio = Find<RadioButton>("guestRadio");
        _p2pModeRadio = Find<RadioButton>("p2pModeRadio");
        _easyTierModeRadio = Find<RadioButton>("easyTierModeRadio");
        _statusDot = Find<Border>("statusDot");
        _voiceVolumeSlider = Find<Slider>("voiceVolumeSlider");
        _micGainSlider = Find<Slider>("micGainSlider");

        _serverBox.TextChanged += OnServerEdited;
        _hostCodeBox.TextChanged += OnHostCodeEdited;
        _guestCodeBox.TextChanged += OnGuestCodeEdited;
        _hostRadio.Changed += OnHostRadio;
        _guestRadio.Changed += OnGuestRadio;
        _p2pModeRadio.Changed += OnP2PModeRadio;
        _easyTierModeRadio.Changed += OnEasyTierModeRadio;
        _voiceVolumeSlider.ValueChanged += OnVolumeChanged;
        _micGainSlider.ValueChanged += OnGainChanged;
        _vm.PropertyChanged += OnVmChanged;

        SyncAll();
    }

    public override void OnShown()
    {
        _vm.Attach();
        SyncAll();
    }

    public override void OnHidden()
    {
        // 只摘服务订阅，不摘 _vm.PropertyChanged：切回来时页面还是同一个实例，
        // 若在这里解绑又没有在 OnShown 重绑，状态就不会再刷新了。
        _vm.Detach();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e) => Ui.Post(SyncAll);

    private void SyncAll()
    {
        _syncing = true;

        try
        {
            SetText(_serverBox, _vm.SignalingServer);
            SetText(_hostCodeBox, _vm.HostCode);
            SetText(_guestCodeBox, _vm.GuestCode);

            _hostRadio.IsChecked = _vm.IsHostMode;
            _guestRadio.IsChecked = !_vm.IsHostMode;
            _p2pModeRadio.IsChecked = _vm.IsP2PMode;
            _easyTierModeRadio.IsChecked = _vm.IsEasyTierMode;

            _statusDot.Background = _vm.StatusLevel switch
            {
                "Ready" => Theme.Current.Success,
                "Busy" => Theme.Current.Warning,
                "Danger" => Theme.Current.Danger,
                _ => Theme.Current.Hairline
            };

            _voiceVolumeSlider.Value = _vm.VoiceVolume;
            _micGainSlider.Value = _vm.MicGain;
        }
        finally
        {
            _syncing = false;
        }
    }

    private static void SetText(TextBox box, string? text)
    {
        text ??= string.Empty;
        if (!string.Equals(box.Text, text, StringComparison.Ordinal))
            box.Text = text;
    }

    // ===== 输入回写 =====

    private void OnServerEdited(string text)
    {
        if (!_syncing)
            _vm.SignalingServer = text.Trim();
    }

    private void OnHostCodeEdited(string text)
    {
        if (!_syncing)
            _vm.HostCode = text;
    }

    private void OnGuestCodeEdited(string text)
    {
        if (!_syncing)
            _vm.GuestCode = text;
    }

    private void OnHostRadio(bool value)
    {
        if (_syncing || !value)
            return;

        _vm.IsHostMode = true;
        SyncAll();
    }

    private void OnGuestRadio(bool value)
    {
        if (_syncing || !value)
            return;

        _vm.IsHostMode = false;
        SyncAll();
    }

    private void OnP2PModeRadio(bool value)
    {
        if (_syncing || !value)
            return;

        _vm.UseEasyTier = false;
        SyncAll();
    }

    private void OnEasyTierModeRadio(bool value)
    {
        if (_syncing || !value)
            return;

        _vm.UseEasyTier = true;
        SyncAll();
    }

    private void OnVolumeChanged(double value)
    {
        if (!_syncing)
            _vm.VoiceVolume = value;
    }

    private void OnGainChanged(double value)
    {
        if (!_syncing)
            _vm.MicGain = value;
    }

    // ===== 命令转发 =====

    private void OnStart() => _vm.StartCommand.Execute(null);
    private void OnStop() => _vm.StopCommand.Execute(null);
    private void OnStartEasyTier() => _vm.StartEasyTierCommand.Execute(null);
    private void OnStopEasyTier() => _vm.StopEasyTierCommand.Execute(null);
    private void OnRegenerateCode() => _vm.RegenerateCodeCommand.Execute(null);
    private void OnCopyCode() => _vm.CopyCodeCommand.Execute(null);
    private void OnPasteCode() => _vm.PasteCodeCommand.Execute(null);
    private void OnToggleMic() => _vm.ToggleMicCommand.Execute(null);
    private void OnToggleDeafen() => _vm.ToggleDeafenCommand.Execute(null);
    private void OnToggleVoicePower() => _vm.ToggleVoicePowerCommand.Execute(null);
}
