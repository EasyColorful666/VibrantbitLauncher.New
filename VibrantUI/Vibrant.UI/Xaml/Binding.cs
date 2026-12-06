using System.Globalization;
using System.Reflection;

namespace Vibrant.UI;

public enum BindingMode
{
    /// <summary>源变 → 目标变（默认）。</summary>
    OneWay,

    /// <summary>双向：目标控件变了也写回源。</summary>
    TwoWay,

    /// <summary>只在加载时取一次。</summary>
    OneTime
}

/// <summary>
/// <c>{Binding Path=Name, Mode=TwoWay}</c>。
///
/// <para>
/// 只支持属性路径与 INotifyPropertyChanged —— 不做表达式、不做值转换器链。
/// 启动器里 90% 的绑定就是"把 ViewModel 的一个属性贴到控件上"，
/// 复杂逻辑写在 ViewModel 里比写在绑定表达式里更好调试。
/// </para>
/// </summary>
public sealed class Binding
{
    public string Path { get; set; } = string.Empty;

    public BindingMode Mode { get; set; } = BindingMode.OneWay;

    /// <summary>显式数据源；为空则用 DataContext。</summary>
    public object? Source { get; set; }

    /// <summary>格式化模板，如 <c>{0} GB</c>。</summary>
    public string? StringFormat { get; set; }

    /// <summary>取反（布尔绑定用）。</summary>
    public bool Invert { get; set; }

    /// <summary>解析 <c>{Binding ...}</c> 的内容（去掉花括号之后的部分）。</summary>
    public static Binding Parse(string body)
    {
        var binding = new Binding();
        var text = body.Trim();

        // 位置参数写法 {Binding Name} 与命名参数写法 {Binding Path=Name} 都收
        var parts = SplitArguments(text);

        foreach (var part in parts)
        {
            var trimmed = part.Trim();
            if (trimmed.Length == 0)
                continue;

            var split = trimmed.Split('=', 2);
            if (split.Length == 1)
            {
                if (binding.Path.Length == 0)
                    binding.Path = Unquote(trimmed);
                continue;
            }

            var key = split[0].Trim();
            var value = Unquote(split[1].Trim());

            switch (key.ToLowerInvariant())
            {
                case "path":
                    binding.Path = value;
                    break;
                case "mode":
                    binding.Mode = value.ToLowerInvariant() switch
                    {
                        "twoway" => BindingMode.TwoWay,
                        "onetime" => BindingMode.OneTime,
                        _ => BindingMode.OneWay
                    };
                    break;
                case "stringformat":
                    binding.StringFormat = value;
                    break;
                case "converter":
                    binding.Invert = value.Equals("Not", StringComparison.OrdinalIgnoreCase)
                                     || value.Equals("InverseBool", StringComparison.OrdinalIgnoreCase);
                    break;
                case "invert":
                    binding.Invert = value is "true" or "True" or "1";
                    break;
            }
        }

        return binding;
    }

    private static IEnumerable<string> SplitArguments(string text)
    {
        var current = new System.Text.StringBuilder();
        var quote = '\0';

        foreach (var ch in text)
        {
            if (quote != '\0')
            {
                if (ch == quote)
                    quote = '\0';
                else
                    current.Append(ch);
                continue;
            }

            if (ch is '"' or '\'')
            {
                quote = ch;
                current.Append(ch);
                continue;
            }

            if (ch == ',')
            {
                yield return current.ToString();
                current.Clear();
                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0)
            yield return current.ToString();
    }

    private static string Unquote(string value)
        => value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\''))
            ? value[1..^1]
            : value;
}

/// <summary>
/// 数据模板。XAML 里写成 <c>&lt;DataTemplate&gt;…&lt;/DataTemplate&gt;</c>，
/// 每次要建行时用同一段节点重新物化一次（节点留着，DOM 只有一份）。
/// </summary>
public sealed class DataTemplate
{
    internal System.Xml.Linq.XElement? Node { get; set; }

    internal XamlLoadContext? Context { get; set; }

    public Func<object?, Element>? Factory { get; set; }

    public DataTemplate() { }

    public DataTemplate(Func<object?, Element> factory) => Factory = factory;

    public Element Build(object? item)
    {
        if (Factory is not null)
            return Factory(item);

        if (Node is null || Context is null)
            return new TextBlock(item?.ToString() ?? string.Empty);

        var element = XamlParser.Materialize(Node, Context, item);
        TemplateHooks.Materialized?.Invoke(element);
        return element;
    }
}

/// <summary>一条已经挂上去的绑定。负责订阅、推送、写回。</summary>
internal sealed class BindingExpression
{
    private readonly Element _target;
    private readonly string _property;
    private readonly Binding _binding;
    private readonly PropertyInfo _propertyInfo;

    private object? _source;
    private bool _updating;
    private bool _attached;

    public BindingExpression(Element target, string property, Binding binding, PropertyInfo propertyInfo)
    {
        _target = target;
        _property = property;
        _binding = binding;
        _propertyInfo = propertyInfo;
    }

    public void Attach(object? dataContext)
    {
        Detach();

        _source = _binding.Source ?? dataContext;
        if (_source is null)
            return;

        if (_binding.Mode != BindingMode.OneTime && _source is System.ComponentModel.INotifyPropertyChanged npc)
        {
            npc.PropertyChanged += OnSourceChanged;
            _attached = true;
        }

        HookTarget();
        UpdateTarget();
    }

    public void Detach()
    {
        if (_attached && _source is System.ComponentModel.INotifyPropertyChanged npc)
            npc.PropertyChanged -= OnSourceChanged;

        _attached = false;
        UnhookTarget();
    }

    private void OnSourceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_binding.Path.Length > 0 && e.PropertyName is { Length: > 0 } name)
        {
            var root = _binding.Path.Split('.')[0];
            if (!string.Equals(root, name, StringComparison.Ordinal))
                return;
        }

        UpdateTarget();
    }

    private void HookTarget()
    {
        if (_binding.Mode != BindingMode.TwoWay)
            return;

        switch (_target)
        {
            case TextBox box:
                box.TextChanged += OnTargetTextChanged;
                break;
            case CheckBox check:
                check.Changed += OnTargetBoolChanged;
                break;
            case ComboBox combo:
                combo.SelectionChanged += OnTargetIndexChanged;
                break;
            case ListView list:
                list.SelectionChanged += OnTargetIndexChanged;
                break;
            case Slider slider:
                slider.ValueChanged += OnTargetDoubleChanged;
                break;
            case ToggleSwitch toggle:
                toggle.Toggled += OnTargetBoolChanged;
                break;
        }
    }

    private void UnhookTarget()
    {
        switch (_target)
        {
            case TextBox box:
                box.TextChanged -= OnTargetTextChanged;
                break;
            case CheckBox check:
                check.Changed -= OnTargetBoolChanged;
                break;
            case ComboBox combo:
                combo.SelectionChanged -= OnTargetIndexChanged;
                break;
            case ListView list:
                list.SelectionChanged -= OnTargetIndexChanged;
                break;
            case Slider slider:
                slider.ValueChanged -= OnTargetDoubleChanged;
                break;
            case ToggleSwitch toggle:
                toggle.Toggled -= OnTargetBoolChanged;
                break;
        }
    }

    private void OnTargetTextChanged(string value) => PushToSource(value);

    private void OnTargetBoolChanged(bool value) => PushToSource(value);

    private void OnTargetIndexChanged(int value) => PushToSource(value);

    private void OnTargetDoubleChanged(double value) => PushToSource(value);

    private void PushToSource(object? value)
    {
        if (_updating || _binding.Mode != BindingMode.TwoWay || _source is null)
            return;

        var targetType = MemberType(_source, _binding.Path) ?? typeof(object);
        var current = XamlConvert.Coerce(value, targetType);
        if (current is null && targetType.IsValueType)
            return;

        try
        {
            _updating = true;
            SetMember(_source, _binding.Path, current);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"绑定写回失败 {_binding.Path}: {ex.Message}");
        }
        finally
        {
            _updating = false;
        }
    }

    private void UpdateTarget()
    {
        if (_source is null)
            return;

        var value = ReadMember(_source, _binding.Path);

        if (_binding.Invert && value is bool flag)
            value = !flag;

        if (_binding.StringFormat is { Length: > 0 } format)
        {
            // XAML 里写 StringFormat={}{0:0}% 时，前面的 {} 只是"这串不是标记扩展"的转义前缀，
            // 不属于格式串。XAML 解析器不一定会剥，这里兜一层 —— 否则 string.Format
            // 会在 offset 1 处要求数字，把整个页面构造打断。
            if (format.StartsWith("{}", StringComparison.Ordinal))
                format = format[2..];

            try
            {
                value = string.Format(CultureInfo.InvariantCulture, format, value);
            }
            catch (FormatException)
            {
                // 格式串写错不该拖垮整页：退回原始值的文本，同时把问题写进 Trace。
                System.Diagnostics.Trace.WriteLine($"StringFormat 不合法：{format}");
                value = value?.ToString();
            }
        }

        var coerced = XamlConvert.Coerce(value, _propertyInfo.PropertyType);
        if (coerced is null && _propertyInfo.PropertyType.IsValueType)
            return;

        try
        {
            _updating = true;
            _propertyInfo.SetValue(_target, coerced);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"绑定失败 {_property}: {ex.Message}");
        }
        finally
        {
            _updating = false;
        }

        _target.InvalidateMeasure();
        _target.InvalidateRender();
    }

    internal static Type? MemberType(object source, string path)
    {
        object? current = source;
        Type? type = null;

        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current is null)
                return null;

            var property = current.GetType().GetProperty(part, BindingFlags.Public | BindingFlags.Instance);
            if (property is null)
                return null;

            type = property.PropertyType;
            current = property.GetValue(current);
        }

        return type;
    }

    internal static object? ReadMember(object source, string path)
    {
        object? current = source;

        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current is null)
                return null;

            var property = current.GetType().GetProperty(part, BindingFlags.Public | BindingFlags.Instance);
            if (property is null)
                return null;

            current = property.GetValue(current);
        }

        return current;
    }

    internal static void SetMember(object target, string path, object? value)
    {
        var parts = path.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return;

        object current = target;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            var next = current.GetType().GetProperty(parts[i])?.GetValue(current);
            if (next is null)
                return;

            current = next;
        }

        var last = current.GetType().GetProperty(parts[^1]);
        last?.SetValue(current, value);
    }
}
