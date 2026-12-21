using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ClipboardMiniBridge.Services;

internal sealed record ClipboardTextPacket(string Type, string Content, long? TimestampUnixMs);

internal static class ClipboardTextProtocol
{
    public const string ClipboardPacketType = "kdeconnect.clipboard";
    public const string ClipboardConnectPacketType = "kdeconnect.clipboard.connect";
    private const int MaximumPacketLineBytes = 512 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static byte[] CreateClipboardPacket(string content) =>
        CreatePacket(ClipboardPacketType, content, null);

    public static byte[] CreateConnectPacket(string content, long timestampUnixMs) =>
        CreatePacket(ClipboardConnectPacketType, content, timestampUnixMs);

    private static byte[] CreatePacket(string type, string content, long? timestampUnixMs)
    {
        var body = new Dictionary<string, object?>
        {
            ["content"] = content
        };

        if (timestampUnixMs is long timestamp)
        {
            body["timestamp"] = timestamp;
        }

        var json = JsonSerializer.Serialize(new
        {
            id = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            type,
            body
        }, JsonOptions);

        var line = Encoding.UTF8.GetBytes(json + "\n");
        if (line.Length - 1 > MaximumPacketLineBytes)
        {
            throw new InvalidDataException("The clipboard text packet exceeds the 512 KiB packet-header limit.");
        }

        return line;
    }

    public static bool TryParse(string json, out ClipboardTextPacket? packet)
    {
        packet = null;

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (!root.TryGetProperty("type", out var typeElement) ||
                typeElement.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("body", out var body) ||
                body.ValueKind != JsonValueKind.Object ||
                !body.TryGetProperty("content", out var contentElement) ||
                contentElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var type = typeElement.GetString() ?? string.Empty;
            if (type == ClipboardPacketType)
            {
                packet = new ClipboardTextPacket(type, contentElement.GetString() ?? string.Empty, null);
                return true;
            }

            if (type == ClipboardConnectPacketType &&
                body.TryGetProperty("timestamp", out var timestampElement) &&
                timestampElement.TryGetInt64(out var timestamp) &&
                timestamp >= DateTimeOffset.MinValue.ToUnixTimeMilliseconds() &&
                timestamp <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            {
                packet = new ClipboardTextPacket(
                    type,
                    contentElement.GetString() ?? string.Empty,
                    timestamp);
                return true;
            }

            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
