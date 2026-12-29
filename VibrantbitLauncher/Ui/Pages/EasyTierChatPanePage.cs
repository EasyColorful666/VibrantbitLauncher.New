using System.ComponentModel;
using VibrantbitLauncher.ViewModels.Pages;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 联机聊天页里的「EasyTier 文字聊天」子页。
/// 消息列表按条增量渲染；状态、在线人数与输入框走绑定。
/// </summary>
public sealed class EasyTierChatPanePage : ShellPage
{
    private readonly EasyTierChatViewModel _vm;
    private readonly TextBox _nickBox;
    private readonly TextBox _inputBox;
    private readonly Border _statusDot;
    private readonly StackPanel _messageHost;
    private readonly ScrollViewer _messageScroll;

    /// <summary>已渲染到界面上的消息 ID（按顺序），用于只追加新消息。</summary>
    private readonly List<string> _renderedIds = new();

    /// <summary>正在回填控件：这时控件事件不该反写 ViewModel。</summary>
    private bool _syncing;

    public EasyTierChatPanePage()
    {
        _vm = new EasyTierChatViewModel(
            AppServices.EasyTierChat ?? throw new InvalidOperationException("EasyTier 聊天服务未就绪"),
            AppServices.EasyTier ?? throw new InvalidOperationException("联机内核服务未就绪"));

        Load("Ui.Pages.EasyTierChatPanePage.xaml", _vm);

        _nickBox = Find<TextBox>("nickBox");
        _inputBox = Find<TextBox>("inputBox");
        _statusDot = Find<Border>("statusDot");
        _messageHost = Find<StackPanel>("messageHost");
        _messageScroll = Find<ScrollViewer>("messageScroll");

        _nickBox.TextChanged += OnNickEdited;
        _inputBox.TextChanged += OnInputEdited;
        _vm.PropertyChanged += OnVmChanged;

        SyncAll();
    }

    public override void OnShown()
    {
        _vm.Attach();
        SyncAll();
    }

    public override void OnHidden() => _vm.Detach();

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e) => Ui.Post(SyncAll);

    private void SyncAll()
    {
        _syncing = true;
        try
        {
            SetText(_nickBox, _vm.Nickname);
            SetText(_inputBox, _vm.Draft);

            _statusDot.Background = _vm.StatusLevel switch
            {
                "Ready" => Theme.Current.Success,
                "Busy" => Theme.Current.Warning,
                "Danger" => Theme.Current.Danger,
                _ => Theme.Current.Hairline
            };
        }
        finally
        {
            _syncing = false;
        }

        SyncMessages();
    }

    private static void SetText(TextBox box, string? text)
    {
        text ??= string.Empty;
        if (!string.Equals(box.Text, text, StringComparison.Ordinal))
            box.Text = text;
    }

    private void SyncMessages()
    {
        var messages = _vm.Messages;

        // 前缀对不上（清空过 / 服务端裁掉了旧消息）就整列重建，否则只追加新来的几条
        var rebuild = _renderedIds.Count > messages.Count;
        if (!rebuild)
        {
            for (var i = 0; i < _renderedIds.Count; i++)
            {
                if (!string.Equals(_renderedIds[i], messages[i].Id, StringComparison.Ordinal))
                {
                    rebuild = true;
                    break;
                }
            }
        }

        if (rebuild)
        {
            _renderedIds.Clear();
            _messageHost.Clear();
        }

        var added = false;
        for (var i = _renderedIds.Count; i < messages.Count; i++)
        {
            AppendMessageRow(messages[i]);
            _renderedIds.Add(messages[i].Id);
            added = true;
        }

        if (added)
            _messageScroll.ScrollToEnd();
    }

    private void AppendMessageRow(EasyTierChatMessage message)
    {
        var theme = Theme.Current;

        var header = new TextBlock(message.HeaderText, 12) { Foreground = theme.TextTertiary };
        var body = new TextBlock(message.Text, 14)
        {
            Foreground = theme.TextPrimary,
            Wrap = TextWrap.Wrap
        };

        var content = new StackPanel { Spacing = 4 };
        content.Add(header);
        content.Add(body);

        var bubble = new Border(content, theme.RadiusM)
        {
            Padding = new Thickness(12, 8),
            MaxWidth = 520,
            HorizontalAlignment = message.IsSelf ? HAlign.Right : HAlign.Left,
            Background = message.IsSelf ? theme.Accent.Fade(0.14) : theme.Sunken
        };

        _messageHost.Add(bubble);
    }

    // ===== 输入回写 =====

    private void OnNickEdited(string text)
    {
        if (!_syncing)
            _vm.Nickname = text;
    }

    private void OnInputEdited(string text)
    {
        if (!_syncing)
            _vm.Draft = text;
    }

    // ===== 命令转发 =====

    private void OnSend() => _vm.SendCommand.Execute(null);
    private void OnClear() => _vm.ClearCommand.Execute(null);
}
