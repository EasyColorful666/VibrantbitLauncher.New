using System.Collections;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Xml;
using System.Xml.Linq;

namespace Vibrant.UI;

/// <summary>XAML 里一个属性的字符串值 → CLR 值。</summary>
internal static class XamlConvert
{
    public static object? Parse(string raw, Type type)
    {
        if (Environment.GetEnvironmentVariable("VUI_XAML_TRACE") == "1")
            Console.Error.WriteLine($"[xaml] {type.Name} <- {raw}");

        var text = raw.Trim();
        var target = Nullable.GetUnderlyingType(type) ?? type;

        if (target == typeof(string))
            return raw;

        if (target == typeof(bool))
            return text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1";

        if (target == typeof(double))
            return double.Parse(text, CultureInfo.InvariantCulture);

        if (target == typeof(float))
            return float.Parse(text, CultureInfo.InvariantCulture);

        if (target == typeof(int))
            return int.Parse(text, CultureInfo.InvariantCulture);

        if (target.IsEnum)
            return Enum.Parse(target, text, true);

        if (target == typeof(Color))
            return Color.Parse(text);

        if (target == typeof(Thickness))
        {
            var parts = text.Split(',', StringSplitOptions.TrimEntries);
            double P(int index) => double.Parse(parts[Math.Min(index, parts.Length - 1)], CultureInfo.InvariantCulture);

            return parts.Length switch
            {
                1 => new Thickness(P(0)),
                2 => new Thickness(P(0), P(1)),
                _ => new Thickness(P(0), P(1), P(2), P(3))
            };
        }

        if (target == typeof(GridLength))
            return Grid.ParseLength(text);

        if (target == typeof(CursorKind))
            return Enum.Parse(target, text, true);

        // 兜底：交给 TypeConverter
        var converter = System.ComponentModel.TypeDescriptor.GetConverter(target);
        if (converter.CanConvertFrom(typeof(string)))
            return converter.ConvertFromInvariantString(text);

        throw new InvalidOperationException($"无法把 \"{raw}\" 转成 {type.Name}");
    }

    /// <summary>运行时值（string / bool / int / double …）→ 目标类型。</summary>
    public static object? Coerce(object? value, Type type)
    {
        var target = Nullable.GetUnderlyingType(type) ?? type;

        if (value is null)
            return type.IsValueType ? null : null;

        if (target.IsInstanceOfType(value))
            return value;

        if (target == typeof(string))
            return Convert.ToString(value, CultureInfo.InvariantCulture);

        if (target == typeof(bool))
            return value switch
            {
                bool b => b,
                string s => s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1",
                _ => Convert.ToDouble(value, CultureInfo.InvariantCulture) != 0
            };

        if (target == typeof(int))
            return Convert.ToInt32(value, CultureInfo.InvariantCulture);

        if (target == typeof(double))
            return Convert.ToDouble(value, CultureInfo.InvariantCulture);

        if (target.IsEnum)
            return value is string text ? Enum.Parse(target, text, true) : Enum.ToObject(target, value);

        if (target == typeof(Color) && value is string hex)
            return Color.Parse(hex);

        return value;
    }
}

/// <summary>一次加载的上下文：控制器、命名域、节点归属。</summary>
internal sealed class XamlLoadContext
{
    public object? Controller { get; init; }

    public Dictionary<string, Element> Names { get; } = new(StringComparer.Ordinal);

    private static readonly Dictionary<string, Type> TypeCache = new(StringComparer.Ordinal);
    private static readonly List<Assembly> ExtraAssemblies = new();

    /// <summary>额外的程序集（自定义控件）。默认只扫 Vibrant.* 这几个。</summary>
    public static void RegisterAssembly(Assembly assembly)
    {
        if (!ExtraAssemblies.Contains(assembly))
        {
            ExtraAssemblies.Add(assembly);
            TypeCache.Clear();
        }
    }

    public static bool TryResolve(string name, out Type type)
    {
        lock (TypeCache)
        {
            if (TypeCache.Count == 0)
                BuildCache();

            return TypeCache.TryGetValue(name, out type!);
        }
    }

    public static Type Resolve(string name)
    {
        lock (TypeCache)
        {
            if (TypeCache.Count == 0)
                BuildCache();

            if (TypeCache.TryGetValue(name, out var cached))
                return cached;

            throw new InvalidOperationException($"XAML 里找不到类型 \"{name}\"。检查 xmlns，或调用 Xaml.RegisterAssembly。");
        }
    }

    private static void BuildCache()
    {
        var assemblies = new List<Assembly>
        {
            typeof(Element).Assembly,
            typeof(Xaml).Assembly
        };

        // 入口程序集引用了 Vibrant.UI.Fluent 但还没用到里面任何类型时，那个程序集
        // 根本还没被加载 —— 光扫 AppDomain 会找不到 TitleBar / Card。先把引用加载进来。
        var entry = Assembly.GetEntryAssembly();
        foreach (var reference in entry?.GetReferencedAssemblies() ?? [])
        {
            var name = reference.Name;
            if (name is null || !name.StartsWith("Vibrant", StringComparison.Ordinal))
                continue;

            try
            {
                Assembly.Load(reference);
            }
            catch
            {
                // 加载失败就算了，后面按名字找不到会给出明确报错
            }
        }

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            var name = assembly.GetName().Name;
            if (name is not null && (name.StartsWith("Vibrant", StringComparison.Ordinal) || name == "VibrantDemo"))
                assemblies.Add(assembly);
        }

        foreach (var assembly in ExtraAssemblies)
            assemblies.Add(assembly);

        foreach (var assembly in assemblies.Distinct())
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t is not null).Cast<Type>().ToArray();
            }

            foreach (var type in types)
            {
                if (!type.IsClass || type.IsAbstract || !typeof(Element).IsAssignableFrom(type))
                    continue;

                TypeCache.TryAdd(type.Name, type);
                TypeCache.TryAdd($"{type.Namespace}.{type.Name}", type);
            }
        }
    }
}

/// <summary>
/// XAML 物化器。只认自己的一套约定：
///
/// <list type="bullet">
/// <item>元素名 = 控件类型名（默认 xmlns 下自动在 Vibrant.* 程序集里找）</item>
/// <item>属性 = 同名可写属性；<c>Owner.Prop</c> = 静态 SetProp 附加属性</item>
/// <item><c>&lt;Border.Child&gt;</c> = 属性元素；集合属性直接塞子元素</item>
/// <item><c>x:Name</c> 进命名域，<c>x:Class</c> 忽略，<c>Classes</c> 进样式类</item>
/// <item>事件属性 <c>Click="OnStart"</c> → 控制器上同名方法</item>
/// </list>
/// </summary>
internal static class XamlParser
{
    public static Element Load(string xaml, XamlLoadContext context)
    {
        XDocument document;

        using (var reader = new StringReader(xaml))
        {
            document = XDocument.Load(reader, LoadOptions.SetLineInfo);
        }

        if (document.Root is null)
            throw new InvalidOperationException("XAML 没有根元素");

        return Materialize(document.Root, context, null);
    }

    public static Element Materialize(XElement node, XamlLoadContext context, object? dataContext)
    {
        var type = XamlLoadContext.Resolve(node.Name.LocalName);
        var element = CreateInstance(type);
        NameScopes.Register(element, context);

        if (dataContext is not null)
            element.DataContext = dataContext;

        var bindings = new List<(string Property, Binding Binding, PropertyInfo Info)>();

        // ---- 属性 ----
        foreach (var attribute in node.Attributes())
        {
            if (attribute.IsNamespaceDeclaration)
                continue;

            var name = attribute.Name.LocalName;

            if (attribute.Name.NamespaceName.Length > 0 && attribute.Name.LocalName is "Name" or "Class" or "Key")
            {
                if (name == "Name")
                    Register(context, attribute.Value, element);

                continue;
            }

            if (name == "Classes")
            {
                foreach (var cls in attribute.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    element.AddClass(cls);

                continue;
            }

            if (name.Contains('.'))
            {
                SetAttached(element, name, attribute.Value, node);
                continue;
            }

            if (attribute.Value.StartsWith('{') && attribute.Value.EndsWith('}'))
            {
                var inner = attribute.Value[1..^1].Trim();
                if (inner.StartsWith("Binding", StringComparison.Ordinal))
                {
                    var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                    if (property is not null)
                        bindings.Add((name, Binding.Parse(inner["Binding".Length..]), property));
                    continue;
                }

                if (inner.StartsWith("StaticResource", StringComparison.Ordinal))
                    continue; // 预留：资源字典

                continue;
            }

            SetProperty(element, type, name, attribute.Value, node);
        }

        // ---- 子节点 ----
        foreach (var child in node.Nodes())
        {
            switch (child)
            {
                case XComment:
                    continue;

                case XText text:
                {
                    var value = text.Value.Trim();
                    if (value.Length > 0)
                        SetTextContent(element, type, value);

                    continue;
                }

                case XElement childElement:
                {
                    if (childElement.Name.LocalName.Contains('.'))
                    {
                        ApplyPropertyElement(element, type, childElement, context);
                        continue;
                    }

                    AddContent(element, type, childElement, context);
                    continue;
                }
            }
        }

        element.InvalidateMeasure();

        // ---- 绑定最后挂：此时 ItemTemplate / 子元素已经就位 ----
        foreach (var (propertyName, binding, info) in bindings)
        {
            var expression = new BindingExpression(element, propertyName, binding, info);
            XamlBindingTable.Attach(element, expression);
            expression.Attach(element.ResolveDataContext());
        }

        return element;
    }

    private static Element CreateInstance(Type type)
    {
        var constructor = type.GetConstructors()
            .OrderBy(c => c.GetParameters().Length)
            .FirstOrDefault()
            ?? throw new InvalidOperationException($"{type.Name} 没有可用的构造函数");

        var parameters = constructor.GetParameters();
        var arguments = new object?[parameters.Length];

        for (var i = 0; i < parameters.Length; i++)
        {
            arguments[i] = parameters[i].HasDefaultValue
                ? parameters[i].DefaultValue
                : parameters[i].ParameterType.IsValueType
                    ? Activator.CreateInstance(parameters[i].ParameterType)
                    : null;
        }

        return (Element)constructor.Invoke(arguments);
    }

    private static void Register(XamlLoadContext context, string name, Element element)
        => context.Names[name] = element;

    private static void SetProperty(Element element, Type type, string name, string raw, XElement node)
    {
        var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (property is null)
        {
            if (WireEvent(element, type, name, raw, node))
                return;

            Trace(node, $"属性 {name} 在 {type.Name} 上不存在，已跳过");
            return;
        }

        if (!property.CanWrite)
        {
            Trace(node, $"属性 {name} 是只读的，已跳过");
            return;
        }

        try
        {
            property.SetValue(element, XamlConvert.Parse(raw, property.PropertyType));
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"{type.Name}.{name} = \"{raw}\" 解析失败：{ex.Message}", ex);
        }
    }

    /// <summary>
    /// <c>Click="OnStart"</c> → 控制器上的同名方法。事件签名能对上就传参数（例如
    /// <c>SelectionChanged="OnSelect"</c> 可以直接收 <c>int</c>），对不上就按无参调用。
    /// </summary>
    private static bool WireEvent(Element element, Type type, string name, string raw, XElement node)
    {
        var evt = type.GetEvent(name, BindingFlags.Public | BindingFlags.Instance);
        if (evt is null)
            return false;

        var controller = NameScopes.Find(element)?.Controller;
        if (controller is null)
        {
            Trace(node, $"{type.Name}.{name} 是事件，但没有控制器可挂");
            return true;
        }

        var method = controller.GetType().GetMethod(
            raw, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

        if (method is null)
        {
            Trace(node, $"控制器上没有方法 {raw}（{type.Name}.{name}）");
            return true;
        }

        var invoke = evt.EventHandlerType?.GetMethod("Invoke");
        if (invoke is null)
            return true;

        var target = Expression.Constant(controller);
        var parameters = invoke.GetParameters()
            .Select(p => Expression.Parameter(p.ParameterType, p.Name))
            .ToArray();

        var expected = method.GetParameters();

        MethodCallExpression call;
        if (expected.Length == 0)
        {
            call = Expression.Call(target, method);
        }
        else if (expected.Length == 1
                 && expected[0].ParameterType.IsAssignableFrom(element.GetType()))
        {
            // 事件本身没有参数（Click 之类）时，允许处理器收「发出事件的元素」：
            // 模板里的按钮靠它拿 DataContext 找到自己是哪一行。
            call = Expression.Call(target, method, Expression.Constant(element, expected[0].ParameterType));
        }
        else if (parameters.Length > 0
                 && expected[0].ParameterType.IsAssignableFrom(parameters[0].Type))
        {
            call = Expression.Call(target, method, parameters[0]);
        }
        else
        {
            Trace(node, $"{raw} 的参数和 {type.Name}.{name} 对不上，已跳过");
            return true;
        }

        evt.AddEventHandler(element, Expression.Lambda(evt.EventHandlerType!, call, parameters).Compile());
        return true;
    }

    private static void SetTextContent(Element element, Type type, string text)    {
        var property = type.GetProperty("Text", BindingFlags.Public | BindingFlags.Instance);
        if (property is { CanWrite: true } && property.PropertyType == typeof(string))
            property.SetValue(element, text);
    }

    private static void SetAttached(Element element, string qualified, string raw, XElement node)
    {
        var index = qualified.LastIndexOf('.');
        var ownerName = qualified[..index];
        var propertyName = qualified[(index + 1)..];

        var owner = XamlLoadContext.Resolve(ownerName);

        // 第二个参数可能是 int / double / 枚举（Dock、Dock 之类），按名字找签名而不是写死类型
        var method = owner.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .FirstOrDefault(m => m.Name == $"Set{propertyName}"
                                 && m.GetParameters().Length == 2
                                 && typeof(Element).IsAssignableFrom(m.GetParameters()[0].ParameterType));

        if (method is null)
        {
            Trace(node, $"附加属性 {qualified} 没有对应的静态 Set 方法，已跳过");
            return;
        }

        var parameterType = method.GetParameters()[1].ParameterType;
        method.Invoke(null, new[] { element, XamlConvert.Parse(raw, parameterType) });
    }

    private static void ApplyPropertyElement(Element element, Type type, XElement childElement, XamlLoadContext context)
    {
        var qualified = childElement.Name.LocalName;
        var index = qualified.LastIndexOf('.');
        var propertyName = qualified[(index + 1)..];

        var property = type.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        if (property is null)
        {
            Trace(childElement, $"{type.Name} 上没有属性 {propertyName}");
            return;
        }

        // DataTemplate：节点留着，每次建行时重新物化
        if (property.PropertyType == typeof(DataTemplate))
        {
            var templateNode = childElement.Elements().FirstOrDefault()
                               ?? throw new InvalidOperationException("DataTemplate 不能为空");

            // 两种写法都认：
            //   <ListView.ItemTemplate><DataTemplate><Border/></DataTemplate></ListView.ItemTemplate>
            //   <ListView.ItemTemplate><Border/></ListView.ItemTemplate>
            // 多出来的那层 <DataTemplate> 只是给人看的标记，物化时不能把它当控件去解析。
            if (templateNode.Name.LocalName == "DataTemplate")
                templateNode = templateNode.Elements().FirstOrDefault()
                               ?? throw new InvalidOperationException("DataTemplate 不能为空");

            property.SetValue(element, new DataTemplate
            {
                Node = templateNode,
                Context = context
            });

            return;
        }

        // 集合：<Grid.RowDefinitions><RowDefinition/>…</Grid.RowDefinitions>
        if (typeof(IList).IsAssignableFrom(property.PropertyType)
            && property.GetValue(element) is IList list)
        {
            // XAML 里显式写了集合，就以 XAML 为准：Grid 构造时补的那条默认行列要先清掉，
            // 否则会变成 [默认*, Auto, *] 这种多出一条轨道的错位。
            list.Clear();

            foreach (var itemNode in childElement.Elements())
            {
                var item = ItemInstance(itemNode, context);
                if (item is not null)
                    list.Add(item);
            }

            element.InvalidateMeasure();
            return;
        }

        // 单个子元素：<Border.Child><TextBlock/></Border.Child>
        var child = childElement.Elements().FirstOrDefault();
        if (child is null)
            return;

        if (typeof(Element).IsAssignableFrom(property.PropertyType))
        {
            var value = Materialize(child, context, element.DataContext);
            property.SetValue(element, value);

            // 属性元素（<TitleBar.Leading>、<Border.Child>…）也必须接上父链：
            // 命中测试要靠 Parent 往上找拖拽区，断了就会出现"这块区域点不动也拖不动"。
            value.Parent = element;

            element.InvalidateMeasure();
            return;
        }

        // 非元素、非模板的属性元素（如自定义属性对象）暂时不支持
        Trace(childElement, $"{type.Name}.{propertyName} 不支持属性元素写法");
    }

    /// <summary>RowDefinition / ColumnDefinition 这类"值对象"。</summary>
    private static object? ItemInstance(XElement node, XamlLoadContext context)
    {
        var type = ResolveValueType(node.Name.LocalName);
        if (type is null)
        {
            if (XamlLoadContext.TryResolve(node.Name.LocalName, out var elementType)
                && typeof(Element).IsAssignableFrom(elementType))
            {
                return Materialize(node, context, null);
            }

            return null;
        }

        var instance = CreateValue(type);

        foreach (var attribute in node.Attributes())
        {
            var property = type.GetProperty(attribute.Name.LocalName, BindingFlags.Public | BindingFlags.Instance);
            if (property is { CanWrite: true })
                property.SetValue(instance, XamlConvert.Parse(attribute.Value, property.PropertyType));
        }

        return instance;
    }

    private static object CreateValue(Type type)
    {
        var constructor = type.GetConstructors().OrderBy(c => c.GetParameters().Length).First();
        var parameters = constructor.GetParameters();
        var arguments = parameters.Select(p =>
            p.HasDefaultValue ? p.DefaultValue :
            p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();

        return constructor.Invoke(arguments);
    }

    private static Type? ResolveValueType(string name) => name switch
    {
        "RowDefinition" => typeof(RowDefinition),
        "ColumnDefinition" => typeof(ColumnDefinition),
        _ => null
    };

    private static void AddContent(Element element, Type type, XElement childElement, XamlLoadContext context)
    {
        var child = Materialize(childElement, context, element.DataContext);

        switch (element)
        {
            case Panel panel:
                panel.Add(child);
                return;
        }

        foreach (var name in new[] { "Child", "Content" })
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property is not { CanWrite: true } || !typeof(Element).IsAssignableFrom(property.PropertyType))
                continue;

            // 单子元素容器上写了第二个子元素，默认是"后者覆盖前者" —— 界面会静默少一块。
            // Avalonia 里 Border 也是单子元素，照抄 .axaml 时最容易踩这一脚，必须喊出来。
            if (property.GetValue(element) is Element existing)
            {
                Trace(childElement,
                    $"{type.Name} 只接受一个子元素，已丢弃第 2 个（原有 {existing.GetType().Name}）——"
                    + "把兄弟元素收进一个 StackPanel / Grid 里");
                return;
            }

            property.SetValue(element, child);
            return;
        }

        Trace(childElement, $"{type.Name} 不接受子元素，已跳过");
    }

    private static void Trace(XElement node, string message)
    {
        var line = node is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : 0;
        System.Diagnostics.Trace.WriteLine($"[xaml] 第 {line} 行：{message}");
    }
}

/// <summary>元素 → 绑定列表。DataContext 变化时靠它重新挂。</summary>
internal static class XamlBindingTable
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Element, List<BindingExpression>> Table = new();

    public static void Attach(Element element, BindingExpression expression)
    {
        var list = Table.GetValue(element, _ => new List<BindingExpression>());
        list.Add(expression);
    }

    public static bool TryGet(Element element, out List<BindingExpression> list)
        => Table.TryGetValue(element, out list!);
}
