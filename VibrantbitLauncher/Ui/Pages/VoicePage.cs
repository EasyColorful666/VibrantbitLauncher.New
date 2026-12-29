namespace VibrantbitLauncher.Pages;

/// <summary>
/// 联机聊天父页：左侧子侧边栏在「P2P 语音」与「EasyTier 文字聊天」两页之间切换。
///
/// <para>
/// 和下载中心同一套结构：两个子页各持一个实例，切换只改 <c>IsVisible</c>，
/// 不卸载重建 —— 语音状态、聊天记录与滚动位置都不会丢。
/// </para>
/// </summary>
public sealed class VoicePage : ShellPage
{
    private static readonly (string Text, string Icon)[] Tabs =
    {
        ("P2P 语音", IconPaths.Mic),
        ("EasyTier 文字聊天", IconPaths.Chat)
    };

    private readonly List<NavItem> _items = new();
    private readonly List<ShellPage> _pages = new();

    private StackPanel _subNavHost = null!;
    private Border _host = null!;

    private int _current = -1;

    public VoicePage()
    {
        Load("Ui.Pages.VoicePage.xaml");

        _subNavHost = Find<StackPanel>("SubNavHost");
        _host = Find<Border>("Host");

        BuildTabs();
        Select(0);
    }

    public override void OnShown()
    {
        if (_current >= 0 && _current < _pages.Count)
            _pages[_current].OnShown();
    }

    public override void OnHidden()
    {
        if (_current >= 0 && _current < _pages.Count)
            _pages[_current].OnHidden();
    }

    private void BuildTabs()
    {
        for (var i = 0; i < Tabs.Length; i++)
        {
            var (text, icon) = Tabs[i];
            var index = i;

            var item = new NavItem(text) { IconData = icon, Height = 36 };
            item.Click += () => Select(index);

            _items.Add(item);
            _subNavHost.Add(item);
        }

        _pages.Add(new VoicePanePage());
        _pages.Add(new EasyTierChatPanePage());
    }

    private void Select(int index)
    {
        if (_current == index)
            return;

        if (_current >= 0 && _current < _pages.Count)
        {
            _pages[_current].OnHidden();
            _pages[_current].Root.IsVisible = false;
        }

        _current = index;

        for (var i = 0; i < _items.Count; i++)
        {
            _items[i].IsActive = i == index;
            _items[i].InvalidateRender();
        }

        var page = _pages[index];
        if (!ReferenceEquals(_host.Child, page.Root))
            _host.Child = page.Root;

        page.Root.IsVisible = true;
        page.OnShown();
    }
}
