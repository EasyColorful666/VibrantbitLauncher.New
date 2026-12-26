/**
 * VibrancyLink 信令服务（Vercel / Node.js + Upstash Redis）。
 *
 * 职责只有一件：把房间两端互相介绍一次。它：
 *   - 不转任何游戏流量（游戏流量走打洞出来的端到端 UDP 隧道）；
 *   - 看不到 PSK，只比较 HMAC(PSK, room) 算出来的 token 是否相等；
 *   - 房间状态全部放 Redis —— Vercel 一个实例可能同时接很多连接，
 *     重连也可能落到另一个实例，内存状态在这里靠不住。
 *
 * 协议（与 VibrancyLink.SignalingClient 一致，一行一条 JSON）：
 *   C→S  hi   { t, room, token, role, lan[] }
 *   C→S  cand { t, list[] }
 *   S→C  room { t, your }          报名成功
 *   S→C  peer { t, id, pub, lan[] }对方上线 / 候选更新（可能推多次）
 *   S→C  err  { t, msg }
 *   S→C  bye  { t }                对方离开
 *
 * 公网映射这里刻意回空串：Vercel 边缘只给得到 x-forwarded-for（无端口），
 * 拿它当 UDP 候选没意义。公网映射由客户端 STUN 自己测，见 StunClient.cs。
 */

import http from 'node:http';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { pathToFileURL } from 'node:url';
import Redis from 'ioredis';
import { WebSocketServer, WebSocket } from 'ws';

const REDIS_URL = process.env.REDIS_URL || process.env.UPSTASH_REDIS_URL;
if (!REDIS_URL) {
  throw new Error('缺少 REDIS_URL：请在 Vercel 项目里注入 Upstash Redis 的 rediss:// 连接串。');
}

const ROOM_TTL = 300; // 秒：等于 Vercel 函数上限，够覆盖「等对方 90s + 打洞」

/** 普通连接：发命令与 publish。 */
const pub = new Redis(REDIS_URL, { maxRetriesPerRequest: 2, lazyConnect: true });
/** 订阅连接：Redis pub/sub 模式下不能再发普通命令，必须分开。 */
const sub = new Redis(REDIS_URL, { maxRetriesPerRequest: null, lazyConnect: true });

type Role = 'host' | 'guest';

interface Conn {
  ws: WebSocket;
  id: string;
  room: string;
  token: string;
  role: Role;
  lan: string[];
}

/** 本实例的连接表：connId → 连接。跨实例的消息靠 Redis pub/sub 找到归属。 */
const local = new Map<string, Conn>();

const CHANNEL_PREFIX = 'vlink:conn:';
const roomKey = (room: string) => `vlink:room:${room}`;

/** 连接与订阅就绪 —— 模块只初始化一次，实例复用。 */
const ready = (async () => {
  await Promise.all([pub.connect(), sub.connect()]);
  sub.on('pmessage', (_pattern, channel, message) => {
    const id = channel.slice(CHANNEL_PREFIX.length);
    const conn = local.get(id);
    if (!conn || conn.ws.readyState !== WebSocket.OPEN) return;
    try {
      conn.ws.send(message);
    } catch {
      // 写失败由 close 事件兜底清理
    }
  });
  await sub.psubscribe(`${CHANNEL_PREFIX}*`);
})();

/** 把一条消息投给指定连接（可能在另一个实例上）。 */
async function deliver(connId: string, message: unknown): Promise<void> {
  await ready;
  await pub.publish(`${CHANNEL_PREFIX}${connId}`, JSON.stringify(message));
}

function send(conn: Conn, message: unknown): void {
  if (conn.ws.readyState !== WebSocket.OPEN) return;
  try {
    conn.ws.send(JSON.stringify(message));
  } catch {
    // 同上
  }
}

// ===== 原子脚本：报名 / 更新候选 / 离开 =====
// 用 Lua 而不是「先读后写」，是因为同一个房间可能被两个实例同时操作。

const JOIN_LUA = `
local token = redis.call('HGET', KEYS[1], 'token')
if token and token ~= ARGV[1] then
  return {'ERR', '房间鉴权不通过：联机码与房间不匹配。'}
end
if not token then redis.call('HSET', KEYS[1], 'token', ARGV[1]) end
local role = ARGV[2]
local other = role == 'host' and 'guest' or 'host'
if redis.call('HEXISTS', KEYS[1], role) == 1 then
  return {'ERR', role == 'host' and '这个房间里已经有房主了。' or '这个房间里已经有房客了。'}
end
local me = cjson.encode({ id = ARGV[3], lan = cjson.decode(ARGV[4]), pub = '' })
redis.call('HSET', KEYS[1], role, me)
redis.call('EXPIRE', KEYS[1], ARGV[5])
return {'OK', redis.call('HGET', KEYS[1], other) or '', role}
`;

const CAND_LUA = `
local raw = redis.call('HGET', KEYS[1], ARGV[1])
if not raw then return {'ERR', '还没报名进房间。'} end
local me = cjson.decode(raw)
me.lan = cjson.decode(ARGV[2])
redis.call('HSET', KEYS[1], ARGV[1], cjson.encode(me))
redis.call('EXPIRE', KEYS[1], ARGV[3])
local other = ARGV[1] == 'host' and 'guest' or 'host'
return {'OK', redis.call('HGET', KEYS[1], other) or '', ARGV[1]}
`;

const LEAVE_LUA = `
local role = ARGV[1]
redis.call('HDEL', KEYS[1], role)
local other = role == 'host' and 'guest' or 'host'
local peer = redis.call('HGET', KEYS[1], other) or ''
if redis.call('HEXISTS', KEYS[1], 'host') == 0 and redis.call('HEXISTS', KEYS[1], 'guest') == 0 then
  redis.call('DEL', KEYS[1])
end
return {'OK', peer}
`;

interface Member {
  id: string;
  pub: string;
  lan: string[];
}

/** 把对方推给本人，同时把本人推给对方（原 TCP 服务的 TryPair 语义）。 */
async function pair(conn: Conn, peerRaw: string): Promise<void> {
  if (!peerRaw) return;

  let peer: Member;
  try {
    peer = JSON.parse(peerRaw) as Member;
  } catch {
    return;
  }

  // 对方那条连接拿到的 id 用本人的 role（兼容原 TCP 服务的 peer.id 字段）
  const myRole = conn.role;
  const peerRole: Role = myRole === 'host' ? 'guest' : 'host';

  await deliver(conn.id, {
    t: 'peer',
    id: peerRole,
    pub: peer.pub || '',
    lan: Array.isArray(peer.lan) ? peer.lan : []
  });

  await deliver(peer.id, {
    t: 'peer',
    id: myRole,
    pub: '',
    lan: conn.lan
  });
}

// ===== HTTP / WebSocket 入口 =====

const server = http.createServer((_req, res) => {
  // 健康检查：Vercel 探针和手动 curl 用
  res.writeHead(200, { 'content-type': 'application/json; charset=utf-8' });
  res.end(JSON.stringify({ ok: true, service: 'vibrancylink-signaling' }));
});

const wss = new WebSocketServer({ server, maxPayload: 16 * 1024 });

wss.on('connection', (ws) => {
  const connId = randomUUID();
  // 报名前先用临时壳接住消息，报名后填 room/role
  const conn: Conn = { ws, id: connId, room: '', token: '', role: 'host', lan: [] };

  void ready.then(() => {
    // 通知客户端通道已经建好（可选握手信号，客户端会忽略未知消息）
    send(conn, { t: 'ready' });
  }).catch((err: unknown) => {
    send(conn, { t: 'err', msg: `信令后端不可用：${String(err)}` });
    ws.close();
  });

  ws.on('message', (raw) => {
    void (async () => {
      await ready;
      let msg: Record<string, unknown>;
      try {
        msg = JSON.parse(raw.toString()) as Record<string, unknown>;
      } catch {
        return; // 一行坏消息不杀连接
      }

      if (msg.t === 'hi') {
        const room = typeof msg.room === 'string' ? msg.room.trim() : '';
        const token = typeof msg.token === 'string' ? msg.token.trim() : '';
        const role: Role = msg.role === 'guest' ? 'guest' : 'host';
        const lan = Array.isArray(msg.lan) ? msg.lan.filter((x): x is string => typeof x === 'string') : [];

        if (!room || !token) {
          send(conn, { t: 'err', msg: '消息不完整。' });
          return;
        }

        const result = (await pub.eval(JOIN_LUA, 1, roomKey(room), token, role, connId,
          JSON.stringify(lan), String(ROOM_TTL))) as string[];

        if (result[0] === 'ERR') {
          send(conn, { t: 'err', msg: result[1] });
          return;
        }

        conn.room = room;
        conn.token = token;
        conn.role = role;
        conn.lan = lan;
        local.set(connId, conn);

        send(conn, { t: 'room', your: '' });
        await pair(conn, result[1]);
        return;
      }

      if (msg.t === 'cand' && conn.room) {
        const list = Array.isArray(msg.list)
          ? msg.list.filter((x): x is string => typeof x === 'string')
          : [];
        conn.lan = list;

        const result = (await pub.eval(CAND_LUA, 1, roomKey(conn.room), conn.role,
          JSON.stringify(list), String(ROOM_TTL))) as string[];

        if (result[0] === 'OK') await pair(conn, result[1]);
        return;
      }
    })().catch((err: unknown) => {
      send(conn, { t: 'err', msg: `信令出错：${String(err)}` });
    });
  });

  ws.on('close', () => {
    local.delete(connId);
    if (!conn.room) return;

    void (async () => {
      try {
        await ready;
        const result = (await pub.eval(LEAVE_LUA, 1, roomKey(conn.room), conn.role)) as string[];
        if (result[1]) {
          const peer = JSON.parse(result[1]) as Member;
          await deliver(peer.id, { t: 'bye' });
        }
      } catch {
        // 进程要退了，对方靠 90s 等不到人兜底
      }
    })();
  });
});

// 心跳：Vercel 会掐掉长时间空闲的连接；ping 让代理别把路断得太早。
const heartbeat = setInterval(() => {
  for (const conn of local.values()) {
    if (conn.ws.readyState === WebSocket.OPEN) {
      try { conn.ws.ping(); } catch { /* 交给 close 清理 */ }
    }
  }
}, 30_000);
heartbeat.unref?.();

export default server;

// 本地直接运行时监听端口；Vercel 导入 default server 后自己接管监听。
if (process.argv[1] && import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href) {
  const port = Number(process.env.PORT || 24400);
  server.listen(port, () => {
    console.log(`[VibrancyLink.Signaling] listening on :${port}`);
  });
}
