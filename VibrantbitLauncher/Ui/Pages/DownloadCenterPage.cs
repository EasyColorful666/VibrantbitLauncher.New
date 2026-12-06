using System.Collections.Specialized;
using VibrantbitLauncher.Models;
using VibrantbitLauncher.Services;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 下载任务：安装与下载的统一进度清单。
///
/// <para>
/// 进行中的任务给「查看详情」，已结束的给「移除」——
/// 详情不能退回下载中心的通用分类列表，那只是"去哪儿下载"的导航，
/// 看不到这一次到底装到哪了。
/// </para>
/// </summary>
public sealed class DownloadCenterPage : ShellPage
{
    private readonly DownloadTaskService _tasks = AppServices.DownloadTasks;

    private ListView _list = null!;
    private TextBlock _emptyText = null!;

    public DownloadCenterPage()
    {
        Load("Ui.Pages.DownloadCenterPage.xaml");

        _list = Find<ListView>("taskList");
        _emptyText = Find<TextBlock>("emptyText");

        _tasks.Tasks.CollectionChanged += OnTasksChanged;
    }

    public override void OnShown() => Sync();

    public override void OnHidden() => _tasks.Tasks.CollectionChanged -= OnTasksChanged;

    private void OnTasksChanged(object? sender, NotifyCollectionChangedEventArgs e) => Sync();

    private void Sync()
    {
        _list.Items.Clear();
        foreach (var task in _tasks.Tasks)
            _list.Items.Add(task);

        _list.Refresh();
        _emptyText.IsVisible = _list.Items.Count == 0;
    }

    private void OnGoVersionDownload() => AppNavigation.Navigate("downloadHub");

    private void OnGoModDownload() => AppNavigation.Navigate("downloadHub");

    private void OnClearCompleted()
    {
        foreach (var task in _tasks.Tasks.Where(t => !t.IsActive).ToList())
            _tasks.RemoveTask(task);

        Sync();
    }

    private static DownloadTaskItem? Row(Button sender)
        => sender.ResolveDataContext() as DownloadTaskItem;

    /// <summary>
    /// 查看详情：
    /// 整合包安装打开进度浮层；游戏安装回到那个版本的安装页并带上版本号。
    /// </summary>
    private void OnViewDetail(Button sender)
    {
        if (Row(sender) is not { } task)
            return;

        if (task.IsModpack)
        {
            ModpackInstallCoordinator.ShowCurrentProgress();
            return;
        }

        if (task.TaskType == DownloadTaskType.GameInstall && !string.IsNullOrEmpty(task.TargetMcVersion))
        {
            AppNavigation.Navigate("install");
            CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default
                .Send<string, string>(task.TargetMcVersion!, "McVersion");
            return;
        }

        // 升级前创建的旧任务没记版本号：退化为回下载中心，别让按钮点了没反应。
        AppNavigation.Navigate("downloadHub");
    }

    private void OnRemove(Button sender)
    {
        if (Row(sender) is not { } task || task.IsActive)
            return;

        _tasks.RemoveTask(task);
        Sync();
    }
}
