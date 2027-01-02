namespace VibrantbitLauncher.Services
{
    /// <summary>
    /// 全局导航入口。业务层想「跳到某个页面」时只认页面 key，
    /// 具体怎么切由外壳实现。
    /// </summary>
    public static class AppNavigation
    {
        /// <summary>由外壳注入：按 key 切页，返回是否成功。</summary>
        public static Func<string, bool>? Navigator { get; set; }

        /// <summary>由外壳注入：回上一页（返回栈由外壳维护）。</summary>
        public static Func<bool>? Backer { get; set; }

        /// <summary>
        /// 下一次进下载中心时预选哪个分类
        /// （0 主页 / 1 原版 Minecraft / 2 模组 / 3 整合包 / 4 数据包 / 5 资源包 / 6 光影 / 7 Java）。
        ///
        /// <para>
        /// 启动页的三张卡是「直达某个分类」，不是「进下载中心首页」。以前点「装整合包」
        /// 直接导航到 <c>download</c> —— 那是嵌在下载中心里的子页，脱了壳就没有页头和分类栏，
        /// 所以出来的是版本列表而不是整合包搜索。这里只传递意图，读完即清，
        /// 免得下次进下载中心还停在上次那一档。
        /// </para>
        /// </summary>
        public static int? PendingDownloadCategory { get; set; }

        public static bool Navigate(string pageKey) => Navigator?.Invoke(pageKey) ?? false;

        /// <summary>进下载中心并预选分类。</summary>
        public static bool NavigateToDownload(int category)
        {
            PendingDownloadCategory = category;
            return Navigate("downloadHub");
        }

        public static bool GoBack() => Backer?.Invoke() ?? false;

        public static bool CanGoBack => Backer is not null;
    }
}
