namespace VibrantbitLauncher;

/// <summary>
/// UI 线程调度。业务层（服务 / 安装器 / 下载器）大量从后台线程更新状态，
/// 而自绘框架的元素只能在自己的线程上改。这里统一收口：
/// 后台线程一律 <see cref="Post"/>，需要等结果的用 <see cref="Invoke"/>。
/// </summary>
public static class Ui
{
    private static int _threadId = -1;

    /// <summary>
    /// 当前线程正处在一次「同步冲洗」里（没有消息循环时 <see cref="Application.Post"/>
    /// 会直接执行回调）。回调里若再判非 UI 线程又 Post 回来，就会无限递归 ——
    /// 真实案例是 Java 列表发布（<c>PublishJavaLists</c>）在离屏自检里把栈撑爆。
    /// </summary>
    [ThreadStatic] private static bool _flushing;

    public static void MarkUiThread() => _threadId = Environment.CurrentManagedThreadId;

    public static bool IsUiThread => _threadId < 0 || Environment.CurrentManagedThreadId == _threadId;

    public static void Post(Action action)
    {
        var app = Application.Current;
        if (app is null || _threadId < 0)
        {
            action();
            return;
        }

        if (IsUiThread || _flushing)
        {
            action();
            return;
        }

        _flushing = true;
        try
        {
            app.Post(action);
        }
        finally
        {
            _flushing = false;
        }
    }

    public static void Invoke(Action action)
    {
        if (IsUiThread)
        {
            action();
            return;
        }

        using var done = new ManualResetEventSlim(false);
        Exception? error = null;

        Post(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                done.Set();
            }
        });

        done.Wait(TimeSpan.FromSeconds(30));

        if (error is not null)
            throw error;
    }

    public static T Invoke<T>(Func<T> func)
    {
        T result = default!;
        Invoke(() => { result = func(); });
        return result;
    }

    public static Task InvokeAsync(Action action)
    {
        Post(action);
        return Task.CompletedTask;
    }

    public static Task<T> InvokeAsync<T>(Func<T> func) => Task.FromResult(Invoke(func));

    /// <summary>
    /// 给沿用旧写法的代码留的垫片：<c>Dispatcher.UIThread.Post(...)</c> 换成
    /// <c>Ui.Dispatcher.Post(...)</c> 即可，不必逐处改写成 if/else。
    /// </summary>
    public static UiDispatcher Dispatcher { get; } = new();
}

/// <summary>调度器形状的薄包装，只为让迁移过来的业务代码少改几行。</summary>
public sealed class UiDispatcher
{
    public bool CheckAccess() => Ui.IsUiThread;

    public void Post(Action action) => Ui.Post(action);

    public void Invoke(Action action) => Ui.Invoke(action);

    public Task InvokeAsync(Action action) => Ui.InvokeAsync(action);

    public Task InvokeAsync(Func<Task> func)
    {
        Ui.Post(() => _ = func());
        return Task.CompletedTask;
    }

    public Task<T> InvokeAsync<T>(Func<T> func) => Ui.InvokeAsync(func);
}
