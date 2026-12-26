namespace VibrantbitLauncher.Localization.Translations;

/// <summary>
/// 词表：P2P 直连页（VibrancyLink）。键与源码 / XAML 里的中文**逐字一致**，
/// 含全角标点、「」、省略号「…」与行首空格；带动态值的句子用 {0} 占位。
/// </summary>
internal static class UiVibrancyLink
{
    public static void AddTo(Dictionary<string, string> d)
    {
        d["P2P 直连"] = "P2P direct";
        d["不装虚拟网卡、不用管理员；两端填同一个 V/ 联机码，直接打通。"] =
            "No virtual adapter, no admin rights. Both sides use the same V/ code and connect directly.";
        d["联机房间"] = "Multiplayer room";
        d["会合服务只负责把你们的地址互相介绍一次，游戏流量全程端到端加密、不经过它。默认自动使用内置服务，需要时也可自行填写同一个自定义地址；只有打洞直连，没有中继兜底。"] =
            "The rendezvous server only introduces the two of you once. Game traffic is end-to-end encrypted and never passes through it. The built-in service is used automatically; you may also enter the same custom address on both sides. Direct connection only — there is no relay fallback.";
        d["信令服务器"] = "Signaling server";
        d["我要当房主"] = "I'll be the host";
        d["我要当房客"] = "I'll be the guest";
        d["联机码"] = "Room code";
        d["联机码会自动生成。把联机码发给好友（如果改过信令服务器，就把地址一起发给他），两边都点启动；你在游戏里按 Esc → 对局域网开放，好友就能进。"] =
            "A room code is generated for you. Send the code to your friend (include the server address if you changed it), then both press Start. In game, press Esc → Open to LAN, and your friend can join.";
        d["自动生成，比如 V/ABCD-EFGH-JKLM-NPQR"] = "Generated automatically, e.g. V/ABCD-EFGH-JKLM-NPQR";
        d["重新生成"] = "Regenerate";
        d["复制联机码"] = "Copy code";
        d["把房主给的 V/ 联机码粘进来（整句粘贴也行，会自动认出 V/ 开头那一段）。启动后房间会自动出现在多人游戏列表里。"] =
            "Paste the V/ code from the host (a whole sentence is fine — the V/ part is picked out automatically). Once started, the room appears in your multiplayer list.";
        d["粘贴房主给你的 V/ 联机码"] = "Paste the V/ code from the host";
        d["粘贴"] = "Paste";
        d["启动直连"] = "Start direct connection";
        d["停止"] = "Stop";
        d["连接状态"] = "Connection status";
        d["本机入口"] = "Local entry";
        d["这个地址已经写进当前实例的服务器列表，进游戏打开多人游戏双击就能进。"] =
            "This address has been added to the current instance's server list. Open Multiplayer in game and double-click to join.";
        d["复制地址"] = "Copy address";
        d["打洞没能直连上"] = "Direct connection failed";
        d["你们之间可能有对称 NAT 或防火墙拦截直连，P2P 这条线没有中继兜底。切到「多人联机」页用 EasyTier，那条路带中继，对网络环境不挑。"] =
            "A symmetric NAT or firewall may be blocking the direct link, and P2P has no relay fallback. Switch to the Multiplayer page and use EasyTier instead — it has a relay and works on more networks.";
        d["改用 EasyTier 联机"] = "Switch to EasyTier";
        d["进房前要做的事"] = "Before you join";
        d["房主：启动直连 → 进游戏按 Esc → 对局域网开放。房客：启动直连 → 进游戏多人游戏列表双击房间。"] =
            "Host: start the direct connection → press Esc in game → Open to LAN. Guest: start the direct connection → double-click the room in the multiplayer list.";
        d["原版「对局域网开放」会强制正版验证，离线账户会被直接踢掉 —— 这也是直连成功后仍然连不进来的原因。这里装的是 LAN World Plug-n-Play（mcwifipnp）：它给开房界面加上「正版验证」三档开关、端口修改和 UPnP 映射，Fabric / Quilt / Forge / NeoForge 都支持。"] =
            "Vanilla's \"Open to LAN\" forces online-mode authentication, so offline accounts are kicked — which is why you can still fail to connect after the direct link is up. This installs LAN World Plug-n-Play (mcwifipnp): it adds a three-way online-mode switch, port editing and UPnP mapping to the LAN screen, and works on Fabric / Quilt / Forge / NeoForge.";
        d["原版「对局域网开放」会强制正版验证，离线账户进不去。用上面的卡片给实例装局域网联机模组（mcwifipnp），关掉正版验证。"] =
            "Vanilla \"Open to LAN\" enforces premium account checks and kicks offline accounts. Use the card above to install the LAN World Plug-n-Play mod (mcwifipnp) for the instance and turn that off.";
        d["两端必须都是 V/ 联机码。U/ 开头的 EasyTier / 陶瓦联机码用不了这条路 —— 请去「多人联机」页。"] =
            "Both sides must use a V/ code. U/ codes for EasyTier / Terracotta do not work here — go to the Multiplayer page instead.";
        d["未启动"] = "Not started";
        d["正在创建 P2P 房间…"] = "Creating the P2P room…";
        d["正在连接房间…"] = "Joining the room…";
        d["正在连接信令服务器…"] = "Connecting to the signaling server…";
        d["已进入房间，等待对方上线…"] = "In the room, waiting for the other player…";
        d["正在打洞直连…"] = "Punching a direct connection…";
        d["同玩一键开房"] = "One-click play together";
        d["房主生成一份同玩邀请（含 V/ 联机码、游戏版本与模组清单）发给朋友；朋友粘贴后会自动对比、补齐缺失模组，再直接连进房间。"] =
            "The host creates a play-together invite (V/ code, game version and mod list) and sends it to a friend. Pasting it compares setups, installs missing mods and joins the room automatically.";
        d["开房实例"] = "Host instance";
        d["选择要开房的实例"] = "Choose an instance to host";
        d["生成并复制邀请码"] = "Create & copy invite";
        d["同玩邀请"] = "Play invite";
        d["粘贴好友发来的 PARTY1- 同玩邀请码"] = "Paste the PARTY1- invite from your friend";
        d["补齐并加入"] = "Complete & join";
        d["生成邀请后记得启动直连；朋友加入时会自动把房间写进服务器列表。"] =
            "Start the direct connection after creating the invite. When your friend joins, the room is added to their server list automatically.";
        d["同玩配装对比"] = "Compare setups";
        d["先不加入"] = "Not now";
        d["补齐并连接"] = "Complete & connect";
        d["同玩邀请码已复制到剪贴板"] = "Play invite copied to clipboard";
        d["检测到缺失依赖"] = "Missing dependencies found";
        d["自动补全依赖"] = "Install dependencies";
        d["只装本体"] = "Install only this mod";
    }
}
