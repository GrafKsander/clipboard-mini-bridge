using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Makaretu.Dns;

namespace ClipboardMiniBridge.Services;

/// <summary>
/// Publishes and browses KDE Connect DNS-SD services. mDNS is only a locator:
/// the normal KDE Connect TCP identity exchange and mutual TLS remain authoritative.
/// </summary>
internal sealed class KdeConnectMdnsDiscovery : IDisposable
{
    private const string ServiceType = "_kdeconnect._udp";
    private const int ProtocolVersion = 8;
    private static readonly TimeSpan QueryInterval = TimeSpan.FromSeconds(30);
    private static readonly Regex DeviceIdPattern =
        new("^[A-Za-z0-9_-]{32,38}$", RegexOptions.Compiled);

    private readonly object _sync = new();
    private readonly string _deviceId;
    private readonly string _deviceName;
    private readonly int _tcpPort;
    private readonly CancellationTokenSource _shutdown = new();
    private ServiceDiscovery? _serviceDiscovery;
    private ServiceProfile? _profile;
    private System.Threading.Timer? _refreshTimer;
    private bool _started;
    private bool _disposed;

    public event Action<MdnsPeer>? PeerDiscovered;

    public KdeConnectMdnsDiscovery(string deviceId, string deviceName, int tcpPort)
    {
        _deviceId = deviceId;
        _deviceName = deviceName;
        _tcpPort = tcpPort;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started) return;

        lock (_sync)
        {
            if (_started) return;

            var discovery = new ServiceDiscovery();
            discovery.ServiceInstanceDiscovered += OnServiceInstanceDiscovered;
            discovery.Mdns.NetworkInterfaceDiscovered += (_, _) =>
            {
                ScheduleAdvertisementRefresh();
                QueryServices();
            };

            _serviceDiscovery = discovery;
            _profile = CreateProfile();
            discovery.Advertise(_profile);

            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
            _refreshTimer = new System.Threading.Timer(
                _ => RefreshAdvertisement(),
                null,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan);

            _started = true;
            QueryServices();
            _ = QueryLoopAsync(_shutdown.Token);
        }

        // ServiceDiscovery.Announce sends two responses one second apart
        // synchronously; keep that delay off the WPF startup thread.
        _ = Task.Run(AnnounceCurrentProfile);

        DiscoveryDiagnosticLog.Record(
            $"mDNS started: service={ServiceType}.local, instance={_deviceId}, TCP port={_tcpPort}.");
    }

    private ServiceProfile CreateProfile()
    {
        var addresses = GetLocalIPv4Addresses();
        var profile = new ServiceProfile(
            new DomainName(_deviceId),
            new DomainName(ServiceType),
            checked((ushort)_tcpPort),
            addresses.Count == 0 ? null : addresses);

        profile.AddProperty("id", _deviceId);
        profile.AddProperty("name", _deviceName);
        profile.AddProperty("type", "desktop");
        profile.AddProperty("protocol", ProtocolVersion.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
        return profile;
    }

    private static List<IPAddress> GetLocalIPv4Addresses()
    {
        var addresses = new HashSet<IPAddress>();
        foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (networkInterface.OperationalStatus != OperationalStatus.Up ||
                networkInterface.NetworkInterfaceType is NetworkInterfaceType.Loopback
                    or NetworkInterfaceType.Tunnel
                    or NetworkInterfaceType.Ppp)
            {
                continue;
            }

            try
            {
                foreach (var unicast in networkInterface.GetIPProperties().UnicastAddresses)
                {
                    var address = unicast.Address;
                    if (address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(address))
                    {
                        addresses.Add(address);
                    }
                }
            }
            catch (NetworkInformationException)
            {
                // An interface can disappear while its addresses are being enumerated.
            }
        }

        return addresses.ToList();
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs args) =>
        ScheduleAdvertisementRefresh();

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs args) =>
        ScheduleAdvertisementRefresh();

    private void ScheduleAdvertisementRefresh()
    {
        lock (_sync)
        {
            if (!_started || _disposed || _refreshTimer is null) return;
            _refreshTimer.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
        }
    }

    private void RefreshAdvertisement()
    {
        lock (_sync)
        {
            if (!_started || _disposed || _serviceDiscovery is null) return;

            try
            {
                var previous = _profile;
                if (previous is not null)
                {
                    _serviceDiscovery.Unadvertise(previous);
                }

                var updated = CreateProfile();
                _serviceDiscovery.Advertise(updated);
                _profile = updated;
                _serviceDiscovery.Announce(updated);
                _serviceDiscovery.QueryServiceInstances(new DomainName(ServiceType));

                DiscoveryDiagnosticLog.Record(
                    $"mDNS advertisement refreshed after a network change; TCP port={_tcpPort}, IPv4 addresses={string.Join(", ", GetLocalIPv4Addresses())}.");
            }
            catch (Exception exception)
            {
                DiscoveryDiagnosticLog.Record(
                    $"mDNS network-change refresh failed: {exception.GetType().Name}: {exception.Message}");
            }
        }
    }

    private void AnnounceCurrentProfile()
    {
        lock (_sync)
        {
            if (!_started || _disposed || _serviceDiscovery is null || _profile is null) return;

            try
            {
                _serviceDiscovery.Announce(_profile);
            }
            catch (Exception exception)
            {
                DiscoveryDiagnosticLog.Record(
                    $"mDNS re-announcement failed: {exception.GetType().Name}: {exception.Message}");
            }
        }
    }

    private void QueryServices()
    {
        lock (_sync)
        {
            if (!_started || _disposed || _serviceDiscovery is null) return;

            try
            {
                _serviceDiscovery.QueryServiceInstances(new DomainName(ServiceType));
            }
            catch (Exception exception)
            {
                DiscoveryDiagnosticLog.Record(
                    $"mDNS service query failed: {exception.GetType().Name}: {exception.Message}");
            }
        }
    }

    private async Task QueryLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(QueryInterval, cancellationToken);
                QueryServices();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private void OnServiceInstanceDiscovered(object? sender, ServiceInstanceDiscoveryEventArgs args)
    {
        try
        {
            var instanceName = args.ServiceInstanceName;
            var records = args.Message.Answers
                .Concat(args.Message.AdditionalRecords)
                .ToArray();

            var serviceRecord = records
                .OfType<SRVRecord>()
                .FirstOrDefault(record => record.Name.Equals(instanceName));
            var textRecord = records
                .OfType<TXTRecord>()
                .FirstOrDefault(record => record.Name.Equals(instanceName));

            if (serviceRecord is null || textRecord is null)
            {
                DiscoveryDiagnosticLog.Record(
                    $"mDNS service instance '{instanceName}' did not include the required SRV/TXT records.");
                return;
            }

            var properties = ParseProperties(textRecord.Strings);
            if (!properties.TryGetValue("id", out var deviceId) ||
                !DeviceIdPattern.IsMatch(deviceId) ||
                !InstanceMatchesDeviceId(instanceName, deviceId) ||
                !properties.TryGetValue("protocol", out var protocolText) ||
                !int.TryParse(protocolText, out var protocolVersion) ||
                protocolVersion != ProtocolVersion)
            {
                DiscoveryDiagnosticLog.Record(
                    $"Ignored incompatible or invalid mDNS service instance '{instanceName}'.");
                return;
            }

            var deviceName = properties.TryGetValue("name", out var advertisedName)
                ? SanitizeDeviceName(advertisedName)
                : string.Empty;
            if (string.IsNullOrWhiteSpace(deviceName))
            {
                deviceName = "KDE Connect device";
            }

            var deviceType = properties.TryGetValue("type", out var advertisedType)
                ? advertisedType.ToLowerInvariant()
                : "desktop";
            if (deviceType is not ("phone" or "tablet" or "tv" or "laptop" or "desktop"))
            {
                deviceType = "desktop";
            }

            var address = records
                .OfType<ARecord>()
                .Where(record => record.Name.Equals(serviceRecord.Target))
                .Select(record => record.Address)
                .Where(candidate =>
                    candidate.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(candidate))
                .OrderByDescending(IsPrivateIPv4)
                .FirstOrDefault();

            if (address is null ||
                serviceRecord.Port is < 1716 or > 1764 ||
                string.Equals(deviceId, _deviceId, StringComparison.Ordinal))
            {
                return;
            }

            DiscoveryDiagnosticLog.Record(
                $"mDNS service resolved: '{deviceName}' ({deviceId}) at {address}:{serviceRecord.Port}, protocol={protocolVersion}.");

            PeerDiscovered?.Invoke(new MdnsPeer(
                deviceId,
                deviceName,
                deviceType,
                address,
                serviceRecord.Port,
                protocolVersion));
        }
        catch (Exception exception)
        {
            DiscoveryDiagnosticLog.Record(
                $"mDNS service processing failed: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private static Dictionary<string, string> ParseProperties(IEnumerable<string> values)
    {
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in values)
        {
            var separator = value.IndexOf('=');
            if (separator <= 0) continue;
            properties[value[..separator]] = value[(separator + 1)..];
        }

        return properties;
    }

    private static bool InstanceMatchesDeviceId(DomainName instanceName, string deviceId)
    {
        var firstLabel = instanceName.ToString().TrimEnd('.').Split('.', 2)[0];
        return string.Equals(firstLabel, deviceId, StringComparison.Ordinal);
    }

    private static string SanitizeDeviceName(string name)
    {
        const string invalidCharacters = "\"',;:.!?()[]<>";
        var filtered = new string(name.Where(character => !invalidCharacters.Contains(character)).ToArray())
            .Trim();
        return filtered.Length > 32 ? filtered[..32] : filtered;
    }

    private static bool IsPrivateIPv4(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 ||
               (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
               (bytes[0] == 192 && bytes[1] == 168) ||
               (bytes[0] == 169 && bytes[1] == 254);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        _refreshTimer?.Dispose();
        _shutdown.Cancel();

        lock (_sync)
        {
            if (_serviceDiscovery is not null)
            {
                try
                {
                    _serviceDiscovery.Unadvertise();
                }
                catch (Exception exception)
                {
                    DiscoveryDiagnosticLog.Record(
                        $"mDNS goodbye announcement failed: {exception.GetType().Name}: {exception.Message}");
                }

                _serviceDiscovery.Dispose();
                _serviceDiscovery = null;
                _profile = null;
            }
        }

        _shutdown.Dispose();
    }
}

internal sealed record MdnsPeer(
    string DeviceId,
    string DeviceName,
    string DeviceType,
    IPAddress Address,
    int TcpPort,
    int ProtocolVersion);
