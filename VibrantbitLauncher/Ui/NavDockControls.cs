using Vibrant.UI;
using Vibrant.UI.Fluent;

namespace VibrantbitLauncher;

/// <summary>
/// 悬浮玻璃导航舱本体（现代工作台式的可停靠导航）。
/// 自己标成可交互：点在导航项之间的空隙 / 内边距上时，按下事件直接落到这里开始拖拽。
/// </summary>
public sealed class NavDockPane : Border
{
    private readonly Shell _owner;

    public NavDockPane(Shell owner)
    {
        _owner = owner;
        IsInteractive = true;
    }

    protected override void OnPointerPressed(PointerEventArgs e)
    {
        if (e.IsLeftButton)
            _owner.NavPointerDown(this, e);
    }

    protected override void OnPointerMoved(PointerEventArgs e) => _owner.NavPointerMove(this, e);

    protected override void OnPointerReleased(PointerEventArgs e) => _owner.NavPointerUp(this, e);
}

/// <summary>
/// 导航项：单击照旧切页；按住拖到窗口某一边松手，整个导航舱就停靠到那一边。
///
/// <para>
/// 必须自己标成可交互，否则按下事件会被外面标了可交互的 <see cref="NavDockPane"/> 吃掉 ——
/// 命中测试只找最近的可交互祖先，导航项的点击就没了。
/// </para>
/// </summary>
public sealed class DockNavItem : NavItem
{
    private readonly Shell _owner;

    public DockNavItem(Shell owner, string text) : base(text)
    {
        _owner = owner;
        IsInteractive = true;
    }

    protected override void OnPointerPressed(PointerEventArgs e)
    {
        if (e.IsLeftButton)
            _owner.NavPointerDown(this, e);

        base.OnPointerPressed(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e) => _owner.NavPointerMove(this, e);

    protected override void OnPointerReleased(PointerEventArgs e)
    {
        if (_owner.NavPointerUp(this, e))
        {
            // 这一次是拖拽松手，不算点击：撤销按下态，不触发切页
            CancelPress();
            return;
        }

        base.OnPointerReleased(e);
    }
}
