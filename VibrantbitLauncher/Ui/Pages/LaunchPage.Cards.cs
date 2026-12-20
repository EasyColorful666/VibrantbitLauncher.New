using System.Globalization;
using VibrantbitLauncher.Helpers;
using VibrantbitLauncher.Localization;
using VibrantbitLauncher.Services;
using VibrantbitLauncher.ViewModels.Pages;
using VibrantbitLauncher.ViewModels.Windows;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 启动页中间的自定义卡片：时钟 / 快捷开关 / 游玩时长 / 快速开始 / 便签 / 随机启动 / 游戏目录 / 运行环境。
/// 卡片都由「设置 → 自定义布局」按 <see cref="AppSettings.HomeCustomCards"/> 里的 id 勾选出来，
/// 这里只负责按 id 还原成真正的控件；未知 id 静默跳过，不破坏整页。
/// </summary>
public sealed partial class LaunchPage
{
    private const double CardWidth = 272;
    private const double CardHeight = 196;

    private TextBlock? _clockTime;
    private TextBlock? _clockDate;
    private TextBlock? _playTotal;
    private TextBlock? _playLive;
    private TextBlock? _noteText;
    private TextBlock? _envJava;
    private TextBlock? _envMemory;
    private StackPanel? _quickStartHost;

    //  ==================== 建卡片  ====================

    private void BuildCustomCards()
    {
        _customHost.Clear();
        _clockTime = null;
        _clockDate = null;
        _playTotal = null;
        _playLive = null;
        _noteText = null;
        _envJava = null;
        _envMemory = null;
        _quickStartHost = null;

        var settings = SettingsService.Current;
        settings.HomeCustomCards ??= new List<string>();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in settings.HomeCustomCards)
        {
            if (string.IsNullOrEmpty(id) || !seen.Add(id))
                continue;

            if (HomeCardCatalog.Find(id) is not { } preset)
                continue;

            var card = preset.Id switch
            {
                HomeCardCatalog.Clock => BuildClockCard(preset),
                HomeCardCatalog.QuickToggle => BuildQuickToggleCard(preset),
                HomeCardCatalog.PlayTime => BuildPlayTimeCard(preset),
                HomeCardCatalog.QuickStart => BuildQuickStartCard(preset),
                HomeCardCatalog.Note => BuildNoteCard(preset),
                HomeCardCatalog.RandomLaunch => BuildRandomLaunchCard(preset),
                HomeCardCatalog.Folder => BuildFolderCard(preset),
                HomeCardCatalog.Environment => BuildEnvironmentCard(preset),
                _ => null
            };

            if (card is not null)
                _customHost.Add(card);
        }
    }

    /// <summary>卡片外壳：统一宽高、圆角、内边距与左上角的小标题（图标 + 名称）。</summary>
    private static Border CardShell(HomeCardPreset preset, Element body)
    {
        var theme = Theme.Current;

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VAlign.Center
        };
        header.Add(new IconView { IconData = preset.Icon, Size = 16, Foreground = theme.TextTertiary });
        header.Add(new TextBlock(preset.Name, 12, true) { Foreground = theme.TextTertiary, VerticalAlignment = VAlign.Center });

        var stack = new StackPanel { Spacing = 12 };
        stack.Add(header);
        stack.Add(body);

        var card = new Border(stack, 16, theme.RadiusM)
        {
            Width = CardWidth,
            Height = CardHeight,
            ClipToBounds = true
        };
        card.AddClass("card");
        ThemePainter.Apply(card);
        return card;
    }

    //  ==================== 时钟  ====================

    private Border BuildClockCard(HomeCardPreset preset)
    {
        var now = DateTime.Now;

        var time = new TextBlock(FormatClockTime(now), 32, true);
        time.AddClass("primary");

        var date = new TextBlock(FormatClockDate(now), 12);
        date.AddClass("caption");

        _clockTime = time;
        _clockDate = date;

        var body = new StackPanel { Spacing = 4 };
        body.Add(time);
        body.Add(date);

        return CardShell(preset, body);
    }

    private static string FormatClockTime(DateTime now) => now.ToString("HH:mm:ss");

    private static string FormatClockDate(DateTime now)
        => Localize.IsEnglish
            ? now.ToString("MMM d, yyyy · dddd", CultureInfo.GetCultureInfo("en-US"))
            : $"{now:yyyy年M月d日} 星期{"日一二三四五六"[(int)now.DayOfWeek]}";

    private static string FormatClock(TimeSpan elapsed)
        => $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";

    //  ==================== 快捷开关  ====================

    private static Border BuildQuickToggleCard(HomeCardPreset preset)
    {
        var settings = SettingsService.Current;

        var body = new StackPanel { Spacing = 6 };

        body.Add(Q("自动登录", settings.AutoLoginLastAccount, v =>
        {
            settings.AutoLoginLastAccount = v;
            SettingsService.Save();
        }));

        body.Add(Q("版本隔离", settings.VersionIsolation, v =>
        {
            settings.VersionIsolation = v;
            SettingsService.Save();
        }));

        body.Add(Q("自动备份存档", settings.AutoBackupSaves, v =>
        {
            settings.AutoBackupSaves = v;
            SettingsService.Save();
        }));

        body.Add(Q("背景动画", settings.BackgroundAnimated, v =>
        {
            settings.BackgroundAnimated = v;
            SettingsService.Save();
        }));

        return CardShell(preset, body);

        static Grid Q(string text, bool value, Action<bool> apply)
        {
            var row = new Grid("Auto", "*,Auto");

            var label = new TextBlock(text, 13);
            Grid.SetColumn(label, 0);

            var toggle = new ToggleSwitch(value) { VerticalAlignment = VAlign.Center };
            Grid.SetColumn(toggle, 1);
            toggle.Toggled += v => apply(v);

            row.Add(label);
            row.Add(toggle);
            return row;
        }
    }

    //  ==================== 游玩时长  ====================

    private Border BuildPlayTimeCard(HomeCardPreset preset)
    {
        var total = new TextBlock(FormatPlayTime(SettingsService.Current.PlayTimeSeconds), 26, true);
        total.AddClass("primary");

        var caption = new TextBlock("累计游玩时长", 12);
        caption.AddClass("caption");

        var live = new TextBlock(string.Empty, 12) { Wrap = TextWrap.Wrap };
        live.AddClass("caption");

        _playTotal = total;
        _playLive = live;

        var body = new StackPanel { Spacing = 4 };
        body.Add(total);
        body.Add(caption);
        body.Add(live);

        return CardShell(preset, body);
    }

    private static string FormatPlayTime(long seconds)
    {
        if (seconds <= 0)
            return "0 分钟";

        var ts = TimeSpan.FromSeconds(seconds);
        if (ts.TotalHours < 1)
            return $"{ts.Minutes} 分钟";

        var hours = (int)ts.TotalHours;
        return ts.Minutes == 0 ? $"{hours} 小时" : $"{hours} 小时 {ts.Minutes} 分";
    }

    private void RefreshPlayTimeCard()
    {
        if (_playTotal is null)
            return;

        var total = Math.Max(0, SettingsService.Current.PlayTimeSeconds);
        var session = AppServices.GameSession?.Current;

        if (session is not null)
        {
            var elapsed = DateTime.Now - session.StartedAt;
            if (elapsed < TimeSpan.Zero)
                elapsed = TimeSpan.Zero;

            _playTotal.Text = FormatPlayTime(total + (long)elapsed.TotalSeconds);
            if (_playLive is not null)
            {
                _playLive.Text = $"正在游玩 {session.DisplayName} · {FormatClock(elapsed)}";
                _playLive.Foreground = Theme.Current.Success;
            }
        }
        else
        {
            _playTotal.Text = FormatPlayTime(total);
            if (_playLive is not null)
            {
                _playLive.Text = "当前没有正在运行的游戏";
                _playLive.Foreground = Theme.Current.TextTertiary;
            }
        }
    }

    //  ==================== 快速开始  ====================

    private Border BuildQuickStartCard(HomeCardPreset preset)
    {
        var host = new StackPanel { Spacing = 6 };
        _quickStartHost = host;
        return CardShell(preset, host);
    }

    private void RefreshQuickStartCard()
    {
        if (_quickStartHost is null)
            return;

        _quickStartHost.Clear();

        var versions = _vm.MinecraftVersions;
        if (versions.Count == 0)
        {
            var empty = new TextBlock("还没有可启动的版本", 13) { Wrap = TextWrap.Wrap };
            empty.AddClass("tertiary");
            _quickStartHost.Add(empty);
            return;
        }

        // 最近玩过的排前面，不足三个用剩下的补满
        var ordered = new List<LocalVersion>();
        foreach (var recent in _vm.RecentInstances)
        {
            var match = versions.FirstOrDefault(v => v.Version == recent.Id);
            if (match is not null && !ordered.Contains(match))
                ordered.Add(match);
        }

        foreach (var version in versions)
        {
            if (ordered.Count >= 3)
                break;

            if (!ordered.Contains(version))
                ordered.Add(version);
        }

        foreach (var version in ordered.Take(3))
        {
            var picked = version;
            var button = new Button
            {
                Text = version.Version,
                Kind = ButtonKind.Subtle,
                IconData = IconPaths.Play,
                IconSize = 12,
                FontSize = 13,
                Padding = new Thickness(10, 6),
                HorizontalAlignment = HAlign.Left
            };
            button.Click += () => LaunchVersion(picked);
            _quickStartHost.Add(button);
        }
    }

    //  ==================== 便签  ====================

    private Border BuildNoteCard(HomeCardPreset preset)
    {
        var text = new TextBlock(string.Empty, 14) { Wrap = TextWrap.Wrap, MaxLines = 4, Ellipsis = true };
        text.AddClass("body");
        _noteText = text;

        var edit = new Button("编辑")
        {
            Kind = ButtonKind.Subtle,
            Padding = new Thickness(12, 6),
            HorizontalAlignment = HAlign.Left
        };
        edit.AddClass("subtle");
        edit.Click += OnEditNote;

        var body = new StackPanel { Spacing = 8 };
        body.Add(text);
        body.Add(edit);

        return CardShell(preset, body);
    }

    private void UpdateNoteText()
    {
        if (_noteText is null)
            return;

        var note = SettingsService.Current.HomeNote;
        if (string.IsNullOrWhiteSpace(note))
        {
            _noteText.Text = "点「编辑」写一条便签";
            _noteText.Foreground = Theme.Current.TextTertiary;
        }
        else
        {
            _noteText.Text = note.Trim();
            _noteText.Foreground = Theme.Current.TextPrimary;
        }
    }

    private async void OnEditNote()
    {
        try
        {
            var result = await Dialog.PromptAsync(
                "便签",
                "写点想记的东西，会一直留在这张卡片上。",
                "写点什么…",
                SettingsService.Current.HomeNote ?? string.Empty);

            if (result is null)
                return;

            SettingsService.Current.HomeNote = result.Trim();
            SettingsService.Save();
            UpdateNoteText();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "编辑便签失败");
            AppServices.Notifications?.Error("保存便签失败");
        }
    }

    //  ==================== 随机启动  ====================

    private Border BuildRandomLaunchCard(HomeCardPreset preset)
    {
        var hint = new TextBlock("不知道玩哪个？交给运气，从已装实例里随机挑一个直接启动。", 13) { Wrap = TextWrap.Wrap };
        hint.AddClass("secondary");

        var button = new Button
        {
            Text = "随机启动",
            Kind = ButtonKind.Primary,
            IconData = IconPaths.Play,
            IconSize = 14,
            Padding = new Thickness(14, 7),
            HorizontalAlignment = HAlign.Left
        };
        button.AddClass("primary");
        button.Click += OnRandomLaunchClick;

        var body = new StackPanel { Spacing = 10 };
        body.Add(hint);
        body.Add(button);

        return CardShell(preset, body);
    }

    private void OnRandomLaunchClick()
    {
        var versions = _vm.MinecraftVersions;
        if (versions.Count == 0)
        {
            AppServices.Notifications?.Warning("还没有可启动的版本", "随机启动");
            return;
        }

        var picked = versions[Random.Shared.Next(versions.Count)];
        AppServices.Notifications?.Success($"随机挑中了 {picked.Version}", "随机启动");
        LaunchVersion(picked);
    }

    //  ==================== 游戏目录  ====================

    private static Border BuildFolderCard(HomeCardPreset preset)
    {
        var folder = SettingsService.ResolveMinecraftFolder();

        var path = new TextBlock(folder, 13) { Wrap = TextWrap.Wrap, MaxLines = 2, Ellipsis = true };
        path.AddClass("secondary");
        path.ToolTip = folder;

        var open = new Button
        {
            Text = "打开文件夹",
            Kind = ButtonKind.Primary,
            IconData = IconPaths.Folder,
            IconSize = 14,
            Padding = new Thickness(14, 7)
        };
        open.AddClass("primary");
        open.Click += () => ShellActions.OpenFolder(folder);

        var saves = new Button
        {
            Text = "存档",
            Kind = ButtonKind.Subtle,
            Padding = new Thickness(10, 7)
        };
        saves.AddClass("subtle");
        saves.Click += () => ShellActions.OpenFolder(Path.Combine(folder, "saves"));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Add(open);
        buttons.Add(saves);

        var body = new StackPanel { Spacing = 10 };
        body.Add(path);
        body.Add(buttons);

        return CardShell(preset, body);
    }

    //  ==================== 运行环境  ====================

    private Border BuildEnvironmentCard(HomeCardPreset preset)
    {
        var java = new TextBlock(string.Empty, 13) { MaxLines = 1, Ellipsis = true };
        java.AddClass("body");
        _envJava = java;

        var memory = new TextBlock(string.Empty, 13);
        memory.AddClass("body");
        _envMemory = memory;

        var body = new StackPanel { Spacing = 8 };
        body.Add(EnvRow("Java", java));
        body.Add(EnvRow("内存", memory));

        var open = new Button
        {
            Text = "打开设置",
            Kind = ButtonKind.Subtle,
            IconData = IconPaths.Gear,
            IconSize = 14,
            Padding = new Thickness(10, 6),
            HorizontalAlignment = HAlign.Left
        };
        open.AddClass("subtle");
        open.Click += () => AppNavigation.Navigate("settings");
        body.Add(open);

        return CardShell(preset, body);

        static Grid EnvRow(string label, Element value)
        {
            var row = new Grid("Auto", "Auto,*");
            row.ColumnSpacing = 10;

            var caption = new TextBlock(label, 12) { VerticalAlignment = VAlign.Center };
            caption.AddClass("caption");
            caption.Foreground = Theme.Current.TextTertiary;
            Grid.SetColumn(caption, 0);

            Grid.SetColumn(value, 1);
            row.Add(caption);
            row.Add(value);
            return row;
        }
    }

    private void RefreshEnvCard()
    {
        if (_envJava is null || _envMemory is null)
            return;

        var settings = SettingsService.Current;
        var custom = MainWindowViewModel.MainModel.JavaPath;
        if (!string.IsNullOrWhiteSpace(custom))
        {
            var match = _vm.DetectedJavas?.FirstOrDefault(j =>
                string.Equals(j.JavaPath, custom, StringComparison.OrdinalIgnoreCase));
            _envJava.Text = match is { JavaVersion.Length: > 0 }
                ? $"{match.JavaVersion} · {custom}"
                : custom;
            _envJava.ToolTip = custom;
        }
        else
        {
            var count = _vm.DetectedJavas?.Count ?? 0;
            _envJava.Text = count > 0 ? $"自动选择（已检测到 {count} 个）" : "自动选择";
            _envJava.ToolTip = "启动时会自动挑一个能用的 Java";
        }

        _envMemory.Text = settings.MemoryAutoRecommend
            ? $"{settings.MaxMemoryMb} MB · 自动推荐"
            : $"{settings.MaxMemoryMb} MB";
    }

    //  ==================== 刷新入口  ====================

    /// <summary>页面上屏 / 列表更新后刷一遍有状态的卡片（时钟、游玩时长、快速开始、运行环境、便签）。</summary>
    private void RefreshDynamicCards()
    {
        TickCards();
        RefreshEnvCard();
        RefreshQuickStartCard();
        UpdateNoteText();
    }

    private void TickCards()
    {
        var now = DateTime.Now;
        if (_clockTime is not null)
            _clockTime.Text = FormatClockTime(now);
        if (_clockDate is not null)
            _clockDate.Text = FormatClockDate(now);

        RefreshPlayTimeCard();
    }
}
