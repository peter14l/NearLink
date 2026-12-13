using System.IO;
using System.Net.Sockets;
using System.Text;

namespace NearLink.Avalonia.Services;

public sealed class SingleInstanceGuard : IDisposable
{
    private readonly string _socketPath;
    private readonly CancellationTokenSource _cts = new();
    private Socket? _serverSocket;

    public event Action? ActivateRequested;

    public bool IsPrimary { get; private set; }

    public SingleInstanceGuard()
    {
        string user = Environment.UserName.Replace('/', '_');
        _socketPath = Path.Combine(Path.GetTempPath(), $"nearlink-{user}.sock");
    }

    public bool TryAcquire()
    {
        // First try to signal an already running instance.
        if (TrySignalExisting())
        {
            IsPrimary = false;
            return false;
        }

        // Clean up any stale socket file left by a crash.
        try
        {
            if (File.Exists(_socketPath))
            {
                File.Delete(_socketPath);
            }
        }
        catch
        {
        }

        try
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Bind(new UnixDomainSocketEndPoint(_socketPath));
            socket.Listen(4);
            _serverSocket = socket;
            IsPrimary = true;
            _ = Task.Run(() => ListenLoopAsync(_cts.Token));
            return true;
        }
        catch
        {
            // Fall back to allowing startup if Unix socket cannot be created.
            IsPrimary = true;
            return true;
        }
    }

    private bool TrySignalExisting()
    {
        try
        {
            if (!File.Exists(_socketPath))
            {
                return false;
            }
            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            client.Connect(new UnixDomainSocketEndPoint(_socketPath));
            byte[] payload = Encoding.UTF8.GetBytes("ACTIVATE\n");
            client.Send(payload);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        var server = _serverSocket;
        if (server is null)
        {
            return;
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var client = await server.AcceptAsync(ct);
                byte[] buf = new byte[64];
                int n = await client.ReceiveAsync(buf, SocketFlags.None, ct);
                if (n > 0)
                {
                    ActivateRequested?.Invoke();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _serverSocket?.Dispose(); } catch { }
        if (IsPrimary)
        {
            try
            {
                if (File.Exists(_socketPath))
                {
                    File.Delete(_socketPath);
                }
            }
            catch
            {
            }
        }
        _cts.Dispose();
    }
}
