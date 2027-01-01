using MinecraftLaunch.Base.Models.Authentication;
using MinecraftLaunch.Base.Models.Authentication.Yggdrasil;
using MinecraftLaunch.Base.Models.Game;
using MinecraftLaunch.Components.Authenticator;
using MinecraftLaunch.Components.Provider;
using Vibrant.UI;
using VibrantbitLauncher.Helpers;
using VibrantbitLauncher.Localization;
using VibrantbitLauncher.Models;
using VibrantbitLauncher.ViewModels.Windows;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 首次使用三步快速设置：账户 → 游戏 → 个性化。
///
/// <para>
/// 顶部是带进度线的步骤条，下方是单步内容；每一步都能「跳过」，也能回头点步骤条改。
/// 所有改动沿用设置页同一套落盘与应用入口，因此这里选完立刻生效，不另设「保存」按钮。
/// 完成或跳过最后一步后由 Shell 播页面转场切回启动主页。
/// </para>
/// </summary>
public sealed class QuickSetupPage : ShellPage
{
    private static readonly string[] StepNames = { "账户", "游戏", "个性化" };
    private static readonly string[] ThemeKeys = { "Light", "Dark", "System" };
    private static readonly string[] ThemeLabels = { "亮色", "暗色", "跟随系统" };
    private static readonly string[] WallpaperNames = { "草地", "暮色", "峡谷", "雪原" };
    private static readonly string[] WallpaperPaths = { "/Assets/bg1.jpg", "/Assets/bg2.jpg", "/Assets/bg3.jpg", "/Assets/bg4.jpg" };

    private static readonly AccentPreset[] Accents =
    {
        new("默认蓝", "#FF0078D4", "#FF00B7C3"),
        new("海洋青", "#FF0F6E56", "#FF5DCAA5"),
        new("森林绿", "#FF3B6D11", "#FF97C459"),
        new("紫罗兰", "#FF534AB7", "#FFAFA9EC"),
        new("玫瑰粉", "#FF993556", "#FFED93B1"),
        new("落日橙", "#FFBA7517", "#FFEF9F27"),
        new("石榴红", "#FFA32D2D", "#FFE24B4A"),
        new("靛青蓝", "#FF185FA5", "#FF85B7EB"),
    };

    /// <summary>主题 / 语言切换会重建页面，记住当前停在哪一步。</summary>
    private static int _step;
    private static int _maxReached;

    private readonly StepBar _stepBar;
    private readonly ScrollViewer _scroll;
    private readonly Grid _contentHost;
    private readonly Button _back;
    private readonly Button _skip;
    private readonly Button _next;
    private readonly StepFade _fade = new();

    public QuickSetupPage()
    {
        // 截图自检用：VBL_QUICKSTEP=1 直接停在游戏步，VBL_ACCT=1/2 预选微软 / 外置账户表单。
        if (int.TryParse(Environment.GetEnvironmentVariable("VBL_QUICKSTEP"), out var probeStep) && probeStep is >= 0 and <= 2)
        {
            _step = probeStep;
            _maxReached = Math.Max(_maxReached, probeStep);
        }
        if (int.TryParse(Environment.GetEnvironmentVariable("VBL_ACCT"), out var probeKind) && probeKind is >= 0 and <= 2)
            _accountKind = probeKind;

        var theme = Theme.Current;
        var shell = new Border { Background = theme.Canvas };
        var layout = new Grid("44,Auto,*,Auto", "*");
        shell.Child = layout;
        Root = shell;

        var drag = new Border { Height = 44, IsWindowDragHandle = true };
        Grid.SetRow(drag, 0);
        layout.Add(drag);

        _stepBar = new StepBar
        {
            Height = 84,
            Margin = new Thickness(0, 8, 0, 4),
            HorizontalAlignment = HAlign.Center,
            Width = 480
        };
        _stepBar.StepSelected += i => GoTo(i);
        Grid.SetRow(_stepBar, 1);
        layout.Add(_stepBar);

        _contentHost = new Grid { Margin = new Thickness(40, 8, 40, 24) };
        _scroll = new ScrollViewer { Child = _contentHost };
        Grid.SetRow(_scroll, 2);
        layout.Add(_scroll);

        var footer = new Grid("1,Auto", "*,Auto")
        {
            Margin = new Thickness(40, 0, 40, 22)
        };
        var rule = new Border { Height = 1, Background = theme.Hairline, Margin = new Thickness(0, 14, 0, 14) };
        Grid.SetRow(rule, 0);
        Grid.SetColumnSpan(rule, 2);
        footer.Add(rule);

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _back = new Button(Localize.T("上一步"), ButtonKind.Subtle) { Padding = new Thickness(14, 8) };
        _back.Click += () => GoTo(_step - 1);
        left.Add(_back);

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HAlign.Right
        };
        _skip = new Button(Localize.T("跳过"), ButtonKind.Standard) { Padding = new Thickness(16, 8) };
        _skip.Click += () =>
        {
            if (_step >= StepNames.Length - 1)
                AppServices.Shell?.FinishOnboarding();
            else
                GoTo(_step + 1);
        };
        _next = new Button(Localize.T("下一步"), ButtonKind.Primary, () =>
        {
            if (_step >= StepNames.Length - 1)
                AppServices.Shell?.FinishOnboarding();
            else
                GoTo(_step + 1);
        })
        {
            Padding = new Thickness(20, 8),
            Bold = true
        };
        right.Add(_skip);
        right.Add(_next);

        Grid.SetRow(left, 1);
        Grid.SetColumn(left, 0);
        Grid.SetRow(right, 1);
        Grid.SetColumn(right, 1);
        footer.Add(left);
        footer.Add(right);

        Grid.SetRow(footer, 3);
        layout.Add(footer);

        // 0 尺寸的方向性淡入驱动器：切步骤时内容左右滑入，不是生硬替换。
        _fade.HitTestMode = HitTestMode.None;
        layout.Add(_fade);

        ThemePainter.Apply(Root);

        _stepBar.SetStep(_step, instant: true);
        _stepBar.MaxReached = _maxReached;
        ShowStep(instant: true);
    }

    private void GoTo(int target)
    {
        if (target < 0 || target >= StepNames.Length || target == _step)
            return;

        var dir = target > _step ? 1 : -1;
        _step = target;
        _maxReached = Math.Max(_maxReached, target);
        _stepBar.MaxReached = _maxReached;
        _stepBar.SetStep(target, instant: false);
        ShowStep(instant: false, dir);
    }

    private void ShowStep(bool instant, int dir = 1)
    {
        _fade.Land();
        _contentHost.Clear();

        var view = _step switch
        {
            0 => BuildAccountStep(),
            1 => BuildGameStep(),
            _ => BuildPersonalStep()
        };
        _contentHost.Add(view);

        _back.IsVisible = _step > 0;
        _skip.Text = Localize.T(_step >= StepNames.Length - 1 ? "跳过引导" : "跳过这一步");
        _next.Text = Localize.T(_step >= StepNames.Length - 1 ? "进入启动器" : "下一步");

        if (!instant)
            _fade.Play(view, dir);
    }

    // ===== 第 1 步：账户 =====

    private static int _accountKind;

    private Element BuildAccountStep()
    {
        var stack = StepShell(
            Localize.T("你用什么身份进游戏？"),
            Localize.T("选择一种添加方式：离线账户立刻能玩，微软账户与外置账户可进正版和第三方服务器。"));

        var saved = new List<Account>();
        saved.AddRange(SettingsService.Current.MicrosoftAccounts);
        saved.AddRange(SettingsService.Current.YggdrasilAccounts);
        saved.AddRange(SettingsService.Current.OfflineAccounts);

        if (saved.Count > 0)
        {
            var card = CardBody();
            card.Add(new TextBlock(Localize.T("已保存的账户"), 13, bold: true)
            {
                Foreground = Theme.Current.TextSecondary
            });

            var selected = SettingsService.Current.SelectedAccountUuid;
            foreach (var account in saved.Take(5))
            {
                var active = string.Equals(account.Uuid.ToString(), selected, StringComparison.OrdinalIgnoreCase);
                var kind = account switch
                {
                    MicrosoftAccount => Localize.T("微软账户"),
                    YggdrasilAccount => Localize.T("外置账户"),
                    _ => Localize.T("离线账户")
                };
                var row = new Button
                {
                    Content = RowContent(account.Name, active ? Localize.T("使用中") : kind, active),
                    Padding = new Thickness(12, 9),
                    CornerRadius = 10,
                    Kind = active ? ButtonKind.Primary : ButtonKind.Subtle,
                    HorizontalAlignment = HAlign.Stretch
                };
                row.Click += () =>
                {
                    SelectAccount(account);
                    Ui.Post(() => ShowStep(instant: true));
                };
                card.Add(row);
            }

            stack.Add(Frame(card));
        }

        var add = CardBody();
        add.Add(new TextBlock(Localize.T("添加账户"), 13, bold: true)
        {
            Foreground = Theme.Current.TextSecondary
        });

        var kinds = new[] { Localize.T("离线账户"), Localize.T("微软账户"), Localize.T("外置账户") };
        var kindRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        for (var i = 0; i < kinds.Length; i++)
        {
            var index = i;
            var button = new Button(kinds[i], index == _accountKind ? ButtonKind.Primary : ButtonKind.Standard)
            {
                Padding = new Thickness(16, 7),
                CornerRadius = 999
            };
            button.Click += () =>
            {
                if (_accountKind == index)
                    return;

                _accountKind = index;
                ShowStep(instant: false);
            };
            kindRow.Add(button);
        }
        add.Add(kindRow);

        add.Add(_accountKind switch
        {
            1 => BuildMicrosoftForm(),
            2 => BuildYggdrasilForm(),
            _ => BuildOfflineForm()
        });

        stack.Add(Frame(add));
        return stack;
    }

    private static void SelectAccount(Account account)
    {
        // MainModel 是启动与身份卡的数据源：只写配置的 uuid 不会立即生效，
        // 必须把同一个账户实例同步过去（与账户页 Selected 一致）。
        MainWindowViewModel.MainModel.Account = account;
        MainWindowViewModel.MainModel.IsMicrosoftAccount = account is MicrosoftAccount;
        SettingsService.SetSelectedAccount(account.Uuid.ToString());
    }

    private Element BuildOfflineForm()
    {
        var body = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 8,
            Margin = new Thickness(0, 4, 0, 0)
        };
        body.Add(new TextBlock(Localize.T("输入一个玩家名，立刻就能开始；不需要密码，也随时可以补登正版账户。"), 12)
        {
            Foreground = Theme.Current.TextTertiary,
            Wrap = TextWrap.Wrap,
            MaxWidth = 480
        });

        var nameBox = new TextBox
        {
            PlaceholderText = Localize.T("输入玩家名（3–16 位字母、数字或下划线）"),
            Width = 280,
            HorizontalAlignment = HAlign.Left
        };

        var create = new Button(Localize.T("创建并选用"), ButtonKind.Primary)
        {
            Padding = new Thickness(16, 8),
            Bold = true
        };
        void TryCreate()
        {
            var name = nameBox.Text?.Trim() ?? string.Empty;
            if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z0-9_]{3,16}$"))
            {
                AppServices.Notifications?.Warning(Localize.T("玩家名需要 3–16 位字母、数字或下划线"));
                return;
            }

            try
            {
                var profile = new OfflineAuthenticator().Authenticate(name);
                SettingsService.SaveOfflineAccount(profile);
                SelectAccount(profile);

                var skin = SkinService.TryReadDefaultSteveSkin();
                if (skin is not null)
                    SkinService.SaveLocalSkin(profile.Uuid.ToString(), skin);

                AppServices.Notifications?.Success(Localize.Tf("已创建离线身份：{0}", name));
                Ui.Post(() => ShowStep(instant: true));
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "快速设置创建离线账户失败");
                AppServices.Notifications?.Warning(Localize.T("创建失败，请换一个玩家名再试"));
            }
        }

        create.Click += TryCreate;
        nameBox.Submitted += TryCreate;

        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        strip.Add(nameBox);
        strip.Add(create);
        body.Add(strip);
        return body;
    }

    private Element BuildMicrosoftForm()
    {
        var body = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 10,
            Margin = new Thickness(0, 4, 0, 0)
        };
        body.Add(new TextBlock(Localize.T("会打开浏览器，输入一次性代码完成登录；登录后就能进入正版服务器。"), 12)
        {
            Foreground = Theme.Current.TextTertiary,
            Wrap = TextWrap.Wrap,
            MaxWidth = 480
        });

        const string IdleLabel = "登录微软账户";
        var login = new Button(Localize.T(IdleLabel), ButtonKind.Primary)
        {
            Padding = new Thickness(18, 8),
            Bold = true,
            HorizontalAlignment = HAlign.Left
        };
        login.Click += async () =>
        {
            if (!login.IsEnabled)
                return;

            void SetBusy(bool busy)
            {
                login.IsEnabled = !busy;
                login.Text = Localize.T(busy ? "正在登录…" : IdleLabel);
                login.InvalidateMeasure();
            }

            SetBusy(true);
            try
            {
                var account = await SignInMicrosoftAsync();
                if (account is null)
                {
                    SetBusy(false);
                    return;
                }

                SelectAccount(account);
                AppServices.Notifications?.Success(Localize.Tf("已登录微软账户：{0}", account.Name));
                ShowStep(instant: true);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "快速设置微软账户登录失败");
                SetBusy(false);
                AppServices.Notifications?.Warning(Localize.Tf("微软登录失败：{0}", ex.Message));
            }
        };
        body.Add(login);
        return body;
    }

    private static async Task<MicrosoftAccount?> SignInMicrosoftAsync()
    {
        // 这款启动器在 Microsoft 注册的公开客户端 AppID（与账户页 / 启动流程保持一致）
        var authenticator = new MicrosoftAuthenticator("cfe4f2b4-c447-4f87-bc87-a4ccdae73007");
        var prompt = DeviceCodeDialog.Show(
            Localize.T("微软登录"),
            Localize.T("启动器会申请一个一次性代码，登录期间请保持这个窗口打开。"));

        try
        {
            var authTask = Task.Run(async () =>
            {
                return await authenticator.DeviceFlowAuthAsync(dc =>
                {
                    Ui.Post(() => prompt.SetCode(dc.UserCode, dc.VerificationUrl));
                });
            });

            _ = authTask.ContinueWith(_ => Ui.Post(() => prompt.Finish(false)), TaskScheduler.Default);

            if (!await prompt.WaitAsync())
            {
                _ = authTask.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                return null;
            }

            var token = await authTask;
            var account = await authenticator.AuthenticateAsync(token);
            await TrySaveMicrosoftSkinAsync(account);
            SettingsService.SaveMicrosoftAccount(account);
            return account;
        }
        catch (TaskCanceledException)
        {
            return null;
        }
        finally
        {
            Ui.Post(() => prompt.Finish(false));
        }
    }

    private static async Task TrySaveMicrosoftSkinAsync(MicrosoftAccount account)
    {
        try
        {
            var resDir = Path.Combine(AppContext.BaseDirectory, "res");
            if (!Directory.Exists(resDir))
                Directory.CreateDirectory(resDir);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var stream = await SkinProvider.GetMicrosoftSkinDataAsync(account, cts.Token);
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, cts.Token);
            var bytes = ms.ToArray();
            SkinService.WriteHeadBitmap(Path.Combine(resDir, $"{account.Uuid}.png"), bytes);
            File.WriteAllBytes(Path.Combine(resDir, $"{account.Uuid}_full.png"), bytes);
        }
        catch (Exception ex)
        {
            // 皮肤只是外观，拉不到不影响登录成功
            Serilog.Log.Warning(ex, "快速设置获取微软账户皮肤失败，改用默认头像");
        }
    }

    private Element BuildYggdrasilForm()
    {
        var body = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 8,
            Margin = new Thickness(0, 4, 0, 0)
        };
        body.Add(new TextBlock(Localize.T("连接第三方认证服务器（如 LittleSkin），填服务器地址和账号密码。"), 12)
        {
            Foreground = Theme.Current.TextTertiary,
            Wrap = TextWrap.Wrap,
            MaxWidth = 480
        });

        var serverBox = new TextBox
        {
            PlaceholderText = Localize.T("认证服务器地址"),
            Width = 320,
            HorizontalAlignment = HAlign.Left
        };
        var emailBox = new TextBox
        {
            PlaceholderText = Localize.T("邮箱或用户名"),
            Width = 320,
            HorizontalAlignment = HAlign.Left
        };
        var passwordBox = new PasswordBox
        {
            PlaceholderText = Localize.T("密码"),
            Width = 320,
            HorizontalAlignment = HAlign.Left
        };
        body.Add(serverBox);
        body.Add(emailBox);
        body.Add(passwordBox);

        const string IdleLabel = "登录外置账户";
        var login = new Button(Localize.T(IdleLabel), ButtonKind.Primary)
        {
            Padding = new Thickness(18, 8),
            Bold = true,
            HorizontalAlignment = HAlign.Left,
            Margin = new Thickness(0, 4, 0, 0)
        };
        login.Click += async () =>
        {
            if (!login.IsEnabled)
                return;

            void SetBusy(bool busy)
            {
                login.IsEnabled = !busy;
                login.Text = Localize.T(busy ? "正在登录…" : IdleLabel);
                login.InvalidateMeasure();
            }

            var server = serverBox.Text?.Trim() ?? string.Empty;
            var email = emailBox.Text?.Trim() ?? string.Empty;
            var password = passwordBox.Text ?? string.Empty;
            if (server.Length == 0 || email.Length == 0 || password.Length == 0)
            {
                AppServices.Notifications?.Warning(Localize.T("请填写完整的服务器地址、邮箱和密码"));
                return;
            }

            SetBusy(true);
            try
            {
                var authenticator = new YggdrasilAuthenticator(server, email, password);
                var profiles = await authenticator.AuthenticateAsync();
                var account = profiles.FirstOrDefault() as YggdrasilAccount
                    ?? throw new InvalidOperationException(Localize.T("认证服务器没有返回可用账户"));

                await TrySaveYggdrasilSkinAsync(account);
                SettingsService.SaveYggdrasilAccount(account);
                SelectAccount(account);
                AppServices.Notifications?.Success(Localize.Tf("已登录外置账户：{0}", account.Name));
                ShowStep(instant: true);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "快速设置外置账户登录失败");
                SetBusy(false);
                AppServices.Notifications?.Warning(Localize.Tf("外置登录失败：{0}", ex.Message));
            }
        };
        body.Add(login);
        return body;
    }

    private static async Task TrySaveYggdrasilSkinAsync(YggdrasilAccount account)
    {
        try
        {
            var resDir = Path.Combine(AppContext.BaseDirectory, "res");
            if (!Directory.Exists(resDir))
                Directory.CreateDirectory(resDir);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var stream = await SkinProvider.GetYggdrasilSkinDataAsync(account, cts.Token);
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, cts.Token);
            var bytes = ms.ToArray();
            SkinService.WriteHeadBitmap(Path.Combine(resDir, $"{account.Uuid}.png"), bytes);
            File.WriteAllBytes(Path.Combine(resDir, $"{account.Uuid}_full.png"), bytes);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "快速设置获取外置账户皮肤失败，改用默认头像");
        }
    }

    private static Element RowContent(string name, string tag, bool active)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VAlign.Center
        };
        var label = new TextBlock(name, 14, bold: true);
        label.Foreground = active ? Theme.Current.OnAccent : Theme.Current.TextPrimary;
        var badge = new TextBlock(tag, 12)
        {
            Foreground = active ? Theme.Current.OnAccent.Fade(0.8) : Theme.Current.TextTertiary,
            VerticalAlignment = VAlign.Center
        };
        row.Add(label);
        row.Add(badge);
        return row;
    }

    // ===== 第 2 步：游戏 =====

    private Element BuildGameStep()
    {
        var stack = StepShell(
            Localize.T("准备好运行环境"),
            Localize.T("挑一个可用的 Java 和游戏目录；进启动器后就能直接安装版本、开始游戏。"));

        var card = CardBody();

        var javaCard = new StackPanel { Spacing = 8 };
        var javaLabel = new TextBlock(Localize.T("Java 运行时"), 13, bold: true)
        {
            Foreground = Theme.Current.TextSecondary
        };
        javaCard.Add(javaLabel);

        var javaList = new List<JavaEntry>();
        var combo = new ComboBox { Width = 320, Placeholder = Localize.T("未检测到 Java") };
        var syncing = false;

        void Fill(IReadOnlyList<JavaEntry> list)
        {
            syncing = true;
            javaList.Clear();
            combo.Items.Clear();
            foreach (var j in list)
            {
                javaList.Add(j);
                combo.Items.Add(string.IsNullOrWhiteSpace(j.JavaVersion)
                    ? j.JavaPath
                    : $"{j.JavaVersion} · {j.JavaPath}");
            }

            var current = MainWindowViewModel.MainModel.JavaPath;
            if (!string.IsNullOrWhiteSpace(current)
                && javaList.All(j => !string.Equals(j.JavaPath, current, StringComparison.OrdinalIgnoreCase)))
            {
                var manual = new JavaEntry { JavaPath = current, JavaVersion = Localize.T("（手动指定）"), Is64bit = true };
                javaList.Add(manual);
                combo.Items.Add($"{manual.JavaVersion} · {manual.JavaPath}");
            }

            combo.SelectedIndex = string.IsNullOrWhiteSpace(current) ? -1
                : javaList.FindIndex(j => string.Equals(j.JavaPath, current, StringComparison.OrdinalIgnoreCase));
            syncing = false;
        }

        combo.SelectionChanged += i =>
        {
            if (syncing || i < 0 || i >= javaList.Count)
                return;

            SettingsService.SetJavaPath(javaList[i].JavaPath);
            AppServices.Notifications?.Success(Localize.T("Java 路径已更新"));
        };

        var javaStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        javaStrip.Add(combo);
        var browse = new Button(Localize.T("浏览"), ButtonKind.Subtle) { Padding = new Thickness(14, 8) };
        browse.Click += async () =>
        {
            var path = AppServices.FilePicker is { } picker
                ? await picker.PickFileAsync(Localize.T("选择 java 可执行文件"), "*")
                : null;
            if (string.IsNullOrWhiteSpace(path))
                return;

            SettingsService.SetJavaPath(path);
            Fill(javaList.ToList());
        };
        javaStrip.Add(browse);
        javaCard.Add(javaStrip);
        card.Add(javaCard);

        var dirLabel = new TextBlock(Localize.T("游戏目录"), 13, bold: true)
        {
            Foreground = Theme.Current.TextSecondary,
            Margin = new Thickness(0, 14, 0, 0)
        };
        card.Add(dirLabel);

        var dirText = new TextBlock(SettingsService.ResolveMinecraftFolder(), 12)
        {
            Foreground = Theme.Current.TextTertiary,
            Wrap = TextWrap.Wrap,
            MaxWidth = 480
        };
        card.Add(dirText);

        var dirBtn = new Button(Localize.T("更换目录"), ButtonKind.Subtle)
        {
            Padding = new Thickness(14, 7),
            HorizontalAlignment = HAlign.Left,
            Margin = new Thickness(0, 6, 0, 0)
        };
        dirBtn.Click += async () =>
        {
            var path = AppServices.FilePicker is { } picker
                ? await picker.PickFolderAsync(Localize.T("选择游戏目录"))
                : null;
            if (string.IsNullOrWhiteSpace(path))
                return;

            SettingsService.SetMinecraftFolder(path);
            dirText.Text = SettingsService.ResolveMinecraftFolder();
        };
        card.Add(dirBtn);

        stack.Add(Frame(card));

        _ = LoadAsync();
        return stack;

        async Task LoadAsync()
        {
            try
            {
                Fill(await JavaHelper.FindAllJavasAsync());
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "快速设置读取 Java 列表失败");
            }
        }
    }

    // ===== 第 3 步：个性化 =====

    private Element BuildPersonalStep()
    {
        var stack = StepShell(
            Localize.T("定下你喜欢的样子"),
            Localize.T("先挑一套顺眼的，之后随时可以在「设置」里换回来。"));

        var settings = SettingsService.Current;

        // 明暗主题
        var themeCard = CardBody();
        themeCard.Add(new TextBlock(Localize.T("明暗主题"), 13, bold: true)
        {
            Foreground = Theme.Current.TextSecondary
        });
        var themeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        var currentTheme = string.IsNullOrEmpty(settings.Theme) ? "Light" : settings.Theme;
        for (var i = 0; i < ThemeKeys.Length; i++)
        {
            var key = ThemeKeys[i];
            var selected = string.Equals(currentTheme, key, StringComparison.OrdinalIgnoreCase);
            var button = new Button(Localize.T(ThemeLabels[i]),
                selected ? ButtonKind.Primary : ButtonKind.Standard)
            {
                Padding = new Thickness(16, 7),
                CornerRadius = 999
            };
            button.Click += () =>
            {
                settings.Theme = key;
                SettingsService.Save();
                SettingsService.ApplyAppearance();
                Ui.Post(() => ShowStep(instant: true));
            };
            themeRow.Add(button);
        }
        themeCard.Add(themeRow);
        stack.Add(Frame(themeCard));

        // 强调色
        var accentCard = CardBody();
        accentCard.Add(new TextBlock(Localize.T("强调色"), 13, bold: true)
        {
            Foreground = Theme.Current.TextSecondary
        });
        var accentGrid = new Grid { RowSpacing = 8, ColumnSpacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        for (var c = 0; c < 4; c++)
            accentGrid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var r = 0; r < 2; r++)
            accentGrid.RowDefinitions.Add(new RowDefinition());

        for (var i = 0; i < Accents.Length; i++)
        {
            var preset = Accents[i];
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Add(new Border(null, 0, 6)
            {
                Width = 12,
                Height = 12,
                Background = preset.PrimaryColor,
                VerticalAlignment = VAlign.Center
            });
            content.Add(new TextBlock(Localize.T(preset.Name), 12) { VerticalAlignment = VAlign.Center });

            var selected = !settings.AccentFollowsWallpaper
                && string.Equals(settings.AccentColor, preset.Primary, StringComparison.OrdinalIgnoreCase);
            var button = new Button
            {
                Content = content,
                Padding = new Thickness(10, 6),
                CornerRadius = 999,
                HorizontalAlignment = HAlign.Left,
                Kind = selected ? ButtonKind.Primary : ButtonKind.Standard
            };
            button.Click += () =>
            {
                settings.AccentFollowsWallpaper = false;
                settings.AccentColor = preset.Primary;
                settings.AccentColorEnd = preset.GradientEnd;
                SettingsService.Save();
                SettingsService.ApplyAccentChange();
            };
            Grid.SetRow(button, i / 4);
            Grid.SetColumn(button, i % 4);
            accentGrid.Add(button);
        }
        accentCard.Add(accentGrid);
        stack.Add(Frame(accentCard));

        // 背景
        var bgCard = CardBody();
        bgCard.Add(new TextBlock(Localize.T("启动器背景"), 13, bold: true)
        {
            Foreground = Theme.Current.TextSecondary
        });
        var bgRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        var bgChoices = new List<string> { "无" };
        bgChoices.AddRange(WallpaperNames);
        bgChoices.Add("流光");

        var currentBg = string.Equals(settings.BackgroundMode, "Image", StringComparison.OrdinalIgnoreCase)
            ? Array.FindIndex(WallpaperPaths, p => string.Equals(p, settings.BackgroundImagePath, StringComparison.OrdinalIgnoreCase)) + 1
            : string.Equals(settings.BackgroundMode, "Dynamic", StringComparison.OrdinalIgnoreCase)
                ? WallpaperNames.Length + 1
                : 0;

        for (var i = 0; i < bgChoices.Count; i++)
        {
            var idx = i;
            var button = new Button(Localize.T(bgChoices[i]),
                idx == currentBg ? ButtonKind.Primary : ButtonKind.Standard)
            {
                Padding = new Thickness(12, 7),
                CornerRadius = 999
            };
            button.Click += () =>
            {
                if (idx == 0)
                {
                    settings.BackgroundMode = "None";
                }
                else if (idx <= WallpaperNames.Length)
                {
                    settings.BackgroundImagePath = WallpaperPaths[idx - 1];
                    settings.BackgroundMode = "Image";
                }
                else
                {
                    settings.DynamicWallpaperId = "flow";
                    settings.BackgroundMode = "Dynamic";
                }

                SettingsService.Save();
                SettingsService.ApplyBackground();
            };
            bgRow.Add(button);
        }
        bgCard.Add(bgRow);
        stack.Add(Frame(bgCard));

        return stack;
    }

    // ===== 小工具 =====

    private static StackPanel StepShell(string title, string desc)
    {
        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 14,
            MaxWidth = 560,
            HorizontalAlignment = HAlign.Center
        };
        stack.Add(new TextBlock(title, Theme.Current.FontTitle, bold: true));
        stack.Add(new TextBlock(desc, Theme.Current.FontBody)
        {
            Foreground = Theme.Current.TextSecondary,
            Wrap = TextWrap.Wrap,
            MaxWidth = 540
        });
        return stack;
    }

    /// <summary>卡片内容体；外层统一用 <see cref="Frame"/> 包出圆角与细描边。</summary>
    private static StackPanel CardBody() => new()
    {
        Orientation = Orientation.Vertical,
        Spacing = 10,
        HorizontalAlignment = HAlign.Stretch
    };

    private static Border Frame(Element body) => new(body, 18, 12)
    {
        Background = Theme.Current.Surface,
        BorderBrush = Theme.Current.Hairline,
        BorderThickness = new Thickness(1),
        Width = 560,
        MaxWidth = 560,
        HorizontalAlignment = HAlign.Center
    };

    // ===== 顶部步骤条：进度线随步骤平滑推进 =====

    private sealed class StepBar : Element
    {
        private double _from;
        private double _to;
        private double _elapsed = -1;

        public int Step { get; private set; }
        public int MaxReached { get; set; }
        public double Progress { get; private set; }
        public event Action<int>? StepSelected;

        public StepBar()
        {
            IsInteractive = true;
            Cursor = CursorKind.Hand;
        }

        public void SetStep(int step, bool instant)
        {
            Step = step;
            _from = Progress;
            _to = step;

            if (instant || Motion.Instant || !Motion.AnimationEnabled)
            {
                Progress = step;
                _elapsed = -1;
                InvalidateRender();
                return;
            }

            _elapsed = 0;
            RequestFrame();
        }

        public override bool Tick(double dt)
        {
            if (_elapsed < 0)
                return false;

            _elapsed += Math.Min(dt, 0.05) * Motion.SpeedFactor;
            var t = Math.Clamp(_elapsed / 0.32, 0, 1);
            var eased = t * t * (3 - 2 * t);
            Progress = _from + (_to - _from) * eased;
            InvalidateRender();

            if (t < 1)
                return true;

            Progress = _to;
            _elapsed = -1;
            return false;
        }

        protected override void RenderCore(RenderContext ctx)
        {
            var theme = Theme.Current;
            var spacing = Math.Min(160, (Bounds.Width - 80) / 2);
            var start = (Bounds.Width - 2 * spacing) / 2;
            var y = 24;

            ctx.StrokeLine(new Point(start, y), new Point(start + 2 * spacing, y), theme.HairlineStrong, 2);
            var end = start + (Progress / 2) * (2 * spacing);
            if (end > start + 0.5)
                ctx.StrokeLine(new Point(start, y), new Point(end, y), theme.Accent, 2);

            for (var i = 0; i < StepNames.Length; i++)
            {
                var cx = start + i * spacing;
                var passed = i <= Progress + 0.01;
                ctx.FillCircle(new Point(cx, y), 12, passed ? theme.Accent : theme.Surface);
                if (!passed)
                    ctx.StrokeLine(new Point(cx - 12, y), new Point(cx + 12, y), theme.HairlineStrong, 1);

                if (i < Step)
                {
                    Icon.DrawStatic(ctx, IconPaths.Check,
                        new Rect(cx - 5.5, y - 5.5, 11, 11), theme.OnAccent, 2);
                }
                else
                {
                    var num = TextLayout.Build((i + 1).ToString(), 12, bold: true, 0, TextWrap.NoWrap);
                    num.Draw(ctx, Math.Round(cx - num.Width / 2), Math.Round(y - num.Height / 2),
                        passed ? theme.OnAccent : theme.TextTertiary);
                }

                var label = TextLayout.Build(Localize.T(StepNames[i]), 12, bold: i == Step, 0, TextWrap.NoWrap);
                label.Draw(ctx, Math.Round(cx - label.Width / 2), y + 22,
                    i <= Step ? theme.TextPrimary : theme.TextTertiary);
            }
        }

        protected override void OnPointerReleased(PointerEventArgs e)
        {
            var spacing = Math.Min(160, (Bounds.Width - 80) / 2);
            var start = (Bounds.Width - 2 * spacing) / 2;
            for (var i = 0; i < StepNames.Length; i++)
            {
                if (i > Math.Max(Step, MaxReached))
                    continue;

                var cx = start + i * spacing;
                if (Math.Abs(e.Position.X - cx) <= 48 && e.Position.Y <= Bounds.Height)
                {
                    StepSelected?.Invoke(i);
                    return;
                }
            }
        }
    }

    /// <summary>切步骤时的水平滑入：向前从右进，返回从左进。</summary>
    private sealed class StepFade : Element
    {
        private const double Duration = 0.24;
        private const double Offset = 28;

        private Element? _target;
        private double _elapsed = -1;
        private int _dir = 1;

        public StepFade() => HitTestMode = HitTestMode.None;

        public void Play(Element target, int dir)
        {
            Land();
            if (Motion.Instant || !Motion.AnimationEnabled)
                return;

            _target = target;
            _dir = dir;
            _elapsed = 0;
            target.Opacity = 0;
            target.RenderOffset = new Point(Motion.MovementEnabled ? dir * Offset : 0, 0);
            RequestFrame();
        }

        public void Land()
        {
            if (_target is { } target)
            {
                target.Opacity = 1;
                target.RenderOffset = new Point(0, 0);
            }
            _target = null;
            _elapsed = -1;
        }

        public override bool Tick(double dt)
        {
            if (_elapsed < 0 || _target is null)
                return false;

            _elapsed += Math.Min(dt, 0.05) * Motion.SpeedFactor;
            var p = Math.Clamp(_elapsed / Duration, 0, 1);
            var eased = 1 - Math.Pow(1 - p, 3);
            _target.Opacity = eased;
            _target.RenderOffset = new Point(Motion.MovementEnabled ? (1 - eased) * _dir * Offset : 0, 0);

            if (p < 1)
                return true;

            Land();
            return false;
        }
    }
}
