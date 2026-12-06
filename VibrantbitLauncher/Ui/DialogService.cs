namespace VibrantbitLauncher.Services;

/// <summary>
/// 基于框架 <see cref="Vibrant.UI.Dialog"/> 的对话框实现。
/// </summary>
public sealed class DialogService : IDialogService
{
    public Task ShowInfoAsync(string title, string message)
    {
        var done = new TaskCompletionSource<bool>();
        Ui.Post(() => Dialog.Show(title, message, _ => done.TrySetResult(true),
            new DialogButton("确定", DialogResult.Primary)));
        return done.Task;
    }

    public Task ShowErrorAsync(string title, string message)
    {
        var done = new TaskCompletionSource<bool>();
        Ui.Post(() => Dialog.Show(title, message, _ => done.TrySetResult(true),
            new DialogButton("确定", DialogResult.Primary)));
        return done.Task;
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirmText = "确定", string cancelText = "取消")
    {
        var done = new TaskCompletionSource<bool>();

        Ui.Post(() => Dialog.Show(
            title,
            message,
            result => done.TrySetResult(result == DialogResult.Primary),
            new DialogButton(cancelText, DialogResult.Cancel, ButtonKind.Standard),
            new DialogButton(confirmText, DialogResult.Primary, ButtonKind.Primary)));

        return done.Task;
    }

    public Task<bool> ShowContentAsync(string title, Element content, string primaryText = "确定", string? closeText = "取消")
    {
        var done = new TaskCompletionSource<bool>();

        Ui.Post(() =>
        {
            var theme = Theme.Current;
            var stack = new StackPanel { Spacing = 12 };
            stack.Add(new TextBlock(title, theme.FontSubtitle, bold: true) { Wrap = TextWrap.Wrap });
            stack.Add(content);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HAlign.Right,
                Margin = new Thickness(0, 8, 0, 0)
            };

            var card = new Border(stack, 24, 14)
            {
                // 对话框是整窗最"厚"的一块玻璃：背后是页面内容，磨砂 + 投影才立得起来
                Material = GlassSpec.Floating(0.70, 14),
                BorderBrush = theme.Hairline,
                BorderThickness = new Thickness(1),
                MaxWidth = 560,
                MinWidth = 340,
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

            void Close(bool value)
            {
                Application.Current?.ClosePopup(popup);
                done.TrySetResult(value);
            }

            if (!string.IsNullOrEmpty(closeText))
                actions.Add(new Button(closeText, ButtonKind.Standard) { MinWidth = 84 }
                    .Tap(() => Close(false)));

            actions.Add(new Button(primaryText, ButtonKind.Primary) { MinWidth = 84, Bold = true }
                .Tap(() => Close(true)));

            stack.Add(actions);
            popup.Closed += () => done.TrySetResult(false);

            Application.Current?.ShowPopup(popup);
        });

        return done.Task;
    }
}

