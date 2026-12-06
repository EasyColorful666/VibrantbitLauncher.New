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
            // -1 / -1 是"由系统决定"的哨兵值，等价于 EmptyWorkingSet。
            SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }
        catch (Exception)
        {
            // 拿不到权限（被限制的会话）就算了，本来只是优化。
        }
    }
}
