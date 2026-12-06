using System.Collections.Specialized;
using System.ComponentModel;
using VibrantbitLauncher.Services;
using VibrantbitLauncher.ViewModels.Pages;

namespace VibrantbitLauncher.Pages;

/// <summary>账户页：微软 / 外置 / 离线三种登录方式，以及已有的身份卡片。</summary>
public sealed class AccountPage : ShellPage
{
    private readonly AccountPageViewModel _vm;
    private readonly ListView _list;
    private readonly TextBlock _emptyHint;
    private readonly CheckBox _autoLogin;
    private readonly Border _heroAvatarRing;
    private readonly IconView _heroAvatarFallback;

    public AccountPage()
    {
        // 页面级 VM：构造时就会去读已保存的账户
        _vm = new AccountPageViewModel();

        Load("Ui.Pages.AccountPage.xaml", _vm);

        _list = Find<ListView>("UserList");
        _emptyHint = Find<TextBlock>("EmptyHint");
        _autoLogin = Find<CheckBox>("AutoLoginCheck");
        _heroAvatarRing = Find<Border>("heroAvatarRing");
        _heroAvatarFallback = Find<IconView>("heroAvatarFallback");

        _autoLogin.IsChecked = _vm.AutoLoginLastAccount;
        _autoLogin.Changed += value => _vm.AutoLoginLastAccount = value;

        _vm.Users.CollectionChanged += OnUsersChanged;
        _vm.PropertyChanged += OnVmChanged;

        SyncList();
    }

    public override void OnShown()
    {
        _vm.LoadCommand.Execute(null);
        SyncList();
    }

    public override void OnHidden() => _vm.PropertyChanged -= OnVmChanged;

    private void OnUsersChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncList();

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AccountPageViewModel.CurrentUser)
            or nameof(AccountPageViewModel.HasUsers))
        {
            Ui.Post(SyncList);
            return;
        }

        // VM 里 Users 是可整体替换的（SetProperty），换掉之后旧集合的 CollectionChanged
        // 就与页面脱钩了 —— 登录成功往里加账户，列表纹丝不动。重新挂一次。
        if (e.PropertyName == nameof(AccountPageViewModel.Users))
        {
            _vm.Users.CollectionChanged -= OnUsersChanged;
            _vm.Users.CollectionChanged += OnUsersChanged;
            Ui.Post(SyncList);
        }
    }

    private void SyncList()
    {
        // 登录回调可能在后台线程把账户加进集合，统一收回到 UI 线程再改列表。
        if (!Ui.IsUiThread)
        {
            Ui.Post(SyncList);
            return;
        }

        var snapshot = _vm.Users.ToList();

        _list.Items.Clear();
        foreach (var user in snapshot)
            _list.Items.Add(user);

        _list.Refresh();
        _emptyHint.IsVisible = snapshot.Count == 0;

        // 头像圈：有当前身份时是强调色，没登录时退成一条灰线 + 一个自绘的头肩剪影。
        // 以前没登录这里是个纯空圈，看着像头像没加载出来。
        var theme = Theme.Current;
        var has = _vm.CurrentUser is not null;
        _heroAvatarRing.BorderBrush = has ? theme.Accent : theme.Hairline;
        _heroAvatarFallback.IsVisible = !has;
        _heroAvatarFallback.Foreground = theme.TextTertiary;
    }

    private static User? Row(object sender)
        => sender is Element element ? element.ResolveDataContext() as User : null;

    private void OnMicrosoft() => _vm.AuthenticateMicrosoftCommand.Execute(null);

    private void OnYggdrasil() => _vm.AuthenticateYggdrasilCommand.Execute(null);

    private void OnOffline() => _vm.AuthenticateOfflineCommand.Execute(null);

    /// <summary>当前身份那张大卡上的「更换皮肤」：按选中态找到属于它的那一条。</summary>
    private void OnSkinOfCurrent()
    {
        var current = _vm.Users.FirstOrDefault(u => u.IsSelected);
        if (current is null)
            return;

        current.SkinCommand?.Execute(current.Account);
    }

    private void OnUseUser(object sender)
    {
        if (Row(sender) is not { } user)
            return;

        user.SelectedCommand?.Execute(user.Account);
        SyncList();
    }

    private void OnSkin(object sender)
    {
        if (Row(sender) is not { } user)
            return;

        user.SkinCommand?.Execute(user.Account);
    }

    private void OnDeleteUser(object sender)
    {
        if (Row(sender) is not { } user)
            return;

        user.DeleteCommand?.Execute(user.Account);
    }
}
