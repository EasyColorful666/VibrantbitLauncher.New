namespace VibrantbitLauncher;

/// <summary>
/// 设备码登录提示框。微软 DeviceFlow 全程在后台跑，界面这边要做三件事：
/// 「把代码显示出来」+「用户能一键去浏览器」+「能取消」。
///
/// <para>
/// 打开浏览器这件事必须给按钮、并且自动帮用户跳一次：设备码是十几位的随机串，
/// 让用户自己抄到地址栏里，十有八九会看错一个字符，然后以为是登录功能坏了。
/// 代码同时放进剪贴板，浏览器里直接粘贴。
/// </para>
/// </summary>
public sealed class DeviceCodePrompt
{
    private readonly TaskCompletionSource<bool> _closed = new();
    private readonly TextBlock _code;
    private readonly TextBlock _hint;
    private Popup? _popup;
    private Button? _openButton;
    private string? _url;
    private bool _autoOpened;
    private bool _finished;

    internal DeviceCodePrompt(TextBlock code, TextBlock hint) => (_code, _hint) = (code, hint);

    /// <summary>用户在浮层里点了「取消」。</summary>
    public bool IsCancelled { get; private set; }

    /// <summary>等用户关掉浮层；返回 true 表示登录已完成，false 表示用户取消。</summary>
    public Task<bool> WaitAsync() => _closed.Task;

    internal void BindOpenButton(Button button) => _openButton = button;

    /// <summary>认证回调里把设备码刷到界面上（可能在后台线程调用）。</summary>
    public void SetCode(string userCode, string verificationUrl)
    {
        _url = verificationUrl;
        _code.Text = userCode;
        _hint.Text = $"在浏览器打开 {verificationUrl}，输入上面的代码完成登录。";

        if (_openButton is not null)
            _openButton.IsVisible = !string.IsNullOrWhiteSpace(verificationUrl);

        // 代码直接进剪贴板：用户到浏览器里按 Ctrl+V 就行，不用对着屏幕抄
        ShellActions.SetClipboard(userCode);

        // 自动跳一次。之后用户关了浏览器页面还能用按钮再打开。
        if (!_autoOpened)
        {
            _autoOpened = true;
            OpenBrowser();
        }
    }

    /// <summary>打开验证页面并把代码复制到剪贴板。</summary>
    public void OpenBrowser()
    {
        if (string.IsNullOrWhiteSpace(_url))
            return;

        ShellActions.SetClipboard(_code.Text);
        ShellActions.OpenUrl(_url);
    }

    internal void SetPopup(Popup popup) => _popup = popup;

    internal void Finish(bool cancelled)
    {
        // 关浮层会反向触发 Closed → Finish(true)。所以结果必须先定死再关窗，
        // 否则"授权完成、自己关掉窗口"会被当成"用户取消"，微软登录就会静默返回、
        // 不报错也不加账户 —— 现象跟登录按钮没反应一模一样。
        if (_finished)
            return;

        _finished = true;
        IsCancelled = cancelled;
        _closed.TrySetResult(!cancelled);

        if (_popup is not null)
            Application.Current?.ClosePopup(_popup);
    }
}

public static class DeviceCodeDialog
{
    /// <summary>弹出设备码提示框。</summary>
    public static DeviceCodePrompt Show(string title, string message)
    {
        var theme = Theme.Current;

        var heading = new TextBlock(title, theme.FontSubtitle, bold: true);
        var hint = new TextBlock(message, theme.FontBody)
        {
            Foreground = theme.TextSecondary,
            Wrap = TextWrap.Wrap,
            MaxWidth = 420
        };
        var code = new TextBlock("——", 26, bold: true)
        {
            Foreground = theme.Accent,
            HorizontalAlignment = HAlign.Center,
            Margin = new Thickness(0, 6, 0, 6)
        };

        var waiting = new TextBlock("等待授权…", 12) { Foreground = theme.TextTertiary };

        var prompt = new DeviceCodePrompt(code, hint);
        var stack = new StackPanel { Spacing = 8 };
        stack.Add(heading);
        stack.Add(hint);
        stack.Add(code);
        stack.Add(waiting);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HAlign.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };

        // 设备码还没拿到之前不显示：那时候点了也没有地址可开
        var open = new Button("打开浏览器", ButtonKind.Primary) { MinWidth = 116, IsVisible = false };
        open.Click += () => prompt.OpenBrowser();
        prompt.BindOpenButton(open);

        actions.Add(open);

        actions.Add(new Button("取消登录", ButtonKind.Standard) { MinWidth = 96 }
            .Tap(() => prompt.Finish(true)));

        stack.Add(actions);

        var card = new Border(stack, 26, 16)
        {
            Material = GlassSpec.Overlay(),
            Background = theme.OverlaySurface.WithAlpha(170),
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1),
            MaxWidth = 480,
            MinWidth = 400,
            HorizontalAlignment = HAlign.Center,
            VerticalAlignment = VAlign.Center
        };

        var popup = new Popup
        {
            Child = card,
            Placement = Placement.Center,
            Scrim = theme.Scrim,
            LightDismiss = false,
            CornerRadius = 14,
            EdgePadding = 24
        };

        popup.Closed += () => prompt.Finish(true);
        prompt.SetPopup(popup);

        Application.Current?.ShowPopup(popup);
        return prompt;
    }
}
