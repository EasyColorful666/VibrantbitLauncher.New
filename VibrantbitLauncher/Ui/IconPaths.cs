namespace VibrantbitLauncher;

/// <summary>界面用到的线稿图标（24×24 视框，SVG path）。</summary>
public static class IconPaths
{
    public const string Home = "M4 11 L12 4 L20 11 M6.5 9.5 V19 H17.5 V9.5 M10 19 V13.5 H14 V19";
    public const string Box = "M4 8 L12 4 L20 8 V16 L12 20 L4 16 Z M4 8 L12 12 L20 8 M12 12 V20";
    public const string Cube = "M12 3 L20 7.5 V16.5 L12 21 L4 16.5 V7.5 Z M4 7.5 L12 12 L20 7.5 M12 12 V21";
    /// <summary>叠层：安装页「不装加载器（原版）」的卡片图标。</summary>
    public const string Layers = "M12 4 L20 8 L12 12 L4 8 Z M4 12 L12 16 L20 12 M4 16 L12 20 L20 16";
    public const string Download = "M12 4 V15 M7.5 10.5 L12 15 L16.5 10.5 M4 19 H20";
    /// <summary>四宫格：对应原版下载中心「模组」的 AllApps 图标。</summary>
    public const string Apps = "M4 4 H11 V11 H4 Z M13 4 H20 V11 H13 Z M4 13 H11 V20 H4 Z M13 13 H20 V20 H13 Z";
    public const string Puzzle = "M9 4 H15 V7 A2 2 0 1 0 15 11 V15 H11 A2 2 0 1 0 7 15 V19 H4 V13 H7 A2 2 0 1 1 9 9 V4 Z";
    /// <summary>Fabric：官方标志是一块斜着织出来的布样，这里用菱形布样 + 交叉织纹表示。</summary>
    public const string Fabric = "M12.5 3 L21 12 L11.5 21 L3 12.5 Z M9 6.5 L17.5 15 M6.5 9.5 L14.5 18 M15.5 6.5 L7.5 15 M18 9.5 L9.5 18";

    /// <summary>
    /// 模组资源：三个方块 + 一个加号。
    /// 原来的拼图图标靠圆弧凸起表意，16px 描边下那两个凸起会糊成两个叠着的圈，
    /// 看着像"人"图标——换这个纯直线的形状，小尺寸也能一眼分清。
    /// </summary>
    public const string ModAdd = "M4 4 H11 V11 H4 Z M13 4 H20 V11 H13 Z M4 13 H11 V20 H4 Z M16.5 12.5 V20 M12.5 16.25 H20.5";
    /// <summary>
    /// 两个人：前面一个完整的人（头 + 肩），后面一个靠后半身。
    ///
    /// <para>
    /// 后面那个人的头**必须是完整圆**。早先用 <c>A3.2 3.2 0 0 1</c> 只画了半个弧，
    /// 缩到侧栏那 18px 上就成了一根突兀的 ")"，右边再接一截断开的肩线，
    /// 整颗图标看起来像画糊了。
    /// </para>
    /// </summary>
    public const string Users =
        "M9 3.8 A3.6 3.6 0 1 1 8.98 3.8 M2.6 20.4 C2.6 16.7 5.5 14.4 9 14.4 C12.5 14.4 15.4 16.7 15.4 20.4 "
        + "M17 3.4 A3 3 0 1 1 16.98 3.4 M17 14.2 C19.6 14.9 21.4 17 21.4 20.4";
    public const string User = "M12 4 A4 4 0 1 1 11.99 4 M4 20 C4 16.4 7.6 14 12 14 S20 16.4 20 20";
    public const string Gear = "M12 8.4 A3.6 3.6 0 1 1 11.99 8.4 M12 3 V5 M12 19 V21 M3 12 H5 M19 12 H21 M5.6 5.6 L7 7 M17 17 L18.4 18.4 M18.4 5.6 L17 7 M7 17 L5.6 18.4";
    public const string Play = "M8 5 L19 12 L8 19 Z";
    public const string Folder = "M3 7 H10 L12 9 H21 V18 H3 Z";
    public const string Refresh = "M20 12 A8 8 0 1 1 17.7 6.3 M20 4 V9 H15";
    public const string Plus = "M12 5 V19 M5 12 H19";
    public const string Trash = "M5 7 H19 M9 7 V4.5 H15 V7 M7.5 7 L8.5 20 H15.5 L16.5 7 M10.5 10.5 V16.5 M13.5 10.5 V16.5";
    public const string Check = "M4.5 9.2 L7.6 12.3 L13.5 6.4";
    public const string Search = "M10.5 4 A6.5 6.5 0 1 1 10.49 4 M15.5 15.5 L20 20";
    public const string Java = "M9 18 H15 M10 21 H14 M12 3 C9 6 15 8 12 12 M8 15 H16";
    public const string Clock = "M12 4 A8 8 0 1 1 11.99 4 M12 7.5 V12 L15 14";
    public const string Code = "M9 7 L4 12 L9 17 M15 7 L20 12 L15 17";
    public const string Page = "M6 3 H14 L19 8 V21 H6 Z M14 3 V8 H19";
    public const string Preview = "M2.5 12 C5 7.5 8.5 6 12 6 S19 7.5 21.5 12 C19 16.5 15.5 18 12 18 S5 16.5 2.5 12 Z M12 9 A3 3 0 1 1 11.99 9";
    public const string ArrowRight = "M9 5 L16 12 L9 19";
    public const string Cross = "M6 6 L18 18 M18 6 L6 18";
    public const string Globe = "M12 3 A9 9 0 1 1 11.99 3 M3.5 12 H20.5 M12 3 C8 7 8 17 12 21 C16 17 16 7 12 3";
    /// <summary>麦克风：话筒 + 支架 + 底座，与「多人」「P2P 直连」并列时的侧栏图标。</summary>
    public const string Mic = "M9 4 A3 3 0 0 1 15 4 V11 A3 3 0 0 1 9 11 Z M5.5 11 A6.5 6.5 0 0 0 18.5 11 M12 17.5 V21 M8.5 21 H15.5";

    public const string Chat = "M4 5.5 H20 V16 H12 L7.5 20 V16 H4 Z M8 9.5 H16 M8 12.5 H13.5";

    /// <summary>心形：资源概览页的收藏按钮。</summary>
    public const string Heart = "M12 20 C5.2 14.6 3 11.8 3 8.8 A4.7 4.7 0 0 1 12 6.4 A4.7 4.7 0 0 1 21 8.8 C21 11.8 18.8 14.6 12 20 Z";
    /// <summary>向上箭头出框：分享 / 复制链接。</summary>
    public const string Share = "M12 15 V4 M8 8 L12 4 L16 8 M5 13 V19 H19 V13";
    /// <summary>外链：在 Modrinth 打开。</summary>
    public const string External = "M14 4 H20 V10 M20 4 L11 13 M10 5 H5 V19 H19 V14";
}
