namespace ClipboardMiniBridge.Models;

internal sealed record ClipboardImagePacket(
    string TransferId,
    string MimeType,
    byte[] ImageBytes,
    string Sha256);
