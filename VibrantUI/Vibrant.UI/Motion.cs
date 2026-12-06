namespace Vibrant.UI;

/// <summary>
/// 动效总开关（框架层）。应用侧在设置变化时回写：
/// 性能模式 /「Off」档 → 全关；「Reduced」档 → 只留颜色过渡、取消位移。
/// 控件自带的 hover / press 颜色插值一直存在（不含运动，成本可忽略），
/// 这两个开关管的是所有位移类动效。
/// </summary>
public static class Motion
{
    /// <summary>允许任何动画（Off 档为 false）。</summary>
    public static bool AnimationEnabled = true;

    /// <summary>允许位移类动效（Reduced / Off 档为 false）。</summary>
    public static bool MovementEnabled = true;

    /// <summary>速度倍率（0.5~2），动效时长要除以它。</summary>
    public static double SpeedFactor = 1;

    /// <summary>
    /// 离屏自检 / 无头模式：任何进场动效直接落定，别留中间态。
    /// 截图只排一两次版就拍，播到一半的元素会以半透明出现在图里。
    /// </summary>
    public static bool Instant;
}
