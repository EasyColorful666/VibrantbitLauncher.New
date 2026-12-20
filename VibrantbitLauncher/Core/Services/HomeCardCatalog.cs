namespace VibrantbitLauncher.Services;

/// <summary>
/// 启动页「自定义布局」里一张预设卡片的说明。
/// <para><see cref="Id"/> 写进 <see cref="AppSettings.HomeCustomCards"/>，必须保持稳定（不要改字）。</para>
/// </summary>
public sealed record HomeCardPreset(string Id, string Name, string Description, string Icon, string Keywords);

/// <summary>
/// 启动页中间可添加的预设卡片目录。
/// 设置页按这份目录列出开关，启动页按 id 还原成真正的卡片；两处共用同一份 id，避免对不上。
/// </summary>
public static class HomeCardCatalog
{
    public const string Clock = "clock";
    public const string QuickToggle = "quick-toggle";
    public const string PlayTime = "play-time";
    public const string QuickStart = "quick-start";
    public const string Note = "note";
    public const string RandomLaunch = "random-launch";
    public const string Folder = "folder";
    public const string Environment = "environment";

    /// <summary>全部预设。顺序就是设置页里列出的顺序。</summary>
    public static readonly IReadOnlyList<HomeCardPreset> All = new[]
    {
        new HomeCardPreset(Clock, "时钟",
            "显示当前的时、分、秒与日期，每秒跟着走",
            "M12 4 A8 8 0 1 1 11.99 4 M12 7.5 V12 L15 14.5",
            "时钟 时间 日期 表 clock time"),

        new HomeCardPreset(QuickToggle, "快捷开关",
            "自动登录、版本隔离、存档备份、背景动画四颗常用开关",
            "M4 7 H20 M4 17 H20 M8 4 V10 M16 14 V20",
            "快捷 开关 自动登录 版本隔离 备份 背景 动画 switch"),

        new HomeCardPreset(PlayTime, "游玩时长",
            "累计玩过多久；游戏正在跑时实时显示这一局玩了多久",
            "M6 4 H18 M6 20 H18 M7 4 C7 9 12 10 12 12 C12 14 17 15 17 20 M17 4 C17 9 12 10 12 12 C12 14 7 15 7 20",
            "游玩 时长 游戏时间 累计 playtime"),

        new HomeCardPreset(QuickStart, "快速开始",
            "列出最近玩过的几个实例，点一下直接启动",
            "M13 3 L5 14 H11 L10 21 L19 10 H13 Z",
            "快速 开始 最近 启动 实例 quickstart"),

        new HomeCardPreset(Note, "便签",
            "记一句话或待办；点卡片上的编辑就能改",
            "M6 4 H15 L19 8 V20 H6 Z M14 4 V9 H19 M9 13 H16 M9 17 H14",
            "便签 备忘录 笔记 待办 note"),

        new HomeCardPreset(RandomLaunch, "随机启动",
            "不知道玩哪个时，从已装实例里随机挑一个直接启动",
            "M5 5 H19 V19 H5 Z M9 9 H9.01 M15 9 H15.01 M12 12 H12.01 M9 15 H9.01 M15 15 H15.01",
            "随机 启动 抽一个 手气 random"),

        new HomeCardPreset(Folder, "游戏目录",
            "显示 Minecraft 文件夹路径，一键打开它",
            "M3 7 H10 L12 9 H21 V18 H3 Z",
            "游戏 目录 文件夹 路径 打开 folder"),

        new HomeCardPreset(Environment, "运行环境",
            "一眼看清当前用的 Java 与分配的内存，可直接跳到设置",
            "M7 7 H17 V17 H7 Z M4 10 H7 M4 14 H7 M17 10 H20 M17 14 H20 M10 4 V7 M14 4 V7 M10 17 V20 M14 17 V20",
            "运行环境 Java 内存 设置 概览 environment"),
    };

    /// <summary>一键「恢复推荐布局」时放回的三张常用卡片。</summary>
    public static readonly IReadOnlyList<string> Recommended = new[] { Clock, PlayTime, QuickStart };

    public static HomeCardPreset? Find(string? id)
        => string.IsNullOrEmpty(id) ? null : All.FirstOrDefault(p => p.Id == id);
}
