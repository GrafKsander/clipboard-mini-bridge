using System.Text.RegularExpressions;

namespace ClipboardMiniBridge.Models;

public sealed class AppSettings
{
    private static readonly Regex InvalidDeviceNameCharacters =
        new("[\\\"',;:.!?()\\\\[\\\\]<>]", RegexOptions.Compiled);

    public string DeviceName { get; set; } = "Clipboard Mini Bridge";

    public double? WindowLeft { get; set; }

    public double? WindowTop { get; set; }

    public bool KeepOnTop { get; set; }

    public bool AutoStartEnabled { get; set; }

    public bool StartExpanded { get; set; }

    // Supported values: System, Light, Dark.
    public string ThemeMode { get; set; } = "System";

    // Supported values: System, ru, uk, en. System follows the Windows display language.
    public string LanguageMode { get; set; } = "System";

    // Local clipboard history limits; defaults match the Android fork.
    public int ClipboardHistoryLimit { get; set; } = 100;

    // 0 means unlimited retention.
    public int ClipboardHistoryRetentionDays { get; set; } = 30;

    // Defaults are used until a paired device has its own settings entry.
    public DevicePluginSettings DefaultDeviceSettings { get; set; } = new();

    // Keyed by the stable KDE Connect device ID.
    public Dictionary<string, DevicePluginSettings> DeviceSettings { get; set; } = new();

    public DevicePluginSettings GetSettingsForDevice(string? deviceId)
    {
        if (!string.IsNullOrWhiteSpace(deviceId) &&
            DeviceSettings.TryGetValue(deviceId, out var settings))
        {
            return settings;
        }

        return DefaultDeviceSettings;
    }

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

        ThemeMode = ThemeMode is "Light" or "Dark" ? ThemeMode : "System";
        LanguageMode = LanguageMode is "ru" or "uk" or "en" ? LanguageMode : "System";
        ClipboardHistoryLimit = ClipboardHistoryLimit is 5 or 10 or 25 or 50 or 100
            ? ClipboardHistoryLimit
            : 100;
        ClipboardHistoryRetentionDays = ClipboardHistoryRetentionDays is 0 or 7 or 14 or 30 or 90 or 180 or 365
            ? ClipboardHistoryRetentionDays
            : 30;

        DefaultDeviceSettings ??= new DevicePluginSettings();
        DefaultDeviceSettings.Normalize();

        DeviceSettings ??= new Dictionary<string, DevicePluginSettings>();
        foreach (var settings in DeviceSettings.Values)
        {
            settings.Normalize();
        }
    }
}

public sealed class DevicePluginSettings
{
    public bool TextPluginEnabled { get; set; } = true;

    public bool TextAutoShareEnabled { get; set; } = true;

    // KDE Connect PC defaults to allowing password-manager-marked content.
    public bool SendPasswords { get; set; } = true;

    public bool ImagePluginEnabled { get; set; } = true;

    public bool ImageAutoShareEnabled { get; set; } = true;

    // Android image plugin currently rejects images larger than 128 MiB.
    public int MaxImageSizeMB { get; set; } = 50;

    public void Normalize()
    {
        MaxImageSizeMB = Math.Clamp(MaxImageSizeMB, 1, 128);
    }
}
