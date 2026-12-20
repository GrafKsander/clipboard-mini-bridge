using System.IO;
using System.IO.Compression;
using System.Text.Json;
using ClipboardMiniBridge.Models;

namespace ClipboardMiniBridge.Services;

/// <summary>
/// Backs up only user settings and local clipboard history. Future device
/// certificates and pairing identity are intentionally excluded.
/// </summary>
internal static class AppBackupService
{
    private const long MaximumBackupSize = 4L * 1024 * 1024 * 1024;
    private static readonly string[] AllowedImageExtensions =
        [".jpg", ".png", ".webp", ".gif", ".bmp", ".heic", ".heif", ".avif"];

    public static void CreateBackup(string destinationPath)
    {
        var dataDirectory = SettingsStore.DataDirectory;
        Directory.CreateDirectory(dataDirectory);
        SettingsStore.Save(SettingsStore.Load());

        var settingsPath = Path.Combine(dataDirectory, "settings.json");
        long totalSize = new FileInfo(settingsPath).Length;
        var historyDirectory = Path.Combine(dataDirectory, "history");
        var files = new List<(string Path, string EntryName)>();

        if (Directory.Exists(historyDirectory))
        {
            foreach (var file in Directory.EnumerateFiles(historyDirectory, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(dataDirectory, file)
                    .Replace(Path.DirectorySeparatorChar, '/');
                if (IsAllowedEntry(relative))
                {
                    totalSize += new FileInfo(file).Length;
                    files.Add((file, relative));
                }
            }
        }

        if (totalSize > MaximumBackupSize)
        {
            throw new InvalidDataException("Application data exceeds the 4 GiB backup safety limit.");
        }

        using var archive = ZipFile.Open(destinationPath, ZipArchiveMode.Create);
        archive.CreateEntryFromFile(settingsPath, "settings.json", CompressionLevel.Optimal);
        foreach (var (file, entryName) in files)
        {
            archive.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
        }

        // The archive is opened in Create mode, where reading Entries is unsupported.
        // settings.json is always included, so the archive cannot be empty here.
    }

    public static string RestoreBackup(string sourcePath)
    {
        var stagingDirectory = Path.Combine(
            AppContext.BaseDirectory,
            ".restore-" + Guid.NewGuid().ToString("N"));
        var dataDirectory = SettingsStore.DataDirectory;
        var historyDirectory = Path.Combine(dataDirectory, "history");
        var stagedHistory = Path.Combine(stagingDirectory, "history");
        var previousHistory = Path.Combine(stagingDirectory, "previous-history");
        var settingsPath = Path.Combine(dataDirectory, "settings.json");
        var stagedSettings = Path.Combine(stagingDirectory, "settings.json");
        var previousSettings = Path.Combine(stagingDirectory, "previous-settings.json");
        var safetyBackup = Path.Combine(
            AppContext.BaseDirectory,
            $"backup-before-restore-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip");

        Directory.CreateDirectory(stagingDirectory);

        try
        {
            ExtractAndValidate(sourcePath, stagingDirectory);
            Directory.CreateDirectory(dataDirectory);

            // Keep a complete rollback copy before replacing any current data.
            CreateBackup(safetyBackup);
            if (File.Exists(settingsPath))
            {
                File.Copy(settingsPath, previousSettings, overwrite: true);
            }

            var hadHistory = Directory.Exists(historyDirectory);
            if (hadHistory)
            {
                Directory.Move(historyDirectory, previousHistory);
            }

            try
            {
                if (Directory.Exists(stagedHistory))
                {
                    Directory.Move(stagedHistory, historyDirectory);
                }
                else
                {
                    Directory.CreateDirectory(historyDirectory);
                }

                var temporarySettings = settingsPath + ".restore.tmp";
                File.Copy(stagedSettings, temporarySettings, overwrite: true);
                File.Move(temporarySettings, settingsPath, overwrite: true);
            }
            catch
            {
                if (Directory.Exists(historyDirectory))
                {
                    Directory.Delete(historyDirectory, recursive: true);
                }

                if (hadHistory && Directory.Exists(previousHistory))
                {
                    Directory.Move(previousHistory, historyDirectory);
                }

                if (File.Exists(previousSettings))
                {
                    File.Copy(previousSettings, settingsPath, overwrite: true);
                }

                throw;
            }

            return safetyBackup;
        }
        finally
        {
            try
            {
                if (Directory.Exists(stagingDirectory))
                {
                    Directory.Delete(stagingDirectory, recursive: true);
                }
            }
            catch
            {
                // A leftover staging directory is harmless and can be removed manually.
            }
        }
    }

    private static void ExtractAndValidate(string sourcePath, string stagingDirectory)
    {
        using var archive = ZipFile.OpenRead(sourcePath);
        long totalSize = 0;
        var seenEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            var normalizedName = entry.FullName.Replace('\\', '/');
            if (!IsAllowedEntry(normalizedName) || !seenEntries.Add(normalizedName))
            {
                throw new InvalidDataException($"Unsupported or duplicate backup entry: {entry.FullName}");
            }

            totalSize += entry.Length;
            if (totalSize > MaximumBackupSize)
            {
                throw new InvalidDataException("The backup exceeds the 4 GiB safety limit.");
            }

            if (normalizedName.StartsWith("history/images/", StringComparison.OrdinalIgnoreCase) &&
                (entry.Length <= 0 || entry.Length > ClipboardHistoryStore.MaximumImageSizeBytes))
            {
                throw new InvalidDataException("A backup image is empty or exceeds the 128 MiB image limit.");
            }

            var destination = Path.GetFullPath(Path.Combine(
                stagingDirectory,
                normalizedName.Replace('/', Path.DirectorySeparatorChar)));
            var root = Path.GetFullPath(stagingDirectory) + Path.DirectorySeparatorChar;
            if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The backup contains an invalid file path.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: false);
        }

        var settingsPath = Path.Combine(stagingDirectory, "settings.json");
        if (!File.Exists(settingsPath))
        {
            throw new InvalidDataException("The backup does not contain settings.json.");
        }

        var settingsJson = File.ReadAllText(settingsPath);
        var settings = JsonSerializer.Deserialize<AppSettings>(settingsJson)
                       ?? throw new InvalidDataException("The backup settings are empty or invalid.");
        settings.Normalize();

        var historyMetadata = Path.Combine(stagingDirectory, "history", "items.json");
        if (File.Exists(historyMetadata))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(historyMetadata));
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("The clipboard history metadata has an invalid format.");
            }

            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("ContentType", out var contentType) ||
                    contentType.ValueKind != JsonValueKind.String)
                {
                    throw new InvalidDataException("The clipboard history contains an invalid record.");
                }

                if (contentType.GetString() == "Image")
                {
                    if (!item.TryGetProperty("ImageFileName", out var imageName) ||
                        imageName.ValueKind != JsonValueKind.String)
                    {
                        throw new InvalidDataException("A history image record has no image file name.");
                    }

                    var fileName = imageName.GetString()!;
                    var imageEntry = "history/images/" + fileName;
                    var imagePath = Path.Combine(stagingDirectory, "history", "images", fileName);
                    if (!IsAllowedEntry(imageEntry) || !File.Exists(imagePath))
                    {
                        throw new InvalidDataException("A history image file is missing or has an invalid name.");
                    }
                }
            }
        }
    }

    private static bool IsAllowedEntry(string path)
    {
        if (string.Equals(path, "settings.json", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, "history/items.json", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        const string imagePrefix = "history/images/";
        if (!path.StartsWith(imagePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var fileName = path[imagePrefix.Length..];
        if (fileName.Contains('/') || fileName.Contains('\\'))
        {
            return false;
        }

        var extension = Path.GetExtension(fileName);
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        return Guid.TryParseExact(baseName, "N", out _) &&
               AllowedImageExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    private static void AddFileIfExists(ZipArchive archive, string path, string entryName)
    {
        if (File.Exists(path))
        {
            archive.CreateEntryFromFile(path, entryName, CompressionLevel.Optimal);
        }
    }
}
