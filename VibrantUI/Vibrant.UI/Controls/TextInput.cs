using SkiaSharp;

namespace Vibrant.UI;

/// <summary>
/// 文本输入框。单行 / 多行、密码掩码、选区、拖选、光标闪烁、输入法组合串、剪贴板快捷键。
///
/// <para>
/// 光标位置用"字符索引"而不是像素：缩放、换字体、换行之后索引不用重算，
/// 像素偏移每次绘制时从 <see cref="TextMetrics"/> 的累计宽度里查。
/// </para>
/// </summary>
public class TextBox : Element
{
    private string _text = string.Empty;
    private int _caret;
    private int _anchor;
    private bool _dragging;
    private bool _hovered;
    private double _caretBlink = 1;
    private double _scrollX;
    private double _scrollY;
    private double _focusProgress;
    private string _composition = string.Empty;

    private SKFont? _font;
    private float[]? _advances;
    private string? _metricsKey;
    private FontRunBuilder? _runBuilder;
    private double _runBuilderSize = -1;
    private List<TextRun[]>? _lineRuns;
    private string? _lineRunsKey;
    private TextRun[]? _compositionRuns;
    private string? _compositionRunsKey;
    private TextRun[]? _placeholderRuns;
    private string? _placeholderRunsKey;
    private readonly List<(int Start, int End)> _lines = new();

    public TextBox()
    {
        Focusable = true;
        IsInteractive = true;
        Cursor = CursorKind.IBeam;
        _lines.Add((0, 0));
    }

    public TextBox(string text) : this() => Text = text;

    public string Text
    {
        get => _text;
        set
        {
            var next = (value ?? string.Empty).Replace("\r", string.Empty);
            if (MaxLength > 0 && next.Length > MaxLength)
                next = next[..MaxLength];
            if (next == _text)
                return;

            _text = next;

            // 程序里回填文本时把光标与横向滚动一起归零：
            // 焦点不在这个框上时，光标没有理由留在末尾 —— 留着就会把长路径"卷"到只剩尾巴，
            // 界面上看到的是一截断掉的路由（比如只剩 "/minecraft"）。
            if (IsFocused)
            {
                _caret = Math.Clamp(_caret, 0, _text.Length);
            }
            else
            {
                _caret = 0;
                _scrollX = 0;
            }

            _anchor = _caret;
            _composition = string.Empty;
            AfterTextChanged();
            TextChanged?.Invoke(_text);
        }
    }

    /// <summary>占位提示。空文本时显示。</summary>
    public string PlaceholderText { get; set; } = string.Empty;

    public double FontSize { get; set; } = 14;

    public Thickness Padding { get; set; } = new(12, 7);

    public double CornerRadius { get; set; } = 6;

    /// <summary>用圆点遮住内容（密码框）。</summary>
    public bool IsPassword { get; set; }

    public char PasswordChar { get; set; } = '●';

    /// <summary>多行：Enter 换行而不是触发 <see cref="Submitted"/>。</summary>
    public bool Multiline { get; set; }

    public bool IsReadOnly { get; set; }

    public int MaxLength { get; set; }

    /// <summary>多行时的最小可见行数（不设 Height 时按这个算高度）。</summary>
    public int VisibleLines { get; set; } = 1;

    /// <summary>内容变化（每次按键都会触发）。</summary>
    public event Action<string>? TextChanged;

    /// <summary>单行按 Enter。</summary>
    public event Action? Submitted;

    public int CaretIndex => _caret;

    public bool HasSelection => _caret != _anchor;

    private string DisplayText => IsPassword ? new string(PasswordChar, _text.Length) : _text;

    private double LineHeight => Math.Round(FontSize * 1.45, 2);

    private double TextAreaWidth => Math.Max(0, Bounds.Width - Padding.Horizontal);

    private double TextAreaHeight => Math.Max(0, Bounds.Height - Padding.Vertical);

    private SKFont Font()
    {
        if (_font is not null && Math.Abs(_font.Size - FontSize) < 0.01)
            return _font;

        _font?.Dispose();
        _font = Fonts.CreateFont(FontSize);
        _metricsKey = null;
        _runBuilder = null;
        _runBuilderSize = -1;
        _lineRuns = null;
        _lineRunsKey = null;
        _compositionRuns = null;
        _compositionRunsKey = null;
        _placeholderRuns = null;
        _placeholderRunsKey = null;
        return _font;
    }

    /// <summary>按字号缓存的分段字体器（主字体缺字时回退系统字体）。</summary>
    private FontRunBuilder RunBuilder()
    {
        var font = Font();
        if (_runBuilder is not null && Math.Abs(_runBuilderSize - FontSize) < 0.01)
            return _runBuilder;

        _runBuilder = new FontRunBuilder(FontSize, false, font);
        _runBuilderSize = FontSize;
        return _runBuilder;
    }

    private float[] Advances()
    {
        var display = DisplayText;
        var key = $"{display}\u0001{FontSize:0.##}";
        if (_advances is not null && _metricsKey == key)
            return _advances;

        _advances = TextMetrics.Build(RunBuilder(), display);
        _metricsKey = key;
        return _advances;
    }

    private List<TextRun[]> LineRuns()
    {
        var display = DisplayText;
        var key = $"{display}\u0001{FontSize:0.##}";
        if (_lineRuns is not null && _lineRunsKey == key)
            return _lineRuns;

        var builder = RunBuilder();
        var result = new List<TextRun[]>(_lines.Count);
        foreach (var (start, end) in _lines)
            result.Add(end > start ? builder.Split(display.Substring(start, end - start)) : Array.Empty<TextRun>());

        _lineRuns = result;
        _lineRunsKey = key;
        return result;
    }

    private TextRun[] CompositionRuns()
    {
        var key = $"{_composition}\u0001{FontSize:0.##}";
        if (_compositionRuns is not null && _compositionRunsKey == key)
            return _compositionRuns;

        _compositionRuns = RunBuilder().Split(_composition);
        _compositionRunsKey = key;
        return _compositionRuns;
    }

    private TextRun[] PlaceholderRuns()
    {
        var text = TextTranslate.Apply(PlaceholderText);
        var key = $"{text}\u0001{FontSize:0.##}";
        if (_placeholderRuns is not null && _placeholderRunsKey == key)
            return _placeholderRuns;

        _placeholderRuns = RunBuilder().Split(text);
        _placeholderRunsKey = key;
        return _placeholderRuns;
    }

    private static void DrawRuns(RenderContext ctx, TextRun[] runs, double x, double baseline, Color color)
    {
        var cursor = x;
        foreach (var run in runs)
        {
            if (run.Text.Length > 0)
                ctx.DrawText(run.Text, cursor, baseline, run.Font, color);

            cursor += run.Width;
        }
    }

    private void AfterTextChanged()
    {
        RebuildLines();
        _metricsKey = null;
        _lineRuns = null;
        _lineRunsKey = null;
        UpdateLayout();
        EnsureCaretVisible();
    }

    private void RebuildLines()
    {
        _lines.Clear();
        var start = 0;
        for (var i = 0; i < _text.Length; i++)
        {
            if (_text[i] != '\n')
                continue;

            _lines.Add((start, i));
            start = i + 1;
        }

        _lines.Add((start, _text.Length));
    }

    // ===== 布局 =====

    protected override Size MeasureCore(Size available)
    {
        var builder = RunBuilder();
        var widest = 0f;
        foreach (var (start, end) in _lines)
        {
            if (end > start)
                widest = Math.Max(widest, builder.Measure(_text.Substring(start, end - start)));
        }

        var lines = Math.Max(1, Multiline ? Math.Max(VisibleLines, _lines.Count) : 1);
        var height = lines * LineHeight + Padding.Vertical;

        var width = double.IsInfinity(available.Width)
            ? Math.Max(180, widest + Padding.Horizontal + 8)
            : available.Width;

        return new Size(width, Math.Max(MinHeight, height));
    }

    protected override void ArrangeCore(Rect content)
    {
        EnsureCaretVisible();
        base.ArrangeCore(content);
    }

    // ===== 绘制 =====

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var focused = IsFocused;

        var background = theme.SurfaceAlt;
        var border = focused
            ? theme.Accent
            : _hovered ? theme.HairlineStrong : theme.HairlineStrong.Fade(0.85);

        if (!IsEnabled)
        {
            background = theme.SurfaceHover;
            border = theme.Hairline;
        }

        // 输入框是一块薄玻璃：底子是半透明的下沉色，上沿有一道高光，
        // 聚焦时靠描边变强调色，不靠加底色 —— 加底色会把光标衬得发飘。
        Glass.Paint(ctx, rect, CornerRadius, GlassSpec.Control(0.16), background);

        if (focused)
            ctx.StrokeRoundRect(rect.Inflate(2), CornerRadius + 2, theme.AccentSubtle, 2);

        ctx.StrokeRoundRect(rect, CornerRadius, border, 1);

        ctx.Push(0, 0);
        ctx.ClipRoundRect(rect, CornerRadius);

        var font = Font();
        var advances = Advances();
        var textColor = IsEnabled ? theme.TextPrimary : theme.TextDisabled;
        var baselineOffset = (LineHeight - (font.Metrics.Descent - font.Metrics.Ascent)) / 2 - font.Metrics.Ascent;

        var originX = Padding.Left - _scrollX;
        var originY = Padding.Top - _scrollY;

        // 选区
        if (HasSelection && IsEnabled)
        {
            var (selStart, selEnd) = Selection();
            var fill = focused ? theme.Accent.Fade(0.26) : theme.TextTertiary.Fade(0.22);

            for (var i = 0; i < _lines.Count; i++)
            {
                var (start, end) = _lines[i];
                var from = Math.Max(selStart, start);
                var to = Math.Min(selEnd, end);
                if (from >= to)
                    continue;

                var x1 = originX + advances[from];
                var x2 = originX + advances[to];
                var y = originY + i * LineHeight + 2;
                ctx.FillRect(new Rect(x1, y, Math.Max(1, x2 - x1), LineHeight - 4), fill);
            }
        }

        // 文本
        var lineRuns = LineRuns();
        for (var i = 0; i < _lines.Count; i++)
        {
            var (start, end) = _lines[i];
            if (end <= start || i >= lineRuns.Count)
                continue;

            var baseline = Math.Round(originY + i * LineHeight + baselineOffset);
            DrawRuns(ctx, lineRuns[i], originX, baseline, textColor);
        }

        // 输入法组合串：画在光标处，带下划线，不写进 Text
        var caretX = originX + advances[Math.Clamp(_caret, 0, advances.Length - 1)];
        var caretLine = LineOf(_caret);
        var caretTop = originY + caretLine * LineHeight;

        if (_composition.Length > 0)
        {
            var compRuns = CompositionRuns();
            var width = 0f;
            foreach (var run in compRuns)
                width += run.Width;

            DrawRuns(ctx, compRuns, caretX, Math.Round(caretTop + baselineOffset), textColor);
            ctx.StrokeLine(
                new Point(caretX, caretTop + LineHeight - 1),
                new Point(caretX + width, caretTop + LineHeight - 1),
                theme.TextPrimary,
                1);
        }

        // 占位
        if (_text.Length == 0 && _composition.Length == 0 && !string.IsNullOrEmpty(PlaceholderText))
        {
            DrawRuns(ctx, PlaceholderRuns(), originX, Math.Round(originY + baselineOffset), theme.TextTertiary);
        }

        // 光标
        if (focused && _caretBlink > 0.5 && IsEnabled)
        {
            ctx.FillRect(
                new Rect(Math.Round(caretX), Math.Round(caretTop + 2), 1.5, Math.Max(8, LineHeight - 4)),
                theme.TextPrimary);
        }

        ctx.Pop();

        DrawFocusRing(ctx, CornerRadius, -1);
    }

    // ===== 焦点 =====

    protected internal override void OnGotFocus()
    {
        _caretBlink = 1;
        UpdateImeCaret();
        RequestFrame();
        InvalidateRender();
    }

    protected internal override void OnLostFocus()
    {
        _composition = string.Empty;
        _dragging = false;
        InvalidateRender();
    }

    // ===== 鼠标 =====

    protected internal override void OnPointerEntered(PointerEventArgs e)
    {
        _hovered = true;
        InvalidateRender();
    }

    protected internal override void OnPointerExited(PointerEventArgs e)
    {
        _hovered = false;
        InvalidateRender();
    }

    protected internal override void OnPointerPressed(PointerEventArgs e)
    {
        if (!e.IsLeftButton || !IsEnabled)
            return;

        Focus();

        var index = IndexAt(e.Position);
        _caret = index;
        _anchor = e.ClickCount >= 3 ? 0 : index;
        if (e.ClickCount >= 3)
            _caret = _text.Length;
        else if (e.ClickCount == 2)
        {
            var (start, end) = WordAt(index);
            _anchor = start;
            _caret = end;
        }

        _dragging = true;
        _caretBlink = 1;
        EnsureCaretVisible();
        UpdateImeCaret();
        InvalidateRender();
    }

    protected internal override void OnPointerMoved(PointerEventArgs e)
    {
        if (!_dragging)
            return;

        _caret = IndexAt(e.Position);
        _caretBlink = 1;
        EnsureCaretVisible();
        UpdateImeCaret();
        InvalidateRender();
    }

    protected internal override void OnPointerReleased(PointerEventArgs e) => _dragging = false;

    protected internal override void OnPointerWheel(PointerEventArgs e)
    {
        if (!Multiline)
            return;

        var max = Math.Max(0, _lines.Count * LineHeight - TextAreaHeight);
        if (max <= 0)
            return;

        e.IsHandled = true;
        _scrollY = Math.Clamp(_scrollY - e.Delta.Y * LineHeight * 2, 0, max);
        InvalidateRender();
    }

    // ===== 键盘 =====

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        if (!IsEnabled)
            return;

        var shift = e.Shift;
        var primary = e.Primary;

        if (primary)
        {
            switch (e.Key)
            {
                case Key.A:
                    e.IsHandled = true;
                    _anchor = 0;
                    _caret = _text.Length;
                    InvalidateRender();
                    return;
                case Key.C:
                    e.IsHandled = true;
                    CopySelection();
                    return;
                case Key.X:
                    e.IsHandled = true;
                    CopySelection();
                    if (!IsReadOnly)
                        ReplaceSelection(string.Empty);
                    return;
                case Key.V:
                    e.IsHandled = true;
                    if (!IsReadOnly)
                        Paste();
                    return;
                case Key.Z:
                    e.IsHandled = true;
                    return;
            }
        }

        _caretBlink = 1;

        switch (e.Key)
        {
            case Key.Left:
                e.IsHandled = true;
                MoveCaret(shift ? _caret - 1 : Math.Min(_caret, _anchor), shift);
                break;
            case Key.Right:
                e.IsHandled = true;
                MoveCaret(shift ? _caret + 1 : Math.Max(_caret, _anchor), shift);
                break;
            case Key.Home:
                e.IsHandled = true;
                MoveCaret(_lines[LineOf(_caret)].Start, shift);
                break;
            case Key.End:
                e.IsHandled = true;
                MoveCaret(_lines[LineOf(_caret)].End, shift);
                break;
            case Key.Up when Multiline:
            case Key.Down when Multiline:
                e.IsHandled = true;
                MoveVertical(e.Key == Key.Up ? -1 : 1, shift);
                break;
            case Key.Back:
                e.IsHandled = true;
                if (!IsReadOnly)
                {
                    if (HasSelection)
                        ReplaceSelection(string.Empty);
                    else if (_caret > 0)
                    {
                        _anchor = _caret - 1;
                        ReplaceSelection(string.Empty);
                    }
                }
                break;
            case Key.Delete:
                e.IsHandled = true;
                if (!IsReadOnly)
                {
                    if (HasSelection)
                        ReplaceSelection(string.Empty);
                    else if (_caret < _text.Length)
                    {
                        _anchor = _caret + 1;
                        ReplaceSelection(string.Empty);
                    }
                }
                break;
            case Key.Enter:
                e.IsHandled = true;
                if (Multiline && !IsReadOnly)
                    InsertText("\n");
                else
                    Submitted?.Invoke();
                break;
            case Key.Tab:
                // 让全局焦点遍历处理
                break;
            default:
                return;
        }

        InvalidateRender();
    }

    protected internal override void OnTextInput(TextInputEventArgs e)
    {
        if (!IsEnabled || IsReadOnly || string.IsNullOrEmpty(e.Text))
            return;

        var text = e.Text;
        if (!Multiline)
            text = text.Replace("\n", string.Empty).Replace("\r", string.Empty);

        if (text.Length == 0)
            return;

        e.IsHandled = true;
        InsertText(text);
    }

    protected internal override void OnCompositionChanged(string text)
    {
        _composition = text ?? string.Empty;
        UpdateImeCaret();
        InvalidateRender();
    }

    private void MoveCaret(int index, bool keepAnchor)
    {
        _caret = Math.Clamp(index, 0, _text.Length);
        if (!keepAnchor)
            _anchor = _caret;

        EnsureCaretVisible();
        UpdateImeCaret();
    }

    private void MoveVertical(int direction, bool keepAnchor)
    {
        var line = LineOf(_caret);
        var target = Math.Clamp(line + direction, 0, _lines.Count - 1);

        // 保持视觉 x 不变：用当前行的像素偏移去目标行里重新定位
        var advances = Advances();
        var x = advances[Math.Clamp(_caret, 0, advances.Length - 1)];
        var (start, end) = _lines[target];
        var index = TextMetrics.HitTest(Slice(advances, start, end), x - advances[start]);
        MoveCaret(start + index, keepAnchor);
    }

    private static float[] Slice(float[] source, int start, int end)
    {
        var length = Math.Max(1, end - start + 1);
        var result = new float[length];
        Array.Copy(source, start, result, 0, Math.Min(length, source.Length - start));
        return result;
    }

    private int LineOf(int index)
    {
        for (var i = 0; i < _lines.Count; i++)
        {
            if (index >= _lines[i].Start && index <= _lines[i].End)
                return i;
        }

        return _lines.Count - 1;
    }

    private (int Start, int End) Selection()
        => _caret < _anchor ? (_caret, _anchor) : (_anchor, _caret);

    private (int Start, int End) WordAt(int index)
    {
        if (_text.Length == 0)
            return (0, 0);

        index = Math.Clamp(index, 0, _text.Length - 1);
        var start = index;
        var end = index;

        var isWord = char.IsLetterOrDigit(_text[index]) || _text[index] == '_';
        while (start > 0 && (char.IsLetterOrDigit(_text[start - 1]) || _text[start - 1] == '_') == isWord)
            start--;
        while (end < _text.Length && (char.IsLetterOrDigit(_text[end]) || _text[end] == '_') == isWord)
            end++;

        return (start, end);
    }

    private void InsertText(string value)
    {
        ReplaceSelection(value);
        _composition = string.Empty;
    }

    private void ReplaceSelection(string value)
    {
        var (start, end) = HasSelection ? Selection() : (_caret, _caret);

        if (MaxLength > 0)
        {
            var room = MaxLength - (_text.Length - (end - start));
            if (room <= 0)
                return;
            if (value.Length > room)
                value = value[..room];
        }

        _text = _text[..start] + value + _text[end..];
        _caret = start + value.Length;
        _anchor = _caret;
        AfterTextChanged();
        TextChanged?.Invoke(_text);
    }

    private void CopySelection()
    {
        if (!HasSelection)
            return;

        var (start, end) = Selection();
        Application.Current?.SetClipboardText(_text[start..end]);
    }

    private void Paste()
    {
        var clipboard = Application.Current?.GetClipboardText();
        if (string.IsNullOrEmpty(clipboard))
            return;

        if (!Multiline)
            clipboard = clipboard.Replace("\n", " ").Replace("\r", string.Empty);

        ReplaceSelection(clipboard);
    }

    private int IndexAt(Point position)
    {
        var advances = Advances();
        var line = Multiline
            ? Math.Clamp((int)((position.Y - Padding.Top + _scrollY) / LineHeight), 0, _lines.Count - 1)
            : 0;

        var (start, end) = _lines[line];
        var x = position.X - Padding.Left + _scrollX - advances[start];
        var index = TextMetrics.HitTest(Slice(advances, start, end), x);
        return Math.Clamp(start + index, 0, _text.Length);
    }

    private void EnsureCaretVisible()
    {
        var advances = Advances();
        var caretX = advances[Math.Clamp(_caret, 0, advances.Length - 1)];
        var width = TextAreaWidth;

        if (caretX - _scrollX > width - 4)
            _scrollX = caretX - width + 4;
        if (caretX - _scrollX < 0)
            _scrollX = caretX;

        _scrollX = Math.Max(0, _scrollX);

        if (!Multiline)
        {
            _scrollY = 0;
            return;
        }

        var line = LineOf(_caret);
        var top = line * LineHeight;
        var height = TextAreaHeight;

        if (top - _scrollY > height - LineHeight)
            _scrollY = top - height + LineHeight;
        if (top - _scrollY < 0)
            _scrollY = top;

        _scrollY = Math.Max(0, _scrollY);
    }

    private void UpdateImeCaret()
    {
        var advances = Advances();
        var x = Padding.Left - _scrollX + advances[Math.Clamp(_caret, 0, advances.Length - 1)];
        var y = Padding.Top - _scrollY + LineOf(_caret) * LineHeight;
        Application.Current?.ReportImeCaret(this, new Point(x, y + LineHeight));
    }

    public override bool Tick(double dt)
    {
        var alive = false;

        if (IsFocused && IsEnabled)
        {
            _caretBlink += dt;
            if (_caretBlink > 1.06)
                _caretBlink = 0;

            InvalidateRender();
            alive = true;
        }

        var targetFocus = IsFocused ? 1.0 : 0.0;
        if (Math.Abs(targetFocus - _focusProgress) > 0.01)
        {
            _focusProgress += (targetFocus - _focusProgress) * Math.Min(1, dt * 18);
            InvalidateRender();
            alive = true;
        }

        return alive;
    }
}

/// <summary>密码框：圆点掩码的输入框。</summary>
public class PasswordBox : TextBox
{
    public PasswordBox()
    {
        IsPassword = true;
    }

    public PasswordBox(string text) : this() => Text = text;
}
