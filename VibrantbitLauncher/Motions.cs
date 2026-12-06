namespace VibrantbitLauncher;

/// <summary>
/// 动效档位。自绘框架的控件本来就有 100~250ms 的时间插值，
/// 这里只保存设置页选出来的三档，供需要"一次到位 / 播不播"的地方查询。
/// </summary>
public static class Motions
{
    /// <summary>Full / Reduced / Off。</summary>
    public static string Level { get; set; } = "Full";

    public static double Speed { get; set; } = 1;

    public static string PageTransition { get; set; } = "Slide";

    /// <summary>允许位移类动效（列表落定、页面滑入）。</summary>
    public static bool AllowMovement => Level == "Full";

    /// <summary>允许任何动画（含淡入淡出）。</summary>
    public static bool AllowAnimation => Level != "Off";
}
