using System.Runtime.ExceptionServices;

namespace Vibrant.UI;

/// <summary>
/// 把 <c>await</c> 之后的续体送回到窗口消息循环上。
///
/// <para>
/// 没有它的时候，一条 <c>await</c> 的续体恢复在线程池线程上，于是「后台拉完数据顺手改
/// ObservableCollection / 控件属性」这类代码全都在非 UI 线程跑。界面上多半能歪打正着地显示出来，
/// 但只要撞上 UI 线程正在遍历同一个集合（例如页面构造时填下拉框），就会抛
/// <c>Collection was modified; enumeration operation may not execute</c> —— 随机、难复现。
/// </para>
///
/// <para>
/// 装上之后语义与 Avalonia / WPF 一致：<c>await</c> 回来就在 UI 线程，改控件不必再手动
/// <c>Dispatcher.Post</c>。已经显式投递的代码也不会重复排队（<c>Post</c> 在 UI 线程上仍是下一帧执行，
/// 与原来一致）。
/// </para>
/// </summary>
public sealed class UiSynchronizationContext : SynchronizationContext
{
    private readonly Application _app;

    public UiSynchronizationContext(Application app) => _app = app;

    public override void Post(SendOrPostCallback d, object? state)
    {
        if (d is null)
            return;

        _app.Post(() => d(state));
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (d is null)
            return;

        // 已经在 UI 线程：同步执行，绝不能等待自己
        if (_app.IsUiThread)
        {
            d(state);
            return;
        }

        using var done = new ManualResetEventSlim(false);
        ExceptionDispatchInfo? error = null;

        _app.Post(() =>
        {
            try
            {
                d(state);
            }
            catch (Exception ex)
            {
                error = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                done.Set();
            }
        });

        // 超时说明消息循环已经停了（正在退出），此时再抛也无人处理，直接放弃等待
        done.Wait(TimeSpan.FromSeconds(30));
        error?.Throw();
    }

    public override SynchronizationContext CreateCopy() => this;
}
