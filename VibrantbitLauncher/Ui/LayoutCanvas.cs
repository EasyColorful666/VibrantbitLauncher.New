using VibrantbitLauncher.Services;

namespace VibrantbitLauncher;

/// <summary>
/// 启动页自定义卡片画布（布局模式的遮层罩里也复用同一个控件做拖拽画布）。
///
/// <para>
/// 子元素不按顺序自动换行，而是按登记的位置摆放：横向存占比（0..1，0 贴左 / 1 贴右），
/// 纵向存像素（0..424，整块画布固定高 3 行）。占比让窗口变宽变窄时卡片总在可视区域内，
/// 启动页和布局模式用同一套算式，两边看到的排列完全一致。
/// </para>
/// </summary>
public sealed class LayoutCanvas : Panel
{
    private readonly Dictionary<Element, (double RatioX, double Y)> _slots = new();

    public int ItemCount => _slots.Count;

    /// <summary>命中测试倒序问子元素：绘制靠后的（BringToFront 拖到上层的）卡片要先被点到。</summary>
    public override Element? HitTest(Point point)
    {
        if (!IsVisible || !IsEnabled || Opacity <= 0 || HitTestMode == HitTestMode.None)
            return null;

        if (!Bounds.Contains(point))
            return null;

        var local = new Point(point.X - Bounds.X, point.Y - Bounds.Y);
        for (var i = Children.Count - 1; i >= 0; i--)
        {
            var child = Children[i];
            child.Parent ??= this;
            var hit = child.HitTest(local);
            if (hit is not null)
                return hit;
        }

        return this;
    }

    /// <summary>清空画布（连同登记的位置一起清，避免重建后旧槽位残留）。</summary>
    public void ClearAll()
    {
        _slots.Clear();
        Clear();
    }

    /// <summary>加一张卡片并记下位置（在 Add 之前登记，避免先按 (0,0) 排一帧）。</summary>
    public void AddAt(Element child, double ratioX, double y)
    {
        _slots[child] = (ClampRatio(ratioX), ClampY(y));
        Add(child);
    }

    public void RemoveAt(Element child)
    {
        _slots.Remove(child);
        Remove(child);
    }

    public bool Contains(Element child) => _slots.ContainsKey(child);

    public (double RatioX, double Y) GetSlot(Element child)
        => _slots.TryGetValue(child, out var slot) ? slot : (0, 0);

    /// <summary>按像素位置摆一张已在画布里的卡片（拖动中 / 从底栏拖进来时用）：自动夹回画布内。</summary>
    public void SetPixelPosition(Element child, double x, double y)
    {
        if (!_slots.ContainsKey(child))
            return;

        var maxX = MaxPixelX;
        var ratio = maxX > 0.5 ? Math.Clamp(x, 0, maxX) / maxX : 0;
        _slots[child] = (ratio, ClampY(y));
        InvalidateArrange();
    }

    /// <summary>按「占比 + 像素」摆一张已在画布里的卡片（松手提交时用）。</summary>
    public void SetSlot(Element child, double ratioX, double y)
    {
        if (!_slots.ContainsKey(child))
            return;

        _slots[child] = (ClampRatio(ratioX), ClampY(y));
        InvalidateArrange();
    }

    /// <summary>把子元素挪到最后（最上层）：拖动时压住别的卡片。</summary>
    public void BringToFront(Element child)
    {
        if (!_slots.ContainsKey(child) || !Children.Contains(child))
            return;

        Remove(child);
        Add(child);
    }

    /// <summary>当前画布可用宽度下的最大卡片左上角 X（宽 - 卡片宽）。</summary>
    public double MaxPixelX => Math.Max(0, Bounds.Width - HomeCardLayout.CardWidth);

    public static double ClampRatio(double ratio)
        => Math.Clamp(double.IsFinite(ratio) ? ratio : 0, 0, 1);

    public static double ClampY(double y)
        => Math.Clamp(double.IsFinite(y) ? y : 0, 0, HomeCardLayout.MaxY);

    protected override Size MeasureCore(Size available)
    {
        var width = double.IsInfinity(available.Width) ? 1000 : available.Width;

        foreach (var child in Children)
        {
            if (_slots.ContainsKey(child))
                child.Measure(new Size(HomeCardLayout.CardWidth, HomeCardLayout.CardHeight));
        }

        return new Size(width, HomeCardLayout.CanvasHeight);
    }

    protected override void ArrangeCore(Rect content)
    {
        var maxX = Math.Max(0, content.Width - HomeCardLayout.CardWidth);

        foreach (var child in Children)
        {
            if (!child.IsVisible || !_slots.TryGetValue(child, out var slot))
                continue;

            var x = Math.Round(maxX * SlotRatio(slot.RatioX));
            var y = Math.Round(ClampY(slot.Y));
            child.Arrange(new Rect(x, y, HomeCardLayout.CardWidth, HomeCardLayout.CardHeight));
        }
    }

    private static double SlotRatio(double ratio) => ClampRatio(ratio);
}
