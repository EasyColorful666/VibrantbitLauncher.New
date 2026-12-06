namespace Vibrant.UI;

/// <summary>
/// 文案钩子。界面里只写中文原文，应用在启动时把 <see cref="Transform"/> 指到自己的
/// 翻译函数（中文 → 英文），所有控件在排版 / 绘制时取到的就是译文。
///
/// <para>
/// 在绘制阶段过钩子、而不是在属性 setter 里替换，是为了让"同一份元素树"在语言切换后
/// 只要重建就能拿到新语言，也不会把原文覆盖掉（原文永远是 XAML 里写的那一份）。
/// </para>
/// </summary>
public static class TextTranslate
{
    /// <summary>中文原文 → 当前语言。为 null 时原样返回。</summary>
    public static Func<string, string>? Transform { get; set; }

    public static string Apply(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return text ?? string.Empty;

        return Transform?.Invoke(text) ?? text;
    }
}
