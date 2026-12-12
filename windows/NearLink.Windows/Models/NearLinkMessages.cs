using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;

namespace NearLink_Windows.Models;

public static class NearLinkPorts
{
    public const int DiscoveryUdpPort = 49152;
    public const int ControlTcpPort = 49153;
}

public sealed class DeviceStatusModel
{
    public string DeviceName { get; set; } = "Not connected";
    public int BatteryPercent { get; set; }
    public bool IsCharging { get; set; }
    public string RingerMode { get; set; } = "normal";
    public bool DndEnabled { get; set; }
    public bool IsConnected { get; set; }
    public int VolumePercent { get; set; } = -1;
}

public sealed class NotificationItem
{
    public string Id { get; set; } = string.Empty;
    public string PackageName { get; set; } = string.Empty;
    public string AppName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public long Timestamp { get; set; }
    public bool CanReply { get; set; }
    public string? AppIconBase64 { get; set; }
    public int GroupCount { get; set; } = 1;

    [JsonIgnore]
    public BitmapImage? AppIconImage { get; set; }

    [JsonIgnore]
    public bool HasIcon => AppIconImage is not null;

    [JsonIgnore]
    public bool HasNoIcon => AppIconImage is null;

    [JsonIgnore]
    public string GroupLabel => GroupCount > 1 ? $"×{GroupCount}" : string.Empty;

    public string TimeLabel =>
        Timestamp > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(Timestamp).LocalDateTime.ToString("HH:mm")
            : DateTime.Now.ToString("HH:mm");

    public string AppInitial =>
        string.IsNullOrWhiteSpace(AppName) ? "?" : AppName.Trim()[..1].ToUpperInvariant();
}

public sealed class PhotoItem : INotifyPropertyChanged
{
    private double _tileWidth = 168;
    private double _thumbHeight = 120;

    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long Timestamp { get; set; }
    public string ThumbnailBase64 { get; set; } = string.Empty;

    [JsonIgnore]
    public BitmapImage? ThumbnailImage { get; set; }

    [JsonIgnore]
    public double TileWidth
    {
        get => _tileWidth;
        set { _tileWidth = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TileWidth))); }
    }

    [JsonIgnore]
    public double ThumbHeight
    {
        get => _thumbHeight;
        set { _thumbHeight = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThumbHeight))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class FileTransferItem
{
    public string FileName { get; set; } = string.Empty;
    public string Direction { get; set; } = "Received";
    public string SizeLabel { get; set; } = string.Empty;
    public string SavedPath { get; set; } = string.Empty;
    public string TimeLabel { get; set; } = DateTime.Now.ToString("HH:mm:ss");
}

public sealed class SmsMessageItem
{
    public string Address { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public long Timestamp { get; set; }
    public bool IsIncoming { get; set; } = true;

    public string TimeLabel =>
        Timestamp > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(Timestamp).LocalDateTime.ToString("MMM d, HH:mm")
            : DateTime.Now.ToString("HH:mm");
}

public sealed class CallEventModel
{
    public string State { get; set; } = "idle";
    public string Number { get; set; } = string.Empty;
    public string CallerName { get; set; } = string.Empty;
    public long Timestamp { get; set; }
    public string TimeLabel =>
        Timestamp > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(Timestamp).LocalDateTime.ToString("MMM d, HH:mm")
            : DateTime.Now.ToString("HH:mm");

    public string DisplayCaller =>
        !string.IsNullOrWhiteSpace(CallerName) && !string.IsNullOrWhiteSpace(Number)
            ? $"{CallerName} ({Number})"
            : !string.IsNullOrWhiteSpace(CallerName)
                ? CallerName
                : !string.IsNullOrWhiteSpace(Number)
                    ? Number
                    : "Unknown number";

    public string StateLabel => State switch
    {
        "ringing" => "Incoming call",
        "offhook" => "In progress",
        "idle" => "Ended",
        "Incoming" or "INCOMING_TYPE" => "Incoming",
        "Outgoing" or "OUTGOING_TYPE" => "Outgoing",
        "Missed" or "MISSED_TYPE" => "Missed",
        "Declined" or "REJECTED_TYPE" => "Declined",
        "Voicemail" or "VOICEMAIL_TYPE" => "Voicemail",
        "Blocked" or "BLOCKED_TYPE" => "Blocked",
        _ => string.IsNullOrWhiteSpace(State) ? "Call" : State,
    };
}

public sealed class ContactItem
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Number { get; set; } = string.Empty;

    public string DisplayName =>
        string.IsNullOrWhiteSpace(Name)
            ? (string.IsNullOrWhiteSpace(Number) ? "Unknown" : Number)
            : (string.IsNullOrWhiteSpace(Number) ? Name : $"{Name} — {Number}");

    public string Initial =>
        string.IsNullOrWhiteSpace(Name) ? "#" : Name.Trim()[..1].ToUpperInvariant();
}

public sealed class MediaStateModel
{
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public bool IsPlaying { get; set; }
    public string? AlbumArtBase64 { get; set; }

    [JsonIgnore]
    public BitmapImage? AlbumArtImage { get; set; }

    public bool HasArt => AlbumArtImage is not null;
    public bool HasNoArt => AlbumArtImage is null;
    public bool HasTrack => !string.IsNullOrWhiteSpace(Title);
}

public sealed class ClipboardHistoryItem
{
    public string Text { get; set; } = string.Empty;
    public string TimeLabel { get; set; } = DateTime.Now.ToString("HH:mm:ss");
    public string Preview => Text.Length <= 90 ? Text.Replace('\n', ' ') : Text[..90].Replace('\n', ' ') + "…";
}

public sealed class AndroidAppItem
{
    public string PackageName { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string? IconBase64 { get; set; }

    [JsonIgnore]
    public BitmapImage? IconImage { get; set; }

    [JsonIgnore]
    public bool HasIcon => IconImage is not null;

    [JsonIgnore]
    public bool HasNoIcon => IconImage is null;

    public string Initial => string.IsNullOrWhiteSpace(Label) ? "?" : Label.Trim()[..1].ToUpperInvariant();
}

public sealed class WireMessage
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("deviceId")]
    public string? DeviceId { get; set; }

    [JsonPropertyName("deviceName")]
    public string? DeviceName { get; set; }

    [JsonPropertyName("platform")]
    public string? Platform { get; set; }

    [JsonPropertyName("sessionId")]
    public string? SessionId { get; set; }

    [JsonPropertyName("tcpPort")]
    public int? TcpPort { get; set; }

    [JsonPropertyName("pin")]
    public string? Pin { get; set; }

    [JsonPropertyName("accepted")]
    public bool? Accepted { get; set; }

    [JsonPropertyName("authToken")]
    public string? AuthToken { get; set; }

    [JsonPropertyName("batteryPercent")]
    public int? BatteryPercent { get; set; }

    [JsonPropertyName("isCharging")]
    public bool? IsCharging { get; set; }

    [JsonPropertyName("ringerMode")]
    public string? RingerMode { get; set; }

    [JsonPropertyName("dndEnabled")]
    public bool? DndEnabled { get; set; }

    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("packageName")]
    public string? PackageName { get; set; }

    [JsonPropertyName("appName")]
    public string? AppName { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("text")]
    public string? Text { get; set; }

    [JsonPropertyName("timestamp")]
    public long? Timestamp { get; set; }

    [JsonPropertyName("canReply")]
    public bool? CanReply { get; set; }

    [JsonPropertyName("replyText")]
    public string? ReplyText { get; set; }

    [JsonPropertyName("appIconBase64")]
    public string? AppIconBase64 { get; set; }

    [JsonPropertyName("action")]
    public string? Action { get; set; }

    [JsonPropertyName("fileName")]
    public string? FileName { get; set; }

    [JsonPropertyName("mimeType")]
    public string? MimeType { get; set; }

    [JsonPropertyName("base64Data")]
    public string? Base64Data { get; set; }

    [JsonPropertyName("limit")]
    public int? Limit { get; set; }

    [JsonPropertyName("photos")]
    public List<PhotoItem>? Photos { get; set; }

    [JsonPropertyName("address")]
    public string? Address { get; set; }

    [JsonPropertyName("body")]
    public string? Body { get; set; }

    [JsonPropertyName("threads")]
    public List<SmsMessageItem>? Threads { get; set; }

    [JsonPropertyName("state")]
    public string? State { get; set; }

    [JsonPropertyName("number")]
    public string? Number { get; set; }

    [JsonPropertyName("callerName")]
    public string? CallerName { get; set; }

    [JsonPropertyName("calls")]
    public List<CallEventModel>? Calls { get; set; }

    [JsonPropertyName("apps")]
    public List<AndroidAppItem>? Apps { get; set; }

    [JsonPropertyName("contacts")]
    public List<ContactItem>? Contacts { get; set; }

    [JsonPropertyName("mutedApps")]
    public List<string>? MutedApps { get; set; }

    [JsonPropertyName("volume")]
    public int? Volume { get; set; }

    [JsonPropertyName("tls")]
    public bool? Tls { get; set; }

    [JsonPropertyName("mediaTitle")]
    public string? MediaTitle { get; set; }

    [JsonPropertyName("mediaArtist")]
    public string? MediaArtist { get; set; }

    [JsonPropertyName("mediaAlbum")]
    public string? MediaAlbum { get; set; }

    [JsonPropertyName("mediaIsPlaying")]
    public bool? MediaIsPlaying { get; set; }

    [JsonPropertyName("mediaArtBase64")]
    public string? MediaArtBase64 { get; set; }

    [JsonPropertyName("groupCount")]
    public int? GroupCount { get; set; }

    [JsonPropertyName("transferId")]
    public string? TransferId { get; set; }

    [JsonPropertyName("seq")]
    public int? Seq { get; set; }

    [JsonPropertyName("totalChunks")]
    public int? TotalChunks { get; set; }

    [JsonPropertyName("length")]
    public int? Length { get; set; }

    [JsonPropertyName("enabled")]
    public bool? Enabled { get; set; }

    [JsonPropertyName("x1")]
    public double? X1 { get; set; }

    [JsonPropertyName("y1")]
    public double? Y1 { get; set; }

    [JsonPropertyName("x2")]
    public double? X2 { get; set; }

    [JsonPropertyName("y2")]
    public double? Y2 { get; set; }

    [JsonPropertyName("durationMs")]
    public long? DurationMs { get; set; }

    [JsonPropertyName("relayUrl")]
    public string? RelayUrl { get; set; }

    [JsonPropertyName("relayRoom")]
    public string? RelayRoom { get; set; }

    [JsonPropertyName("relayToken")]
    public string? RelayToken { get; set; }
}

/// <summary>
/// Relay slot shared with the phone at pairing time. The URL is the deployed
/// Cloudflare Worker; room/token are generated locally and never leave the two
/// devices except as part of the TLS-protected pairing exchange.
/// </summary>
public sealed class RelayConfig
{
    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("room")]
    public string Room { get; set; } = string.Empty;

    [JsonPropertyName("token")]
    public string Token { get; set; } = string.Empty;
}

[JsonSourceGenerationOptions(
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(WireMessage))]
[JsonSerializable(typeof(RelayConfig))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal partial class NearLinkJsonContext : JsonSerializerContext
{
}

public static class WireFraming
{
    private const int MaxFrameBytes = 64 * 1024 * 1024;

    public static async Task WriteMessageAsync(Stream stream, WireMessage message, CancellationToken ct)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(message, NearLinkJsonContext.Default.WireMessage);
        byte[] header = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)json.Length);
        await stream.WriteAsync(header, ct);
        await stream.WriteAsync(json, ct);
        await stream.FlushAsync(ct);
    }

    /// <summary>
    /// Writes a JSON chunk header followed immediately by raw bytes. Unlike base64 JSON payloads this
    /// keeps the transfer binary and lets either side stream multi-GB files with bounded memory.
    /// </summary>
    public static async Task WriteChunkAsync(Stream stream, WireMessage meta, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        meta.Length = data.Length;
        await WriteMessageAsync(stream, meta, ct);
        await stream.WriteAsync(data, ct);
        await stream.FlushAsync(ct);
    }

    public static async Task<byte[]?> ReadRawAsync(Stream stream, int length, CancellationToken ct)
    {
        if (length <= 0 || length > 8 * 1024 * 1024)
        {
            return null;
        }
        byte[] buffer = new byte[length];
        int read = await ReadExactAsync(stream, buffer, ct);
        return read == 0 ? null : buffer;
    }

    public static async Task<WireMessage?> ReadMessageAsync(Stream stream, CancellationToken ct)
    {
        byte[] header = new byte[4];
        int read = await ReadExactAsync(stream, header, ct);
        if (read == 0)
        {
            return null;
        }

        uint length = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (length == 0 || length > MaxFrameBytes)
        {
            throw new InvalidDataException($"Invalid frame length: {length}");
        }

        byte[] payload = new byte[length];
        await ReadExactAsync(stream, payload, ct);
        return JsonSerializer.Deserialize(payload, NearLinkJsonContext.Default.WireMessage);
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
            if (n == 0)
            {
                if (total == 0)
                {
                    return 0;
                }
                throw new EndOfStreamException("Unexpected EOF while reading NearLink frame.");
            }
            total += n;
        }
        return total;
    }

    public static string SerializeDiscovery(WireMessage msg) =>
        Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(msg, NearLinkJsonContext.Default.WireMessage));

    public static WireMessage? DeserializeDiscovery(byte[] data)
    {
        try
        {
            return JsonSerializer.Deserialize(data, NearLinkJsonContext.Default.WireMessage);
        }
        catch
        {
            return null;
        }
    }
}
