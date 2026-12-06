namespace Vibrant.UI;

/// <summary>宽高，单位是逻辑像素（与 DPI 缩放无关）。</summary>
public readonly record struct Size(double Width, double Height)
{
    public static Size Empty => new(0, 0);

    public static Size Infinity => new(double.PositiveInfinity, double.PositiveInfinity);

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public bool IsInfinite => double.IsInfinity(Width) || double.IsInfinity(Height);

    public override string ToString() => $"{Width:0.##}x{Height:0.##}";
}

/// <summary>二维点。</summary>
public readonly record struct Point(double X, double Y)
{
    public static Point Zero => new(0, 0);

    public static Point operator +(Point a, Point b) => new(a.X + b.X, a.Y + b.Y);

    public static Point operator -(Point a, Point b) => new(a.X - b.X, a.Y - b.Y);

    public override string ToString() => $"({X:0.##}, {Y:0.##})";
}

/// <summary>矩形。布局里所有 <c>Bounds</c> 都相对**直接父级**的坐标系。</summary>
public readonly record struct Rect(double X, double Y, double Width, double Height)
{
    public static Rect Empty => new(0, 0, 0, 0);

    public double Right => X + Width;
    public double Bottom => Y + Height;
    public Size Size => new(Width, Height);
    public Point TopLeft => new(X, Y);
    public Point Center => new(X + Width / 2, Y + Height / 2);
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public bool Contains(Point p) => p.X >= X && p.X < X + Width && p.Y >= Y && p.Y < Y + Height;

    public bool Intersects(Rect other)
        => other.X < Right && other.Right > X && other.Y < Bottom && other.Bottom > Y;

    public Rect Deflate(Thickness t) => new(
        X + t.Left,
        Y + t.Top,
        Math.Max(0, Width - t.Left - t.Right),
        Math.Max(0, Height - t.Top - t.Bottom));

    public Rect Deflate(double uniform) => Deflate(new Thickness(uniform));

    public Rect Inflate(double amount)
        => new(X - amount, Y - amount, Width + amount * 2, Height + amount * 2);

    public Rect Offset(double dx, double dy) => new(X + dx, Y + dy, Width, Height);

    public Rect WithWidth(double width) => new(X, Y, width, Height);

    public Rect WithHeight(double height) => new(X, Y, Width, height);

    public override string ToString() => $"[{X:0.##},{Y:0.##} {Width:0.##}x{Height:0.##}]";
}

/// <summary>四边间距。</summary>
public readonly record struct Thickness(double Left, double Top, double Right, double Bottom)
{
    public static Thickness Zero => new(0, 0, 0, 0);

    public Thickness(double uniform) : this(uniform, uniform, uniform, uniform) { }

    public Thickness(double horizontal, double vertical) : this(horizontal, vertical, horizontal, vertical) { }

    public double Horizontal => Left + Right;
    public double Vertical => Top + Bottom;

    public static Thickness operator +(Thickness a, Thickness b)
        => new(a.Left + b.Left, a.Top + b.Top, a.Right + b.Right, a.Bottom + b.Bottom);
}

/// <summary>水平对齐。Stretch 会把元素拉到可用宽度。</summary>
public enum HAlign
{
    Left,
    Center,
    Right,
    Stretch
}

/// <summary>垂直对齐。</summary>
public enum VAlign
{
    Top,
    Center,
    Bottom,
    Stretch
}

/// <summary>32 位 ARGB 颜色。刻意不直接暴露 SKColor，绘制层再转换。</summary>
public readonly record struct Color(byte A, byte R, byte G, byte B)
{
    public static Color FromArgb(byte a, byte r, byte g, byte b) => new(a, r, g, b);

    public static Color FromRgb(byte r, byte g, byte b) => new(255, r, g, b);

    /// <summary>解析 <c>#RGB</c> / <c>#RRGGBB</c> / <c>#AARRGGBB</c>。</summary>
    public static Color Parse(string hex)
    {
        var s = hex.AsSpan().TrimStart('#');
        switch (s.Length)
        {
            case 6:
                return new Color(255, Hex(s[..2]), Hex(s[2..4]), Hex(s[4..6]));
            case 8:
                return new Color(Hex(s[..2]), Hex(s[2..4]), Hex(s[4..6]), Hex(s[6..8]));
            case 3:
                return new Color(255,
                    (byte)(Hex(s[..1]) * 17), (byte)(Hex(s[1..2]) * 17), (byte)(Hex(s[2..3]) * 17));
            default:
                throw new FormatException($"颜色格式不认识：{hex}");
        }

        static byte Hex(ReadOnlySpan<char> part)
        {
            byte value = 0;
            foreach (var c in part)
            {
                var digit = c switch
                {
                    >= '0' and <= '9' => c - '0',
                    >= 'a' and <= 'f' => c - 'a' + 10,
                    >= 'A' and <= 'F' => c - 'A' + 10,
                    _ => throw new FormatException($"非法十六进制字符：{c}")
                };
                value = (byte)(value * 16 + digit);
            }

            return value;
        }
    }

    /// <summary>按比例混合：<paramref name="t"/> 为 0 得到自己，为 1 得到 <paramref name="other"/>。</summary>
    public Color Blend(Color other, double t)
    {
        var k = Math.Clamp(double.IsNaN(t) ? 0 : t, 0, 1);
        return new Color(
            (byte)Math.Round(A + (other.A - A) * k),
            (byte)Math.Round(R + (other.R - R) * k),
            (byte)Math.Round(G + (other.G - G) * k),
            (byte)Math.Round(B + (other.B - B) * k));
    }

    public Color WithAlpha(byte alpha) => new(alpha, R, G, B);

    /// <summary>Alpha 乘上一个系数，用来做"半透明变体"。</summary>
    public Color Fade(double opacity) => new((byte)Math.Round(A * Math.Clamp(opacity, 0, 1)), R, G, B);

    public override string ToString() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";
}
