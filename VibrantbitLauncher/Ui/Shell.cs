using SkiaSharp;
using Vibrant.UI.Platform;
using VibrantbitLauncher.Helpers;
using VibrantbitLauncher.Localization;
using MinecraftLaunch.Base.Models.Authentication;
using VibrantbitLauncher.Models;
using VibrantbitLauncher.Services;
using VibrantbitLauncher.Services.Download;
using CommunityToolkit.Mvvm.Messaging;
using VibrantbitLauncher.Pages;

namespace VibrantbitLauncher;

/// <summary>
/// 启动器外壳：标题栏 + 侧栏 + 页面宿主 + 轻提示。
/// 负责所有"壳层"状态（当前页、导航高亮、壁纸、语言重建），不放业务。
/// </summary>
public sealed class Shell
{
    private readonly Dictionary<string, NavEntry> _nav = new(StringComparer.Ordinal);

    private Element _root = null!;
    private StackPanel _navHost = null!;
    private StackPanel _navBottom = null!;
    private Border _railBar = null!;
    private Border _pageInner = null!;
    private StackPanel _toastHost = null!;
    private Image _wallpaper = null!;
    private Border _wallpaperScrim = null!;
    private DynamicWallpaper _dynamicWallpaper = null!;
    private TitleBar _titleBar = null!;
    private MotionHost _motion = new();

    /// <summary>
    /// Shell 级动效驱动器，页面可以借它播自己的微动效（如版本号换装的淡入上浮）。
    /// 叫 MotionFx 是为了不遮住框架的 <c>Vibrant.UI.Motion</c> 静态类。
    /// </summary>
    public MotionHost MotionFx => _motion;

    /// <summary>离屏截图模式：跳过进场动效，直接落定。</summary>
    private bool _motionless;

    /// <summary>内置壁纸里当默认的那张：设置里没指定图片时用它。</summary>
    private const string DefaultWallpaperPath = "/Assets/bg1.jpg";

    // ===== 现代工作台导航舱（固定收起 + 悬浮玻璃 + 可拖拽停靠四边） =====

    /// <summary>导航舱与窗口边缘 / 内容区之间的固定间距。</summary>
    private const double NavGap = 12;

    /// <summary>导航舱的厚度：竖排停靠时是宽度，横排停靠时是高度。</summary>
    private const double NavThickness = 64;

    /// <summary>按下后移动超过这么多像素才算拖拽，否则仍然按点击处理。</summary>
    private const double NavDragThreshold = 5;

    private NavDockPane _navPane = null!;
    private Grid _navGrid = null!;

    /// <summary>导航舱停靠的边：Left / Right / Top / Bottom。</summary>
    private string _navDock = "Left";

    private Element? _navDragSource;
    private bool _navDragging;
    private Point _navDragStart;
    private Point _navDragPointer;

    private BackgroundChangedMessage? _background;

    private ShellPage? _current;
    private string _currentKey = string.Empty;
    private readonly Stack<string> _history = new();
    private bool _navigatingBack;

    public Application App { get; }

    public VisualRoot Root { get; }

    public StackPanel ToastHost => _toastHost;

    /// <summary>
    /// 列表行建好之后的附加处理。行模板里没法写"取当前值再订阅变化"这种逻辑
    /// （框架的绑定只做单向赋值），页面在 OnShown 挂上来、OnHidden 摘掉。
    /// </summary>
    public static Action<Element>? RowMaterialized { get; set; }

    private sealed record NavEntry(NavItem? Item, Func<ShellPage> Factory);

    public Shell(Application app)
    {
        App = app;
        Root = new VisualRoot();
        AppServices.Shell = this;
    }

    /// <summary>装配主窗口并开始跑帧循环。</summary>
    public void Start()
    {
        // 无头自检（截图 / 冒烟）只排一两次版就拍，进场动效来不及播完会把页面
        // 停在 Opacity=0 —— 必须在首次 ShowPage 之前关掉，不能等到各分支里。
        _motionless = Environment.GetEnvironmentVariable("VBL_PNG") is { Length: > 0 }
            || Environment.GetEnvironmentVariable("VBL_SMOKE") == "1";
        _root = Xaml.LoadResource(typeof(Shell).Assembly, "Ui.MainWindow.xaml", this);
        Root.Content = _root;

        _navHost = new StackPanel { Spacing = 4 };
        _navBottom = new StackPanel { Spacing = 4 };
        _railBar = Xaml.Find<Border>(_root, "RailBar")!;
        _pageInner = Xaml.Find<Border>(_root, "PageInner")!;
        _toastHost = Xaml.Find<StackPanel>(_root, "ToastHost")!;
        _wallpaper = Xaml.Find<Image>(_root, "Wallpaper")!;
        _wallpaperScrim = Xaml.Find<Border>(_root, "WallpaperScrim")!;

        // 动态壁纸层：垫在可读性遮罩下面（静态壁纸位置的下方），遮罩的雾化与暗角才会真的盖在它上面
        _dynamicWallpaper = new DynamicWallpaper { IsVisible = false };
        if (_root is Panel layers)
        {
            var scrimIndex = IndexOfChild(layers, _wallpaperScrim);
            layers.Insert(scrimIndex, _dynamicWallpaper);
        }

        // 壁纸铺满整窗：不摘掉命中权的话，从根节点做命中测试会被它整张吞掉，
        // 页面上所有按钮都变成"点不到"（冒烟自检的按钮中心检查会全红）。
        _wallpaper.HitTestMode = HitTestMode.None;
        _wallpaperScrim.HitTestMode = HitTestMode.None;
        _titleBar = Xaml.Find<TitleBar>(_root, "Title")!;

        // 动效驱动器：0 尺寸、不命中，只借全树 Tick 驱动页面转场与壁纸呼吸
        // 动效驱动器挂到顶层 Grid：Grid 是叠加布局，0 尺寸的它不挤任何兄弟。
        // 千万别塞进 DockPanel —— 最后一个子元素会变成 fill 子元素，把 PageInner 的
        // 布局顶掉（冒烟的按钮中心命中检查当场红了 42 个）。
        _motion.HitTestMode = HitTestMode.None;
        if (_root is Grid topGrid)
            topGrid.Add(_motion);

        _motion.AttachWallpaper(_wallpaper);
        _motion.Instant = _motionless;

        AppServices.Notifications = new NotificationService(_toastHost);
        AppServices.Dialogs = new DialogService();
        AppServices.FilePicker = new FilePickerService();

        // 列表行是 DataTemplate 现场生成的，不经过 ShellPage.Load，单独挂一次上色。
        // 页面还能挂一个附加钩子（比如给行里的勾选框补初始值），串在上色之后。
        TemplateHooks.Materialized = element =>
        {
            ThemePainter.Apply(element);
            RowMaterialized?.Invoke(element);
        };

        // 导航栏固定收起（只留图标）：建出玻璃舱并把它按上次停靠的边放好。
        // 这个顺序很重要：导航项要先进订阅表，ShellPage 路由才找得到人。
        BuildNavDock();
        BuildBrand();
        BuildNavigation();
        ApplyNavDock(SettingsService.Current.NavigationDock);

        Theme.Changed += OnThemeChanged;
        Localize.Changed += OnLanguageChanged;

        // 背景是"外壳"的事：设置页只广播配置，真正换图/换底色的地方在这里。
        WeakReferenceMessenger.Default.Register<BackgroundChangedMessage>(this, (_, message) =>
            Ui.Post(() =>
            {
                _background = message;
                ApplyBackgroundVisual();
            }));

        // 主题是设置里读出来的，必须等 ApplyAll 之后再刷外壳 ——
        // 早刷一遍的话 `Theme.Current` 还是默认浅色，深色模式下侧栏会停在浅色上。
        SettingsService.ApplyAll();
        ApplyChrome();

        ShowPage("launch");

        // 静态截图自检：VBL_PNG=<目录> 时把 VBL_PAGES 里列的页面离屏渲染成 PNG 后退出。
        // 无窗口、不抢焦点，纯给"改了布局想看一眼"用（离屏后端不画画，得自己开画布）。
        if (Environment.GetEnvironmentVariable("VBL_PNG") is { Length: > 0 } pngDir)
        {
            RunSnapshots(pngDir);
            return;
        }

        if (!_motionless && SettingsService.Current.IsFirstRun)
            StartOnboarding();

        if (Environment.GetEnvironmentVariable("VBL_SMOKE") == "1")
        {
            RunSmoke();
            return;
        }

        // 托盘要等窗口真正建出来才能挂（Shell_NotifyIcon 要窗口句柄），
        // 所以挂在 Shown 上，而不是在 Run 之前直接调。
        App.Shown += SetupTray;

        // 临时自检：VBL_SUBSEQ="settings:2" —— 启动 2.5s 后打开设置页，再 1.5s 后切到第 3 个分类，
        // 供外部连拍验证子导航转场。用完即删。
        if (Environment.GetEnvironmentVariable("VBL_SUBSEQ") is { Length: > 0 } subseq)
        {
            var parts = subseq.Split(':');
            var pageKey = parts[0];
            var sel = parts.Length > 1 && int.TryParse(parts[1], out var s) ? s : 1;
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                await System.Threading.Tasks.Task.Delay(2500);
                Ui.Post(() => ShowPage(pageKey));
                await System.Threading.Tasks.Task.Delay(1500);
                Ui.Post(() =>
                {
                    // 直接走页面自己的分类切换入口（反射调私有方法，避免依赖 XAML 控件名）
                    var method = _current!.GetType().GetMethod(
                        "OnCategoryChanged",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                        ?? _current.GetType().GetMethod(
                        "Select",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    method?.Invoke(_current, new object[] { sel });
                    System.IO.File.WriteAllText(
                        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vbl-subseq.txt"),
                        $"switched {pageKey} -> {sel} at {DateTime.Now:HH:mm:ss.fff}");
                });
            });
        }

        App.Run(Root);
    }

    /// <summary>
    /// 冒烟自检：把每个页面都建一遍再丢掉，任何 XAML 解析 / 绑定问题都会在这里当场抛出来。
    /// 只在 <c>VBL_SMOKE=1</c> 时跑，跑完直接退出，不进入帧循环。
    /// </summary>
    private void RunSmoke()
    {
        // XAML 里写错 / 框架不支持的属性只会走 Trace，默认没人看。
        // 自检时接一个监听器，把「已跳过」这类问题全部打出来。
        System.Diagnostics.Trace.Listeners.Add(
            new System.Diagnostics.TextWriterTraceListener(Console.Error) { TraceOutputOptions = 0 });

        var failed = 0;

        foreach (var key in new[] { "launch", "account", "downloadHub", "downloadCenter", "multiplayer", "p2p", "voice", "settings", "versions", "download", "install", "mods", "resources", "java", "news", "modDetail", "modOverview", "welcome", "quickSetup" })
        {
            try
            {
                ShowPage(key);

                // 光建页面不够：列表行是 DataTemplate 现场生成的，只有真的建一行才会暴露
                // 模板里的解析错误，所以这里对每个带模板的 ListView 都试建一行。
                foreach (var list in FindAll<ListView>(_current!.Root))
                {
                    if (list.ItemTemplate is not { } template)
                        continue;

                    try
                    {
                        template.Build(null);
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException($"{key} 的列表行模板有问题：{ex.Message}", ex);
                    }
                }

                // 页面要真的排一遍才有 Bounds：否则下面的命中检查全是 0。
                Root.Measure(new Size(App.ClientSize.Width, App.ClientSize.Height));
                Root.Arrange(new Rect(0, 0, App.ClientSize.Width, App.ClientSize.Height));

                CheckButtonCenters(key);

                Console.Error.WriteLine($"[smoke] {key} ok");
            }
            catch (Exception ex)
            {
                failed++;
                Console.Error.WriteLine($"[smoke] {key} 失败：{ex.GetType().Name}: {ex.Message}");
            }
        }

        Console.Error.WriteLine(failed == 0 ? "[smoke] 全部通过" : $"[smoke] {failed} 个页面失败");
        Environment.ExitCode = failed == 0 ? 0 : 2;
        App.Exit();
    }

    /// <summary>
    /// 命中检查：每个可见按钮的**正中心**必须点得中它自己。
    ///
    /// <para>
    /// 这条专门盯「按钮里放了图标 + 两行文字」的写法 —— 命中的永远是最深的那个 TextBlock，
    /// 如果事件不往可交互祖先冒泡，按钮就只有没被内容盖住的边缘能点，中间点上去毫无反应。
    /// </para>
    /// </summary>
    private void CheckButtonCenters(string pageKey)
    {
        if (_current is null)
            return;

        var root = Root;
        var misses = new List<string>();

        // 轻提示是页面之上的浮层，会盖住右下角的按钮；这里只检查页面自身的命中，
        // 先把浮层摘掉，否则「皮肤不可用」这类提示会让无关按钮误报成点不到。
        ToastHost.Clear();

        foreach (var button in FindAll<Button>(_current.Root))
        {
            if (!button.IsVisible || !button.IsEnabled
                || button.Bounds.Width < 32 || button.Bounds.Height < 16)
                continue;

            var center = ToRoot(button, root, new Point(button.Bounds.Width / 2, button.Bounds.Height / 2));

            // 滚到视口外的按钮点不到是正常的（设置页一屏放不下）
            if (center.X < 0 || center.Y < 0
                || center.X > App.ClientSize.Width || center.Y > App.ClientSize.Height)
                continue;

            // 滚动容器会把内容裁在视口里：中心点落在视口外的按钮同样点不到，不算漏
            if (IsClippedOut(button, root, center))
                continue;

            var hit = root.HitTest(center);

            // 排障开关：关掉冒泡，直接拿"最深命中"比较 —— 用来确认这条检查真的能抓到问题
            var target = Environment.GetEnvironmentVariable("VBL_HIT_RAW") == "1"
                ? hit
                : Application.InteractiveTarget(hit) ?? hit;

            if (!ReferenceEquals(target, button))
            {
                var label = string.IsNullOrEmpty(button.Text) ? "(无文字按钮)" : button.Text;
                misses.Add($"{label} @{center.X:0},{center.Y:0} → {target?.GetType().Name ?? "null"}");
            }
        }

        if (misses.Count > 0)
            Console.Error.WriteLine($"[hit] {pageKey}：{misses.Count} 个按钮中心点没命中自己 —— {string.Join("；", misses)}");
    }

    /// <summary>元素局部坐标 → 根坐标（逐层累加 Bounds，框架没有现成的 TranslatePoint）。</summary>
    private static Point ToRoot(Element element, Element root, Point local)
    {
        var point = local;
        for (var e = element; e is not null && !ReferenceEquals(e, root); e = e.Parent)
            point = new Point(point.X + e.Bounds.X, point.Y + e.Bounds.Y);

        return point;
    }

    /// <summary>
    /// 根坐标下的点是否已经落在某个裁剪祖先（滚动视口 / ClipToBounds 容器）之外。
    /// 这种按钮肉眼只露出半截、中心点被裁掉，命中不到自己是布局的必然结果，不该报成问题。
    /// </summary>
    private static bool IsClippedOut(Element element, Element root, Point center)
    {
        for (var ancestor = element.Parent; ancestor is not null && !ReferenceEquals(ancestor, root); ancestor = ancestor.Parent)
        {
            if (ancestor is not ScrollViewer && !ancestor.ClipToBounds)
                continue;

            var origin = ToRoot(ancestor, root, new Point(0, 0));
            var viewport = new Rect(origin.X, origin.Y, ancestor.Bounds.Width, ancestor.Bounds.Height);
            if (!viewport.Contains(center))
                return true;
        }

        return false;
    }

    /// <summary>
    /// 离屏截图：把指定页面排一遍、画进 SKSurface、存成 PNG。
    ///
    /// <para>
    /// 布局与绘制的问题（元素错位、文本重影、图标被裁）只有真出像素才看得出来，
    /// 而真开窗会抢焦点。离屏后端不发 Paint，所以这里自己开画布、自己调
    /// <see cref="Element.Render"/>，与 <c>Application</c> 每帧走的是同一条路径
    /// （先 canvas.Clear 再根节点 Render）。
    /// </para>
    /// </summary>
    private void RunSnapshots(string dir)
    {
        System.Diagnostics.Trace.Listeners.Add(
            new System.Diagnostics.TextWriterTraceListener(Console.Error) { TraceOutputOptions = 0 });

        Directory.CreateDirectory(dir);

        var width = (int)Math.Round(App.ClientSize.Width);
        var height = (int)Math.Round(App.ClientSize.Height);

        // 离屏这条路没有真窗口，有的后端这时 ClientSize 还是 0 —— 0 尺寸建不出 surface
        // （SKSurface.Create 返回 null，接着 NRE 在几十行之后，看着像别的地方炸了）。
        // 宽度也能用 VBL_PNG_WIDTH / VBL_PNG_HEIGHT 指定，方便单独拍窄栏。
        if (int.TryParse(Environment.GetEnvironmentVariable("VBL_PNG_WIDTH"), out var w) && w > 200)
            width = w;
        else if (width < 200)
            width = 1180;

        if (int.TryParse(Environment.GetEnvironmentVariable("VBL_PNG_HEIGHT"), out var h) && h > 200)
            height = h;
        else if (height < 200)
            height = 760;

        var pages = (Environment.GetEnvironmentVariable("VBL_PAGES") ?? "launch").Split(
            ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var rawKey in pages)
        {
            if (rawKey == "probe")
            {
                RenderProbe(dir);
                continue;
            }

            if (rawKey == "live")
            {
                RenderLiveDetail(dir, width, height);
                continue;
            }

            if (rawKey == "crash")
            {
                RenderCrashPanelSample(dir, width, height);
                continue;
            }

            if (rawKey == "discover")
            {
                RenderLiveDiscover(dir, width, height);
                continue;
            }

            if (rawKey == "overview")
            {
                RenderLiveOverview(dir, width, height);
                continue;
            }

            if (rawKey == "skin3d")
            {
                RenderSkin3D(dir);
                continue;
            }

            // 下载中心可以指定分类：downloadHub@3 就是「整合包」那一档（0 主页 / 1 Minecraft / 2 模组 / 3 整合包）。
            // 不带这个的话，从启动页点进整合包这条路径永远拍不到 —— 而它恰恰是
            // 「跳错页 / 脱了壳」最容易出问题的地方。
            var key = rawKey;
            if (rawKey.StartsWith("downloadHub@", StringComparison.Ordinal)
                && int.TryParse(rawKey["downloadHub@".Length..], out var category))
            {
                AppNavigation.PendingDownloadCategory = category;
                key = "downloadHub";
            }

            ShowPage(key);

            // 两轮"排版 → 跑一帧"：第一轮常有东西在 Measure 里才申请下一帧（列表建行就是），
            // 只排一次会拍到空列表。
            for (var pass = 0; pass < 3; pass++)
            {
                Root.Measure(new Size(width, height));
                Root.Arrange(new Rect(0, 0, width, height));
                Root.Tick(0.016);
            }

            Root.Measure(new Size(width, height));
            Root.Arrange(new Rect(0, 0, width, height));

            using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            if (surface is null)
            {
                // 建不出画布就是环境问题，别让它以 NRE 的形式出现在日志里。
                Console.Error.WriteLine($"[png] {key} 建不出 {width}×{height} 的画布，跳过");
                continue;
            }

            var canvas = surface.Canvas;
            canvas.Clear(SKColors.White);

            // 把 surface 交给上下文：磨砂玻璃要回读像素，离屏这条路径也得同样能"磨"，
            // 否则截图和真机看到的不是同一个界面。
            var rc = new RenderContext(canvas, 1) { Surface = surface };
            Root.Render(rc);

            if (rc.Depth != 0)
                Console.Error.WriteLine($"[png] {key} 的 Push/Pop 不配对：depth={rc.Depth}");

            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            var path = Path.Combine(dir, rawKey.Replace('@', '-') + ".png");
            using var file = File.Create(path);
            data.SaveTo(file);

            Console.Error.WriteLine($"[png] {key} → {path}（{width}×{height}）");
        }

        Environment.ExitCode = 0;
        App.Exit();
    }

    /// <summary>只在 <c>VBL_PAGES=skin3d</c> 时跑：用默认 Steve 皮肤离屏渲染 3D 预览自检。</summary>
    private static void RenderSkin3D(string dir)
    {
        const int w = 280;
        const int h = 360;
        var view = new SkinPreview3D { AutoRotate = false };
        view.SetSkin(SkinService.TryReadDefaultSteveSkin(),
            Environment.GetEnvironmentVariable("VBL_SKIN3D_SLIM") == "1");
        view.Measure(new Size(w, h));
        view.Arrange(new Rect(0, 0, w, h));
        view.Tick(0.016);

        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface is null)
            return;

        surface.Canvas.Clear(SKColors.White);
        view.Render(new RenderContext(surface.Canvas, 1));

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(Path.Combine(dir, "skin3d.png"));
        data.SaveTo(file);
        Console.Error.WriteLine("[png] skin3d → " + Path.Combine(dir, "skin3d.png"));
    }

    /// <summary>
    /// 真实数据样张：拿一个真项目（Sodium）走一遍「资源详情页」，等文件列表拉回来再截图。
    /// 只在 <c>VBL_PAGES=live</c> 时跑，用来确认网络那一层真的通了 —— 页面能建起来不代表有内容。
    /// </summary>
    private void RenderLiveDetail(string dir, int width, int height)
    {
        System.Diagnostics.Trace.Listeners.Add(
            new System.Diagnostics.TextWriterTraceListener(Console.Error) { TraceOutputOptions = 0 });

        ShowModDetail("AANobbMI", ModrinthSearchService.TypeMod);
        var page = _current as ModDetailPage;

        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline && (page?.FileCount ?? 0) == 0)
            Thread.Sleep(100);

        Console.Error.WriteLine($"[live] 文件数 = {page?.FileCount ?? -1}");

        Root.Measure(new Size(width, height));
        Root.Arrange(new Rect(0, 0, width, height));

        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);

        var rc = new RenderContext(canvas, 1) { Surface = surface };
        Root.Render(rc);

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        var path = Path.Combine(dir, "live.png");
        using var file = File.Create(path);
        data.SaveTo(file);

        Console.Error.WriteLine($"[png] live → {path}（{width}×{height}）");
    }

    /// <summary>把当前页排几遍再离屏渲染成 PNG（自检探针共用）。</summary>
    private void RenderCurrentToPng(string dir, string name, int width, int height)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            Root.Measure(new Size(width, height));
            Root.Arrange(new Rect(0, 0, width, height));
            Root.Tick(0.016);
        }

        Root.Measure(new Size(width, height));
        Root.Arrange(new Rect(0, 0, width, height));

        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface is null)
            return;

        surface.Canvas.Clear(SKColors.White);
        var rc = new RenderContext(surface.Canvas, 1) { Surface = surface };
        Root.Render(rc);
        if (rc.Depth != 0)
            Console.Error.WriteLine($"[png] {name} 的 Push/Pop 不配对：depth={rc.Depth}");

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        var path = Path.Combine(dir, name + ".png");
        using var file = File.Create(path);
        data.SaveTo(file);
        Console.Error.WriteLine($"[png] {name} → {path}（{width}×{height}）");
    }

    /// <summary>
    /// 真实数据样张：下载中心「主页」（发现页）等 Modrinth 搜索与封面图回来再截图。
    /// 只在 <c>VBL_PAGES=discover</c> 时跑。
    /// </summary>
    private void RenderLiveDiscover(string dir, int width, int height)
    {
        System.Diagnostics.Trace.Listeners.Add(
            new System.Diagnostics.TextWriterTraceListener(Console.Error) { TraceOutputOptions = 0 });

        ShowPage("downloadHub");
        var hub = _current as DownloadHubPage;
        var discover = hub?.Discover;

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && (discover?.CardCount ?? 0) == 0)
            Thread.Sleep(100);

        // 再给封面图一点落盘时间（卡片在封面到达后会自动重绘）
        if ((discover?.CardCount ?? 0) > 0)
            Thread.Sleep(2500);

        Console.Error.WriteLine($"[live] 发现页卡片数 = {discover?.CardCount ?? -1}");
        RenderCurrentToPng(dir, "discover", width, height);
    }

    /// <summary>
    /// 真实数据样张：资源概览页（Sodium）等详情与简介翻译都回来再截图。
    /// 只在 <c>VBL_PAGES=overview</c> 时跑。
    /// </summary>
    private void RenderLiveOverview(string dir, int width, int height)
    {
        System.Diagnostics.Trace.Listeners.Add(
            new System.Diagnostics.TextWriterTraceListener(Console.Error) { TraceOutputOptions = 0 });

        var projectId = Environment.GetEnvironmentVariable("VBL_OVERVIEW_ID");
        if (string.IsNullOrWhiteSpace(projectId))
            projectId = "AANobbMI";

        ShowModOverview(projectId, ModrinthSearchService.TypeMod);
        var page = _current as ModOverviewPage;

        var deadline = DateTime.UtcNow.AddSeconds(25);
        while (DateTime.UtcNow < deadline && page is not null && !page.IsReady && page.LoadState != 2)
            Thread.Sleep(100);

        var translateDeadline = DateTime.UtcNow.AddSeconds(18);
        while (DateTime.UtcNow < translateDeadline && page is not null && !page.TranslationDone)
            Thread.Sleep(150);

        // 等横幅封面 / 图标下载解码完成
        Thread.Sleep(1500);

        Console.Error.WriteLine($"[live] 概览页 state={page?.LoadState} 翻译完成={page?.TranslationDone}");
        RenderCurrentToPng(dir, "overview", width, height);
    }

    /// <summary>
    /// 崩溃分析浮层的样张：用一份固定的分析结果把 <see cref="CrashAnalysisPanel"/> 铺在启动页上拍下来，
    /// 检查原因 / 证据 / 可疑模组 / 修复卡片的排版。只在 <c>VBL_PAGES=crash</c> 时跑。
    /// </summary>
    private void RenderCrashPanelSample(string dir, int width, int height)
    {
        ShowPage("launch");

        var sample = new CrashAnalysisResult
        {
            Findings = new[]
            {
                new CrashFinding
                {
                    Title = CrashRepairService.Describe(MinecraftLaunch.Base.Enums.CrashReasons.InsufficientMemory),
                    Detail = "日志里出现了内存分配失败的异常。通常是最大内存设得太小、本机内存紧张，或分配时被其它程序占满。",
                    Evidence = "java.lang.OutOfMemoryError: Java heap space",
                },
                new CrashFinding
                {
                    Title = "缺少前置模组或版本不匹配",
                    Detail = "整合包 / 模组要求的这些前置没有安装或版本不对：cloth-config（被 betterf3 需要）。",
                    Evidence = "cloth-config（被 betterf3 需要）",
                },
            },
            SuspiciousMods = new[] { "example-mod-1.0", "broken_mod" },
            Reasons = new[] { MinecraftLaunch.Base.Enums.CrashReasons.InsufficientMemory },
            CrashReportFolder = Path.Combine(Path.GetTempPath(), "vbl-crash-test", "mc", "crash-reports"),
            Summary = "最可能的原因：内存不足",
        };

        var popup = new Popup
        {
            Child = CrashAnalysisPanel.Build(sample, null, "1.20.1", 1, () => { }),
            Placement = Placement.Center,
            Scrim = Theme.Current.Scrim,
            LightDismiss = false,
            CornerRadius = 14,
            EdgePadding = 32,
        };
        // 离屏路径不跑 Application.Paint，浮层要自己量排并画在页面之上（真机上由 ShowPopup 代劳）。
        popup.Measure(new Size(width, height));
        popup.Arrange(new Rect(0, 0, width, height));

        for (var pass = 0; pass < 3; pass++)
        {
            Root.Measure(new Size(width, height));
            Root.Arrange(new Rect(0, 0, width, height));
            Root.Tick(0.016);
        }

        Root.Measure(new Size(width, height));
        Root.Arrange(new Rect(0, 0, width, height));
        popup.Arrange(new Rect(0, 0, width, height));

        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface is null)
            return;

        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);
        var rc = new RenderContext(canvas, 1) { Surface = surface };
        Root.Render(rc);
        popup.Render(rc);

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        var path = Path.Combine(dir, "crash.png");
        using var file = File.Create(path);
        data.SaveTo(file);

        Console.Error.WriteLine($"[png] crash → {path}（{width}×{height}）");
    }

    /// <summary>
    /// 小样张：把几个可疑的排版单元按 4 倍放大画出来，专门用来判"图标被裁 / 文字重影"。
    /// 只在 <c>VBL_PAGES=probe</c> 时跑。
    /// </summary>
    private void RenderProbe(string dir)
    {
        var variants = new (string Name, Border Box)[]
        {
            ("a-current", new Border
            {
                Width = 44, Height = 44, CornerRadius = 12, Background = Theme.Current.Sunken,
                Child = new Image { SourcePath = "Assets/Grass_Block.png", Width = 36, Height = 36 }
            }),
            ("b-padded", new Border
            {
                Width = 44, Height = 44, CornerRadius = 12, Background = Theme.Current.Sunken,
                Padding = new Thickness(4),
                Child = new Image { SourcePath = "Assets/Grass_Block.png" }
            }),
            ("c-fill", new Border
            {
                Width = 44, Height = 44, CornerRadius = 12, Background = Theme.Current.Sunken,
                Child = new Image { SourcePath = "Assets/Grass_Block.png" }
            }),
            // 头像格的真实写法：40×40 里放一张不写尺寸的皮肤图。
            ("d-avatar", new Border
            {
                Width = 40, Height = 40, CornerRadius = 8, Background = Theme.Current.Sunken,
                Child = new Image { SourcePath = "Assets/steve.png", Stretch = ImageStretch.Uniform }
            }),
            // 矢量图标格：40×40 里放 20 的图标（之前它贴着左上角）。
            ("e-icon", new Border
            {
                Width = 40, Height = 40, CornerRadius = 8, Background = Theme.Current.Sunken,
                Child = new IconView
                {
                    IconData = "M12 4 A4 4 0 1 1 11.99 4 M4 20 C4 16.4 7.6 14 12 14 S20 16.4 20 20",
                    Size = 20
                }
            })
        };

        const double scale = 4;

        foreach (var (name, box) in variants)
        {
            box.Measure(new Size(box.Width, box.Height));
            box.Arrange(new Rect(0, 0, box.Width, box.Height));

            Console.Error.WriteLine(
                $"[probe] {name}: box={box.Bounds} child={box.Child?.Bounds} "
                + $"halign={box.Child?.HorizontalAlignment} size={box.Child?.Width}×{box.Child?.Height}");

            var w = (int)(box.Width * scale);
            var h = (int)(box.Height * scale);

            using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.White);
            canvas.Scale((float)scale);

            var rc = new RenderContext(canvas, scale) { Surface = surface };
            box.Render(rc);

            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            var path = Path.Combine(dir, $"probe-{name}.png");
            using var file = File.Create(path);
            data.SaveTo(file);

            Console.Error.WriteLine($"[png] probe-{name} → {path}（{w}×{h}，{scale}x）");
        }

        // 文本在非整数缩放下会不会出现"重影"：1x / 1.25x / 1.5x 各画一遍。
        foreach (var textScale in new[] { 1.0, 1.25, 1.5 })
        {
            var block = new TextBlock("下载文件 3988/5148", 16);
            block.Measure(new Size(400, 40));
            block.Arrange(new Rect(0, 0, 400, 40));

            var w = (int)(400 * textScale);
            var h = (int)(40 * textScale);

            using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.White);
            canvas.Scale((float)textScale);

            var rc = new RenderContext(canvas, textScale);
            block.Render(rc);

            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            var path = Path.Combine(dir, $"probe-text-{textScale:0.00}.png");
            using var file = File.Create(path);
            data.SaveTo(file);

            Console.Error.WriteLine($"[png] probe-text-{textScale:0.00} → {path}（{w}×{h}）");
        }
    }

    private static IEnumerable<T> FindAll<T>(Element root) where T : Element
    {        var results = new List<T>();

        void Walk(Element element)
        {
            if (element is T match)
                results.Add(match);

            foreach (var child in element.TraverseChildrenPublic())
                Walk(child);
        }

        Walk(root);
        return results;
    }

    // ===== 外观 =====

    private void BuildBrand()
    {
        var stack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 9,
            VerticalAlignment = VAlign.Center
        };

        // 标题栏图标必须是软件自己的图标（Assets/icon.ico 转出的 PNG），不再画一个近似的方块。
        // 和 14 号粗体标题并排时 16 太小、像一颗角标，放到 22 才和字高平衡。
        stack.Add(new Image
        {
            SourcePath = "Assets/app-icon.png",
            Width = 22,
            Height = 22,
            Stretch = ImageStretch.Uniform,
            VerticalAlignment = VAlign.Center
        });

        stack.Add(new TextBlock("VibrantbitLauncher", 14, bold: true)
        {
            Foreground = Theme.Current.TextPrimary,
            VerticalAlignment = VAlign.Center
        });

        _titleBar.Leading = stack;
    }

    private void BuildNavigation()
    {
        // 侧栏项与原版一致：启动 / 账户 / 下载中心 / 下载任务 / 多人，设置沉在底部。
        // 版本管理、下载详情、安装、模组都是从页面内部进去的，不在侧栏列出来。
        AddNav(_navHost, "launch", "启动", IconPaths.Play);
        AddNav(_navHost, "account", "账户", IconPaths.User);
        AddNav(_navHost, "downloadHub", "下载中心", IconPaths.Download);
        AddNav(_navHost, "downloadCenter", "下载任务", IconPaths.Clock);
        AddNav(_navHost, "multiplayer", "多人", IconPaths.Users);
        AddNav(_navHost, "p2p", "P2P 直连", IconPaths.Globe);
        AddNav(_navHost, "voice", "联机聊天", IconPaths.Chat);

        AddNav(_navBottom, "settings", "设置", IconPaths.Gear);

        // 首次使用引导：占满整窗的两页，不走侧栏入口。
        Register("welcome", () => new WelcomePage());
        Register("quickSetup", () => new QuickSetupPage());

        // 隐藏页：从别的页面跳进来，用返回键退出。
        Register("versions", () => new VersionsPage());
        Register("download", () => new DownloadPage());
        Register("install", () => new InstallPage());
        Register("mods", () => new ModsPage());
        Register("resources", () => new DownloadResourcesPage());
        Register("java", () => new JavaDownloadPage());
        Register("news", () => new NewsDetailPage());
        Register("modDetail", () => new ModDetailPage());
        Register("modOverview", () => new ModOverviewPage());

        AppNavigation.Navigator = key =>
        {
            if (!_nav.ContainsKey(key))
                return false;

            ShowPage(key);
            return true;
        };

        AppNavigation.Backer = GoBack;
    }

    private readonly List<NavItem> _navItems = new();

    private void AddNav(StackPanel host, string key, string text, string icon)
    {
        // 导航栏固定收起：只画图标。用 DockNavItem 是因为它同时兼任"拖拽把手"：
        // 按住导航项拖到别的边，整个玻璃舱就停靠过去（见 NavDockControls.cs）。
        var item = new DockNavItem(this, text) { IconData = icon, Height = 40, Compact = true };
        item.Click += () => ShowPage(key);
        host.Add(item);
        _navItems.Add(item);

        Register(key, () => CreatePage(key), item);
    }

    /// <summary>登记一个页面路由。不给 <paramref name="item"/> 就是隐藏页（无侧栏入口）。</summary>
    private void Register(string key, Func<ShellPage> factory, NavItem? item = null)
        => _nav[key] = new NavEntry(item, factory);

    private static ShellPage CreatePage(string key) => key switch
    {
        "launch" => new LaunchPage(),
        "account" => new AccountPage(),
        "downloadHub" => new DownloadHubPage(),
        "downloadCenter" => new DownloadCenterPage(),
        "multiplayer" => new MultiplayerPage(),
        "p2p" => new VibrancyLinkPage(),
        "voice" => new VoicePage(),
        "settings" => new SettingsPage(),
        "versions" => new VersionsPage(),
        "download" => new DownloadPage(),
        "install" => new InstallPage(),
        "mods" => new ModsPage(),
        "resources" => new DownloadResourcesPage(),
        "java" => new JavaDownloadPage(),
        "news" => new NewsDetailPage(),
        "modDetail" => new ModDetailPage(),
        "modOverview" => new ModOverviewPage(),
        _ => new LaunchPage()
    };

    /// <summary>
    /// 「无」背景（以及纯色解析失败）时画布铺的底色。
    ///
    /// <para>
    /// 浅色主题里 Canvas 和 Surface 都是纯白：去掉描边后白卡片直接融进白底，看不见边界。
    /// 这里压一层很浅的冷灰（比纯白暗一点点），卡片、输入框、分组都能重新立起来；
    /// 深色主题本来就有层次，继续用 Canvas。
    /// </para>
    /// </summary>
    private static Color CanvasBackdrop(Theme theme)
        => theme.Canvas == theme.Surface
            ? theme.CanvasSubtle.Blend(theme.Hairline, 0.7)
            : theme.Canvas;

    private void ApplyChrome()
    {
        Root.Background = CanvasBackdrop(Theme.Current);

        // 外壳自己也要过一遍主题：标题栏和导航舱的"液态磨砂"就是从这里的 rail / 玻璃材质来的。
        // 以前只有页面走 ThemePainter，外壳的轨道色一直是缺的（只是白底上看不出来）。
        ThemePainter.Apply(_root);
        StyleNavPane();

        if (Xaml.Find<Border>(_root, "PageInner") is { } inner)
            inner.Background = null;

        // 壁纸遮罩的颜色是跟着"壁纸深浅 + 主题"算出来的，不能在这里写死一个值：
        // 早先这里直接盖一层深色遮罩，会把 ApplyBackgroundVisual 铺好的白色雾化顶掉，
        // 壁纸整张变清晰，页面上的字直接没法看。统一交给它按当前配置重算。
        ApplyBackgroundVisual();
    }

    // ===== 现代工作台导航舱：悬浮玻璃 + 四边停靠 =====

    private static int IndexOfChild(Panel panel, Element child)
    {
        for (var i = 0; i < panel.Children.Count; i++)
        {
            if (ReferenceEquals(panel.Children[i], child))
                return i;
        }

        return panel.Children.Count;
    }

    /// <summary>
    /// 建出悬浮导航舱：一块圆角玻璃板，装在窗口根层（不占布局槽位），
    /// 位置由 <see cref="ApplyNavDock"/> 按停靠边和固定间距摆。
    ///
    /// <para>
    /// 它在树里的位置夹在页面与轻提示之间：盖在页面上面，但不能盖住提示条。
    /// </para>
    /// </summary>
    private void BuildNavDock()
    {
        _navGrid = new Grid();
        _navPane = new NavDockPane(this)
        {
            Padding = new Thickness(10),
            // 玻璃投影要能溢出边界才像"浮在纸面上的一块料"；舱里没有会溢出的子元素，关掉裁剪不影响内容
            ClipToBounds = false
        };
        _navPane.Child = _navGrid;

        if (_root is Panel layers)
            layers.Insert(IndexOfChild(layers, _toastHost), _navPane);

        StyleNavPane();
    }

    /// <summary>
    /// 导航舱的液态玻璃材质：厚染色 + 背后真磨砂 + 高折射率 + 明显上沿高光 + 边缘亮线 + 投影。
    /// 比普通的"页内玻璃卡片"再浓一档 —— 它是一整块浮在窗口上的独立器材，要一眼看出是玻璃。
    /// </summary>
    private void StyleNavPane()
    {
        if (_navPane is null)
            return;

        var theme = Theme.Current;
        var radius = theme.RadiusL; // 20

        _navPane.CornerRadius = radius;
        _navPane.Padding = _navDock is "Top" or "Bottom"
            ? new Thickness(10, 11, 10, 11)
            : new Thickness(10);
        // 染色层带一点灰蓝：纯白染色铺在白纸上是什么都看不出来的，出不来玻璃感
        _navPane.Background = (theme.IsDark
            ? theme.SurfaceAlt.Blend(theme.TextPrimary, 0.06)
            : theme.SurfaceAlt.Blend(theme.TextSecondary, 0.07)).WithAlpha((byte)(theme.IsDark ? 210 : 196));
        _navPane.Material = GlassSpec.Floating(0.58, radius) with
        {
            Frost = 1,
            Refraction = 0.045,
            Sheen = 0.66,
            Rim = 1.0,
            Shadow = 0.22,
            Gradient = 0.95
        };

        // 玻璃边缘的亮线：深色底用一圈浅描边，浅色底用更白的亮边
        _navPane.BorderBrush = theme.IsDark
            ? theme.HairlineStrong.WithAlpha(90)
            : Colors.White.WithAlpha(150);
        _navPane.BorderThickness = new Thickness(1);
        _navPane.InvalidateRender();
    }

    /// <summary>把停靠边的名字规整成四种之一；不认识的值回退到左边。</summary>
    private static string NormalizeDock(string? dock) => dock switch
    {
        "Right" => "Right",
        "Top" => "Top",
        "Bottom" => "Bottom",
        _ => "Left"
    };

    /// <summary>
    /// 按停靠边摆放导航舱，并给内容区让出同样的位置。
    ///
    /// <para>
    /// 固定间距 <see cref="NavGap"/>：导航舱离窗口边缘（左 / 右 / 底，以及标题栏下沿）总是 12，
    /// 拖到哪一边都一致；内容区紧贴着舱的另一侧开始，剩下的呼吸由页面自己的页边距负责。
    /// 横向停靠（上 / 下）时舱变成一条横排胶囊，水平居中。
    /// </para>
    /// </summary>
    private void ApplyNavDock(string? dock, bool save = false)
    {
        if (_navPane is null)
            return;

        var side = NormalizeDock(dock);
        _navDock = side;

        var top = Theme.Current.TitleBarHeight;
        const double gap = NavGap;
        const double thick = NavThickness;

        // 先清掉拖动过程中的临时偏移，再按停靠边重新摆。
        // 显式宽高就是导航舱本身（64 厚 / 44 高），外边距由布局系统另算：
        // 以前这里把 gap 加进 Width，测量和排布的尺寸对不上，舱内图标会整体偏右。
        _navPane.RenderOffset = new Point(0, 0);
        _navPane.Width = side is "Left" or "Right" ? thick : double.NaN;
        _navPane.Height = side is "Top" or "Bottom" ? thick : double.NaN;

        StyleNavPane();

        switch (side)
        {
            case "Right":
                _navPane.HorizontalAlignment = HAlign.Right;
                _navPane.VerticalAlignment = VAlign.Stretch;
                _navPane.Margin = new Thickness(0, top + gap, gap, gap);
                _pageInner.Margin = new Thickness(0, top, thick + gap, 0);
                break;

            case "Top":
                // 停到顶部 = 标题栏下面单独一行玻璃舱：横向拉满整行宽度，页面从舱的下沿开始
                _navPane.HorizontalAlignment = HAlign.Stretch;
                _navPane.VerticalAlignment = VAlign.Top;
                _navPane.Margin = new Thickness(0, top + gap, 0, 0);
                _pageInner.Margin = new Thickness(0, top + gap + thick, 0, 0);
                break;

            case "Bottom":
                // 停到底部 = 和顶部一样独立一条玻璃舱：横向拉满整行宽度，页面在舱的上沿结束
                _navPane.HorizontalAlignment = HAlign.Stretch;
                _navPane.VerticalAlignment = VAlign.Bottom;
                _navPane.Margin = new Thickness(0, 0, 0, gap);
                _pageInner.Margin = new Thickness(0, top, 0, thick + gap);
                break;

            default:
                _navPane.HorizontalAlignment = HAlign.Left;
                _navPane.VerticalAlignment = VAlign.Stretch;
                _navPane.Margin = new Thickness(gap, top + gap, 0, gap);
                _pageInner.Margin = new Thickness(thick + gap, top, 0, 0);
                break;
        }

        LayoutNavItems(side is "Top" or "Bottom");

        if (save)
        {
            SettingsService.Current.NavigationDock = side;
            SettingsService.Save();
        }

        Root.InvalidateMeasure();
        _navPane.InvalidateRender();
    }

    /// <summary>竖着停靠时导航项排成一列、设置沉底；横着停靠时排成一行、设置接在末尾。</summary>
    private void LayoutNavItems(bool horizontal)
    {
        _navHost.Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical;
        _navBottom.Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical;
        _navHost.Spacing = 4;
        _navBottom.Spacing = 4;

        _navGrid.Clear();
        _navGrid.RowDefinitions.Clear();
        _navGrid.ColumnDefinitions.Clear();
        _navGrid.RowSpacing = 0;
        _navGrid.ColumnSpacing = horizontal ? 10 : 0;

        if (horizontal)
        {
            // 横向停靠时整排导航水平居中（顶部 / 底部都是一条玻璃舱；顶部舱拉满整行，
            // 内容列是 Auto 宽的，必须把 Grid 自己也居中，否则整排图标贴在舱的左端）
            _navGrid.HorizontalAlignment = HAlign.Center;
            _navHost.HorizontalAlignment = HAlign.Center;
            _navBottom.HorizontalAlignment = HAlign.Center;
            _navHost.VerticalAlignment = VAlign.Center;
            _navBottom.VerticalAlignment = VAlign.Center;
            _navGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            _navGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            Grid.SetColumn(_navHost, 0);
            Grid.SetColumn(_navBottom, 1);
            _navGrid.Add(_navHost);
            _navGrid.Add(_navBottom);
        }
        else
        {
            _navGrid.HorizontalAlignment = HAlign.Stretch;
            _navHost.HorizontalAlignment = HAlign.Stretch;
            _navBottom.HorizontalAlignment = HAlign.Stretch;
            _navHost.VerticalAlignment = VAlign.Stretch;
            _navBottom.VerticalAlignment = VAlign.Stretch;
            _navGrid.RowDefinitions.Add(new RowDefinition(GridLength.Star()));
            _navGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetRow(_navHost, 0);
            Grid.SetRow(_navBottom, 1);
            _navGrid.Add(_navHost);
            _navGrid.Add(_navBottom);
        }
    }

    // ----- 拖拽：按下记起点，移动超过阈值才进入拖拽（否则还当点击），松手按最近的边停靠 -----

    private static Point PointerInRoot(Element element, PointerEventArgs e)
    {
        var origin = element.OriginInRoot();
        return new Point(origin.X + e.Position.X, origin.Y + e.Position.Y);
    }

    internal void NavPointerDown(Element source, PointerEventArgs e)
    {
        _navDragSource = source;
        _navDragging = false;
        _navDragStart = PointerInRoot(source, e);
        _navDragPointer = _navDragStart;
    }

    internal void NavPointerMove(Element source, PointerEventArgs e)
    {
        if (!ReferenceEquals(source, _navDragSource))
            return;

        var point = PointerInRoot(source, e);
        _navDragPointer = point;

        var dx = point.X - _navDragStart.X;
        var dy = point.Y - _navDragStart.Y;

        if (!_navDragging)
        {
            if (Math.Abs(dx) < NavDragThreshold && Math.Abs(dy) < NavDragThreshold)
                return;

            _navDragging = true;
        }

        // 拖动期间只挪绘制偏移：不重排整棵树，松手后一步归位
        _navPane.RenderOffset = new Point(dx, dy);
    }

    /// <summary>松手。返回 true 表示这次是拖拽（调用方别把它当点击）。</summary>
    internal bool NavPointerUp(Element source, PointerEventArgs e)
    {
        if (!ReferenceEquals(source, _navDragSource))
            return false;

        _navDragSource = null;
        if (!_navDragging)
            return false;

        _navDragging = false;
        _navDragPointer = PointerInRoot(source, e);
        var side = PickNavDock(_navDragPointer);
        ApplyNavDock(side, save: true);
        return true;
    }

    /// <summary>离指针最近的那条边就是新停靠边；标题栏那一小条不算顶部区域。</summary>
    private string PickNavDock(Point pointer)
    {
        var width = Math.Max(1, App.ClientSize.Width);
        var height = Math.Max(1, App.ClientSize.Height);
        var top = Theme.Current.TitleBarHeight;

        var dLeft = pointer.X;
        var dRight = width - pointer.X;
        var dTop = pointer.Y - top;
        var dBottom = height - pointer.Y;

        var best = "Left";
        var min = dLeft;
        if (dRight < min) { min = dRight; best = "Right"; }
        if (dTop < min) { min = dTop; best = "Top"; }
        if (dBottom < min) { best = "Bottom"; }

        return best;
    }

    private void OnThemeChanged() => Ui.Post(() =>
    {
        // 外壳（标题栏 / 侧栏 / 壁纸遮罩）用的是自己的材质与底色，
        // 以前只重刷页面，切到深色后侧栏还停在浅色那套上 —— 一块亮斑。
        ApplyChrome();
        ReloadCurrent();
    });

    private void OnLanguageChanged() => Ui.Post(() =>
    {
        ReloadCurrent();
        RefreshTrayMenu();
    });

    // ===== 页面 =====

    public void ShowPage(string key)
    {
        if (!_nav.TryGetValue(key, out var entry))
            return;

        // 欢迎页与快速设置页占满整窗，外壳标题栏和导航舱要让位。
        SetOnboardingChrome(key is "welcome" or "quickSetup");

        if (!_navigatingBack && !string.IsNullOrEmpty(_currentKey) && _currentKey != key
            && _currentKey is not ("welcome" or "quickSetup") && key is not ("welcome" or "quickSetup"))
            _history.Push(_currentKey);

        _current?.OnHidden();
        _current = entry.Factory();
        _currentKey = key;

        _pageInner.Child = _current.Root;
        _current.OnShown();

        foreach (var (entryKey, nav) in _nav)
        {
            if (nav.Item is not { } item)
                continue;

            item.IsActive = entryKey == key;
            item.InvalidateRender();
        }

        // 换页后回到顶部：ScrollViewer 没有对外暴露的滚动入口，
        // 用空元素触发一次重排，让它的 offset 被 Clamp 回 0。
        Root.InvalidateMeasure();

        PlayEnterMotion();

        // 建页那批临时对象 + 新页面的像素已经画完了，把冷页交还系统一次
        // （内部按 5 秒节流，连着翻页不会反复抖）。不这么做的话翻几页内存就
        // 停在三十多 MB 下不来 —— 旧页面虽然没人引用，但页还赖在工作集里。
        TrimAfterNavigation();
    }

    private static async void TrimAfterNavigation()
    {
        try
        {
            await Task.Delay(1200).ConfigureAwait(false);
            MemoryTrim.Trim(minIntervalMs: 5000);
        }
        catch (Exception)
        {
            // 回收失败不影响界面
        }
    }

    /// <summary>
    /// 进场动效（迁移自原版动效层）：页面转场 + 页面上所有列表逐项落定。
    /// 页面每次切换都重建，控件是全新实例，播一次不会有残留。
    /// </summary>
    private void PlayEnterMotion()
    {
        if (_motionless || _suppressEnterMotion)
            return;

        _motion.PlayPageEnter(_pageInner, SettingsService.Current.PageTransition is "Fade" or "None"
            ? SettingsService.Current.PageTransition
            : "Slide");

        foreach (var list in _current!.Root.GetDescendants().OfType<ListView>())
            list.PlayFlyIn();
    }

    /// <summary>主题 / 语言切换重建当前页时不要重播整页入场：内容本来就该原地换色，不该整页先消失再淡入。</summary>
    private bool _suppressEnterMotion;

    public void ReloadCurrent()
    {
        if (string.IsNullOrEmpty(_currentKey))
            return;

        Root.Background = CanvasBackdrop(Theme.Current);
        BuildBrand();
        ApplyBackgroundVisual();

        // 重建前先把整页恢复到终态：上一轮转场可能刚好停在半透明中间态。
        _pageInner.Opacity = 1;
        _pageInner.RenderOffset = new Point(0, 0);

        _suppressEnterMotion = true;
        try
        {
            ShowPage(_currentKey);
        }
        finally
        {
            _suppressEnterMotion = false;
        }
    }

    /// <summary>回上一页；返回栈为空时回「启动」页。</summary>
    public bool GoBack()
    {
        // 首次使用引导里不让返回键把人拽回外壳主页。
        if (_chromeHidden)
            return false;

        var target = _history.Count > 0 ? _history.Pop() : "launch";
        _navigatingBack = true;
        try
        {
            ShowPage(target);
        }
        finally
        {
            _navigatingBack = false;
        }
        return true;
    }

    /// <summary>
    /// 打开资源详情（「模组文件」页）：列出一个项目的所有可下载文件，
    /// 支持装进实例、装成新实例、另存为。
    /// </summary>
    public void ShowModDetail(string projectId, string? projectType = null, string? source = null)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            return;

        ShowPage("modDetail");

        if (_current is ModDetailPage page)
            _ = page.LoadForProject(projectId, projectType, source);
    }

    /// <summary>
    /// 打开资源概览页（列表 → 概览 → 点「下载」才进文件列表页）。
    /// CurseForge 条目没有统一详情接口，概览页会自己转去文件列表。
    /// </summary>
    public void ShowModOverview(string projectId, string? projectType = null, string? source = null)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            return;

        ShowPage("modOverview");

        if (_current is ModOverviewPage page)
            _ = page.LoadForProject(projectId, projectType, source);
    }

    /// <summary>切到「版本」页并直接展开某个实例的模组/存档管理。</summary>
    public void ShowVersions(string? version)
    {
        ShowPage("versions");

        if (string.IsNullOrWhiteSpace(version))
            return;

        WeakReferenceMessenger.Default.Send(version, "McVersionForManage");
    }

    public void Minimize() => App.Minimize();

    public void Close() => App.Exit();

    // ===== 系统托盘 =====

    private const string TrayShow = "tray.show";
    private const string TrayStopMultiplayer = "tray.stop";
    private const string TrayToggleMinimize = "tray.minimize";
    private const string TrayExit = "tray.exit";

    private byte[]? _trayIconBytes;
    private bool _trayReady;

    /// <summary>「它去哪了」的提示每次启动只弹一次，别把用户烦到关通知。</summary>
    private bool _trayHintShown;

    /// <summary>
    /// 挂系统托盘：图标就是程序自带的 icon.ico，菜单和以前的版本保持一致 ——
    /// 状态行、显示主界面、断开联机、最小化开关、退出。
    ///
    /// <para>
    /// <b>托盘常驻，不再由"关闭窗口时最小化到托盘"决定</b>：那个开关管的是"点叉之后窗口收不收起来"，
    /// 不是"托盘在不在"。以前把两件事绑在一起，结果没开开关的机器上托盘根本不出现，
    /// 联机核在后台跑着也找不到入口。
    /// </para>
    ///
    /// <para>
    /// 后端不支持托盘（X11）时什么也不做 —— 关窗就按原来的行为退出程序，
    /// 不会出现"窗口没了程序还在后台"。
    /// </para>
    /// </summary>
    private void SetupTray()
    {
        if (!App.SupportsTray || _trayReady)
            return;

        try
        {
            using var stream = EmbeddedAssets.Open("/Assets/icon.ico");
            if (stream is null)
            {
                // 以前这里静默返回，开发构建没把 icon.ico 带进资源时托盘直接没了、日志里还查不出原因
                Serilog.Log.Warning("托盘图标资源找不到（Assets/icon.ico），本次不挂系统托盘");
                return;
            }

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            _trayIconBytes = buffer.ToArray();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "读取托盘图标失败");
            return;
        }

        _trayReady = true;

        App.TrayActivated += () => Ui.Post(() => App.ShowFromTray());
        App.TrayCommandInvoked += id => Ui.Post(() => OnTrayCommand(id));

        // 联机内核的状态直接反映在状态行和「断开联机」的可用性上。
        // StateChanged 可能从后台线程发，必须回 UI 线程再重建菜单。
        if (AppServices.EasyTier is { } easy)
            easy.StateChanged += OnMultiplayerStateChanged;

        UpdateCloseIntercept();

        // 必须在 NIM_ADD 之前提升：Windows 11 是在图标登记那一刻决定是否收进 ^ 的，
        // 挂完再写 IsPromoted 往往要到下一次启动才生效，看起来就像"托盘图标没了"。
        PromoteTrayIcon();
        RefreshTrayMenu();

        Serilog.Log.Information("系统托盘已挂上：图标{Attached}，最小化开关{State}{Hint}",
            App.TrayAttached ? "已挂上" : "未挂上",
            SettingsService.Current.MinimizeToTray ? "开" : "关",
            App.TrayAttached ? "（若未出现在任务栏上，请检查右下角 ^ 溢出区）" : string.Empty);
    }

    /// <summary>
    /// 设置里开关「最小化到托盘」后即时生效。托盘本身常驻，这里只改"点叉收不收"，
    /// 顺手把菜单里的勾去掉/勾上。
    /// </summary>
    public void ApplyTrayEnabled(bool enabled)
    {
        if (!App.SupportsTray)
            return;

        if (!_trayReady)
        {
            SetupTray();
            return;
        }

        UpdateCloseIntercept();
        RefreshTrayMenu();
    }

    /// <summary>关窗行为：勾着就收进托盘，没勾就照常退出。</summary>
    private void UpdateCloseIntercept()
    {
        if (!_trayReady)
            return;

        App.CloseIntercept = SettingsService.Current.MinimizeToTray
            ? () =>
            {
                App.HideToTray();
                ShowTrayHintOnce();
                return true;
            }
            : null;
    }

    /// <summary>
    /// 第一次收进托盘时提醒一句"它去哪了"。
    ///
    /// <para>
    /// Windows 11 会把新应用的图标默认塞进任务栏右下角的 <c>^</c> 溢出区：图标明明挂上了，
    /// 用户看到的却是"窗口没了、程序也不见了"。这条气泡就是在补这个认知差。
    /// </para>
    /// </summary>
    private void ShowTrayHintOnce()
    {
        if (_trayHintShown || !App.TrayAttached)
            return;

        _trayHintShown = true;

        PromoteTrayIcon();

        App.ShowTrayBalloon(
            Localize.T("启动器还在后台运行"),
            Localize.T("图标在任务栏右下角。Windows 11 可能把它收在 ^ 里，右键图标可以退出。"));
    }

    /// <summary>
    /// 把本程序的托盘图标从任务栏右下角的 <c>^</c> 溢出区提到任务栏上。
    ///
    /// <para>
    /// Windows 11 对**第一次出现的**托盘图标一律先塞进溢出区，用户看到的就是
    /// "程序还在跑、托盘里却没有它"。这个"显示在任务栏"的开关存在
    /// <c>HKCU\Control Panel\NotifyIconSettings\&lt;项&gt;\IsPromoted</c> 里 ——
    /// 也就是「设置 → 个性化 → 任务栏 → 其他系统托盘图标」那个页面写的位置。
    /// </para>
    ///
    /// <para>
    /// 系统要等图标第一次挂上才建这个项，所以第一次运行往往还找不到自己；
    /// 之后每次挂托盘都补一遍。只动 HKCU、只动认得出是本程序的项，
    /// 读不到 / 写不进都当没事发生 —— 托盘本身照常工作。
    /// </para>
    /// </summary>
    private static void PromoteTrayIcon()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
            return;

        try
        {
            using var root = Microsoft.Win32.Registry.CurrentUser
                .OpenSubKey(@"Control Panel\NotifyIconSettings", writable: true);

            if (root is null)
                return;

            var promoted = 0;

            foreach (var name in root.GetSubKeyNames())
            {
                using var entry = root.OpenSubKey(name, writable: true);
                if (entry?.GetValue("ExecutablePath") is not string path)
                    continue;

                // 同一台机器上往往有好几份启动器（调试版 / 发布版），只认当前这个 exe
                if (!string.Equals(path, exe, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (entry.GetValue("IsPromoted") is int value && value == 1)
                    continue;

                entry.SetValue("IsPromoted", 1, Microsoft.Win32.RegistryValueKind.DWord);
                promoted++;
            }

            if (promoted > 0)
                Serilog.Log.Information("托盘图标已设为显示在任务栏上（下次出现在通知区域时不再收进 ^ 里）");
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "写托盘显示设置失败，托盘本身不受影响");
        }
    }

    private void OnMultiplayerStateChanged()
        => Ui.Post(RefreshTrayMenu);

    /// <summary>
    /// 重建托盘菜单。原生菜单不会自己跟着翻译/状态变，语言切换、开关变化、
    /// 联机状态变化都要重建一次。
    /// </summary>
    private void RefreshTrayMenu()
    {
        if (!_trayReady || _trayIconBytes is null)
            return;

        var easy = AppServices.EasyTier;
        var status = Localize.T("联机：") + Localize.T(easy?.StatusMessage ?? "未启动");
        var running = easy?.IsRunning == true;

        App.EnableTray(_trayIconBytes, "Vibrantbit Launcher — " + status, new[]
        {
            // 状态行只展示，点不动
            new TrayMenuItem(status, string.Empty, IsEnabled: false),
            TrayMenuItem.Separator,
            new TrayMenuItem(Localize.T("显示主界面"), TrayShow),
            new TrayMenuItem(Localize.T("断开联机（停止虚拟网络）"), TrayStopMultiplayer, IsEnabled: running),
            new TrayMenuItem(Localize.T("关闭窗口时最小化到托盘"), TrayToggleMinimize,
                Checked: SettingsService.Current.MinimizeToTray),
            TrayMenuItem.Separator,
            new TrayMenuItem(Localize.T("退出启动器"), TrayExit)
        });
    }

    private void OnTrayCommand(string id)
    {
        switch (id)
        {
            case TrayShow:
                App.ShowFromTray();
                break;

            case TrayStopMultiplayer:
                AppServices.EasyTier?.Stop();
                break;

            case TrayToggleMinimize:
                SettingsService.Current.MinimizeToTray = !SettingsService.Current.MinimizeToTray;
                SettingsService.Save();
                UpdateCloseIntercept();
                RefreshTrayMenu();
                break;

            case TrayExit:
                // 先摘图标再退：直接在通知区域里留个"幽灵图标"，要等鼠标划过才消失
                App.Window.RemoveTrayIcon();
                App.Exit();
                break;
        }
    }

    // ===== 壁纸 =====

    /// <summary>
    /// 按当前背景配置刷底层：无 / 纯色 / 图片 / 动态壁纸。
    ///
    /// <para>
    /// 图片模式的壁纸压在第一层、遮罩压在上面，遮罩不透明度 = 基础值 + 暗角，
    /// 这样「暗角」滑块在没有独立渐变层的情况下也真的看得见效果。
    /// 动态壁纸的遮罩薄一半：压太厚动画就只剩一团灰了。
    /// </para>
    /// </summary>
    private void ApplyBackgroundVisual()
    {
        var theme = Theme.Current;
        var message = _background;

        if (message is null || message.Mode == "None")
        {
            _wallpaper.IsVisible = false;
            _dynamicWallpaper.Stop();
            _dynamicWallpaper.IsVisible = false;
            _wallpaperScrim.IsVisible = false;
            Root.Background = CanvasBackdrop(theme);
            return;
        }

        if (message.Mode == "Color")
        {
            _wallpaper.IsVisible = false;
            _dynamicWallpaper.Stop();
            _dynamicWallpaper.IsVisible = false;
            _wallpaperScrim.IsVisible = false;
            Root.Background = SettingsService.TryParseColor(message.ColorHex, out var color) ? color : CanvasBackdrop(theme);
            return;
        }

        if (message.Mode == "Dynamic")
        {
            _wallpaper.IsVisible = false;
            Root.Background = theme.Canvas;

            _dynamicWallpaper.IsVisible = true;
            _dynamicWallpaper.Opacity = Math.Clamp(message.Opacity, 0.05, 1);
            // 性能模式 / 关动效 / 离屏截图：只画一帧，不启动帧定时器
            var play = !_motionless && Motion.AnimationEnabled && !SettingsService.Current.PerformanceMode;
            _dynamicWallpaper.SetSource(message.DynamicId, play);

            var dynAlpha = (byte)Math.Clamp(120 + message.Vignette * 90, 96, 210);
            _wallpaperScrim.Background = theme.Canvas.WithAlpha(dynAlpha);
            _wallpaperScrim.IsVisible = true;
            return;
        }

        _dynamicWallpaper.Stop();
        _dynamicWallpaper.IsVisible = false;
        Root.Background = theme.Canvas;

        var path = string.IsNullOrWhiteSpace(message.ImagePath) ? DefaultWallpaperPath : message.ImagePath;
        _wallpaper.SourcePath = path;
        _wallpaper.Opacity = Math.Clamp(message.Opacity, 0.05, 1);
        _wallpaper.IsVisible = true;

        // 壁纸是"底纹"不是"照片"：用主题底色压一层厚雾（浅色主题 → 白色雾化，深色 → 深色雾化），
        // 这样侧栏与页头这些直接坐在画布上的文字，在任何一张图上都读得清。
        // 下限锁在 150：雾再薄，页面标题就压在照片的花纹上了，谁也读不出来。
        var alpha = (byte)Math.Clamp(210 + message.Vignette * 40, 150, 248);
        _wallpaperScrim.Background = theme.Canvas.WithAlpha(alpha);
        _wallpaperScrim.IsVisible = true;
    }

    // ===== 浮层 =====

    /// <summary>
    /// 整合包 / 配装码安装窗口：一个真正能看清「在装什么、装到哪一步」的浮层。
    ///
    /// <para>
    /// 左栏是包信息 + 总进度 + 阶段日志，右栏是逐个文件的清单 —— 安装要跑几分钟，
    /// 只给一条 6px 的进度条，用户既不知道慢在哪，也不知道是不是卡死了。
    /// 关掉浮层不影响安装（任务中心仍在跑），点「取消安装」才会真的中断。
    /// </para>
    /// </summary>
    public void ShowModpackProgress(ModpackInstallSession session)
    {
        var theme = Theme.Current;

        // ---------- 左：包信息 + 总进度 + 阶段日志 ----------
        var left = new StackPanel { Spacing = 0 };

        left.Add(new TextBlock(session.PackName, theme.FontTitle, bold: true));

        var meta = new TextBlock($"{session.FormatText} · {session.GameVersionText} · {session.LoaderText}", 12)
        {
            Foreground = theme.TextTertiary,
            Margin = new Thickness(0, 4, 0, 0)
        };
        left.Add(meta);

        var source = new TextBlock($"来源：{session.SourceLabel}", 12)
        {
            Foreground = theme.TextTertiary,
            Margin = new Thickness(0, 2, 0, 0)
        };
        left.Add(source);

        var instance = new TextBlock(session.InstanceIdText, 12)
        {
            Foreground = theme.TextTertiary,
            Margin = new Thickness(0, 2, 0, 0)
        };
        left.Add(instance);

        var percent = new TextBlock($"{session.Percent}%", 30, bold: true)
        {
            Margin = new Thickness(0, 16, 0, 0)
        };
        left.Add(percent);

        var bar = new ProgressBar { Height = 6, Value = session.Percent, Margin = new Thickness(0, 8, 0, 0) };
        left.Add(bar);

        var step = new TextBlock(session.StepText, theme.FontBody)
        {
            Foreground = theme.TextSecondary,
            Margin = new Thickness(0, 10, 0, 0)
        };
        left.Add(step);

        var metrics = new TextBlock(string.Empty, 12)
        {
            Foreground = theme.TextTertiary,
            Margin = new Thickness(0, 4, 0, 0)
        };
        left.Add(metrics);

        // 阶段日志：每行「标题 + 说明」，完成的打勾、进行中的高亮
        var stepsHost = new StackPanel { Spacing = 6, Margin = new Thickness(0, 16, 0, 0) };
        left.Add(stepsHost);

        // ---------- 右：文件清单 ----------
        var right = new StackPanel { Spacing = 8 };

        right.Add(new TextBlock("文件清单", theme.FontSection, bold: true));

        var fileHint = new TextBlock(
            session.HasFiles ? session.FilesText : session.NoFilesText, 12)
        {
            Foreground = theme.TextTertiary
        };
        right.Add(fileHint);

        var fileList = new ListView { ItemHeight = 40, Spacing = 2, Padding = new Thickness(0) };
        fileList.ItemTemplate = new DataTemplate(item =>
        {
            var entry = item as ModpackFileEntry;
            var row = new Grid { Height = 38 };
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star()));
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

            var name = new TextBlock(entry?.FileName ?? string.Empty, 12)
            {
                MaxLines = 1,
                VerticalAlignment = VAlign.Center
            };
            Grid.SetColumn(name, 0);
            row.Add(name);

            var detail = new TextBlock(entry?.Detail ?? string.Empty, 11)
            {
                Foreground = Theme.Current.TextTertiary,
                VerticalAlignment = VAlign.Center,
                MaxLines = 1
            };
            Grid.SetColumn(detail, 1);
            row.Add(detail);

            return row;
        });

        right.Add(fileList);

        // ---------- 底部：状态 + 按钮 ----------
        var status = new TextBlock(string.Empty, 12)
        {
            Foreground = theme.TextTertiary,
            VerticalAlignment = VAlign.Center,
            MaxLines = 2
        };

        var openFolder = new Button("打开实例目录", ButtonKind.Standard) { MinWidth = 120 };
        openFolder.Click += () =>
        {
            var versions = Path.Combine(SettingsService.ResolveMinecraftFolder(), "versions");
            var target = session.InstanceIdText is { Length: > 0 } id && id != "尚未创建"
                ? Path.Combine(versions, id)
                : versions;

            ShellActions.OpenFolder(Directory.Exists(target) ? target : versions);
        };

        var cancel = new Button("取消安装", ButtonKind.Danger) { MinWidth = 100 };
        cancel.Click += () => session.RequestCancel();

        var close = new Button("关闭", ButtonKind.Standard) { MinWidth = 88 };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HAlign.Right
        };
        buttons.Add(openFolder);
        buttons.Add(cancel);
        buttons.Add(close);

        var bottom = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(status, Dock.Left);
        bottom.Add(status);
        bottom.Add(buttons);

        // ---------- 组装 ----------
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star()));
        columns.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Pixel(300)));
        columns.ColumnSpacing = 28;

        Grid.SetColumn(left, 0);
        columns.Add(left);
        Grid.SetColumn(right, 1);
        columns.Add(right);

        var body = new StackPanel { Spacing = 0 };
        body.Add(new TextBlock(session.WindowTitle, 12)
        {
            Foreground = theme.TextTertiary,
            Margin = new Thickness(0, 0, 0, 6)
        });
        body.Add(columns);
        body.Add(new Border { Height = 1, Background = theme.Hairline, Margin = new Thickness(0, 16, 0, 0) });
        body.Add(bottom);

        var card = new Border(body, 28, 20)
        {
            Background = theme.Surface,
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1),
            Width = 860,
            MaxHeight = 560,
            HorizontalAlignment = HAlign.Center,
            VerticalAlignment = VAlign.Center
        };

        var popup = new Popup
        {
            Child = card,
            Placement = Placement.Center,
            Scrim = theme.Scrim,
            LightDismiss = false,
            CornerRadius = theme.RadiusL,
            EdgePadding = 32
        };

        close.Click += () => App.ClosePopup(popup);
        App.ShowPopup(popup);

        // ---------- 数据刷新 ----------
        void SyncFiles()
        {
            var snapshot = session.Files.ToList();

            fileList.Items.Clear();
            foreach (var entry in snapshot)
                fileList.Items.Add(entry);

            fileList.Refresh();
            fileHint.Text = session.HasFiles ? session.FilesText : session.NoFilesText;
        }

        void SyncSteps()
        {
            stepsHost.Clear();

            foreach (var item in session.Steps)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Pixel(18)));
                row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star()));

                var mark = new TextBlock(
                    item.IsDone ? "✓" : item.IsFailed ? "!" : item.IsActive ? "•" : "·",
                    12)
                {
                    Foreground = item.IsFailed ? theme.Danger
                        : item.IsDone ? theme.Success
                        : item.IsActive ? theme.Accent
                        : theme.TextTertiary,
                    VerticalAlignment = VAlign.Top
                };
                Grid.SetColumn(mark, 0);
                row.Add(mark);

                var text = new StackPanel { Spacing = 1 };
                text.Add(new TextBlock(item.Title, 12)
                {
                    Foreground = item.IsPending ? theme.TextTertiary : theme.TextPrimary,
                    Bold = item.IsActive
                });
                text.Add(new TextBlock(item.Detail, 11)
                {
                    Foreground = theme.TextTertiary,
                    Wrap = TextWrap.Wrap
                });
                Grid.SetColumn(text, 1);
                row.Add(text);

                stepsHost.Add(row);
            }
        }

        void SyncAll()
        {
            percent.Text = $"{session.Percent}%";
            bar.Value = session.Percent;
            step.Text = session.StepText;
            instance.Text = session.InstanceIdText;

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(session.Speed))
                parts.Add(session.Speed);
            parts.Add(session.FilesText);
            parts.Add(session.ElapsedText);
            if (!string.IsNullOrWhiteSpace(session.RemainingText))
                parts.Add(session.RemainingText);
            metrics.Text = string.Join(" · ", parts);

            status.Text = session.HasError ? session.ErrorMessage
                : session.IsFinished ? (session.IsCanceled ? "已取消安装" : "安装完成")
                : session.IsCanceling ? "正在取消…"
                : session.StepText;

            status.Foreground = session.HasError ? theme.Danger
                : session.IsFinished && !session.IsCanceled ? theme.Success
                : theme.TextTertiary;

            cancel.IsVisible = session.CanCancel;
            close.IsVisible = session.IsFinished;
            openFolder.IsVisible = session.IsFinished && !session.IsCanceled;

            SyncFiles();
            SyncSteps();
        }

        session.PropertyChanged += OnSessionChanged;

        void OnSessionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            => Ui.Post(SyncAll);

        popup.Closed += () => session.PropertyChanged -= OnSessionChanged;

        SyncAll();
    }

    // ===== 首次使用引导：欢迎页 → 三步快速设置 → 启动主页 =====

    /// <summary>欢迎页 / 快速设置期间藏起标题栏与导航舱，让引导真正占满整个窗口。</summary>
    private bool _chromeHidden;

    private void SetOnboardingChrome(bool hidden)
    {
        if (_chromeHidden == hidden)
            return;

        _chromeHidden = hidden;
        _railBar.IsVisible = !hidden;
        _navPane.IsVisible = !hidden;

        if (hidden)
        {
            _pageInner.Margin = new Thickness(0);
            Root.InvalidateMeasure();
        }
        else
        {
            ApplyNavDock(_navDock);
        }
    }

    private void StartOnboarding()
    {
        _history.Clear();
        ShowPage("welcome");
    }

    /// <summary>欢迎页点「开始」：落盘首次运行标记，切进三步快速设置。</summary>
    public void EnterQuickSetup()
    {
        SettingsService.Current.IsFirstRun = false;
        SettingsService.Save();
        ShowPage("quickSetup");
    }

    /// <summary>快速设置完成或跳过：用页面转场动画切回启动主页。</summary>
    public void FinishOnboarding()
    {
        _history.Clear();
        ShowPage("launch");
    }

    /// <summary>实例工具箱：目录、配装码（生成 / 复制 / 保存 / 导入）。</summary>
    public void ShowInstanceTools(string version)
    {
        var folder = Path.Combine(SettingsService.ResolveMinecraftFolder(), "versions", version);
        var theme = Theme.Current;

        Popup? popup = null;
        void Close()
        {
            if (popup is not null)
                Application.Current?.ClosePopup(popup);
        }

        var codeBox = new TextBox
        {
            PlaceholderText = "点「生成配装码」后，分享码会显示在这里，发给好友即可还原同一套模组",
            IsReadOnly = true,
            Multiline = true,
            Height = 72
        };

        var status = new TextBlock("可以为当前实例生成配装码，或粘贴好友发来的码导入。", 12)
        {
            Foreground = theme.TextSecondary,
            Wrap = TextWrap.Wrap,
            MaxWidth = 460
        };

        var openRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 4, 0, 0)
        };
        openRow.Add(new Button("打开目录", ButtonKind.Standard) { MinWidth = 96 }
            .Tap(() => ShellActions.OpenFolder(folder)));
        openRow.Add(new Button("迁移模组", ButtonKind.Standard) { MinWidth = 96 }
            .Tap(() =>
            {
                Close();
                ShowModMigration(version);
            }));
        openRow.Add(new Button("导入配装码", ButtonKind.Standard) { MinWidth = 108 }
            .Tap(() =>
            {
                Close();
                ShowLoadoutImport();
            }));

        var generate = new Button("生成配装码", ButtonKind.Primary) { MinWidth = 112, Bold = true };
        var copy = new Button("复制", ButtonKind.Standard) { MinWidth = 68, IsEnabled = false };
        var save = new Button("保存为文件", ButtonKind.Standard) { MinWidth = 100, IsEnabled = false };

        var codeRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8
        };
        codeRow.Add(generate);
        codeRow.Add(copy);
        codeRow.Add(save);

        generate.Click += async () =>
        {
            if (!generate.IsEnabled)
                return;

            generate.IsEnabled = false;
            copy.IsEnabled = false;
            save.IsEnabled = false;
            try
            {
                var manifest = await LoadoutShareService.BuildFromInstanceAsync(
                    version,
                    (i, n, file) => Ui.Post(() => status.Text = $"正在识别模组（{i}/{n}）：{file}"));
                var code = LoadoutShareService.Encode(manifest);
                codeBox.Text = code;
                copy.IsEnabled = true;
                save.IsEnabled = true;
                var copied = ShellActions.SetClipboard(code);
                status.Text = $"完成：{manifest.Files.Count} 个模组可复现，分享码 {code.Length} 字符"
                    + (manifest.LocalOnly.Count > 0
                        ? $"；另有 {manifest.LocalOnly.Count} 个未收录（对方需自行准备）"
                        : string.Empty)
                    + (copied ? "。分享码已复制到剪贴板，发给好友粘贴即可。" : "。点「复制」发给好友。");
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "生成配装码失败");
                status.Text = "生成失败：" + FriendlyError.Describe(ex);
            }
            finally
            {
                generate.IsEnabled = true;
            }
        };

        copy.Tap(() =>
        {
            var code = (codeBox.Text ?? string.Empty).Trim();
            if (code.Length == 0)
            {
                status.Text = "请先把分享码粘进来。";
                return;
            }

            status.Text = ShellActions.SetClipboard(code)
                ? "分享码已复制到剪贴板，发给好友粘贴即可。"
                : "复制失败，请手动选中后复制。";
        });

        save.Click += async () =>
        {
            var code = (codeBox.Text ?? string.Empty).Trim();
            if (code.Length == 0)
                return;

            var path = await AppServices.FilePicker.PickSaveFileAsync(
                "保存配装分享码", version + ".vblcode", "txt", "vblcode");
            if (string.IsNullOrWhiteSpace(path))
                return;

            try
            {
                await File.WriteAllTextAsync(path, code, System.Text.Encoding.UTF8);
                status.Text = "已保存到 " + path;
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "保存配装分享码失败");
                status.Text = "保存失败：" + FriendlyError.Describe(ex);
            }
        };

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HAlign.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        actions.Add(new Button("关闭", ButtonKind.Standard) { MinWidth = 84 }.Tap(Close));

        var stack = new StackPanel { Spacing = 10 };
        stack.Add(new TextBlock($"实例工具 · {version}", theme.FontSubtitle, bold: true));
        stack.Add(new TextBlock("游戏目录：" + folder, 12)
        {
            Foreground = theme.TextTertiary,
            Wrap = TextWrap.Wrap,
            MaxWidth = 460
        });
        stack.Add(openRow);
        stack.Add(new TextBlock("配装码", 13, bold: true));
        stack.Add(new TextBlock("把当前实例的模组清单编码成一串分享码发给好友，对方粘贴后会自动装好同样的版本、加载器与模组。", 12)
        {
            Foreground = theme.TextTertiary,
            Wrap = TextWrap.Wrap,
            MaxWidth = 460
        });
        stack.Add(codeBox);
        stack.Add(codeRow);
        stack.Add(status);
        stack.Add(actions);

        var card = new Border(stack, 26, 16)
        {
            Material = GlassSpec.Overlay(),
            Background = theme.OverlaySurface.WithAlpha(170),
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1),
            MaxWidth = 520,
            MinWidth = 440,
            HorizontalAlignment = HAlign.Center,
            VerticalAlignment = VAlign.Center
        };

        popup = new Popup
        {
            Child = card,
            Placement = Placement.Center,
            Scrim = theme.Scrim,
            LightDismiss = false,
            CornerRadius = 14,
            EdgePadding = 24
        };

        Application.Current?.ShowPopup(popup);
    }

    /// <summary>
    /// 跨实例迁移模组：把另一个实例用过的模组，按当前实例的游戏版本与加载器
    /// 重新解析兼容版本并下载安装，而不是直接复制 jar（跨版本直接复制会崩）。
    /// </summary>
    public void ShowModMigration(string targetVersion)
    {
        var theme = Theme.Current;
        var targetLoader = GameInstanceHelper.DetectLoader(
            Path.Combine(GameInstanceHelper.GetMinecraftFolder(), "versions"), targetVersion);
        var targetGameVersion = ModDependencyResolver.TryGetGameVersion(targetVersion);

        var candidates = GameInstanceHelper.GetInstances()
            .Where(i => !string.Equals(i.Id, targetVersion, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Popup? popup = null;
        void Close()
        {
            if (popup is not null)
                Application.Current?.ClosePopup(popup);
        }

        var sourceIds = new List<string>();
        var sourceBox = new ComboBox { MinWidth = 340 };
        foreach (var inst in candidates)
        {
            var count = ModMetadataReader.ReadAll(
                GameInstanceHelper.ResolveInstanceFolder(inst.Id, "mods")).Count;
            sourceIds.Add(inst.Id);
            sourceBox.Items.Add($"{inst.DisplayName} · {count} 个模组");
        }
        if (sourceBox.Items.Count > 0)
            sourceBox.SelectedIndex = 0;

        var status = new TextBlock("选好源实例后点「检查兼容模组」，会逐条列出哪些能装、哪些没有当前版本。", 12)
        {
            Foreground = theme.TextSecondary,
            Wrap = TextWrap.Wrap,
            MaxWidth = 480
        };

        var resultBox = new TextBox
        {
            PlaceholderText = "点「检查兼容模组」后显示逐条结果",
            IsReadOnly = true,
            Multiline = true,
            Height = 220
        };

        var checkButton = new Button("检查兼容模组", ButtonKind.Primary) { MinWidth = 118, Bold = true };
        var installButton = new Button("一键下载安装", ButtonKind.Primary)
        {
            MinWidth = 118, Bold = true, IsEnabled = false
        };
        ModMigrationPlan? plan = null;
        var busy = false;

        checkButton.Click += () =>
        {
            if (busy || sourceBox.SelectedIndex < 0 || sourceBox.SelectedIndex >= sourceIds.Count)
                return;

            var sourceId = sourceIds[sourceBox.SelectedIndex];
            busy = true;
            checkButton.IsEnabled = false;
            installButton.IsEnabled = false;
            plan = null;
            status.Text = "正在核对兼容版本…";

            _ = Task.Run(async () =>
            {
                try
                {
                    var found = await ModMigrationService.PlanAsync(
                        sourceId,
                        targetVersion,
                        (i, n, name) => Ui.Post(() => status.Text = $"正在核对（{i}/{n}）：{name}"),
                        CancellationToken.None);
                    Ui.Post(() =>
                    {
                        plan = found;
                        resultBox.Text = found.Describe();
                        status.Text = found.ReadyCount > 0
                            ? $"{found.Summary()}。点「一键下载安装」会把兼容版本连同必需依赖装进 {targetVersion}。"
                            : found.Summary();
                        installButton.IsEnabled = found.ReadyCount > 0;
                    });
                }
                catch (Exception ex)
                {
                    Ui.Post(() =>
                    {
                        status.Text = "检查失败：" + FriendlyError.Describe(ex);
                        resultBox.Text = string.Empty;
                    });
                }
                finally
                {
                    Ui.Post(() =>
                    {
                        busy = false;
                        checkButton.IsEnabled = true;
                    });
                }
            });
        };

        installButton.Click += () =>
        {
            if (busy || plan is null || plan.ReadyCount == 0)
                return;

            var current = plan;
            busy = true;
            checkButton.IsEnabled = false;
            installButton.IsEnabled = false;
            status.Text = "正在下载安装…";

            _ = Task.Run(async () =>
            {
                try
                {
                    var (installed, failures) = await ModMigrationService.InstallAsync(
                        current,
                        msg => Ui.Post(() => status.Text = msg),
                        CancellationToken.None);
                    Ui.Post(() =>
                    {
                        var text = failures.Count == 0
                            ? $"迁移完成：已安装 {installed} 个模组（含自动补全的前置）到 {targetVersion}。"
                            : $"已安装 {installed} 个，{failures.Count} 个失败：{string.Join("；", failures.Take(3))}";
                        status.Text = text;
                        if (failures.Count == 0)
                            AppServices.Notifications?.Success(text, "模组迁移");
                        else
                            AppServices.Notifications?.Error(text, "模组迁移");
                    });
                }
                catch (Exception ex)
                {
                    Ui.Post(() =>
                    {
                        status.Text = "安装失败：" + FriendlyError.Describe(ex);
                        AppServices.Notifications?.Error("模组迁移失败：" + FriendlyError.Describe(ex), "模组迁移");
                    });
                }
                finally
                {
                    Ui.Post(() =>
                    {
                        busy = false;
                        checkButton.IsEnabled = true;
                        installButton.IsEnabled = current.ReadyCount > 0;
                    });
                }
            });
        };

        var sourceRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        sourceRow.Add(new TextBlock("源实例", 12)
        {
            Foreground = theme.TextSecondary,
            VerticalAlignment = VAlign.Center
        });
        sourceRow.Add(sourceBox);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HAlign.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        actions.Add(new Button("关闭", ButtonKind.Standard) { MinWidth = 80 }.Tap(Close));
        actions.Add(checkButton);
        actions.Add(installButton);

        var stack = new StackPanel { Spacing = 10 };
        stack.Add(new TextBlock($"从其他实例迁移模组 → {targetVersion}", theme.FontSubtitle, bold: true));
        stack.Add(new TextBlock(
            $"目标实例：{targetVersion}（Minecraft {targetGameVersion} · {ModLoaderHelper.DisplayNameOf(targetLoader)}）", 12)
        {
            Foreground = theme.TextTertiary,
            Wrap = TextWrap.Wrap,
            MaxWidth = 480
        });
        stack.Add(new TextBlock("模组会按目标版本重新下载兼容版，不直接复制 jar。", 12)
        {
            Foreground = theme.TextTertiary,
            Wrap = TextWrap.Wrap,
            MaxWidth = 480
        });

        if (candidates.Count == 0)
        {
            stack.Add(new TextBlock("本地还没有其它实例可迁移，请先安装另一个版本。", 12)
            {
                Foreground = theme.TextSecondary
            });
        }
        else
        {
            stack.Add(sourceRow);
            stack.Add(resultBox);
        }

        stack.Add(status);
        stack.Add(actions);

        var card = new Border(stack, 26, 16)
        {
            Material = GlassSpec.Overlay(),
            Background = theme.OverlaySurface.WithAlpha(170),
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1),
            MaxWidth = 560,
            MinWidth = 500,
            HorizontalAlignment = HAlign.Center,
            VerticalAlignment = VAlign.Center
        };

        popup = new Popup
        {
            Child = card,
            Placement = Placement.Center,
            Scrim = theme.Scrim,
            LightDismiss = false,
            CornerRadius = 14,
            EdgePadding = 24
        };
        Application.Current?.ShowPopup(popup);
    }

    /// <summary>补全资源：列出问题并提供一键修复。</summary>
    public void ShowAssetRepair(IntegrityReport integrity)
    {
        var lines = string.Join("\n", integrity.Issues.Select(i => $"{i.Title} ×{i.Count}"));

        Dialog.Show(
            "实例文件不完整",
            string.IsNullOrWhiteSpace(lines) ? integrity.Summary() : lines,
            result =>
            {
                if (result != DialogResult.Primary)
                    return;

                _ = Task.Run(async () =>
                {
                    var summary = await AssetRepairService.RepairAsync(integrity);
                    AppServices.Notifications?.Success(summary, "补全完成");
                });
            },
            new DialogButton("取消", DialogResult.Cancel, ButtonKind.Standard),
            new DialogButton("开始修复", DialogResult.Primary, ButtonKind.Primary));
    }

    /// <summary>启动前体检：列出问题、支持一键修复；返回 true 表示玩家选择「仍然启动」。</summary>
    public void ShowPreflight(PreflightReport report, Action<bool> onContinue)
    {
        var theme = Theme.Current;
        var stack = new StackPanel { Spacing = 10 };
        stack.Add(new TextBlock("启动前体检", theme.FontSubtitle, bold: true));
        stack.Add(new TextBlock(report.Summary(), 12) { Foreground = theme.TextSecondary });

        foreach (var issue in report.Issues.Take(8))
        {
            var row = new StackPanel { Spacing = 3 };
            row.Add(new TextBlock(
                (issue.Severity == "error" ? "必须修复 · " : "提醒 · ") + issue.Title, 13, bold: true)
            {
                Foreground = issue.Severity == "error" ? theme.Danger : theme.TextPrimary
            });
            row.Add(new TextBlock(issue.Detail, 12)
            {
                Foreground = theme.TextSecondary,
                Wrap = TextWrap.Wrap,
                MaxWidth = 470
            });
            stack.Add(row);
        }

        if (report.Issues.Count > 8)
            stack.Add(new TextBlock($"还有 {report.Issues.Count - 8} 项未列出。", 12)
            {
                Foreground = theme.TextTertiary
            });

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HAlign.Right,
            Margin = new Thickness(0, 8, 0, 0)
        };

        Popup? popup = null;
        var finished = false;
        void Finish(bool proceed)
        {
            if (finished)
                return;
            finished = true;

            if (popup is not null)
                Application.Current?.ClosePopup(popup);

            onContinue(proceed);
        }

        actions.Add(new Button("取消", ButtonKind.Standard) { MinWidth = 80 }
            .Tap(() => Finish(false)));

        if (!report.BlocksLaunch)
            actions.Add(new Button("仍然启动", ButtonKind.Standard) { MinWidth = 96 }
                .Tap(() => Finish(true)));

        if (report.HasAutoFix)
        {
            actions.Add(new Button("一键修复", ButtonKind.Primary) { MinWidth = 96, Bold = true }
                .Tap(() =>
                {
                    Finish(false);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var message = await PreflightCheckService.FixAsync(report);
                            AppServices.Notifications?.Success(message, "启动前体检");
                        }
                        catch (Exception ex)
                        {
                            Serilog.Log.Warning(ex, "启动前体检一键修复失败");
                            AppServices.Notifications?.Error("修复失败：" + FriendlyError.Describe(ex), "启动前体检");
                        }
                    });
                }));
        }

        stack.Add(actions);

        var card = new Border(stack, 24, 16)
        {
            Material = GlassSpec.Overlay(),
            Background = theme.OverlaySurface.WithAlpha(170),
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1),
            MaxWidth = 540,
            MinWidth = 460,
            HorizontalAlignment = HAlign.Center,
            VerticalAlignment = VAlign.Center
        };

        popup = new Popup
        {
            Child = card,
            Placement = Placement.Center,
            Scrim = theme.Scrim,
            LightDismiss = false,
            CornerRadius = 14,
            EdgePadding = 24
        };
        popup.Closed += () => Finish(false);
        Application.Current?.ShowPopup(popup);
    }

    /// <summary>
    /// 有新版时弹出更新卡：显示版本与说明，用户点「下载并安装」后
    /// 走三条线路下载 → 校 sha256 → 交给外部脚本替换。
    /// </summary>
    public void ShowUpdate(ReleaseInfo latest)
    {
        var theme = Theme.Current;
        var asset = UpdateService.PickAssetForCurrentPlatform(latest);

        var body = latest.Body;

        var stack = new StackPanel { Spacing = 10 };
        stack.Add(new TextBlock($"发现新版本 {latest.TagName}", theme.FontSubtitle, bold: true));
        stack.Add(new TextBlock($"当前版本 {UpdateService.CurrentVersion}", 12) { Foreground = theme.TextTertiary });

        if (asset is null)
            stack.Add(new TextBlock("这次发布里没有匹配当前系统的安装包，只能打开下载页手动处理。", theme.FontBody)
            {
                Foreground = theme.Danger,
                Wrap = TextWrap.Wrap,
                MaxWidth = 420
            });
        else
            stack.Add(new TextBlock($"安装包：{asset.Name}", 12) { Foreground = theme.TextSecondary });

        // 更新说明动辄上千字，以前是截到 600 字硬塞进卡片，卡片还是会被撑到超出屏幕。
        // 固定高度 + 滚动：卡片尺寸稳定，说明再长也只在这里面滚。
        if (!string.IsNullOrWhiteSpace(body))
        {
            stack.Add(new ScrollViewer
            {
                Height = 200,
                ShowScrollBar = true,
                Child = new TextBlock(body, 12)
                {
                    Foreground = theme.TextSecondary,
                    Wrap = TextWrap.Wrap,
                    MaxWidth = 420
                }
            });
        }

        var status = new TextBlock(string.Empty, 12) { Foreground = theme.TextTertiary };
        var progress = new ProgressBar { Height = 6, Value = 0, IsVisible = false };
        stack.Add(progress);
        stack.Add(status);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HAlign.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };

        Popup? popup = null;

        void Close()
        {
            if (popup is not null)
                Application.Current?.ClosePopup(popup);
        }

        actions.Add(new Button("稍后", ButtonKind.Standard) { MinWidth = 84 }.Tap(Close));
        actions.Add(new Button("打开发布页", ButtonKind.Standard) { MinWidth = 104 }
            .Tap(() => ShellActions.OpenUrl(latest.HtmlUrl)));

        var install = new Button("下载并安装", ButtonKind.Primary) { MinWidth = 120, Bold = true };
        actions.Add(install);
        stack.Add(actions);

        var card = new Border(stack, 26, 16)
        {
            Material = GlassSpec.Overlay(),
            Background = theme.OverlaySurface.WithAlpha(170),
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1),
            Width = 460,
            HorizontalAlignment = HAlign.Center,
            VerticalAlignment = VAlign.Center
        };

        popup = new Popup
        {
            Child = card,
            Placement = Placement.Center,
            Scrim = theme.Scrim,
            LightDismiss = false,
            CornerRadius = 14,
            EdgePadding = 24
        };

        install.Click += () =>
        {
            if (asset is null)
            {
                ShellActions.OpenUrl(latest.HtmlUrl);
                return;
            }

            install.IsEnabled = false;
            progress.IsVisible = true;
            _ = RunUpdateAsync(latest, asset, progress, status, Close);
        };

        Application.Current?.ShowPopup(popup);
    }

    private static async Task RunUpdateAsync(
        ReleaseInfo latest,
        ReleaseAsset asset,
        ProgressBar progress,
        TextBlock status,
        Action close)
    {
        try
        {
            var folder = UpdateService.ResolveDownloadFolder();
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, asset.Name);

            Ui.Post(() => status.Text = "正在连接下载线路…");

            var candidates = UpdateService.BuildCandidates(asset, UpdateSourceChannel.ProxyV4);
            var item = new DownloadItem(candidates[0], target, DisplayName: asset.Name);

            await FileDownloader.DownloadAsync(
                item,
                onProgress: (received, total) =>
                {
                    if (total <= 0)
                        return;

                    var percent = Math.Clamp(received * 100d / total, 0, 100);
                    Ui.Post(() => progress.Value = percent);
                },
                chunkCount: 8,
                extraSources: candidates.Skip(1).ToList());

            Ui.Post(() => status.Text = "正在校验安装包…");

            if (!string.IsNullOrWhiteSpace(asset.Sha256))
            {
                var verify = await UpdateService.VerifySha256Async(target, asset.Sha256);
                if (verify is not null)
                {
                    try { File.Delete(target); } catch { /* 删不掉也不影响下次 */ }
                    Ui.Post(() => status.Text = verify);
                    Ui.Post(() => progress.Foreground = Theme.Current.Danger);
                    return;
                }
            }

            Ui.Post(() => status.Text = "正在替换程序文件…");

            var error = await UpdateInstaller.InstallAsync(target, latest.TagName);
            if (error is not null)
            {
                Ui.Post(() => status.Text = error);
                return;
            }

            // 替换脚本会等本进程退出后再动手，这里只需要干净地关掉。
            Ui.Post(close);
            Ui.Post(() => AppLifetime.Shutdown());
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "自动更新失败");
            Ui.Post(() => status.Text = $"更新失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 安装联机模块：一个不挡人的进度浮层，装完自动关。
    /// 返回的 Task 在安装结束（成功或失败）时完成，调用方据此刷新核心状态。
    /// </summary>
    public Task ShowInstallEasyTierAsync()
    {
        var completion = new TaskCompletionSource<bool>();
        var theme = Theme.Current;

        var status = new TextBlock("准备下载 EasyTier 核心…", theme.FontBody) { Foreground = theme.TextSecondary };
        var progress = new ProgressBar { Height = 6, Value = 0 };

        var stack = new StackPanel { Spacing = 10 };
        stack.Add(new TextBlock("安装联机模块", theme.FontSubtitle, bold: true));
        stack.Add(new TextBlock(
            $"将为当前平台下载 EasyTier 核心（{EasyTierService.ReleaseAssetName}），"
            + "装好后才能创建或加入联机房间。", theme.FontBody)
        {
            Foreground = theme.TextSecondary,
            Wrap = TextWrap.Wrap,
            MaxWidth = 400
        });
        stack.Add(progress);
        stack.Add(status);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HAlign.Right,
            Margin = new Thickness(0, 8, 0, 0)
        };

        Popup? popup = null;

        void Close()
        {
            if (popup is not null)
                Application.Current?.ClosePopup(popup);

            completion.TrySetResult(true);
        }

        actions.Add(new Button("关闭", ButtonKind.Primary) { MinWidth = 84, Bold = true }.Tap(Close));
        stack.Add(actions);

        var card = new Border(stack, 24, 14)
        {
            Material = GlassSpec.Overlay(),
            Background = theme.OverlaySurface.WithAlpha(170),
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1),
            MaxWidth = 480,
            MinWidth = 380,
            HorizontalAlignment = HAlign.Center,
            VerticalAlignment = VAlign.Center
        };

        popup = new Popup
        {
            Child = card,
            Placement = Placement.Center,
            Scrim = theme.Scrim,
            LightDismiss = false,
            CornerRadius = 14,
            EdgePadding = 24
        };

        popup.Closed += () => completion.TrySetResult(true);
        Application.Current?.ShowPopup(popup);

        _ = Task.Run(async () =>
        {
            try
            {
                await EasyTierService.InstallCoreAsync(
                    text => Ui.Post(() => status.Text = text),
                    percent => Ui.Post(() => progress.Value = percent));

                Ui.Post(Close);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "安装联机内核失败");
                Ui.Post(() => status.Text = $"安装失败：{ex.Message}");
                Ui.Post(() => status.Foreground = Theme.Current.Danger);
            }
        });

        return completion.Task;
    }

    /// <summary>
    /// 崩溃分析：后台汇总「LogAnalyzer + 崩溃报告 + latest.log」得出结论与证据，
    /// 再弹出 <see cref="CrashAnalysisPanel"/> 浮层（原因、可疑模组、一键修复）。
    /// 分析本身不占 UI 线程，失败时退回旧版的「打开报告目录」指引。
    /// </summary>
    public void ShowCrashAnalysis(MinecraftLaunch.Base.Models.Game.MinecraftEntry entry, int exitCode = -1)
    {
        _ = Task.Run(() =>
        {
            CrashAnalysisResult result;
            try
            {
                result = CrashLogAnalyzer.Analyze(entry, entry.Id, exitCode);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "崩溃日志分析失败：{Id}", entry.Id);
                Ui.Post(() => ShowCrashAnalysisFallback(entry));
                return;
            }

            Ui.Post(() =>
            {
                Popup? popup = null;
                var card = CrashAnalysisPanel.Build(result, entry, entry.Id, exitCode, () =>
                {
                    if (popup is not null)
                        Application.Current?.ClosePopup(popup);
                });

                popup = new Popup
                {
                    Child = card,
                    Placement = Placement.Center,
                    Scrim = Theme.Current.Scrim,
                    LightDismiss = false,
                    CornerRadius = 14,
                    EdgePadding = 32,
                };

                Application.Current?.ShowPopup(popup);
            });
        });
    }

    /// <summary>分析器本身出错时的退路：仍然告诉玩家去哪儿看报告。</summary>
    private void ShowCrashAnalysisFallback(MinecraftLaunch.Base.Models.Game.MinecraftEntry entry)
    {
        var folder = Path.Combine(SettingsService.ResolveMinecraftFolder(), "versions", entry.Id, "crash-reports");

        Dialog.Show(
            "游戏崩溃了",
            $"实例：{entry.Id}\n崩溃报告目录：{folder}\n\n"
            + "常见原因按出现频率排：内存不够、模组之间冲突、Java 版本不匹配。"
            + "报告里搜 «Caused by» 能看到第一处真正的报错。",
            result =>
            {
                if (result == DialogResult.Primary)
                    ShellActions.OpenFolder(Directory.Exists(folder) ? folder : SettingsService.ResolveMinecraftFolder());
            },
            new DialogButton("知道了", DialogResult.Cancel, ButtonKind.Standard),
            new DialogButton("打开目录", DialogResult.Primary, ButtonKind.Primary));
    }

    /// <summary>
    /// 配装码：粘贴一串分享码，从零装出一个完整实例。
    ///
    /// <para>
    /// 启动页单独留一个入口、工具箱里也放一个：刚拿到新电脑一个版本都没装时
    /// 进不了工具箱，恰恰需要先从启动页一键装好；已有实例时则从工具箱直接进。
    /// </para>
    /// </summary>
    public void ShowLoadoutImport()
    {
        var theme = Theme.Current;
        var completion = new TaskCompletionSource<bool>();

        var box = new TextBox
        {
            PlaceholderText = "粘贴别人分享的配装码",
            Height = 36
        };

        var status = new TextBlock("把配装码粘进来，点「开始添加」。", 12) { Foreground = theme.TextSecondary };

        var stack = new StackPanel { Spacing = 10 };
        stack.Add(new TextBlock("用配装码添加实例", theme.FontSubtitle, bold: true));
        stack.Add(new TextBlock("会自动装好对应的游戏版本、加载器与模组，装完在「启动」页就能选到。", 12)
        {
            Foreground = theme.TextTertiary,
            Wrap = TextWrap.Wrap,
            MaxWidth = 420
        });
        stack.Add(box);
        stack.Add(status);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HAlign.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };

        Popup? popup = null;
        var busy = false;

        void Close()
        {
            if (popup is not null)
                Application.Current?.ClosePopup(popup);

            completion.TrySetResult(true);
        }

        actions.Add(new Button("关闭", ButtonKind.Standard) { MinWidth = 84 }.Tap(Close));

        var import = new Button("开始添加", ButtonKind.Primary) { MinWidth = 100, Bold = true };
        actions.Add(import);
        stack.Add(actions);

        import.Click += async () =>
        {
            if (busy)
                return;

            var code = (box.Text ?? string.Empty).Trim();
            if (code.Length == 0)
            {
                status.Text = "先把配装码粘进来。";
                return;
            }

            LoadoutManifest manifest;
            try
            {
                manifest = LoadoutShareService.Decode(code);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "配装码解析失败");
                status.Text = "这个码读不出来：" + ex.Message;
                return;
            }

            busy = true;
            import.IsEnabled = false;
            box.IsEnabled = false;
            status.Text = $"正在装 {manifest.Name}（{manifest.Minecraft} · {manifest.Loader}）…";

            try
            {
                var instanceId = await LoadoutShareService.ImportAsNewInstanceAsync(manifest, "配装码");

                if (!string.IsNullOrEmpty(instanceId))
                {
                    status.Text = $"已装好实例「{instanceId}」，关了这层就能在启动页选中它。";
                    AppServices.Notifications?.Success($"已添加实例 {instanceId}", "配装码");

                    // 装完直接刷新启动页的列表，省得用户还要点一次重新扫描
                    AppServices.Launch.LoadCommand.Execute(null);
                    import.IsEnabled = false;
                    box.IsEnabled = true;
                    busy = false;
                    return;
                }

                status.Text = "这次没装成，稍后再试一次。";
                import.IsEnabled = true;
                import.Text = "重试";
                box.IsEnabled = true;
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "按配装码添加实例失败");
                status.Text = "添加失败：" + FriendlyError.Describe(ex);
                import.IsEnabled = true;
                import.Text = "重试";
                box.IsEnabled = true;
            }
            finally
            {
                busy = false;
            }
        };

        var card = new Border(stack, 26, 16)
        {
            Material = GlassSpec.Overlay(),
            Background = theme.OverlaySurface.WithAlpha(170),
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1),
            MaxWidth = 520,
            MinWidth = 440,
            HorizontalAlignment = HAlign.Center,
            VerticalAlignment = VAlign.Center
        };

        popup = new Popup
        {
            Child = card,
            Placement = Placement.Center,
            Scrim = theme.Scrim,
            LightDismiss = false,
            CornerRadius = 14,
            EdgePadding = 24
        };

        popup.Closed += () => completion.TrySetResult(true);
        Application.Current?.ShowPopup(popup);
    }

    /// <summary>
    /// 皮肤管理：预览当前皮肤、换一张本地图片、或恢复默认。
    /// 返回 true 表示皮肤被改过，调用方需要刷新头像。
    /// </summary>
    /// <summary>换肤弹窗打开前补齐正面立绘：没换过皮肤的账户也要有张预览。</summary>
    private static void EnsureFrontView(string uuid)
    {
        try
        {
            if (File.Exists(SkinService.FrontViewPath(uuid)))
                return;

            var full = SkinService.FullSkinPath(uuid);
            var bytes = File.Exists(full) ? File.ReadAllBytes(full) : SkinService.TryReadDefaultSteveSkin();
            if (bytes is not null)
                SkinService.SaveFrontView(uuid, bytes);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "生成皮肤预览失败");
        }
    }

    public Task<bool> ShowSkinManagerAsync(Account account, string type, string? uuid, string displayName)
    {
        if (string.IsNullOrEmpty(uuid))
            return Task.FromResult(false);

        var completion = new TaskCompletionSource<bool>();
        var theme = Theme.Current;
        var changed = false;

        // 正面立绘是「换肤时才顺手生成」的派生文件：没换过皮肤的账户进来时它并不存在，
        // 预览就会是一片空白。打开弹窗前先按现有完整皮肤（没有就用内置 Steve）补一次。
        EnsureFrontView(uuid);

        var stack = new StackPanel { Spacing = 10 };
        stack.Add(new TextBlock($"皮肤 · {displayName}", theme.FontSubtitle, bold: true));
        stack.Add(new TextBlock($"账户类型：{type}", 12) { Foreground = theme.TextTertiary });

        var slimCheck = new CheckBox("细手臂（Alex）模型") { Margin = new Thickness(0, 2, 0, 0) };
        var preview3D = new SkinPreview3D { Width = 210, Height = 260 };
        var preview = new Image
        {
            SourcePath = SkinService.FrontViewPath(uuid),
            Width = 72,
            Height = 144,
            Stretch = ImageStretch.Uniform
        };

        var previewRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            Margin = new Thickness(0, 8, 0, 0)
        };

        previewRow.Add(new Border(preview3D, 14, 6)
        {
            Background = theme.Sunken,
            HorizontalAlignment = HAlign.Left
        });

        var side = new StackPanel { Spacing = 8 };
        side.Add(new TextBlock("拖动画面可旋转 3D 视角", 12)
        {
            Foreground = theme.TextTertiary,
            Wrap = TextWrap.Wrap
        });
        side.Add(new Border(preview, 10, 6)
        {
            Background = theme.Sunken,
            HorizontalAlignment = HAlign.Left
        });
        side.Add(slimCheck);
        previewRow.Add(side);

        stack.Add(previewRow);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 10, 0, 0)
        };

        Popup? popup = null;

        void Close()
        {
            if (popup is not null)
                Application.Current?.ClosePopup(popup);

            completion.TrySetResult(changed);
        }

        void RefreshPreview()
        {
            var full = SkinService.FullSkinPath(uuid);
            var bytes = File.Exists(full) ? File.ReadAllBytes(full) : SkinService.TryReadDefaultSteveSkin();
            preview3D.SetSkin(bytes, slimCheck.IsChecked);

            preview.SourcePath = null;
            preview.SourcePath = SkinService.FrontViewPath(uuid);
        }

        slimCheck.Changed += _ => RefreshPreview();
        RefreshPreview();

        actions.Add(new Button("选择图片…", ButtonKind.Standard) { MinWidth = 104 }.Tap(async () =>
        {
            var path = AppServices.FilePicker is { } picker
                ? await picker.PickFileAsync("选择皮肤图片", "png")
                : null;

            if (string.IsNullOrWhiteSpace(path))
                return;

            var (valid, error) = SkinService.ValidateSkinFile(path);
            if (!valid)
            {
                AppServices.Notifications?.Warning(error, "皮肤不可用");
                return;
            }

            SkinService.SaveLocalSkin(uuid, await File.ReadAllBytesAsync(path));
            changed = true;
            RefreshPreview();
            AppServices.Notifications?.Success("皮肤已更新", "成功");
        }));

        actions.Add(new Button("恢复默认", ButtonKind.Standard) { MinWidth = 96 }.Tap(() =>
        {
            if (SkinService.RestoreDefaultSkin(uuid))
            {
                changed = true;
                RefreshPreview();
            }
        }));

        actions.Add(new Button("关闭", ButtonKind.Primary) { MinWidth = 84, Bold = true }.Tap(Close));

        stack.Add(actions);

        var card = new Border(stack, 26, 16)
        {
            Material = GlassSpec.Overlay(),
            Background = theme.OverlaySurface.WithAlpha(170),
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1),
            MaxWidth = 640,
            HorizontalAlignment = HAlign.Center,
            VerticalAlignment = VAlign.Center
        };

        popup = new Popup
        {
            Child = card,
            Placement = Placement.Center,
            Scrim = theme.Scrim,
            LightDismiss = false,
            CornerRadius = 14,
            EdgePadding = 24
        };

        popup.Closed += () => completion.TrySetResult(changed);
        Application.Current?.ShowPopup(popup);

        return completion.Task;
    }
}

/// <summary>页面基类。每页一棵树，来回切换时重建。</summary>
public abstract class ShellPage
{
    public Element Root { get; protected set; } = null!;

    public virtual void OnShown() { }

    public virtual void OnHidden() { }

    /// <summary>加载本页的 XAML（嵌入资源），并把主题 token 刷上去。</summary>
    protected void Load(string suffix, object? dataContext = null)
    {
        Root = Xaml.LoadResource(GetType().Assembly, suffix, this, dataContext);
        ThemePainter.Apply(Root);
    }

    protected T Find<T>(string name) where T : class
        => Xaml.Find<T>(Root, name) ?? throw new InvalidOperationException($"XAML 里没有 {name}");
}

internal static class ButtonTapExtensions
{
    public static Button Tap(this Button button, Action action)
    {
        button.Click += action;
        return button;
    }
}
