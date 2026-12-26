using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace VibrantbitLauncher.Services;

/// <summary>
/// 盯 <c>logs/latest.log</c> 的新增内容，找出「对局域网开放」的真实端口。
///
/// <para>
/// 为什么不去监听 UDP 4445：游戏自己已经绑住了那个端口，再抢一份在 Windows 上
/// 未必收得到组播（还要处理多网卡 join），而日志里那句话是游戏自己打的，
/// 不管装没装联机模组都在。EasyTier 房间桥（<see cref="LanRoomBridge"/>）和
/// VibrancyLink P2P 联机都靠它拿端口。
/// </para>
/// </summary>
public sealed class LanLogWatcher
{
    /// <summary>
    /// 不绑定某一句开房文案，直接认 <c>port</c>（或中文「端口」）后面的数字。
    /// 覆盖 <c>Local game hosted on port 54321</c>、<c>Published LAN server on port 7317</c>、
    /// MC WiFi PNP 的自定义输出，以及聊天栏「端口号为[7317]」等所有变体。
    /// </summary>
    private static readonly Regex HostedPattern = new(
        @"\bport\b\D{0,16}(\d{2,5})|端口\D{0,8}(\d{2,5})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>世界关闭时会打这句，端口随之失效。</summary>
    private static readonly Regex StoppedPattern = new(
        @"Stopping server", RegexOptions.Compiled);

    private const int TailBytes = 128 * 1024;

    private string _path = string.Empty;
    private long _position;
    private readonly StringBuilder _pending = new();

    /// <summary>当前有效的局域网端口；没开房 / 已关房时为 null。</summary>
    public int? Port { get; private set; }

    /// <summary>切换到另一个实例的日志（换实例或重开游戏时）。</summary>
    public void Track(string path)
    {
        if (string.Equals(_path, path, StringComparison.OrdinalIgnoreCase))
            return;

        _path = path;
        _pending.Clear();
        Port = null;

        try
        {
            // 从文件尾部附近开始读：可能在我们注意到之前游戏就已经开好房了
            var length = new FileInfo(path).Length;
            _position = Math.Max(0, length - TailBytes);
        }
        catch
        {
            _position = 0;
        }
    }

    public void Poll()
    {
        if (_path.Length == 0)
            return;

        try
        {
            using var stream = new FileStream(
                _path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            if (stream.Length < _position)
            {
                // 游戏重启会把 latest.log 截断重写
                _position = 0;
                _pending.Clear();
                Port = null;
            }

            if (stream.Length == _position)
                return;

            stream.Seek(_position, SeekOrigin.Begin);

            using var reader = new StreamReader(stream, Encoding.UTF8, true, 4096, leaveOpen: true);
            var chunk = reader.ReadToEnd();
            _position = stream.Position;

            if (chunk.Length == 0)
                return;

            _pending.Append(chunk);

            var text = _pending.ToString();
            var lastBreak = text.LastIndexOf('\n');

            if (lastBreak < 0)
                return;   // 半行，等下一次

            var complete = text[..lastBreak];
            _pending.Clear();
            _pending.Append(text[(lastBreak + 1)..]);

            foreach (var line in complete.Split('\n'))
                HandleLine(line);
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "读取游戏日志失败：{Path}", _path);
        }
    }

    private void HandleLine(string line)
    {
        if (StoppedPattern.IsMatch(line))
        {
            Port = null;
            return;
        }

        var match = HostedPattern.Match(line);

        if (!match.Success)
            return;

        var portText = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        if (int.TryParse(portText, out var port) && port is >= 1024 and <= 65535)
            Port = port;
    }

    public void Reset()
    {
        _path = string.Empty;
        _position = 0;
        _pending.Clear();
        Port = null;
    }
}
