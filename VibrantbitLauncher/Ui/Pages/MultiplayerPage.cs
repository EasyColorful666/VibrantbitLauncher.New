using System.Collections.Specialized;
using System.ComponentModel;
using MinecraftLaunch.Base.Models.Network;
using VibrantbitLauncher.Services;
using VibrantbitLauncher.ViewModels.Pages;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 多人联机页：EasyTier 房间的搭 / 加 / 停，以及把联机模组装进某个实例。
///
/// <para>
/// 文字类状态一律走绑定（<c>{Binding StatusText}</c> 等），代码只管三件事：
/// ① 把集合塞进列表（框架的 <c>ListView.Items</c> 不跟 ObservableCollection 联动）；
/// ② 把「等级字符串」翻成颜色（圆点）；
/// ③ 把控件事件转成 ViewModel 的命令。
/// </para>
/// </summary>
public sealed class MultiplayerPage : ShellPage
{
    private readonly MultiplayerPageViewModel _vm;

    private readonly TextBox _relayBox;
    private readonly TextBox _hostKeyBox;
    private readonly TextBox _guestKeyBox;
    private readonly CheckBox _terracottaCheck;
    private readonly Border _statusDot;
    private readonly Border _lanModDot;
    private readonly RadioButton _hostRadio;
    private readonly RadioButton _guestRadio;
    private readonly ToggleSwitch _keepAliveSwitch;
    private readonly TextBlock _keepAliveText;
    private readonly ComboBox _instanceCombo;
    private readonly ListView _peerList;

    /// <summary>正在把状态回填到控件：这时控件事件不该反写 ViewModel。</summary>
    private bool _syncing;

    public MultiplayerPage()
    {
        _vm = new MultiplayerPageViewModel(
            AppServices.EasyTier ?? throw new InvalidOperationException("联机内核服务未就绪"),
            AppServices.LanRoom ?? throw new InvalidOperationException("房间桥接未就绪"));

        Load("Ui.Pages.MultiplayerPage.xaml", _vm);

        _relayBox = Find<TextBox>("RelayBox");
        _hostKeyBox = Find<TextBox>("HostKeyBox");
        _guestKeyBox = Find<TextBox>("GuestKeyBox");
        _terracottaCheck = Find<CheckBox>("TerracottaCheck");
        _statusDot = Find<Border>("statusDot");
        _lanModDot = Find<Border>("lanModDot");
        _hostRadio = Find<RadioButton>("hostRadio");
        _guestRadio = Find<RadioButton>("guestRadio");
        _keepAliveSwitch = Find<ToggleSwitch>("keepAliveSwitch");
        _keepAliveText = Find<TextBlock>("keepAliveText");
        _instanceCombo = Find<ComboBox>("InstanceCombo");
        _peerList = Find<ListView>("peerList");

        _relayBox.TextChanged += OnRelayEdited;
        _hostKeyBox.TextChanged += OnHostKeyEdited;
        _guestKeyBox.TextChanged += OnGuestKeyEdited;
        _terracottaCheck.Changed += OnTerracottaChanged;
        _keepAliveSwitch.Toggled += OnKeepAliveToggled;
        _hostRadio.Changed += OnHostRadio;
        _guestRadio.Changed += OnGuestRadio;
        _instanceCombo.SelectionChanged += OnInstancePicked;

        _vm.Peers.CollectionChanged += OnPeersChanged;
        _vm.Instances.CollectionChanged += OnInstancesChanged;
        _vm.PropertyChanged += OnVmChanged;

        SyncAll();
    }

    public override void OnShown()
    {
        _vm.InitializeCommand.Execute(null);
        SyncAll();
    }

    public override void OnHidden() => _vm.PropertyChanged -= OnVmChanged;

    // ===== 状态回灌 =====

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e) => Ui.Post(SyncAll);

    private void OnPeersChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncPeers();

    private void OnInstancesChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncInstances();

    private void SyncAll()
    {
        _syncing = true;
        try
        {
            SyncKey();
            SyncRole();
            SyncToggles();
            SyncDots();
        }
        finally
        {
            _syncing = false;
        }

        SyncPeers();
        SyncInstances();
    }

    private void SyncKey()
    {
        // 只在真的不同时写：TextBox.Text 每次赋值都会重排光标，跟输入抢就跳字。
        SetText(_hostKeyBox, _vm.HostKey);
        SetText(_guestKeyBox, _vm.GuestKey);
        SetText(_relayBox, _vm.RelayServer);
    }

    private static void SetText(TextBox box, string? text)
    {
        text ??= string.Empty;
        if (!string.Equals(box.Text, text, StringComparison.Ordinal))
            box.Text = text;
    }

    private void SyncRole()
    {
        _hostRadio.IsChecked = _vm.IsHostMode;
        _guestRadio.IsChecked = !_vm.IsHostMode;
    }

    private void SyncToggles()
    {
        _terracottaCheck.IsChecked = _vm.IsTerracottaCompat;

        _keepAliveSwitch.IsOn = _vm.KeepAliveOnExit;
        _keepAliveText.Text = _vm.KeepAliveOnExit
            ? "退出启动器后联机继续运行"
            : "退出启动器时断开联机";
    }

    private void SyncDots()
    {
        _statusDot.Background = _vm.StatusLevel switch
        {
            "Ready" => Theme.Current.Success,
            "Busy" => Theme.Current.Warning,
            _ => Theme.Current.Danger
        };

        _lanModDot.Background = _vm.LanModStatusLevel switch
        {
            "Ready" => Theme.Current.Success,
            "Busy" => Theme.Current.Warning,
            _ => Theme.Current.Danger
        };
    }

    private void SyncPeers()
    {
        _peerList.Items.Clear();
        foreach (var peer in _vm.Peers)
            _peerList.Items.Add(peer);

        _peerList.Refresh();
    }

    private void SyncInstances()
    {
        var instances = _vm.Instances.ToList();

        if (_instanceCombo.Items.Count != instances.Count)
        {
            _instanceCombo.Items.Clear();
            foreach (var instance in instances)
                _instanceCombo.Items.Add(instance.DisplayName);
        }

        var index = _vm.SelectedInstance is { } selected
            ? instances.FindIndex(i => i.Id == selected.Id)
            : -1;

        if (_instanceCombo.SelectedIndex != index)
            _instanceCombo.SelectedIndex = index;
    }

    // ===== 控件事件 =====

    private void OnRelayEdited(string text)
    {
        if (_syncing)
            return;

        _vm.RelayServer = text.Trim();
    }

    private void OnHostKeyEdited(string text)
    {
        if (_syncing)
            return;

        _vm.HostKey = text;
    }

    private void OnGuestKeyEdited(string text)
    {
        if (_syncing)
            return;

        _vm.GuestKey = text;
    }

    private void OnTerracottaChanged(bool value)
    {
        if (!_syncing)
            _vm.IsTerracottaCompat = value;
    }

    private void OnKeepAliveToggled(bool value)
    {
        if (_syncing)
            return;

        _vm.KeepAliveOnExit = value;
        SyncToggles();
    }

    /// <summary>
    /// 身份的互斥由 ViewModel 一处改：两个单选框同组时，点「房主」会先取消「房客」的勾选，
    /// 两个 setter 都会被调一次 —— 这里只把「用户主动点中的那个」传下去。
    /// </summary>
    private void OnHostRadio(bool value)
    {
        if (_syncing || !value)
            return;

        _vm.IsHostMode = true;
        SyncRole();
    }

    private void OnGuestRadio(bool value)
    {
        if (_syncing || !value)
            return;

        _vm.IsHostMode = false;
        SyncRole();
    }

    private void OnInstancePicked(int index)
    {
        if (_syncing || index < 0 || index >= _vm.Instances.Count)
            return;

        _vm.SelectedInstance = _vm.Instances[index];
    }

    // ===== 命令转发 =====

    private void OnDownloadCore() => _vm.DownloadCoreCommand.Execute(null);

    private void OnRestartElevated() => _vm.RestartElevatedCommand.Execute(null);

    private void OnStart() => _vm.StartServiceCommand.Execute(null);

    private void OnStop() => _vm.StopServiceCommand.Execute(null);

    private void OnRegenerateKey() => _vm.RegenerateKeyCommand.Execute(null);

    private void OnCopyKey() => _vm.CopyTextCommand.Execute(_vm.CurrentKey);

    private void OnPasteKey() => _vm.PasteGuestKeyCommand.Execute(null);

    private void OnCopyLocalIp() => _vm.CopyTextCommand.Execute(_vm.LocalVirtualIp);

    private void OnCopyRemoteIp() => _vm.CopyTextCommand.Execute(_vm.RemotePeerIp);

    private void OnInstallLanMod() => _vm.InstallLanModCommand.Execute(null);

    /// <summary>成员行里的「复制 IP」：行是自己建出来的，得从数据上下文里取那一条。</summary>
    private void OnCopyPeerIp(Element sender)
    {
        if (sender.ResolveDataContext() is EasyTierPeer peer)
            _vm.CopyTextCommand.Execute(peer.Ipv4);
    }
}
