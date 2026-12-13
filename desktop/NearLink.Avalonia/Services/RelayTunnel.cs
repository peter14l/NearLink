using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;

namespace NearLink.Avalonia.Services;

/// <summary>
/// Dumb byte tunnel between a relay WebSocket and the local NearLink TLS
/// listener. The TLS session that the phone runs is end-to-end: this class only
/// moves ciphertext, so the pinned certificate model is unchanged.
/// </summary>
internal sealed class RelayTunnel : IDisposable
{
    private const int BufferSize = 32 * 1024;

    private readonly Uri _endpoint;
    private readonly int _localPort;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private int _connected;

    public RelayTunnel(Uri endpoint, int localPort, Action<string> log)
    {
        _endpoint = endpoint;
        _localPort = localPort;
        _log = log;
    }

    public bool IsConnected => Volatile.Read(ref _connected) == 1;

    public event Action<bool>? ConnectionChanged;

    public void Start()
    {
        _loop ??= Task.Run(() => RunAsync(_cts.Token));
    }

    private async Task RunAsync(CancellationToken ct)
    {
        int delaySeconds = 3;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RunSessionAsync(ct);
                delaySeconds = 3;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log($"Relay: {ex.Message}");
            }

            SetConnected(false);
            if (ct.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            delaySeconds = Math.Min(delaySeconds * 2, 10);
        }

        SetConnected(false);
    }

    private async Task RunSessionAsync(CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

        await ws.ConnectAsync(_endpoint, ct);

        using var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(IPAddress.Loopback, _localPort, ct);
        using var stream = tcp.GetStream();

        SetConnected(true);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var toRelay = PumpToRelayAsync(stream, ws, linked.Token);
        var fromRelay = PumpFromRelayAsync(ws, stream, linked.Token);

        await Task.WhenAny(toRelay, fromRelay);
        linked.Cancel();

        try { tcp.Close(); } catch { }
        try { ws.Abort(); } catch { }

        try
        {
            await Task.WhenAll(toRelay, fromRelay);
        }
        catch
        {
        }
    }

    private static async Task PumpToRelayAsync(Stream stream, WebSocket ws, CancellationToken ct)
    {
        byte[] buffer = new byte[BufferSize];
        while (!ct.IsCancellationRequested)
        {
            int read = await stream.ReadAsync(buffer, ct);
            if (read <= 0)
            {
                break;
            }

            await ws.SendAsync(
                buffer.AsMemory(0, read),
                WebSocketMessageType.Binary,
                endOfMessage: true,
                ct);
        }
    }

    private static async Task PumpFromRelayAsync(WebSocket ws, Stream stream, CancellationToken ct)
    {
        byte[] buffer = new byte[BufferSize];
        while (!ct.IsCancellationRequested)
        {
            WebSocketReceiveResult result;
            try
            {
                result = await ws.ReceiveAsync(buffer, ct);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
            {
                break;
            }

            if (result.MessageType == WebSocketMessageType.Close)
            {
                break;
            }

            if (result.Count > 0)
            {
                await stream.WriteAsync(buffer.AsMemory(0, result.Count), ct);
                await stream.FlushAsync(ct);
            }
        }
    }

    private void SetConnected(bool connected)
    {
        int next = connected ? 1 : 0;
        if (Interlocked.Exchange(ref _connected, next) == next)
        {
            return;
        }
        try
        {
            ConnectionChanged?.Invoke(connected);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
    }
}
