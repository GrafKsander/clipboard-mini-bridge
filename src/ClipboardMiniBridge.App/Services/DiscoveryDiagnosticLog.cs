using System.IO;
using System.Text;

namespace ClipboardMiniBridge.Services;

internal static class DiscoveryDiagnosticLog
{
    private const long MaxBytes = 512 * 1024;
    private static readonly object Sync = new();

    public static string LogFilePath =>
        Path.Combine(SettingsStore.DataDirectory, "logs", "lan-discovery.log");

    public static void Record(string message)
    {
        lock (Sync)
        {
            try
            {
                var directory = Path.GetDirectoryName(LogFilePath)!;
                Directory.CreateDirectory(directory);

                if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > MaxBytes)
                {
                    var existing = File.ReadAllText(LogFilePath, Encoding.UTF8);
                    var retained = existing.Length > MaxBytes / 2
                        ? existing[^((int)(MaxBytes / 2))..]
                        : existing;
                    File.WriteAllText(LogFilePath, retained, Encoding.UTF8);
                }

                var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} {message}{Environment.NewLine}";
                File.AppendAllText(LogFilePath, line, Encoding.UTF8);
            }
            catch
            {
                // Diagnostics must never interrupt device discovery.
            }
        }
    }
}
