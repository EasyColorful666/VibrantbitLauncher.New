namespace Vibrant.UI.Fluent;

/// <summary>
/// 垂直滚动容器。内容按自身高度排布，视口用圆角裁剪，滚轮做 60px 步进并带 120ms 缓动。
///
/// <para>
/// 只支持垂直滚动：启动器里的横向溢出都是布局没做好，与其给一个可以横向滚的容器，
/// 不如让问题在开发时就暴露出来。
/// </para>
/// </summary>
public class ScrollViewer : Element
{
    private Element? _child;
    private double _offset;
    private double _targetOffset;
    private double _viewportHeight;
    private double _contentHeight;
    private bool _scrollToEndPending;

    public Element? Child
    {
        get => _child;
        set
        {
            _child = value;
            if (value is not null)
                value.Parent = this;

            InvalidateMeasure();
        }
    }

    /// <summary>一格滚轮滚多少逻辑像素。</summary>
    public double Step { get; set; } = 64;

    public bool ShowScrollBar { get; set; } = true;

    public double Offset => _offset;

    protected override IEnumerable<Element> VisualChildren
        => _child is null ? Array.Empty<Element>() : new[] { _child };

    protected override Size MeasureCore(Size available)
    {
        if (_child is null)
            return Size.Empty;

        var width = double.IsInfinity(available.Width) ? double.PositiveInfinity : available.Width;
        _child.Measure(new Size(width, double.PositiveInfinity));

        var desiredHeight = _child.DesiredSize.Height;
        return new Size(
            double.IsInfinity(width) ? _child.DesiredSize.Width : width,
            double.IsInfinity(available.Height) ? desiredHeight : Math.Min(desiredHeight, available.Height));
    }

    protected override void ArrangeCore(Rect content)
    {
        _viewportHeight = content.Height;
        _contentHeight = _child?.DesiredSize.Height ?? 0;

        if (_child is null)
            return;

        var height = Math.Max(_contentHeight, _viewportHeight);
        _child.Arrange(new Rect(0, -_offset, content.Width, height));
        ClampOffset();

        if (_scrollToEndPending)
        {
            _scrollToEndPending = false;
            _targetOffset = Math.Max(0, _contentHeight - _viewportHeight);
            RequestFrame();
        }
    }

    /// <summary>
    /// 滚到底部（聊天消息追加后调用）。内容高度要等下一次布局才更新，
    /// 所以这里只挂标记，真正设目标位置在 <see cref="ArrangeCore"/> 里完成。
    /// </summary>
    public void ScrollToEnd()
    {
        _scrollToEndPending = true;
        InvalidateMeasure();
        RequestFrame();
    }

    private void ClampOffset()
    {
        var max = Math.Max(0, _contentHeight - _viewportHeight);
        _offset = Math.Clamp(_offset, 0, max);
        _targetOffset = Math.Clamp(_targetOffset, 0, max);
    }

    protected override void RenderCore(RenderContext ctx)
    {
        ctx.Push(0, 0);
        ctx.ClipRoundRect(new Rect(0, 0, Bounds.Width, Bounds.Height), 0);
        _child?.Render(ctx);

        if (ShowScrollBar && _contentHeight > _viewportHeight + 1)
        {
            var trackHeight = Bounds.Height;
            var thumbHeight = Math.Max(28, trackHeight * _viewportHeight / _contentHeight);
            var max = _contentHeight - _viewportHeight;
            var ratio = max <= 0 ? 0 : _offset / max;
            var thumbY = (trackHeight - thumbHeight) * ratio;

            ctx.FillRoundRect(
                new Rect(Bounds.Width - 4, thumbY, 3, thumbHeight),
                2,
                Theme.Current.TextTertiary.Fade(0.35));
        }

        ctx.Pop();
    }

    protected override void OnPointerWheel(PointerEventArgs e)
    {
        if (_contentHeight <= _viewportHeight + 1)
            return;

        e.IsHandled = true;
        _targetOffset = Math.Clamp(_targetOffset - e.Delta.Y * Step, 0, Math.Max(0, _contentHeight - _viewportHeight));
        RequestFrame();
    }

    public override bool Tick(double dt)
    {
        var childAlive = _child?.Tick(dt) ?? false;

        if (Math.Abs(_targetOffset - _offset) < 0.5)
        {
            if (_offset != _targetOffset)
            {
                _offset = _targetOffset;
                Reposition();
            }

            return childAlive;
        }

        _offset += (_targetOffset - _offset) * Math.Min(1, dt * 22);
        Reposition();
        return true;
    }

    private void Reposition()
    {
        if (_child is null)
            return;

        _child.Arrange(new Rect(0, -_offset, Bounds.Width, Math.Max(_contentHeight, _viewportHeight)));
        InvalidateRender();
    }
}
