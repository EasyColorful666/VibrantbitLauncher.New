using System.Runtime.CompilerServices;
using Serilog;
using Vibrant.UI.Platform;
using VibrantbitLauncher.Helpers;
using VibrantbitLauncher.Localization;
using VibrantbitLauncher.Services;

namespace VibrantbitLauncher;

/// <summary>
/// 启动链。顺序照搬 Avalonia 版本，只是把宿主从 AppBuilder 换成自绘框架的
/// <see cref="Application"/>：
///
/// 启动轨迹 → 单实例守卫 → 环境探测 → 日志 → 配置 → 语言 → 字体 → 建窗 → 跑帧循环。
/// </summary>
internal static class Program
{
    /// <summary>
    /// <b>这个方法必须保持"只做两件事"</b>：装载荷，然后调 <see cref="Boot"/>。
    ///
    /// <para>
    /// 原因很硬：JIT 编译一个方法时会把它用到的所有类型记号全部解析掉，
    /// **在方法体第一句执行之前**。所以只要 <c>Main</c> 里出现 <c>new Application(...)</c>、
    /// <c>Log.Information(...)</c> 这类第三方类型，CLR 就会先去找 Vibrant.UI.dll / Serilog.dll ——
    /// 而发布版里这些 dll 只在载荷里（exe 中不存在独立文件），
    /// 结果就是 <c>Could not load file or assembly 'Vibrant.UI'</c>，载荷那句话根本没机会跑。
    /// 把真正的工作挪进 <see cref="Boot"/>（禁止内联），它才会在载荷装好之后才被 JIT。
    /// </para>
    /// </summary>
    [STAThread]
    public static void Main(string[] args)
    {
        // 第一件事：把压缩载荷装起来（第三方程序集 / 原生库 / 资源都在里面）。
        Payload.Install();

        Boot(args);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Boot(string[] args)
    {
        // 第二步：资源钩子（图片 / 字体从这里开始走载荷）。
        // 必须在 Boot 里做，不能塞进 Install —— 见 Payload.HookAssets 的注释。
        Payload.HookAssets();

        // 必须先落一行轨迹：有 BEGIN 说明托管代码跑起来了，没有就是宿主层的问题。
        StartupTrace.BeginAndClassify();

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                StartupTrace.MarkError("AppDomain: " + ex.GetType().Name + ": " + ex.Message);
                StartupFailureReporter.Report(ex, "启动器遇到未处理的错误");
                try { Log.Fatal(ex, "未处理异常（AppDomain）"); } catch { /* 日志可能还没起来 */ }
            }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            try { Log.Warning(e.Exception, "未观察的任务异常"); } catch { /* 同上 */ }
            e.SetObserved();
        };

        try
        {
            // 单实例：第二个实例请已经在跑的窗口跳到最前，然后自己退出。
            if (!SingleInstanceGuard.TryAcquireOrActivate())
            {
                StartupTrace.MarkExit("second-instance");
                Environment.ExitCode = 0;
                return;
            }

            AppEnvironment.Probe();

            SettingsService.Load();

            LogService.Initialize(
                SettingsService.Current.LogLevel,
                SettingsService.Current.LogRetentionDays,
                SettingsService.Current.LogToDebugOutput);

            Log.Information("Vibrantbit 启动器 {Version} 启动（{Os}）",
                UpdateService.CurrentVersion, Environment.OSVersion);

            Localize.Initialize();
            AppFonts.LoadBundled();

            // 液态玻璃的逃生门：老机器 / 掉帧时用 VBL_GLASS=0 退回纯色面板，
            // 不用改代码重发一版。设置里没有这个开关，它是排障用的。
            if (Environment.GetEnvironmentVariable("VBL_GLASS") == "0")
                Glass.Enabled = false;

            // 无头自检（截图 / 冒烟）只排一两次版就拍：进场动效播不完，
            // 元素会以半透明状态入画。所有页面级动效统一在这里落定。
            if (Environment.GetEnvironmentVariable("VBL_PNG") is { Length: > 0 }
                || Environment.GetEnvironmentVariable("VBL_SMOKE") == "1")
                Motion.Instant = true;

            // 标题栏由界面自己画（<see cref="TitleBar"/>），窗口不能再要一层系统边框 ——
            // 否则顶上有两条：系统的（图标 + 最小化/最大化/关闭）和我们的，差 44px 高。
            // Custom 走 WM_NCCALCSIZE 归零 + WM_NCHITTEST 自判边界，拖边缩放和 DWM 阴影都还在。
            var app = new Application("VibrantbitLauncher", 1180, 760, ChromeStyle.Custom);
            app.MinClientSize = new Size(940, 600);

            Ui.MarkUiThread();

            // 常驻服务：页面构造时直接从 AppServices 取，不经过容器。
            AppServices.EasyTier = new EasyTierService();
            AppServices.LanRoom = new LanRoomBridge(AppServices.EasyTier);
            AppServices.VibrancyLink = new VibrancyLinkService();
            AppServices.VoiceLink = new VoiceLinkService();
            AppServices.EasyTierVoice = new EasyTierVoiceService(AppServices.EasyTier, AppServices.VoiceLink.Voice);
            AppServices.EasyTierChat = new EasyTierChatService(AppServices.EasyTier);
            AppServices.GameSession = new GameSessionService();

            var shell = new Shell(app);

            // 账户恢复要在建窗之前：页面构造时会读当前账户。
            AccountRestorer.Restore();

            // 每次启动软件先检测一次 Java，填充 Java 列表与扫描缓存（后台执行，不阻塞首屏）。
            // 点「启动游戏」时会等这次检测结束，避免已装 Java 仍被重复下载安装。
            _ = AppServices.Launch.WarmUpJavaAsync();

            // 帧循环（下一句）是阻塞的，所以回收循环必须在这之前挂上去。
            // 启动器是常驻的：首屏画完之后那几块像素缓冲、字体位图和 JIT 代码页就不再变热，
            // 闲置时交还给系统，任务管理器上的内存才不会一直停在高位。
            StartIdleMemoryTrim(app);

            shell.Start();

            StartupTrace.MarkExit("normal");        }
        catch (Exception ex)
        {
            // 先走不依赖日志 / UI 的通道，再写 Serilog —— 这时 LogService 可能还没起来。
            StartupTrace.MarkError("startup: " + ex.GetType().Name + ": " + ex.Message);
            StartupFailureReporter.Report(ex, "启动器启动失败");

            try
            {
                Log.Fatal(ex, "应用启动失败");
                Log.CloseAndFlush();
            }
            catch
            {
                // 日志系统本身挂了就算了，别把原始异常盖掉
            }

            Environment.ExitCode = 1;
        }
        finally
        {
            SingleInstanceGuard.Release();
            try { Log.CloseAndFlush(); } catch { /* 忽略 */ }
        }
    }

    /// <summary>
    /// 闲置回收：界面停手 0.8 秒后做一次完整回收（清缓存 + GC + 换出工作集），
    /// 之后只要一直闲着每 1 秒轻量换出一次工作集，每 90 秒补一次完整回收。
    ///
    /// <para>
    /// 用一次性 <see cref="Task"/> 而不是 <c>DispatcherTimer</c>：这个循环跟界面无关，
    /// 跑了也不该让帧循环多醒一次。判断"闲着"看窗口绘制计数（<see cref="Application.PaintCount"/>）：
    /// 悬停动效、页面转场、远程图片一张张到位都会画帧，只要还在画就说明内存正热，
    /// 这时回收只会把马上要用的页换出去、下一帧又缺页读回来。停手后的第一次回收
    /// 才会真正把冷页和死掉的图片内存还回去 —— 任务管理器上的占用就是这么降下来的。
    /// </para>
    ///
    /// <para>
    /// 闲着的时候帧循环和后台线程仍会零星碰页，工作集换出去之后还会慢慢爬回十来 MB，
    /// 所以安静期间每隔 1 秒只做一次便宜的"换出"（不 GC、不清缓存），把它按在低位。
    /// </para>
    /// </summary>
    private static void StartIdleMemoryTrim(Application app)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var lastPaints = app.PaintCount;
                var trimmedPaints = int.MinValue;
                var quietSince = Environment.TickCount64;
                var lastTrimAt = Environment.TickCount64;
                var lastLightAt = Environment.TickCount64;

                while (true)
                {
                    await Task.Delay(400).ConfigureAwait(false);

                    var paints = app.PaintCount;
                    var now = Environment.TickCount64;

                    if (paints != lastPaints)
                    {
                        lastPaints = paints;
                        quietSince = now;
                        continue;
                    }

                    var quietFor = now - quietSince;
                    if (quietFor < 800)
                        continue;

                    if (paints != trimmedPaints || now - lastTrimAt >= 90_000)
                    {
                        trimmedPaints = paints;
                        lastTrimAt = now;
                        lastLightAt = now;
                        MemoryTrim.Trim();
                    }
                    else if (now - lastLightAt >= 1000)
                    {
                        lastLightAt = now;
                        MemoryTrim.TrimWorkingSet();
                    }
                }
            }
            catch (Exception ex)
            {
                // 回收失败（或者被限制的会话）不该影响启动器本身。
                try { Log.Debug(ex, "闲置内存回收循环退出"); } catch { /* 日志还没起来 */ }
            }
        });
    }
}
