namespace VibrantbitLauncher.Localization.Translations;

/// <summary>
/// 词表：语音聊天 / EasyTier 语音 / 文字聊天与语音房间状态。键与源码 / XAML 里的中文**逐字一致**，
/// 含全角标点、「」、省略号「…」；带动态值的句子用 {0} 占位。
/// </summary>
internal static class UiVoice
{
    public static void AddTo(Dictionary<string, string> d)
    {
        d["联机聊天"] = "Multiplayer chat";
        d["语音聊天与 EasyTier 文字聊天：两个独立频道，按需切换。"] =
            "Voice chat and EasyTier text chat: two independent channels, switch as needed.";
        d["语音聊天"] = "Voice chat";
        d["EasyTier 文字聊天"] = "EasyTier text chat";
        d["语音模式"] = "Voice mode";
        d["语音码直连：自己建房打洞，双方填同一个 V/ 语音码即可加密通话。EasyTier 虚拟网络：先在「多人」页与好友组网，不用语音码，直接和在线好友通话。"] =
            "Voice code direct: create your own room and punch through; both sides enter the same V/ voice code to talk over an encrypted link. EasyTier virtual network: connect with your friend on the Multiplayer page first — no voice code needed, just talk to everyone online.";
        d["语音码直连"] = "Voice code direct";
        d["EasyTier 虚拟网络"] = "EasyTier virtual network";
        d["EasyTier 语音"] = "EasyTier voice";
        d["语音帧直接走 EasyTier 虚拟网卡，单播给同一联机码的在线成员，不需要语音码，也不用打洞。先在「多人」页启动联机服务并与好友组网，再回到这里开始语音。"] =
            "Voice frames go directly over the EasyTier virtual adapter to online members on the same link code — no voice code, no hole punching. Start the multiplayer service on the Multiplayer page and connect with your friend first, then come back here to start voice.";
        d["开始语音通话"] = "Start voice call";
        d["联机服务未启动：先到「多人」页启动服务"] = "Multiplayer service is not running: start it on the Multiplayer page first";
        d["已进入虚拟网络（{0}）"] = "Joined the virtual network ({0})";
        d["正在加入虚拟网络，稍等片刻再开始语音。"] =
            "Joining the virtual network — try starting voice again in a moment.";
        d["EasyTier 联机服务未启动：先到「多人」页启动服务，再回来开语音。"] =
            "The EasyTier multiplayer service is not running. Start it on the Multiplayer page, then come back to start voice.";
        d["语音端口（{0}）被其他程序占用，无法开始语音。关掉占用端口的程序后重试。"] =
            "Voice port ({0}) is in use by another program, so voice cannot start. Close that program and try again.";
        d["麦克风或扬声器不可用：{0}"] = "Microphone or speakers unavailable: {0}";
        d["EasyTier 语音已就绪，等待好友加入…"] = "EasyTier voice is ready, waiting for friends to join…";
        d["EasyTier 语音已连接，{0} 位好友在线，直接说话就行。"] =
            "EasyTier voice connected; {0} friend(s) online. Just talk.";
        d["虚拟网络地址已变化，语音通话已停止，请重新开始。"] =
            "The virtual network address changed, so the voice call was stopped. Please start again.";
        d["EasyTier 联机服务已停止，语音通话已结束。"] =
            "The EasyTier multiplayer service stopped, so the voice call ended.";
        d["消息直接在 EasyTier 虚拟网卡上发给同一联机码的好友，不经过任何服务器。先在「多人」页启动联机服务并与好友组网，再回到这里聊天。"] =
            "Messages go straight to friends on the same link code over the EasyTier virtual adapter, with no server involved. Start the multiplayer service on the Multiplayer page and connect with your friend first, then come back here to chat.";
        d["我的昵称"] = "My nickname";
        d["留空则使用电脑用户名"] = "Leave blank to use your computer username";
        d["清空记录"] = "Clear history";
        d["还没有消息，发一句打个招呼吧。"] = "No messages yet — say hi!";
        d["输入消息后点右侧发送"] = "Type a message, then press Send";
        d["发送"] = "Send";
        d["我"] = "Me";
        d["好友"] = "Friend";
        d["玩家"] = "Player";
        d["{0} 人在线"] = "{0} online";
        d["我 · {0}"] = "Me · {0}";
        d["还没有好友在同一个虚拟网络里，等对方也启动联机服务后再发。"] =
            "No friend is in the same virtual network yet. Wait until they start the multiplayer service too.";
        d["文字聊天端口（{0}）被其他程序占用，暂时收不到消息。关掉占用端口的程序后重开本页即可。"] =
            "The chat port ({0}) is in use by another program, so messages cannot be received. Close that program and reopen this page.";
        d["EasyTier 联机服务未启动：先到「多人」页启动服务并与好友组网，这里才能收发消息。"] =
            "The EasyTier multiplayer service is not running. Start it on the Multiplayer page and connect with your friend first.";
        d["已进入虚拟网络（{0}），等待好友加入…"] =
            "Joined the virtual network ({0}). Waiting for friends to join…";
        d["已连接虚拟网络（{0}），{1} 位好友在线，直接发消息就行。"] =
            "Connected to the virtual network ({0}); {1} friend(s) online. Just start chatting.";
        d["独立语音核心：自建 V/ 语音房、单独打洞加密，不开游戏联机也能直接通话。"] =
            "A standalone voice core: create your own V/ voice room with its own hole punching and encryption. Talk without starting a game session.";
        d["语音房间"] = "Voice room";
        d["与游戏联机使用同一套信令地址，但语音码经独立凭据派生：在服务器上是另一个房间，自己打洞、自己加密，不和游戏联机抢槽位。声音全程端到端传输，不经过会合服务器。"] =
            "Uses the same signaling address as game multiplayer, but the voice code derives separate credentials: a different room on the server, its own hole punching and encryption, with no slot conflict. Audio is always end-to-end and never passes through the rendezvous server.";
        d["信令服务器"] = "Signaling server";
        d["留空使用默认，也可自填 wss:// 或 host:port"] = "Leave blank for default, or enter wss:// or host:port";
        d["我要当房主"] = "I'll be the host";
        d["我要当房客"] = "I'll be the guest";
        d["语音码会自动生成。把 V/ 语音码发给好友（改过信令服务器就把地址一起发给他），两边都点「启动语音房」就能直接说话；也可以在「P2P 直连」页填同一个码，两边各自独立工作。"] =
            "A voice code is generated for you. Send it to your friend (include the server address if you changed it), then both press Start voice room. You can also use the same code on the P2P direct page — the two rooms work independently.";
        d["语音码"] = "Voice code";
        d["自动生成，比如 V/ABCD-EFGH-JKLM-NPQR"] = "Generated automatically, e.g. V/ABCD-EFGH-JKLM-NPQR";
        d["重新生成"] = "Regenerate";
        d["复制语音码"] = "Copy voice code";
        d["把房主给的 V/ 语音码粘进来（整句粘贴也行，会自动认出 V/ 开头那一段）。启动后自动连麦，不用额外进任何房间。"] =
            "Paste the V/ voice code from the host (a whole sentence is fine — the V/ part is picked out automatically). Voice connects automatically after starting.";
        d["粘贴房主给你的 V/ 语音码"] = "Paste the V/ voice code from the host";
        d["粘贴"] = "Paste";
        d["启动语音房"] = "Start voice room";
        d["停止"] = "Stop";
        d["连接状态"] = "Connection status";
        d["通话控制"] = "Call controls";
        d["静音麦克风"] = "Mute mic";
        d["取消静音"] = "Unmute";
        d["关闭收听"] = "Deafen";
        d["恢复收听"] = "Undeafen";
        d["开启语音"] = "Enable voice";
        d["关闭语音"] = "Disable voice";
        d["收听音量"] = "Output volume";
        d["麦克风增益"] = "Mic gain";
        d["语音直连没能打洞成功：你们之间可能有对称 NAT 或防火墙拦截。语音这条线没有中继兜底，可以换个网络重试；游戏联机仍可照常用 EasyTier，不受影响。"] =
            "The voice direct link could not be established: a symmetric NAT or firewall may be blocking it. Voice has no relay fallback — try another network. Game multiplayer via EasyTier is unaffected.";
        d["独立核心说明"] = "About the standalone core";
        d["语音房和游戏联机房是两套平级的 P2P 核心：各自用 V/ 码派生不同的房间凭据、各自向会合服务报名、各自打洞并建立 AES-GCM 加密隧道。连游戏联机房不是前置条件。"] =
            "Voice rooms and game multiplayer rooms are two peer-to-peer cores of equal standing: each derives distinct room credentials from the V/ code, registers with the rendezvous server, punches through and builds its own AES-GCM encrypted tunnel. A game room is not required.";
        d["语音帧走不可靠数据报通道，迟到就丢、不重传，避免卡顿；内置自适应 VAD（静音不发包）、抖动缓冲与丢包补偿。20 ms 一帧，16 kHz 单声道。"] =
            "Voice frames use an unreliable datagram channel: late frames are dropped rather than retransmitted, avoiding lag. Includes adaptive VAD (no packets while silent), jitter buffering and packet-loss concealment. 20 ms frames, 16 kHz mono.";
        d["同一条 V/ 码可以同时填在「P2P 直连」和「语音聊天」里，两边互不串房；也支持填两个不同的码。切换页面不会断开正在进行的语音通话。"] =
            "The same V/ code can be used on both P2P direct and Voice chat without cross-talk, or you can use two different codes. Switching pages never disconnects an active call.";

        // 状态与通话提示（服务 / ViewModel / VoiceSession）
        d["未启动"] = "Not started";
        d["正在创建语音房间…"] = "Creating the voice room…";
        d["正在连接语音房间…"] = "Joining the voice room…";
        d["语音直连已建立，可以直接说话了。"] = "Voice direct link established — just talk.";
        d["对方已离开语音房。房间保持开启，等待重新连接…"] =
            "The other player left the voice room. Staying open and waiting for them to reconnect…";
        d["正在准备语音连接…"] = "Preparing voice connection…";
        d["正在重新连接语音…"] = "Reconnecting voice…";
        d["已进入语音房间，等待对方上线…"] = "In the voice room, waiting for the other player…";
        d["正在打洞建立语音直连…"] = "Punching a direct voice connection…";
        d["语音直连已建立（延迟 {0}）。"] = "Voice direct link established (latency {0}).";
        d["对方已离开语音房，正在等待重新连接…"] = "The other player left. Waiting for them to reconnect…";
        d["等了很久对方都没上线。请确认对方已经用同一个语音码进入房间。"] =
            "Waited a long time for the other player. Make sure they entered the room with the same voice code.";
        d["语音连接出错：{0}"] = "Voice connection error: {0}";
        d["当前系统暂不支持内置语音（Windows 可用）"] = "Built-in voice is not supported on this OS (Windows only)";
        d["你正在说话"] = "You are speaking";
        d["对方正在说话"] = "Other player is speaking";
        d["语音就绪（随直连自动开启）"] = "Voice ready (starts automatically with the direct link)";
        d["语音就绪（连上语音房自动开启）"] = "Voice ready (starts automatically when the voice room connects)";
        d["语音已连接 · 直接说话即可"] = "Voice connected · just talk";
        d["语音未启动"] = "Voice not started";
        d["语音已关闭"] = "Voice disabled";
        d["语音已开启 · 等待对方连入"] = "Voice on · waiting for the other player";
        d["直连已建立，点击「开启语音」加入通话"] = "Direct link established. Click Enable voice to join the call";
        d["等待对方重新连接…"] = "Waiting for the other player to reconnect…";
        d["已关闭收听（静音耳机）"] = "Deafened (playback muted)";
    }
}
