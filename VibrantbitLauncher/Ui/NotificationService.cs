namespace VibrantbitLauncher.Services;

/// <summary>
/// 轻提示：在窗口右下角堆叠 <see cref="InfoBar"/>，4 秒后自动收起。
/// </summary>
public sealed class NotificationService : INotificationService
{
    private readonly StackPanel _host;
    private readonly List<Entry> _entries = new();

    private sealed class Entry
    {
        public required InfoBar Bar { get; init; }
        public required Timer Timer { get; init; }
        public bool Closing { get; set; }
    }

    /// <summary>同时最多保留几条（超出时最旧的先走）。</summary>
    private const int MaxVisible = 4;

    public NotificationService(StackPanel host) => _host = host;

    public void Show(string message, string? title = null, NotificationSeverity severity = NotificationSeverity.Informational)
    {
        Ui.Post(() =>
        {
            var resolvedTitle = title ?? string.Empty;
            var key = $"{resolvedTitle}\u0001{message}\u0001{severity}";

            // 同一条提示重复到达时只把倒计时重新拉满，不再叠一条。
            var existing = _entries.Find(e => !e.Closing && e.Bar.Title == resolvedTitle && e.Bar.Message == message);
            if (existing is not null)
            {
                Restart(existing);
                return;
            }

            while (_entries.Count(e => !e.Closing) >= MaxVisible)
            {
                var oldest = _entries.FirstOrDefault(e => !e.Closing);
                if (oldest is null)
                    break;

                Dismiss(oldest);
            }

            var bar = new InfoBar(resolvedTitle, message, Map(severity))
            {
                Margin = new Thickness(0, 0, 0, 8),
                MinWidth = 280,
                MaxWidth = 420,
                HorizontalAlignment = HAlign.Right
            };

            bar.Closed += () =>
            {
                var entry = _entries.Find(e => ReferenceEquals(e.Bar, bar));
                if (entry is not null)
                    Dismiss(entry);
            };

            var timer = new Timer(_ => Dismiss(_entries.Find(e => ReferenceEquals(e.Bar, bar))!), null,
                TimeSpan.FromMilliseconds(4000), Timeout.InfiniteTimeSpan);

            _entries.Add(new Entry { Bar = bar, Timer = timer });
            _host.Add(bar);
            _host.InvalidateMeasure();
        });
    }

    public void Success(string message, string? title = null) => Show(message, title, NotificationSeverity.Success);

    public void Warning(string message, string? title = null) => Show(message, title, NotificationSeverity.Warning);

    public void Error(string message, string? title = null) => Show(message, title, NotificationSeverity.Error);

    private void Restart(Entry entry)
    {
        entry.Timer.Change(TimeSpan.FromMilliseconds(4000), Timeout.InfiniteTimeSpan);
    }

    private void Dismiss(Entry? entry)
    {
        if (entry is null || entry.Closing)
            return;

        entry.Closing = true;

        Ui.Post(() =>
        {
            entry.Timer.Dispose();
            _entries.Remove(entry);
            _host.Remove(entry.Bar);
            _host.InvalidateMeasure();
        });
    }

    private static InfoBarSeverity Map(NotificationSeverity severity) => severity switch
    {
        NotificationSeverity.Success => InfoBarSeverity.Success,
        NotificationSeverity.Warning => InfoBarSeverity.Warning,
        NotificationSeverity.Error => InfoBarSeverity.Error,
        _ => InfoBarSeverity.Info
    };
}
