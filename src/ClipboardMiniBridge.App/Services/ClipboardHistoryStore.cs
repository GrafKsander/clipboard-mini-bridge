using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClipboardMiniBridge.Models;

namespace ClipboardMiniBridge.Services;

/// <summary>
/// Local, portable clipboard history storage. Text metadata is stored in JSON;
/// image bytes are stored as separate files below data/history/images.
/// </summary>
internal sealed class ClipboardHistoryStore
{
    public const long MaximumImageSizeBytes = 128L * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly IReadOnlyDictionary<string, string> ImageExtensions =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["image/jpeg"] = ".jpg",
            ["image/jpg"] = ".jpg",
            ["image/png"] = ".png",
            ["image/webp"] = ".webp",
            ["image/gif"] = ".gif",
            ["image/bmp"] = ".bmp",
            ["image/heic"] = ".heic",
            ["image/heif"] = ".heif",
            ["image/avif"] = ".avif"
        };

    private readonly object _gate = new();
    private readonly string _historyDirectory;
    private readonly string _imageDirectory;
    private readonly string _metadataPath;
    private List<ClipboardHistoryEntry> _entries;
    private bool _metadataContainsInvalidEntries;
    private int _maximumUnpinnedEntries;
    private int _retentionDays;

    public ClipboardHistoryStore(int maximumUnpinnedEntries = 100, int retentionDays = 30)
    {
        _maximumUnpinnedEntries = Math.Clamp(maximumUnpinnedEntries, 5, 100);
        _retentionDays = Math.Max(0, retentionDays);
        _historyDirectory = Path.Combine(SettingsStore.DataDirectory, "history");
        _imageDirectory = Path.Combine(_historyDirectory, "images");
        _metadataPath = Path.Combine(_historyDirectory, "items.json");

        Directory.CreateDirectory(_imageDirectory);
        _entries = LoadEntries();
        if (_metadataContainsInvalidEntries)
        {
            CleanupTemporaryFilesOnly();
        }
        else
        {
            CleanupOrphanedFiles();
        }

        PruneEntries();
    }

    public void ConfigureRetention(int maximumUnpinnedEntries, int retentionDays)
    {
        lock (_gate)
        {
            _maximumUnpinnedEntries = Math.Clamp(maximumUnpinnedEntries, 5, 100);
            _retentionDays = Math.Max(0, retentionDays);
            PruneEntries();
        }
    }

    public IReadOnlyList<ClipboardHistoryEntry> GetAll()
    {
        lock (_gate)
        {
            PruneEntries();
            return _entries
                .OrderByDescending(entry => entry.CreatedAtUtc)
                .ToArray();
        }
    }

    public ClipboardHistoryEntry AddText(
        string text,
        string? sourceDeviceName = null,
        string? sourceDeviceId = null,
        DateTimeOffset? createdAtUtc = null,
        bool isSensitive = false)
    {
        ArgumentNullException.ThrowIfNull(text);

        var entry = new ClipboardHistoryEntry
        {
            ContentType = ClipboardContentType.Text,
            TextContent = text,
            IsSensitive = isSensitive,
            SourceDeviceName = NormalizeOptional(sourceDeviceName),
            SourceDeviceId = NormalizeOptional(sourceDeviceId),
            CreatedAtUtc = (createdAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime()
        };

        lock (_gate)
        {
            _entries.Add(entry);
            try
            {
                SaveEntries();
            }
            catch
            {
                _entries.Remove(entry);
                throw;
            }

            PruneEntries();
        }

        return entry;
    }

    /// <summary>
    /// Streams an image to a temporary file, enforces the protocol size ceiling,
    /// computes SHA-256, then atomically moves it into the image store.
    /// The caller retains ownership of <paramref name="imageStream"/>.
    /// </summary>
    public ClipboardHistoryEntry AddImage(
        Stream imageStream,
        string mimeType,
        string? sourceDeviceName = null,
        string? sourceDeviceId = null,
        DateTimeOffset? createdAtUtc = null,
        bool isSensitive = false)
    {
        ArgumentNullException.ThrowIfNull(imageStream);
        if (!imageStream.CanRead)
        {
            throw new ArgumentException("The image stream must be readable.", nameof(imageStream));
        }

        var normalizedMimeType = (mimeType ?? string.Empty).Trim().ToLowerInvariant();
        if (!ImageExtensions.TryGetValue(normalizedMimeType, out var extension))
        {
            throw new InvalidDataException($"Unsupported image MIME type: {mimeType}");
        }

        lock (_gate)
        {
            var id = Guid.NewGuid();
            var fileName = id.ToString("N") + extension;
            var temporaryPath = Path.Combine(_imageDirectory, "." + id.ToString("N") + ".tmp");
            var finalPath = Path.Combine(_imageDirectory, fileName);
            long totalBytes = 0;
            string sha256;

            try
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using (var output = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 64 * 1024,
                    FileOptions.SequentialScan))
                {
                    var buffer = new byte[64 * 1024];
                    int read;
                    while ((read = imageStream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        totalBytes += read;
                        if (totalBytes > MaximumImageSizeBytes)
                        {
                            throw new InvalidDataException("The image exceeds the 128 MiB storage limit.");
                        }

                        hash.AppendData(buffer, 0, read);
                        output.Write(buffer, 0, read);
                    }

                    output.Flush(flushToDisk: true);
                }

                if (totalBytes == 0)
                {
                    throw new InvalidDataException("The image payload is empty.");
                }

                sha256 = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                File.Move(temporaryPath, finalPath);

                var entry = new ClipboardHistoryEntry
                {
                    Id = id,
                    ContentType = ClipboardContentType.Image,
                    IsSensitive = isSensitive,
                    ImageFileName = fileName,
                    MimeType = normalizedMimeType,
                    SizeBytes = totalBytes,
                    Sha256 = sha256,
                    SourceDeviceName = NormalizeOptional(sourceDeviceName),
                    SourceDeviceId = NormalizeOptional(sourceDeviceId),
                    CreatedAtUtc = (createdAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime()
                };

                _entries.Add(entry);
                try
                {
                    SaveEntries();
                }
                catch
                {
                    _entries.Remove(entry);
                    TryDelete(finalPath);
                    throw;
                }

                PruneEntries();
                return entry;
            }
            catch
            {
                TryDelete(temporaryPath);
                throw;
            }
        }
    }

    public bool SetPinned(Guid id, bool isPinned)
    {
        lock (_gate)
        {
            var index = _entries.FindIndex(entry => entry.Id == id);
            if (index < 0)
            {
                return false;
            }

            var previous = _entries[index];
            if (previous.IsPinned == isPinned)
            {
                return true;
            }

            _entries[index] = previous with { IsPinned = isPinned };
            try
            {
                SaveEntries();
            }
            catch
            {
                _entries[index] = previous;
                throw;
            }

            PruneEntries();
            return true;
        }
    }

    public bool Delete(Guid id)
    {
        lock (_gate)
        {
            var index = _entries.FindIndex(entry => entry.Id == id);
            if (index < 0)
            {
                return false;
            }

            var removed = _entries[index];
            _entries.RemoveAt(index);
            try
            {
                SaveEntries();
            }
            catch
            {
                _entries.Insert(index, removed);
                throw;
            }

            DeleteImageForEntry(removed);
            return true;
        }
    }

    public int Clear(bool includePinned = true)
    {
        lock (_gate)
        {
            var previous = _entries;
            _entries = includePinned
                ? new List<ClipboardHistoryEntry>()
                : previous.Where(entry => entry.IsPinned).ToList();
            var removedCount = previous.Count - _entries.Count;
            try
            {
                SaveEntries();
            }
            catch
            {
                _entries = previous;
                throw;
            }

            _metadataContainsInvalidEntries = false;
            CleanupOrphanedFiles();
            return removedCount;
        }
    }

    public string? GetImagePath(ClipboardHistoryEntry entry)
    {
        if (entry.ContentType != ClipboardContentType.Image ||
            string.IsNullOrWhiteSpace(entry.ImageFileName) ||
            !IsSafeImageFileName(entry.ImageFileName))
        {
            return null;
        }

        return Path.Combine(_imageDirectory, entry.ImageFileName);
    }

    private void PruneEntries()
    {
        // Preserve rejected metadata records for manual recovery. The loader
        // deliberately avoids rewriting a file when any record was invalid.
        if (_metadataContainsInvalidEntries) return;

        var unpinned = _entries.Where(entry => !entry.IsPinned).ToList();
        var removed = new List<ClipboardHistoryEntry>();

        if (_retentionDays > 0)
        {
            var cutoff = DateTimeOffset.UtcNow.AddDays(-_retentionDays);
            removed.AddRange(unpinned.Where(entry => entry.CreatedAtUtc < cutoff));
        }

        var expiredIds = removed.Select(entry => entry.Id).ToHashSet();
        var remaining = unpinned
            .Where(entry => !expiredIds.Contains(entry.Id))
            .OrderByDescending(entry => entry.CreatedAtUtc)
            .ToList();

        if (remaining.Count > _maximumUnpinnedEntries)
        {
            removed.AddRange(remaining.Skip(_maximumUnpinnedEntries));
        }

        if (removed.Count == 0) return;

        var removedIds = removed.Select(entry => entry.Id).ToHashSet();
        var previousEntries = _entries;
        _entries = _entries.Where(entry => !removedIds.Contains(entry.Id)).ToList();
        try
        {
            SaveEntries();
        }
        catch
        {
            _entries = previousEntries;
            throw;
        }

        foreach (var entry in removed)
        {
            DeleteImageForEntry(entry);
        }
    }

    private List<ClipboardHistoryEntry> LoadEntries()
    {
        if (!File.Exists(_metadataPath))
        {
            return new List<ClipboardHistoryEntry>();
        }

        try
        {
            var json = File.ReadAllText(_metadataPath);
            var entries = JsonSerializer.Deserialize<List<ClipboardHistoryEntry>>(json, JsonOptions)
                          ?? new List<ClipboardHistoryEntry>();

            // Keep valid records available, but avoid orphan cleanup if any metadata
            // record was rejected: its image file may still be useful for recovery.
            var validEntries = new List<ClipboardHistoryEntry>();
            foreach (var entry in entries)
            {
                if (IsValidEntry(entry))
                {
                    validEntries.Add(entry);
                }
                else
                {
                    _metadataContainsInvalidEntries = true;
                }
            }

            return validEntries
                .GroupBy(entry => entry.Id)
                .Select(group => group.First())
                .ToList();
        }
        catch (JsonException exception)
        {
            // Preserve a damaged metadata file for manual recovery; never silently overwrite it.
            throw new InvalidDataException(
                "Clipboard history metadata is invalid. The original file was left untouched.",
                exception);
        }
    }

    private void SaveEntries()
    {
        Directory.CreateDirectory(_historyDirectory);
        var temporaryPath = _metadataPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(_entries, JsonOptions);
            File.WriteAllText(temporaryPath, json);
            File.Move(temporaryPath, _metadataPath, overwrite: true);
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    private void CleanupTemporaryFilesOnly()
    {
        foreach (var path in Directory.EnumerateFiles(_imageDirectory, ".*.tmp", SearchOption.TopDirectoryOnly))
        {
            TryDelete(path);
        }
    }

    private void CleanupOrphanedFiles()
    {
        var referencedFiles = _entries
            .Where(entry => entry.ContentType == ClipboardContentType.Image)
            .Select(entry => entry.ImageFileName)
            .Where(fileName => !string.IsNullOrWhiteSpace(fileName))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var path in Directory.EnumerateFiles(_imageDirectory, "*", SearchOption.TopDirectoryOnly))
        {
            var fileName = Path.GetFileName(path);
            var isTemporaryFile = fileName.StartsWith(".", StringComparison.Ordinal) &&
                                  fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
            var isManagedImage = IsManagedImageFileName(fileName);

            if (isTemporaryFile || (isManagedImage && !referencedFiles.Contains(fileName)))
            {
                TryDelete(path);
            }
        }
    }

    private void DeleteImageForEntry(ClipboardHistoryEntry entry)
    {
        var path = GetImagePath(entry);
        if (path is not null)
        {
            TryDelete(path);
        }
    }

    private static bool IsValidEntry(ClipboardHistoryEntry entry)
    {
        if (entry.Id == Guid.Empty || entry.CreatedAtUtc == default)
        {
            return false;
        }

        return entry.ContentType switch
        {
            ClipboardContentType.Text => entry.TextContent is not null,
            ClipboardContentType.Image =>
                IsSafeImageFileName(entry.ImageFileName) &&
                entry.MimeType is not null &&
                ImageExtensions.ContainsKey(entry.MimeType) &&
                entry.SizeBytes is > 0 and <= MaximumImageSizeBytes &&
                entry.Sha256 is { Length: 64 },
            _ => false
        };
    }

    private static bool IsSafeImageFileName(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName) &&
        string.Equals(fileName, Path.GetFileName(fileName), StringComparison.Ordinal) &&
        IsManagedImageFileName(fileName);

    private static bool IsManagedImageFileName(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        return Guid.TryParseExact(baseName, "N", out _) &&
               ImageExtensions.Values.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Orphan cleanup is best-effort; a later startup can retry.
        }
    }
}
