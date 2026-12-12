using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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
    private SslStream? _activeStream;
    private X509Certificate2? _serverCertificate;
    private readonly Dictionary<string, FileStream> _inboundChunks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _inboundChunkNames = new(StringComparer.Ordinal);
    private readonly string _sessionId = Guid.NewGuid().ToString("N");
    private readonly string _lastPeerIpFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NearLink",
        "last_peer_ip.txt");
    private readonly string _relayFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NearLink",
        "relay.json");
    private string? _lastPeerIp;
    private CancellationTokenSource? _transferCts;
    private RelayConfig _relayConfig = new();
    private RelayTunnel? _relayTunnel;

    public string DeviceId { get; } = Environment.MachineName + "-" + Environment.UserName;
    public string DeviceName { get; } = Environment.MachineName;
    public string PairingPin { get; private set; } = GeneratePin();
    public string? PeerIpAddress { get; private set; }

    public bool RelayEnabled => !string.IsNullOrWhiteSpace(_relayConfig.Url);
    public string? RelayUrl => RelayEnabled ? _relayConfig.Url : null;
    public string RelayRoom => _relayConfig.Room;

    /// <summary>Human-readable relay state for the settings card. Fired on a background thread.</summary>
    public event Action<string>? RelayStatusChanged;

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
    public event Action<List<ContactItem>>? ContactsReceived;
    public event Action<MediaStateModel>? MediaStateReceived;
    public event Action<string, string>? CameraPhotoReceived;
    public event Action<string>? WallpaperReceived;
    public event Action<string>? ScreenFrameReceived;
    public event Action<string, string, int>? TransferProgress;
    public event Action<string>? LogMessage;

    public void Start()
    {
        LoadTrustedDevices();
        try
        {
            if (File.Exists(_lastPeerIpFile))
            {
                string saved = File.ReadAllText(_lastPeerIpFile).Trim();
                // Older builds could persist the relay's loopback address here.
                if (IPAddress.TryParse(saved, out var savedIp) && !IPAddress.IsLoopback(savedIp))
                {
                    _lastPeerIp = saved;
                }
            }
        }
        catch { }
        _serverCertificate = CreateServerCertificate();
        _tcpListener = new TcpListener(IPAddress.Any, NearLinkPorts.ControlTcpPort);
        _tcpListener.Start();

        LoadRelayConfig();
        RestartRelayTunnel();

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

    public IReadOnlyList<string> GetTrustedDevices() => _trustedTokens.Keys.ToList();

    public void RemoveTrustedDevice(string deviceId)
    {
        if (_trustedTokens.Remove(deviceId))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_trustedFile)!);
                File.WriteAllText(_trustedFile, JsonSerializer.Serialize(_trustedTokens, NearLinkJsonContext.Default.DictionaryStringString));
            }
            catch
            {
            }
            LogMessage?.Invoke($"Unpaired {deviceId}");
        }
    }

    public string GetPairingQrPayload() =>
        $"nearlink://pair?ip={GetLocalIpAddress()}&port={NearLinkPorts.ControlTcpPort}&pin={PairingPin}&name={Uri.EscapeDataString(DeviceName)}";

    public void CancelActiveTransfer()
    {
        try { _transferCts?.Cancel(); } catch { }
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
        await _sendLock.WaitAsync(_cts.Token);
        _transferCts?.Dispose();
        _transferCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        var xferCt = _transferCts.Token;
        try
        {
            var stream = _activeStream;
            if (stream is null)
            {
                return;
            }
            long totalSize = new FileInfo(filePath).Length;
            int totalChunks = totalSize > 0 ? (int)((totalSize + ChunkSize - 1) / ChunkSize) : 1;
            string transferId = $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{fileName.GetHashCode():X}";
            await using var file = File.OpenRead(filePath);
            byte[] buffer = new byte[ChunkSize];
            int seq = 0;
            long sent = 0;
            while (true)
            {
                int n = await file.ReadAsync(buffer.AsMemory(0, buffer.Length), xferCt);
                if (n <= 0 && seq > 0)
                {
                    break;
                }
                await WireFraming.WriteChunkAsync(stream, new WireMessage
                {
                    Type = "file_chunk",
                    TransferId = transferId,
                    FileName = fileName,
                    Seq = seq,
                    TotalChunks = totalChunks,
                }, buffer.AsMemory(0, n), xferCt);
                sent += n;
                seq++;
                TransferProgress?.Invoke(fileName, "Sending", totalSize > 0 ? (int)(sent * 100 / totalSize) : 100);
                if (n == 0)
                {
                    break;
                }
            }
            TransferProgress?.Invoke(fileName, "Sending", 100);
        }
        catch (OperationCanceledException)
        {
            TransferProgress?.Invoke(fileName, "Cancelled", 100);
            LogMessage?.Invoke($"Cancelled sending {fileName}");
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

    private const int ChunkSize = 512 * 1024;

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

    public async Task RequestContactsAsync() =>
        await SendAsync(new WireMessage { Type = "contacts_request" });

    public async Task SendSetVolumeAsync(int volume) =>
        await SendAsync(new WireMessage { Type = "set_volume", Volume = volume });

    public async Task SendRingPhoneAsync(int seconds = 12) =>
        await SendAsync(new WireMessage { Type = "ring_phone", DurationMs = seconds * 1000 });

    public async Task RequestCameraCaptureAsync() =>
        await SendAsync(new WireMessage { Type = "camera_capture" });

    public async Task SendMutedAppsAsync(IEnumerable<string> packages) =>
        await SendAsync(new WireMessage { Type = "set_muted_apps", MutedApps = packages.ToList() });

    public async Task SendClipboardWatchAsync(bool enabled) =>
        await SendAsync(new WireMessage { Type = "clipboard_watch", Enabled = enabled });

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
        await _sendLock.WaitAsync(_cts.Token);
        try
        {
            var stream = _activeStream;
            if (stream is null)
            {
                return;
            }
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
            SessionId = _sessionId,
            TcpPort = NearLinkPorts.ControlTcpPort,
        }));

        long lastLoopMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (nowMs - lastLoopMs > 10000)
                {
                    // System likely resumed from sleep/hibernate; clear stale socket so phone reconnects cleanly
                    try { _activeClient?.Dispose(); } catch { }
                    _activeClient = null;
                    _activeStream = null;
                    StatusChanged?.Invoke(new DeviceStatusModel
                    {
                        DeviceName = "Reconnecting...",
                        IsConnected = false,
                    });
                }
                lastLoopMs = nowMs;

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
                    if (_activeStream is null && IPAddress.TryParse(_lastPeerIp, out var lastIp))
                    {
                        await udp.SendAsync(announce, announce.Length, new IPEndPoint(lastIp, NearLinkPorts.DiscoveryUdpPort));
                    }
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
            using var raw = client.GetStream();
            using var stream = new SslStream(raw, leaveInnerStreamOpen: false);
            try
            {
                await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _serverCertificate,
                    ClientCertificateRequired = false,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                }, ct);
            }
            catch (Exception ex)
            {
                LogMessage?.Invoke($"TLS handshake failed: {ex.Message}");
                return;
            }

            var first = await WireFraming.ReadMessageAsync(stream, ct);
            if (first is null)
            {
                return;
            }

            bool viaRelay = client.Client.RemoteEndPoint is IPEndPoint remote &&
                            IPAddress.IsLoopback(remote.Address);
            string peerName = first.DeviceName ?? "Android Phone";
            string peerId = first.DeviceId ?? peerName;

            // Pairing is a local trust ceremony: the 6-digit PIN never travels
            // over the internet, so a relayed connection may only present an
            // existing token.
            if (first.Type == "pair_request" && viaRelay)
            {
                await WireFraming.WriteMessageAsync(stream, new WireMessage
                {
                    Type = "pair_response",
                    Accepted = false,
                }, ct);
                LogMessage?.Invoke($"Rejected internet pairing from {peerName} — pair on the same Wi-Fi first");
                return;
            }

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
                    RelayUrl = RelayUrl,
                    RelayRoom = RelayEnabled ? _relayConfig.Room : null,
                    RelayToken = RelayEnabled ? _relayConfig.Token : null,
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
                    RelayUrl = RelayUrl,
                    RelayRoom = RelayEnabled ? _relayConfig.Room : null,
                    RelayToken = RelayEnabled ? _relayConfig.Token : null,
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
            if (!viaRelay)
            {
                PeerIpAddress = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString();
                if (!string.IsNullOrEmpty(PeerIpAddress))
                {
                    _lastPeerIp = PeerIpAddress;
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(_lastPeerIpFile)!);
                        File.WriteAllText(_lastPeerIpFile, PeerIpAddress);
                    }
                    catch { }
                }
            }
            else
            {
                // Keep the last LAN address: it is what discovery re-announces to.
                PeerIpAddress = null;
                RelayStatusChanged?.Invoke("Phone connected over internet");
            }

            LogMessage?.Invoke(viaRelay ? $"Connected to {peerName} (internet relay)" : $"Connected to {peerName}");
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
                    if (msg.Type == "file_chunk")
                    {
                        var rawChunk = await WireFraming.ReadRawAsync(stream, msg.Length ?? 0, ct);
                        if (rawChunk is null)
                        {
                            break;
                        }
                        ReceiveChunk(msg, rawChunk);
                    }
                    else
                    {
                        DispatchIncoming(peerName, msg);
                    }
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
                foreach (var kv in _inboundChunks.ToList())
                {
                    try { kv.Value.Dispose(); } catch { }
                    _inboundChunks.Remove(kv.Key);
                    _inboundChunkNames.Remove(kv.Key);
                    string part = Path.Combine(DownloadsFolder, $".{kv.Key}.part");
                    try { if (File.Exists(part)) File.Delete(part); } catch { }
                }
                if (ReferenceEquals(_activeStream, stream))
                {
                    _activeStream = null;
                    _activeClient = null;
                    StatusChanged?.Invoke(new DeviceStatusModel
                    {
                        DeviceName = "Not connected",
                        IsConnected = false,
                    });
                    if (viaRelay)
                    {
                        RelayStatusChanged?.Invoke(_relayTunnel?.IsConnected == true
                            ? "Relay tunnel up — waiting for phone"
                            : "Relay reconnecting...");
                    }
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
                    VolumePercent = msg.Volume ?? -1,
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
                    GroupCount = msg.GroupCount ?? 1,
                });
                break;

            case "media_state":
                MediaStateReceived?.Invoke(new MediaStateModel
                {
                    Title = msg.MediaTitle ?? string.Empty,
                    Artist = msg.MediaArtist ?? string.Empty,
                    Album = msg.MediaAlbum ?? string.Empty,
                    IsPlaying = msg.MediaIsPlaying ?? false,
                    AlbumArtBase64 = msg.MediaArtBase64,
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
                    try
                    {
                        var path = SaveBytesToDownloads(msg.FileName, Convert.FromBase64String(msg.Base64Data));
                        PhotoSaved?.Invoke(msg.FileName, path);
                    }
                    catch (Exception ex)
                    {
                        LogMessage?.Invoke($"Photo decode failed: {ex.Message}");
                    }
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
                    Timestamp = msg.Timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                });
                break;

            case "apps_response":
                if (msg.Apps is not null)
                {
                    AppsReceived?.Invoke(msg.Apps);
                }
                break;

            case "contacts_response":
                if (msg.Contacts is not null)
                {
                    ContactsReceived?.Invoke(msg.Contacts);
                }
                break;

            case "camera_response":
                if (!string.IsNullOrEmpty(msg.Base64Data))
                {
                    CameraPhotoReceived?.Invoke(msg.FileName ?? $"camera_{DateTime.Now:HHmmss}.jpg", msg.Base64Data);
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

    private void ReceiveChunk(WireMessage msg, byte[] data)
    {
        string transferId = msg.TransferId ?? string.Empty;
        string fileName = msg.FileName ?? "file.bin";
        if (string.IsNullOrEmpty(transferId))
        {
            return;
        }
        try
        {
            int seq = msg.Seq ?? 0;
            int total = msg.TotalChunks ?? 1;
            if (seq == 0)
            {
                Directory.CreateDirectory(DownloadsFolder);
                string temp = Path.Combine(DownloadsFolder, $".{transferId}.part");
                var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
                if (_inboundChunks.TryGetValue(transferId, out var old))
                {
                    old.Dispose();
                }
                _inboundChunks[transferId] = fs;
                _inboundChunkNames[transferId] = fileName;
            }
            if (_inboundChunks.TryGetValue(transferId, out var stream))
            {
                stream.Write(data, 0, data.Length);
                TransferProgress?.Invoke(fileName, "Receiving", total > 0 ? (seq + 1) * 100 / total : 50);
                if (seq + 1 >= total)
                {
                    stream.Dispose();
                    _inboundChunks.Remove(transferId);
                    _inboundChunkNames.Remove(transferId, out var name);
                    string safe = Path.GetFileName(name ?? fileName);
                    string target = Path.Combine(DownloadsFolder, safe);
                    if (File.Exists(target))
                    {
                        string stem = Path.GetFileNameWithoutExtension(safe);
                        string ext = Path.GetExtension(safe);
                        target = Path.Combine(DownloadsFolder, $"{stem}_{DateTime.Now:yyyyMMdd_HHmmss}{ext}");
                    }
                    File.Move(Path.Combine(DownloadsFolder, $".{transferId}.part"), target);
                    long size = new FileInfo(target).Length;
                    FileReceived?.Invoke(new FileTransferItem
                    {
                        FileName = Path.GetFileName(target),
                        Direction = "Received",
                        SizeLabel = FormatSize(size),
                        SavedPath = target,
                    });
                    TransferProgress?.Invoke(fileName, "Receiving", 100);
                }
            }
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"Chunk receive failed: {ex.Message}");
        }
    }

    private static X509Certificate2 CreateServerCertificate()
    {
        string certPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NearLink",
            "server_cert.pfx");
        try
        {
            if (File.Exists(certPath))
            {
                var loaded = X509CertificateLoader.LoadPkcs12FromFile(certPath, password: null);
                if (loaded.NotAfter > DateTime.UtcNow.AddDays(7))
                {
                    return loaded;
                }
                loaded.Dispose();
            }
        }
        catch
        {
        }

        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=NearLink Local Server",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        using var cert = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(5));
        byte[] pfx = cert.Export(X509ContentType.Pfx);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(certPath)!);
            File.WriteAllBytes(certPath, pfx);
        }
        catch
        {
        }
        return X509CertificateLoader.LoadPkcs12(pfx, password: null);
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

    private static string RandomToken(int bytes) =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes)).ToLowerInvariant();

    private void LoadRelayConfig()
    {
        try
        {
            if (File.Exists(_relayFile))
            {
                var loaded = JsonSerializer.Deserialize(
                    File.ReadAllText(_relayFile),
                    NearLinkJsonContext.Default.RelayConfig);
                if (loaded is not null)
                {
                    // A hand-edited or older file may contain nulls.
                    _relayConfig = new RelayConfig
                    {
                        Url = loaded.Url ?? string.Empty,
                        Room = loaded.Room ?? string.Empty,
                        Token = loaded.Token ?? string.Empty,
                    };
                }
            }
        }
        catch
        {
            _relayConfig = new RelayConfig();
        }

        bool dirty = false;
        if (_relayConfig.Room.Length < 16)
        {
            _relayConfig.Room = RandomToken(16);
            dirty = true;
        }
        if (_relayConfig.Token.Length < 16)
        {
            _relayConfig.Token = RandomToken(32);
            dirty = true;
        }
        if (dirty)
        {
            SaveRelayConfig();
        }
    }

    private void SaveRelayConfig()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_relayFile)!);
            File.WriteAllText(
                _relayFile,
                JsonSerializer.Serialize(_relayConfig, NearLinkJsonContext.Default.RelayConfig));
        }
        catch
        {
        }
    }

    /// <summary>
    /// Enables or disables the internet relay. An empty URL turns it off.
    /// Returns false when the URL is not a valid http(s)/ws(s) endpoint.
    /// </summary>
    public bool ConfigureRelay(string? url)
    {
        string trimmed = (url ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            _relayConfig.Url = string.Empty;
            SaveRelayConfig();
            RestartRelayTunnel();
            return true;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != "https" && parsed.Scheme != "http" &&
             parsed.Scheme != "wss" && parsed.Scheme != "ws"))
        {
            RelayStatusChanged?.Invoke("Relay URL must start with https:// (or wss://)");
            return false;
        }

        _relayConfig.Url = trimmed.TrimEnd('/');
        if (_relayConfig.Room.Length < 16)
        {
            _relayConfig.Room = RandomToken(16);
        }
        if (_relayConfig.Token.Length < 16)
        {
            _relayConfig.Token = RandomToken(32);
        }
        SaveRelayConfig();
        RestartRelayTunnel();
        return true;
    }

    private void RestartRelayTunnel()
    {
        StopRelayTunnel();

        if (!RelayEnabled)
        {
            RelayStatusChanged?.Invoke("Relay off — LAN only");
            return;
        }

        Uri endpoint;
        try
        {
            var builder = new UriBuilder(_relayConfig.Url!);
            if (builder.Scheme == "https")
            {
                builder.Scheme = "wss";
            }
            else if (builder.Scheme == "http")
            {
                builder.Scheme = "ws";
            }

            string path = builder.Path.TrimEnd('/');
            builder.Path = $"{path}/v1/ws/{_relayConfig.Room}";
            builder.Query = $"role=pc&token={Uri.EscapeDataString(_relayConfig.Token)}";
            endpoint = builder.Uri;
        }
        catch
        {
            RelayStatusChanged?.Invoke("Relay URL is invalid");
            return;
        }

        var tunnel = new RelayTunnel(
            endpoint,
            NearLinkPorts.ControlTcpPort,
            message => RelayStatusChanged?.Invoke(message));
        tunnel.ConnectionChanged += up => RelayStatusChanged?.Invoke(
            up ? "Relay tunnel up — waiting for phone" : "Relay reconnecting...");
        _relayTunnel = tunnel;
        RelayStatusChanged?.Invoke("Relay connecting...");
        tunnel.Start();
    }

    private void StopRelayTunnel()
    {
        var tunnel = _relayTunnel;
        _relayTunnel = null;
        try
        {
            tunnel?.Dispose();
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        StopRelayTunnel();
        _tcpListener?.Stop();
        _activeClient?.Dispose();
        foreach (var fs in _inboundChunks.Values)
        {
            try { fs.Dispose(); } catch { }
        }
        _serverCertificate?.Dispose();
        _cts.Dispose();
        _sendLock.Dispose();
    }
}
