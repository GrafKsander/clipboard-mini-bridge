using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace ClipboardMiniBridge.Services;

internal static class PairingProtocol
{
    public const string PacketType = "kdeconnect.pair";
    private const long AllowedTimestampDifferenceSeconds = 1800;

    public static byte[] CreatePacket(bool pair, long? timestamp = null)
    {
        var body = timestamp.HasValue
            ? JsonSerializer.SerializeToUtf8Bytes(new { pair, timestamp = timestamp.Value })
            : JsonSerializer.SerializeToUtf8Bytes(new { pair });

        using var document = JsonDocument.Parse(body);
        var packet = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            type = PacketType,
            body = document.RootElement
        });

        var line = new byte[packet.Length + 1];
        Buffer.BlockCopy(packet, 0, line, 0, packet.Length);
        line[^1] = (byte)'\n';
        return line;
    }

    public static bool TryParse(byte[] utf8Line, out bool pair, out long? timestamp)
    {
        pair = false;
        timestamp = null;

        try
        {
            using var document = JsonDocument.Parse(utf8Line, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (!root.TryGetProperty("type", out var type) ||
                type.GetString() != PacketType ||
                !root.TryGetProperty("body", out var body) ||
                body.ValueKind != JsonValueKind.Object ||
                !body.TryGetProperty("pair", out var pairElement) ||
                pairElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return false;
            }

            pair = pairElement.GetBoolean();
            if (body.TryGetProperty("timestamp", out var timestampElement))
            {
                if (timestampElement.ValueKind == JsonValueKind.Number &&
                    timestampElement.TryGetInt64(out var numericTimestamp))
                {
                    timestamp = numericTimestamp;
                }
                else if (timestampElement.ValueKind == JsonValueKind.String &&
                         long.TryParse(timestampElement.GetString(), out numericTimestamp))
                {
                    timestamp = numericTimestamp;
                }
                else
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    public static bool IsTimestampValid(long timestamp)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return timestamp >= now - AllowedTimestampDifferenceSeconds &&
               timestamp <= now + AllowedTimestampDifferenceSeconds;
    }

    public static string GetVerificationCode(
        X509Certificate2 localCertificate,
        X509Certificate2 remoteCertificate,
        long timestamp)
    {
        using var localEcdsa = localCertificate.GetECDsaPublicKey()
            ?? throw new CryptographicException("Local KDE Connect certificate has no ECDSA public key.");
        using var remoteEcdsa = remoteCertificate.GetECDsaPublicKey()
            ?? throw new CryptographicException("Peer KDE Connect certificate has no ECDSA public key.");
        var localKey = localEcdsa.ExportSubjectPublicKeyInfo();
        var remoteKey = remoteEcdsa.ExportSubjectPublicKeyInfo();

        // Matches PairingHandler.sortedConcat() in the Android fork exactly:
        // the lexicographically larger unsigned byte array is concatenated first.
        var compare = CompareUnsigned(localKey, remoteKey);
        var concatenated = compare < 0
            ? remoteKey.Concat(localKey).ToArray()
            : localKey.Concat(remoteKey).ToArray();

        var timestampBytes = Encoding.UTF8.GetBytes(timestamp.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
        var input = new byte[concatenated.Length + timestampBytes.Length];
        Buffer.BlockCopy(concatenated, 0, input, 0, concatenated.Length);
        Buffer.BlockCopy(timestampBytes, 0, input, concatenated.Length, timestampBytes.Length);

        return Convert.ToHexString(SHA256.HashData(input))[..8];
    }

    private static int CompareUnsigned(byte[] left, byte[] right)
    {
        var length = Math.Min(left.Length, right.Length);
        for (var index = 0; index < length; index++)
        {
            var comparison = left[index].CompareTo(right[index]);
            if (comparison != 0) return comparison;
        }

        return left.Length.CompareTo(right.Length);
    }
}
