using System.Runtime.InteropServices;

namespace VibrantbitLauncher.Helpers;

/// <summary>
/// 把闲置的工作集还给系统。
///
/// <para>
/// 这不算"省内存"的正经手段 —— 页面并没有被释放，只是被换出物理内存，
/// 下次真正画图时再缺页读回来。但它解决的是另一个问题：启动器是常驻的，
/// 那些一次性用过的像素缓冲、字体位图、JIT 过的代码页会一直赖在工作集里，
/// 任务管理器上就一直是几十 MB。真正常驻的热数据只有界面这一屏，
/// 闲置时把冷页交出去，代价只是切回窗口时一次轻微的缺页。
/// </para>
///
/// <para>
/// 只在 Windows 上做（<c>SetProcessWorkingSetSize(-1,-1)</c> 的语义就是"尽量换出"）；
/// 其他平台交给内核的页回收策略，不做干预。
/// </para>
/// </summary>
internal static class MemoryTrim
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimum, IntPtr maximum);

    /// <summary>最近一次真正执行回收的时刻（连点/连续切页时不要反复做，缺页会抖）。</summary>
    private static long _lastTicks;

    /// <summary>
    /// 回收一次。<paramref name="minIntervalMs"/> 内的重复调用直接忽略。
    /// </summary>
    public static void Trim(int minIntervalMs = 0)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var now = Environment.TickCount64;
        if (minIntervalMs > 0 && now - Interlocked.Read(ref _lastTicks) < minIntervalMs)
            return;

        Interlocked.Exchange(ref _lastTicks, now);

        try
        {
            // 先把"没人引用但还挂在终结器队列上"的原生对象收干净：解码后的位图 / SKImage
            // 占的是 Skia 的原生内存，托管侧只有一个几十字节的包装，GC 看不到那几十 MB，
            // 不主动催的话要等下次内存压力才释放。封面缓存先清空，离开的页面才能失去最后引用。
            global::VibrantbitLauncher.CoverImages.Clear();

            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: false);
            GC.WaitForPendingFinalizers();

            // 字形缓存 / 资源缓存也在 Skia 的原生堆里，翻过几页之后能涨到好几 MB；
            // 闲置时倒掉，下次画字按需重建。
            try { SkiaSharp.SKGraphics.PurgeAllCaches(); } catch (Exception) { /* 腾不出来就算了 */ }

            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: false);
        }
        catch (Exception)
        {
            // 回收失败不影响界面
        }

        TrimWorkingSet();
    }

    /// <summary>
    /// 只把工作集换出去，不做 GC。闲置期间帧循环和后台线程还会零零星星碰几页内存，
    /// 刚回收完又会慢慢爬回十来 MB；闲着的时候隔一两秒轻量补一次，任务管理器上就一直是低位。
    /// </summary>
    public static void TrimWorkingSet()
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            // -1 / -1 是"由系统决定"的哨兵值，等价于 EmptyWorkingSet。
            SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }
        catch (Exception)
        {
            // 拿不到权限（被限制的会话）就算了，本来只是优化。
        }
    }
}
