using System.IO;
using System.Net;
using System.Net.Sockets;
using VibrancyLink;
using VibrantbitLauncher.Helpers;

namespace VibrantbitLauncher.Services;

/// <summary>
/// VibrancyLink P2P 直连联机的宿主：把模块的房间流水线接到启动器的生活里 ——
///
/// <para>
/// 房主：游戏「对局域网开放」后从 <c>latest.log</c> 读出真实端口（<see cref="LanLogWatcher"/>），
/// 隧道进来的字节直接转给 <c>127.0.0.1:游戏端口</c>；
/// 房客：本地 <c>127.0.0.1</c> 起监听，把房间写进服务器列表，游戏连它就等于连房主。
/// </para>
///
/// <para>
/// 只做打洞直连，没有中继。打洞失败时把失败标记挂出来，
/// 界面据此提示「改用 EasyTier 联机」。
/// </para>
/// </summary>
public sealed class VibrancyLinkService : IDisposable
{
    /// <summary>内置固定会合服务地址；界面不展示，玩家留空时走它，自填则覆盖。</summary>
    public const string DefaultSignalingServer = "wss://vibrancylink.easycolorful.us.ci/api/ws";

    private static readonly TimeSpan HostTickInterval = TimeSpan.FromMilliseconds(1500);

    private readonly Dictionary<string, LanLogWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _cts = new();
    private readonly object _streamGate = new();
    private int _starting;

    private VibrancyLinkRoom? _room;
    private CancellationTokenSource? _sessionCts;
    private Task? _sessionLoop;
    private ReliableStream? _currentStream;
    private TaskCompletionSource<ReliableStream> _streamReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _forwardedPort;

    public bool IsRunning { get; private set; }

    public bool IsHost { get; private set; }

    /// <summary>给界面看的一句话状态；空串表示不显示。</summary>
    public string StatusText { get; private set; } = string.Empty;

    /// <summary>状态档位：Idle / Busy（进行中）/ Ready（直连已建立）/ Danger（失败）。</summary>
    public string StatusLevel { get; private set; } = "Idle";

    /// <summary>打洞失败过（本轮会话内）。界面据此挂「改用 EasyTier」的引导。</summary>
    public bool PunchFailed { get; private set; }

    /// <summary>房客侧本地监听端口（0 = 还没开）。</summary>
    public int LocalPort => _forwardedPort;

    /// <summary>房间名尾部（联机码最后两组），只作展示。</summary>
    private string _roomTail = string.Empty;

    /// <summary>探测到的往返延迟文案（<c>32 ms</c>；未测得为空）。</summary>
    public string RttText
    {
        get
        {
            var rtt = _room?.RttMs;
            return rtt is >= 0 ? $"{rtt:F0} ms" : string.Empty;
        }
    }

    /// <summary>状态变化（可能来自后台线程，订阅方自己切 UI 线程）。</summary>
    public event Action? Changed;

    /// <summary>启动一次 P2P 联机会话。失败原因写在 <see cref="StatusText"/> 里。</summary>
    public async Task StartAsync(bool isHost, string codeText)
    {
        // 服务已经在跑、或正在启动：切页会重建页面，若界面状态短暂不同步而误点「启动」，
        // 绝不能把正在通信的房间停掉重开（会断线，还会和旧房间抢同一个房主槽位）。
        if (IsRunning || Interlocked.CompareExchange(ref _starting, 1, 0) != 0)
            return;

        try
        {
            await StopAsync().ConfigureAwait(false);

            var settings = SettingsService.Current;
            IsHost = isHost;

            if (!VRoomCode.TryParse(codeText, out var code, out var parseError))
            {
                SetStatus("Danger", parseError ?? "联机码格式不对。");
                return;
            }

            IsRunning = true;
            PunchFailed = false;
            _forwardedPort = 0;
            lock (_streamGate)
            {
                _currentStream = null;
                _streamReady = new TaskCompletionSource<ReliableStream>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }
            _roomTail = DescribeTail(code!.Code);
            SetStatus("Busy", isHost ? "正在创建 P2P 房间…" : "正在连接房间…");

            _sessionCts = new CancellationTokenSource();

            // 留空时走内置固定会合地址（不在界面展示）；玩家自填则优先用玩家的地址
            var endpoint = string.IsNullOrWhiteSpace(settings.P2pSignalingServer)
                ? DefaultSignalingServer
                : settings.P2pSignalingServer.Trim();

            _room = new VibrancyLinkRoom(code!, isHost, endpoint);
            _room.Status += text => SetStatus(IsConnectedNow() ? "Ready" : "Busy", text);
            _room.Connected += OnTunnelConnected;
            _room.PunchFailed += reason =>
            {
                PunchFailed = true;
                SetStatus("Danger", reason);
            };
            _room.Disconnected += OnTunnelDisconnected;
            _room.Faulted += ex => Serilog.Log.Warning(ex, "P2P 隧道收发环异常");
            _room.Diagnostics += text => Serilog.Log.Information("P2P 打洞诊断：{Text}", text);

            // 常驻转发循环：隧道/端口来来去去都不关服务，一直等对方再连
            _sessionLoop = Task.Run(
                () => isHost ? HostLoopAsync(_sessionCts.Token) : GuestLoopAsync(_sessionCts.Token),
                CancellationToken.None);

            try
            {
                await _room.StartAsync(_sessionCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 用户点了停止
            }
        }
        finally
        {
            Interlocked.Exchange(ref _starting, 0);
        }
    }

    private bool IsConnectedNow() => _room?.IsConnected == true;

    /// <summary>隧道打通或重连成功：换上新流，唤醒等待中的转发循环。</summary>
    private void OnTunnelConnected(ReliableStream stream)
    {
        lock (_streamGate)
        {
            _currentStream = stream;
            _streamReady.TrySetResult(stream);
        }

        PunchFailed = false;

        SetStatus("Ready", IsHost
            ? "直连已建立。启动游戏后按 Esc → 对局域网开放，房客就能进来了。"
            : _forwardedPort > 0
                ? $"直连已建立（本机入口 127.0.0.1:{_forwardedPort}），进游戏打开多人游戏列表就能进。"
                : "直连已建立。等房主开放世界后，进游戏打开多人游戏列表就能进。");
    }

    /// <summary>对端断开：只清当前流，服务与本地监听保持开启，等它再连回来。</summary>
    private void OnTunnelDisconnected()
    {
        if (!IsRunning)
            return;

        lock (_streamGate)
        {
            _currentStream = null;
            _streamReady = new TaskCompletionSource<ReliableStream>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        }

        SetStatus("Busy", "对方已断开。P2P 服务保持开启，正在等待对方重新连接…");
        NotifyChanged();
    }

    /// <summary>等当前隧道流；对面还没连回来时阻塞等待，不关本地监听。</summary>
    private async Task<ReliableStream> WaitForStreamAsync(CancellationToken ct, TimeSpan timeout)
    {
        Task<ReliableStream> wait;
        lock (_streamGate)
        {
            if (_currentStream is not null && !_currentStream.IsClosed)
                return _currentStream;

            wait = _streamReady.Task;
        }

        return await wait.WaitAsync(timeout, ct).ConfigureAwait(false);
    }

    // ==================== 房主 ====================

    private async Task HostLoopAsync(CancellationToken ct)
    {
        try
        {
            await HostLoopCoreAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 主动停止
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "P2P 房主转发循环异常");
        }
    }

    private async Task HostLoopCoreAsync(CancellationToken ct)
    {
        int? lastPort = null;

        while (!ct.IsCancellationRequested)
        {
            var instanceId = AppServices.GameSession?.Current?.InstanceId;
            if (string.IsNullOrWhiteSpace(instanceId))
                instanceId = SettingsService.Current.LanModInstanceId;

            int? port = null;

            // 版本隔离的实例日志可能在 versions/<id>/logs/latest.log，
            // 也可能仍写在 .minecraft/logs/latest.log（Forge 实例常见），两处都盯。
            var logPaths = new List<string>();
            if (!string.IsNullOrWhiteSpace(instanceId))
                logPaths.Add(Path.Combine(GameInstanceHelper.ResolveInstanceFolder(instanceId, "logs"), "latest.log"));

            var globalLog = Path.Combine(GameInstanceHelper.GetMinecraftFolder(), "logs", "latest.log");
            if (!logPaths.Contains(globalLog, StringComparer.OrdinalIgnoreCase))
                logPaths.Add(globalLog);

            foreach (var logPath in logPaths)
            {
                if (!File.Exists(logPath))
                    continue;

                if (!_watchers.TryGetValue(logPath, out var watcher))
                {
                    watcher = new LanLogWatcher();
                    _watchers[logPath] = watcher;
                    Serilog.Log.Information("P2P 房主：开始监听游戏日志 {Path}", logPath);
                }

                watcher.Track(logPath);
                watcher.Poll();
                if (watcher.Port is int found)
                {
                    port = found;
                    break;
                }
            }

            if (port != lastPort)
            {
                Serilog.Log.Information("P2P 房主：局域网端口{State}{Port}（实例 {Instance}）",
                    port is null ? "未扫到" : "已扫到：",
                    port is null ? string.Empty : port.Value.ToString(),
                    instanceId);
                lastPort = port;
            }

            if (port is null)
            {
                SetStatus(IsConnectedNow() ? "Ready" : "Busy",
                    "P2P 服务保持开启。启动游戏后按 Esc → 对局域网开放，房客就能进来了。");
            }
            else
            {
                ReliableStream stream;
                try
                {
                    stream = await WaitForStreamAsync(ct, HostTickInterval).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    SetStatus("Ready", $"已扫到世界端口 {port.Value}，正在等待对方连进来…");
                    continue;
                }

                SetStatus("Ready", $"直连已建立，世界端口 {port.Value}。房客的服务器列表里会出现这个房间。");
                await TcpForwarder.ForwardToLoopbackAsync(stream, port.Value, ct).ConfigureAwait(false);
                // 一条游戏连接结束或对面断线都不退出，继续守着端口和隧道
            }

            try
            {
                await Task.Delay(HostTickInterval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    // ==================== 房客 ====================

    private async Task GuestLoopAsync(CancellationToken ct)
    {
        try
        {
            // 本地监听整轮会话只开一次：对面断开/重连时 127.0.0.1:port 不变，
            // 服务器列表条目一直有效，游戏重试就能重新连进去。
            var port = await TcpForwarder.ForwardAsync(
                25565, async _ => (Stream)await WaitForStreamAsync(ct, TimeSpan.FromSeconds(20))
                    .ConfigureAwait(false), ct)
                .ConfigureAwait(false);

            _forwardedPort = port;
            NotifyChanged();

            WriteServersEntry(port);
        }
        catch (OperationCanceledException)
        {
            // 停止服务
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "P2P 房客本地转发启动失败");
            SetStatus("Danger", $"本地入口没能开起来：{ex.Message}");
        }
    }

    /// <summary>把房间写进当前实例的 servers.dat（开着版本隔离时在实例目录里）。</summary>
    private void WriteServersEntry(int port)
    {
        var gameDir = ResolveGameDir();
        var name = RoomName();

        if (ServerListService.TryEnsureEntry(gameDir, name, "127.0.0.1", port, out var error))
        {
            if (IsConnectedNow())
                SetStatus("Ready", $"已把「{name}」加进服务器列表（本机入口 127.0.0.1:{port}），进游戏打开多人游戏双击就能进。");
            return;
        }

        Serilog.Log.Warning("P2P 房间写服务器列表失败：{Error}", error);
        if (IsConnectedNow())
            SetStatus("Ready", $"直连已建立（本机入口 127.0.0.1:{port}），但没能写进服务器列表：{error}。可以在「多人游戏 → 直接连接」里填这个地址。");
    }

    private static string ResolveGameDir()
    {
        var instanceId = AppServices.GameSession?.Current?.InstanceId;

        if (string.IsNullOrWhiteSpace(instanceId))
            instanceId = SettingsService.Current.LanModInstanceId;

        return GameInstanceHelper.ResolveInstanceFolder(instanceId, string.Empty);
    }

    private string RoomName()
        => _roomTail.Length > 0 ? $"P2P 房间 {_roomTail}" : "P2P 房间";

    /// <summary>联机码最后两组，够分辨又不把 20 个字符全塞进服务器列表。</summary>
    private static string DescribeTail(string code)
    {
        var groups = code.Split('-', StringSplitOptions.RemoveEmptyEntries);
        return groups.Length >= 2 ? $"{groups[^2]}-{groups[^1]}" : code;
    }

    private void SetStatus(string level, string text)
    {
        if (string.Equals(StatusLevel, level, StringComparison.Ordinal)
            && string.Equals(StatusText, text, StringComparison.Ordinal))
            return;

        Serilog.Log.Information("P2P 直连：{Level} — {Text}", level, text);
        StatusLevel = level;
        StatusText = text;
        NotifyChanged();
    }

    private void NotifyChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "VibrancyLink 状态通知失败");
        }
    }

    /// <summary>停止当前会话（幂等）。</summary>
    public async Task StopAsync()
    {
        IsRunning = false;

        try { _sessionCts?.Cancel(); } catch { /* 已取消 */ }

        if (_room is not null)
        {
            await _room.DisposeAsync().ConfigureAwait(false);
            _room = null;
        }

        try { _sessionCts?.Dispose(); } catch { /* 已释放 */ }

        _sessionCts = null;
        _sessionLoop = null;
        lock (_streamGate)
        {
            _currentStream = null;
            _streamReady = new TaskCompletionSource<ReliableStream>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        }
        foreach (var watcher in _watchers.Values)
            watcher.Reset();
        _watchers.Clear();
        _forwardedPort = 0;
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { /* 已取消 */ }

        _cts.Dispose();
    }
}
