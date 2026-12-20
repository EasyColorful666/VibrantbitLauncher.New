namespace VibrantbitLauncher.Localization.Translations;

/// <summary>词表：启动页自定义布局（自定义卡片）与账户页卡片轮播。</summary>
internal static class UiHome
{
    public static void AddTo(Dictionary<string, string> d)
    {
        // ===== 启动页 · 顶部与操作 =====
        d["当前实例"] = "Current instance";
        d["未选择实例"] = "No instance selected";
        d["正在扫描…"] = "Scanning…";
        d["当前"] = "Current";
        d["提示"] = "Notice";
        d["总大小"] = "Total size";
        d["最近"] = "Recent";

        // ===== 启动页 · 实例列表与运行环境 =====
        d["左边挑一个实例，右边直接开始游戏。"] =
            "Pick an instance on the left and start playing right away.";
        d["重新扫描"] = "Rescan";
        d["全部实例"] = "All instances";
        d["添加"] = "Add";
        d["正在扫描实例…"] = "Scanning instances…";
        d["还没有实例，点右上角「添加」下载一个"] =
            "No instances yet — hit Add at the top right to download one";
        d["请先选择一个实例"] = "Select an instance first";
        d["启动游戏时使用这个 Java"] = "The game launches with this Java";

        // ===== 启动页 · 自定义卡片目录 =====
        d["时钟"] = "Clock";
        d["显示当前的时、分、秒与日期，每秒跟着走"] =
            "Hour, minute, second and date — ticking every second";
        d["快捷开关"] = "Quick toggles";
        d["自动登录、版本隔离、存档备份、背景动画四颗常用开关"] =
            "Four common switches: auto sign-in, version isolation, save backups, background animation";
        d["游玩时长"] = "Play time";
        d["累计玩过多久；游戏正在跑时实时显示这一局玩了多久"] =
            "Total time played, plus the live length of the current session";
        d["快速开始"] = "Quick launch";
        d["列出最近玩过的几个实例，点一下直接启动"] =
            "Recent instances, one click to launch";
        d["便签"] = "Note";
        d["记一句话或待办；点卡片上的编辑就能改"] =
            "Jot down a thought or a to-do; hit Edit on the card to change it";
        d["随机启动"] = "Random launch";
        d["不知道玩哪个时，从已装实例里随机挑一个直接启动"] =
            "Can't decide? Launch a random installed instance";
        d["显示 Minecraft 文件夹路径，一键打开它"] =
            "Shows the Minecraft folder path and opens it in one click";
        d["一眼看清当前用的 Java 与分配的内存，可直接跳到设置"] =
            "See the active Java and memory at a glance, and jump to Settings";

        // ===== 启动页 · 各卡片内文案 =====
        d["自动登录"] = "Sign in automatically";
        d["自动备份存档"] = "Back up worlds automatically";
        d["背景动画"] = "Animated background";
        d["累计游玩时长"] = "Total play time";
        d["当前没有正在运行的游戏"] = "No game is running right now";
        d["正在游玩 {0} · {1}"] = "Playing {0} · {1}";
        d["{0} 分钟"] = "{0} min";
        d["{0} 小时"] = "{0} h";
        d["{0} 小时 {1} 分"] = "{0} h {1} min";
        d["还没有可启动的版本"] = "No launchable versions yet";
        d["编辑"] = "Edit";
        d["点「编辑」写一条便签"] = "Click Edit to write a note";
        d["写点想记的东西，会一直留在这张卡片上。"] =
            "Write something to remember — it stays on this card.";
        d["写点什么…"] = "Write something…";
        d["保存便签失败"] = "Couldn't save the note";
        d["不知道玩哪个？交给运气，从已装实例里随机挑一个直接启动。"] =
            "Can't pick? Leave it to chance — launch a random installed instance.";
        d["随机挑中了 {0}"] = "Lucky pick: {0}";
        d["打开文件夹"] = "Open folder";
        d["打开设置"] = "Open settings";
        d["自动选择"] = "Auto";
        d["自动选择（已检测到 {0} 个）"] = "Auto ({0} detected)";
        d["启动时会自动挑一个能用的 Java"] = "A working Java is picked automatically at launch";
        d["{0} MB · 自动推荐"] = "{0} MB · auto";

        // ===== 账户页 =====
        d["管理启动游戏时使用的身份：微软正版、外置验证服务器，或一个离线名字"] =
            "Identities used to launch the game: Microsoft, external auth, or an offline name";
        d["还没有账户，从右边挑一种登录方式开始"] =
            "No accounts yet — pick a sign-in method on the right";
        d["上一个账户"] = "Previous account";
        d["下一个账户"] = "Next account";
        d["当前使用中"] = "Currently in use";
        d["未在使用"] = "Not in use";
        d["未命名账户"] = "Unnamed account";
        d["本机账户"] = "Local account";
        d["账户 ID · {0}"] = "Account ID · {0}";
        d["选一种登录方式，加进来的账户会出现在左边。"] =
            "New accounts show up on the left.";
        d["外置登录"] = "External login";
        d["用正版账号登录，支持换肤"] = "Sign in with a Microsoft account; skin changes supported";
        d["自建验证服务器（LittleSkin 等）"] = "Custom auth server (LittleSkin)";
        d["随便起个名字，不需要密码"] = "Pick any name, no password";
        d["离线账户进不了正版服务器。正版验证服请在「外置登录」里填自己的服务器地址。"] =
            "Offline accounts can't join official servers. For a custom auth server, fill in its address under External login.";
        d["头像加载失败"] = "Couldn't load avatar";

        // ===== 启动按钮小字 =====
        d["当前游戏："] = "Current game: ";

        // ===== 布局模式（启动页遮层罩） =====
        d["布局模式"] = "Layout mode";
        d["把底栏的控件拖进画布，按住卡片拖动换位置；退出不会保存本次改动"] =
            "Drag cards from the bar below into the canvas and drag a card to move it; Exit discards your changes";
        d["清空画布"] = "Clear canvas";
        d["画布还是空的，把底栏的卡片拖进来"] =
            "The canvas is empty — drag a card here from the bar below";
        d["可用控件"] = "Available cards";
        d["拖进画布添加；点一下也能直接放进空位"] =
            "Drag into the canvas to add; a click also drops it in a free spot";
        d["移除这张卡片"] = "Remove this card";
        d["退出"] = "Exit";
        d["保存"] = "Save";
        d["布局已保存"] = "Layout saved";
        d["启动页布局"] = "Launch page layout";
        d["进入布局模式"] = "Enter layout mode";
        d["在启动页上盖一层遮层罩来编辑：从底栏把卡片拖进画布、按住卡片拖动换位置，点右下角保存生效"] =
            "Edits happen under a mask over the launch page: drag cards from the bottom bar into the canvas, drag a card to move it, and hit Save at the bottom right to apply";

        // ===== 设置 · 自定义布局 =====
        d["自定义布局"] = "Custom layout";
        d["自定义卡片"] = "Custom cards";
        d["勾上的卡片会按添加顺序排在启动页中间；左上的当前身份、右上的当前实例与底部按钮保持不动。回到启动页即可看到变化。"] =
            "Ticked cards appear in the middle of the launch page in the order added; the identity card, current instance and bottom buttons stay put. Switch back to the launch page to see them.";
        d["布局操作"] = "Layout actions";
        d["恢复推荐布局"] = "Restore suggested layout";
        d["时钟、游玩时长、快速开始三张常用卡片"] =
            "Clock, Play time and Quick launch — three handy cards";
        d["恢复推荐"] = "Restore";
        d["清空卡片"] = "Clear cards";
        d["启动页中间一块不留，只剩顶部两块与底部按钮"] =
            "Leave the middle empty, keeping only the two top cards and the buttons";
        d["清空"] = "Clear";
        d["便签内容"] = "Note text";
        d["显示在便签卡片上的文字，留空则显示提示语"] =
            "Shown on the Note card; leave empty to show the hint";
        d["便签已保存"] = "Note saved";
        d["已恢复推荐布局"] = "Suggested layout restored";
        d["已清空自定义卡片"] = "Custom cards cleared";
    }
}
