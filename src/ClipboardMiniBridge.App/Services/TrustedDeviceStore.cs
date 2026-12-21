using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace ClipboardMiniBridge.Services;

/// <summary>
/// Persistent certificate pins for peers that completed KDE Connect pairing.
/// This store is deliberately separate from ordinary application backup data.
/// </summary>
internal sealed class TrustedDeviceStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly object _sync = new();
    private readonly string _path = Path.Combine(SettingsStore.DataDirectory, "pairings", "trusted-devices.json");
    private Dictionary<string, TrustedDeviceRecord> _devices;

    public TrustedDeviceStore()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        if (!File.Exists(_path))
        {
            _devices = new Dictionary<string, TrustedDeviceRecord>(StringComparer.Ordinal);
            return;
        }

        var json = File.ReadAllText(_path);
        _devices = JsonSerializer.Deserialize<Dictionary<string, TrustedDeviceRecord>>(json, JsonOptions)
            ?? new Dictionary<string, TrustedDeviceRecord>(StringComparer.Ordinal);
    }

    public bool Contains(string deviceId)
    {
        lock (_sync) return _devices.ContainsKey(deviceId);
    }

    public bool MatchesCertificate(string deviceId, byte[] certificateDer)
    {
        lock (_sync)
        {
            return _devices.TryGetValue(deviceId, out var record) &&
                   CryptographicOperations.FixedTimeEquals(
                       Convert.FromBase64String(record.CertificateDerBase64),
                       certificateDer);
        }
    }

    public IReadOnlyList<TrustedDeviceRecord> GetAll()
    {
        lock (_sync) return _devices.Values.ToArray();
    }

    public void Save(DiscoveredDevice device)
    {
        lock (_sync)
        {
            _devices[device.DeviceId] = new TrustedDeviceRecord(
                device.DeviceId,
                device.Name,
                Convert.ToBase64String(device.CertificateDer),
                DateTimeOffset.UtcNow);
            Persist();
        }
    }

    public void Remove(string deviceId)
    {
        lock (_sync)
        {
            if (_devices.Remove(deviceId)) Persist();
        }
    }

    private void Persist()
    {
        var temporaryPath = _path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_devices, JsonOptions));
        File.Move(temporaryPath, _path, overwrite: true);
    }
}

internal sealed record TrustedDeviceRecord(
    string DeviceId,
    string Name,
    string CertificateDerBase64,
    DateTimeOffset PairedAt);
