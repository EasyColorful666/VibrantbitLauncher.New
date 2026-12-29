namespace VibrantbitLauncher.Services
{
    /// <summary>
    /// 应用级服务的静态访问点。
    ///
    /// 页面 ViewModel 数量多、构造时机分散，若每个都注入对话框 / 通知服务，
    /// 构造函数签名会急剧膨胀。这里提供轻量的服务定位，供 ViewModel 直接取用；
    /// 服务实例在启动时装配。
    /// </summary>
    public static class AppServices
    {
        /// <summary>对话框服务（确认框 / 提示框）。</summary>
        public static IDialogService? Dialogs { get; set; }

        /// <summary>轻提示服务。</summary>
        public static INotificationService? Notifications { get; set; }

        /// <summary>文件 / 文件夹选择服务。</summary>
        public static IFilePickerService? FilePicker { get; set; }

        /// <summary>依赖注入容器（用于按类型解析页面实例）。</summary>
        public static IServiceProvider? Provider { get; set; }

        /// <summary>联机内核（DI 单例）。</summary>
        public static EasyTierService? EasyTier { get; set; }

        /// <summary>「现在哪个实例在跑」的记账处。</summary>
        public static GameSessionService? GameSession { get; set; }

        /// <summary>房间自动上架（DI 单例）。</summary>
        public static LanRoomBridge? LanRoom { get; set; }

        /// <summary>VibrancyLink P2P 直连联机（DI 单例）。</summary>
        public static VibrancyLinkService? VibrancyLink { get; set; }

        /// <summary>语音聊天「语音码直连」模式（DI 单例，与游戏联机房分离）。</summary>
        public static VoiceLinkService? VoiceLink { get; set; }

        /// <summary>EasyTier 虚拟网络语音（DI 单例，共享 VoiceLink 的音频会话）。</summary>
        public static EasyTierVoiceService? EasyTierVoice { get; set; }

        /// <summary>EasyTier 虚拟局域网文字聊天（DI 单例）。</summary>
        public static EasyTierChatService? EasyTierChat { get; set; }

        /// <summary>外壳：切页 / 打开内嵌浮层。</summary>
        public static Shell? Shell { get; set; }

        private static DownloadTaskService? _downloadTasks;

        /// <summary>下载任务清单（全局一份）。安装页、整合包安装、任务页都往这里记账。</summary>
        public static DownloadTaskService DownloadTasks => _downloadTasks ??= new DownloadTaskService();

        private static ViewModels.Pages.RunPageViewModel? _launch;

        /// <summary>
        /// 启动页 / 运行页共用的那一个实例列表模型。
        /// 原版是 DI 单例；这里同样只建一次 —— 启动页与版本管理读到的必须是同一份扫盘结果。
        /// </summary>
        public static ViewModels.Pages.RunPageViewModel Launch
            => _launch ??= new ViewModels.Pages.RunPageViewModel();
    }

    /// <summary>应用生命周期帮助方法。</summary>
    public static class AppLifetime
    {
        /// <summary>请求关闭应用。</summary>
        public static void Shutdown() => Application.Current?.Exit();
    }
}
