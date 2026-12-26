using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace VibrancyLink;

/// <summary>
/// 信令传输层：一条「一行一条 JSON」的双向文本通道。
///
/// 上层 <see cref="SignalingClient"/> 只认这个接口，所以传输可以从裸 TCP
/// 换成 WebSocket 而不动房间协议。两种实现：
///   - <see cref="TcpSignalingTransport"/>：老服务器，host:port；
///   - <see cref="WebSocketTransport"/>：Vercel，wss://host/api/ws。
/// </summary>
internal interface ISignalingTransport : IAsyncDisposable
{
    /// <summary>连上服务器；失败抛 <see cref="SignalingException"/>。</summary>
    Task ConnectAsync(string endpoint, CancellationToken ct);

    /// <summary>发一条消息（实现负责补帧/换行）。</summary>
    Task SendAsync(string line, CancellationToken ct);

    /// <summary>收一条消息；返回 null 表示对端关闭。</summary>
    Task<string?> ReceiveAsync(CancellationToken ct);
}

/// <summary>裸 TCP 传输：老 <c>VibrancyLink.Server</c> 用的 host:port。</summary>
internal sealed class TcpSignalingTransport : ISignalingTransport
{
    private TcpClient? _tcp;
    private StreamReader? _reader;
    private StreamWriter? _writer;

    public async Task ConnectAsync(string endpoint, CancellationToken ct)
    {
        var (host, port) = SignalingClient.ParseEndpoint(endpoint);
        _tcp = new TcpClient();

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            await _tcp.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            throw new SignalingException(
                $"连不上信令服务器 {host}:{port}。请检查网络，或让房主确认服务器地址没填错。");
        }

        var stream = _tcp.GetStream();
        _reader = new StreamReader(stream, Encoding.UTF8);
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
    }

    public async Task SendAsync(string line, CancellationToken ct)
    {
        if (_writer is not null)
            await _writer.WriteLineAsync(line).WaitAsync(ct).ConfigureAwait(false);
    }

    public async Task<string?> ReceiveAsync(CancellationToken ct)
    {
        if (_reader is null)
            return null;
        return await _reader.ReadLineAsync(ct).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        try { _writer?.Dispose(); } catch { /* 已释放 */ }
        try { _reader?.Dispose(); } catch { /* 已释放 */ }
        try { _tcp?.Dispose(); } catch { /* 已释放 */ }
        _writer = null;
        _reader = null;
        _tcp = null;
        return ValueTask.CompletedTask;
    }
}
