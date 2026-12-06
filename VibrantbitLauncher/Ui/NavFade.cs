using Vibrant.UI;

namespace VibrantbitLauncher;

/// <summary>
/// 子导航（分类栏）的错开淡入。
///
/// <para>
/// 下载中心那排分类是自己堆的 <see cref="NavItem"/>，不是 <see cref="ListView"/>，
/// 用不上列表那套逐行落定；设置页的分类虽然是列表，但它是常驻导航，
/// 整列往上滑会像"重新加载了一遍"。两边统一成这一种：<b>只动透明度，不动位置</b>，
/// 项与项之间错开 22ms —— 眼睛能看出是"一列一列出现"，又不会觉得在晃。
/// </para>
///
/// <para>
/// 用法：塞进页面里任意一个 0 尺寸的位置（跟 <see cref="MotionHost"/> 一样靠全树 Tick 驱动），
/// 建完分类后调 <see cref="Play"/>。
/// </para>
/// </summary>
internal sealed class NavFade : Element
{
    /// <summary>相邻两项的起播间隔。7 项总共错开 130ms，再长就显得拖。</summary>
    private const double Stagger = 0.022;

    /// <summary>单项走完的时间。</summary>
    private const double Duration = 0.20;

    private IReadOnlyList<Element> _items = Array.Empty<Element>();
    private double _elapsed = -1;

    public NavFade() => HitTestMode = HitTestMode.None;

    public void Play(IReadOnlyList<Element> items)
    {
        // 上一段没播完先落定：换分类时不能有项停在半透明上。
        Land();

        if (items.Count == 0 || Motion.Instant || !Motion.AnimationEnabled)
            return;

        _items = items;
        _elapsed = 0;

        foreach (var item in items)
            item.Opacity = 0;

        RequestFrame();
    }

    /// <summary>立刻回到终态。</summary>
    public void Land()
    {
        foreach (var item in _items)
            item.Opacity = 1;

        _items = Array.Empty<Element>();
        _elapsed = -1;
    }

    public override bool Tick(double dt)
    {
        if (_elapsed < 0 || _items.Count == 0)
            return false;

        _elapsed += dt * Motion.SpeedFactor;

        var done = true;
        for (var i = 0; i < _items.Count; i++)
        {
            var p = Math.Clamp((_elapsed - i * Stagger) / Duration, 0, 1);
            _items[i].Opacity = 1 - Math.Pow(1 - p, 3);

            if (p < 1)
                done = false;
        }

        if (!done)
            return true;

        Land();
        return false;
    }
}
