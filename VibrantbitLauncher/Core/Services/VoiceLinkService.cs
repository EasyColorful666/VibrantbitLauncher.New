using VibrancyLink;
using VibrancyLink.Voice;

namespace VibrantbitLauncher.Services;

/// <summary>
/// 独立 P2P 语音房间的宿主服务：与游戏联机 <see cref="VibrancyLinkService"/> 完全分开，
/// 有自己独立的房间码凭据、信令报名、UDP 打洞 socket 与 AES-GCM 加密隧道。
///
/// <para>
/// 即使游戏联机房间没开（或打洞失败），语音房照样能单独开麦通话；
/// 反过来，两边同时开也不冲突 —— 经 <see cref="VRoomCode.ForVoice"/> 派生后，
/// 两者在信令服务器上是两个不同房间，各自占自己的 host/guest 槽位。
/// </para>
/// </summary>
public sealed class VoiceLinkService : IDisposable
{
    /// <summary>共用内置会合服务地址；界面不展示，玩家留空时走它，自填则覆盖。</summary>
    public const string DefaultSignalingServer = VibrancyLinkService.DefaultSignalingServer;

    private VoiceRoom? _room;
    private CancellationTokenSource? _sessionCts;

    /// <summary>常驻语音会话：音量、静音、增益等偏好跨房间保留。</summary>
    public VoiceSession Voice { get; } = new();

    public VoiceLinkService()
    {
        Voice.Changed += NotifyChanged;
    }

    public bool IsRunning { get; private set; }

    public bool IsHost { get; private set; }

    /// <summary>给界面看的一句话状态；空串表示不显示。</summary>
    public string StatusText { get; private set; } = string.Empty;

    /// <summary>状态档位：Idle / Busy / Ready / Danger。</summary>
    public string StatusLevel { get; private set; } = "Idle";

    /// <summary>打洞失败过（本轮会话内）。</summary>
    public bool PunchFailed { get; private set; }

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

    /// <summary>启动一次独立 P2P 语音房间；失败原因写在 <see cref="StatusText"/> 里。</summary>
    public async Task StartAsync(bool isHost, string codeText)
    {
        // 切页会重建页面，若界面状态短暂不同步而误点「启动」，不能把正在通话的房间停掉重开
        if (IsRunning)
            return;

        await StopAsync().ConfigureAwait(false);

        if (!VRoomCode.TryParse(codeText, out var code, out var parseError))
        {
            SetStatus("Danger", parseError ?? "语音码格式不对。");
            return;
        }

        var settings = SettingsService.Current;
        var endpoint = string.IsNullOrWhiteSpace(settings.P2pSignalingServer)
            ? DefaultSignalingServer
            : settings.P2pSignalingServer.Trim();

        IsHost = isHost;
        IsRunning = true;
        PunchFailed = false;
        Voice.Detach();
        SetStatus("Busy", isHost ? "正在创建语音房间…" : "正在连接语音房间…");

        _sessionCts = new CancellationTokenSource();
        _room = new VoiceRoom(code!, isHost, endpoint, Voice);
        _room.Status += text => SetStatus(_room?.IsConnected == true ? "Ready" : "Busy", text);
        _room.Connected += _ => SetStatus("Ready", "语音直连已建立，可以直接说话了。");
        _room.PunchFailed += reason =>
        {
            PunchFailed = true;
            SetStatus("Danger", reason);
        };
        _room.Disconnected += () => SetStatus("Busy", "对方已离开语音房。房间保持开启，等待重新连接…");
        _room.Faulted += ex => Serilog.Log.Warning(ex, "P2P 语音隧道收发环异常");

        try
        {
            await _room.StartAsync(_sessionCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 用户点了停止
        }
    }

    /// <summary>开启或关闭语音采集/播放（手动关闭后，本次会话重连不会自动再开麦）。</summary>
    public void SetVoiceEnabled(bool enabled)
    {
        if (_room is not null)
            _room.SetVoiceEnabled(enabled);
        else if (enabled)
            Voice.Start();
        else
            Voice.Stop();

        NotifyChanged();
    }

    /// <summary>停止当前语音房间（幂等）。</summary>
    public async Task StopAsync()
    {
        IsRunning = false;
        Voice.Detach();
        Voice.Stop();

        try { _sessionCts?.Cancel(); } catch { /* 已取消 */ }

        if (_room is not null)
        {
            await _room.DisposeAsync().ConfigureAwait(false);
            _room = null;
        }

        try { _sessionCts?.Dispose(); } catch { /* 已释放 */ }
        _sessionCts = null;
        PunchFailed = false;
        SetStatus("Idle", string.Empty);
    }

    private void SetStatus(string level, string text)
    {
        if (string.Equals(StatusLevel, level, StringComparison.Ordinal)
            && string.Equals(StatusText, text, StringComparison.Ordinal))
            return;

        Serilog.Log.Information("P2P 语音：{Level} — {Text}", level, text);
        StatusLevel = level;
        StatusText = text;
        NotifyChanged();
    }

    private void NotifyChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { Serilog.Log.Debug(ex, "P2P 语音状态通知失败"); }
    }

    public void Dispose()
    {
        try { _sessionCts?.Cancel(); } catch { /* 已取消 */ }
        try { _room?.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { /* 退出中 */ }
        _room = null;
        Voice.Changed -= NotifyChanged;
        Voice.Dispose();
        _sessionCts?.Dispose();
    }
}
