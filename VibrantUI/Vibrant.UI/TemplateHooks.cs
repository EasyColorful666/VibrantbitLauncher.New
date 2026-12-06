namespace Vibrant.UI;

/// <summary>
/// 模板实例化钩子。行模板是在滚动过程中不断新建的，应用层的"主题刷子"
/// 需要每建一行就刷一次（框架没有样式选择器，颜色由应用代码统一给）。
/// </summary>
public static class TemplateHooks
{
    /// <summary>DataTemplate 每建出一个元素就调一次。</summary>
    public static Action<Element>? Materialized { get; set; }
}
