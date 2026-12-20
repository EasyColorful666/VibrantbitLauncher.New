using System.Collections.Specialized;
using System.ComponentModel;
using MinecraftLaunch.Base.Models.Authentication;
using User = VibrantbitLauncher.ViewModels.Pages.User;
using YggdrasilAccount = MinecraftLaunch.Base.Models.Authentication.YggdrasilAccount;
using VibrantbitLauncher.Services;
using VibrantbitLauncher.ViewModels.Pages;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 账户页：左上是所有账户的卡片轮播（左右箭头切换，整轨滑动 + 淡入），
/// 轮播下方是当前启动身份的 hero 卡；右栏是三种登录方式。
/// </summary>
public sealed class AccountPage : ShellPage
{
    private readonly AccountPageViewModel _vm;
    private readonly AccountCarousel _carousel = new();
    private readonly Grid _carouselRow;
    private readonly Button _prevButton;
    private readonly Button _nextButton;
    private readonly TextBlock _emptyHint;
    private readonly CheckBox _autoLogin;
    private readonly Border _heroAvatarRing;
    private readonly IconView _heroAvatarFallback;

    /// <summary>当前订阅了 PropertyChanged 的账户（换肤后要重建卡片刷新头像）。</summary>
    private readonly List<User> _observed = new();

    public AccountPage()
    {
        // 页面级 VM：构造时就会去读已保存的账户
        _vm = new AccountPageViewModel();

        Load("Ui.Pages.AccountPage.xaml", _vm);

        _carouselRow = Find<Grid>("carouselRow");
        _prevButton = Find<Button>("prevUserButton");
        _nextButton = Find<Button>("nextUserButton");
        _emptyHint = Find<TextBlock>("EmptyHint");
        _autoLogin = Find<CheckBox>("AutoLoginCheck");
        _heroAvatarRing = Find<Border>("heroAvatarRing");
        _heroAvatarFallback = Find<IconView>("heroAvatarFallback");

        var host = Find<Grid>("carouselHost");
        _carousel.VerticalAlignment = VAlign.Top;
        host.Add(_carousel);

        _prevButton.Click += () => StepCarousel(-1);
        _nextButton.Click += () => StepCarousel(1);

        _autoLogin.IsChecked = _vm.AutoLoginLastAccount;
        _autoLogin.Changed += value => _vm.AutoLoginLastAccount = value;

        _vm.Users.CollectionChanged += OnUsersChanged;
        _vm.PropertyChanged += OnVmChanged;

        SyncCarousel();
    }

    public override void OnShown()
    {
        _vm.LoadCommand.Execute(null);
        SyncCarousel();
    }

    public override void OnHidden()
    {
        _vm.PropertyChanged -= OnVmChanged;
        _vm.Users.CollectionChanged -= OnUsersChanged;

        foreach (var user in _observed)
            user.PropertyChanged -= OnUserChanged;
        _observed.Clear();
    }

    private void OnUsersChanged(object? sender, NotifyCollectionChangedEventArgs e) => Ui.Post(SyncCarousel);

    private void OnUserChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(User.ImagePath) or nameof(User.FullSkinPath))
            Ui.Post(SyncCarousel);
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AccountPageViewModel.CurrentUser)
            or nameof(AccountPageViewModel.HasUsers)
            or nameof(AccountPageViewModel.SelectedSkinPath))
        {
            Ui.Post(SyncCarousel);
            return;
        }

        // VM 里 Users 是可整体替换的（SetProperty），换掉之后旧集合的 CollectionChanged
        // 就与页面脱钩了 —— 登录成功往里加账户，轮播纹丝不动。重新挂一次。
        if (e.PropertyName == nameof(AccountPageViewModel.Users))
        {
            _vm.Users.CollectionChanged -= OnUsersChanged;
            _vm.Users.CollectionChanged += OnUsersChanged;
            Ui.Post(SyncCarousel);
        }
    }

    //  ==================== 轮播同步  ====================

    private void SyncCarousel()
    {
        // 登录回调可能在后台线程把账户加进集合，统一收回到 UI 线程再改界面。
        if (!Ui.IsUiThread)
        {
            Ui.Post(SyncCarousel);
            return;
        }

        var snapshot = _vm.Users.ToList();

        foreach (var user in _observed)
            user.PropertyChanged -= OnUserChanged;
        _observed.Clear();

        foreach (var user in snapshot)
        {
            user.PropertyChanged += OnUserChanged;
            _observed.Add(user);
        }

        var keep = _carousel.Count == 0 ? 0 : Math.Clamp(_carousel.Index, 0, Math.Max(0, snapshot.Count - 1));

        var cards = new List<Element>(snapshot.Count);
        foreach (var user in snapshot)
            cards.Add(BuildCard(user));

        _carousel.SetCards(cards, keep);
        UpdateChrome(snapshot.Count);
    }

    private void UpdateChrome(int count)
    {
        _carouselRow.IsVisible = count > 0;
        _emptyHint.IsVisible = count == 0;
        _prevButton.IsEnabled = count > 1;
        _nextButton.IsEnabled = count > 1;

        // 头像圈：有当前身份时是强调色，没登录时退成一条灰线 + 一个自绘的头肩剪影。
        var theme = Theme.Current;
        var has = _vm.CurrentUser is not null;
        _heroAvatarRing.BorderBrush = has ? theme.Accent : theme.Hairline;
        _heroAvatarFallback.IsVisible = !has;
        _heroAvatarFallback.Foreground = theme.TextTertiary;
    }

    private void StepCarousel(int delta)
    {
        if (!_carousel.Step(delta))
            return;

        _prevButton.IsEnabled = _carousel.Count > 1;
        _nextButton.IsEnabled = _carousel.Count > 1;
    }

    //  ==================== 单张账户卡  ====================

    private static string GetAccountUuid(Account account) => account switch
    {
        MicrosoftAccount ms => ms.Uuid.ToString(),
        YggdrasilAccount yg => yg.Uuid.ToString(),
        OfflineAccount off => off.Uuid.ToString(),
        _ => string.Empty
    };

    private Element BuildCard(User user)
    {
        var theme = Theme.Current;
        var selected = user.IsSelected;

        //  ── 头像：环色跟「当前使用」走  ──
        var avatarRing = new Border
        {
            Width = 92,
            Height = 92,
            CornerRadius = 999,
            BorderThickness = new Thickness(2),
            BorderBrush = selected ? theme.Accent : theme.Hairline,
            VerticalAlignment = VAlign.Center
        };
        avatarRing.Child = new Image
        {
            Width = 88,
            Height = 88,
            CornerRadius = 999,
            Stretch = ImageStretch.UniformToFill,
            SourcePath = user.ImagePath
        };

        //  ── 文字信息 ──
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        statusRow.Add(new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = 999,
            Background = selected ? theme.Accent : theme.TextTertiary,
            VerticalAlignment = VAlign.Center
        });
        statusRow.Add(new TextBlock(selected ? "当前使用中" : "未在使用", 12, selected)
        {
            Foreground = selected ? theme.Accent : theme.TextTertiary,
            VerticalAlignment = VAlign.Center
        });

        var name = new TextBlock(string.IsNullOrWhiteSpace(user.Name) ? "未命名账户" : user.Name, theme.FontTitle, true)
        {
            MaxLines = 1,
            Ellipsis = true
        };

        var typeText = new TextBlock(user.TypeDisplay, 12);
        typeText.AddClass("caption");
        var typeChip = new Border(typeText, 0, 999)
        {
            HorizontalAlignment = HAlign.Left
        };
        typeChip.AddClass("chip");

        var uuid = GetAccountUuid(user.Account);
        var idText = new TextBlock(string.IsNullOrEmpty(uuid) ? "本机账户" : $"账户 ID · {uuid}", 12)
        {
            MaxLines = 1,
            Ellipsis = true
        };
        idText.AddClass("caption");

        var info = new StackPanel { Spacing = 6, VerticalAlignment = VAlign.Center };
        info.Add(statusRow);
        info.Add(name);

        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        chips.Add(typeChip);
        info.Add(chips);
        info.Add(idText);

        var main = new Grid("Auto", "Auto,*");
        main.ColumnSpacing = 18;
        Grid.SetColumn(avatarRing, 0);
        Grid.SetColumn(info, 1);
        main.Add(avatarRing);
        main.Add(info);

        //  ── 操作按钮：右下角一排 ──
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HAlign.Right
        };

        if (!selected)
        {
            var use = new Button("切换")
            {
                Kind = ButtonKind.Primary,
                Padding = new Thickness(14, 7)
            };
            use.AddClass("primary");
            use.Click += () => OnUseUser(user);
            actions.Add(use);
        }

        var skin = new Button("换肤")
        {
            Kind = ButtonKind.Subtle,
            Padding = new Thickness(14, 7)
        };
        skin.AddClass("subtle");
        skin.Click += () => user.SkinCommand?.Execute(user.Account);
        actions.Add(skin);

        var delete = new Button("删除")
        {
            Kind = ButtonKind.Danger,
            Padding = new Thickness(14, 7),
            ToolTip = "从列表中移除这个账户"
        };
        delete.AddClass("danger");
        delete.Click += () => user.DeleteCommand?.Execute(user.Account);
        actions.Add(delete);

        var root = new Grid("*,Auto", "*");
        Grid.SetRow(main, 0);
        Grid.SetRow(actions, 1);
        root.Add(main);
        root.Add(actions);

        var card = new Border(root, 20, theme.RadiusL)
        {
            ClipToBounds = true
        };
        card.AddClass("card");
        ThemePainter.Apply(card);

        // Apply 会按类把描边刷回 hairline：当前账户再补一圈强调色，一眼看出轮到谁
        if (selected)
            card.BorderBrush = theme.Accent;

        return card;
    }

    //  ==================== 操作  ====================

    private void OnMicrosoft() => _vm.AuthenticateMicrosoftCommand.Execute(null);

    private void OnYggdrasil() => _vm.AuthenticateYggdrasilCommand.Execute(null);

    private void OnOffline() => _vm.AuthenticateOfflineCommand.Execute(null);

    /// <summary>轮播卡上的「切换」：把当前启动身份换成这个账户。</summary>
    private void OnUseUser(User user)
    {
        user.SelectedCommand?.Execute(user.Account);
        SyncCarousel();
    }

    /// <summary>当前身份 hero 卡上的「更换皮肤」：按选中态找到属于它的那一条。</summary>
    private void OnSkinOfCurrent()
    {
        var current = _vm.Users.FirstOrDefault(u => u.IsSelected);
        current?.SkinCommand?.Execute(current.Account);
    }
}
