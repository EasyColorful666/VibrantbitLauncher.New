using Vibrant.UI;

namespace VibrantbitLauncher;

/// <summary>
/// 「整块内容换掉」时的淡入 + 上浮。
///
/// <para>
/// 和外壳的页面转场（<see cref="MotionHost.PlayPageEnter"/>）是两条线：外壳那条换的是
/// 整个 <c>PageInner</c>，而这里是页面<b>自己内部</b>再换一屏 —— 设置页换分类、
/// 下载中心换分区。这些切换以前是直接换 <c>Child</c> / 清空重填，画面"啪"地一跳，
/// 和旁边有转场的页面摆在一起就显得有的页面没做动效。
/// </para>
///
/// <para>
/// 用法：塞进页面里任意一个 0 尺寸的位置（跟 <see cref="NavFade"/> 一样靠全树 Tick 驱动），
/// 换完内容后调 <see cref="Play"/>。首屏那一次要设 <see cref="Silent"/>，
/// 否则会和外壳的进场转场叠成两层慢半拍。
/// </para>
/// </summary>
internal sealed class ContentFade : Element
{
    /// <summary>比外壳的 250ms 短一点：内部切换的位移量小，时间长了显得拖。</summary>
    private const double Duration = 0.22;

    private const double Offset = 12;

    private Element? _target;
    private double _elapsed = -1;

    public ContentFade() => HitTestMode = HitTestMode.None;

    /// <summary>这次不播（首屏用：整页本来就有进场转场，叠一层会慢半拍）。</summary>
    public bool Silent { get; set; }

    public void Play(Element? target)
    {
        // 上一段没播完先落定：换目标时不能把旧元素留在半透明上。
        Land();

        if (target is null || Silent || Motion.Instant || !Motion.AnimationEnabled)
            return;

        _target = target;
        _elapsed = 0;
        target.Opacity = 0;
        target.RenderOffset = new Point(0, Motion.MovementEnabled ? Offset : 0);
        target.InvalidateRender();
        RequestFrame();
    }

    /// <summary>立刻回到终态（逐字触发的搜索这类地方用）。</summary>
    public void Land()
    {
        if (_target is { } target)
        {
            target.Opacity = 1;
            target.RenderOffset = new Point(0, 0);
        }

        _target = null;
        _elapsed = -1;
    }

    public override bool Tick(double dt)
    {
        if (_elapsed < 0 || _target is null)
            return false;

        // 换内容那一帧往往夹着一次重建 + 排版（模组列表能到上百毫秒）。
        // 按真实间隔推进的话，这一帧就把 220ms 吃掉大半，看着像"没动就直接出现了"。
        _elapsed += Math.Min(dt, 0.05) * Motion.SpeedFactor;
        var p = Math.Clamp(_elapsed / Duration, 0, 1);
        var eased = 1 - Math.Pow(1 - p, 3);

        _target.Opacity = eased;
        _target.RenderOffset = new Point(0, Motion.MovementEnabled ? (1 - eased) * Offset : 0);

        if (p < 1)
            return true;

        Land();
        return false;
    }
}
