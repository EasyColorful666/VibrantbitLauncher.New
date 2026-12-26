# VibrancyLink 信令服务（Vercel）

把两端「互相介绍一次」的会合服务。游戏流量不经过它，端到端加密走打洞隧道；
这里只有房间号、`token = HMAC(PSK, room)` 和地址候选，服务器看不到 PSK。

## 它和旧 TCP 版的区别

| | 旧 `VibrancyLink.Server` | 这里（Vercel） |
|---|---|---|
| 传输 | 裸 TCP :24400 | WebSocket（`/api/ws`） |
| 房间状态 | 进程内存 | Upstash Redis（跨实例） |
| 公网映射 | TCP 对端地址（当 UDP 候选不严谨） | 空串；客户端用 STUN 自测 |
| 费用 | 一台 VPS | Vercel + Upstash 免费层 |

## 部署步骤

1. **建 Redis**：到 [Upstash](https://upstash.com) 新建一个 Redis 数据库（Free 层够用：
   每月 50 万命令、256MB）。区域选离玩家近的。
2. **建 Vercel 项目**：本目录作为项目根导入 Vercel，Framework 选 **Other**，
   Node.js 20+。Fluid compute 需开启（新项目默认开）。
3. **配环境变量**：在 Vercel 项目 Settings → Environment Variables 加：
   - `REDIS_URL` = Upstash 控制台的 `UPSTASH_REDIS_URL`（`rediss://` 开头那串）。
   
   如果通过 Vercel Marketplace 集成 Upstash，集成会自动注入 `UPSTASH_REDIS_URL`，
   可不手动配 `REDIS_URL`。
4. **部署**：`vercel --prod` 或走 Git 集成。Wide area 函数上限 300s（免费档已够）。
5. **回填地址**：把部署域名填进启动器「P2P 直连」页的「信令服务器」框，格式：
   ```
   wss://你的项目.vercel.app/api/ws
   ```
   两端填同一个。旧格式 `host:port` 仍可用（走原 TCP 服务器），两条路由在客户端自动识别。

> 自定义域名也一样：`wss://你的域名/api/ws`。必须是 `wss://`（Vercel 强制 HTTPS），
> 写 `ws://` 会连不上。

## 本地调试

```bash
npm install
REDIS_URL='rediss://...' npm run dev
# 另一种方式：客户端填 ws://127.0.0.1:24400/api/ws
```

`npm run typecheck` 可做静态类型检查。裸 TCP 版仍保留在 `VibrancyLink.Server/`，
本地没 Redis 时可直接跑它联调。

## 消息协议

一行一条 JSON，与旧 TCP 版一致（只是搬到了 WebSocket 帧里）：

- `C→S hi {room, token, role, lan[]}` — 报名，token 是 `HMAC(PSK, room)` 的十六进制
- `S→C room {your}` — 报名成功（`your` 恒为空，公网映射客户端自测）
- `S→C peer {id, pub, lan[]}` — 对端上线或候选更新，可能推多次
- `C→S cand {list[]}` — 打洞 socket 绑好后补发本机候选
- `S→C err {msg}` / `bye` — 拒绝 / 对端离开

房间 300 秒 TTL，每次活动续期；空房自动删除。单个房间同一角色只容一人，
重连撞占位时等旧的 TTL 过期或用新联机码。
