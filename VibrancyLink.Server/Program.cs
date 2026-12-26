using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace VibrancyLink.Server;

/// <summary>
/// 信令服务器入口：一行一条 JSON 的房间配对服务。
///
/// <para>
/// 客户端消息（见 VibrancyLink 的 <c>SignalingClient</c>）：
/// <c>hi</c>（报名：房间/token/身份/本机候选）、<c>cand</c>（候选更新）。
/// </para>
/// <para>
/// 服务器行为：报名后立刻回 <c>room</c>（告知观察到的公网映射）；
/// 房间里两人齐了互发 <c>peer</c>；一方掉线给另一方发 <c>bye</c>；
/// token 对不上回 <c>err</c> 并断开。token 是 PSK 的 HMAC，服务器见不到 PSK 本身。
/// </para>
/// </summary>
internal static class Program
{
    private static readonly ConcurrentDictionary<string, Room> Rooms = new();

    private static void Main(string[] args)
    {
        var port = args.Length > 0 && int.TryParse(args[0], out var p) ? p : 24400;

        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();

        Console.WriteLine($"[VibrancyLink.Server] listening on :{port}");

        while (true)
        {
            TcpClient client;

            try
            {
                client = listener.AcceptTcpClient();
            }
            catch (SocketException ex)
            {
                Console.WriteLine($"[accept] {ex.Message}");
                continue;
            }

            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private static async Task ServeAsync(TcpClient client)
    {
        var remote = "unknown";

        Connection? conn = null;

        try
        {
            remote = ((IPEndPoint?)client.Client.RemoteEndPoint)?.ToString() ?? "unknown";
            client.NoDelay = true;

            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };

            conn = new Connection(writer, remote);

            while (client.Connected)
            {
                var line = await reader.ReadLineAsync(CancellationToken.None).ConfigureAwait(false);
                if (line is null)
                    break;

                conn.LastSeen = Environment.TickCount64;
                Handle(conn, line);
            }
        }
        catch (IOException)
        {
            // 客户端断开是常态
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[conn {remote}] {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Leave(conn);
            try { client.Dispose(); } catch { /* 已释放 */ }
        }
    }

    // ===== 消息处理 =====

    private static void Handle(Connection conn, string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;

            var kind = root.TryGetProperty("t", out var t) ? t.GetString() : null;

            if (kind == "hi")
            {
                var roomId = root.TryGetProperty("room", out var r) ? r.GetString() ?? "" : "";
                var token = root.TryGetProperty("token", out var k) ? k.GetString() ?? "" : "";
                var role = root.TryGetProperty("role", out var ro) ? ro.GetString() ?? "" : "";
                var lan = ReadStrings(root, "lan");

                if (roomId.Length == 0 || token.Length == 0 || (role != "host" && role != "guest"))
                {
                    conn.Reject("消息不完整。");
                    return;
                }

                var room = Rooms.GetOrAdd(roomId, _ => new Room(roomId));

                lock (room.Gate)
                {
                    if (room.Token.Length == 0)
                    {
                        room.Token = token;   // 第一个进房的人立规矩
                    }
                    else if (!string.Equals(room.Token, token, StringComparison.Ordinal))
                    {
                        conn.Reject("房间鉴权不通过：联机码与房间不匹配。");
                        return;
                    }

                    var slot = role == "host" ? room.Host : room.Guest;
                    if (slot is not null && !ReferenceEquals(slot, conn))
                    {
                        conn.Reject(role == "host" ? "这个房间里已经有房主了。" : "这个房间里已经有房客了。");
                        return;
                    }

                    conn.Room = room;
                    conn.Role = role;
                    conn.LanCandidates = lan;

                    if (role == "host")
                        room.Host = conn;
                    else
                        room.Guest = conn;

                    conn.Send(new
                    {
                        t = "room",
                        your = conn.PublicMapping
                    });

                    TryPair(room);
                }

                Console.WriteLine($"[room {roomId[..Math.Min(8, roomId.Length)]}…] {role} {conn.PublicMapping}");
                return;
            }

            if (kind == "cand" && conn.Room is not null)
            {
                var list = ReadStrings(root, "list");

                lock (conn.Room.Gate)
                {
                    conn.LanCandidates = list;
                    TryPair(conn.Room);
                }
            }
        }
        catch (JsonException)
        {
            // 一行坏消息不至于杀掉连接，忽略
        }
    }

    /// <summary>两个人都在房间里时互相把对方推出去（候选有更新就再推一次）。</summary>
    private static void TryPair(Room room)
    {
        if (room.Host is null || room.Guest is null)
            return;

        room.Host.SendPeer(room.Guest);
        room.Guest.SendPeer(room.Host);
    }

    /// <summary>连接断开：从房间摘掉，通知对方；房间空了就顺手清掉。</summary>
    private static void Leave(Connection? conn)
    {
        if (conn?.Room is null)
            return;

        var room = conn.Room;

        lock (room.Gate)
        {
            if (ReferenceEquals(room.Host, conn))
                room.Host = null;
            if (ReferenceEquals(room.Guest, conn))
                room.Guest = null;

            var other = room.Host ?? room.Guest;
            other?.Send(new { t = "bye" });

            if (room.Host is null && room.Guest is null)
                Rooms.TryRemove(room.Id, out _);
        }
    }

    private static List<string> ReadStrings(JsonElement root, string property)
    {
        var list = new List<string>();

        if (root.TryGetProperty(property, out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                var text = item.GetString();
                if (!string.IsNullOrEmpty(text))
                    list.Add(text);
            }
        }

        return list;
    }

    // ===== 模型 =====

    private sealed class Room(string id)
    {
        public string Id { get; } = id;
        public string Token { get; set; } = string.Empty;
        public Connection? Host { get; set; }
        public Connection? Guest { get; set; }
        public object Gate { get; } = new();
        public long LastTouched { get; set; } = Environment.TickCount64;
    }

    private sealed class Connection(StreamWriter writer, string remote)
    {
        public Room? Room { get; set; }
        public string Role { get; set; } = "";
        public List<string> LanCandidates { get; set; } = new();
        public long LastSeen { get; set; } = Environment.TickCount64;

        private readonly StreamWriter _writer = writer;

        public string PublicMapping => remote;

        public void Reject(string message) => Send(new { t = "err", msg = message });

        public void Send(object message)
        {
            try
            {
                _writer.WriteLine(JsonSerializer.Serialize(message));
            }
            catch
            {
                // 发不出去等于已经断了，读环会兜底清理
            }
        }

        public void SendPeer(Connection other)
        {
            Send(new
            {
                t = "peer",
                id = other.Role,
                pub = other.PublicMapping,
                lan = other.LanCandidates
            });
        }
    }
}
