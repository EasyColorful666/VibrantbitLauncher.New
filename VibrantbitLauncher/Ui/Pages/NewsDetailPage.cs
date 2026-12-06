using VibrantbitLauncher.Helpers;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 启动器新闻详情。列表页在启动页之外的地方，这里只负责把一条新闻读完整。
/// </summary>
public sealed class NewsDetailPage : ShellPage
{
    private TextBlock _title = null!;
    private TextBlock _meta = null!;
    private TextBlock _body = null!;

    public string? Title { get; set; }

    public string? Meta { get; set; }

    public string? Body { get; set; }

    public NewsDetailPage()
    {
        Load("Ui.Pages.NewsDetailPage.xaml");

        _title = Find<TextBlock>("newsTitle");
        _meta = Find<TextBlock>("newsMeta");
        _body = Find<TextBlock>("newsBody");
    }

    public override void OnShown()
    {
        _title.Text = string.IsNullOrWhiteSpace(Title) ? "新闻" : Title!;
        _meta.Text = Meta ?? string.Empty;
        _body.Text = Body ?? string.Empty;
    }
}
