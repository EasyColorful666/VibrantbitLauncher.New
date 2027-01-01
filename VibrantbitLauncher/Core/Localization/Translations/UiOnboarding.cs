namespace VibrantbitLauncher.Localization.Translations;

/// <summary>
/// 词表第十三块：首次使用欢迎页与三步快速设置。
/// 键 = 界面中文原文，逐字一致；<c>{0}</c> 为插值占位。
/// </summary>
internal static class UiOnboarding
{
    public static void AddTo(Dictionary<string, string> d)
    {
        // ===== 欢迎页 =====
        d["01 / 02"] = "01 / 02";
        d["开始使用"] = "Get started";

        // ===== 步骤条与底栏 =====
        d["游戏"] = "Game";
        d["个性化"] = "Personalize";
        d["上一步"] = "Back";
        d["跳过"] = "Skip";
        d["跳过这一步"] = "Skip this step";
        d["跳过引导"] = "Skip setup";
        d["下一步"] = "Next";
        d["进入启动器"] = "Enter launcher";

        // ===== 账户步 =====
        d["你用什么身份进游戏？"] = "Which identity will you play with?";
        d["选择一种添加方式：离线账户立刻能玩，微软账户与外置账户可进正版和第三方服务器。"] =
            "Choose how to add an account: offline works right away, while Microsoft and external accounts can join official and third-party servers.";
        d["已保存的账户"] = "Saved accounts";
        d["使用中"] = "In use";
        d["添加账户"] = "Add an account";
        d["输入一个玩家名，立刻就能开始；不需要密码，也随时可以补登正版账户。"] =
            "Enter a player name to start right away — no password needed, and you can add an official account later.";
        d["输入玩家名（3–16 位字母、数字或下划线）"] = "Player name (3–16 letters, digits or underscores)";
        d["创建并选用"] = "Create & use";
        d["玩家名需要 3–16 位字母、数字或下划线"] = "Player names must be 3–16 letters, digits or underscores";
        d["已创建离线身份：{0}"] = "Offline identity created: {0}";
        d["创建失败，请换一个玩家名再试"] = "Couldn't create it — try another player name";
        d["会打开浏览器，输入一次性代码完成登录；登录后就能进入正版服务器。"] =
            "A browser will open; enter the one-time code to finish signing in, then you can join official servers.";
        d["登录微软账户"] = "Sign in with Microsoft";
        d["正在登录…"] = "Signing in…";
        d["微软登录"] = "Microsoft sign-in";
        d["启动器会申请一个一次性代码，登录期间请保持这个窗口打开。"] =
            "The launcher will request a one-time code; keep this window open while signing in.";
        d["已登录微软账户：{0}"] = "Signed in with Microsoft: {0}";
        d["微软登录失败：{0}"] = "Microsoft sign-in failed: {0}";
        d["连接第三方认证服务器（如 LittleSkin），填服务器地址和账号密码。"] =
            "Connect to a third-party auth server (e.g. LittleSkin) with its address and your credentials.";
        d["认证服务器地址"] = "Auth server address";
        d["邮箱或用户名"] = "Email or username";
        d["登录外置账户"] = "Sign in to external account";
        d["请填写完整的服务器地址、邮箱和密码"] = "Fill in the server address, email and password";
        d["认证服务器没有返回可用账户"] = "The auth server returned no usable account";
        d["已登录外置账户：{0}"] = "Signed in with external account: {0}";
        d["外置登录失败：{0}"] = "External sign-in failed: {0}";

        // ===== 游戏步 =====
        d["准备好运行环境"] = "Set up the runtime";
        d["挑一个可用的 Java 和游戏目录；进启动器后就能直接安装版本、开始游戏。"] =
            "Choose a Java runtime and game folder. Once inside the launcher you can install a version and play.";
        d["Java 运行时"] = "Java runtime";
        d["（手动指定）"] = "(chosen manually)";
        d["Java 路径已更新"] = "Java path updated";
        d["浏览"] = "Browse";
        d["选择 java 可执行文件"] = "Choose the java executable";
        d["游戏目录"] = "Game folder";
        d["更换目录"] = "Change folder";
        d["选择游戏目录"] = "Select the game folder";

        // ===== 个性化步 =====
        d["定下你喜欢的样子"] = "Make it yours";
        d["先挑一套顺眼的，之后随时可以在「设置」里换回来。"] =
            "Pick something you like — you can always change it later in Settings.";
        d["明暗主题"] = "Appearance";
        d["亮色"] = "Light";
        d["暗色"] = "Dark";
        d["跟随系统"] = "Follow system";
        d["强调色"] = "Accent color";
        d["默认蓝"] = "Default blue";
        d["海洋青"] = "Ocean teal";
        d["森林绿"] = "Forest green";
        d["紫罗兰"] = "Violet";
        d["玫瑰粉"] = "Rose pink";
        d["落日橙"] = "Sunset orange";
        d["石榴红"] = "Garnet red";
        d["靛青蓝"] = "Indigo";
        d["启动器背景"] = "Launcher background";
        d["无"] = "None";
        d["草地"] = "Meadow";
        d["暮色"] = "Dusk";
        d["峡谷"] = "Ravine";
        d["雪原"] = "Snowfield";
        d["流光"] = "Flow";
    }
}
