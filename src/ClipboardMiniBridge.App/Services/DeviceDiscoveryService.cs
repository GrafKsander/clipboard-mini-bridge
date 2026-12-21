using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClipboardMiniBridge.Services;

/// <summary>
/// Discovers KDE Connect peers using the same UDP broadcast and TCP/TLS identity
/// exchange as the Android LAN provider. Unknown peers are displayed only as
/// available devices; this service never pairs or trusts them.
/// </summary>
internal sealed class DeviceDiscoveryService : IDisposable
{
    private const string IdentityPacketType = "kdeconnect.identity";
    private const int ProtocolVersion = 8;
    private const int UdpPort = 1716;
    private const int MinTcpPort = 1716;
    private const int MaxTcpPort = 1764;
    private const int MaxIdentityLineBytes = 512 * 1024;
    private static readonly TimeSpan BroadcastInterval = TimeSpan.FromSeconds(30);
    private static readonly Regex DeviceIdPattern =
        new("^[A-Za-z0-9_-]{32,38}$", RegexOptions.Compiled);

    private readonly DeviceIdentity _identity;
    private readonly string _deviceName;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _connectionSlots = new(16, 16);
    private readonly object _peersLock = new();
    private readonly Dictionary<string, PeerSession> _peers = new();

    private TcpListener? _listener;
    private Task? _acceptTask;
    private Task? _broadcastTask;
    private int _tcpPort;
    private bool _started;
    private bool _disposed;
    private bool _hasLoggedBroadcastTargets;

    public event Action<DiscoveredDevice>? DeviceDiscovered;
    public event Action<string>? DeviceUnavailable;
    public event Action<string>? StatusChanged;

    public DeviceDiscoveryService(DeviceIdentity identity)
    {
        _identity = identity;
        _deviceName = CreateDeviceName(Environment.MachineName);
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            return;
        }

        try
        {
            _listener = CreateTcpListener(out _tcpPort);
            _listener.Start(backlog: 32);
            _started = true;

            DiscoveryDiagnosticLog.Record($"Discovery started. DeviceName='{_deviceName}', DeviceId='{_identity.DeviceId}', TCP listener=0.0.0.0:{_tcpPort}, UDP discovery port={UdpPort}.");
            SetStatus($"Поиск активен · UDP {UdpPort} · TCP {_tcpPort}");
            _acceptTask = AcceptLoopAsync(_shutdown.Token);
            _broadcastTask = BroadcastLoopAsync(_shutdown.Token);
        }
        catch (Exception exception)
        {
            DiscoveryDiagnosticLog.Record($"Discovery startup failed: {exception.GetType().Name}: {exception.Message}");
            _listener?.Stop();
            _listener = null;
            SetStatus($"Не удалось запустить сетевое обнаружение: {exception.Message}");
        }
    }

    private static TcpListener CreateTcpListener(out int selectedPort)
    {
        for (var port = MinTcpPort; port <= MaxTcpPort; port++)
        {
            var listener = new TcpListener(IPAddress.Any, port);
            try
            {
                listener.Server.ExclusiveAddressUse = true;
                listener.Start(backlog: 32);
                selectedPort = port;
                return listener;
            }
            catch (SocketException)
            {
                listener.Stop();
            }
        }

        selectedPort = 0;
        throw new SocketException((int)SocketError.AddressAlreadyInUse);
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        var listener = _listener;
        if (listener is null)
        {
            return;
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (SocketException exception)
            {
                Debug.WriteLine($"KDE Connect accept failed: {exception}");
                continue;
            }

            var remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
            DiscoveryDiagnosticLog.Record($"Incoming TCP connection from {remote}.");

            if (!_connectionSlots.Wait(0))
            {
                client.Dispose();
                continue;
            }

            _ = HandleClientAndReleaseSlotAsync(client, cancellationToken);
        }
    }

    private async Task HandleClientAndReleaseSlotAsync(
        TcpClient client,
        CancellationToken cancellationToken)
    {
        try
        {
            await HandleClientAsync(client, cancellationToken);
        }
        finally
        {
            _connectionSlots.Release();
        }
    }

    private async Task HandleClientAsync(
        TcpClient client,
        CancellationToken cancellationToken)
    {
        SslStream? sslStream = null;
        PeerSession? session = null;

        using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(10));
        var handshakeToken = handshakeTimeout.Token;

        try
        {
            client.NoDelay = true;
            client.ReceiveTimeout = 10_000;
            client.SendTimeout = 10_000;

            var networkStream = client.GetStream();
            var plainIdentityLine = await ReadLineAsync(networkStream, handshakeToken);
            if (!TryParseIdentityPacket(plainIdentityLine, out var plainIdentity) ||
                plainIdentity is null ||
                !IsTargetedAtThisDevice(plainIdentity))
            {
                DiscoveryDiagnosticLog.Record($"Rejected initial TCP identity from {client.Client.RemoteEndPoint}: invalid packet, unsupported protocol, or target mismatch.");
                return;
            }
            DiscoveryDiagnosticLog.Record($"Initial identity received from '{plainIdentity.DeviceName}' ({plainIdentity.DeviceId}), protocol {plainIdentity.ProtocolVersion}, via {client.Client.RemoteEndPoint}.");

            // Android initiates TLS after sending its first, unencrypted identity line.
            // The certificate is intentionally accepted provisionally here; its CN,
            // key type and secure identity are checked after the TLS handshake.
            sslStream = new SslStream(
                networkStream,
                leaveInnerStreamOpen: true,
                (_, certificate, _, _) => certificate is not null);

            // KDE Connect deliberately inverts TLS roles relative to TCP roles:
            // Android initiated this TCP connection, so Android is the TLS server.
            // We authenticate as the TLS client and provide our persistent certificate
            // when Android requests the client certificate.
            DiscoveryDiagnosticLog.Record($"Starting TLS 1.2 handshake with '{plainIdentity.DeviceName}' ({plainIdentity.DeviceId}).");
            await sslStream.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = plainIdentity.DeviceId,
                    ClientCertificates = new X509CertificateCollection { _identity.Certificate },
                    // Android requests a client certificate while it is the TLS server
                    // for an unpaired peer. Schannel may otherwise decline to send the
                    // certificate when the server's acceptable-issuer list is empty.
                    // KDE Connect uses self-signed device certificates, so select our
                    // already-persisted identity explicitly instead of relying on issuer
                    // matching or silently completing TLS without a peer certificate.
                    LocalCertificateSelectionCallback = (_, _, localCertificates, _, _) =>
                    {
                        var selected = localCertificates
                            .OfType<X509Certificate2>()
                            .FirstOrDefault(certificate =>
                                string.Equals(
                                    certificate.Thumbprint,
                                    _identity.Certificate.Thumbprint,
                                    StringComparison.OrdinalIgnoreCase));

                        if (selected is null)
                        {
                            DiscoveryDiagnosticLog.Record(
                                "TLS client-certificate selection callback did not find the persisted Mini Bridge certificate.");
                            return _identity.Certificate;
                        }

                        DiscoveryDiagnosticLog.Record(
                            $"Selected Mini Bridge client certificate for TLS authentication (SHA256={Convert.ToHexString(SHA256.HashData(selected.RawData))}).");
                        return selected;
                    },
                    EnabledSslProtocols = SslProtocols.Tls12,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                },
                handshakeToken);

            var remoteCertificate = sslStream.RemoteCertificate
                ?? throw new AuthenticationException("Android peer did not provide a client certificate.");

            var certificateDer = remoteCertificate.Export(X509ContentType.Cert);
            using var parsedCertificate = X509CertificateLoader.LoadCertificate(certificateDer);

            var secureIdentityLine = await ReadLineAsync(sslStream, handshakeToken);
            if (!TryParseIdentityPacket(secureIdentityLine, out var secureIdentity) ||
                secureIdentity is null ||
                !string.Equals(plainIdentity.DeviceId, secureIdentity.DeviceId, StringComparison.Ordinal) ||
                plainIdentity.ProtocolVersion != secureIdentity.ProtocolVersion ||
                !IsTargetedAtThisDevice(secureIdentity))
            {
                throw new AuthenticationException("The secure KDE Connect identity does not match the initial identity.");
            }

            ValidatePeerCertificate(parsedCertificate, secureIdentity.DeviceId);
            DiscoveryDiagnosticLog.Record($"TLS and secure identity validated for '{secureIdentity.DeviceName}' ({secureIdentity.DeviceId}); certificate SHA256={Convert.ToHexString(SHA256.HashData(certificateDer))}.");

            // Protocol v8 exchanges identity again inside TLS. The Android peer sends
            // its secure identity first and waits for ours.
            await WriteLineAsync(
                sslStream,
                CreateIdentityPacket(includeTcpPort: false),
                handshakeToken);
            handshakeTimeout.CancelAfter(Timeout.InfiniteTimeSpan);

            var peer = new DiscoveredDevice(
                secureIdentity.DeviceId,
                secureIdentity.DeviceName,
                secureIdentity.DeviceType,
                client.Client.RemoteEndPoint is IPEndPoint endpoint
                    ? endpoint.Address.ToString()
                    : "неизвестный адрес",
                secureIdentity.ProtocolVersion,
                Convert.ToHexString(SHA256.HashData(certificateDer)),
                certificateDer);

            session = new PeerSession(peer, client, sslStream);
            RegisterPeer(session);

            // Keep the TLS link alive while the Android device is visible. Pairing and
            // clipboard packets are deliberately not handled in this discovery stage.
            await ReadPeerPacketsAsync(sslStream, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            DiscoveryDiagnosticLog.Record($"TCP/TLS discovery timed out for {client.Client.RemoteEndPoint}.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            DiscoveryDiagnosticLog.Record($"TCP/TLS discovery failed for {client.Client.RemoteEndPoint}: {exception}");
            Debug.WriteLine($"KDE Connect peer handshake ended: {exception}");
        }
        finally
        {
            if (session is not null)
            {
                DiscoveryDiagnosticLog.Record($"Peer disconnected: '{session.Device.Name}' ({session.Device.DeviceId}) at {session.Device.Address}.");
                RemovePeer(session);
                session.Dispose();
            }
            else
            {
                sslStream?.Dispose();
                client.Dispose();
            }
        }
    }

    private bool IsTargetedAtThisDevice(IdentityPacket identity)
    {
        if (identity.TargetDeviceId is not null &&
            !string.Equals(identity.TargetDeviceId, _identity.DeviceId, StringComparison.Ordinal))
        {
            return false;
        }

        return identity.TargetProtocolVersion is null ||
               identity.TargetProtocolVersion == ProtocolVersion;
    }

    private static void ValidatePeerCertificate(X509Certificate2 certificate, string deviceId)
    {
        var commonName = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        if (!string.Equals(commonName, deviceId, StringComparison.Ordinal))
        {
            throw new AuthenticationException("The peer certificate common name does not match its KDE Connect device ID.");
        }

        if (!certificate.SubjectName.RawData.SequenceEqual(certificate.IssuerName.RawData))
        {
            throw new AuthenticationException("The peer certificate is not self-issued.");
        }

        using var publicKey = certificate.GetECDsaPublicKey();
        if (publicKey is null || publicKey.KeySize != 256)
        {
            throw new AuthenticationException("The peer certificate does not use an ECDSA P-256 public key.");
        }

        var now = DateTime.UtcNow;
        if (now < certificate.NotBefore.ToUniversalTime() ||
            now > certificate.NotAfter.ToUniversalTime())
        {
            throw new AuthenticationException("The peer certificate is outside its validity period.");
        }
    }

    private async Task ReadPeerPacketsAsync(Stream stream, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            // Consume bounded packet headers to keep the TLS stream healthy. This
            // stage intentionally does not act on pairing or clipboard packets.
            await ReadLineAsync(stream, cancellationToken);
        }
    }

    private void RegisterPeer(PeerSession session)
    {
        PeerSession? previous;
        int count;

        lock (_peersLock)
        {
            _peers.TryGetValue(session.Device.DeviceId, out previous);
            _peers[session.Device.DeviceId] = session;
            count = _peers.Count;
        }

        if (previous is not null)
        {
            previous.Dispose();
        }

        DeviceDiscovered?.Invoke(session.Device);
        SetStatus($"Обнаружено устройств: {count} · сопряжение ещё не выполнено");
    }

    private void RemovePeer(PeerSession session)
    {
        var removed = false;
        int count;

        lock (_peersLock)
        {
            if (_peers.TryGetValue(session.Device.DeviceId, out var current) &&
                ReferenceEquals(current, session))
            {
                _peers.Remove(session.Device.DeviceId);
                removed = true;
            }

            count = _peers.Count;
        }

        if (removed)
        {
            DeviceUnavailable?.Invoke(session.Device.DeviceId);
            SetStatus($"Поиск активен · обнаружено устройств: {count}");
        }
    }

    private async Task BroadcastLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                SendUdpIdentityBroadcast();
            }
            catch (Exception exception)
            {
                DiscoveryDiagnosticLog.Record($"UDP identity broadcast failed: {exception.GetType().Name}: {exception.Message}");
                Debug.WriteLine($"KDE Connect UDP broadcast failed: {exception}");
                SetStatus($"Поиск активен, но не удалось отправить UDP-объявление: {exception.Message}");
            }

            try
            {
                await Task.Delay(BroadcastInterval, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void SendUdpIdentityBroadcast()
    {
        var packet = CreateIdentityPacket(includeTcpPort: true);
        using var udpClient = new UdpClient(AddressFamily.InterNetwork)
        {
            EnableBroadcast = true
        };

        var addresses = GetBroadcastAddresses();
        foreach (var address in addresses)
        {
            udpClient.Send(packet, packet.Length, new IPEndPoint(address, UdpPort));
        }

        if (!_hasLoggedBroadcastTargets)
        {
            DiscoveryDiagnosticLog.Record($"UDP identity broadcast sent to {addresses.Count} destination(s) on port {UdpPort}: {string.Join(", ", addresses)}.");
            _hasLoggedBroadcastTargets = true;
        }
    }

    private static IReadOnlyCollection<IPAddress> GetBroadcastAddresses()
    {
        var addresses = new HashSet<IPAddress> { IPAddress.Broadcast };

        foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (networkInterface.OperationalStatus != OperationalStatus.Up ||
                networkInterface.NetworkInterfaceType is NetworkInterfaceType.Loopback
                    or NetworkInterfaceType.Tunnel
                    or NetworkInterfaceType.Ppp)
            {
                continue;
            }

            IPInterfaceProperties properties;
            try
            {
                properties = networkInterface.GetIPProperties();
            }
            catch (NetworkInformationException)
            {
                continue;
            }

            foreach (var unicast in properties.UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork ||
                    unicast.IPv4Mask is null)
                {
                    continue;
                }

                var addressBytes = unicast.Address.GetAddressBytes();
                var maskBytes = unicast.IPv4Mask.GetAddressBytes();
                var broadcastBytes = new byte[4];

                for (var index = 0; index < broadcastBytes.Length; index++)
                {
                    broadcastBytes[index] = (byte)(addressBytes[index] | ~maskBytes[index]);
                }

                addresses.Add(new IPAddress(broadcastBytes));
            }
        }

        return addresses;
    }

    private byte[] CreateIdentityPacket(bool includeTcpPort)
    {
        object body = includeTcpPort
            ? new
            {
                deviceId = _identity.DeviceId,
                deviceName = _deviceName,
                protocolVersion = ProtocolVersion,
                deviceType = "desktop",
                incomingCapabilities = Array.Empty<string>(),
                outgoingCapabilities = Array.Empty<string>(),
                tcpPort = _tcpPort
            }
            : new
            {
                deviceId = _identity.DeviceId,
                deviceName = _deviceName,
                protocolVersion = ProtocolVersion,
                deviceType = "desktop",
                incomingCapabilities = Array.Empty<string>(),
                outgoingCapabilities = Array.Empty<string>()
            };

        var packet = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            type = IdentityPacketType,
            body
        });

        var line = new byte[packet.Length + 1];
        Buffer.BlockCopy(packet, 0, line, 0, packet.Length);
        line[^1] = (byte)'\n';
        return line;
    }

    private static bool TryParseIdentityPacket(string json, out IdentityPacket? identity)
    {
        identity = null;

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;

            if (!root.TryGetProperty("type", out var typeElement) ||
                typeElement.GetString() != IdentityPacketType ||
                !root.TryGetProperty("body", out var body) ||
                body.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var deviceId = GetString(body, "deviceId");
            var rawName = GetString(body, "deviceName");
            var deviceName = SanitizeDeviceName(rawName);
            var deviceType = GetString(body, "deviceType").ToLowerInvariant();
            var protocolVersion = GetInt32(body, "protocolVersion");

            if (!DeviceIdPattern.IsMatch(deviceId) ||
                string.IsNullOrWhiteSpace(deviceName) ||
                protocolVersion != ProtocolVersion)
            {
                return false;
            }

            if (deviceType is not ("phone" or "tablet" or "tv" or "laptop" or "desktop"))
            {
                deviceType = "desktop";
            }

            identity = new IdentityPacket(
                deviceId,
                deviceName,
                deviceType,
                protocolVersion,
                GetOptionalString(body, "targetDeviceId"),
                GetOptionalInt32(body, "targetProtocolVersion"));

            return true;
        }
        catch (Exception exception) when (
            exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return false;
        }
    }

    private static string GetString(JsonElement body, string propertyName)
    {
        if (!body.TryGetProperty(propertyName, out var value) ||
            value.ValueKind != JsonValueKind.String)
        {
            return string.Empty;
        }

        return value.GetString() ?? string.Empty;
    }

    private static string? GetOptionalString(JsonElement body, string propertyName)
    {
        return body.TryGetProperty(propertyName, out var value) &&
               value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static int GetInt32(JsonElement body, string propertyName)
    {
        return body.TryGetProperty(propertyName, out var value) &&
               value.TryGetInt32(out var number)
            ? number
            : -1;
    }

    private static int? GetOptionalInt32(JsonElement body, string propertyName)
    {
        if (!body.TryGetProperty(propertyName, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String &&
            int.TryParse(value.GetString(), out number))
        {
            return number;
        }

        return null;
    }

    private static string SanitizeDeviceName(string name)
    {
        const string invalidCharacters = "\"',;:.!?()[]<>";
        var filtered = new string(name.Where(character => !invalidCharacters.Contains(character)).ToArray())
            .Trim();

        return filtered.Length > 32 ? filtered[..32] : filtered;
    }

    private static string CreateDeviceName(string computerName)
    {
        const string suffix = " Clipboard";
        var prefixLength = 32 - suffix.Length;
        var prefix = SanitizeDeviceName(computerName);

        if (prefix.Length > prefixLength)
        {
            prefix = prefix[..prefixLength];
        }

        if (string.IsNullOrWhiteSpace(prefix))
        {
            prefix = "Windows";
        }

        return SanitizeDeviceName(prefix + suffix);
    }

    private static async Task<string> ReadLineAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var oneByte = new byte[1];

        while (buffer.Length <= MaxIdentityLineBytes)
        {
            var read = await stream.ReadAsync(oneByte.AsMemory(0, 1), cancellationToken);
            if (read == 0)
            {
                throw new EndOfStreamException("The KDE Connect peer closed the connection.");
            }

            if (oneByte[0] == (byte)'\n')
            {
                var line = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
                return line.TrimEnd('\r');
            }

            buffer.WriteByte(oneByte[0]);
        }

        throw new InvalidDataException("The KDE Connect packet header exceeds the maximum allowed size.");
    }

    private static async Task WriteLineAsync(
        Stream stream,
        byte[] line,
        CancellationToken cancellationToken)
    {
        await stream.WriteAsync(line.AsMemory(), cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private void SetStatus(string message) => StatusChanged?.Invoke(message);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shutdown.Cancel();
        _listener?.Stop();

        PeerSession[] sessions;
        lock (_peersLock)
        {
            sessions = _peers.Values.ToArray();
            _peers.Clear();
        }

        foreach (var session in sessions)
        {
            session.Dispose();
            DeviceUnavailable?.Invoke(session.Device.DeviceId);
        }

        _shutdown.Dispose();
    }

    private sealed record IdentityPacket(
        string DeviceId,
        string DeviceName,
        string DeviceType,
        int ProtocolVersion,
        string? TargetDeviceId,
        int? TargetProtocolVersion);

    private sealed class PeerSession(
        DiscoveredDevice device,
        TcpClient client,
        SslStream stream) : IDisposable
    {
        public DiscoveredDevice Device { get; } = device;

        public void Dispose()
        {
            stream.Dispose();
            client.Dispose();
        }
    }
}
