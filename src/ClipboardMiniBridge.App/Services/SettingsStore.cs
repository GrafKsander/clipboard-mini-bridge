using System.IO;
using System.Text.Json;
using ClipboardMiniBridge.Models;

namespace ClipboardMiniBridge.Services;

internal static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string DataDirectory { get; } =
        Path.Combine(AppContext.BaseDirectory, "data");

    private static string SettingsPath =>
        Path.Combine(DataDirectory, "settings.json");

    public static AppSettings Load()
    {
        Directory.CreateDirectory(DataDirectory);

        if (!File.Exists(SettingsPath))
        {
            return new AppSettings();
        }

        var json = File.ReadAllText(SettingsPath);
        var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        settings.Normalize();
        return settings;
    }

    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(DataDirectory);
        settings.Normalize();

        var temporaryPath = SettingsPath + ".tmp";
        var json = JsonSerializer.Serialize(settings, JsonOptions);

        File.WriteAllText(temporaryPath, json);
        File.Move(temporaryPath, SettingsPath, overwrite: true);
    }
}
