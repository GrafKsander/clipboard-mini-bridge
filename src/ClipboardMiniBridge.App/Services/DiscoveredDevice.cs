namespace ClipboardMiniBridge.Services;

internal sealed record DiscoveredDevice(
    string DeviceId,
    string Name,
    string DeviceType,
    string Address,
    int ProtocolVersion,
    string CertificateSha256,
    byte[] CertificateDer)
{
    public string Details => $"{GetDeviceTypeLabel(DeviceType)} · {Address}";

    public string Status => "Обнаружено · не сопряжено";

    private static string GetDeviceTypeLabel(string deviceType) => deviceType switch
    {
        "phone" => "Телефон",
        "tablet" => "Планшет",
        "tv" => "Телевизор",
        "laptop" => "Ноутбук",
        _ => "Компьютер"
    };
}
