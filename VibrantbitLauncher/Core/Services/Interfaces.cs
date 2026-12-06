namespace VibrantbitLauncher.Services
{
    /// <summary>
    /// 应用级对话框服务：由外壳的浮层实现，页面通过它弹确认框、提示框。
    /// </summary>
    public interface IDialogService
    {
        /// <summary>显示一个信息提示框。</summary>
        Task ShowInfoAsync(string title, string message);

        /// <summary>显示一个错误提示框。</summary>
        Task ShowErrorAsync(string title, string message);

        /// <summary>显示「确认 / 取消」，返回用户是否点了确认。</summary>
        Task<bool> ConfirmAsync(string title, string message, string confirmText = "确定", string cancelText = "取消");

        /// <summary>显示一个自定义内容对话框，返回主按钮点击结果。</summary>
        Task<bool> ShowContentAsync(string title, Element content, string primaryText = "确定", string? closeText = "取消");
    }

    /// <summary>
    /// 通知服务：右下角轻提示。
    /// </summary>
    public interface INotificationService
    {
        void Show(string message, string? title = null, NotificationSeverity severity = NotificationSeverity.Informational);

        void Success(string message, string? title = null);

        void Warning(string message, string? title = null);

        void Error(string message, string? title = null);
    }

    public enum NotificationSeverity
    {
        Informational,
        Success,
        Warning,
        Error
    }

    /// <summary>文件选择服务。</summary>
    public interface IFilePickerService
    {
        /// <summary>选择单个文件，返回路径；取消返回 null。</summary>
        Task<string?> PickFileAsync(string title, params string[] extensions);

        /// <summary>选择多个文件，返回路径列表；取消或未选返回空列表。</summary>
        Task<List<string>> PickFilesAsync(string title, params string[] extensions);

        /// <summary>选择保存位置，返回路径；取消返回 null。</summary>
        Task<string?> PickSaveFileAsync(string title, string suggestedName, params string[] extensions);

        /// <summary>选择文件夹，返回路径；取消返回 null。</summary>
        Task<string?> PickFolderAsync(string title);
    }
}
