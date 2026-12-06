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

        public static bool Navigate(string pageKey) => Navigator?.Invoke(pageKey) ?? false;

        public static bool GoBack() => Backer?.Invoke() ?? false;

        public static bool CanGoBack => Backer is not null;
    }
}
