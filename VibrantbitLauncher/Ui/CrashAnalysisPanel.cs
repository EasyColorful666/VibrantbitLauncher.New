using System.Text;
using MinecraftLaunch.Base.Models.Game;
using VibrantbitLauncher.Helpers;

namespace VibrantbitLauncher;

/// <summary>
/// 崩溃分析浮层的界面：原因结论 + 证据行 + 可疑模组 + 一键修复动作。
///
/// <para>
/// 和旧版 Avalonia 的 <c>CrashAnalysisWindow</c> 对齐：数据仍来自
/// <see cref="CrashLogAnalyzer"/>（结论）与 <see cref="CrashRepairService"/>（动作），
/// 只是改成自绘框架的居中浮层。禁用模组 / 改内存这类动作执行后按钮会收起并显示结果文案。
/// </para>
/// </summary>
public static class CrashAnalysisPanel
{
    public static Element Build(CrashAnalysisResult result, MinecraftEntry? entry, string instanceId, int exitCode, Action close)
    {
        var theme = Theme.Current;

        var body = new StackPanel { Spacing = 0 };

        // ---------- 标题区 ----------
        body.Add(new TextBlock("Minecraft 崩溃分析", theme.FontTitle, bold: true));

        body.Add(new TextBlock($"实例：{instanceId} · 退出代码 {exitCode}", 12)
        {
            Foreground = theme.TextTertiary,
            Margin = new Thickness(0, 6, 0, 0),
        });

        body.Add(new TextBlock("游戏进程异常退出。下面是自动分析出的原因与可以直接执行的修复动作。", 12)
        {
            Foreground = theme.TextSecondary,
            Wrap = TextWrap.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        });

        // ---------- 滚动内容 ----------
        var content = new StackPanel { Spacing = 16 };

        // ---- 崩溃原因（含证据） ----
        var causes = new StackPanel { Spacing = 10 };
        causes.Add(new TextBlock("崩溃原因", theme.FontSection, bold: true)
        {
            Foreground = theme.Danger,
        });

        foreach (var finding in result.Findings)
        {
            var item = new StackPanel { Spacing = 4 };

            item.Add(new TextBlock(finding.Title, 14, bold: true)
            {
                Wrap = TextWrap.Wrap,
                Foreground = theme.TextPrimary,
            });

            if (!string.IsNullOrWhiteSpace(finding.Detail))
            {
                item.Add(new TextBlock(finding.Detail, 12)
                {
                    Wrap = TextWrap.Wrap,
                    Foreground = theme.TextSecondary,
                });
            }

            if (!string.IsNullOrWhiteSpace(finding.Evidence))
            {
                var evidence = new TextBlock(finding.Evidence, 11)
                {
                    Wrap = TextWrap.Wrap,
                    Foreground = theme.TextTertiary,
                };

                item.Add(new Border(evidence, 10, 6)
                {
                    Background = theme.Sunken,
                    Margin = new Thickness(0, 2, 0, 0),
                    HorizontalAlignment = HAlign.Stretch,
                });
            }

            causes.Add(item);
        }

        content.Add(new Border(causes, 16, 12)
        {
            Background = theme.DangerSubtle,
            BorderBrush = theme.Danger,
            BorderThickness = new Thickness(1),
        });

        // ---- 可疑模组 ----
        if (result.SuspiciousMods.Count > 0)
        {
            var mods = new StackPanel { Spacing = 6 };
            mods.Add(new TextBlock("可疑模组", theme.FontSection, bold: true)
            {
                Foreground = theme.Warning,
            });

            mods.Add(new TextBlock(string.Join("、", result.SuspiciousMods), 12)
            {
                Wrap = TextWrap.Wrap,
                Foreground = theme.TextSecondary,
            });

            content.Add(new Border(mods, 16, 12)
            {
                Background = theme.Sunken,
                BorderBrush = theme.Hairline,
                BorderThickness = new Thickness(1),
            });
        }

        // ---- 一键修复 ----
        var repairs = CrashRepairService.Build(
            entry,
            result.Reasons,
            result.SuspiciousMods,
            result.ReportPath is not null && File.Exists(result.ReportPath)
                ? SafeReadReport(result.ReportPath)
                : null);

        var repairSection = new StackPanel { Spacing = 10 };
        var repairHead = new Grid();
        repairHead.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star()));
        repairHead.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

        var repairTitle = new TextBlock("一键修复", theme.FontSection, bold: true)
        {
            VerticalAlignment = VAlign.Center,
        };
        Grid.SetColumn(repairTitle, 0);
        repairHead.Add(repairTitle);

        var fixAllButton = new Button("全部修复", ButtonKind.Primary) { MinWidth = 92 };
        Grid.SetColumn(fixAllButton, 1);
        repairHead.Add(fixAllButton);
        repairSection.Add(repairHead);

        var items = new List<RepairItemUi>();
        var statusLine = new TextBlock(string.Empty, 12)
        {
            Foreground = theme.Success,
            Wrap = TextWrap.Wrap,
            IsVisible = false,
        };

        if (repairs.Count == 0)
        {
            repairSection.Add(new TextBlock("没有检测到可以自动修复的问题。请参考上面的原因，或打开崩溃报告进一步排查。", 12)
            {
                Foreground = theme.TextSecondary,
                Wrap = TextWrap.Wrap,
            });
            fixAllButton.IsVisible = false;
        }
        else
        {
            var repairList = new StackPanel { Spacing = 8 };
            foreach (var action in repairs)
            {
                var ui = new RepairItemUi(action);
                items.Add(ui);
                repairList.Add(BuildRepairCard(ui, RunItemsAsync));
            }

            repairSection.Add(repairList);
        }

        repairSection.Add(statusLine);
        content.Add(repairSection);

        // ---------- 滚动容器 ----------
        body.Add(new ScrollViewer
        {
            Height = 430,
            ShowScrollBar = true,
            Margin = new Thickness(0, 14, 0, 0),
            Child = content,
        });

        // ---------- 底部按钮 ----------
        body.Add(new Border
        {
            Height = 1,
            Background = theme.Hairline,
            Margin = new Thickness(0, 14, 0, 0),
        });

        var footer = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star()));
        footer.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

        var openFolder = new Button("打开崩溃报告目录", ButtonKind.Standard) { MinWidth = 140 };
        openFolder.Click += () =>
        {
            var folder = Directory.Exists(result.CrashReportFolder)
                ? result.CrashReportFolder
                : SettingsService.ResolveMinecraftFolder();
            ShellActions.OpenFolder(folder);
        };

        var closeButton = new Button("关闭", ButtonKind.Primary) { MinWidth = 88, Bold = true };
        closeButton.Click += () => close();

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HAlign.Right,
        };
        actions.Add(openFolder);
        actions.Add(closeButton);

        Grid.SetColumn(actions, 1);
        footer.Add(actions);
        body.Add(footer);

        // 修复动作的「全部修复」入口（用到上面的 items / statusLine）
        async Task RunItemsAsync(IReadOnlyList<RepairItemUi> targets)
        {
            if (targets.Count == 0)
                return;

            fixAllButton.IsEnabled = false;

            var ok = 0;
            var failed = new List<string>();

            foreach (var item in targets)
            {
                if (!item.CanRun)
                    continue;

                var outcome = await item.ApplyAsync();
                if (outcome.Success)
                    ok++;
                else
                    failed.Add(outcome.Message);
            }

            fixAllButton.IsEnabled = items.Any(i => i.Action.CanExecute && !i.Done);

            statusLine.IsVisible = true;
            if (failed.Count == 0)
            {
                statusLine.Foreground = theme.Success;
                statusLine.Text = $"已执行 {ok} 项修复。请重新启动游戏验证；如果问题依旧，可再次点「一键修复」查看剩余建议。";
            }
            else
            {
                statusLine.Foreground = theme.Danger;
                statusLine.Text = $"部分修复未能完成：成功 {ok} 项，{failed.Count} 项需要手动处理。";
            }
        }

        fixAllButton.Click += async () =>
        {
            var pending = items.Where(i => i.Action.CanExecute && !i.Done && i.Action.Execute is not null).ToList();
            await RunItemsAsync(pending);
        };

        return new Border(body, 26, 18)
        {
            Background = theme.Surface,
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1),
            Width = 780,
            MaxHeight = 640,
            HorizontalAlignment = HAlign.Center,
            VerticalAlignment = VAlign.Center,
        };
    }

    private static Element BuildRepairCard(RepairItemUi ui, Func<IReadOnlyList<RepairItemUi>, Task> runMany)
    {
        var theme = Theme.Current;
        var card = new StackPanel { Spacing = 6 };

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

        var badge = new Border(
            new TextBlock(ui.Action.KindText, 11) { Foreground = theme.Accent },
            8, 999)
        {
            Background = theme.AccentSubtle,
            VerticalAlignment = VAlign.Center,
        };
        head.Add(badge);

        head.Add(new TextBlock(ui.Action.Title, 14, bold: true)
        {
            Wrap = TextWrap.Wrap,
            VerticalAlignment = VAlign.Center,
        });

        card.Add(head);

        if (!string.IsNullOrWhiteSpace(ui.Action.Detail))
        {
            card.Add(new TextBlock(ui.Action.Detail, 12)
            {
                Wrap = TextWrap.Wrap,
                Foreground = theme.TextSecondary,
            });
        }

        card.Add(ui.ResultText);

        if (ui.Action.Execute is not null)
        {
            var button = new Button(ui.Action.ActionLabel, ButtonKind.Standard)
            {
                MinWidth = 120,
                HorizontalAlignment = HAlign.Left,
                IsEnabled = ui.Action.CanExecute,
            };
            ui.Button = button;

            button.Click += async () => await runMany(new[] { ui });

            card.Add(button);
        }

        return new Border(card, 14, 12)
        {
            Background = theme.SurfaceAlt,
            BorderBrush = theme.Hairline,
            BorderThickness = new Thickness(1),
        };
    }

    private static string SafeReadReport(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var len = (int)Math.Min(256 * 1024, stream.Length);
            var buffer = new byte[len];
            var read = stream.Read(buffer, 0, len);
            return Encoding.UTF8.GetString(buffer, 0, read);
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>一条修复动作的界面状态：执行后把按钮换成结果文案，失败保留按钮可重试。</summary>
    private sealed class RepairItemUi
    {
        public RepairItemUi(RepairAction action)
        {
            Action = action;
        }

        public RepairAction Action { get; }

        public Button? Button { get; set; }

        public bool Done { get; private set; }

        public bool CanRun => !Done && Action.CanExecute && Action.Execute is not null;

        public TextBlock ResultText { get; } = new(string.Empty, 12)
        {
            Foreground = Theme.Current.Success,
            Wrap = TextWrap.Wrap,
            IsVisible = false,
        };

        public async Task<RepairOutcome> ApplyAsync()
        {
            if (Action.Execute is null)
                return RepairOutcome.Fail("这条只是建议，需要手动处理");

            RepairOutcome outcome;
            try
            {
                outcome = await Action.Execute(CancellationToken.None);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "执行修复失败：{Title}", Action.Title);
                outcome = RepairOutcome.Fail($"{Action.Title}：{ex.Message}");
            }

            ApplyOutcome(outcome);
            return outcome;
        }

        private void ApplyOutcome(RepairOutcome outcome)
        {
            Done = outcome.Success;

            var theme = Theme.Current;
            ResultText.Text = (outcome.Success ? "✓ " : "✗ ") + outcome.Message;
            ResultText.Foreground = outcome.Success ? theme.Success : theme.Danger;
            ResultText.IsVisible = true;

            if (Button is not null)
            {
                Button.IsEnabled = !outcome.Success && Action.CanExecute;
                if (outcome.Success)
                    Button.IsVisible = false;
            }
        }
    }
}
