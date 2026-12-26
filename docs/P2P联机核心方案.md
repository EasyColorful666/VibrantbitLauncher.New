# 内置 P2P 联机核心方案（VLink）

> 状态：**原始方案文档**；核心已按用户后续要求实施，差异见下。
> 撰写日期：2026-12-22。

> **实施变更（1.0.17.23）**：按用户要求，联机码前缀改为 **`V/`**（不是本文的 `P/`）；
> **取消 relay 兜底**，只做 UDP 打洞，打洞失败时页面引导切回 EasyTier；
> P2P 与 EasyTier 拆成两个独立页面（侧栏「P2P 直连」与「多人」）。
> 核心实现见 `VibrancyLink/`，信令服务器见 `VibrancyLink.Server/`，许可 MIT。

## 一、目标与动机

| 维度 | EasyTier 现状 | VLink 目标 |
|------|--------------|-----------|
| 形态 | 外挂 `easytier-core.exe` 进程 | 启动器进程内实现，无外挂 exe |
| 权限 | 需要管理员（建 TUN 虚拟网卡） | **不需要管理员**，纯用户态 |
| 系统 | Win7 起可用 | Win7 起可用（不依赖 MsQuic/TLS1.3 系统组件） |
| 流量路径 | 公共中继兜底，可能绕第三方 | 打洞直连优先，自家 VPS relay 兜底 |
| 下载 | 首次要下 ~10MB 核心包（带 SHA256 校验） | 零下载，随包自带 |

核心动机：**去掉管理员权限与虚拟网卡依赖**。EasyTier 失败的主要来源（非管理员启动秒退、保留端口段、虚拟网卡驱动问题）在纯用户态方案里全部不存在。

## 二、总体架构

```
房客                                          房主
 ┌────────────┐   信令(注册/换候选)   ┌────────────┐
 │ Signaling  ├──────────────────────┤ Signaling  │
 │  Client    │        VPS           │  Client    │
 └─────┬──────┘ ┌──────────────┐ ┌────┴──────┐
       │        │ 信令服务+Relay │ │           │
       ▼        │  (自有 VPS)   │ ▼           │
 ┌────────────┐ └──────────────┘ ┌────────────┐
 │ 打洞/隧道   │ ◄═══ 游戏流量 ══► │ 打洞/隧道   │
 │ (UDP直连或  │   加密·可靠流     │            │
 │  TCP relay) │                  │            │
 └─────┬──────┘                  └─────┬──────┘
       ▼                               ▼
 127.0.0.1:25565                 游戏进程(随机端口)
 → 写 servers.dat                ← LanLogWatcher 盯 latest.log
```

要点：**信令只交换地址候选**，不转游戏流量；游戏流量要么 UDP 直连（打洞成功），要么经自家 relay 转发密文（打洞失败）。relay 看不到明文。

## 三、前置重构（阶段 0，实施任何东西之前必须做）

`LanRoomBridge` 现在直接依赖 `EasyTierService` 具体类。抽接口：

```csharp
public interface IMultiplayerCore : IDisposable
{
    bool IsRunning { get; }
    bool IsHost { get; }
    string NetworkKey { get; }          // 联机码（掩码后进日志）
    string LocalVirtualIp { get; }      // P2P 模式下可为对方分配的隧道地址或空
    string StatusMessage { get; }
    string? LastError { get; }
    IReadOnlyList<MultiplayerPeer> Peers { get; }   // EasyTierPeer 改名为公共类型
    event Action? StateChanged;
    Task<string?> StartAsync(string code, bool isHost, CancellationToken ct);
    void Stop();
}
```

改动范围：`EasyTierService` 实现该接口、`LanRoomBridge` / `MultiplayerPageViewModel` / `AppServices` 改依赖接口。**行为零变化**，单独出一个版本交付，回归点只有联机页。

## 四、协议设计

### 4.1 联机码

沿用 RoomCode 的 base-34 + 整除 7 校验 + 分组排版，但**换前缀 `P/`**，且凭据派生改为 KDF：

| 项 | EasyTier（`U/`） | VLink（`P/`） |
|----|-----------------|--------------|
| 前缀 | `U/`（与陶瓦共用，不能动） | `P/`（独立命名空间） |
| 派生 | 前 8 位=网名、后 8 位=密码 | `HKDF-SHA256(128位数值)` → roomToken(16B) + PSK(32B) |
| 校验 | 数值 mod 7 == 0 | 同左，算法原样复用 |

`RoomCode` 参数化：前缀、位数、派生函数做成构造参数，`U/` 行为不变（有陶瓦兼容回归保护：陶瓦相关路径禁止触碰派生逻辑）。

### 4.2 信令协议（VPS 上的服务，TCP，JSON lines over TLS）

```
C→S  REGISTER  { room, token, peerId, lanCandidates[] }    // 房主建房 / 房客入房
S→C  ROOM_INFO { peers[], relayAddress, yourPublicMapping } // S 顺手告知观察到的公网映射(STUN-lite)
S→C  PEER_JOINED { peerId, lanCandidates[] }                // 有新成员时互相推
C→S  HEARTBEAT / C→S  LEAVE
```

- `token = HMAC-SHA256(PSK, room)` —— 服务器只验 token，**不接触 PSK 本身**，猜不出码就进不了房。
- 服务器把双方的公网 UDP 映射地址（观察到的源地址:端口）互相交换，这就是打洞需要的全部信息，不需要完整 RFC5389 STUN。
- 与现有基础设施的关系：`easytier.weiai.org.cn` 那台 VPS 上加跑一个 systemd 服务，新开两个端口（信令 TCP + relay），不动 EasyTier 中继。

### 4.3 数据面（三条路径，按优先级自动选）

| 路径 | 条件 | 可靠性 | 加密 |
|------|------|--------|------|
| A. UDP 直连 | 打洞成功（锥形 NAT 占绝大多数） | 自研可靠流层 | AES-256-GCM（.NET 内置 `AesGcm`） |
| B. TCP relay | 打洞失败（对称 NAT）/ UDP 被运营商 QoS | relay 即 TCP，白送 | 同上（端到端，relay 看不到明文） |
| C. QUIC | 检测到 MsQuic 可用（Win10+/新系统）且打洞成功 | QUIC 流，白送 | TLS1.3 + 应用层持码证明 |

**为什么不能只做路径 C**：项目面向 Win7 x86 低端硬件，`System.Net.Quic` 依赖 MsQuic，Win7 没有。QUIC 只是可选加速路径；路径 A 的可靠层是必做项（KCP 风格：序号/ACK/快速重传/滑动窗口，单条流即可，预估 1~2k 行）。

**加密握手**（路径 A/B 通用）：
1. 双方各发 16B 随机 nonce；
2. 各自算 `HMAC-SHA256(PSK, nonceA || nonceB || 协议版本)` 回给对方；
3. 校验通过后，`会话密钥 = HKDF(PSK, nonceA||nonceB)` → AES-256-GCM 逐包加密（nonce 单调递增防重放）。
4. 房主是握手的服务端（判定谁先发），避免角色对等造成的竞态。

### 4.4 帧格式（路径 A 上承载 MC 的 TCP 字节流）

```
[1B type][4B streamId][4B len][payload]        payload 按 GCM 加密
type: 0=可靠数据 1=ACK 2=探测(PING/PONG算延迟) 3=心跳 4=关闭
```

MC 联机就是一条 TCP 流，streamId 目前恒为 1，字段保留是为以后多路复用（如将来做房间聊天、文件同步）。

### 4.5 本地接入（复用现有 LanRoomBridge 的全部思路）

- **房主侧**：`LanLogWatcher` 盯 `latest.log` 找 `Local game hosted on port X`（原样复用）→ 隧道服务端把收到的字节直接写 `127.0.0.1:X`。不再需要 `RoomRelay` 的 25565 TCP 转发（那是给虚拟网卡广播域用的），**房主固定端口这层在 VLink 里消失**——房客直接连隧道端口。
- **房客侧**：本机 `127.0.0.1:25565` 起监听（被占则 `PickListenerPort` 思想挑端口）→ 写 `servers.dat`（`ServerListService.TryEnsureEntry` 原样复用）→ 本地端口收到的字节进隧道。
- 成员列表：信令房间表替代 `easytier-cli peer list` 轮询；`P2pPeer` 保留 `Latency`（PING/PONG）、`LinkText`（直连/中继）。

## 五、模块与文件规划

```
VibrantbitLauncher/Core/Services/P2p/
  P2pService.cs          // 实现 IMultiplayerCore，编排以下模块（对应 EasyTierService 的角色）
  P2pPeer.cs             // 成员节点（替代 EasyTierPeer 在 P2P 模式下的形态）
  SignalingClient.cs     // 信令客户端（TCP+TLS，重连退避）
  NatProber.cs           // 候选收集 + 打洞（同时向对端发包；lanCandidates + 公网映射）
  ReliableStream.cs      // 可靠流层（ARQ），喂帧协议
  TunnelCrypto.cs        // 握手 + AES-GCM 逐包加解密
  TunnelForwarder.cs     // 本地 25565 ⇄ 隧道 的字节搬运（房客）/ 隧道 ⇄ 127.0.0.1:游戏端口（房主）
  P2pRoomCode.cs         // P/ 联机码（复用 RoomCode 的 base-34 校验核心，参数化）

server/                  // 独立 csproj，部署到自有 VPS（systemd）
  SignalingServer.cs     // 房间表、token 验证、候选交换、公网映射观察
  RelayServer.cs         // 房间级转发（TCP/UDP），只转密文，按 token 鉴权
```

安全基线（对齐项目既有约定）：
- 密钥不进日志（沿用 `MaskKey` 截断思路）；relay 不落盘任何流量；信令服务器不存 PSK，只存 token 哈希；
- 下载零依赖 → 无 SHA256 校验链路，反而少一个供应链面；
- relay 限房间数/限速，防被当公网代理滥用。

## 六、分阶段实施计划

| 阶段 | 内容 | 交付判据 | 预估 |
|------|------|---------|------|
| 0 | 抽 `IMultiplayerCore`，EasyTier/页面/桥接全部改接口 | 编译过、联机页行为零变化 | 半天 |
| 1 | 信令服务器 + Relay（VPS 部署，含 token 鉴权） | 两台机器能注册进同一房间、互换候选 | 1 天 |
| 2 | 客户端：信令客户端 + 打洞 + 加密握手 + 可靠流（路径 A/B） | 两台真机间 TCP 字节流双向打通（用 telnet 式回显验证） | 3~4 天 |
| 3 | `TunnelForwarder` + `P2pRoomCode` + `P2pService` 编排 + 联机页接入（内核二选一） | headless 冒烟过；真机双端进同一世界 | 2 天 |
| 4 | 加固：QUIC 可选路径、延迟显示、断线自动降级(relay⇄直连)、IPv6 候选、重连 | 真机断网重连场景覆盖 | 1~2 天 |

每阶段独立出版本（四段版本号 + CHANGELOG），阶段 0 与阶段 3 涉及页面行为，其余版本对用户不可见。

## 七、风险与对策

| 风险 | 影响 | 对策 |
|------|------|------|
| 对称 NAT（部分手机热点/企业网）打洞必败 | 连不上 | 路径 B relay 兜底；兜底比例可从信令服务器统计 |
| 运营商 UDP QoS / 丢包高 | 直连卡 | 探测延迟超标自动降级到 relay；可靠层带拥塞控制 |
| Win7 无 MsQuic | QUIC 路径不可用 | C 只是可选加速，A/B 覆盖全部场景 |
| 房客本机 25565 被占 | 进不了房 | 复用 PickListenerPort 思想挑可用端口，servers.dat 写实际端口 |
| relay 被滥用（当公网代理） | 服务器带宽被打爆 | token 鉴权 + 房间数上限 + 限速 + 只转密文无收益 |
| 自研可靠层的正确性 | 掉线/卡顿难排查 | 阶段 2 单独出版本只做打通；帧协议带统计（RTT/重传/丢包）进日志与界面 |
| 双端同时是 EasyTier 和 VLink 会话 | 端口/状态冲突 | 两个内核互斥运行（同一个 IMultiplayerCore 槽位），切换前 Stop 对方 |

## 八、与 EasyTier 方案的关系

- **并存而非替代**：联机页加「联机内核」选择（EasyTier / 极速直连），默认仍 EasyTier，VLink 稳定后再谈默认值。
- `U/` 联机码生态（陶瓦兼容）完全不碰；`P/` 是独立房间体系。
- LanRoomBridge 的 `LanLogWatcher`、`ServerListService` 写列表、`GameSessionService` 会话跟踪在两种内核间共用，是本次重构抽象接口的直接收益。
