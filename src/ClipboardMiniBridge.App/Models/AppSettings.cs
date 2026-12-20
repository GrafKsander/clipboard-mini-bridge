using System.Text.RegularExpressions;

namespace ClipboardMiniBridge.Models;

public sealed class AppSettings
{
    private static readonly Regex InvalidDeviceNameCharacters =
        new("[\"',;:.!?()\\[\\]<>]", RegexOptions.Compiled);

    public string DeviceName { get; set; } = "Clipboard Mini Bridge";

    public bool TextSyncEnabled { get; set; }

    public bool ImageSyncEnabled { get; set; }

    public static string NormalizeDeviceName(string? value)
    {
        var normalized = InvalidDeviceNameCharacters.Replace(value ?? string.Empty, string.Empty).Trim();

        if (normalized.Length > 32)
        {
            normalized = normalized[..32].TrimEnd();
        }

        return normalized;
    }

    public void Normalize()
    {
        DeviceName = NormalizeDeviceName(DeviceName);

        if (string.IsNullOrWhiteSpace(DeviceName))
        {
            DeviceName = "Clipboard Mini Bridge";
        }
    }
}
