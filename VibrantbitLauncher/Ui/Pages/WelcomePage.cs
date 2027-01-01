using Vibrant.UI;
using VibrantbitLauncher.Localization;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 首次启动欢迎页：占满整个窗口，不套卡片、不铺装饰，重心只落在品牌与「开始」上。
///
/// <para>
/// 三段式开场：徽标慢慢浮现 → 图标左移让位 →「VibrantbitLauncher」从右向左滑入，
/// 最终徽标与文字锁在同一行；第二行是一颗圆形箭头按钮，点它进入三步快速设置。
/// 底部一条极细的阶段线交代当前进度（01 / 02）。
/// </para>
/// </summary>
public sealed class WelcomePage : ShellPage
{
    private const string Brand = "VibrantbitLauncher";

    /// <summary>主题 / 语言切换会重建当前页，别把已经播过的开场再放一遍。</summary>
    private static bool _introPlayed;

    public WelcomePage()
    {
        var theme = Theme.Current;
        var shell = new Border { Background = theme.Canvas };
        var layout = new Grid("44,*,Auto", "*");
        shell.Child = layout;
        Root = shell;

        // 这一页盖住了外壳标题栏：留一条等高的透明拖动带，窗口照常能拖。
        var drag = new Border { Height = 44, IsWindowDragHandle = true };
        Grid.SetRow(drag, 0);
        layout.Add(drag);

        var stage = new WelcomeStage(_introPlayed);
        Grid.SetRow(stage, 1);
        layout.Add(stage);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            HorizontalAlignment = HAlign.Center,
            VerticalAlignment = VAlign.Center,
            Margin = new Thickness(0, 0, 0, 28)
        };

        var stepText = new TextBlock("01 / 02", 12)
        {
            Foreground = theme.TextTertiary,
            Bold = true,
            VerticalAlignment = VAlign.Center
        };
        footer.Add(stepText);

        var bar = new Border { Width = 64, Height = 1, Background = theme.HairlineStrong };
        footer.Add(bar);

        Grid.SetRow(footer, 2);
        layout.Add(footer);

        ThemePainter.Apply(Root);

        // 主题刷色后保证文字和箭头色按当前明暗重新对齐（不依赖任何魔法类名）
        stage.RefreshTheme();
        stepText.Foreground = theme.TextTertiary;
        bar.Background = theme.HairlineStrong;
    }

    public override void OnShown()
    {
        // 焦点落在「开始」上，回车也能直接往下走。
        Ui.Post(() => FindStage()?.FocusStart());
    }

    private WelcomeStage? FindStage()
    {
        var shell = Root as Border;
        var layout = shell?.Child as Grid;
        if (layout is null)
            return null;

        foreach (var child in layout.Children)
            if (child is WelcomeStage stage)
                return stage;

        return null;
    }

    /// <summary>品牌锁行 + 圆形开始按钮 + 独立驱动的入场时间线。</summary>
    private sealed class WelcomeStage : Grid
    {
        private const double LogoGap = 24;
        private const double TitleSize = 40;

        private readonly Image _logo;
        private readonly TextBlock _title;
        private readonly Border _ring;
        private readonly Button _start;
        private readonly TextBlock _caption;

        private double _elapsed;
        private double _shift;
        private bool _ready;
        private bool _done;

        public WelcomeStage(bool introPlayed)
        {
            var theme = Theme.Current;

            _logo = new Image
            {
                SourcePath = "Assets/app-icon.png",
                Width = 76,
                Height = 76,
                Stretch = ImageStretch.Uniform,
                VerticalAlignment = VAlign.Center
            };

            _title = new TextBlock(Brand, TitleSize, bold: true)
            {
                Foreground = theme.TextPrimary,
                VerticalAlignment = VAlign.Center
            };

            // 一行锁住徽标与文字：位置靠列定义排定，动效只动 RenderOffset，不挤版面。
            var lockup = new Grid("Auto", "Auto,Auto")
            {
                ColumnSpacing = LogoGap,
                HorizontalAlignment = HAlign.Center,
                VerticalAlignment = VAlign.Center
            };
            Grid.SetColumn(_logo, 0);
            Grid.SetColumn(_title, 1);
            lockup.Add(_logo);
            lockup.Add(_title);

            // 圆形按钮压在一圈细环上：环只负责把视线收拢，不抢按钮本身。
            var buttonCell = new Grid
            {
                Width = 108,
                Height = 108,
                HorizontalAlignment = HAlign.Center
            };

            _ring = new Border(null, 0, 999)
            {
                Width = 100,
                Height = 100,
                BorderBrush = theme.Accent.Fade(0.35),
                BorderThickness = new Thickness(1),
                HitTestMode = HitTestMode.None,
                HorizontalAlignment = HAlign.Center,
                VerticalAlignment = VAlign.Center
            };

            var arrow = new IconView
            {
                IconData = IconPaths.ArrowRight,
                Size = 28,
                HorizontalAlignment = HAlign.Center,
                VerticalAlignment = VAlign.Center
            };
            arrow.AddClass("onAccent");

            _start = new Button(string.Empty, ButtonKind.Primary)
            {
                Width = 76,
                Height = 76,
                CornerRadius = 999,
                Padding = new Thickness(0),
                Content = arrow,
                ToolTip = Localize.T("开始使用"),
                HorizontalAlignment = HAlign.Center,
                VerticalAlignment = VAlign.Center
            };
            _start.AddClass("primary");

            // 点击后的动作交给 Shell：落盘首次运行标记、切到快速设置页。
            _start.Click += () =>
            {
                _introPlayed = true;
                AppServices.Shell?.EnterQuickSetup();
            };

            buttonCell.Add(_ring);
            buttonCell.Add(_start);

            _caption = new TextBlock(Localize.T("开始使用"), 12)
            {
                Foreground = theme.TextTertiary,
                HorizontalAlignment = HAlign.Center
            };

            var stack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HAlign.Center,
                VerticalAlignment = VAlign.Center
            };
            stack.Add(lockup);
            buttonCell.Margin = new Thickness(0, 56, 0, 0);
            stack.Add(buttonCell);
            _caption.Margin = new Thickness(0, 16, 0, 0);
            stack.Add(_caption);

            Add(stack);

            if (introPlayed || Motion.Instant || !Motion.AnimationEnabled)
                Land();
            else
                Prepare();
        }

        public void RefreshTheme()
        {
            var theme = Theme.Current;
            _title.Foreground = theme.TextPrimary;
            _caption.Foreground = theme.TextTertiary;
            _ring.BorderBrush = theme.Accent.Fade(0.35);
            _caption.Text = Localize.T("开始使用");
            _start.ToolTip = Localize.T("开始使用");
        }

        public void FocusStart() => _start.Focus();

        private void Prepare()
        {
            _logo.Opacity = 0;
            _logo.RenderScale = 0.86;
            _title.Opacity = 0;
            _title.RenderOffset = new Point(Motion.MovementEnabled ? 96 : 0, 0);
            _ring.Opacity = 0;
            _start.Opacity = 0;
            _start.RenderScale = 0.92;
            _caption.Opacity = 0;
            RequestFrame();
        }

        private void Land()
        {
            _done = true;
            _ready = true;
            _introPlayed = true;
            _logo.Opacity = 1;
            _logo.RenderScale = 1;
            _logo.RenderOffset = new Point(0, 0);
            _title.Opacity = 1;
            _title.RenderOffset = new Point(0, 0);
            _ring.Opacity = 0.35;
            _ring.RenderScale = 1;
            _start.Opacity = 1;
            _start.RenderScale = 1;
            _start.RenderOffset = new Point(0, 0);
            _caption.Opacity = 1;
        }

        public override bool Tick(double dt)
        {
            if (_done)
                return false;

            // 第一帧等排版给出文字宽度，才能算出「徽标最初停在正中央」所需的偏移量。
            if (!_ready)
            {
                var width = _title.DesiredSize.Width;
                if (width <= 0)
                {
                    RequestFrame();
                    return true;
                }

                _shift = (width + LogoGap) / 2;
                _logo.RenderOffset = new Point(Motion.MovementEnabled ? _shift : 0, 0);
                _ready = true;
                return true;
            }

            _elapsed += Math.Min(dt, 0.05) * Motion.SpeedFactor;
            var move = Motion.MovementEnabled;

            // ① 徽标 0~0.85s：慢慢浮现并轻收到位
            var a = EaseOut(Math.Clamp(_elapsed / 0.85, 0, 1));
            _logo.Opacity = a;
            _logo.RenderScale = 0.86 + 0.14 * a;

            // ② 0.80~1.45s：徽标左移，把右侧留给名字
            var b = EaseInOut(Math.Clamp((_elapsed - 0.80) / 0.65, 0, 1));
            _logo.RenderOffset = new Point(move ? (1 - b) * _shift : 0, 0);

            // ③ 1.05~1.70s：名字从右向左滑入，和徽标落在同一行
            var c = EaseOut(Math.Clamp((_elapsed - 1.05) / 0.65, 0, 1));
            _title.Opacity = c;
            _title.RenderOffset = new Point(move ? (1 - c) * 96 : 0, 0);

            // ④ 1.50~2.05s：圆形开始按钮与细环浮出，随后轻轻呼一口气（一次性，不常驻跑帧）
            var d = EaseOut(Math.Clamp((_elapsed - 1.50) / 0.55, 0, 1));
            _start.Opacity = d;
            _start.RenderScale = 0.92 + 0.08 * d;
            _start.RenderOffset = new Point(0, move ? (1 - d) * 16 : 0);

            var breath = Math.Sin(Math.PI * Math.Clamp((_elapsed - 1.70) / 1.10, 0, 1));
            _ring.Opacity = d * (0.28 + 0.18 * breath);
            _ring.RenderScale = move ? 1 + 0.06 * breath : 1;

            // ⑤ 1.80~2.20s：一句安静的提示
            _caption.Opacity = EaseOut(Math.Clamp((_elapsed - 1.80) / 0.40, 0, 1));

            if (_elapsed < 2.80)
                return true;

            Land();
            return false;
        }

        private static double EaseOut(double t) => 1 - Math.Pow(1 - t, 3);

        private static double EaseInOut(double t) => t * t * (3 - 2 * t);
    }
}
