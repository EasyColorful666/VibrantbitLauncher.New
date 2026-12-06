using System.Reflection;
using System.Runtime.CompilerServices;

namespace Vibrant.UI;

/// <summary>
/// XAML 入口。支持的是一个**刻意做小**的子集，目标是"把现有 .axaml 机械改一下就能跑"，
/// 而不是实现 WPF / Avalonia 的整套标记语言：
///
/// <list type="bullet">
/// <item>元素 = 控件类型名，属性 = 同名可写属性，枚举 / 颜色 / Thickness / GridLength 直接写字符串</item>
/// <item>附加属性：<c>Grid.Row="1"</c>、<c>DockPanel.Dock="Top"</c>、<c>Canvas.Left="24"</c></item>
/// <item>属性元素：<c>&lt;Border.Child&gt;</c>、<c>&lt;Grid.RowDefinitions&gt;</c>（集合直接塞子元素）</item>
/// <item><c>x:Name</c> + <see cref="Find{T}"/>；<c>Classes="primary"</c> + <see cref="Element.HasClass"/></item>
/// <item>事件：<c>Click="OnStart"</c> → 控制器（通常是 code-behind）上的同名方法</item>
/// <item>绑定：<c>{Binding Name}</c>、<c>{Binding Path=Name, Mode=TwoWay}</c>、<c>Converter=Not</c>、<c>StringFormat=</c></item>
/// <item><c>&lt;DataTemplate&gt;</c>：给 ListView 用，每次建行重新物化</item>
/// </list>
///
/// <para>不支持：样式选择器、资源字典、控件模板、附加行为、多重绑定、值转换器链。</para>
/// </summary>
public static class Xaml
{
    /// <summary>默认命名空间（写了就会被忽略，类型按名字在 Vibrant.* 程序集里找）。</summary>
    public const string Namespace = "https://vibrantui.dev/xaml";

    /// <summary>注册自定义控件所在的程序集（默认只扫 Vibrant.* 与入口程序集）。</summary>
    public static void RegisterAssembly(Assembly assembly) => XamlLoadContext.RegisterAssembly(assembly);

    public static Element Load(string xaml, object? controller = null, object? dataContext = null)
    {
        var context = new XamlLoadContext { Controller = controller };
        var root = XamlParser.Materialize(
            System.Xml.Linq.XDocument.Parse(xaml, System.Xml.Linq.LoadOptions.SetLineInfo).Root
            ?? throw new InvalidOperationException("XAML 没有根元素"),
            context,
            dataContext);

        NameScopes.RegisterTree(root, context);

        if (dataContext is not null)
            SetDataContext(root, dataContext);

        return root;
    }

    public static Element LoadFile(string path, object? controller = null, object? dataContext = null)
        => Load(File.ReadAllText(path), controller, dataContext);

    /// <summary>从嵌入资源读（单文件发布时 XAML 要嵌进程序集）。</summary>
    public static Element LoadResource(Assembly assembly, string nameSuffix, object? controller = null, object? dataContext = null)
    {
        var name = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(nameSuffix, StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException($"程序集里没有以 {nameSuffix} 结尾的资源");

        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new FileNotFoundException($"读不到资源 {name}");

        using var reader = new StreamReader(stream);
        return Load(reader.ReadToEnd(), controller, dataContext);
    }

    /// <summary>按 <c>x:Name</c> 取控件。</summary>
    public static T? Find<T>(Element root, string name) where T : class
    {
        var context = NameScopes.Find(root);
        return context is not null && context.Names.TryGetValue(name, out var element) ? element as T : null;
    }

    /// <summary>
    /// 设置 ViewModel 并让整棵树的绑定重新挂一遍。
    /// 模板实例（自己带 DataContext 的子树）跳过。
    /// </summary>
    public static void SetDataContext(Element root, object? viewModel)
    {
        root.DataContext = viewModel;
        Rebind(root);
    }

    private static void Rebind(Element element)
    {
        if (XamlBindingTable.TryGet(element, out var bindings))
        {
            foreach (var binding in bindings)
                binding.Attach(element.ResolveDataContext());
        }

        foreach (var child in element.TraverseChildren)
        {
            if (child.DataContext is not null)
                continue;

            Rebind(child);
        }
    }
}

/// <summary>命名域：一棵树一份 x:Name 表。</summary>
internal static class NameScopes
{
    private static readonly ConditionalWeakTable<Element, XamlLoadContext> Owners = new();

    public static void RegisterTree(Element root, XamlLoadContext context)
    {
        Owners.Remove(root);
        Owners.Add(root, context);
    }

    public static void Register(Element element, XamlLoadContext context)
    {
        Owners.Remove(element);
        Owners.Add(element, context);
    }

    public static XamlLoadContext? Find(Element element)
        => Owners.TryGetValue(element, out var context) ? context : null;
}
