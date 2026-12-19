using Vibrant.UI;

namespace VibrantbitLauncher;

/// <summary>
/// Shell 级动效驱动器：塞进视觉树里占 0 尺寸，靠全树 Tick 遍历驱动。
///
/// <para>迁移自原版动效层（Styles/Animations.axaml）里「XAML 驱动」的两类：</para>
/// <list type="bullet">
/// <item>页面切换转场 —— 进场 380ms：淡入 + 28px 上移（Slide）/ 仅淡入（Fade）/ 不动（None）；
///       整层进场的同时页面根 Grid 的顶层板块按 50ms 错峰落定（页头先到，主体随后）。</item>
/// <item>壁纸缓慢呼吸 —— 24 秒一个来回（SineEaseInOut，Alternate），只在用户开了「背景动画」时跑。</item>
/// </list>
/// <para>控件级反馈（hover / press 颜色、按下回缩、列表逐项落定）在控件自己的 Tick / RenderCore 里；
/// 文本换装（版本号切换的 150ms 淡入上浮）由 <see cref="PlaySwap"/> 驱动。</para>
/// </summary>
public sealed class MotionHost : Element
{
    private Element? _pageTarget;
    private double _pageElapsed = -1;
    private string _pageMode = "Slide";
    private bool _pageStarted;

    private Element? _wallpaper;
    private double _wallPhase;

    private const double PageDuration = 0.38;
    private const double PageOffset = 28;

    // ===== 板块错峰落定 =====
    //
    // 整层一起淡入上滑是"AI 味"最重的入场：所有内容同生同灭，看不出层次。
    // 这里在整层进场的同时，把页面根 Grid 的直接子级（页头 / 主体 / 通知条）
    // 按 50ms 阶梯错峰落定 —— 页头先到，主体随后，视线自然跟着走。
    private const double SectionDuration = 0.25;
    private const double SectionStagger = 0.05;
    private const double SectionOffset = 12;
    private const int MaxSections = 5;

    private List<(Element Target, double Delay)>? _sections;
    private double _sectionElapsed = -1;
    private bool _sectionStarted;

    private const double SwapDuration = 0.15;
    private const double SwapOffset = 6;
    private Element? _swapTarget;
    private double _swapElapsed = -1;

    /// <summary>页面进场动效。每次 ShowPage 后调用一次。</summary>
    public void PlayPageEnter(Element target, string mode)
    {
        _pageTarget = target;
        _pageMode = Motion.AnimationEnabled ? mode : "None";
        _pageElapsed = _pageMode is "Slide" or "Fade" ? 0 : -1;
        _pageStarted = false;

        if (_pageElapsed == 0)
        {
            // 基础值就是终态之外的样子，动画结束后统一归位，不残留中间状态
            target.Opacity = 0;
            target.RenderOffset = new Point(0, _pageMode == "Slide" ? PageOffset : 0);
            StartSections(target);
            RequestFrame();
        }
    }

    /// <summary>文本换装微动效：版本号这类"内容变了"的元素，淡入 + 6px 上浮，150ms。</summary>
    public void PlaySwap(Element target)
    {
        if (Instant || !Motion.AnimationEnabled)
            return;

        _swapTarget = target;
        _swapElapsed = 0;
        target.Opacity = 0;
        target.RenderOffset = new Point(0, SwapOffset);
        RequestFrame();
    }

    private void StartSections(Element page)
    {
        _sections = null;
        _sectionElapsed = -1;
        _sectionStarted = false;

        if (_pageMode is not ("Slide" or "Fade"))
            return;

        // 页面根容器：Shell 塞进来的是 _pageInner（Border），真正的内容在 Child 里
        var root = page is Border { Child: not null } pane ? pane.Child : page;
        if (root is not Grid grid)
            return;

        var sections = new List<(Element, double)>();
        var index = 0;
        foreach (var child in grid.Children)
        {
            if (sections.Count >= MaxSections)
                break;

            if (!child.IsVisible)
                continue;

            // 初始状态与整层一致：先藏起来，进场时错峰浮现。
            // 只动顶层板块，板块内部的内容跟随自己的板块，不再各自折腾。
            child.Opacity = 0;
            child.RenderOffset = new Point(0, _pageMode == "Slide" ? SectionOffset : 0);
            sections.Add((child, index * SectionStagger));
            index++;
        }

        if (sections.Count > 0)
        {
            _sections = sections;
            _sectionElapsed = 0;
        }
    }

    /// <summary>挂壁纸（呼吸缩放）。</summary>
    public void AttachWallpaper(Element? wallpaper) => _wallpaper = wallpaper;

    // ===== 侧栏收放 =====
    //
    // 宽度是逐帧插值的连续量，所以**必须用对称 S（smoothstep）**：框架里页面进/出那两条
    // 曲线一端斜率接近 0、另一端极大，拿来做 120px 的宽度变化会在头一两帧里跳完，
    // 看着像"瞬间切换"而不是收起。
    private const double NavDuration = 0.34;

    private Border? _navPane;
    private IReadOnlyList<NavItem> _navItems = Array.Empty<NavItem>();
    private double _navFrom;
    private double _navTo;
    private double _navFromProgress;
    private double _navToProgress;
    private double _navElapsed = -1;
    private Action? _navDone;

    /// <summary>正在收放侧栏（渲染方不用管，给外壳判断"动画没完就别重排页面"用）。</summary>
    public bool IsNavAnimating => _navElapsed >= 0;

    /// <summary>离屏自检 / 无头模式：任何动效直接落定，别留中间态。</summary>
    public bool Instant { get; set; }

    /// <summary>
    /// 侧栏宽度收放。可以打断：再点一次会从当前宽度/当前进度接着往反方向走。
    /// </summary>
    public void PlayNavDrawer(
        Border pane,
        IReadOnlyList<NavItem> items,
        double toWidth,
        bool compact,
        Action? done = null)
    {
        _navPane = pane;
        _navItems = items;
        _navFrom = pane.Width;
        _navTo = toWidth;
        _navFromProgress = items.Count > 0 ? items[0].CompactProgress : (compact ? 1 : 0);
        _navToProgress = compact ? 1 : 0;
        _navDone = done;

        // 动效关掉 / 离屏自检：直接落定，别留中间态。
        // 这里看的是"允许任何动画"而不是"允许位移" —— 侧栏宽度是布局量，
        // 关掉插值就是硬跳一下，比播一段还突兀。
        if (Instant || !Motion.AnimationEnabled || Math.Abs(_navTo - _navFrom) < 0.5)
        {
            _navElapsed = -1;
            ApplyNav(1);
            FinishNav();
            return;
        }

        _navElapsed = 0;
        ApplyNav(0);
        RequestFrame();
    }

    private void ApplyNav(double t)
    {
        var width = _navFrom + (_navTo - _navFrom) * t;
        var progress = _navFromProgress + (_navToProgress - _navFromProgress) * t;

        if (_navPane is not null)
            _navPane.Width = width;

        foreach (var item in _navItems)
        {
            if (Math.Abs(item.CompactProgress - progress) < 0.001)
                continue;

            item.CompactProgress = progress;
            item.InvalidateRender();
        }
    }

    private void FinishNav()
    {
        var done = _navDone;
        _navDone = null;
        _navPane = null;
        _navItems = Array.Empty<NavItem>();
        done?.Invoke();
    }

    public override bool Tick(double dt)
    {
        var alive = false;

        // ===== 侧栏收放 =====
        if (_navElapsed >= 0)
        {
            _navElapsed += dt * Motion.SpeedFactor;
            var p = Math.Clamp(_navElapsed / NavDuration, 0, 1);
            ApplyNav(p * p * (3 - 2 * p));

            if (p >= 1)
            {
                ApplyNav(1);
                _navElapsed = -1;
                FinishNav();
            }
            else
            {
                alive = true;
            }
        }

        // ===== 页面进场 =====
        if (_pageElapsed >= 0 && _pageTarget is not null)
        {
            // 换页那一帧要先建页、排版（下载中心能到上百毫秒），这一帧的 dt 是真实间隔 ——
            // 直接算进去会把 250ms 一口气吃掉大半，表现就是"这个页面没有动画"。
            // 所以第一帧只负责让新页面按起始状态画一次，从第二帧才开始计时。
            // 注意：这里返回 true 让帧循环继续，否则页面会停在 Opacity=0。
            if (!_pageStarted)
            {
                _pageStarted = true;
                alive = true;
            }
            else
            {
                _pageElapsed += Math.Min(dt, 0.05) * Motion.SpeedFactor;
                var p = Math.Clamp(_pageElapsed / PageDuration, 0, 1);
                var eased = 1 - Math.Pow(1 - p, 3);

                _pageTarget.Opacity = eased;
                _pageTarget.RenderOffset = new Point(0, _pageMode == "Slide" ? (1 - eased) * PageOffset : 0);

                if (p >= 1)
                {
                    _pageTarget.Opacity = 1;
                    _pageTarget.RenderOffset = new Point(0, 0);
                    _pageElapsed = -1;
                    _pageTarget = null;
                }
                else
                {
                    alive = true;
                }
            }
        }

        // ===== 板块错峰落定（与页面进场共用同一帧基准：_pageStarted 之后才计时）=====
        if (_sections is { Count: > 0 } && _sectionElapsed >= 0)
        {
            // 排版首帧不计入（与页面进场同一个坑：建页那帧的 dt 是真实间隔）
            if (!_sectionStarted)
            {
                _sectionStarted = true;
                alive = true;
            }
            else
            {
                _sectionElapsed += Math.Min(dt, 0.05) * Motion.SpeedFactor;
                var allDone = true;

                foreach (var (target, delay) in _sections)
                {
                    // 换页后旧板块已不在树上：不再碰它们，新页面的 StartSections 会重建清单
                    if (target.Parent is null)
                        continue;

                    var t = Math.Clamp((_sectionElapsed - delay) / SectionDuration, 0, 1);
                    if (t < 1)
                        allDone = false;

                    var eased = 1 - Math.Pow(1 - t, 3);
                    target.Opacity = eased;
                    target.RenderOffset = new Point(0, _pageMode == "Slide" ? (1 - eased) * SectionOffset : 0);
                }

                if (allDone)
                {
                    foreach (var (target, _) in _sections)
                    {
                        if (target.Parent is null)
                            continue;

                        target.Opacity = 1;
                        target.RenderOffset = new Point(0, 0);
                    }

                    _sections = null;
                    _sectionElapsed = -1;
                    _sectionStarted = false;
                }
                else
                {
                    alive = true;
                }
            }
        }

        // ===== 文本换装（版本号切换）=====
        if (_swapElapsed >= 0 && _swapTarget is not null)
        {
            _swapElapsed += Math.Min(dt, 0.05) * Motion.SpeedFactor;
            var p = Math.Clamp(_swapElapsed / SwapDuration, 0, 1);
            var eased = 1 - Math.Pow(1 - p, 3);

            _swapTarget.Opacity = eased;
            _swapTarget.RenderOffset = new Point(0, (1 - eased) * SwapOffset);

            if (p >= 1)
            {
                _swapTarget.Opacity = 1;
                _swapTarget.RenderOffset = new Point(0, 0);
                _swapElapsed = -1;
                _swapTarget = null;
            }
            else
            {
                alive = true;
            }
        }

        // ===== 壁纸呼吸（唯一持续动效：24s 一个来回，SineEaseInOut + Alternate） =====
        // 只对静态图片壁纸做：动态壁纸 / 纯色 / 无背景时这张图是隐藏的，继续每帧
        // 返回 alive 会把整个窗口锁在最高帧率重绘上，白白吃满 CPU。
        if (_wallpaper is not null && _wallpaper.IsVisible && SettingsService.Current.BackgroundAnimated && Motion.MovementEnabled)
        {
            _wallPhase = (_wallPhase + dt) % 48;
            // 0~24s 从 1.04 长到 1.14，24~48s 缩回去（余弦一来一回 = SineEaseInOut 的 Alternate）
            var t = 0.5 - 0.5 * Math.Cos(2 * Math.PI * _wallPhase / 48);
            _wallpaper.RenderScale = 1.04 + 0.10 * t;
            alive = true;
        }
        else if (_wallpaper is not null && _wallpaper.RenderScale != 1)
        {
            _wallpaper.RenderScale = 1;
        }

        return alive;
    }
}
