namespace Vibrant.UI.Platform;

/// <summary>
/// 托盘菜单里的一项。<see cref="Id"/> 是回调给应用层的标识，分隔线时留空。
///
/// <para>
/// 文字由应用层自己准备（含翻译）：框架不碰本地化，语言切换时应用重建一次菜单即可。
/// </para>
///
/// <para>
/// <see cref="Checked"/> 画成勾选状态（菜单里的开关项），<see cref="IsEnabled"/> 为 false 时
/// 整项变灰且点不动（状态行、当前不可用的操作）。托盘菜单是原生菜单，
/// 不走视觉树那套"禁用/勾选"的样式，只能在建菜单时把标志位带上。
/// </para>
/// </summary>
public sealed record TrayMenuItem(
    string Text,
    string Id,
    bool IsSeparator = false,
    bool Checked = false,
    bool IsEnabled = true)
{
    public static TrayMenuItem Separator { get; } = new(string.Empty, string.Empty, true);
}
