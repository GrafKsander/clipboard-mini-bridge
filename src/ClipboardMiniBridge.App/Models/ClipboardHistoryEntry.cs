namespace ClipboardMiniBridge.Models;

public enum ClipboardContentType
{
    Text,
    Image
}

public sealed record ClipboardHistoryEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public ClipboardContentType ContentType { get; init; }

    public string? TextContent { get; init; }

    // Generated file name only; never an absolute or caller-supplied path.
    public string? ImageFileName { get; init; }

    public string? MimeType { get; init; }

    public long? SizeBytes { get; init; }

    public string? Sha256 { get; init; }

    public string? SourceDeviceId { get; init; }

    public string? SourceDeviceName { get; init; }

    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    public bool IsPinned { get; init; }

    public bool IsSensitive { get; init; }
}
