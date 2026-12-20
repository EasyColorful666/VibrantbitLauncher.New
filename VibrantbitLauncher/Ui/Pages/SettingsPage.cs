using MinecraftLaunch.Base.Models.Game;
using VibrantbitLauncher.Helpers;
using VibrantbitLauncher.Localization;
using VibrantbitLauncher.Models;
using VibrantbitLauncher.ViewModels.Windows;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 设置页：左栏搜索 + 六个分类，右栏一卡多行的设置条目。
///
/// <para>
/// 原版是 1448 行 XAML + 3128 行 VM，其中「搜索索引 + 按逻辑树定位滚动」那一套只在
/// Avalonia 的可视树上成立。这里把「条目」写成数据（标题 / 说明 / 怎么造控件 / 搜索关键词），
/// 分类内容与搜索结果都由同一份数据现场生成 —— 加一行设置只是往表里加一条，
/// 不用同时改 XAML、索引和 VM 三个地方。
/// </para>
///
/// <para>
/// 每一行都只做两件事：<b>读当前配置填初值</b>、<b>改了立刻落盘并应用</b>。
/// 所以整页没有「加载 / 保存」按钮，也不存在「改了没生效」。
/// </para>
/// </summary>
public sealed class SettingsPage : ShellPage
{
    // ===== 可选值表（与 settings.json 里的值一一对应） =====

    /// <summary>下拉框里的一行：版本 · 路径。版本拿不到（手工指定的新路径）就只显示路径。</summary>
    private static string DescribeJava(JavaEntry java)
        => string.IsNullOrWhiteSpace(java.JavaVersion)
            ? java.JavaPath
            : $"{java.JavaVersion} · {java.JavaPath}";

    private static readonly string[] ThemeKeys = { "Light", "Dark", "System" };
    private static readonly string[] ThemeLabels = { "亮色", "暗色", "跟随系统" };

    private static readonly string[] BackgroundKeys = { "None", "Color", "Image", "Dynamic" };
    private static readonly string[] BackgroundLabels = { "无", "纯色", "图片", "动态壁纸" };

    private static readonly string[] DownloadSourceKeys = { "Auto", "Mirror", "Official", "Custom" };
    private static readonly string[] DownloadSourceLabels = { "自动", "镜像", "官方", "自定义" };

    private static readonly string[] AnimationKeys = { "Full", "Reduced", "Off" };
    private static readonly string[] AnimationLabels = { "完整", "精简", "关闭" };

    private static readonly string[] TransitionKeys = { "Slide", "Fade", "None" };
    private static readonly string[] TransitionLabels = { "滑动（上浮淡入）", "渐变（只改透明度）", "无（直接切换）" };

    private static readonly string[] GcKeys = { "Default", "G1GC", "ZGC", "Parallel", "Serial" };
    private static readonly string[] GcLabels = { "自动（JVM 默认）", "G1GC · 通用推荐", "ZGC · 大内存低停顿", "ParallelGC · 老版本友好", "SerialGC · 单核 / 小内存" };

    private static readonly string[] AfterLaunchKeys = { "None", "Minimize", "Close" };
    private static readonly string[] AfterLaunchLabels = { "不做任何操作", "最小化启动器", "关闭启动器" };

    private static readonly string[] LanguageKeys = { "", "zh-CN", "en-US" };
    private static readonly string[] LanguageLabels = { "跟随系统", "简体中文", "English" };

    private static readonly string[] FontLabels = { "系统默认", "内置（Noto Sans SC）", "微软雅黑", "思源黑体", "更纱黑体" };
    private static readonly string[] FontValues = { "", "Vibrantbit Builtin", "Microsoft YaHei", "Source Han Sans SC", "Sarasa Gothic SC" };

    private static readonly string[] WallpaperNames = { "草地", "暮色", "峡谷", "雪原" };
    private static readonly string[] WallpaperPaths = { "/Assets/bg1.jpg", "/Assets/bg2.jpg", "/Assets/bg3.jpg", "/Assets/bg4.jpg" };

    private static readonly AccentPreset[] AccentPresets =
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

    // ===== 条目数据结构 =====

    private sealed record RowDef(string Title, string? Desc, Func<Element> Build, string Keywords = "", bool Stacked = false);

    private sealed class SectionDef
    {
        public string? Caption;
        public string? Note;
        public readonly List<RowDef> Rows = new();
    }

    private sealed class CategoryDef
    {
        public string Name = string.Empty;
        public string Icon = string.Empty;
        public string Keywords = string.Empty;
        public readonly List<SectionDef> Sections = new();
    }

    /// <summary>左栏分类项。选中态由 ListView 自己画（浅底 + 左侧强调条）。</summary>
    private sealed record CategoryItem(string Name, string Icon);

    /// <summary>主题切换会重建整页，记住停在哪个分类，别让人每次都从头翻。</summary>
    private static int _lastCategory;

    private readonly List<CategoryDef> _categories = new();

    /// <summary>右栏内容切换的淡入驱动器（0 尺寸，挂在页面根上）。</summary>
    private readonly ContentFade _fade = new();

    private TextBox _search = null!;
    private ListView _categoryList = null!;
    private StackPanel _host = null!;

    public SettingsPage()
    {
        Load("Ui.Pages.SettingsPage.xaml");

        _search = Find<TextBox>("SearchBox");
        _categoryList = Find<ListView>("CategoryList");
        _host = Find<StackPanel>("SectionHost");

        // 动画驱动器要进视觉树才收得到 Tick：和外壳的 MotionHost 一个套路，0 尺寸、不参与命中。
        if (Root is Grid rootGrid)
            rootGrid.Add(_fade);

        BuildCatalog();

        _categoryList.ItemFactory = BuildCategoryItem;
        _categoryList.SelectionChanged += OnCategoryChanged;
        _search.TextChanged += OnSearchChanged;

        // 分类栏是常驻导航，不是内容：只淡入，不跟着往上滑。
        // 24px 位移留给真正"换了一批东西"的列表（版本、模组、任务）。
        _categoryList.FlyInOffset = 0;

        foreach (var category in _categories)
            _categoryList.Items.Add(new CategoryItem(category.Name, category.Icon));

        _categoryList.Refresh();

        // 截图自检用：VBL_SETTINGS_CAT=2 时直接停在第 3 个分类上。
        if (int.TryParse(Environment.GetEnvironmentVariable("VBL_SETTINGS_CAT"), out var preset))
            _lastCategory = Math.Clamp(preset, 0, _categories.Count - 1);

        // 首屏不播内容淡入：整页本来就有 Shell 的进场转场，再叠一层会显得慢半拍。
        _fade.Silent = true;
        _categoryList.SelectedIndex = Math.Clamp(_lastCategory, 0, _categories.Count - 1);
        _fade.Silent = false;

        if (Environment.GetEnvironmentVariable("VBL_SETTINGS_Q") is { Length: > 0 } query)
            _search.Text = query;
    }

    // ==================================================================
    //  条目表
    // ==================================================================

    private void BuildCatalog()
    {
        _categories.Add(General());
        _categories.Add(Layout());
        _categories.Add(Game());
        _categories.Add(Appearance());
        _categories.Add(Network());
        _categories.Add(Advanced());
        _categories.Add(About());
    }

    private CategoryDef General()
    {
        var settings = SettingsService.Current;

        var window = new SectionDef { Caption = "窗口与更新" };

        window.Rows.Add(new RowDef("关闭窗口时最小化到托盘", "点右上角的叉不会关掉启动器；图标在任务栏右下角，Windows 11 可能把它收在 ^ 里",
            () => Toggle(settings.MinimizeToTray, v =>
            {
                settings.MinimizeToTray = v;
                AppServices.Shell?.ApplyTrayEnabled(v);
            }), "托盘 最小化 关闭 后台"));

        window.Rows.Add(new RowDef("自动登录上次的账户", "启动时直接用上次选中的身份",
            () => Toggle(settings.AutoLoginLastAccount, v => settings.AutoLoginLastAccount = v), "账户 登录"));

        window.Rows.Add(new RowDef("启动游戏后", "游戏起来之后，启动器自己怎么处理",
            () => Segment(AfterLaunchLabels, IndexOf(AfterLaunchKeys, settings.AfterLaunchAction),
                i => settings.AfterLaunchAction = AfterLaunchKeys[i]), "启动后 最小化 退出"));

        window.Rows.Add(new RowDef("参与测试版", "能收到 beta / rc 这类未正式发布的版本",
            () => Toggle(settings.UpdateIncludePrerelease, v => settings.UpdateIncludePrerelease = v), "更新 测试 预览"));

        window.Rows.Add(new RowDef("立即检查更新", "有新版本会直接在窗口里打开更新页",
            () => UpdateCheckRow(), "更新 升级 版本"));

        return new CategoryDef
        {
            Name = "通用",
            Icon = IconPaths.Home,
            Keywords = "通用 主页 启动页 窗口 托盘 更新",
            Sections = { window }
        };
    }

    /// <summary>
    /// 「自定义布局」：启动页中间那块预设卡片的开关。勾选即写进 <see cref="AppSettings.HomeLayout"/>，
    /// 启动页每次进入都按这份清单现场搭卡片，所以回到启动页就能看到。
    /// </summary>
    private CategoryDef Layout()
    {
        var settings = SettingsService.Current;

        var cards = new SectionDef
        {
            Caption = "自定义卡片",
            Note = "勾上的卡片会按添加顺序排在启动页中间；左上的当前身份、右上的当前实例与底部按钮保持不动。回到启动页即可看到变化。"
        };

        foreach (var preset in HomeCardCatalog.All)
        {
            var id = preset.Id;
            cards.Rows.Add(new RowDef(preset.Name, preset.Description,
                () => Toggle(IsHomeCardOn(id), v => SetHomeCard(id, v)), preset.Keywords));
        }

        var actions = new SectionDef { Caption = "布局操作" };

        actions.Rows.Add(new RowDef("恢复推荐布局", "时钟、游玩时长、快速开始三张常用卡片",
            () => Btn("恢复推荐", () =>
            {
                var index = 0;
                settings.HomeLayout = HomeCardCatalog.Recommended
                    .Select(id => new HomeCardSlot
                    {
                        Id = id,
                        X = Math.Min(1, index++ * HomeCardLayout.GridColumnRatioStep),
                        Y = 0
                    })
                    .ToList();
                SettingsService.Save();
                Ui.Post(RefreshLayoutCategory);
                Toast("已恢复推荐布局");
            }, ButtonKind.Subtle), "推荐 默认 恢复 布局"));

        actions.Rows.Add(new RowDef("清空卡片", "启动页中间一块不留，只剩顶部两块与底部按钮",
            () => Btn("清空", () =>
            {
                settings.HomeLayout = new List<HomeCardSlot>();
                SettingsService.Save();
                Ui.Post(RefreshLayoutCategory);
                Toast("已清空自定义卡片");
            }, ButtonKind.Subtle), "清空 移除 删除 全部 卡片"));

        var note = new SectionDef { Caption = "便签" };

        note.Rows.Add(new RowDef("便签内容", "显示在便签卡片上的文字，留空则显示提示语",
            () =>
            {
                var box = Input(settings.HomeNote, "写点想记的东西…", 300);
                var save = Btn("保存", () =>
                {
                    settings.HomeNote = box.Text?.Trim() ?? string.Empty;
                    SettingsService.Save();
                    Toast("便签已保存");
                }, ButtonKind.Subtle);

                box.Submitted += () =>
                {
                    settings.HomeNote = box.Text?.Trim() ?? string.Empty;
                    SettingsService.Save();
                    Toast("便签已保存");
                };

                var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                strip.Add(box);
                strip.Add(save);
                return strip;
            }, "便签 笔记 备注 文字 note"));

        return new CategoryDef
        {
            Name = "自定义布局",
            Icon = IconPaths.Apps,
            Keywords = "启动页 布局 卡片 自定义 时钟 快捷开关 游玩时长 快速开始 便签 随机启动 游戏目录 运行环境",
            Sections = { cards, actions, note }
        };
    }

    private static bool IsHomeCardOn(string id)
        => SettingsService.Current.HomeLayout?.Any(s => s.Id == id) == true;

    /// <summary>勾选 / 取消一张卡片：写在 HomeLayout 里，勾上时落进第一个空着的格子。</summary>
    private static void SetHomeCard(string id, bool on)
    {
        var settings = SettingsService.Current;
        var slots = SettingsService.EnsureHomeLayout().ToList();
        slots.RemoveAll(s => s.Id == id);

        if (on)
        {
            var slot = FindFreeHomeSlot(id, slots);
            if (slot is not null)
                slots.Add(slot);
        }

        settings.HomeLayout = slots;
        SettingsService.Save();
    }

    /// <summary>找第一个空着的 3×3 格子（与「恢复推荐」同一步进）；都占了就不再添加。</summary>
    private static HomeCardSlot? FindFreeHomeSlot(string id, List<HomeCardSlot> slots)
    {
        for (var row = 0; row < 3; row++)
        for (var col = 0; col < 3; col++)
        {
            var x = Math.Min(1, col * HomeCardLayout.GridColumnRatioStep);
            var y = row * HomeCardLayout.RowStep;
            if (slots.Any(s => Math.Abs(s.X - x) < 0.01 && Math.Abs(s.Y - y) < 1))
                continue;

            return new HomeCardSlot { Id = id, X = x, Y = y };
        }

        return null;
    }

    /// <summary>布局批量改完（推荐 / 清空）后重画当前分类，让每张卡片的勾选状态跟上。</summary>
    private void RefreshLayoutCategory()
    {
        if (!string.IsNullOrWhiteSpace(_search.Text))
            return;

        var index = _categoryList.SelectedIndex;
        if (index < 0 || index >= _categories.Count || _categories[index].Name != "自定义布局")
            return;

        ShowCategory(_categories[index]);
    }

    private CategoryDef Game()
    {
        var settings = SettingsService.Current;

        var java = new SectionDef { Caption = "Java 运行时" };

        java.Rows.Add(new RowDef("Java 路径", "列出检测到的 Java（版本 · 路径），不选则启动前自动挑一个能用的", () =>
        {
            var javas = new List<JavaEntry>();
            var combo = new ComboBox { Width = 300, Placeholder = "未检测到 Java" };
            var syncing = false;

            // 手动选的路径 / 还没扫到的路径也要占一行，否则当前值对不上任何一项，下拉显示空白
            void Fill(IReadOnlyList<JavaEntry> list)
            {
                syncing = true;
                javas.Clear();
                combo.Items.Clear();

                foreach (var java in list)
                {
                    javas.Add(java);
                    combo.Items.Add(DescribeJava(java));
                }

                var current = MainWindowViewModel.MainModel.JavaPath;
                if (!string.IsNullOrWhiteSpace(current)
                    && javas.All(j => !string.Equals(j.JavaPath, current, StringComparison.OrdinalIgnoreCase)))
                {
                    var manual = new JavaEntry { JavaPath = current, JavaVersion = "（手动指定）", Is64bit = true };
                    javas.Add(manual);
                    combo.Items.Add(DescribeJava(manual));
                }

                combo.SelectedIndex = string.IsNullOrWhiteSpace(current)
                    ? -1
                    : javas.FindIndex(j => string.Equals(j.JavaPath, current, StringComparison.OrdinalIgnoreCase));

                syncing = false;
            }

            combo.SelectionChanged += index =>
            {
                if (syncing || index < 0 || index >= javas.Count)
                    return;

                SettingsService.SetJavaPath(javas[index].JavaPath);
                SettingsService.Save();
                Toast("Java 路径已更新");
            };

            // 走 JavaHelper 的扫描缓存：软件启动时已经扫过一遍，这里直接命中，不再重复跑 java -version
            _ = LoadAsync();

            var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            strip.Add(combo);
            strip.Add(Btn("重新检测", async () =>
            {
                JavaHelper.InvalidateScanCache();
                var list = await JavaHelper.FindAllJavasAsync(forceRescan: true);
                Fill(list);
                Toast(list.Count == 0 ? "没检测到可用的 Java，可以去「下载 → Java」里装一个" : $"检测到 {list.Count} 个 Java");
            }, ButtonKind.Subtle));
            strip.Add(Btn("浏览", async () =>
            {
                var path = AppServices.FilePicker is { } picker
                    ? await picker.PickFileAsync("选择 java 可执行文件", "*")
                    : null;

                if (string.IsNullOrWhiteSpace(path))
                    return;

                SettingsService.SetJavaPath(path);
                SettingsService.Save();
                Fill(javas.ToList());
                Toast("Java 路径已更新");
            }, ButtonKind.Subtle));

            return Row("Java 路径", "列出检测到的 Java（版本 · 路径），不选则启动前自动挑一个能用的", strip);

            async Task LoadAsync()
            {
                try
                {
                    Fill(await JavaHelper.FindAllJavasAsync());
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "读取 Java 列表失败");
                }
            }
        }, "java jdk 运行时 路径"));

        var memory = new SectionDef { Caption = "内存分配" };

        memory.Rows.Add(new RowDef("自动推荐", "按游戏版本与模组数量估算一个合适的堆上限",
            () => Toggle(settings.MemoryAutoRecommend, v => settings.MemoryAutoRecommend = v), "内存 自动 推荐"));

        memory.Rows.Add(new RowDef("最大内存", "给游戏进程分配的堆上限（-Xmx）",
            () => Slider(settings.MaxMemoryMb, 512, 32768, 256, v => v >= 1024 ? $"{v / 1024:0.#} GB" : $"{v:0} MB",
                v => settings.MaxMemoryMb = (int)v), "内存 最大 xmx"));

        memory.Rows.Add(new RowDef("初始内存", "游戏一启动就占用的堆（-Xms）",
            () => Slider(settings.MinMemoryMb, 256, 16384, 256, v => v >= 1024 ? $"{v / 1024:0.#} GB" : $"{v:0} MB",
                v => settings.MinMemoryMb = (int)v), "内存 初始 xms"));

        var folders = new SectionDef { Caption = "目录" };

        folders.Rows.Add(new RowDef("游戏根目录", "版本、模组、存档都放在这里", () =>
        {
            var box = Input(SettingsService.ResolveMinecraftFolder(), ".minecraft 目录", 300);
            box.Submitted += () =>
            {
                var text = box.Text?.Trim() ?? string.Empty;
                if (text.Length == 0)
                    return;

                SettingsService.SetMinecraftFolder(text);
                SettingsService.Save();
                box.Text = SettingsService.ResolveMinecraftFolder();
                Toast("游戏目录已更新");
            };

            var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            strip.Add(box);
            strip.Add(Btn("浏览", async () =>
            {
                var path = AppServices.FilePicker is { } picker
                    ? await picker.PickFolderAsync("选择 .minecraft 目录")
                    : null;

                if (string.IsNullOrWhiteSpace(path))
                    return;

                SettingsService.SetMinecraftFolder(path);
                SettingsService.Save();
                box.Text = SettingsService.ResolveMinecraftFolder();
                Toast("游戏目录已更新");
            }, ButtonKind.Subtle));
            strip.Add(Btn("打开", () => ShellActions.OpenFolder(SettingsService.ResolveMinecraftFolder()), ButtonKind.Subtle));

            return Row("游戏根目录", "版本、模组、存档都放在这里", strip);
        }, "目录 路径 minecraft"));

        folders.Rows.Add(new RowDef("版本隔离", "每个版本用自己独立的 mods / saves 目录",
            () => Toggle(settings.VersionIsolation, v => settings.VersionIsolation = v), "隔离 独立 mods 存档"));

        folders.Rows.Add(new RowDef("资源包目录", "留空 = 游戏目录下的 resourcepacks",
            () => PathPicker(settings.ResourcePacksFolder, "留空 = 游戏目录下的 resourcepacks",
                v => settings.ResourcePacksFolder = v, () => Path.Combine(SettingsService.ResolveMinecraftFolder(), "resourcepacks")),
            "资源包 resourcepacks 目录"));

        folders.Rows.Add(new RowDef("存档目录", "留空 = 游戏目录下的 saves",
            () => PathPicker(settings.SavesFolder, "留空 = 游戏目录下的 saves",
                v => settings.SavesFolder = v, () => Path.Combine(SettingsService.ResolveMinecraftFolder(), "saves")),
            "存档 saves 目录"));

        var backup = new SectionDef { Caption = "存档备份" };

        backup.Rows.Add(new RowDef("启动游戏前自动备份", "存档备份放在 VBL/backups 下，不会塞进 saves",
            () => Toggle(settings.AutoBackupSaves, v => settings.AutoBackupSaves = v), "存档 备份 自动"));

        backup.Rows.Add(new RowDef("保留份数", "每个实例保留最近几份，多的自动清掉",
            () => Slider(settings.SaveBackupKeepCount, 1, 30, 1, v => $"{v:0} 份", v => settings.SaveBackupKeepCount = (int)v),
            "存档 备份 份数 保留"));

        var launch = new SectionDef { Caption = "启动参数" };

        launch.Rows.Add(new RowDef("全屏启动", "游戏窗口一起来就铺满屏幕",
            () => Toggle(settings.StartFullscreen, v => settings.StartFullscreen = v), "全屏 窗口"));

        launch.Rows.Add(new RowDef("游戏窗口大小", "不是全屏时游戏的宽 × 高",
            () => WindowSizeRow(), "窗口 宽 高 分辨率"));

        launch.Rows.Add(new RowDef("禁用 IPv6", "联机对不上端口时打开它，只走 IPv4",
            () => Toggle(settings.DisableIpv6, v => settings.DisableIpv6 = v), "ipv6 网络 联机"));

        launch.Rows.Add(new RowDef("Java 垃圾回收器", "老版本配 G1，超大内存可以试 ZGC",
            () => Combo(GcLabels, IndexOf(GcKeys, settings.GcMode), i => settings.GcMode = GcKeys[i]),
            "gc 垃圾回收 jvm 参数"));

        launch.Rows.Add(new RowDef("追加自定义游戏参数", "会接在 -Xmx 这些参数后面，原样传给游戏",
            () => CustomArgsRow(), "参数 自定义 jvm"));

        return new CategoryDef
        {
            Name = "游戏",
            Icon = IconPaths.Play,
            Keywords = "游戏 java 内存 目录 存档 启动 参数",
            Sections = { java, memory, folders, backup, launch }
        };
    }

    private CategoryDef Appearance()
    {
        var settings = SettingsService.Current;

        var theme = new SectionDef { Caption = "明暗" };

        theme.Rows.Add(new RowDef("主题", "跟随系统时，系统切深色这里也跟着切",
            () => Segment(ThemeLabels, IndexOf(ThemeKeys, settings.Theme), i => SetTheme(ThemeKeys[i])), "主题 深色 浅色 暗色 亮色"));

        var accent = new SectionDef { Caption = "主题色", Note = "强调色只影响按钮、选中项与进度条，不改文字颜色。" };

        accent.Rows.Add(new RowDef("预设颜色", "挑一个，立刻应用到整个界面",
            () => AccentSwatchesRow(), "主题色 强调色 颜色 配色", Stacked: true));

        accent.Rows.Add(new RowDef("自定义颜色", "填 #RRGGBB 或 #AARRGGBB", () =>
        {
            var box = Input(settings.AccentColor, "#FF0078D4", 160);
            box.Submitted += () =>
            {
                var text = box.Text?.Trim() ?? string.Empty;
                if (!SettingsService.TryParseColor(text, out _))
                {
                    Warn("颜色格式不对，要写成 #RRGGBB");
                    return;
                }

                settings.AccentFollowsWallpaper = false;
                settings.AccentColor = text.ToUpperInvariant();
                settings.AccentColorEnd = settings.AccentColor;
                SettingsService.Save();
                SettingsService.ApplyAccentChange();
            };

            return Row("自定义颜色", "填 #RRGGBB 或 #AARRGGBB", box);
        }, "主题色 自定义 十六进制 hex"));

        accent.Rows.Add(new RowDef("跟随壁纸主题色", "自动从当前壁纸（含动态壁纸）里挑主色当强调色，换壁纸后重新识别",
            () => Toggle(settings.AccentFollowsWallpaper, v =>
            {
                settings.AccentFollowsWallpaper = v;
                SettingsService.Save();
                SettingsService.ApplyWallpaperAccent(force: true);
            }), "主题色 跟随 壁纸 自动 识别 取色"));

        var background = new SectionDef { Caption = "背景" };

        background.Rows.Add(new RowDef("背景类型", "不要背景就是纯白，最省一点显存",
            () => Segment(BackgroundLabels, IndexOf(BackgroundKeys, settings.BackgroundMode), i =>
            {
                settings.BackgroundMode = BackgroundKeys[i];
                SettingsService.Save();
                SettingsService.ApplyBackground();
            }), "背景 壁纸 纯色 图片"));

        background.Rows.Add(new RowDef("内置壁纸", "四张随程序带的内置背景", () =>
        {
            var names = new List<string>(WallpaperNames) { "自定义图片…" };
            var current = Array.FindIndex(WallpaperPaths, p => string.Equals(p, settings.BackgroundImagePath, StringComparison.OrdinalIgnoreCase));

            var combo = new ComboBox { Width = 180 };
            foreach (var name in names)
                combo.Items.Add(name);

            combo.SelectedIndex = current >= 0 ? current
                : string.IsNullOrEmpty(settings.BackgroundImagePath) ? 0
                : names.Count - 1;
            combo.SelectionChanged += async i =>
            {
                if (i < 0 || i >= WallpaperPaths.Length)
                {
                    var path = AppServices.FilePicker is { } picker
                        ? await picker.PickFileAsync("选择背景图片", "png", "jpg", "jpeg", "webp")
                        : null;

                    if (string.IsNullOrWhiteSpace(path))
                        return;

                    settings.BackgroundImagePath = path;
                    settings.BackgroundMode = "Image";
                    SettingsService.Save();
                    SettingsService.ApplyBackground();
                    Toast("背景已更换");
                    return;
                }

                settings.BackgroundImagePath = WallpaperPaths[i];
                settings.BackgroundMode = "Image";
                SettingsService.Save();
                SettingsService.ApplyBackground();
            };

            return Row("内置壁纸", "四张随程序带的内置背景", combo);
        }, "壁纸 背景 图片 更换"));

        background.Rows.Add(new RowDef("动态壁纸", "内置网格扭曲 / 流光，也可以选本地 GIF 或动态 WebP",
            () => DynamicWallpaperRow(), "动态壁纸 动图 gif webp 网格扭曲 流光 动画"));

        background.Rows.Add(new RowDef("背景不透明度", "壁纸压得越透，界面上的字越清楚",
            () => Slider(settings.BackgroundImageOpacity * 100, 10, 100, 5, v => $"{v:0}%",
                v => { settings.BackgroundImageOpacity = v / 100; SettingsService.ApplyBackground(); }), "背景 透明度"));

        background.Rows.Add(new RowDef("暗角", "四周压暗一点，中间的内容更突出",
            () => Slider(settings.BackgroundVignette * 100, 0, 100, 5, v => $"{v:0}%",
                v => { settings.BackgroundVignette = v / 100; SettingsService.ApplyBackground(); }), "背景 暗角 晕影"));

        background.Rows.Add(new RowDef("动态背景", "背景图缓慢移动，性能模式开启时不会跑",
            () => Toggle(settings.BackgroundAnimated, v => { settings.BackgroundAnimated = v; SettingsService.ApplyBackground(); }), "背景 动态 动画"));

        var motion = new SectionDef { Caption = "动效" };

        motion.Rows.Add(new RowDef("动画档位", "精简只留必要过渡，关闭就是瞬间切换",
            () => Combo(AnimationLabels, IndexOf(AnimationKeys, settings.AnimationLevel), i =>
            {
                settings.AnimationLevel = AnimationKeys[i];
                SettingsService.ApplyMotion();
            }), "动画 动效 过渡"));

        motion.Rows.Add(new RowDef("页面切换方式", "翻页时是上浮淡入还是只改透明度",
            () => Combo(TransitionLabels, IndexOf(TransitionKeys, settings.PageTransition), i =>
            {
                settings.PageTransition = TransitionKeys[i];
                SettingsService.ApplyMotion();
            }), "动画 切换 页面"));

        motion.Rows.Add(new RowDef("动画速度", "1.0 是正常速度，越大越快",
            () => Slider(settings.AnimationSpeed, 0.5, 2, 0.1, v => $"{v:0.0}×",
                v => { settings.AnimationSpeed = v; SettingsService.ApplyMotion(); }), "动画 速度"));

        var display = new SectionDef { Caption = "显示" };

        display.Rows.Add(new RowDef("开启性能模式", "减少过渡与模糊，画面更朴素但更跟手",
            () => Toggle(settings.PerformanceMode, v =>
            {
                settings.PerformanceMode = v;
                SettingsService.ApplyPerformanceMode();
                SettingsService.ApplyMotion();
            }), "性能 流畅 低配"));

        display.Rows.Add(new RowDef("界面语言", "选完立刻生效，不用重启",
            () => Combo(LanguageLabels, IndexOf(LanguageKeys, settings.Language), SetLanguage), "语言 中文 english"));

        display.Rows.Add(new RowDef("界面字体", "系统默认最稳；内置字体内置在程序里，换机器也不会变方块",
            () => Combo(FontLabels, IndexOf(FontValues, settings.FontFamily), i =>
            {
                settings.FontFamily = FontValues[i];
                SettingsService.ApplyTypography();
            }, 220), "字体 字形 font"));

        display.Rows.Add(new RowDef("字体缩放", "界面整体放大或缩小，老屏幕看不清时调大",
            () => Slider(settings.FontScale * 100, 80, 150, 5, v => $"{v:0}%",
                v => { settings.FontScale = v / 100; SettingsService.ApplyTypography(); }), "字体 缩放 大小"));

        display.Rows.Add(new RowDef("高对比度模式", "文字与背景的对比更强（当前主题不含独立色板）",
            () => Toggle(settings.HighContrast, v => { settings.HighContrast = v; SettingsService.ApplyHighContrast(); }), "对比度 无障碍"));

        return new CategoryDef
        {
            Name = "外观",
            Icon = IconPaths.Preview,
            Keywords = "外观 主题 颜色 背景 壁纸 动态壁纸 动图 gif 动画 字体 语言 性能",
            Sections = { theme, accent, background, motion, display }
        };
    }

    private CategoryDef Network()
    {
        var settings = SettingsService.Current;

        var source = new SectionDef
        {
            Caption = "下载源",
            Note = "国内直连官方源经常只有几 KB/s，镜像通常快一个数量级。"
        };

        source.Rows.Add(new RowDef("下载源策略", "自动 = 镜像优先、失败回退官方",
            () => Segment(DownloadSourceLabels, IndexOf(DownloadSourceKeys, SettingsService.DownloadSourceMode), i =>
            {
                settings.DownloadSourceMode = DownloadSourceKeys[i];
                SettingsService.Save();
                SettingsService.ApplyDownloadSettings();
            }), "下载源 镜像 官方 bmclapi"));

        source.Rows.Add(new RowDef("自定义源地址", "一行一个 https 地址，按顺序尝试", () =>
        {
            var box = Input(settings.CustomDownloadSources, "https://example.com/maven", 420, multiline: true, lines: 3);
            box.Submitted += () =>
            {
                settings.CustomDownloadSources = box.Text?.Trim() ?? string.Empty;
                SettingsService.Save();
                SettingsService.ApplyDownloadSettings();
                Toast("自定义下载源已保存");
            };

            return Row("自定义源地址", "一行一个 https 地址，按顺序尝试", box);
        }, "自定义 下载源 地址 maven", Stacked: true));

        var speed = new SectionDef { Caption = "速度与并发" };
        speed.Rows.Add(new RowDef("速度限制", "0 表示不限速；限速对整台机器的下载都生效",
            () => Slider(settings.DownloadSpeedLimitKb, 0, 10240, 128, v => v <= 0 ? "不限" : $"{v:0} KB/s",
                v => { settings.DownloadSpeedLimitKb = (int)v; SettingsService.ApplyDownloadSettings(); }), "限速 速度"));

        speed.Rows.Add(new RowDef("同时下载文件数", "并行下载多个文件，太高容易被镜像限流",
            () => Slider(settings.DownloadConcurrency, 1, 32, 1, v => $"{v:0} 个",
                v => { settings.DownloadConcurrency = (int)v; SettingsService.ApplyDownloadSettings(); }), "并发 线程 下载数"));

        speed.Rows.Add(new RowDef("单文件分块数", "大文件切成多块并行拉，弱网下更容易跑满",
            () => Slider(settings.DownloadChunkCount, 1, 64, 1, v => $"{v:0} 块",
                v => { settings.DownloadChunkCount = (int)v; SettingsService.ApplyDownloadSettings(); }), "分块 并行 大文件"));

        speed.Rows.Add(new RowDef("失败重试次数", "单个文件下载失败后的重试上限",
            () => Slider(settings.DownloadRetryCount, 0, 10, 1, v => $"{v:0} 次",
                v => { settings.DownloadRetryCount = (int)v; SettingsService.ApplyDownloadSettings(); }), "重试 失败"));

        speed.Rows.Add(new RowDef("连接超时", "等服务器响应的时间，海外源可以调大",
            () => Slider(settings.DownloadTimeoutSeconds, 5, 120, 5, v => $"{v:0} 秒",
                v => settings.DownloadTimeoutSeconds = (int)v), "超时 网络"));

        var diagnostic = new SectionDef { Caption = "网络体检", Note = "按 DNS → TCP → HTTP 三段计时，能看出到底慢在哪一段。" };

        diagnostic.Rows.Add(new RowDef("测速", "拉一段数据看实际能跑多快（会消耗一点流量）",
            () => SpeedTestRow(), "测速 带宽", Stacked: true));

        diagnostic.Rows.Add(new RowDef("连通性体检", "几个下载站逐个探一遍，看哪个不通",
            () => ProbeRow(), "体检 连通 延迟 ping", Stacked: true));

        var lan = new SectionDef { Caption = "联机" };

        lan.Rows.Add(new RowDef("中继服务器", "房主与房客填同一个地址才碰得到一起", () =>
        {
            var box = Input(settings.EasyTierRelayServer, "tcp://host:11010", 360);
            box.Submitted += () =>
            {
                var text = box.Text?.Trim() ?? string.Empty;
                if (text.Length == 0 || !text.Contains("://", StringComparison.Ordinal))
                {
                    Warn("要写成 tcp://主机:端口 这种形式");
                    return;
                }

                settings.EasyTierRelayServer = text;
                SettingsService.Save();
                Toast("中继服务器已保存");
            };

            return Row("中继服务器", "房主与房客填同一个地址才碰得到一起", box);
        }, "联机 中继 easytier"));

        lan.Rows.Add(new RowDef("保持多人页面运行", "切到别的页面时不拆掉联机会话",
            () => Toggle(settings.KeepMultiplayerAlive, v => settings.KeepMultiplayerAlive = v), "联机 会话"));

        return new CategoryDef
        {
            Name = "网络",
            Icon = IconPaths.Globe,
            Keywords = "网络 下载 源 镜像 速度 测速 联机 curseforge 密钥",
            Sections = { source, speed, diagnostic, lan }
        };
    }

    private CategoryDef Advanced()
    {
        var settings = SettingsService.Current;

        var log = new SectionDef { Caption = "日志", Note = "遇到问题时，日志比截图有用得多。" };

        log.Rows.Add(new RowDef("记录等级", "越往上越安静；排查问题时调到「调试」",
            () => Combo(LogService.AvailableLevels.Select(l => l.Display).ToArray(),
                Math.Max(0, LogService.AvailableLevels.ToList().FindIndex(l => l.Key == settings.LogLevel)), i =>
                {
                    settings.LogLevel = LogService.AvailableLevels[i].Key;
                    SettingsService.Save();
                    LogService.Reinitialize();
                }, 200), "日志 level 等级"));

        log.Rows.Add(new RowDef("保留天数", "超期的日志文件会自动清理",
            () => Slider(settings.LogRetentionDays, 1, 30, 1, v => $"{v:0} 天",
                v => { settings.LogRetentionDays = (int)v; LogService.Reinitialize(); }), "日志 保留 清理"));

        log.Rows.Add(new RowDef("输出到调试器", "同时写一份到调试输出窗口，只有开发时用得上",
            () => Toggle(settings.LogToDebugOutput, v => { settings.LogToDebugOutput = v; LogService.Reinitialize(); }), "日志 调试 debug"));

        log.Rows.Add(new RowDef("日志目录", "当前日志文件就放在这里", () =>
        {
            var text = new TextBlock(LogService.LogDirectory, 12) { VerticalAlignment = VAlign.Center, Width = 420 };
            text.AddClass("tertiary");

            var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            strip.Add(text);
            strip.Add(Btn("打开", () => ShellActions.OpenFolder(LogService.LogDirectory), ButtonKind.Subtle));
            strip.Add(Btn("清理过期", () =>
            {
                var deleted = DiskUsageService.CleanExpiredLogs();
                Toast(deleted > 0 ? $"已清理 {deleted} 个过期日志" : "没有过期日志需要清理");
            }, ButtonKind.Subtle));

            return Row("日志目录", "当前日志文件就放在这里", strip);
        }, "日志 目录 打开", Stacked: true));

        var maintenance = new SectionDef { Caption = "维护" };

        maintenance.Rows.Add(new RowDef("磁盘占用", "游戏目录 / 日志 / 联机内核各占了多少", () =>
        {
            var text = new TextBlock("点「统计」开始算，装了几百个模组时要等一会儿", 12) { VerticalAlignment = VAlign.Center };
            text.AddClass("tertiary");

            var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            strip.Add(Btn("统计", async () =>
            {
                text.Text = "正在统计…";
                var entries = await DiskUsageService.MeasureAsync();
                text.Text = string.Join("  ·  ", entries.Select(e => $"{e.Title} {e.SizeText}"));
            }, ButtonKind.Subtle));
            strip.Add(text);

            return Row("磁盘占用", "游戏目录 / 日志 / 联机内核各占了多少", strip);
        }, "磁盘 空间 占用 大小", Stacked: true));

        maintenance.Rows.Add(new RowDef("配置备份", "导出一份 json，换电脑或者改坏了都能拿回来",
            () => BackupRow(), "备份 导出 导入 配置"));

        maintenance.Rows.Add(new RowDef("崩溃日志自动上传", "崩溃分析里生成的报告会附带上传，方便定位",
            () => Toggle(settings.CrashReportAutoUpload, v => settings.CrashReportAutoUpload = v), "崩溃 报告"));

        var danger = new SectionDef { Caption = "危险操作" };

        danger.Rows.Add(new RowDef("恢复默认设置", "账户、密钥、路径与语言不会被清掉", () =>
            Row("恢复默认设置", "账户、密钥、路径与语言不会被清掉", Btn("恢复默认", () =>
            {
                Dialog.Show(
                    "恢复默认设置",
                    "除了账户、密钥、游戏目录、Java 路径与语言，其余设置都会回到出厂值。",
                    result =>
                    {
                        if (result != DialogResult.Primary)
                            return;

                        SettingsService.ResetToDefaults();
                        SettingsService.ApplyAll();
                        Toast("已恢复默认设置");
                    },
                    new DialogButton("取消", DialogResult.Cancel, ButtonKind.Standard),
                    new DialogButton("恢复", DialogResult.Primary, ButtonKind.Danger));
            }, ButtonKind.Danger)), "重置 默认"));

        return new CategoryDef
        {
            Name = "高级",
            Icon = IconPaths.Code,
            Keywords = "高级 日志 维护 备份 磁盘 重置",
            Sections = { log, maintenance, danger }
        };
    }

    private CategoryDef About()
    {
        var settings = SettingsService.Current;

        var info = new SectionDef { Caption = "版本" };

        info.Rows.Add(new RowDef("当前版本", "启动器本体与运行时", () =>
        {
            var text = new TextBlock($"Vibrantbit 启动器 {AppVersion.Display}   ·   .NET {Environment.Version}  ·   {RuntimeInformationText()}", 12)
            {
                VerticalAlignment = VAlign.Center
            };
            text.AddClass("tertiary");

            var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            strip.Add(text);
            strip.Add(Btn("打开程序目录", () => ShellActions.OpenFolder(AppContext.BaseDirectory), ButtonKind.Subtle));

            return Row("当前版本", "启动器本体与运行时", strip);
        }, "版本 关于", Stacked: true));

        info.Rows.Add(new RowDef("检查更新", "有新版本会直接在窗口里打开更新页",
            () => UpdateCheckRow(), "更新 升级"));

        info.Rows.Add(new RowDef("参与测试版", "能收到 beta / rc 这类未正式发布的版本",
            () => Toggle(settings.UpdateIncludePrerelease, v => settings.UpdateIncludePrerelease = v), "更新 测试"));

        var legal = new SectionDef { Caption = "协议与致谢" };

        legal.Rows.Add(new RowDef("开源协议", "AGPL-3.0-only", () =>
            Row("开源协议", "AGPL-3.0-only", Btn("查看", () => Dialog.Show(
                "开源许可",
                "Vibrantbit 启动器以 AGPL-3.0-only 发布。修改后的版本若在同一网络内提供服务，"
                + "也必须以同样的协议公开源代码。完整文本随程序放在 LICENSE.txt。",
                _ => { },
                new DialogButton("知道了", DialogResult.Primary)), ButtonKind.Subtle)), "协议 许可 license"));

        legal.Rows.Add(new RowDef("致谢", "这个启动器站在谁的肩膀上", () =>
            Row("致谢", "这个启动器站在谁的肩膀上", Btn("查看", () => Dialog.Show(
                "致谢",
                "MinecraftLaunch（启动与版本解析）、BMCLAPI（国内镜像）、Modrinth（模组与整合包）、"
                + "SkiaSharp（界面绘制）、Noto Sans CJK（内置中文字体，OFL 1.1）、EasyTier（联机内核）。"
                + "\n\nMinecraft 是 Mojang Studios 的商标，本项目与其无隶属关系。",
                _ => { },
                new DialogButton("知道了", DialogResult.Primary)), ButtonKind.Subtle)), "致谢 感谢"));

        return new CategoryDef
        {
            Name = "关于",
            Icon = IconPaths.Page,
            Keywords = "关于 版本 更新 协议 致谢",
            Sections = { info, legal }
        };
    }

    // ==================================================================
    //  渲染：分类 / 搜索
    // ==================================================================

    private Element BuildCategoryItem(object item, int index)
    {
        var entry = (CategoryItem)item;
        var active = Theme.Current;

        var icon = new IconView { IconData = entry.Icon, Size = 16 };
        icon.Foreground = index == _categoryList.SelectedIndex ? active.TextPrimary : active.TextSecondary;

        var text = new TextBlock(entry.Name, 13) { VerticalAlignment = VAlign.Center };
        text.Foreground = index == _categoryList.SelectedIndex ? active.TextPrimary : active.TextSecondary;

        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(12, 0, 0, 0) };
        strip.Add(icon);
        strip.Add(text);

        return strip;
    }

    private void OnCategoryChanged(int index)
    {
        if (index < 0 || index >= _categories.Count)
            return;

        _lastCategory = index;

        // 选中态换人：图标与文字要跟着从次级灰变主色
        _categoryList.Refresh();

        if (string.IsNullOrWhiteSpace(_search.Text))
            ShowCategory(_categories[index]);
    }

    private void OnSearchChanged(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            ShowCategory(_categories[Math.Clamp(_categoryList.SelectedIndex, 0, _categories.Count - 1)]);
            return;
        }

        ShowSearch(text.Trim());
    }

    private void ShowCategory(CategoryDef category)
    {
        _host.Clear();

        foreach (var section in category.Sections)
        {
            if (section.Rows.Count == 0)
                continue;

            _host.Add(BuildSection(section));
        }

        // 换分类 = 换一整页设置：新内容淡入 + 上浮，不然就是"啪"地换了一屏字。
        _fade.Play(_host);
    }

    private void ShowSearch(string query)
    {
        // 搜索是逐字触发的，每敲一个键都播 220ms 淡入会闪得没法用 —— 直接落定。
        _fade.Land();
        _host.Clear();

        var matched = new List<CategoryDef>();

        foreach (var category in _categories)
        {
            var hits = new List<RowDef>();
            foreach (var section in category.Sections)
            {
                foreach (var row in section.Rows)
                {
                    var haystack = $"{row.Title} {row.Desc} {row.Keywords} {category.Name} {section.Caption}";
                    if (haystack.Contains(query, StringComparison.OrdinalIgnoreCase))
                        hits.Add(row);
                }
            }

            if (hits.Count == 0)
                continue;

            matched.Add(category);

            var group = new SectionDef { Caption = $"{category.Name}（{hits.Count} 项）" };
            group.Rows.AddRange(hits);
            _host.Add(BuildSection(group));
        }

        if (matched.Count == 0)
        {
            var empty = new TextBlock($"没有找到「{query}」相关的设置", 13);
            empty.AddClass("tertiary");
            empty.Margin = new Thickness(4, 8, 0, 0);
            _host.Add(empty);
        }
    }

    private Element BuildSection(SectionDef section)
    {
        var wrapper = new StackPanel { Spacing = 8 };

        if (!string.IsNullOrEmpty(section.Caption))
        {
            var caption = new TextBlock(section.Caption, 12, true) { Margin = new Thickness(4, 0, 0, 0) };
            caption.AddClass("tertiary");
            wrapper.Add(caption);
        }

        var body = new StackPanel { Spacing = 0 };
        for (var i = 0; i < section.Rows.Count; i++)
        {
            if (i > 0)
                body.Add(new Divider(0));

            // 条目自带的构造函数只造「右边那块控件」，标题/说明由这里统一包成一行。
            // 少数条目（预设色板那种）自己就返回了一整行，直接用它。
            var def = section.Rows[i];
            var built = def.Build();

            var row = built as SettingRow ?? new SettingRow(def.Title, def.Desc) { Content = built };
            row.Stacked = def.Stacked;
            body.Add(row);
        }

        var card = new Border { Child = body, Padding = new Thickness(18, 8, 18, 8) };
        card.AddClass("card");
        wrapper.Add(card);

        if (!string.IsNullOrEmpty(section.Note))
        {
            var note = new TextBlock(section.Note, 12) { Margin = new Thickness(4, 6, 0, 0), Wrap = TextWrap.Wrap };
            note.AddClass("tertiary");
            wrapper.Add(note);
        }

        ThemePainter.Apply(wrapper);
        return wrapper;
    }

    // ==================================================================
    //  行的构造
    // ==================================================================

    private static SettingRow Row(string title, string? desc, Element? content)
    {
        var row = new SettingRow(title, desc);
        if (content is not null)
            row.Content = content;
        return row;
    }

    private static Element Toggle(bool value, Action<bool> apply)
    {
        var check = new CheckBox { Text = "开启", FontSize = 12, IsChecked = value };
        check.Changed += v =>
        {
            apply(v);
            SettingsService.Save();
        };

        return check;
    }

    private static Element Slider(double value, double min, double max, double step,
        Func<double, string> format, Action<double> apply)
    {
        var label = new TextBlock(format(value), 12) { VerticalAlignment = VAlign.Center, Width = 78 };
        label.AddClass("tertiary");

        var slider = new Slider { Width = 240, Minimum = min, Maximum = max, Step = step, Value = Math.Clamp(value, min, max) };
        slider.ValueChanged += v =>
        {
            label.Text = format(v);
            apply(v);
            SettingsService.Save();
        };

        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        strip.Add(slider);
        strip.Add(label);
        return strip;
    }

    private static Element Combo(string[] items, int index, Action<int> apply, double width = 200)
    {
        var combo = new ComboBox { Width = width };
        foreach (var item in items)
            combo.Items.Add(item);

        combo.SelectedIndex = Math.Clamp(index, 0, items.Length - 1);
        combo.SelectionChanged += i =>
        {
            if (i < 0)
                return;

            apply(i);
            SettingsService.Save();
        };

        return combo;
    }

    /// <summary>分段胶囊：三选一用一串并排的胶囊，比下拉框少一次点击。</summary>
    private static Element Segment(string[] labels, int index, Action<int> apply)
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        var buttons = new List<RadioButton>();

        for (var i = 0; i < labels.Length; i++)
        {
            var option = new RadioButton
            {
                Text = labels[i],
                GroupName = "seg",
                Segment = true,
                Height = 28,
                MinWidth = 76,
                FontSize = 12
            };

            var chosen = i;
            option.Changed += v =>
            {
                if (!v)
                    return;

                apply(chosen);
                SettingsService.Save();
            };

            buttons.Add(option);
            strip.Add(option);
        }

        buttons[Math.Clamp(index, 0, buttons.Count - 1)].IsChecked = true;

        var bar = new Border { Child = strip, CornerRadius = 999, Padding = new Thickness(2) };
        bar.AddClass("sunken");
        return bar;
    }

    private static TextBox Input(string value, string placeholder, double width, bool multiline = false, int lines = 1)
    {
        var box = new TextBox
        {
            Width = width,
            PlaceholderText = placeholder,
            Text = value ?? string.Empty
        };

        if (multiline)
        {
            box.Multiline = true;
            box.VisibleLines = lines;
        }
        else
        {
            box.Height = 34;
        }

        return box;
    }

    private static Button Btn(string text, Action onClick, ButtonKind kind = ButtonKind.Standard)
    {
        var button = new Button(text, kind, onClick) { Padding = new Thickness(14, 7) };
        return button;
    }

    /// <summary>路径类：输入框 + 浏览 + 打开。空值表示「跟随游戏目录」。</summary>
    private static Element PathPicker(string value, string placeholder, Action<string> apply, Func<string> fallback)
    {
        var box = Input(value, placeholder, 280);
        box.Submitted += () =>
        {
            apply(box.Text?.Trim() ?? string.Empty);
            SettingsService.Save();
            Toast("目录已更新");
        };

        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        strip.Add(box);
        strip.Add(Btn("浏览", async () =>
        {
            var path = AppServices.FilePicker is { } picker
                ? await picker.PickFolderAsync("选择目录")
                : null;

            if (string.IsNullOrWhiteSpace(path))
                return;

            box.Text = path;
            apply(path);
            SettingsService.Save();
            Toast("目录已更新");
        }, ButtonKind.Subtle));

        strip.Add(Btn("打开", () =>
        {
            var path = string.IsNullOrWhiteSpace(box.Text) ? fallback() : box.Text!.Trim();
            ShellActions.OpenFolder(path);
        }, ButtonKind.Subtle));

        return strip;
    }

    private static Element WindowSizeRow()
    {
        var settings = SettingsService.Current;

        var width = Input(settings.WindowWidth.ToString(), "854", 96);
        var height = Input(settings.WindowHeight.ToString(), "480", 96);
        var hint = new TextBlock("宽 × 高", 12) { VerticalAlignment = VAlign.Center };
        hint.AddClass("tertiary");

        void Apply()
        {
            if (int.TryParse(width.Text, out var w) && w >= 320 && w <= 7680)
                settings.WindowWidth = w;

            if (int.TryParse(height.Text, out var h) && h >= 240 && h <= 4320)
                settings.WindowHeight = h;

            SettingsService.Save();
        }

        width.Submitted += Apply;
        height.Submitted += Apply;

        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        strip.Add(width);
        strip.Add(new TextBlock("×", 12) { VerticalAlignment = VAlign.Center });
        strip.Add(height);
        strip.Add(hint);
        return strip;
    }

    private static Element CustomArgsRow()
    {
        var settings = SettingsService.Current;

        var check = new CheckBox { Text = "启用", FontSize = 12, IsChecked = settings.UseCustomGameArgs };
        var box = Input(settings.GameArgs, "-Dfile.encoding=UTF-8", 300);
        box.IsEnabled = settings.UseCustomGameArgs;

        check.Changed += v =>
        {
            settings.UseCustomGameArgs = v;
            box.IsEnabled = v;
            SettingsService.Save();
        };

        box.Submitted += () =>
        {
            settings.GameArgs = box.Text?.Trim() ?? string.Empty;
            SettingsService.Save();
            Toast("自定义参数已保存");
        };

        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        strip.Add(check);
        strip.Add(box);
        return strip;
    }

    private static Element DynamicWallpaperRow()
    {
        var settings = SettingsService.Current;
        var current = DynamicArt.Resolve(settings.DynamicWallpaperId);
        var isFile = DynamicArt.IsFile(current);
        var builtinIndex = Array.FindIndex(DynamicArt.Builtins, b => b.Id == current);

        var combo = new ComboBox { Width = 200, Placeholder = "选择动态壁纸" };
        foreach (var art in DynamicArt.Builtins)
            combo.Items.Add(art.Name);
        combo.Items.Add("选择动图…");

        var previousIndex = isFile ? -1 : (builtinIndex >= 0 ? builtinIndex : 0);
        if (isFile)
            combo.Placeholder = $"动图：{Path.GetFileName(current)}";
        combo.SelectedIndex = previousIndex;

        var reverting = false;
        combo.SelectionChanged += async i =>
        {
            if (reverting)
                return;

            if (i >= 0 && i < DynamicArt.Builtins.Length)
            {
                settings.DynamicWallpaperId = DynamicArt.Builtins[i].Id;
                settings.BackgroundMode = "Dynamic";
                SettingsService.Save();
                SettingsService.ApplyBackground();
                return;
            }

            if (i != DynamicArt.Builtins.Length)
                return;

            var path = AppServices.FilePicker is { } picker
                ? await picker.PickFileAsync("选择动态壁纸（GIF / 动态 WebP）", "gif", "webp", "png", "jpg", "jpeg")
                : null;

            if (string.IsNullOrWhiteSpace(path))
            {
                // 取消选择：把下拉框还原到原来的项，别再触发一次回调
                reverting = true;
                combo.SelectedIndex = previousIndex;
                reverting = false;
                return;
            }

            settings.DynamicWallpaperId = path;
            settings.BackgroundMode = "Dynamic";
            SettingsService.Save();
            SettingsService.ApplyBackground();
            Toast("动态壁纸已更换");
        };

        return Row("动态壁纸", "内置网格扭曲 / 流光，也可以选本地 GIF 或动态 WebP", combo);
    }

    private static Element AccentSwatchesRow()
    {
        var settings = SettingsService.Current;

        // 两行四列固定摆位：WrapPanel 会按宽度挤出「7 + 1」这种断行，看着像漏了一个。
        var grid = new Grid { RowSpacing = 8, ColumnSpacing = 8 };
        for (var c = 0; c < 4; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var r = 0; r < 2; r++)
            grid.RowDefinitions.Add(new RowDefinition());

        for (var i = 0; i < AccentPresets.Length; i++)
        {
            var preset = AccentPresets[i];

            var swatch = new Border
            {
                Width = 12,
                Height = 12,
                CornerRadius = 6,
                Background = preset.PrimaryColor,
                VerticalAlignment = VAlign.Center
            };

            var name = new TextBlock(preset.Name, 12) { VerticalAlignment = VAlign.Center };
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Add(swatch);
            content.Add(name);

            var selected = !settings.AccentFollowsWallpaper && string.Equals(preset.Primary, settings.AccentColor, StringComparison.OrdinalIgnoreCase);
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
                if (!settings.AccentFollowsWallpaper && string.Equals(settings.AccentColor, preset.Primary, StringComparison.OrdinalIgnoreCase))
                    return;

                settings.AccentFollowsWallpaper = false;
                settings.AccentColor = preset.Primary;
                settings.AccentColorEnd = preset.GradientEnd;
                SettingsService.Save();
                SettingsService.ApplyAccentChange();
            };

            Grid.SetRow(button, i / 4);
            Grid.SetColumn(button, i % 4);
            grid.Add(button);
        }

        return grid;
    }

    private static Element UpdateCheckRow()
    {
        var status = new TextBlock("还没检查过", 12) { VerticalAlignment = VAlign.Center };
        status.AddClass("tertiary");

        var button = Btn("立即检查", async () =>
        {
            status.Text = "正在检查…";
            var result = await UpdateService.CheckAsync(SettingsService.Current.UpdateIncludePrerelease);

            if (result.Status == UpdateCheckStatus.UpdateAvailable && result.Latest is not null)
            {
                status.Text = $"发现新版本 {result.Latest.TagName}";
                AppServices.Shell?.ShowUpdate(result.Latest);
                return;
            }

            status.Text = result.Message;
        }, ButtonKind.Subtle);

        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        strip.Add(button);
        strip.Add(status);
        return strip;
    }

    private static Element SpeedTestRow()
    {
        var status = new TextBlock("还没测过", 12) { VerticalAlignment = VAlign.Center, Width = 320 };
        status.AddClass("tertiary");

        var button = Btn("开始测速", async () =>
        {
            status.Text = "正在测速…";
            var progress = new Progress<string>(text => status.Text = text);

            try
            {
                var result = await SpeedTestService.RunAsync(8, progress);
                status.Text = $"单连接 {SpeedTestService.FormatSpeed(result.SingleBytesPerSecond)}   ·   "
                    + $"8 连接 {SpeedTestService.FormatSpeed(result.MultiBytesPerSecond)}";
            }
            catch (Exception ex)
            {
                status.Text = "测速失败：" + ex.Message;
            }
        }, ButtonKind.Subtle);

        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        strip.Add(button);
        strip.Add(status);
        return strip;
    }

    private static Element ProbeRow()
    {
        var status = new TextBlock("还没体检过", 12) { VerticalAlignment = VAlign.Center, Width = 460, Wrap = TextWrap.Wrap };
        status.AddClass("tertiary");

        var button = Btn("开始体检", async () =>
        {
            status.Text = "正在逐个探测…";

            try
            {
                var results = await NetworkDiagnostics.RunAsync();
                var ok = results.Count(r => r.Ok);
                var detail = string.Join("   ", results.Select(r => $"{r.Name} {r.Verdict}"));
                status.Text = $"{ok}/{results.Count} 通   ·   {detail}";
            }
            catch (Exception ex)
            {
                status.Text = "体检失败：" + ex.Message;
            }
        }, ButtonKind.Subtle);

        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        strip.Add(button);
        strip.Add(status);
        return strip;
    }

    private static Element BackupRow()
    {
        var status = new TextBlock("导出的文件不含账户与密钥", 12) { VerticalAlignment = VAlign.Center };
        status.AddClass("tertiary");

        var export = Btn("导出", async () =>
        {
            var path = AppServices.FilePicker is { } picker
                ? await picker.PickSaveFileAsync("保存配置备份", $"vibrantbit-settings-{DateTime.Now:yyyyMMdd}.json", "json")
                : null;

            if (string.IsNullOrWhiteSpace(path))
                return;

            var count = SettingsBackupService.Export(path);
            status.Text = $"已导出 {count} 项 → {Path.GetFileName(path)}";
        }, ButtonKind.Subtle);

        var import = Btn("导入", async () =>
        {
            var path = AppServices.FilePicker is { } picker
                ? await picker.PickFileAsync("选择配置备份", "json")
                : null;

            if (string.IsNullOrWhiteSpace(path))
                return;

            var result = SettingsBackupService.Import(path);
            if (!result.Succeeded)
            {
                status.Text = "导入失败：" + result.Error;
                return;
            }

            SettingsService.Load();
            SettingsService.ApplyAll();
            status.Text = $"已导入 {result.Applied} 项（跳过 {result.Skipped} 项本机相关设置）";
            Toast("配置已导入");
        }, ButtonKind.Subtle);

        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        strip.Add(export);
        strip.Add(import);
        strip.Add(status);
        return strip;
    }

    // ==================================================================
    //  小工具
    // ==================================================================

    private static int IndexOf(string[] values, string? value)
    {
        if (string.IsNullOrEmpty(value))
            return 0;

        for (var i = 0; i < values.Length; i++)
        {
            if (string.Equals(values[i], value, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return 0;
    }

    private static void SetTheme(string key)
    {
        // 值没变就别再刷一次主题：Theme.Changed 会重建整页，白重建一次会丢掉滚动位置。
        if (string.Equals(SettingsService.Current.Theme, key, StringComparison.OrdinalIgnoreCase))
            return;

        SettingsService.Current.Theme = key;
        SettingsService.Save();
        SettingsService.ApplyTheme();
    }

    private static void SetLanguage(int index)
    {
        var key = LanguageKeys[Math.Clamp(index, 0, LanguageKeys.Length - 1)];
        SettingsService.Current.Language = key;
        SettingsService.Save();

        var language = key == "en-US" ? AppLanguage.English : AppLanguage.Chinese;
        Localize.SetLanguage(language);
    }

    private static string RuntimeInformationText()
        => System.Runtime.InteropServices.RuntimeInformation.OSDescription.Trim();

    private static void Toast(string message) => AppServices.Notifications?.Success(message);

    private static void Warn(string message) => AppServices.Notifications?.Warning(message);
}
