using System.ComponentModel;
using VibrantbitLauncher.Helpers;
using VibrantbitLauncher.Models;
using VibrantbitLauncher.Services;
using VibrantbitLauncher.ViewModels.Pages;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// P2P 直连页（VibrancyLink）：与「多人联机」（EasyTier）页并列、互不干扰。
///
/// <para>
/// 文字类状态走绑定；代码只管三件事：TextBox 回填、状态圆点着色、控件事件转命令。
/// </para>
/// </summary>
public sealed class VibrancyLinkPage : ShellPage
{
    private readonly VibrancyLinkPageViewModel _vm;

    private readonly TextBox _serverBox;
    private readonly TextBox _hostCodeBox;
    private readonly TextBox _guestCodeBox;
    private readonly RadioButton _hostRadio;
    private readonly RadioButton _guestRadio;
    private readonly Border _statusDot;
    private readonly Border _lanModDot;
    private readonly ComboBox _instanceCombo;
    private readonly ComboBox _partyInstanceBox;
    private readonly TextBox _partyCodeBox;
    private readonly TextBlock _partyStatusText;

    private List<GameInstance> _partyInstances = new();
    private bool _partyBusy;

    /// <summary>正在回填控件：这时控件事件不该反写 ViewModel。</summary>
    private bool _syncing;

    public VibrancyLinkPage()
    {
        _vm = new VibrancyLinkPageViewModel(
            AppServices.VibrancyLink ?? throw new InvalidOperationException("P2P 联机服务未就绪"));

        Load("Ui.Pages.VibrancyLinkPage.xaml", _vm);

        _serverBox = Find<TextBox>("ServerBox");
        _hostCodeBox = Find<TextBox>("hostCodeBox");
        _guestCodeBox = Find<TextBox>("guestCodeBox");
        _hostRadio = Find<RadioButton>("hostRadio");
        _guestRadio = Find<RadioButton>("guestRadio");
        _statusDot = Find<Border>("statusDot");
        _lanModDot = Find<Border>("lanModDot");
        _instanceCombo = Find<ComboBox>("InstanceCombo");
        _partyInstanceBox = Find<ComboBox>("partyInstanceBox");
        _partyCodeBox = Find<TextBox>("partyCodeBox");
        _partyStatusText = Find<TextBlock>("partyStatusText");

        _serverBox.TextChanged += OnServerEdited;
        _hostCodeBox.TextChanged += OnHostCodeEdited;
        _guestCodeBox.TextChanged += OnGuestCodeEdited;
        _hostRadio.Changed += OnHostRadio;
        _guestRadio.Changed += OnGuestRadio;
        _instanceCombo.SelectionChanged += OnInstancePicked;
        _vm.PropertyChanged += OnVmChanged;
        _vm.LanMod.PropertyChanged += OnLanModChanged;
        _vm.LanMod.Instances.CollectionChanged += OnLanModInstancesChanged;

        SyncAll();
        RefreshPartyInstances();
    }

    public override void OnShown()
    {
        _vm.Attach();
        _vm.LanMod.Refresh();
        SyncAll();
        RefreshPartyInstances();
    }

    public override void OnHidden()
    {
        _vm.Detach();
        _vm.PropertyChanged -= OnVmChanged;
        _vm.LanMod.PropertyChanged -= OnLanModChanged;
        _vm.LanMod.Instances.CollectionChanged -= OnLanModInstancesChanged;
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e) => Ui.Post(SyncAll);
    private void OnLanModChanged(object? sender, PropertyChangedEventArgs e) => Ui.Post(SyncAll);
    private void OnLanModInstancesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        => Ui.Post(SyncInstances);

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

            _statusDot.Background = _vm.StatusLevel switch
            {
                "Ready" => Theme.Current.Success,
                "Busy" => Theme.Current.Warning,
                "Danger" => Theme.Current.Danger,
                _ => Theme.Current.Hairline
            };

            _lanModDot.Background = _vm.LanMod.LanModStatusLevel switch
            {
                "Ready" => Theme.Current.Success,
                "Busy" => Theme.Current.Warning,
                _ => Theme.Current.Danger
            };

            SyncInstances();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SyncInstances()
    {
        var instances = _vm.LanMod.Instances.ToList();

        if (_instanceCombo.Items.Count != instances.Count)
        {
            _instanceCombo.Items.Clear();
            foreach (var instance in instances)
                _instanceCombo.Items.Add(instance.DisplayName);
        }

        var index = _vm.LanMod.SelectedInstance is { } selected
            ? instances.FindIndex(i => i.Id == selected.Id)
            : -1;

        if (_instanceCombo.SelectedIndex != index)
            _instanceCombo.SelectedIndex = index;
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

    /// <summary>两个单选框同组，点中的那个才会传 true（另一个会先被取消勾选）。</summary>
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

    private void OnInstancePicked(int index)
    {
        if (_syncing || index < 0 || index >= _vm.LanMod.Instances.Count)
            return;

        _vm.LanMod.SelectedInstance = _vm.LanMod.Instances[index];
    }

    // ===== 命令转发 =====

    private void OnStart() => _vm.StartCommand.Execute(null);
    private void OnStop() => _vm.StopCommand.Execute(null);
    private void OnRegenerateCode() => _vm.RegenerateCodeCommand.Execute(null);
    private void OnCopyCode() => _vm.CopyCodeCommand.Execute(null);
    private void OnPasteCode() => _vm.PasteCodeCommand.Execute(null);
    private void OnCopyLocalAddress() => _vm.CopyLocalAddressCommand.Execute(null);
    private void OnGoEasyTier() => _vm.GoEasyTierCommand.Execute(null);
    private void OnInstallLanMod() => _vm.LanMod.InstallLanModCommand.Execute(null);

    // ===== 同玩一键开房 =====

    private void RefreshPartyInstances()
    {
        _partyInstances = GameInstanceHelper.GetInstances();
        _partyInstanceBox.Items.Clear();
        foreach (var instance in _partyInstances)
            _partyInstanceBox.Items.Add(instance.DisplayName);

        var preferred = _vm.LanMod.SelectedInstance?.Id;
        var index = preferred is { Length: > 0 }
            ? _partyInstances.FindIndex(i => string.Equals(i.Id, preferred, StringComparison.OrdinalIgnoreCase))
            : -1;
        _partyInstanceBox.SelectedIndex = index >= 0 ? index : 0;
    }

    private GameInstance? SelectedPartyInstance
    {
        get
        {
            var i = _partyInstanceBox.SelectedIndex;
            return i >= 0 && i < _partyInstances.Count ? _partyInstances[i] : null;
        }
    }

    private void SetPartyStatus(string text) => _partyStatusText.Text = text;

    /// <summary>房主：生成包含 V/ 房间码和配装清单的同玩邀请，并复制到剪贴板。</summary>
    private async void OnCreatePartyInvite()
    {
        if (_partyBusy)
            return;

        var instance = SelectedPartyInstance;
        if (instance is null)
        {
            SetPartyStatus("先选一个要开房的实例。");
            return;
        }

        _partyBusy = true;
        SetPartyStatus($"正在读取「{instance.Id}」的模组清单…");
        try
        {
            var invite = await PartyInviteService.CreateAsync(instance.Id, _vm.HostCode);
            ShellActions.SetClipboard(PartyInviteService.Encode(invite));

            _vm.IsHostMode = true;
            _vm.HostCode = invite.RoomCode;
            SyncAll();

            SetPartyStatus($"同玩邀请已复制（{invite.Mods.Count} 个模组，联机码 {invite.RoomCode}）。"
                + "发给朋友后点「启动直连」，进游戏按 Esc → 对局域网开放。");
            AppServices.Notifications?.Success("同玩邀请码已复制到剪贴板", "同玩一键开房");
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "生成同玩邀请失败");
            SetPartyStatus("生成失败：" + FriendlyError.Describe(ex));
        }
        finally
        {
            _partyBusy = false;
        }
    }

    /// <summary>房客：解析邀请 → 对比配装 → 询问是否补齐 → 自动连上房间。</summary>
    private async void OnJoinPartyInvite()
    {
        if (_partyBusy)
            return;

        var text = (_partyCodeBox.Text ?? string.Empty).Trim();
        if (text.Length == 0)
            text = (ShellActions.GetClipboard() ?? string.Empty).Trim();

        if (text.Length == 0)
        {
            SetPartyStatus("先把好友发来的同玩邀请码粘进来，或直接复制后点这个按钮。");
            return;
        }

        if (!PartyInviteService.TryParse(text, out var invite, out var error) || invite is null)
        {
            SetPartyStatus(error ?? "同玩邀请码读不出来。");
            return;
        }

        // 优先挑与房主游戏版本一致的本地实例，否则退回当前选中的实例。
        var target = _partyInstances.FirstOrDefault(i =>
            string.Equals(
                ModDependencyResolver.TryGetGameVersion(i.Id),
                invite.Minecraft,
                StringComparison.OrdinalIgnoreCase))
            ?? SelectedPartyInstance;

        if (target is null)
        {
            SetPartyStatus("还没有安装任何 Minecraft 实例，请先去下载页装一个。");
            return;
        }

        _partyBusy = true;
        SetPartyStatus("正在对比两边的版本与模组…");
        try
        {
            var diff = await PartyInviteService.CompareAsync(invite, target.Id);
            SetPartyStatus(diff.Describe());

            Dialog.Show(
                "同玩配装对比",
                diff.Describe(),
                result =>
                {
                    if (result == DialogResult.Primary)
                        _ = JoinAndStartAsync(invite, diff);
                },
                new DialogButton("先不加入", DialogResult.Cancel, ButtonKind.Standard),
                new DialogButton("补齐并连接", DialogResult.Primary, ButtonKind.Primary));
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "同玩邀请对比失败");
            SetPartyStatus("对比失败：" + FriendlyError.Describe(ex));
        }
        finally
        {
            _partyBusy = false;
        }
    }

    private async Task JoinAndStartAsync(PartyInvite invite, PartyInviteDiff diff)
    {
        try
        {
            if (diff.Missing.Count > 0)
            {
                SetPartyStatus($"正在补齐 {diff.Missing.Count} 个缺失模组…");
                var plan = await PartyInviteService.BuildInstallPlanAsync(diff);
                var (installed, failures) = await ModDependencyInstaller.InstallAsync(plan);
                SetPartyStatus($"已补装 {installed} 个模组"
                    + (failures.Count > 0 ? $"，{failures.Count} 个需要手动安装" : string.Empty)
                    + "，正在启动直连…");
            }

            _vm.IsHostMode = false;
            _vm.GuestCode = invite.RoomCode;
            if (!string.IsNullOrWhiteSpace(invite.SignalingServer))
                _vm.SignalingServer = invite.SignalingServer;
            SyncAll();

            _vm.StartCommand.Execute(null);
            AppServices.Notifications?.Success("已按房主邀请启动直连", "同玩一键开房");
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "按同玩邀请加入失败");
            SetPartyStatus("加入失败：" + FriendlyError.Describe(ex));
        }
    }
}
