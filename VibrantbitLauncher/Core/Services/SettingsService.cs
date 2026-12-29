using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.Messaging;
using MinecraftLaunch.Base.Models.Authentication;
using MinecraftLaunch.Base.Models.Authentication.Yggdrasil;
using Vibrant.UI;
using VibrantbitLauncher.Helpers;
using VibrantbitLauncher.Models;
using VibrantbitLauncher.ViewModels.Windows;

namespace VibrantbitLauncher.Services
{
    /// <summary>
    /// 应用程序设置数据模型，序列化为 JSON 配置文件。
    /// 账户直接使用 MinecraftLaunch 的类型，不做二次封装。
    /// </summary>
    public class AppSettings
    {
        public string Theme { get; set; } = "Light";
        public string AccentColor { get; set; } = "#FF2F6BF0";
        /// <summary>主题渐变色的终点色（历史字段，1.0.27.0 起界面不再提供渐变，保留以免旧配置读不出来）。</summary>
        public string AccentColorEnd { get; set; } = "#FF2F6BF0";
        /// <summary>是否启用「主题渐变色」。历史字段，新设计固定为纯色，不再生效。</summary>
        public bool UseAccentGradient { get; set; }
        /// <summary>背景图路径：本地绝对路径，或内置壁纸的资源 URI；空表示不使用背景图。</summary>
        public string BackgroundImagePath { get; set; } = string.Empty;
        /// <summary>背景图显示不透明度。</summary>
        public double BackgroundImageOpacity { get; set; } = 0.85;
        /// <summary>日志最低记录等级：Verbose / Debug / Information / Warning / Error / Fatal。</summary>
        public string LogLevel { get; set; } = "Information";
        /// <summary>日志文件保留天数，超期自动清理。</summary>
        public int LogRetentionDays { get; set; } = 7;
        /// <summary>是否同时把日志写到调试器输出。</summary>
        public bool LogToDebugOutput { get; set; } = true;
        public string MinecraftFolder { get; set; } = "./.minecraft";
        public string JavaPath { get; set; } = string.Empty;

        /// <summary>
        /// Java 安装根目录（用户在「Java 下载」页选的那个）。
        ///
        /// <para>
        /// 以前这个路径只活在页面上的输入框里：装到 D:\Java 之后，
        /// 下载页自己能扫到（它扫输入框），设置页 / 启动页却看不见 ——
        /// 因为它们走的是 <c>JavaHelper.EnumerateCandidates</c> 的固定候选目录。
        /// 用户看到的就是「装完检测不到」。持久化并纳入扫描范围后两边才一致。
        /// </para>
        ///
        /// <para>空字符串表示用默认值（<c>%ProgramFiles%\Eclipse Adoptium</c>）。</para>
        /// </summary>
        public string JavaRuntimeRoot { get; set; } = string.Empty;

        // ===== 启动 · Java 虚拟机与内存 =====
        /// <summary>最大堆内存（MB），对应 JVM 的 -Xmx。</summary>
        public int MaxMemoryMb { get; set; } = 2048;
        /// <summary>初始堆内存（MB），对应 JVM 的 -Xms。</summary>
        public int MinMemoryMb { get; set; } = 512;
        /// <summary>用户追加的 JVM 参数，一行一条，原样拼在 -cp 之前。</summary>
        public string JvmArgs { get; set; } = string.Empty;

        // ===== 启动 · 游戏目录 =====
        /// <summary>版本隔离：每个版本使用独立的游戏目录（saves / mods / config 等）。</summary>
        public bool VersionIsolation { get; set; } = true;

        // ===== 启动 · 高级 =====
        /// <summary>禁用 IPv6（加 -Djava.net.preferIPv4Stack=true）。IPv6 环境连不上服务器时开启。</summary>
        public bool DisableIpv6 { get; set; }
        /// <summary>Java 垃圾回收器：Default / G1GC / ZGC / Parallel / Serial。</summary>
        public string GcMode { get; set; } = "Default";
        /// <summary>游戏窗口宽度（同时用于 ${resolution_width} 占位符与 --width）。</summary>
        public int WindowWidth { get; set; } = 854;
        /// <summary>游戏窗口高度。</summary>
        public int WindowHeight { get; set; } = 480;
        /// <summary>是否以全屏启动游戏。</summary>
        public bool StartFullscreen { get; set; }

        // ===== 个性化 · 主界面 =====
        /// <summary>启动游戏后对启动器自身执行的动作：None / Minimize / Close。</summary>
        public string AfterLaunchAction { get; set; } = "None";

        /// <summary>
        /// 侧边导航栏是否收成「只留图标」的紧凑形态。
        ///
        /// <para>
        /// 历史字段：导航栏现在固定收起（悬浮玻璃舱形态），不再提供展开按钮。
        /// 保留字段只为老配置能正常读出来。
        /// </para>
        /// </summary>
        public bool NavigationCompact { get; set; }

        /// <summary>悬浮导航栏停靠在哪一边：Left / Right / Top / Bottom。</summary>
        public string NavigationDock { get; set; } = "Left";

        /// <summary>
        /// 性能模式：为低配电脑（尤其是 Windows 7 x86 老机器）关闭一切「好看但费性能」的效果。
        ///
        /// 关闭项：Mica 云母材质、壁纸背景、页面切换过渡、控件悬停 / 按下动画、卡片阴影、
        /// 平滑滚动、高质量位图缩放；同时把渲染后端限制为软件渲染，回避老显卡驱动上的
        /// D3D 兼容问题（那类问题上表现为白屏 / 黑屏 / 严重卡顿）。
        /// </summary>
        public bool PerformanceMode { get; set; }

        /// <summary>用户是否已被询问过「要不要开启性能模式」，避免每次启动都弹。</summary>
        public bool PerformanceModeAsked { get; set; }

        // ===== 通用 · 主页显示项 =====
        // 「主页」指启动页（导航里的「启动」）。这些开关只影响那一页的模块可见性，
        // 关掉任何一个都不会让功能消失 —— 对应功能在别的页面仍然可达。
        public bool ShowHomeGreeting { get; set; } = true;
        public bool ShowHomeLaunchCard { get; set; } = true;
        public bool ShowHomeRecent { get; set; } = true;
        public bool ShowHomeInstanceOverview { get; set; } = true;
        public bool ShowHomeShortcuts { get; set; } = true;

        // ===== 启动页 · 自定义布局 =====

        /// <summary>
        /// 旧版「设置 → 自定义布局」里的勾选列表（只记顺序，启动页自动换行）。
        /// 新布局页改用 <see cref="HomeLayout"/>；首次读取时由 <see cref="SettingsService.EnsureHomeLayout"/> 迁移。
        /// </summary>
        public List<string> HomeCustomCards { get; set; } = new();

        /// <summary>启动页中间卡片的位置（见 <see cref="HomeCardSlot"/>），由「自定义布局」页面拖出来。</summary>
        public List<HomeCardSlot> HomeLayout { get; set; } = new();

        /// <summary>启动页「便签」卡片里写的文字。</summary>
        public string HomeNote { get; set; } = string.Empty;

        /// <summary>累计游玩时长（秒）：每次游戏进程退出时把本次会话时长累加进来。</summary>
        public long PlayTimeSeconds { get; set; }

        /// <summary>启动时自动恢复上次登录的账户（见 <see cref="AccountRestorer"/>）。</summary>
        public bool AutoLoginLastAccount { get; set; } = true;

        /// <summary>检查更新时是否包含测试版（pre-release）发布。</summary>
        public bool UpdateIncludePrerelease { get; set; }

        // ===== 游戏 · 启动参数 =====
        /// <summary>是否追加用户自定义的游戏参数（写在 mojang 的 game 参数之后）。</summary>
        public bool UseCustomGameArgs { get; set; }
        /// <summary>自定义游戏参数，一行一条。</summary>
        public string GameArgs { get; set; } = string.Empty;

        /// <summary>资源包目录的自定义位置；空表示用游戏目录下的 resourcepacks。</summary>
        public string ResourcePacksFolder { get; set; } = string.Empty;
        /// <summary>存档目录的自定义位置；空表示用游戏目录下的 saves。</summary>
        public string SavesFolder { get; set; } = string.Empty;

        // ===== 游戏 · 存档备份 =====

        /// <summary>
        /// 启动游戏前自动把该实例的存档打包一份。
        ///
        /// <para>
        /// 默认开：存档是玩家唯一不能重下的东西，而「启动器把存档弄坏了」是最难解释的故障。
        /// 关掉的人通常是自己已经有别的备份手段（或者磁盘真的紧张）。
        /// </para>
        /// </summary>
        public bool AutoBackupSaves { get; set; } = true;

        /// <summary>每个实例保留几份备份，超出删最旧的。</summary>
        public int SaveBackupKeepCount { get; set; } = 5;

        /// <summary>
        /// 内存分配是否为「自动推荐」。
        ///
        /// 开启时 <see cref="MaxMemoryMb"/> 由本机内存推算（一半向下取档），
        /// 用户拖滑块即自动切到手动。
        /// </summary>
        public bool MemoryAutoRecommend { get; set; } = true;

        // ===== 外观 · 动效 =====
        /// <summary>动画档位：Full（完整）/ Reduced（精简）/ Off（关闭）。</summary>
        public string AnimationLevel { get; set; } = "Full";

        /// <summary>页面切换方式：Slide（滑动）/ Fade（渐变）/ None（无）。</summary>
        public string PageTransition { get; set; } = "Slide";

        /// <summary>动画速度倍率，0.5（慢）~ 2（快），1 为基准。</summary>
        public double AnimationSpeed { get; set; } = 1.0;

        // ===== 外观 · 语言与字体 =====
        /// <summary>
        /// 界面语言：<c>zh-CN</c> / <c>en-US</c>；<b>空表示跟随系统</b>。
        ///
        /// 默认给空串而不是 <c>zh-CN</c>：新装的用户该按系统语言走，
        /// 老配置里这一项已经写着具体值，不受影响。
        /// </summary>
        public string Language { get; set; } = string.Empty;

        /// <summary>界面字体族名；空表示跟随系统默认。</summary>
        public string FontFamily { get; set; } = string.Empty;

        /// <summary>字体缩放倍率，0.8 ~ 1.5。</summary>
        public double FontScale { get; set; } = 1.0;

        /// <summary>高对比度模式：把正文与次要文字拉到纯黑 / 纯白。</summary>
        public bool HighContrast { get; set; }

        // ===== 外观 · 背景 =====
        /// <summary>背景模式：None（无）/ Color（纯色）/ Image（图片或内置壁纸）/ Dynamic（动态壁纸）。</summary>
        public string BackgroundMode { get; set; } = "None";

        /// <summary>动态壁纸：内置 id（flow 流光）或动图文件（GIF / 动态 WebP）的绝对路径。旧存档里的 aurora / nebula / grid / video 会并回流光。</summary>
        public string DynamicWallpaperId { get; set; } = "flow";

        /// <summary>
        /// 主题色是否自动跟随壁纸：从当前壁纸（内置 / 自定义图片 / 动态壁纸）里识别主色。
        /// 手动挑预设色或填色值会把它关掉。
        /// </summary>
        public bool AccentFollowsWallpaper { get; set; } = true;

        /// <summary>纯色背景的颜色（仅 BackgroundMode 为 Color 时生效）。</summary>
        public string BackgroundColor { get; set; } = "#FF12161C";

        /// <summary>毛玻璃强度 0~1：作用在背景图上，越大越模糊。</summary>
        public double BackgroundBlur { get; set; }

        /// <summary>暗角强度 0~1：向四角压暗，突出中间内容。</summary>
        public double BackgroundVignette { get; set; }

        /// <summary>背景图是否缓慢缩放（"动态"背景）。</summary>
        public bool BackgroundAnimated { get; set; }

        // ===== 高级 · 诊断 =====
        /// <summary>崩溃日志是否自动上传（目前仅记录到本地日志，保留开关位）。</summary>
        public bool CrashReportAutoUpload { get; set; }

        // ===== 网络 · 下载 =====
        /// <summary>
        /// 下载源策略：Auto（自动测速，镜像优先并允许官方兜底）/
        /// Mirror（固定镜像，镜像不可用也不回退）/ Official（官方优先）/
        /// Custom（自定义源优先，官方兜底）。
        /// </summary>
        public string DownloadSourceMode { get; set; } = "Auto";

        /// <summary>
        /// 自定义下载源根地址，一行一个（<see cref="AppSettings.DownloadSourceMode"/> = Custom 时生效）。
        ///
        /// <para>
        /// 约定与 BMCLAPI 一致：根地址后面会拼 <c>/maven/</c>、<c>/fabric-meta/</c>、
        /// <c>/version/&lt;id&gt;/json</c>、<c>/version/&lt;id&gt;/client</c> 等路径。
        /// 允许多行，按顺序作为同一文件的备用地址（第一个用于 URL 改写，其余用于失败切换）。
        /// </para>
        /// </summary>
        public string CustomDownloadSources { get; set; } = string.Empty;

        /// <summary>单次下载的总速度上限（KB/s，0 表示不限）。</summary>
        public int DownloadSpeedLimitKb { get; set; }

        /// <summary>单个 HTTP 请求的超时秒数。</summary>
        public int DownloadTimeoutSeconds { get; set; } = 30;

        /// <summary>使用 BMCLAPI 镜像下载（国内加速）。</summary>
        public bool UseBmclMirror { get; set; }

        /// <summary>
        /// 同时下载的文件数（批量下载的外层并发），1~32。
        ///
        /// <para>
        /// 和 <see cref="DownloadChunkCount"/> 是**两个维度**：
        /// 总连接数 ≈ 并发 × 分块。原先把两者混成一个「下载线程数」，
        /// 结果是想加速单个大文件时，顺手把并发文件数也一起拉高了 —— 镜像端直接 403。
        /// </para>
        ///
        /// <para>
        /// 上限 32（1.0.32.0 从 16 放宽）：高速家宽上千兆后 16 路并发也未必跑满，
        /// 但 32 × 64 已经是 2048 条连接，再高只会被镜像端限流 —— 所以到 32 为止。
        /// </para>
        /// </summary>
        public int DownloadConcurrency { get; set; } = 6;

        /// <summary>
        /// 单个文件切成几块并行下载（内层并发连接），1~64。1 表示不分块、走单连接。
        /// </summary>
        public int DownloadChunkCount { get; set; } = 4;

        /// <summary>
        /// [已废弃] 1.0.9.7 及更早版本的「下载线程数」。
        ///
        /// <para>
        /// 保留这个字段只为读取旧配置做一次性迁移（见
        /// <c>MigrateLegacyDownloadSettings</c>），迁移后置 0。
        /// **新代码不要再读它**，否则又回到「一个值管两件事」的老问题。
        /// </para>
        /// </summary>
        public int DownloadThreads { get; set; }

        /// <summary>下载失败重试次数。</summary>
        public int DownloadRetryCount { get; set; } = 4;

        /// <summary>上次测速用的连接数（只记住选择，不参与实际下载）。</summary>
        public int LastSpeedTestThreads { get; set; } = 8;

        // ===== 联机（EasyTier） =====
        /// <summary>EasyTier 中继节点地址，默认用本项目自己的节点。</summary>
        public string EasyTierRelayServer { get; set; } = "tcp://easytier.weiai.org.cn:11010";

        /// <summary>
        /// 陶瓦联机兼容模式（默认关）。
        ///
        /// <para>
        /// 勾上就改用陶瓦联机的节点池。网络名 / 密码本来就是同一套算法，
        /// 所以只要节点也对上，两边同一个联机码就能进同一张网 —— 用陶瓦客户端的玩家也能进来。
        /// 关掉则只走本项目自己的节点。
        /// </para>
        /// </summary>
        public bool EasyTierTerracottaCompat { get; set; }

        /// <summary>上次房主侧使用的联机密钥（同时作为网络名与网络密码）。</summary>
        public string EasyTierNetworkKey { get; set; } = string.Empty;

        /// <summary>
        /// 联机页「局域网联机模组」上次选中的实例 id。
        /// 存 id 而不是索引 —— 实例会被装、被删、被改名，索引下次就对不上了。
        /// </summary>
        public string LanModInstanceId { get; set; } = string.Empty;

        /// <summary>
        /// 关闭启动器后是否让 EasyTier 联机内核继续运行（默认开）。
        ///
        /// 房主把游戏挂在后台去干别的事时，启动器一关就把虚拟网卡拆掉，房客那边会
        /// 直接掉线 —— 所以默认改成「跟启动器脱钩」。下次启动器启动时会自动接管
        /// 这个还在跑的内核（见 <c>EasyTierService.TryRestoreSessionAsync</c>），
        /// 密钥 / 身份 / 虚拟 IP 都沿用，不需要重新加入。
        /// </summary>
        public bool KeepMultiplayerAlive { get; set; } = true;

        // ===== 联机（VibrancyLink P2P 直连） =====

        /// <summary>
        /// VibrancyLink 信令（会合）服务器地址。
        /// 留空 = 使用内置固定地址（不在界面展示）；玩家自填则覆盖，兼容 wss:// 与 host:port。
        /// 只换地址候选，不转游戏流量。
        /// </summary>
        public string P2pSignalingServer { get; set; } = string.Empty;

        /// <summary>房主侧上次使用的联机码（V/ 前缀）。</summary>
        public string P2pHostCode { get; set; } = string.Empty;

        /// <summary>房客侧上次填入的联机码（V/ 前缀）。</summary>
        public string P2pGuestCode { get; set; } = string.Empty;

        /// <summary>P2P 页上次选的身份：true = 房主。</summary>
        public bool P2pIsHost { get; set; } = true;

        // ===== 语音聊天（语音码直连，与游戏联机房分开保存） =====

        /// <summary>语音房上次生成的 V/ 语音码。</summary>
        public string VoiceHostCode { get; set; } = string.Empty;

        /// <summary>语音房上次填入的 V/ 语音码。</summary>
        public string VoiceGuestCode { get; set; } = string.Empty;

        /// <summary>语音页上次选的身份：true = 房主。</summary>
        public bool VoiceIsHost { get; set; } = true;

        // ===== 语音聊天 =====

        /// <summary>语音聊天上次选的模式：true = EasyTier 虚拟网络，false = 语音码直连。</summary>
        public bool VoiceUseEasyTier { get; set; } = false;

        // ===== EasyTier 文字聊天 =====

        /// <summary>聊天昵称（留空则用电脑用户名）。</summary>
        public string ChatNickname { get; set; } = string.Empty;

        /// <summary>本机聊天身份标识（随机生成后固定，用来过滤自己发出的消息）。</summary>
        public string ChatSelfId { get; set; } = string.Empty;

        /// <summary>
        /// 点窗口右上角关闭时收进系统托盘而不是退出程序（默认开）。
        /// 真正的退出走托盘菜单里的「退出启动器」。
        /// </summary>
        public bool MinimizeToTray { get; set; } = true;

        public List<MicrosoftAccount> MicrosoftAccounts { get; set; } = new();
        public List<YggdrasilAccount> YggdrasilAccounts { get; set; } = new();
        public List<OfflineAccount> OfflineAccounts { get; set; } = new();
        public string SelectedAccountUuid { get; set; } = string.Empty;
        public bool IsMicrosoftAccount { get; set; }
        public bool IsFirstRun { get; set; } = true;
    }

    /// <summary>
    /// 设置配置文件服务：负责加载、保存和应用设置。
    /// </summary>
    public static class SettingsService
    {
        private static readonly string ConfigPath =
            Path.Combine(AppContext.BaseDirectory, "settings.json");

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() },
            ReferenceHandler = ReferenceHandler.IgnoreCycles,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        public static AppSettings Current { get; private set; } = new();

        /// <summary>
        /// 配置文件读写的互斥锁。
        /// Save() 会被 UI 线程（改设置）和后台线程（安装完成、令牌刷新后保存账户）同时调用，
        /// 没有保护地并发写同一个文件会写出半截 JSON。
        /// </summary>
        private static readonly object ConfigLock = new();

        /// <summary>
        /// 取当前生效的 .minecraft 目录，**始终返回绝对路径**。
        ///
        /// 配置里为了可移植性默认存的是相对路径 "./.minecraft"，直接显示给用户
        /// （尤其在设置页的只读输入框里）会让人摸不着头脑。这里统一规范成绝对路径，
        /// 既便于界面展示，也避免各处再各自 Path.GetFullPath。
        /// </summary>
        public static string ResolveMinecraftFolder()
        {
            return NormalizeMinecraftFolder(MainWindowViewModel.MainModel.MinecraftFolder);
        }

        /// <summary>
        /// 改游戏根目录：MainModel 与配置文件必须同时写。
        ///
        /// 只写 <see cref="Current"/> 是不行的——<see cref="Save"/> 会把 Current 里的目录
        /// 用 MainModel 的旧值盖回去，读取侧 <see cref="ResolveMinecraftFolder"/> 也只认 MainModel，
        /// 表现就是"设置里填了新目录，版本列表还是空的、路径还是老的"。
        /// 传进来的值会顺手清洗：去首尾引号/空白、去尾部分隔符；如果指的是上级游戏目录
        /// （里面还有一层 .minecraft），自动下探一层。
        /// </summary>
        public static void SetMinecraftFolder(string folder)
        {
            var value = NormalizeMinecraftFolder(folder);
            MainWindowViewModel.MainModel.MinecraftFolder = value;
            Current.MinecraftFolder = value;
        }

        /// <summary>
        /// 改 Java 路径：同样要 MainModel + 配置一起写。
        /// 只写配置会被 <see cref="Save"/> 用 MainModel 的旧值盖回去（和游戏目录一个坑）。
        /// </summary>
        public static void SetJavaPath(string? javaPath)
        {
            var value = string.IsNullOrWhiteSpace(javaPath) ? null : javaPath.Trim().Trim('"');
            MainWindowViewModel.MainModel.JavaPath = value;
            Current.JavaPath = value ?? string.Empty;
        }

        /// <summary>清洗用户输入或文件选择器给的目录（不落盘，只算最终值）。</summary>
        public static string NormalizeMinecraftFolder(string? folder)
        {
            var value = (folder ?? string.Empty).Trim().Trim('"', '\'');

            // 资源管理器"复制路径"带引号，Linux 上有人贴 file:// URI：都还原成裸路径
            if (value.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                try { value = new Uri(value).LocalPath; }
                catch { /* 不是合法 URI 就按原样处理 */ }
            }

            if (value.Length == 0)
                return DefaultMinecraftFolder;

            try
            {
                value = Path.GetFullPath(value);
            }
            catch
            {
                return DefaultMinecraftFolder;
            }

            value = value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (value.Length == 0)
                value = Path.GetPathRoot(Path.GetFullPath(DefaultMinecraftFolder)) ?? DefaultMinecraftFolder;

            // 选了上级游戏目录（D://Games 里还有 D://Games//.minecraft）：按 .minecraft 那层算
            try
            {
                var nested = Path.Combine(value, ".minecraft");
                if (Directory.Exists(nested)
                    && !Directory.Exists(Path.Combine(value, "versions"))
                    && !File.Exists(Path.Combine(value, "launcher_profiles.json")))
                {
                    value = nested;
                }
            }
            catch
            {
                // 权限之类的问题就按用户给的原路径来
            }

            return value;
        }

        /// <summary>默认的 .minecraft 目录（相对路径，作为配置的初始值以保持可移植）。</summary>
        private const string DefaultMinecraftFolder = "./.minecraft";

        public static void Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    // 有些编辑器 / 脚本会写入 UTF-8 BOM，JsonSerializer 不接受，这里显式去掉
                    var json = File.ReadAllText(ConfigPath).TrimStart('\uFEFF');
                    Current = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();

                    // 老配置没有「下载源策略」这个字段：按原来的镜像开关推断，
                    // 否则关过镜像的人升级后会被默默改回镜像优先。
                    if (!json.Contains("\"DownloadSourceMode\"", StringComparison.Ordinal))
                        Current.DownloadSourceMode = Current.UseBmclMirror ? "Auto" : "Official";
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "配置文件解析失败，已回退到默认设置：{Path}", ConfigPath);
                Current = new AppSettings();
            }

            MainWindowViewModel.MainModel.MinecraftFolder = Current.MinecraftFolder;
            MainWindowViewModel.MainModel.JavaPath = string.IsNullOrEmpty(Current.JavaPath) ? null : Current.JavaPath;
            MainWindowViewModel.MainModel.IsMicrosoftAccount = Current.IsMicrosoftAccount;

            // 内置固定会合地址不在界面展示；旧版本把默认地址写进了配置，这里把所有内置/历史地址归一化为空（走内置）
            var savedServer = Current.P2pSignalingServer?.Trim() ?? string.Empty;
            if (savedServer.Length == 0
                || savedServer.StartsWith("vibrancylink.", StringComparison.OrdinalIgnoreCase)
                || savedServer.Contains("://vibrancylink.", StringComparison.OrdinalIgnoreCase)
                || string.Equals(savedServer, VibrancyLinkService.DefaultSignalingServer, StringComparison.OrdinalIgnoreCase))
            {
                Current.P2pSignalingServer = string.Empty;
            }

            // 旧配置的「下载线程数」拆成「并发文件数 + 分块数」（1.0.9.8）
            MigrateLegacyDownloadSettings();
        }

        /// <summary>
        /// 把 1.0.9.7 及更早的单一「下载线程数」拆成两个独立设置。
        ///
        /// <para>
        /// 旧值同时被「批量下载的文件并发」和「单文件分块数」两个地方使用，
        /// 语义本身是矛盾的（10 线程既当 10 个文件并发、又被 clamp 成 8 块）。
        /// 迁移时两个新字段都先沿用旧值，至少不会让升级后的下载速度突然变慢，
        /// 用户随后可以在设置页分别调。
        /// </para>
        ///
        /// <para>
        /// 用「旧字段 &gt; 0」作为「尚未迁移」的标记，迁移后置 0 ——
        /// JSON 里留着 0，下次启动不会重复迁移。
        /// </para>
        /// </summary>
        private static void MigrateLegacyDownloadSettings()
        {
            var legacy = Current.DownloadThreads;
            if (legacy <= 0)
                return;

            Current.DownloadConcurrency = Math.Clamp(legacy, 1, 32);
            Current.DownloadChunkCount = Math.Clamp(legacy, 1, 64);
            Current.DownloadThreads = 0;

            Serilog.Log.Information(
                "下载设置已迁移：旧「线程数 {Legacy}」→ 并发文件数 {Concurrency} + 单文件分块数 {Chunks}",
                legacy, Current.DownloadConcurrency, Current.DownloadChunkCount);

            Save();
        }

        public static void Save()
        {
            lock (ConfigLock)
            {
                try
                {
                    Current.MinecraftFolder = MainWindowViewModel.MainModel.MinecraftFolder ?? "./.minecraft";
                    Current.JavaPath = MainWindowViewModel.MainModel.JavaPath ?? string.Empty;
                    Current.IsMicrosoftAccount = MainWindowViewModel.MainModel.IsMicrosoftAccount;

                    // 新旧两个镜像字段保持同步：UseBmclMirror 仍被下载链路直接读取，
                    // 口径统一由 DownloadSourceMode 决定，避免两处各说各话。
                    Current.UseBmclMirror = DownloadSourceMode != "Official";

                    // 先写临时文件再原子替换：写到一半被打断也不会留下半截 JSON
                    var json = JsonSerializer.Serialize(Current, JsonOptions);
                    var tempPath = ConfigPath + ".tmp";
                    File.WriteAllText(tempPath, json);
                    File.Move(tempPath, ConfigPath, overwrite: true);
                }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "配置保存失败：{Path}", ConfigPath);
                }
            }
        }

        // ===== 游玩时长 =====

        /// <summary>把一次游戏会话的时长累加进总游玩时长并落盘。</summary>
        public static void AddPlayTime(TimeSpan duration)
        {
            var seconds = (long)Math.Round(duration.TotalSeconds);
            if (seconds <= 0)
                return;

            Current.PlayTimeSeconds = Math.Max(0, Current.PlayTimeSeconds) + seconds;
            Save();
        }

        // ===== 启动页布局 =====

        /// <summary>
        /// 取启动页中间卡片的布局（布局页与启动页共用一份）。
        /// 旧版 <see cref="AppSettings.HomeCustomCards"/> 只记勾选顺序，首次读取时按 3 列网格迁成坐标并清空旧列表；
        /// 顺带剔掉下架 id、重复项并把越界坐标夹回画布内，手改配置文件也不会画出画布外。
        /// </summary>
        public static List<HomeCardSlot> EnsureHomeLayout()
        {
            var settings = Current;
            settings.HomeLayout ??= new List<HomeCardSlot>();

            if (settings.HomeLayout.Count == 0 && settings.HomeCustomCards is { Count: > 0 })
            {
                var migrated = new HashSet<string>(StringComparer.Ordinal);
                var index = 0;
                foreach (var id in settings.HomeCustomCards)
                {
                    if (string.IsNullOrEmpty(id) || !migrated.Add(id) || HomeCardCatalog.Find(id) is null)
                        continue;

                    settings.HomeLayout.Add(new HomeCardSlot
                    {
                        Id = id,
                        X = (index % 3) * HomeCardLayout.GridColumnRatioStep,
                        Y = (index / 3) * HomeCardLayout.RowStep
                    });
                    index++;
                }

                settings.HomeCustomCards = new List<string>();
                if (settings.HomeLayout.Count > 0)
                    Save();
            }

            var clean = new List<HomeCardSlot>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var slot in settings.HomeLayout)
            {
                if (slot is null || string.IsNullOrEmpty(slot.Id) || !seen.Add(slot.Id)
                    || HomeCardCatalog.Find(slot.Id) is null)
                {
                    continue;
                }

                slot.X = Math.Clamp(double.IsFinite(slot.X) ? slot.X : 0, 0, 1);
                slot.Y = Math.Clamp(double.IsFinite(slot.Y) ? slot.Y : 0, 0, HomeCardLayout.MaxY);
                clean.Add(slot);
            }

            if (clean.Count != settings.HomeLayout.Count)
                settings.HomeLayout = clean;

            return settings.HomeLayout;
        }

        // ===== 账户保存（直接使用 MinecraftLaunch 类型） =====

        public static void SaveMicrosoftAccount(MicrosoftAccount account)
        {
            var existing = Current.MicrosoftAccounts.FirstOrDefault(a => a.Uuid == account.Uuid);
            if (existing != null)
                Current.MicrosoftAccounts.Remove(existing);
            Current.MicrosoftAccounts.Add(account);
            Save();
        }

        public static void SaveYggdrasilAccount(YggdrasilAccount account)
        {
            var existing = Current.YggdrasilAccounts.FirstOrDefault(a => a.Uuid == account.Uuid);
            if (existing != null)
                Current.YggdrasilAccounts.Remove(existing);
            Current.YggdrasilAccounts.Add(account);
            Save();
        }

        public static void SaveOfflineAccount(OfflineAccount account)
        {
            var existing = Current.OfflineAccounts.FirstOrDefault(a => a.Name == account.Name);
            if (existing != null)
                Current.OfflineAccounts.Remove(existing);
            Current.OfflineAccounts.Add(account);
            Save();
        }

        public static void SetSelectedAccount(string uuid)
        {
            Current.SelectedAccountUuid = uuid ?? string.Empty;
            Save();
        }

        public static void RemoveMicrosoftAccount(Guid uuid)
        {
            var existing = Current.MicrosoftAccounts.FirstOrDefault(a => a.Uuid == uuid);
            if (existing != null)
                Current.MicrosoftAccounts.Remove(existing);
            Save();
        }

        public static void RemoveYggdrasilAccount(Guid uuid)
        {
            var existing = Current.YggdrasilAccounts.FirstOrDefault(a => a.Uuid == uuid);
            if (existing != null)
                Current.YggdrasilAccounts.Remove(existing);
            Save();
        }

        public static void RemoveOfflineAccount(string name)
        {
            var existing = Current.OfflineAccounts.FirstOrDefault(a => a.Name == name);
            if (existing != null)
                Current.OfflineAccounts.Remove(existing);
            Save();
        }

        /// <summary>根据账户类型自动删除。</summary>
        public static void RemoveAccount(Account account)
        {
            switch (account)
            {
                case MicrosoftAccount ms:
                    RemoveMicrosoftAccount(ms.Uuid);
                    break;
                case YggdrasilAccount yg:
                    RemoveYggdrasilAccount(yg.Uuid);
                    break;
                case OfflineAccount off:
                    RemoveOfflineAccount(off.Name);
                    break;
            }
        }

        // ===== 下载（下载源 / 重试次数） =====

        /// <summary>
        /// 取「同时下载的文件数」，并夹到 [1, <paramref name="max"/>]。
        ///
        /// <para>
        /// 各下载路径对并发的容忍度不同：原版依赖清单动辄几百个文件，可以放到 16；
        /// Fabric / Forge 的库只有十几个，实测并发 10 路打 BMCLAPI 会立刻 403，
        /// 所以那些地方调用时传更小的 <paramref name="max"/>。
        /// </para>
        /// </summary>
        /// <param name="max">该路径允许的上限。</param>
        public static int ResolveDownloadConcurrency(int max = 32)
        {
            var value = Current.DownloadConcurrency;
            if (value <= 0)
                value = 6;

            return Math.Clamp(value, 1, Math.Max(1, max));
        }

        /// <summary>
        /// 把下载相关设置应用到 MinecraftLaunch。
        ///
        /// 实测 <c>InitializeHelper.Initialize</c> 内部只是把参数写进 <c>DownloadManager</c> 的静态属性，
        /// 可反复调用且立即生效（镜像开关会立刻影响 <c>DownloadManager.BmclApi.TryFindUrl</c> 的改写结果），
        /// 所以设置页改完直接调一次即可，无需重启。
        ///
        /// 注意 BMCLAPI 的改写范围：launchermeta / piston-meta / libraries / resources / launcher.mojang.com
        /// 会被换成 bmclapi2.bangbang93.com，但 <c>piston-data.mojang.com</c> 不在其覆盖内
        /// （部分版本的 client.jar 仍走官方源）。
        ///
        /// 注意这里管不到本工程自己的下载器（<c>Services/Download/</c>）——
        /// 那条链路在每次下载时实时读 <see cref="AppSettings.DownloadConcurrency"/> 与
        /// <see cref="AppSettings.DownloadChunkCount"/>，不需要重新 Initialize。
        /// </summary>
        /// <summary>下载源策略的规范值：Auto / Mirror / Official / Custom。</summary>
        public static string DownloadSourceMode =>
            Current.DownloadSourceMode is "Auto" or "Mirror" or "Official" or "Custom"
                ? Current.DownloadSourceMode
                : "Auto";

        public static void ApplyDownloadSettings()
        {
            try
            {
                MinecraftLaunch.InitializeHelper.Initialize(settings =>
                {
                    settings.MaxThread = 256;
                    settings.MaxFragment = 128;
                    settings.MaxRetryCount = Math.Clamp(Current.DownloadRetryCount, 0, 10);
                    // 「固定官方源」才真的关掉镜像改写；自动 / 固定镜像都允许走镜像
                    settings.IsEnableMirror = DownloadSourceMode != "Official";
                    settings.IsEnableFragment = false;
                });

                Serilog.Log.Information("下载设置：下载源={Source} 重试={Retry} 次 限速={Limit}",
                    DownloadSourceMode switch
                    {
                        "Mirror" => "固定镜像",
                        "Official" => "官方优先",
                        _ => "自动测速"
                    },
                    Current.DownloadRetryCount,
                    Current.DownloadSpeedLimitKb > 0 ? $"{Current.DownloadSpeedLimitKb} KB/s" : "不限");
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "应用下载设置失败");
            }
        }

        // ===== 主题 / 主题色 / 背景图 =====

        /// <summary>默认主题色，配置缺失或解析失败时回退到它。</summary>
        public static readonly Color DefaultAccentColor = Color.FromRgb(0x00, 0x78, 0xD4);

        /// <summary>是否「跟随系统」明暗。</summary>
        public static bool FollowSystemTheme =>
            Current.Theme.Equals("System", StringComparison.OrdinalIgnoreCase)
            || Current.Theme.Equals("FollowSystem", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 系统当前的明暗。Windows 读注册表的 AppsUseLightTheme；
        /// 其它平台读不到就按亮色处理（框架默认亮色）。
        /// </summary>
        public static bool SystemIsDark
        {
            get
            {
                if (!OperatingSystem.IsWindows())
                    return false;

                try
                {
                    using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                        @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                    return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
                }
                catch
                {
                    return false;
                }
            }
        }

        public static bool IsDarkTheme =>
            FollowSystemTheme
                ? SystemIsDark
                : Current.Theme.Equals("Dark", StringComparison.OrdinalIgnoreCase);

        /// <summary>一次性应用「明暗主题 + 主题色 + 字体 + 动效」，启动时调用。</summary>
        public static void ApplyAppearance()
        {
            ApplyTheme();
            ApplyPerformanceMode();
            ApplyTypography();
            ApplyMotion();
            ApplyBackground();
        }

        /// <summary>性能模式：自绘界面没有 GPU 后端可切，这里只记录状态供各处参考。</summary>
        public static void ApplyPerformanceMode()
        {
            Serilog.Log.Information("性能模式：{State}", Current.PerformanceMode ? "已开启" : "已关闭");
        }

        /// <summary>字体缩放的合法区间，和设置页滑块保持一致。</summary>
        public const double MinFontScale = 0.8;
        public const double MaxFontScale = 1.5;

        /// <summary>应用字体。空表示跟随系统；显式族名不存在时框架会回退到内置中文字体。</summary>
        public static void ApplyTypography()
        {
            var family = string.IsNullOrWhiteSpace(Current.FontFamily) ? null : Current.FontFamily;
            Fonts.SetOverrideFamily(family);
            Serilog.Log.Information("字体已应用：{Family}", family ?? "系统默认");
        }

        // ===== 动效 =====

        /// <summary>动画档位取值：Full / Reduced / Off。</summary>
        public static string AnimationLevel =>
            NormalizeAnimationLevel(Current.AnimationLevel);

        /// <summary>页面切换方式：Slide / Fade / None。</summary>
        public static string PageTransitionMode
        {
            get
            {
                var value = Current.PageTransition;
                return value is "Slide" or "Fade" or "None" ? value : "Slide";
            }
        }

        /// <summary>动画速度倍率（0.5~2），1 为基准；时长要除以它。</summary>
        public static double AnimationSpeed =>
            Math.Clamp(Current.AnimationSpeed <= 0 ? 1 : Current.AnimationSpeed, 0.5, 2.0);

        private static string NormalizeAnimationLevel(string? value) =>
            value is "Full" or "Reduced" or "Off" ? value : "Full";

        /// <summary>动效设置：性能模式开着时一律按 Off 处理。</summary>
        public static void ApplyMotion()
        {
            var level = Current.PerformanceMode ? "Off" : AnimationLevel;
            Motions.Level = level;
            Motions.Speed = AnimationSpeed;
            Motions.PageTransition = PageTransitionMode;

            // 同步到框架层总开关：自绘控件（按下回缩、列表逐项落定、页面转场、壁纸呼吸）都读它
            Vibrant.UI.Motion.AnimationEnabled = level != "Off";
            Vibrant.UI.Motion.MovementEnabled = level == "Full";
            Vibrant.UI.Motion.SpeedFactor = AnimationSpeed;

            Serilog.Log.Information("动效设置：档位 {Level}，页面切换 {Transition}，速度 {Speed}x",
                level, PageTransitionMode, AnimationSpeed);
        }

        /// <summary>高对比度：自绘主题暂不提供独立色板，保留开关但只记录。</summary>
        public static void ApplyHighContrast()
        {
            if (Current.HighContrast)
                Serilog.Log.Information("高对比度：已开启（当前主题不含独立高对比色板）");
        }

        // ===== 重置配置 =====

        /// <summary>
        /// 把设置恢复为出厂值。
        ///
        /// <para>
        /// <b>保留</b>账户（凭证）、当前选中的账户、游戏目录、Java 路径与 Java 安装目录 ——
        /// 这些是「用户积累下来的资产」，重置配置的意图是「界面和参数乱了想回到默认」。
        /// </para>
        /// </summary>
        public static void ResetToDefaults()
        {
            var keep = new AppSettings
            {
                MicrosoftAccounts = Current.MicrosoftAccounts,
                YggdrasilAccounts = Current.YggdrasilAccounts,
                OfflineAccounts = Current.OfflineAccounts,
                SelectedAccountUuid = Current.SelectedAccountUuid,
                IsMicrosoftAccount = Current.IsMicrosoftAccount,
                MinecraftFolder = Current.MinecraftFolder,
                JavaPath = Current.JavaPath,
                JavaRuntimeRoot = Current.JavaRuntimeRoot,

                // 密钥不属于「界面偏好」，恢复默认不该把它们清掉 ——
                // 清掉联机密钥等于把房间拆了。
                EasyTierNetworkKey = Current.EasyTierNetworkKey,

                IsFirstRun = Current.IsFirstRun,
                PerformanceModeAsked = Current.PerformanceModeAsked,
            };

            Current = keep;
            Save();

            ApplyAll();

            Serilog.Log.Information("设置已重置为默认值（账户、游戏目录与 Java 设置已保留）");
        }

        /// <summary>把「当前配置」整体重新刷到界面层。</summary>
        public static void ApplyAll()
        {
            ApplyTheme();
            ApplyPerformanceMode();
            ApplyTypography();
            ApplyMotion();
            ApplyHighContrast();
            ApplyDownloadSettings();
            ApplyBackground();
        }

        /// <summary>
        /// 每个分区「本区恢复默认」管到哪些字段。白名单而不是按前缀猜。
        /// </summary>
        private static readonly Dictionary<string, string[]> SectionFields = new(StringComparer.OrdinalIgnoreCase)
        {
            ["general"] = new[]
            {
                nameof(AppSettings.ShowHomeGreeting), nameof(AppSettings.ShowHomeLaunchCard),
                nameof(AppSettings.ShowHomeRecent), nameof(AppSettings.ShowHomeInstanceOverview),
                nameof(AppSettings.ShowHomeShortcuts), nameof(AppSettings.MinimizeToTray),
                nameof(AppSettings.UpdateIncludePrerelease), nameof(AppSettings.AutoLoginLastAccount),
                nameof(AppSettings.AfterLaunchAction)
            },
            ["game"] = new[]
            {
                nameof(AppSettings.MaxMemoryMb), nameof(AppSettings.MinMemoryMb),
                nameof(AppSettings.MemoryAutoRecommend), nameof(AppSettings.JvmArgs),
                nameof(AppSettings.VersionIsolation), nameof(AppSettings.DisableIpv6),
                nameof(AppSettings.GcMode), nameof(AppSettings.WindowWidth),
                nameof(AppSettings.WindowHeight), nameof(AppSettings.StartFullscreen),
                nameof(AppSettings.UseCustomGameArgs), nameof(AppSettings.GameArgs),
                nameof(AppSettings.AutoBackupSaves), nameof(AppSettings.SaveBackupKeepCount)
            },
            ["appearance"] = new[]
            {
                nameof(AppSettings.Theme),
                nameof(AppSettings.AccentColor),
                nameof(AppSettings.AccentColorEnd), nameof(AppSettings.UseAccentGradient),
                nameof(AppSettings.AccentFollowsWallpaper),
                nameof(AppSettings.BackgroundMode), nameof(AppSettings.BackgroundColor),
                nameof(AppSettings.BackgroundImageOpacity), nameof(AppSettings.BackgroundBlur),
                nameof(AppSettings.BackgroundVignette), nameof(AppSettings.BackgroundAnimated),
                nameof(AppSettings.DynamicWallpaperId),
                nameof(AppSettings.AnimationLevel), nameof(AppSettings.PageTransition),
                nameof(AppSettings.AnimationSpeed), nameof(AppSettings.FontScale),
                nameof(AppSettings.HighContrast)
            },
            ["network"] = new[]
            {
                nameof(AppSettings.DownloadSourceMode), nameof(AppSettings.CustomDownloadSources),
                nameof(AppSettings.DownloadSpeedLimitKb),
                nameof(AppSettings.DownloadTimeoutSeconds), nameof(AppSettings.UseBmclMirror),
                nameof(AppSettings.DownloadConcurrency), nameof(AppSettings.DownloadChunkCount),
                nameof(AppSettings.DownloadRetryCount), nameof(AppSettings.EasyTierRelayServer),
                nameof(AppSettings.EasyTierTerracottaCompat),
                nameof(AppSettings.KeepMultiplayerAlive)
            },
            ["advanced"] = new[]
            {
                nameof(AppSettings.LogLevel), nameof(AppSettings.LogRetentionDays),
                nameof(AppSettings.LogToDebugOutput), nameof(AppSettings.CrashReportAutoUpload)
            }
        };

        /// <summary>这个分区有没有可重置的项（「关于」页没有，界面上就不给按钮）。</summary>
        public static bool HasSectionDefaults(string section) => SectionFields.ContainsKey(section);

        /// <summary>只把某一个分区管辖的设置恢复默认，返回实际改动了几项。</summary>
        public static int ResetSection(string section)
        {
            if (!SectionFields.TryGetValue(section, out var names))
                return 0;

            var defaults = new AppSettings();
            var type = typeof(AppSettings);
            var changed = 0;

            foreach (var name in names)
            {
                var property = type.GetProperty(name);
                if (property is null || !property.CanWrite)
                    continue;

                var current = property.GetValue(Current);
                var fallback = property.GetValue(defaults);

                if (Equals(current, fallback))
                    continue;

                property.SetValue(Current, fallback);
                changed++;
            }

            Save();

            if (changed > 0)
            {
                ApplyAll();
                Serilog.Log.Information("设置分区「{Section}」已恢复默认，改动 {Count} 项", section, changed);
            }

            return changed;
        }

        /// <summary>
        /// 刷新主题：明暗与强调色都落到 <see cref="Vibrant.UI.Theme.Current"/>。
        /// 切换明暗、切换主题色都走这里。
        /// </summary>
        public static void ApplyTheme()
        {
            var baseTheme = IsDarkTheme ? Theme.Dark : Theme.Light;
            Theme.Current = baseTheme.WithAccent(ResolvePrimary());

            Serilog.Log.Information("主题已应用：{Variant}（强调色 {Primary}）",
                IsDarkTheme ? "Dark" : "Light", ResolvePrimary());
        }

        /// <summary>主题色 / 渐变发生变化时的统一入口。</summary>
        public static void ApplyAccentChange() => ApplyTheme();

        /// <summary>按当前配置刷新强调色。</summary>
        public static void ApplyAccent() => ApplyTheme();

        /// <summary>主色。只来自用户在「设置 → 外观」里挑的颜色。</summary>
        public static Color ResolvePrimary() =>
            TryParseColor(Current.AccentColor, out var parsed) ? parsed : DefaultAccentColor;

        private static Color ResolveEnd() => ResolvePrimary();

        /// <summary>兼容旧调用点的签名：明暗由设置决定，参数不再使用。</summary>
        public static void ApplyAccentCore(Color primary, Color end, bool gradient, bool isDark) => ApplyTheme();

        /// <summary>把当前背景配置广播给主窗口。</summary>
        public static void ApplyBackground()
        {
            var mode = Current.BackgroundMode;
            if (mode is not ("None" or "Color" or "Image" or "Dynamic"))
                mode = "Image";

            WeakReferenceMessenger.Default.Send(new BackgroundChangedMessage(
                ImagePath: string.IsNullOrWhiteSpace(Current.BackgroundImagePath) ? null : Current.BackgroundImagePath,
                Opacity: Math.Clamp(Current.BackgroundImageOpacity, 0.05, 1),
                Mode: mode,
                ColorHex: Current.BackgroundColor,
                Blur: Math.Clamp(Current.BackgroundBlur, 0, 1),
                Vignette: Math.Clamp(Current.BackgroundVignette, 0, 1),
                Animated: Current.BackgroundAnimated,
                DynamicId: mode == "Dynamic" ? DynamicArt.Resolve(Current.DynamicWallpaperId) : null));

            // 换了壁纸 / 切了背景类型，主题色跟着壁纸重新识别一次（手动模式不受影响）
            ApplyWallpaperAccent();
        }

        /// <summary>当前壁纸的来源标识（取色用）；没有壁纸（无 / 纯色）返回 null。</summary>
        public static string? WallpaperAccentSource()
        {
            switch (Current.BackgroundMode)
            {
                case "Image":
                    // 路径为空时主窗口会用默认内置壁纸，这里保持同一份判定
                    return string.IsNullOrWhiteSpace(Current.BackgroundImagePath)
                        ? "/Assets/bg1.jpg"
                        : Current.BackgroundImagePath;
                case "Dynamic":
                    return "dynamic:" + DynamicArt.Resolve(Current.DynamicWallpaperId);
                default:
                    return null;
            }
        }

        /// <summary>
        /// 壁纸识别主题色：开了「跟随壁纸」、当前背景是图片或动态壁纸时，
        /// 从壁纸里认出主色并应用到强调色。取不到颜色就保持原样。
        /// </summary>
        public static void ApplyWallpaperAccent(bool force = false)
        {
            if (!Current.AccentFollowsWallpaper)
                return;

            var source = WallpaperAccentSource();
            if (source is null)
                return;

            var color = WallpaperTheme.Extract(source);
            if (color is not { } accent)
                return;

            var hex = ColorToString(accent);
            if (!force && string.Equals(Current.AccentColor, hex, StringComparison.OrdinalIgnoreCase))
                return;

            Current.AccentColor = hex;
            Current.AccentColorEnd = hex;
            ApplyTheme();
            Save();

            Serilog.Log.Information("壁纸主题色已识别：{Hex}（{Source}）", hex, source);
        }

        public static bool TryParseColor(string value, out Color color)
        {
            color = new Color(0, 0, 0, 0);
            if (string.IsNullOrWhiteSpace(value))
                return false;

            var text = value.StartsWith("#") ? value : "#" + value;

            try
            {
                color = Color.Parse(text);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string ColorToString(Color color) =>
            $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
    }
}
