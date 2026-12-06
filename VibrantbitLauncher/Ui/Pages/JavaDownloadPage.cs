using VibrantbitLauncher.Models;
using VibrantbitLauncher.Services;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// Java 运行环境：从 Adoptium 拉当前平台可用的 Temurin 列表，选一个装到指定目录。
///
/// <para>
/// Linux 上「安装」真的会走系统包管理器（会弹一次系统授权），
/// Windows / macOS 是下载压缩包再落盘 —— 按钮上的动词由数据模型自己给，不在这里硬编码。
/// </para>
/// </summary>
public sealed class JavaDownloadPage : ShellPage
{
    private ComboBox _majorBox = null!;
    private TextBlock _platformText = null!;
    private TextBox _pathBox = null!;
    private ListView _releaseList = null!;
    private ListView _installedList = null!;
    private TextBlock _emptyText = null!;
    private TextBlock _installedEmpty = null!;
    private Border _progressBar = null!;
    private TextBlock _progressText = null!;
    private ProgressBar _progress = null!;

    private bool _loading;
    private bool _busy;

    public JavaDownloadPage()
    {
        Load("Ui.Pages.JavaDownloadPage.xaml");

        _majorBox = Find<ComboBox>("majorBox");
        _platformText = Find<TextBlock>("platformText");
        _pathBox = Find<TextBox>("pathBox");
        _releaseList = Find<ListView>("releaseList");
        _installedList = Find<ListView>("installedList");
        _emptyText = Find<TextBlock>("emptyText");
        _installedEmpty = Find<TextBlock>("installedEmpty");
        _progressBar = Find<Border>("progressBar");
        _progressText = Find<TextBlock>("progressText");
        _progress = Find<ProgressBar>("progress");

        _majorBox.SelectionChanged += OnMajorChanged;
        _platformText.Text = JavaRuntimeService.PlatformText;
        _pathBox.Text = JavaRuntimeService.ResolveRuntimeRoot();
    }

    public override void OnShown() => _ = InitializeAsync();

    private async Task InitializeAsync()
    {
        if (_majorBox.Items.Count > 0)
        {
            RefreshInstalled();
            return;
        }

        try
        {
            var majors = await JavaRuntimeService.GetAvailableMajorsAsync();

            _majorBox.Items.Clear();
            foreach (var major in majors)
                _majorBox.Items.Add(major.ToString());

            // 默认停在最常见的 LTS 上；没列出来就用第一个。
            var preferred = majors.ToList().IndexOf(21) >= 0 ? 21 : majors.FirstOrDefault();
            _majorBox.SelectedIndex = majors.ToList().IndexOf(preferred);

            if (_majorBox.SelectedIndex < 0 && _majorBox.Items.Count > 0)
                _majorBox.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "获取 Java 主版本列表失败");
            _emptyText.Text = "没拿到版本列表：" + Helpers.FriendlyError.Describe(ex);
            _emptyText.IsVisible = true;
        }

        RefreshInstalled();
    }

    private void OnMajorChanged(int index)
    {
        if (index < 0 || index >= _majorBox.Items.Count)
            return;

        if (!int.TryParse(_majorBox.Items[index], out var major))
            return;

        _ = LoadReleasesAsync(major);
    }

    private async Task LoadReleasesAsync(int major)
    {
        if (_loading)
            return;

        _loading = true;
        _emptyText.IsVisible = true;
        _emptyText.Text = "正在获取版本列表…";

        try
        {
            var releases = await JavaRuntimeService.GetReleasesAsync(major);

            _releaseList.Items.Clear();
            foreach (var release in releases)
                _releaseList.Items.Add(release);

            _releaseList.Refresh();

            _emptyText.IsVisible = _releaseList.Items.Count == 0;
            _emptyText.Text = "这个主版本在当前离线包里没有可用条目";
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "获取 Java 版本列表失败");
            _emptyText.IsVisible = true;
            _emptyText.Text = "没拿到版本列表：" + Helpers.FriendlyError.Describe(ex);
        }
        finally
        {
            _loading = false;
        }
    }

    private void RefreshInstalled()
    {
        var root = JavaRuntimeService.ResolveRuntimeRoot();

        _installedList.Items.Clear();
        try
        {
            foreach (var java in JavaRuntimeService.ScanInstalled(root))
                _installedList.Items.Add(java);
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "扫描已安装 Java 失败");
        }

        _installedList.Refresh();
        _installedEmpty.IsVisible = _installedList.Items.Count == 0;
    }

    private void OnReload() => _ = LoadReleasesAsync(int.Parse(_majorBox.Items[_majorBox.SelectedIndex]));

    private async void OnBrowse()
    {
        if (AppServices.FilePicker is not { } picker)
            return;

        var folder = await picker.PickFolderAsync("选择 Java 安装目录");
        if (!string.IsNullOrWhiteSpace(folder))
            _pathBox.Text = folder;
    }

    /// <summary>装一个版本：进度条在底部，装完把结果并进「已安装」。</summary>
    private async void OnDownload(Button sender)
    {
        if (_busy)
            return;

        if (sender.ResolveDataContext() is not JavaReleaseItem release)
            return;

        var target = string.IsNullOrWhiteSpace(_pathBox.Text)
            ? JavaRuntimeService.ResolveRuntimeRoot()
            : _pathBox.Text!;

        _busy = true;
        _progressBar.IsVisible = true;
        _progress.Value = 0;
        _progressText.Text = $"准备安装 Java {release.Major}…";

        try
        {
            var exe = await Task.Run(() => JavaRuntimeService.InstallAsync(
                release,
                target,
                (percent, text) => Ui.Post(() =>
                {
                    _progress.Value = Math.Clamp(percent, 0, 100);
                    _progressText.Text = text;
                })));

            _progressText.Text = $"已装好：{exe}";
            _progress.Value = 100;

            // 新装的 JDK 必须能被后续检测看到：丢掉进程内的扫描缓存
            Helpers.JavaHelper.InvalidateScanCache();

            RefreshInstalled();
            AppServices.Notifications?.Success($"Java {release.Major} 已就绪", "安装完成");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "安装 Java 失败");
            _progressText.Text = "安装失败：" + Helpers.FriendlyError.Describe(ex);
            AppServices.Notifications?.Error(Helpers.FriendlyError.Describe(ex), "安装失败");
        }
        finally
        {
            _busy = false;
        }
    }
}
