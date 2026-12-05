using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NearLink_Windows.Models;

namespace NearLink_Windows.Services;

public sealed class NearLinkServer : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly string _trustedFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NearLink",
        "trusted_devices.json");
    private Dictionary<string, string> _trustedTokens = new(StringComparer.Ordinal);
    private TcpListener? _tcpListener;
    private TcpClient? _activeClient;
    private NetworkStream? _activeStream;

    public string DeviceId { get; } = Environment.MachineName + "-" + Environment.UserName;
    public string DeviceName { get; } = Environment.MachineName;
    public string PairingPin { get; private set; } = GeneratePin();
    public string? PeerIpAddress { get; private set; }

    public string DownloadsFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Downloads",
        "NearLink");

    public event Action<DeviceStatusModel>? StatusChanged;
    public event Action<NotificationItem>? NotificationPosted;
    public event Action<string>? NotificationRemoved;
    public event Action<string>? ClipboardReceived;
    public event Action<FileTransferItem>? FileReceived;
    public event Action<List<PhotoItem>>? PhotosReceived;
    public event Action<string, string>? PhotoSaved;
    public event Action<List<SmsMessageItem>>? SmsThreadsReceived;
    public event Action<List<CallEventModel>>? CallLogReceived;
    public event Action<CallEventModel>? CallEventReceived;
    public event Action<List<AndroidAppItem>>? AppsReceived;
    public event Action<string>? WallpaperReceived;
    public event Action<string>? ScreenFrameReceived;
    public event Action<string, string, int>? TransferProgress;
    public event Action<string>? LogMessage;

    public void Start()
    {
        LoadTrustedDevices();
        _tcpListener = new TcpListener(IPAddress.Any, NearLinkPorts.ControlTcpPort);
        _tcpListener.Start();

        _ = Task.Run(() => RunDiscoveryLoopAsync(_cts.Token));
        _ = Task.Run(() => RunAcceptLoopAsync(_cts.Token));
        if (_trustedTokens.Count > 0)
        {
            var firstDevice = _trustedTokens.Keys.First();
            StatusChanged?.Invoke(new DeviceStatusModel
            {
                DeviceName = $"{firstDevice} (waiting to reconnect...)",
                IsConnected = false,
            });
            LogMessage?.Invoke($"Paired with {firstDevice} — auto-reconnect ready");
        }
        else
        {
            LogMessage?.Invoke($"Listening on {GetLocalIpAddress()}:{NearLinkPorts.ControlTcpPort} (PIN {PairingPin})");
        }
    }

    public void RegeneratePin()
    {
        PairingPin = GeneratePin();
        LogMessage?.Invoke($"New pairing PIN: {PairingPin}");
    }

    public async Task SendSetModeAsync(string ringerMode, bool dndEnabled)
    {
        await SendAsync(new WireMessage
        {
            Type = "set_mode",
            RingerMode = ringerMode,
            DndEnabled = dndEnabled,
        });
    }

    public async Task SendNotificationReplyAsync(string notificationId, string replyText)
    {
        await SendAsync(new WireMessage
        {
            Type = "notification_reply",
            Id = notificationId,
            ReplyText = replyText,
        });
    }

    public async Task SendNotificationDismissAsync(string notificationId)
    {
        await SendAsync(new WireMessage
        {
            Type = "notification_dismiss",
            Id = notificationId,
        });
    }

    public async Task SendMediaCommandAsync(string action)
    {
        await SendAsync(new WireMessage
        {
            Type = "media_command",
            Action = action,
        });
    }

    public async Task SendClipboardAsync(string text)
    {
        await SendAsync(new WireMessage
        {
            Type = "clipboard_sync",
            Text = text,
        });
    }

    public async Task SendFileAsync(string filePath)
    {
        string fileName = Path.GetFileName(filePath);
        TransferProgress?.Invoke(fileName, "Sending", 15);
        byte[] bytes = await File.ReadAllBytesAsync(filePath, _cts.Token);
        TransferProgress?.Invoke(fileName, "Sending", 65);
        await SendAsync(new WireMessage
        {
            Type = "file_transfer",
            FileName = fileName,
            Base64Data = Convert.ToBase64String(bytes),
        });
        TransferProgress?.Invoke(fileName, "Sending", 100);
    }

    public async Task RequestPhotosAsync(int limit = 120) =>
        await SendAsync(new WireMessage { Type = "photos_request", Limit = limit });

    public async Task RequestFullPhotoAsync(string id) =>
        await SendAsync(new WireMessage { Type = "photo_full_request", Id = id });

    public async Task RequestSmsThreadsAsync() =>
        await SendAsync(new WireMessage { Type = "sms_threads_request" });

    public async Task RequestCallLogAsync() =>
        await SendAsync(new WireMessage { Type = "call_log_request" });

    public async Task SendSmsAsync(string address, string body) =>
        await SendAsync(new WireMessage { Type = "sms_send", Address = address, Body = body });

    public async Task SendCallActionAsync(string action, string? number = null) =>
        await SendAsync(new WireMessage { Type = "call_action", Action = action, Number = number });

    public async Task RequestAppsAsync() =>
        await SendAsync(new WireMessage { Type = "apps_request" });

    public async Task StartScreenStreamAsync(string? packageName = null) =>
        await SendAsync(new WireMessage { Type = "screen_stream_start", PackageName = packageName });

    public async Task StopScreenStreamAsync() =>
        await SendAsync(new WireMessage { Type = "screen_stream_stop" });

    public async Task SendScreenTouchAsync(string action, double x1 = 0, double y1 = 0, double x2 = 0, double y2 = 0, long durationMs = 150) =>
        await SendAsync(new WireMessage
        {
            Type = "screen_touch",
            Action = action,
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            DurationMs = durationMs,
        });

    private async Task SendAsync(WireMessage msg)
    {
        var stream = _activeStream;
        if (stream is null)
        {
            return;
        }

        await _sendLock.WaitAsync(_cts.Token);
        try
        {
            await WireFraming.WriteMessageAsync(stream, msg, _cts.Token);
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"Send failed: {ex.Message}");
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task RunDiscoveryLoopAsync(CancellationToken ct)
    {
        using var udp = new UdpClient(NearLinkPorts.DiscoveryUdpPort)
        {
            EnableBroadcast = true,
        };

        var announce = Encoding.UTF8.GetBytes(WireFraming.SerializeDiscovery(new WireMessage
        {
            Type = "discover",
            DeviceId = DeviceId,
            DeviceName = DeviceName,
            Platform = "windows",
            TcpPort = NearLinkPorts.ControlTcpPort,
        }));

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var receiveTask = udp.ReceiveAsync(ct).AsTask();
                var delayTask = Task.Delay(TimeSpan.FromSeconds(3), ct);
                var completed = await Task.WhenAny(receiveTask, delayTask);

                if (completed == receiveTask)
                {
                    var res = await receiveTask;
                    var msg = WireFraming.DeserializeDiscovery(res.Buffer);
                    if (msg?.Type == "discover" && msg.Platform == "android")
                    {
                        await udp.SendAsync(announce, announce.Length, res.RemoteEndPoint);
                    }
                }
                else
                {
                    await udp.SendAsync(announce, announce.Length, new IPEndPoint(IPAddress.Broadcast, NearLinkPorts.DiscoveryUdpPort));
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(1000, ct);
            }
        }
    }

    private async Task RunAcceptLoopAsync(CancellationToken ct)
    {
        if (_tcpListener is null)
        {
            return;
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await _tcpListener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                LogMessage?.Invoke($"Accept error: {ex.Message}");
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.NoDelay = true;
            using var stream = client.GetStream();

            var first = await WireFraming.ReadMessageAsync(stream, ct);
            if (first is null)
            {
                return;
            }

            string peerName = first.DeviceName ?? "Android Phone";
            string peerId = first.DeviceId ?? peerName;
            if (first.Type == "pair_request")
            {
                bool ok = string.Equals(first.Pin?.Trim(), PairingPin, StringComparison.Ordinal);
                string? token = ok ? Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) : null;
                if (ok && token is not null)
                {
                    SaveTrustedDevice(peerId, token);
                }
                await WireFraming.WriteMessageAsync(stream, new WireMessage
                {
                    Type = "pair_response",
                    Accepted = ok,
                    DeviceId = DeviceId,
                    DeviceName = DeviceName,
                    AuthToken = token,
                }, ct);

                if (!ok)
                {
                    LogMessage?.Invoke($"Rejected pairing from {peerName} (wrong PIN)");
                    return;
                }
            }
            else if (first.Type == "hello")
            {
                bool trusted = !string.IsNullOrEmpty(first.AuthToken) &&
                               _trustedTokens.TryGetValue(peerId, out var saved) &&
                               CryptographicOperations.FixedTimeEquals(
                                   Encoding.UTF8.GetBytes(saved),
                                   Encoding.UTF8.GetBytes(first.AuthToken));
                await WireFraming.WriteMessageAsync(stream, new WireMessage
                {
                    Type = "pair_response",
                    Accepted = trusted,
                    DeviceId = DeviceId,
                    DeviceName = DeviceName,
                }, ct);
                if (!trusted)
                {
                    LogMessage?.Invoke($"Rejected unauthenticated reconnect from {peerName}");
                    return;
                }
            }
            else
            {
                return;
            }

            _activeClient?.Dispose();
            _activeClient = client;
            _activeStream = stream;
            PeerIpAddress = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString();

            LogMessage?.Invoke($"Connected to {peerName}");
            StatusChanged?.Invoke(new DeviceStatusModel
            {
                DeviceName = peerName,
                IsConnected = true,
            });

            try
            {
                using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _ = Task.Run(async () =>
                {
                    while (!heartbeatCts.Token.IsCancellationRequested)
                    {
                        await Task.Delay(5000, heartbeatCts.Token);
                        await SendAsync(new WireMessage { Type = "ping" });
                    }
                }, heartbeatCts.Token);

                while (!ct.IsCancellationRequested)
                {
                    var msg = await WireFraming.ReadMessageAsync(stream, ct);
                    if (msg is null)
                    {
                        break;
                    }
                    DispatchIncoming(peerName, msg);
                }
                heartbeatCts.Cancel();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                LogMessage?.Invoke($"Connection closed: {ex.Message}");
            }
            finally
            {
                if (ReferenceEquals(_activeStream, stream))
                {
                    _activeStream = null;
                    _activeClient = null;
                    StatusChanged?.Invoke(new DeviceStatusModel
                    {
                        DeviceName = "Not connected",
                        IsConnected = false,
                    });
                }
            }
        }
    }

    private void DispatchIncoming(string peerName, WireMessage msg)
    {
        switch (msg.Type)
        {
            case "device_status":
                StatusChanged?.Invoke(new DeviceStatusModel
                {
                    DeviceName = peerName,
                    IsConnected = true,
                    BatteryPercent = msg.BatteryPercent ?? 0,
                    IsCharging = msg.IsCharging ?? false,
                    RingerMode = msg.RingerMode ?? "normal",
                    DndEnabled = msg.DndEnabled ?? false,
                });
                break;

            case "notification_posted":
                NotificationPosted?.Invoke(new NotificationItem
                {
                    Id = msg.Id ?? Guid.NewGuid().ToString("N"),
                    PackageName = msg.PackageName ?? string.Empty,
                    AppName = msg.AppName ?? "App",
                    Title = msg.Title ?? string.Empty,
                    Text = msg.Text ?? string.Empty,
                    Timestamp = msg.Timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    CanReply = msg.CanReply ?? false,
                    AppIconBase64 = msg.AppIconBase64,
                });
                break;

            case "device_wallpaper":
                if (!string.IsNullOrEmpty(msg.Base64Data))
                {
                    WallpaperReceived?.Invoke(msg.Base64Data);
                }
                break;

            case "notification_removed":
                if (!string.IsNullOrEmpty(msg.Id))
                {
                    NotificationRemoved?.Invoke(msg.Id);
                }
                break;

            case "clipboard_sync":
                if (msg.Text is not null)
                {
                    ClipboardReceived?.Invoke(msg.Text);
                }
                break;

            case "file_transfer":
                if (!string.IsNullOrEmpty(msg.FileName) && !string.IsNullOrEmpty(msg.Base64Data))
                {
                    SaveReceivedFile(msg.FileName, msg.Base64Data);
                }
                break;

            case "photos_response":
                if (msg.Photos is not null)
                {
                    PhotosReceived?.Invoke(msg.Photos);
                }
                break;

            case "photo_full_response":
                if (!string.IsNullOrEmpty(msg.FileName) && !string.IsNullOrEmpty(msg.Base64Data))
                {
                    var path = SaveBytesToDownloads(msg.FileName, Convert.FromBase64String(msg.Base64Data));
                    PhotoSaved?.Invoke(msg.FileName, path);
                }
                break;

            case "sms_threads_response":
                if (msg.Threads is not null)
                {
                    SmsThreadsReceived?.Invoke(msg.Threads);
                }
                break;

            case "call_log_response":
                if (msg.Calls is not null)
                {
                    CallLogReceived?.Invoke(msg.Calls);
                }
                break;

            case "call_event":
                CallEventReceived?.Invoke(new CallEventModel
                {
                    State = msg.State ?? "idle",
                    Number = msg.Number ?? string.Empty,
                    CallerName = msg.CallerName ?? string.Empty,
                });
                break;

            case "apps_response":
                if (msg.Apps is not null)
                {
                    AppsReceived?.Invoke(msg.Apps);
                }
                break;

            case "screen_frame":
                if (!string.IsNullOrEmpty(msg.Base64Data))
                {
                    ScreenFrameReceived?.Invoke(msg.Base64Data);
                }
                break;
        }
    }

    private void SaveReceivedFile(string fileName, string base64Data)
    {
        byte[] bytes = Convert.FromBase64String(base64Data);
        string savedPath = SaveBytesToDownloads(fileName, bytes);
        FileReceived?.Invoke(new FileTransferItem
        {
            FileName = Path.GetFileName(savedPath),
            Direction = "Received",
            SizeLabel = FormatSize(bytes.Length),
            SavedPath = savedPath,
        });
    }

    private string SaveBytesToDownloads(string fileName, byte[] bytes)
    {
        Directory.CreateDirectory(DownloadsFolder);
        string safeName = Path.GetFileName(fileName);
        string target = Path.Combine(DownloadsFolder, safeName);
        if (File.Exists(target))
        {
            string stem = Path.GetFileNameWithoutExtension(safeName);
            string ext = Path.GetExtension(safeName);
            target = Path.Combine(DownloadsFolder, $"{stem}_{DateTime.Now:yyyyMMdd_HHmmss}{ext}");
        }
        File.WriteAllBytes(target, bytes);
        return target;
    }

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double val = bytes;
        foreach (var u in units)
        {
            if (val < 1024 || u == "GB")
            {
                return u == "B" ? $"{bytes} B" : $"{val:F1} {u}";
            }
            val /= 1024;
        }
        return $"{val:F1} GB";
    }

    public static string GetLocalIpAddress()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up ||
                ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }
            foreach (var addr in ni.GetIPProperties().UnicastAddresses)
            {
                if (addr.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    return addr.Address.ToString();
                }
            }
        }
        return "127.0.0.1";
    }

    private void LoadTrustedDevices()
    {
        try
        {
            if (File.Exists(_trustedFile))
            {
                var loaded = JsonSerializer.Deserialize(File.ReadAllText(_trustedFile), NearLinkJsonContext.Default.DictionaryStringString);
                if (loaded is not null)
                {
                    _trustedTokens = new Dictionary<string, string>(loaded, StringComparer.Ordinal);
                }
            }
        }
        catch
        {
            _trustedTokens = new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private void SaveTrustedDevice(string deviceId, string token)
    {
        _trustedTokens[deviceId] = token;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_trustedFile)!);
            File.WriteAllText(_trustedFile, JsonSerializer.Serialize(_trustedTokens, NearLinkJsonContext.Default.DictionaryStringString));
        }
        catch
        {
        }
    }

    private static string GeneratePin() =>
        RandomNumberGenerator.GetInt32(100000, 1000000).ToString();

    public void Dispose()
    {
        _cts.Cancel();
        _tcpListener?.Stop();
        _activeClient?.Dispose();
        _cts.Dispose();
        _sendLock.Dispose();
    }
}
