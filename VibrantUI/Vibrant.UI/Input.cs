namespace Vibrant.UI;

/// <summary>与平台无关的键。字符键只表达"按了哪个字母/数字"，实际字符由实体输入事件给出。</summary>
public enum Key
{
    None = 0,

    Back,
    Tab,
    Enter,
    Escape,
    Space,
    Left,
    Up,
    Right,
    Down,
    Home,
    End,
    Delete,
    PageUp,
    PageDown,
    Insert,

    A, B, C, D, E, F, G, H, I, J, K, L, M,
    N, O, P, Q, R, S, T, U, V, W, X, Y, Z,

    D0, D1, D2, D3, D4, D5, D6, D7, D8, D9,

    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,

    /// <summary>左 / 右 Shift 合并成一个（界面里不需要区分）。</summary>
    Shift,
    Control,
    Alt,
    Meta
}

public sealed class KeyEventArgs
{
    public Key Key { get; init; }

    public bool Shift { get; init; }
    public bool Control { get; init; }
    public bool Alt { get; init; }
    public bool Meta { get; init; }

    public bool IsHandled { get; set; }

    /// <summary>Ctrl / Cmd 的简写：macOS 上 Command 键等效于 Windows 的 Ctrl。</summary>
    public bool Primary => Control || Meta;
}

/// <summary>实体字符输入（已经过输入法转换）。</summary>
public sealed class TextInputEventArgs
{
    public string Text { get; init; } = string.Empty;

    public bool IsHandled { get; set; }
}
