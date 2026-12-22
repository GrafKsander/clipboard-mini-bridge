using System.IO;
using Microsoft.Win32;

namespace ClipboardMiniBridge.Services;

internal static class AutoStartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApplicationValueName = "ClipboardMiniBridge";
    public const string StartupArgument = "--autostart";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        var configuredPath = key?.GetValue(ApplicationValueName) as string;
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return false;
        }

        var executablePath = Environment.ProcessPath;
        var isEnabled = executablePath is not null &&
            string.Equals(
                NormalizeCommandPath(configuredPath),
                Path.GetFullPath(executablePath),
                StringComparison.OrdinalIgnoreCase);

        if (isEnabled && key is not null &&
            !configuredPath.Contains(StartupArgument, StringComparison.OrdinalIgnoreCase))
        {
            key.SetValue(
                ApplicationValueName,
                $"\"{Path.GetFullPath(executablePath!)}\" {StartupArgument}");
        }

        return isEnabled;
    }

    public static void MigrateExistingEntry()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        var configuredPath = key?.GetValue(ApplicationValueName) as string;
        var executablePath = Environment.ProcessPath;

        if (key is null ||
            string.IsNullOrWhiteSpace(configuredPath) ||
            string.IsNullOrWhiteSpace(executablePath) ||
            !string.Equals(
                NormalizeCommandPath(configuredPath),
                Path.GetFullPath(executablePath),
                StringComparison.OrdinalIgnoreCase) ||
            configuredPath.Contains(StartupArgument, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        key.SetValue(
            ApplicationValueName,
            $"\"{Path.GetFullPath(executablePath)}\" {StartupArgument}");
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
                        ?? throw new InvalidOperationException("Unable to open the current user's startup registry key.");

        if (!enabled)
        {
            key.DeleteValue(ApplicationValueName, throwOnMissingValue: false);
            return;
        }

        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new InvalidOperationException("The application executable path could not be determined.");
        }

        key.SetValue(
            ApplicationValueName,
            $"\"{Path.GetFullPath(executablePath)}\" {StartupArgument}");
    }

    private static string NormalizeCommandPath(string command)
    {
        var value = command.Trim();
        if (value.StartsWith('"'))
        {
            var closingQuote = value.IndexOf('"', 1);
            if (closingQuote > 1)
            {
                return Path.GetFullPath(value[1..closingQuote]);
            }
        }

        return Path.GetFullPath(value);
    }
}
