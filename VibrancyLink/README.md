# VibrancyLink

可移植的 P2P 联机核心（打洞直连）：为 Minecraft 局域网联机而生，也可以承载任何
「两端之间要一条 TCP 式可靠字节流」的场景。MIT 许可，见 `LICENSE.txt`。

## 特性

- **零外部依赖**：纯 BCL（System.Net / System.Security.Cryptography），一个 NuGet 包都不用。
- **无需管理员、无虚拟网卡**：纯用户态 UDP 打洞 + 自研可靠流，不像 EasyTier/ZeroTier 要建 TUN。
- **打洞直连，没有中继**：信令服务器只交换地址候选，游戏流量不经过任何第三方。
  内置 NAT-PMP / UPnP 自动开端口（1:1 映射）降低对称 NAT 门槛；运营商级 CGNAT 等仍打不通时由宿主兜底 —— 本项目内提示切回 EasyTier 联机。
- **端到端加密**：AES-256-GCM；房间口令（PSK）由联机码派生，信令服务器只接触
  房间 ID 与鉴权 token，接触不到 PSK。
- **自研可靠流**：选择重传 ARQ（累积确认 + 64 位选择位图），带心跳探测延迟与判死。

## 联机码

`V/ABCD-EFGH-JKLM-NPQR` —— base-34（0-9A-Z 去 I/O）、16 位、4-4-4-4 分组、数值整除 7 做校验。
与 EasyTier / 陶瓦的 `U/` 码**算法同源但前缀与派生不同**，互不通用，不会串网。

凭据派生：128 位数值 → HKDF-SHA256 → 房间 token（16B，信令用）+ PSK（32B，隧道用）。

## 组成

| 文件 | 职责 |
|------|------|
| `src/VRoomCode.cs` | `V/` 联机码：生成 / 宽容解析 / HKDF 派生 |
| `src/Hkdf.cs` | HKDF-SHA256 最小实现 |
| `src/TunnelCrypto.cs` | 握手（HELLO/AUTH）+ 逐包 AES-GCM 加解密 |
| `src/ReliableStream.cs` | 可靠有序流（ARQ + 心跳判死），继承 `Stream` |
| `src/UdpPunchTunnel.cs` | UDP 打洞 + 建立后的收发环 |
| `src/StunClient.cs` | 用打洞同一个 UDP socket 查询公网映射（RFC 5389） |
| `src/PortMapping.cs` | NAT-PMP / UPnP IGD 自动开端口，为对称 NAT 提供固定 1:1 入口 |
| `src/SignalingClient.cs` | 信令客户端：按地址自动选 WebSocket / 裸 TCP，一行一条 JSON |
| `src/WebSocketTransport.cs` | 手写 RFC 6455 WebSocket 客户端（Win7 可用，不依赖 `ClientWebSocket`） |
| `src/ISignalingTransport.cs` | 信令传输抽象 + 裸 TCP 实现 |
| `src/VibrancyLinkRoom.cs` | 联机房间编排：STUN 候选 → 信令报名 → 等对方 → 打洞 → 交付流 |
| `src/Voice/VoiceRoom.cs` | 独立语音房间编排：同套两层链路，但凭据与隧道完全独立于联机房间 |
| `src/Voice/VoiceSession.cs` | 语音会话：采集/VAD/发送 + 抖动缓冲/PLC/播放 |
| `src/Voice/VoiceCodec.cs` | 20 ms PCM16 帧、μ-law 可选编码、静音补偿 |
| `src/Voice/VoiceJitterBuffer.cs` | 自适应抖动缓冲与丢包补偿 |
| `src/Voice/AudioDevice.cs` | WinMM waveIn/waveOut 后端与平台抽象 |
| `src/Candidates.cs` | 本机 IPv4 候选收集 / 解析 |
| `src/TcpForwarder.cs` | 本地 127.0.0.1 监听 ⇄ 隧道 / 隧道 → 本机服务端口 |

## 用法（十行）

```csharp
if (!VRoomCode.TryParse(text, out var code, out var error))
    throw new InvalidOperationException(error);

var room = new VibrancyLinkRoom(code!, isHost: true, "wss://vibrancylink.easycolorful.us.ci/api/ws");

room.Status += text => Console.WriteLine(text);
room.Connected += stream => _ = Task.Run(async () =>
{
    // 房客：本地监听 25565（被占会顺延），客户端连它
    var port = await TcpForwarder.ForwardAsync(25565, _ => Task.FromResult<Stream>(stream), ct);
    Console.WriteLine($"本地入口 127.0.0.1:{port}");

    // 房主：隧道字节转给本机真实端口（例如游戏开房日志里的那个）
    // await TcpForwarder.ForwardToLoopbackAsync(stream, gamePort, ct);
}, CancellationToken.None);
room.PunchFailed += reason => Console.WriteLine($"打洞失败：{reason}");

await room.StartAsync(ct);
```

## 独立语音房间（四行）

`VoiceRoom` 与 `VibrancyLinkRoom` 平级：自己报名、自己打洞、自己加密，
同一个 `V/` 码经 `VRoomCode.ForVoice()` 派生出独立房间凭据，与游戏联机房间互不干扰。

```csharp
using VibrancyLink.Voice;

var voice = new VoiceRoom(code!, isHost: true, "wss://vibrancylink.easycolorful.us.ci/api/ws");
voice.Status += text => Console.WriteLine(text);
voice.Start();
```

打通后自动开麦（可 `AutoStartVoice = false` 或 `SetVoiceEnabled(false)` 关闭）。
语音帧走 `ReliableStream` 的 `PktVoice` 不可靠数据报通道，不经 ARQ 重传、不占游戏字节流。

**其他应用接入、信令协议、完整 API 与踩坑清单见 [`集成使用说明.md`](集成使用说明.md)。**

## 信令服务器

| 位置 | 形态 | 地址格式 |
|------|------|----------|
| `../VibrancyLink.Vercel` | Vercel + Upstash Redis，WebSocket | `wss://host/api/ws` |
| `../VibrancyLink.Server` | 裸 TCP 控制台程序，`dotnet run -- <port>` | `host:port`（默认 24400） |

两者都只做房间配对与候选交换 —— **不转发任何业务流量**，也接触不到 PSK
（只比较 `HMAC(PSK, "vlink-token")` 得到的 token）。公网 UDP 映射由客户端 STUN 自测。

## 边界（当前版本）

- 每个房间一对端点（房主 + 房客）；对端掉线后房间常驻等待，重连成功会再次触发 `Connected` 并给新流；多个房客需各自独立联机码与房间实例。
- 打洞失败没有 UDP/TCP 中继兜底，由宿主应用自行决定兜底方式。
- 仅 IPv4；裸 TCP 信令为明文元数据，WebSocket 版走 `wss://` TLS。
