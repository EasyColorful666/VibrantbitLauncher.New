namespace Vibrant.UI;

/// <summary>常用颜色常量（省得到处写 FromRgb）。</summary>
public static class Colors
{
    public static Color Transparent => new(0, 0, 0, 0);
    public static Color White => new(255, 255, 255, 255);
    public static Color Black => new(255, 0, 0, 0);
}

/// <summary>
/// Fluent 风格的设计 token。
///
/// <para>
/// 颜色值直接抄自 Avalonia 版 <c>Styles/AppTheme.axaml</c> + <c>Styles/Surfaces.axaml</c>，
/// 两个版本必须能并排放在一起看不出差别 —— 改这里等于改整个界面的长相。
/// 控件里的颜色都是每次绘制时读的，不需要重建。
/// </para>
/// </summary>
public sealed class Theme
{
    public static Theme Light { get; } = new()
    {
        Name = "Light",

        // 画布 / 纸面：Avalonia 版整窗是一张白纸（ShellInset=0），侧栏单独一条浅轨
        Canvas = Color.Parse("#FFFFFF"),
        Surface = Color.Parse("#FFFFFF"),
        SurfaceAlt = Color.Parse("#F8F9FB"),
        SurfaceHover = Color.Parse("#F0F2F6"),
        SurfacePressed = Color.Parse("#E6E9F0"),
        OverlaySurface = Color.Parse("#FFFFFF"),

        CanvasSubtle = Color.Parse("#F7F8FA"),
        Rail = Color.Parse("#F8F9FB"),
        HeaderBar = Color.Parse("#F2F3F6"),
        Sunken = Color.Parse("#F1F3F6"),
        CardSoft = Color.Parse("#FCFCFD"),

        TextPrimary = Color.Parse("#14171C"),
        TextSecondary = Color.Parse("#4A5158"),
        TextTertiary = Color.Parse("#8A8D93"),
        TextDisabled = Color.Parse("#B0B4BA"),
        Hairline = Color.Parse("#E8EAEF"),
        HairlineStrong = Color.Parse("#D9DDE4"),

        Accent = Color.Parse("#2F6BF0"),
        AccentHover = Color.Parse("#2559CE"),
        AccentPressed = Color.Parse("#1F4CB6"),
        AccentSubtle = Color.Parse("#142F6BF0"),
        FocusRing = Color.Parse("#2F6BF0"),
        OnAccent = Color.Parse("#FFFFFF"),

        Danger = Color.Parse("#D92D20"),
        DangerSubtle = Color.Parse("#14D92D20"),
        Success = Color.Parse("#14804A"),
        Warning = Color.Parse("#B54708"),

        Scrim = Color.Parse("#4D0B0E14"),
        Shadow = Color.Parse("#1A0B0E14"),
        SubtleHover = Color.Parse("#0F14171C"),
        SubtlePressed = Color.Parse("#1A14171C")
    };

    public static Theme Dark { get; } = new()
    {
        Name = "Dark",

        Canvas = Color.Parse("#101319"),
        Surface = Color.Parse("#151920"),
        SurfaceAlt = Color.Parse("#0C0F14"),
        SurfaceHover = Color.Parse("#171B22"),
        SurfacePressed = Color.Parse("#1E242D"),
        OverlaySurface = Color.Parse("#1B202A"),

        CanvasSubtle = Color.Parse("#12151B"),
        Rail = Color.Parse("#0C0F14"),
        HeaderBar = Color.Parse("#080A0E"),
        Sunken = Color.Parse("#1A1E26"),
        CardSoft = Color.Parse("#12161C"),

        TextPrimary = Color.Parse("#F2F4F7"),
        TextSecondary = Color.Parse("#B6BECD"),
        TextTertiary = Color.Parse("#8A93A3"),
        TextDisabled = Color.Parse("#666E7B"),
        Hairline = Color.Parse("#232833"),
        HairlineStrong = Color.Parse("#333A47"),

        Accent = Color.Parse("#4C8DFF"),
        AccentHover = Color.Parse("#5C99FF"),
        AccentPressed = Color.Parse("#3D7BEB"),
        AccentSubtle = Color.Parse("#1A4C8DFF"),
        FocusRing = Color.Parse("#4C8DFF"),
        OnAccent = Color.Parse("#0A0A0A"),

        Danger = Color.Parse("#FF99A4"),
        DangerSubtle = Color.Parse("#1AFF99A4"),
        Success = Color.Parse("#6CCB5F"),
        Warning = Color.Parse("#FCE100"),

        Scrim = Color.Parse("#8C000000"),
        Shadow = Color.Parse("#33000000"),
        SubtleHover = Color.Parse("#14FFFFFF"),
        SubtlePressed = Color.Parse("#22FFFFFF")
    };

    private static Theme _current = Light;

    public static Theme Current
    {
        get => _current;
        set
        {
            if (ReferenceEquals(_current, value))
                return;

            _current = value;
            Changed?.Invoke();
        }
    }

    /// <summary>主题切换后由 Application 订阅，整棵树重绘。</summary>
    public static event Action? Changed;

    public string Name { get; init; } = "Light";

    public bool IsDark => Name == "Dark";

    public Color Canvas { get; init; }
    public Color Surface { get; init; }

    /// <summary>次级面：侧栏轨道 / 浅底块。</summary>
    public Color SurfaceAlt { get; init; }

    public Color SurfaceHover { get; init; }
    public Color SurfacePressed { get; init; }

    /// <summary>弹层 / 对话框底色（比卡片再亮一点，或暗色下再深一点）。</summary>
    public Color OverlaySurface { get; init; }

    /// <summary>页内浅底块（空态、表头、分组底）。</summary>
    public Color CanvasSubtle { get; init; }

    /// <summary>侧栏轨道：比纸面暗半档，不用分割线也能读出"这是另一区"。</summary>
    public Color Rail { get; init; }

    /// <summary>标题栏底色（比侧栏再深半档，明暗都跟着走）。</summary>
    public Color HeaderBar { get; init; }

    /// <summary>下沉区：输入框底 / 列表底 / 代码块。</summary>
    public Color Sunken { get; init; }

    /// <summary>比卡片再浅一点的卡面（大面积卡片里嵌小卡时用）。</summary>
    public Color CardSoft { get; init; }

    public Color TextPrimary { get; init; }
    public Color TextSecondary { get; init; }
    public Color TextTertiary { get; init; }
    public Color TextDisabled { get; init; }
    public Color Hairline { get; init; }

    /// <summary>输入框 / 可交互控件描边。</summary>
    public Color HairlineStrong { get; init; }

    public Color Accent { get; internal set; }
    public Color AccentHover { get; internal set; }
    public Color AccentPressed { get; internal set; }

    /// <summary>强调色的低透明度底（选中项、标签）。</summary>
    public Color AccentSubtle { get; internal set; }

    public Color FocusRing { get; internal set; }

    /// <summary>
    /// 派生出一份换了强调色的主题（明暗底不动）。
    ///
    /// <para>
    /// 强调色是用户设置里的一项，明暗是另一项，两者互相独立 ——
    /// 直接在 <see cref="Light"/> / <see cref="Dark"/> 上改会污染共享的静态实例，
    /// 所以这里复制一份再改。派生色按同一套比例算：hover 压 85%、pressed 压 78%、
    /// 低透明度底取 8%。
    /// </para>
    /// </summary>
    public Theme WithAccent(Color accent)
    {
        var clone = (Theme)MemberwiseClone();
        clone.Accent = accent;
        clone.AccentHover = Scale(accent, 0.85);
        clone.AccentPressed = Scale(accent, 0.78);
        clone.AccentSubtle = new Color(20, accent.R, accent.G, accent.B);
        clone.FocusRing = accent;
        return clone;
    }

    private static Color Scale(Color color, double factor) => new(
        color.A,
        (byte)Math.Clamp(Math.Round(color.R * factor), 0, 255),
        (byte)Math.Clamp(Math.Round(color.G * factor), 0, 255),
        (byte)Math.Clamp(Math.Round(color.B * factor), 0, 255));
    public Color OnAccent { get; init; }
    public Color Danger { get; init; }
    public Color DangerSubtle { get; init; }
    public Color Success { get; init; }
    public Color Warning { get; init; }

    /// <summary>对话框背后的遮罩。</summary>
    public Color Scrim { get; init; }

    /// <summary>弹层阴影基色。</summary>
    public Color Shadow { get; init; }

    /// <summary>文字按钮的 hover 底色（叠加在卡片上，所以带透明度）。</summary>
    public Color SubtleHover { get; init; }

    public Color SubtlePressed { get; init; }

    // ===== 尺寸 token（与 Avalonia 版 AppTheme 同一套阶梯）=====

    /// <summary>控件圆角（按钮 / 输入框 / 标签）。</summary>
    public double RadiusS { get; init; } = 8;

    /// <summary>卡片 / 列表行 / 启动按钮。</summary>
    public double RadiusM { get; init; } = 12;

    /// <summary>纸面 / 浮层 / 分组卡。</summary>
    public double RadiusL { get; init; } = 20;

    /// <summary>胶囊圆角（分段选择 / 计数徽标）。</summary>
    public double RadiusPill { get; init; } = 999;

    /// <summary>页标题 30 / 20 / 16 / 14 / 12，严格 5 档。</summary>
    public double FontDisplay { get; init; } = 30;

    public double FontTitle { get; init; } = 20;
    public double FontSubtitle { get; init; } = 16;
    public double FontSection { get; init; } = 16;
    public double FontBody { get; init; } = 14;
    public double FontCaption { get; init; } = 12;

    /// <summary>页内边距：左右 40、上 32、下 36。</summary>
    public Thickness PagePadding { get; init; } = new(40, 32, 40, 36);

    /// <summary>标题栏高度。</summary>
    public double TitleBarHeight { get; init; } = 44;

    /// <summary>侧栏展开 / 收起宽度。</summary>
    public double SidebarWidth { get; init; } = 184;

    public double SidebarCompactWidth { get; init; } = 48;

    /// <summary>导航项高度。</summary>
    public double NavItemHeight { get; init; } = 40;
}
