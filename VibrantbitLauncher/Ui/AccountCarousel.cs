namespace VibrantbitLauncher;

/// <summary>
/// 账户卡片轮播：一次只露出一张账户卡，左右切换时整条轨道滑过去（带缓出），
/// 底部用一排小圆点标出当前位置。
///
/// <para>
/// 每张卡片的宽就是轮播自己的宽（随窗口自适应）。卡片槽位按「目标页」排好，
/// 切换动画只给可见的卡片写 <see cref="Element.RenderOffset"/>：起点 = 旧槽位，终点归零。
/// 不在场上的卡片直接 <c>IsVisible=false</c> —— 不参与命中、不参与冒烟按钮自检，
/// 也不会在视觉上透过裁剪边露出一截。
/// </para>
/// </summary>
public sealed class AccountCarousel : Element
{
    private const double CardHeight = 264;
    private const double DotsArea = 26;
    private const double CardGap = 16;
    private const double SlideDuration = 0.24;

    private readonly List<Element> _cards = new();

    private int _index;
    private int _animFrom = -1;
    private double _animElapsed = -1;
    private double _slideFrom;
    private double _step;

    public AccountCarousel()
    {
        ClipToBounds = true;
    }

    public int Count => _cards.Count;

    public int Index => _cards.Count == 0 ? -1 : _index;

    /// <summary>切换动画有没有在播（页面据此决定左右按钮的可用状态等）。</summary>
    public bool IsAnimating => _animElapsed >= 0;

    protected override IEnumerable<Element> VisualChildren => _cards;

    /// <summary>
    /// 整体换一批卡片（账户增删 / 头像更新后重建）。保留当前页索引并立即落定，不播动画。
    /// </summary>
    public void SetCards(IReadOnlyList<Element> cards, int index)
    {
        foreach (var old in _cards)
            old.Parent = null;

        _cards.Clear();
        foreach (var card in cards)
        {
            card.Parent = this;
            _cards.Add(card);
        }

        _animFrom = -1;
        _animElapsed = -1;
        _slideFrom = 0;

        _index = _cards.Count == 0 ? 0 : Math.Clamp(index, 0, _cards.Count - 1);
        ApplyVisibility();
        ApplySlideOffset(0);
        InvalidateMeasure();
        InvalidateRender();
    }

    /// <summary>左右切换（-1 上一张 / +1 下一张），到头绕回另一端；只有一张时不动。</summary>
    public bool Step(int delta)
    {
        if (_cards.Count <= 1)
            return false;

        var target = (_index + delta) % _cards.Count;
        if (target < 0)
            target += _cards.Count;

        return GoTo(target, animate: true);
    }

    public bool GoTo(int index, bool animate = true)
    {
        if (_cards.Count == 0)
            return false;

        index = Math.Clamp(index, 0, _cards.Count - 1);

        // 上一次还没播完就先落定，避免叠加出古怪的中间态
        if (_animElapsed >= 0)
            Finish();

        if (index == _index)
            return false;

        var from = _index;
        _index = index;
        _animFrom = from;

        if (animate && Motion.AnimationEnabled && Motion.MovementEnabled && !Motion.Instant && _step > 0.5)
        {
            _slideFrom = (from - index) * _step;
            _animElapsed = 0;
            ApplyVisibility();
            ApplySlideOffset(1); // 起始：整条轨道还在旧位置上
            InvalidateArrange();
            RequestFrame();
        }
        else
        {
            _animElapsed = -1;
            _animFrom = -1;
            _slideFrom = 0;
            ApplyVisibility();
            ApplySlideOffset(0);
            InvalidateArrange();
            InvalidateRender();
        }

        return true;
    }

    public override bool Tick(double dt)
    {
        if (_animElapsed < 0)
            return false;

        _animElapsed += Math.Min(dt, 0.05) * Math.Clamp(Motion.SpeedFactor, 0.25, 4);
        var progress = Math.Clamp(_animElapsed / SlideDuration, 0, 1);
        ApplySlideOffset(1 - Anim.EaseOut(progress));
        InvalidateRender();

        if (progress >= 1)
            Finish();

        return _animElapsed >= 0;
    }

    private void Finish()
    {
        _animElapsed = -1;
        _animFrom = -1;
        _slideFrom = 0;
        ApplyVisibility();
        ApplySlideOffset(0);
        InvalidateArrange();
        InvalidateRender();
    }

    private void ApplyVisibility()
    {
        var animating = _animElapsed >= 0;
        for (var i = 0; i < _cards.Count; i++)
            _cards[i].IsVisible = i == _index || (animating && i == _animFrom);
    }

    private void ApplySlideOffset(double factor)
    {
        var offset = _slideFrom * factor;
        foreach (var card in _cards)
        {
            if (card.IsVisible)
                card.RenderOffset = new Point(offset, 0);
            else if (card.RenderOffset.X != 0 || card.RenderOffset.Y != 0)
                card.RenderOffset = new Point(0, 0);
        }
    }

    protected override Size MeasureCore(Size available)
    {
        var width = double.IsInfinity(available.Width) ? 480 : Math.Max(0, available.Width);
        foreach (var card in _cards)
            card.Measure(new Size(width, CardHeight));

        return new Size(width, CardHeight + DotsArea);
    }

    protected override void ArrangeCore(Rect content)
    {
        var width = Math.Max(0, content.Width);
        _step = width + CardGap;

        for (var i = 0; i < _cards.Count; i++)
        {
            var card = _cards[i];
            if (!card.IsVisible)
                continue;

            var x = (i - _index) * _step;
            card.Arrange(new Rect(Math.Round(x), 0, width, CardHeight));
        }
    }

    protected override void RenderCore(RenderContext ctx)
    {
        foreach (var card in _cards)
        {
            if (card.IsVisible)
                card.Render(ctx);
        }

        if (_cards.Count <= 1)
            return;

        var theme = Theme.Current;
        const double dotH = 6;
        const double gap = 6;
        const double activeW = 16;

        var total = 0.0;
        for (var i = 0; i < _cards.Count; i++)
            total += (i == _index ? activeW : dotH) + (i > 0 ? gap : 0);

        var x = Math.Max(0, (Bounds.Width - total) / 2);
        var y = CardHeight + 14;

        for (var i = 0; i < _cards.Count; i++)
        {
            var active = i == _index;
            var w = active ? activeW : dotH;
            ctx.FillRoundRect(new Rect(Math.Round(x), y, w, dotH), dotH / 2, active ? theme.Accent : theme.HairlineStrong);
            x += w + gap;
        }
    }
}
