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
using ClipboardMiniBridge.Models;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;

namespace ClipboardMiniBridge.Services;

/// <summary>
/// Discovers KDE Connect peers using the same UDP broadcast and TCP/TLS identity
/// exchange as the Android LAN provider. Unknown peers remain provisional until
/// the KDE Connect pairing exchange completes and their certificate is pinned.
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
    private static readonly TimeSpan ReconnectCheckInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan InitialReconnectDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaximumReconnectDelay = TimeSpan.FromMinutes(1);
    private static readonly Regex DeviceIdPattern =
        new("^[A-Za-z0-9_-]{32,38}$", RegexOptions.Compiled);

    private readonly DeviceIdentity _identity;
    private readonly SslStreamCertificateContext _clientCertificateContext;
    private readonly TrustedDeviceStore _trustedDevices;
    private readonly string _deviceName;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _connectionSlots = new(16, 16);
    private readonly object _peersLock = new();
    private readonly Dictionary<string, PeerSession> _peers = new();
    private readonly object _outboundLock = new();
    private readonly HashSet<string> _pendingOutboundConnections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _lastOutboundAttempt = new(StringComparer.Ordinal);
    private static readonly HashSet<string> SupportedImageMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg", "image/jpg", "image/png", "image/webp", "image/gif",
        "image/bmp", "image/heic", "image/heif", "image/avif"
    };
    private const string ClipboardImagePacketType = "kdeconnect.clipboard.image";
    private const long MaximumClipboardImageBytes = 128L * 1024L * 1024L;
    private const int PayloadTransferMinPort = 1739;
    private readonly object _knownPeersLock = new();
    private readonly Dictionary<string, KnownPeer> _knownPeers = new(StringComparer.Ordinal);

    private TcpListener? _listener;
    private UdpClient? _udpListener;
    private KdeConnectMdnsDiscovery? _mdnsDiscovery;
    private Task? _acceptTask;
    private Task? _udpReceiveTask;
    private Task? _broadcastTask;
    private Task? _reconnectTask;
    private int _tcpPort;
    private bool _started;
    private bool _disposed;
    private bool _hasLoggedBroadcastTargets;

    public event Action<DiscoveredDevice>? DeviceDiscovered;
    public event Action<string>? DeviceUnavailable;
    public event Action<string>? StatusChanged;
    public event Action<DiscoveredDevice, string>? PairingRequestReceived;
    public event Action<DiscoveredDevice, bool>? PairingStateChanged;
    public event Action<DiscoveredDevice, ClipboardTextPacket>? ClipboardTextPacketReceived;
    public event Action<DiscoveredDevice, ClipboardImagePacket>? ClipboardImagePacketReceived;
    public Func<string, bool>? IsImagePluginEnabledForDevice { get; set; }

    public DeviceDiscoveryService(DeviceIdentity identity)
    {
        _identity = identity;
        // Create the Schannel certificate context once and reuse it for every
        // outbound TLS-client handshake. KDE Connect requires mutual TLS:
        // the Android peer must receive this device certificate.
        _clientCertificateContext = SslStreamCertificateContext.Create(
            identity.Certificate,
            additionalCertificates: null,
            offline: true);
        _trustedDevices = new TrustedDeviceStore();
        _deviceName = CreateDeviceName(Environment.MachineName);
    }

    public IReadOnlyList<TrustedDeviceRecord> GetTrustedDevices() => _trustedDevices.GetAll();

    public void RevokeTrustedDevice(string deviceId)
    {
        var session = GetSession(deviceId);
        if (session is not null)
        {
            Unpair(deviceId);
            return;
        }

        _trustedDevices.Remove(deviceId);
    }

    public string? RequestPairing(string deviceId)
    {
        var session = GetSession(deviceId);
        if (session is null) return null;

        string code;
        bool acceptIncoming = false;
        lock (session.SyncRoot)
        {
            if (session.PairingState == PairingState.Paired) return null;

            if (session.PairingState == PairingState.RequestedByPeer)
            {
                acceptIncoming = true;
                code = GetVerificationCode(session, session.PairingTimestamp);
            }
            else
            {
                if (session.PairingState == PairingState.NotPaired)
                {
                    session.PairingTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    session.PairingState = PairingState.Requested;
                    StartPairingTimeout(session, TimeSpan.FromSeconds(30), PairingState.Requested);
                    _ = SendPairingRequestAsync(session, session.PairingTimestamp);
                }

                code = GetVerificationCode(session, session.PairingTimestamp);
            }
        }

        if (acceptIncoming) _ = AcceptPairingAsync(session);
        return code;
    }

    public void AcceptPairing(string deviceId)
    {
        var session = GetSession(deviceId);
        if (session is not null) _ = AcceptPairingAsync(session);
    }

    public void RejectPairing(string deviceId)
    {
        var session = GetSession(deviceId);
        if (session is not null) _ = RejectPairingAsync(session);
    }

    public void Unpair(string deviceId)
    {
        var session = GetSession(deviceId);
        if (session is null) return;

        lock (session.SyncRoot)
        {
            _trustedDevices.Remove(deviceId);
            CancelPairingTimeout(session);
            session.PairingState = PairingState.NotPaired;
            session.Device = session.Device with { IsPaired = false };
        }
        _ = SendUnpairPacketAsync(session);
        PairingStateChanged?.Invoke(session.Device, false);
    }

    private async Task SendUnpairPacketAsync(PeerSession session)
    {
        try
        {
            await SendPacketAsync(session, PairingProtocol.CreatePacket(pair: false));
        }
        catch (Exception exception)
        {
            DiscoveryDiagnosticLog.Record($"Failed to send unpair packet to '{session.Device.Name}': {exception.Message}");
        }
    }

    public async Task<bool> SendClipboardTextAsync(
        string deviceId,
        string content,
        bool isConnectPacket = false,
        long timestampUnixMs = 0)
    {
        var session = GetSession(deviceId);
        if (session is null)
        {
            return false;
        }

        lock (session.SyncRoot)
        {
            if (session.PairingState != PairingState.Paired)
            {
                return false;
            }
        }

        try
        {
            var packet = isConnectPacket
                ? ClipboardTextProtocol.CreateConnectPacket(content, timestampUnixMs)
                : ClipboardTextProtocol.CreateClipboardPacket(content);

            await SendPacketAsync(session, packet);
            DiscoveryDiagnosticLog.Record(
                $"Sent {(isConnectPacket ? ClipboardTextProtocol.ClipboardConnectPacketType : ClipboardTextProtocol.ClipboardPacketType)} to '{session.Device.Name}' ({deviceId}); chars={content.Length}.");
            return true;
        }
        catch (Exception exception)
        {
            DiscoveryDiagnosticLog.Record($"Text clipboard send to '{session.Device.Name}' failed: {exception.Message}");
            return false;
        }
    }

    private PeerSession? GetSession(string deviceId)
    {
        lock (_peersLock)
        {
            return _peers.TryGetValue(deviceId, out var session) ? session : null;
        }
    }

    private async Task SendPairingRequestAsync(PeerSession session, long timestamp)
    {
        try
        {
            await SendPacketAsync(session, PairingProtocol.CreatePacket(pair: true, timestamp));
        }
        catch (Exception exception)
        {
            DiscoveryDiagnosticLog.Record($"Failed to send pairing request to '{session.Device.Name}': {exception.Message}");
            ResetPairingAfterFailure(session);
        }
    }

    private async Task AcceptPairingAsync(PeerSession session)
    {
        lock (session.SyncRoot)
        {
            if (session.PairingState == PairingState.Paired) return;
            if (session.PairingState != PairingState.RequestedByPeer) return;
            CancelPairingTimeout(session);
            session.PairingState = PairingState.Accepting;
        }

        try
        {
            await SendPacketAsync(session, PairingProtocol.CreatePacket(pair: true));
            await CompletePairingAsync(session, PairingState.Accepting);
        }
        catch (Exception exception)
        {
            DiscoveryDiagnosticLog.Record($"Failed to accept pairing with '{session.Device.Name}': {exception.Message}");
            ResetPairingAfterFailure(session);
        }
    }

    private async Task RejectPairingAsync(PeerSession session)
    {
        lock (session.SyncRoot)
        {
            if (session.PairingState != PairingState.RequestedByPeer) return;
            CancelPairingTimeout(session);
            session.PairingState = PairingState.NotPaired;
        }

        try { await SendPacketAsync(session, PairingProtocol.CreatePacket(pair: false)); }
        catch (Exception exception) { DiscoveryDiagnosticLog.Record($"Failed to reject pairing request: {exception.Message}"); }
    }

    private async Task CompletePairingAsync(PeerSession session, PairingState expectedState)
    {
        Exception? persistenceError = null;
        lock (session.SyncRoot)
        {
            if (session.PairingState != expectedState) return;
            CancelPairingTimeout(session);
            session.PairingState = PairingState.Paired;

            try
            {
                // Serialize persistence with incoming unpair packets so a late save
                // cannot re-add a certificate after the peer has removed trust.
                _trustedDevices.Save(session.Device);
            }
            catch (Exception exception)
            {
                persistenceError = exception;
                session.PairingState = PairingState.NotPaired;
            }
        }

        if (persistenceError is not null)
        {
            DiscoveryDiagnosticLog.Record($"Could not persist trusted certificate for '{session.Device.Name}': {persistenceError}");
            session.Device = session.Device with { IsPaired = false };
            await SendUnpairPacketAsync(session);
            PairingStateChanged?.Invoke(session.Device, false);
            return;
        }

        session.Device = session.Device with { IsPaired = true };
        DiscoveryDiagnosticLog.Record($"Pairing completed with '{session.Device.Name}' ({session.Device.DeviceId}); certificate pinned.");
        PairingStateChanged?.Invoke(session.Device, true);
    }

    private void ResetPairingAfterFailure(PeerSession session)
    {
        lock (session.SyncRoot)
        {
            if (session.PairingState == PairingState.Paired) return;
            CancelPairingTimeout(session);
            session.PairingState = PairingState.NotPaired;
        }

        PairingStateChanged?.Invoke(session.Device with { IsPaired = false }, false);
    }

    private void StartPairingTimeout(PeerSession session, TimeSpan timeout, PairingState expectedState)
    {
        CancelPairingTimeout(session);
        var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        session.PairingTimeout = timeoutSource;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(timeout, timeoutSource.Token);
                var expired = false;
                lock (session.SyncRoot)
                {
                    if (session.PairingState == expectedState &&
                        ReferenceEquals(session.PairingTimeout, timeoutSource))
                    {
                        session.PairingState = PairingState.NotPaired;
                        session.PairingTimeout = null;
                        expired = true;
                    }
                }

                if (expired)
                {
                    timeoutSource.Dispose();
                    DiscoveryDiagnosticLog.Record($"Pairing request timed out for '{session.Device.Name}'.");
                    PairingStateChanged?.Invoke(session.Device with { IsPaired = false }, false);
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    private static void CancelPairingTimeout(PeerSession session)
    {
        var timeout = session.PairingTimeout;
        session.PairingTimeout = null;
        if (timeout is not null)
        {
            timeout.Cancel();
            timeout.Dispose();
        }
    }

    private string GetVerificationCode(PeerSession session, long timestamp)
    {
        using var remoteCertificate = X509CertificateLoader.LoadCertificate(session.Device.CertificateDer);
        return PairingProtocol.GetVerificationCode(_identity.Certificate, remoteCertificate, timestamp);
    }

    private async Task SendPacketAsync(PeerSession session, byte[] packet)
    {
        await session.SendLock.WaitAsync(_shutdown.Token);
        try
        {
            await WriteLineAsync(session.Stream, packet, _shutdown.Token);
        }
        finally
        {
            session.SendLock.Release();
        }
    }

    public async Task<bool> SendClipboardImageAsync(
        string deviceId,
        byte[] imageBytes,
        string mimeType = "image/png",
        string? captureEventId = null)
    {
        ArgumentNullException.ThrowIfNull(imageBytes);
        var session = GetSession(deviceId);
        if (session is null ||
            imageBytes.Length == 0 ||
            imageBytes.LongLength > MaximumClipboardImageBytes ||
            !SupportedImageMimeTypes.Contains(mimeType))
        {
            return false;
        }

        lock (session.SyncRoot)
        {
            if (session.PairingState != PairingState.Paired)
            {
                return false;
            }
        }

        TcpListener? payloadListener = null;
        TcpClient? payloadClient = null;
        SslStream? payloadStream = null;
        using var transferTimeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        transferTimeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token = transferTimeout.Token;
        var transferId = Guid.NewGuid().ToString("N");
        var checksum = Convert.ToHexString(SHA256.HashData(imageBytes)).ToLowerInvariant();
        var shortTransferId = transferId[..8];
        var correlation = captureEventId ?? "untracked";
        DiscoveryDiagnosticLog.Record(
            $"Image send started: captureEvent={correlation}, peer='{session.Device.Name}' ({deviceId}), " +
            $"transfer={shortTransferId}, mime={mimeType}, bytes={imageBytes.Length}, sha256={checksum}.");

        try
        {
            payloadListener = CreatePayloadListener(out var payloadPort);
            var packet = JsonSerializer.SerializeToUtf8Bytes(new
            {
                id = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                type = ClipboardImagePacketType,
                body = new
                {
                    transferId,
                    sourceDeviceId = _identity.DeviceId,
                    mimeType = mimeType.ToLowerInvariant(),
                    sha256 = checksum,
                    filename = "clipboard-image"
                },
                payloadSize = imageBytes.LongLength,
                payloadTransferInfo = new { port = payloadPort }
            });
            var line = new byte[packet.Length + 1];
            Buffer.BlockCopy(packet, 0, line, 0, packet.Length);
            line[^1] = (byte)'\n';
            await SendPacketAsync(session, line);

            payloadClient = await payloadListener.AcceptTcpClientAsync(token);
            payloadClient.NoDelay = true;
            payloadStream = new SslStream(
                payloadClient.GetStream(),
                leaveInnerStreamOpen: false,
                (_, certificate, _, _) =>
                {
                    if (certificate is null) return false;
                    try
                    {
                        var der = certificate.GetRawCertData();
                        using var candidate = X509CertificateLoader.LoadCertificate(der);
                        ValidatePeerCertificate(candidate, session.Device.DeviceId);
                        return _trustedDevices.MatchesCertificate(session.Device.DeviceId, der);
                    }
                    catch (Exception validationError)
                    {
                        DiscoveryDiagnosticLog.Record($"Image TLS peer certificate rejected for '{session.Device.Name}': {validationError.Message}");
                        return false;
                    }
                });

            await payloadStream.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions
                {
                    ServerCertificate = _identity.Certificate,
                    ClientCertificateRequired = true,
                    EnabledSslProtocols = SslProtocols.Tls12,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                },
                token);

            if (!payloadStream.IsMutuallyAuthenticated ||
                payloadStream.RemoteCertificate is null)
            {
                throw new AuthenticationException("Image payload TLS session is not mutually authenticated.");
            }

            DiscoveryDiagnosticLog.Record(
                $"Incoming image TLS established with '{session.Device.Name}': protocol={payloadStream.SslProtocol}, cipher={payloadStream.NegotiatedCipherSuite}, mutual={payloadStream.IsMutuallyAuthenticated}, remoteThumbprint='{payloadStream.RemoteCertificate.GetCertHashString()}'.");
            var remoteDer = payloadStream.RemoteCertificate.Export(X509ContentType.Cert);
            if (!_trustedDevices.MatchesCertificate(session.Device.DeviceId, remoteDer))
            {
                throw new AuthenticationException("Image payload certificate does not match the paired Android device.");
            }

            await payloadStream.WriteAsync(imageBytes, token);
            await payloadStream.FlushAsync(token);
            DiscoveryDiagnosticLog.Record(
                $"Sent clipboard image: captureEvent={correlation}, peer='{session.Device.Name}' ({deviceId}), " +
                $"transfer={shortTransferId}, mime={mimeType}, bytes={imageBytes.Length}, sha256={checksum}.");
            return true;
        }
        catch (Exception exception)
        {
            DiscoveryDiagnosticLog.Record(
                $"Image send failed: captureEvent={correlation}, peer='{session.Device.Name}' ({deviceId}), " +
                $"transfer={shortTransferId}, error={exception.GetType().Name}: {exception.Message}.");
            return false;
        }
        finally
        {
            payloadStream?.Dispose();
            payloadClient?.Dispose();
            payloadListener?.Stop();
        }
    }

    private static TcpListener CreatePayloadListener(out int selectedPort)
    {
        for (var port = PayloadTransferMinPort; port <= MaxTcpPort; port++)
        {
            var listener = new TcpListener(IPAddress.Any, port);
            try
            {
                listener.Server.ExclusiveAddressUse = true;
                listener.Start(backlog: 1);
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

    private async Task ReceiveClipboardImageAsync(PeerSession session, ClipboardImageHeader header)
    {
        TcpClient? client = null;
        TlsClientProtocol? payloadProtocol = null;
        Stream? payloadStream = null;
        using var transferTimeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        transferTimeout.CancelAfter(TimeSpan.FromMinutes(3));
        var token = transferTimeout.Token;

        try
        {
            DiscoveryDiagnosticLog.Record(
                $"Starting incoming image transfer from '{session.Device.Name}': transfer={header.TransferId[..Math.Min(8, header.TransferId.Length)]}, mime={header.MimeType}, bytes={header.PayloadSize}, payloadPort={header.PayloadPort}, peerAddress={session.Device.Address}.");

            if (!IPAddress.TryParse(session.Device.Address, out var peerAddress) ||
                peerAddress.AddressFamily != AddressFamily.InterNetwork)
            {
                throw new InvalidDataException("The paired peer does not have a valid IPv4 address.");
            }

            client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            await client.ConnectAsync(peerAddress, header.PayloadPort, token);
            DiscoveryDiagnosticLog.Record($"Incoming image TCP payload connection established to {peerAddress}:{header.PayloadPort}.");

            // Android's payload listener requires mutual TLS. Schannel repeatedly
            // failed to present this self-signed ECDSA device certificate to the
            // Android/Conscrypt server, even when supplied through an explicit
            // SslStreamCertificateContext. Use Bouncy Castle for this TLS-client
            // role while retaining the exact existing identity and certificate pin.
            using var transferCancellation = token.Register(
                static state => ((TcpClient)state!).Dispose(),
                client);

            var tlsClient = new ClipboardImageTlsClient(
                _identity.Certificate,
                session.Device.DeviceId,
                _trustedDevices);
            var protocol = new TlsClientProtocol(client.GetStream());
            payloadProtocol = protocol;

            DiscoveryDiagnosticLog.Record(
                $"Starting incoming image TLS 1.2 client handshake with '{session.Device.Name}' " +
                $"using Bouncy Castle; localCertificateSHA256={Convert.ToHexString(SHA256.HashData(_identity.Certificate.RawData))}.");

            using (var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var handshakeCancellation = handshakeTimeout.Token.Register(
                    static state => ((TcpClient)state!).Dispose(),
                    client);

                await Task.Run(() => protocol.Connect(tlsClient), CancellationToken.None);
                handshakeTimeout.Token.ThrowIfCancellationRequested();
            }

            if (!tlsClient.IsMutuallyAuthenticated)
            {
                throw new AuthenticationException(
                    "Image payload TLS completed without both the paired Android certificate and the Mini Bridge client certificate.");
            }

            payloadStream = protocol.Stream;
            DiscoveryDiagnosticLog.Record(
                $"Incoming image TLS established with '{session.Device.Name}': protocol=TLS1.2, " +
                $"mutual=True, localCertificate=present, remoteCertificateSHA256={tlsClient.RemoteCertificateSha256}, " +
                $"cipherSuite=0x{tlsClient.NegotiatedCipherSuite:X4}.");

            var imageBytes = new byte[checked((int)header.PayloadSize)];
            var offset = 0;
            while (offset < imageBytes.Length)
            {
                var read = await payloadStream.ReadAsync(imageBytes.AsMemory(offset), token);
                if (read == 0)
                {
                    throw new EndOfStreamException($"Image payload ended early ({offset}/{imageBytes.Length} bytes).");
                }
                offset += read;
            }
            DiscoveryDiagnosticLog.Record($"Incoming image payload bytes received from '{session.Device.Name}': {offset}/{imageBytes.Length}.");

            var trailingByte = new byte[1];
            if (await payloadStream.ReadAsync(trailingByte, token) != 0)
            {
                throw new InvalidDataException("Incoming image payload contains more bytes than declared.");
            }

            var checksum = Convert.ToHexString(SHA256.HashData(imageBytes)).ToLowerInvariant();
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(checksum),
                    Encoding.ASCII.GetBytes(header.Sha256)))
            {
                throw new InvalidDataException("Incoming image SHA-256 checksum does not match.");
            }

            ClipboardImagePacketReceived?.Invoke(
                session.Device,
                new ClipboardImagePacket(header.TransferId, header.MimeType, imageBytes, checksum));
            DiscoveryDiagnosticLog.Record($"Received verified clipboard image from '{session.Device.Name}'; transfer={header.TransferId[..8]}, mime={header.MimeType}, bytes={imageBytes.Length}.");
        }
        catch (Exception exception)
        {
            DiscoveryDiagnosticLog.Record($"Image receive from '{session.Device.Name}' failed: {exception.GetType().Name}: {exception.Message}");
        }
        finally
        {
            try
            {
                if (payloadStream is not null)
                {
                    payloadStream.Dispose();
                }
                else
                {
                    payloadProtocol?.Close();
                }
            }
            catch (Exception closeError)
            {
                DiscoveryDiagnosticLog.Record(
                    $"Incoming image TLS cleanup failed: {closeError.GetType().Name}: {closeError.Message}");
            }

            client?.Dispose();
        }
    }

    private sealed class ClipboardImageTlsClient : DefaultTlsClient
    {
        private readonly X509Certificate2 _localCertificate;
        private readonly string _peerDeviceId;
        private readonly TrustedDeviceStore _trustedDevices;

        public ClipboardImageTlsClient(
            X509Certificate2 localCertificate,
            string peerDeviceId,
            TrustedDeviceStore trustedDevices)
            : base(new BcTlsCrypto())
        {
            _localCertificate = localCertificate;
            _peerDeviceId = peerDeviceId;
            _trustedDevices = trustedDevices;
        }

        public bool ServerCertificateValidated { get; private set; }
        public bool ClientCertificatePresented { get; private set; }
        public string RemoteCertificateSha256 { get; private set; } = "unavailable";
        public int NegotiatedCipherSuite => m_context.SecurityParameters.CipherSuite;

        public bool IsMutuallyAuthenticated =>
            ServerCertificateValidated && ClientCertificatePresented;

        protected override ProtocolVersion[] GetSupportedVersions() =>
            new[] { Org.BouncyCastle.Tls.ProtocolVersion.TLSv12 };

        protected override int[] GetSupportedCipherSuites() =>
            TlsUtilities.GetSupportedCipherSuites(Crypto, new[]
            {
                CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,
                CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256
            });

        public override TlsAuthentication GetAuthentication() => new PinnedAuthentication(this);

        private void ValidateServerCertificate(TlsServerCertificate serverCertificate)
        {
            var certificateChain = serverCertificate.Certificate.GetCertificateList();
            if (certificateChain.Length == 0)
            {
                throw new AuthenticationException("Android did not provide a TLS server certificate.");
            }

            var certificateDer = certificateChain[0].GetEncoded();
            using var candidate = X509CertificateLoader.LoadCertificate(certificateDer);
            ValidatePeerCertificate(candidate, _peerDeviceId);

            if (!_trustedDevices.MatchesCertificate(_peerDeviceId, certificateDer))
            {
                throw new AuthenticationException(
                    "Incoming image payload certificate does not match the paired Android device.");
            }

            RemoteCertificateSha256 = Convert.ToHexString(SHA256.HashData(certificateDer));
            ServerCertificateValidated = true;
        }

        private TlsCredentials CreateClientCredentials(Org.BouncyCastle.Tls.CertificateRequest certificateRequest)
        {
            if (certificateRequest.CertificateTypes is not { } certificateTypes ||
                !certificateTypes.Contains(ClientCertificateType.ecdsa_sign))
            {
                throw new AuthenticationException(
                    "Android's TLS CertificateRequest does not accept the Mini Bridge ECDSA client certificate.");
            }

            var supportedAlgorithms = certificateRequest.SupportedSignatureAlgorithms;
            var signatureAlgorithm = supportedAlgorithms?.FirstOrDefault(candidate =>
                candidate.Signature == SignatureAlgorithm.ecdsa &&
                (candidate.Hash == Org.BouncyCastle.Tls.HashAlgorithm.sha256 ||
                 candidate.Hash == Org.BouncyCastle.Tls.HashAlgorithm.sha384 ||
                 candidate.Hash == Org.BouncyCastle.Tls.HashAlgorithm.sha512) &&
                Crypto.HasSignatureAndHashAlgorithm(candidate));

            if (signatureAlgorithm is null)
            {
                throw new AuthenticationException(
                    "Android's TLS CertificateRequest contains no supported ECDSA signature algorithm.");
            }

            using var privateKey = _localCertificate.GetECDsaPrivateKey()
                ?? throw new AuthenticationException("The Mini Bridge identity certificate has no ECDSA private key.");
            var keyPair = DotNetUtilities.GetKeyPair(privateKey);
            var tlsCertificate = Crypto.CreateCertificate(CertificateType.X509, _localCertificate.RawData);
            var certificateChain = new Certificate(new[] { tlsCertificate });

            ClientCertificatePresented = true;
            return new BcDefaultTlsCredentialedSigner(
                new TlsCryptoParameters(m_context),
                (BcTlsCrypto)Crypto,
                keyPair.Private,
                certificateChain,
                signatureAlgorithm);
        }

        private sealed class PinnedAuthentication(ClipboardImageTlsClient owner) : TlsAuthentication
        {
            public void NotifyServerCertificate(TlsServerCertificate serverCertificate) =>
                owner.ValidateServerCertificate(serverCertificate);

            public TlsCredentials GetClientCredentials(Org.BouncyCastle.Tls.CertificateRequest certificateRequest) =>
                owner.CreateClientCredentials(certificateRequest);
        }
    }

    private static bool IsClipboardImagePacket(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 16 });
            return document.RootElement.TryGetProperty("type", out var type) &&
                   type.ValueKind == JsonValueKind.String &&
                   type.GetString() == ClipboardImagePacketType;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseClipboardImageHeader(string line, string expectedSourceDeviceId, out ClipboardImageHeader? header)
    {
        header = null;
        try
        {
            using var document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (!root.TryGetProperty("type", out var type) ||
                type.GetString() != ClipboardImagePacketType)
            {
                return false;
            }

            var body = root.GetProperty("body");
            var transferId = body.GetProperty("transferId").GetString() ?? string.Empty;
            var sourceDeviceId = body.GetProperty("sourceDeviceId").GetString() ?? string.Empty;
            var mimeType = body.GetProperty("mimeType").GetString() ?? string.Empty;
            var sha256 = body.GetProperty("sha256").GetString()?.ToLowerInvariant() ?? string.Empty;
            var payloadSize = root.GetProperty("payloadSize").GetInt64();
            var payloadPort = root.GetProperty("payloadTransferInfo").GetProperty("port").GetInt32();

            if (sourceDeviceId != expectedSourceDeviceId ||
                transferId.Length is 0 or > 128 ||
                !SupportedImageMimeTypes.Contains(mimeType) ||
                sha256.Length != 64 ||
                sha256.Any(character => !Uri.IsHexDigit(character)) ||
                payloadSize is <= 0 or > MaximumClipboardImageBytes ||
                payloadPort is < PayloadTransferMinPort or > MaxTcpPort)
            {
                return false;
            }

            header = new ClipboardImageHeader(transferId, mimeType.ToLowerInvariant(), sha256, payloadSize, payloadPort);
            return true;
        }
        catch (Exception exception) when (
            exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return false;
        }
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

            try
            {
                _udpListener = CreateUdpListener();
                DiscoveryDiagnosticLog.Record($"UDP discovery listener bound on 0.0.0.0:{UdpPort} with address sharing enabled.");
            }
            catch (SocketException exception)
            {
                // Keep outbound announcements and the TCP listener available even
                // when another local process prevents sharing UDP discovery.
                DiscoveryDiagnosticLog.Record($"UDP discovery listener bind failed on 0.0.0.0:{UdpPort}: {exception.SocketErrorCode}: {exception.Message}");
            }

            _started = true;
            DiscoveryDiagnosticLog.Record($"Discovery started. DeviceName='{_deviceName}', DeviceId='{_identity.DeviceId}', TCP listener=0.0.0.0:{_tcpPort}, UDP discovery port={UdpPort}, UDP receive={(_udpListener is null ? "unavailable" : "active")}.");
            SetStatus($"Поиск активен · mDNS + UDP {UdpPort} · TCP {_tcpPort}");
            _acceptTask = AcceptLoopAsync(_shutdown.Token);
            if (_udpListener is not null)
            {
                _udpReceiveTask = UdpReceiveLoopAsync(_udpListener, _shutdown.Token);
            }
            _broadcastTask = BroadcastLoopAsync(_shutdown.Token);
            _reconnectTask = ReconnectLoopAsync(_shutdown.Token);

            // mDNS is an additional locator. Keep UDP discovery and its periodic
            // announcements active for peers that do not publish DNS-SD records.
            try
            {
                _mdnsDiscovery = new KdeConnectMdnsDiscovery(_identity.DeviceId, _deviceName, _tcpPort);
                _mdnsDiscovery.PeerDiscovered += OnMdnsPeerDiscovered;
                _mdnsDiscovery.Start();
            }
            catch (Exception exception)
            {
                DiscoveryDiagnosticLog.Record(
                    $"mDNS startup failed; UDP discovery remains active: {exception.GetType().Name}: {exception.Message}");
                _mdnsDiscovery?.Dispose();
                _mdnsDiscovery = null;
            }
        }
        catch (Exception exception)
        {
            DiscoveryDiagnosticLog.Record($"Discovery startup failed: {exception.GetType().Name}: {exception.Message}");
            _listener?.Stop();
            _listener = null;
            SetStatus($"Не удалось запустить сетевое обнаружение: {exception.Message}");
        }
    }

    private static UdpClient CreateUdpListener()
    {
        var listener = new UdpClient(AddressFamily.InterNetwork);
        try
        {
            // Match Android DatagramSocket.reuseAddress and KDE Connect PC's
            // QUdpSocket::ShareAddress so multiple KDE Connect processes can
            // attempt to bind the discovery port on the same Windows host.
            listener.Client.ExclusiveAddressUse = false;
            listener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            listener.EnableBroadcast = true;
            listener.Client.Bind(new IPEndPoint(IPAddress.Any, UdpPort));
            return listener;
        }
        catch
        {
            listener.Dispose();
            throw;
        }
    }

    private async Task UdpReceiveLoopAsync(UdpClient listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            UdpReceiveResult datagram;
            try
            {
                datagram = await listener.ReceiveAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (SocketException exception) when (cancellationToken.IsCancellationRequested)
            {
                DiscoveryDiagnosticLog.Record($"UDP discovery listener stopped: {exception.SocketErrorCode}.");
                break;
            }
            catch (SocketException exception)
            {
                DiscoveryDiagnosticLog.Record($"UDP discovery receive failed: {exception.SocketErrorCode}: {exception.Message}");
                continue;
            }

            try
            {
                HandleUdpIdentity(datagram.Buffer, datagram.RemoteEndPoint);
            }
            catch (Exception exception)
            {
                DiscoveryDiagnosticLog.Record($"UDP identity processing failed from {datagram.RemoteEndPoint}: {exception.GetType().Name}: {exception.Message}");
            }
        }
    }

    private void HandleUdpIdentity(byte[] payload, IPEndPoint remoteEndpoint)
    {
        if (remoteEndpoint.Address.AddressFamily != AddressFamily.InterNetwork ||
            IPAddress.IsLoopback(remoteEndpoint.Address) ||
            IsLocalInterfaceAddress(remoteEndpoint.Address))
        {
            return;
        }

        var message = Encoding.UTF8.GetString(payload);
        if (!TryParseIdentityPacket(message, out var identity) ||
            identity is null ||
            identity.TcpPort is null ||
            identity.TcpPort is < MinTcpPort or > MaxTcpPort)
        {
            return;
        }

        if (string.Equals(identity.DeviceId, _identity.DeviceId, StringComparison.Ordinal))
        {
            return;
        }

        DiscoveryDiagnosticLog.Record(
            $"UDP identity received from '{identity.DeviceName}' ({identity.DeviceId}) at {remoteEndpoint.Address}, TCP port {identity.TcpPort}, protocol {identity.ProtocolVersion}.");

        RememberKnownPeer(identity, remoteEndpoint.Address);
        TryStartOutboundConnection(identity, remoteEndpoint.Address, identity.TcpPort.Value, "UDP discovery");
    }

    private void OnMdnsPeerDiscovered(MdnsPeer peer)
    {
        if (peer.ProtocolVersion != ProtocolVersion ||
            peer.TcpPort is < MinTcpPort or > MaxTcpPort ||
            string.Equals(peer.DeviceId, _identity.DeviceId, StringComparison.Ordinal))
        {
            return;
        }

        var identity = new IdentityPacket(
            peer.DeviceId,
            peer.DeviceName,
            peer.DeviceType,
            peer.ProtocolVersion,
            TargetDeviceId: null,
            TargetProtocolVersion: null,
            TcpPort: peer.TcpPort);

        RememberKnownPeer(identity, peer.Address);
        TryStartOutboundConnection(identity, peer.Address, peer.TcpPort, "mDNS discovery");
    }

    private static bool IsLocalInterfaceAddress(IPAddress address)
    {
        foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (networkInterface.OperationalStatus != OperationalStatus.Up)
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

            if (properties.UnicastAddresses.Any(unicast => unicast.Address.Equals(address)))
            {
                return true;
            }
        }

        return false;
    }

    private void RememberKnownPeer(IdentityPacket identity, IPAddress address)
    {
        var now = DateTimeOffset.UtcNow;
        var peerIsBusy = IsPeerConnectedOrConnecting(identity.DeviceId);

        lock (_knownPeersLock)
        {
            if (_knownPeers.TryGetValue(identity.DeviceId, out var existing))
            {
                _knownPeers[identity.DeviceId] = existing with
                {
                    Identity = identity,
                    Address = address,
                    NextReconnectAt = peerIsBusy ? existing.NextReconnectAt : now,
                    ReconnectDelay = peerIsBusy ? existing.ReconnectDelay : InitialReconnectDelay
                };
            }
            else
            {
                _knownPeers[identity.DeviceId] = new KnownPeer(
                    identity,
                    address,
                    peerIsBusy ? DateTimeOffset.MaxValue : now,
                    InitialReconnectDelay);
            }
        }
    }

    private bool IsPeerConnected(string deviceId)
    {
        lock (_peersLock)
        {
            return _peers.ContainsKey(deviceId);
        }
    }

    private bool IsOutboundConnectionPending(string deviceId)
    {
        lock (_outboundLock)
        {
            return _pendingOutboundConnections.Contains(deviceId);
        }
    }

    private bool IsPeerConnectedOrConnecting(string deviceId) =>
        IsPeerConnected(deviceId) || IsOutboundConnectionPending(deviceId);

    private void TryStartOutboundConnection(
        IdentityPacket identity,
        IPAddress address,
        int port,
        string reason)
    {
        if (!TryBeginOutboundConnection(identity.DeviceId))
        {
            return;
        }

        if (!_connectionSlots.Wait(0))
        {
            EndOutboundConnection(identity.DeviceId);
            DiscoveryDiagnosticLog.Record($"Skipped outbound connection to '{identity.DeviceName}': all connection slots are busy.");
            return;
        }

        AdvanceReconnectSchedule(identity.DeviceId);
        DiscoveryDiagnosticLog.Record($"Starting outbound connection to '{identity.DeviceName}' ({identity.DeviceId}) via {reason}.");
        _ = ConnectToDiscoveredDeviceAndReleaseSlotAsync(
            identity,
            address,
            port,
            cancellationToken: _shutdown.Token);
    }

    private void AdvanceReconnectSchedule(string deviceId)
    {
        lock (_knownPeersLock)
        {
            if (!_knownPeers.TryGetValue(deviceId, out var peer)) return;

            var delay = peer.ReconnectDelay;
            var nextDelay = delay >= MaximumReconnectDelay
                ? MaximumReconnectDelay
                : TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaximumReconnectDelay.Ticks));

            _knownPeers[deviceId] = peer with
            {
                NextReconnectAt = DateTimeOffset.UtcNow + delay,
                ReconnectDelay = nextDelay
            };
        }
    }

    private void ScheduleReconnect(string deviceId)
    {
        if (_shutdown.IsCancellationRequested || IsPeerConnectedOrConnecting(deviceId))
        {
            return;
        }

        lock (_knownPeersLock)
        {
            if (!_knownPeers.TryGetValue(deviceId, out var peer)) return;

            var now = DateTimeOffset.UtcNow;
            if (peer.NextReconnectAt != DateTimeOffset.MaxValue &&
                peer.NextReconnectAt > now)
            {
                return;
            }

            var delay = peer.ReconnectDelay;
            var nextDelay = delay >= MaximumReconnectDelay
                ? MaximumReconnectDelay
                : TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaximumReconnectDelay.Ticks));

            _knownPeers[deviceId] = peer with
            {
                NextReconnectAt = now + delay,
                ReconnectDelay = nextDelay
            };
        }
    }

    private async Task ReconnectLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            KnownPeer[] duePeers;
            var now = DateTimeOffset.UtcNow;

            lock (_knownPeersLock)
            {
                duePeers = _knownPeers.Values
                    .Where(peer => peer.NextReconnectAt <= now)
                    .ToArray();
            }

            foreach (var peer in duePeers)
            {
                if (cancellationToken.IsCancellationRequested) break;

                if (IsPeerConnected(peer.Identity.DeviceId))
                {
                    lock (_knownPeersLock)
                    {
                        if (_knownPeers.TryGetValue(peer.Identity.DeviceId, out var current))
                        {
                            _knownPeers[peer.Identity.DeviceId] = current with
                            {
                                NextReconnectAt = DateTimeOffset.MaxValue
                            };
                        }
                    }
                    continue;
                }

                // A handshake may still be in progress. Leave its retry deadline
                // intact so a failed attempt can be retried after the pending flag clears.
                if (IsOutboundConnectionPending(peer.Identity.DeviceId))
                {
                    continue;
                }

                if (peer.Identity.TcpPort is not int port ||
                    port is < MinTcpPort or > MaxTcpPort)
                {
                    continue;
                }

                TryStartOutboundConnection(
                    peer.Identity,
                    peer.Address,
                    port,
                    "automatic reconnect");
            }

            try
            {
                await Task.Delay(ReconnectCheckInterval, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private bool TryBeginOutboundConnection(string deviceId)
    {
        lock (_outboundLock)
        {
            lock (_peersLock)
            {
                if (_peers.ContainsKey(deviceId))
                {
                    return false;
                }
            }

            if (_pendingOutboundConnections.Contains(deviceId))
            {
                return false;
            }

            var now = DateTimeOffset.UtcNow;
            if (_lastOutboundAttempt.TryGetValue(deviceId, out var lastAttempt) &&
                now - lastAttempt < TimeSpan.FromSeconds(1))
            {
                return false;
            }

            _pendingOutboundConnections.Add(deviceId);
            _lastOutboundAttempt[deviceId] = now;

            if (_lastOutboundAttempt.Count > 1024)
            {
                foreach (var stale in _lastOutboundAttempt
                    .Where(entry => now - entry.Value > TimeSpan.FromMinutes(5))
                    .Select(entry => entry.Key)
                    .ToArray())
                {
                    _lastOutboundAttempt.Remove(stale);
                }
            }

            return true;
        }
    }

    private void EndOutboundConnection(string deviceId)
    {
        lock (_outboundLock)
        {
            _pendingOutboundConnections.Remove(deviceId);
        }
    }

    private async Task ConnectToDiscoveredDeviceAndReleaseSlotAsync(
        IdentityPacket identity,
        IPAddress address,
        int port,
        CancellationToken cancellationToken)
    {
        try
        {
            await ConnectToDiscoveredDeviceAsync(identity, address, port, cancellationToken);
        }
        finally
        {
            EndOutboundConnection(identity.DeviceId);
            _connectionSlots.Release();
            ScheduleReconnect(identity.DeviceId);
        }
    }

    private async Task ConnectToDiscoveredDeviceAsync(
        IdentityPacket plainIdentity,
        IPAddress address,
        int port,
        CancellationToken cancellationToken)
    {
        TcpClient? client = null;
        SslStream? sslStream = null;
        PeerSession? session = null;
        using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(10));
        var handshakeToken = handshakeTimeout.Token;
        var connectionTag = Guid.NewGuid().ToString("N")[..8];

        try
        {
            DiscoveryDiagnosticLog.Record(
                $"[{connectionTag}] Connecting to discovered peer '{plainIdentity.DeviceName}' ({plainIdentity.DeviceId}) at {address}:{port}.");

            client = new TcpClient(AddressFamily.InterNetwork)
            {
                NoDelay = true
            };
            await client.ConnectAsync(address, port, handshakeToken);
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            client.ReceiveTimeout = 10_000;
            client.SendTimeout = 10_000;

            var networkStream = client.GetStream();
            var connectionIdentity = CreateIdentityPacket(
                includeTcpPort: false,
                targetDeviceId: plainIdentity.DeviceId,
                targetProtocolVersion: plainIdentity.ProtocolVersion);
            await WriteLineAsync(networkStream, connectionIdentity, handshakeToken);

            // We initiated TCP, so KDE Connect requires the inverse TLS role:
            // Android is the TLS client and Mini Bridge is the TLS server.
            // Android sends its encrypted identity first after the handshake.
            sslStream = new SslStream(
                networkStream,
                leaveInnerStreamOpen: true,
                (_, certificate, _, _) =>
                {
                    if (certificate is null) return false;
                    try
                    {
                        var der = certificate.GetRawCertData();
                        using var candidate = X509CertificateLoader.LoadCertificate(der);
                        ValidatePeerCertificate(candidate, plainIdentity.DeviceId);
                        return !_trustedDevices.Contains(plainIdentity.DeviceId) ||
                               _trustedDevices.MatchesCertificate(plainIdentity.DeviceId, der);
                    }
                    catch (Exception validationError)
                    {
                        DiscoveryDiagnosticLog.Record($"[{connectionTag}] Peer certificate rejected for '{plainIdentity.DeviceName}': {validationError.Message}");
                        return false;
                    }
                });

            DiscoveryDiagnosticLog.Record(
                $"[{connectionTag}] Starting TLS 1.2 server handshake with '{plainIdentity.DeviceName}' ({plainIdentity.DeviceId}).");
            await sslStream.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions
                {
                    ServerCertificate = _identity.Certificate,
                    ClientCertificateRequired = true,
                    EnabledSslProtocols = SslProtocols.Tls12,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                },
                handshakeToken);

            var remoteCertificate = sslStream.RemoteCertificate
                ?? throw new AuthenticationException("Android peer did not provide a client certificate.");
            if (!sslStream.IsMutuallyAuthenticated)
            {
                throw new AuthenticationException("The outbound TLS session did not authenticate both KDE Connect device certificates.");
            }

            var certificateDer = remoteCertificate.Export(X509ContentType.Cert);
            using var parsedCertificate = X509CertificateLoader.LoadCertificate(certificateDer);
            ValidatePeerCertificate(parsedCertificate, plainIdentity.DeviceId);
            if (_trustedDevices.Contains(plainIdentity.DeviceId) &&
                !_trustedDevices.MatchesCertificate(plainIdentity.DeviceId, certificateDer))
            {
                throw new AuthenticationException("The Android certificate does not match the previously paired device certificate.");
            }

            DiscoveryDiagnosticLog.Record(
                $"[{connectionTag}] TLS result with '{plainIdentity.DeviceName}': protocol={sslStream.SslProtocol}, cipher={sslStream.NegotiatedCipherSuite}, mutual={sslStream.IsMutuallyAuthenticated}, localCertificate={(sslStream.LocalCertificate is null ? "missing" : "present")}, remoteSubject='{remoteCertificate.Subject}', remoteThumbprint='{remoteCertificate.GetCertHashString()}'.");

            // Android writes its secure identity first for both TCP initiation
            // directions. Read and validate it before replying with ours.
            var secureIdentityLine = await ReadLineAsync(sslStream, handshakeToken);
            if (!TryParseIdentityPacket(secureIdentityLine, out var secureIdentity) ||
                secureIdentity is null ||
                !string.Equals(plainIdentity.DeviceId, secureIdentity.DeviceId, StringComparison.Ordinal) ||
                plainIdentity.ProtocolVersion != secureIdentity.ProtocolVersion ||
                !IsTargetedAtThisDevice(secureIdentity))
            {
                throw new AuthenticationException("The secure Android identity does not match its UDP discovery identity.");
            }

            ValidatePeerCertificate(parsedCertificate, secureIdentity.DeviceId);
            var secureIdentityPacket = CreateIdentityPacket(includeTcpPort: false);
            await WriteLineAsync(sslStream, secureIdentityPacket, handshakeToken);
            DiscoveryDiagnosticLog.Record(
                $"[{connectionTag}] Received and validated secure identity from '{secureIdentity.DeviceName}' ({secureIdentity.DeviceId}); sent Mini Bridge secure identity ({secureIdentityPacket.Length} bytes).");

            handshakeTimeout.CancelAfter(Timeout.InfiniteTimeSpan);
            var peer = new DiscoveredDevice(
                secureIdentity.DeviceId,
                secureIdentity.DeviceName,
                secureIdentity.DeviceType,
                address.ToString(),
                secureIdentity.ProtocolVersion,
                Convert.ToHexString(SHA256.HashData(certificateDer)),
                certificateDer,
                _trustedDevices.MatchesCertificate(secureIdentity.DeviceId, certificateDer));

            session = new PeerSession(
                peer,
                client,
                sslStream,
                peer.IsPaired ? PairingState.Paired : PairingState.NotPaired);
            client = null;
            sslStream = null;

            DiscoveryDiagnosticLog.Record($"[{connectionTag}] Registering outbound peer '{peer.Name}' ({peer.DeviceId}), paired={peer.IsPaired}.");
            RegisterPeer(session);
            await ReadPeerPacketsAsync(session, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            DiscoveryDiagnosticLog.Record($"[{connectionTag}] Outbound TCP/TLS discovery timed out for {address}:{port}.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            DiscoveryDiagnosticLog.Record($"[{connectionTag}] Outbound TCP/TLS discovery failed for {address}:{port}: {exception}");
            Debug.WriteLine($"KDE Connect outbound discovery ended: {exception}");
        }
        finally
        {
            if (session is not null)
            {
                DiscoveryDiagnosticLog.Record($"[{connectionTag}] Outbound peer disconnected: '{session.Device.Name}' ({session.Device.DeviceId}) at {session.Device.Address}.");
                RemovePeer(session);
                session.Dispose();
            }
            else
            {
                sslStream?.Dispose();
                client?.Dispose();
            }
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

        var connectionTag = Guid.NewGuid().ToString("N")[..8];
        var localEndpoint = client.Client.LocalEndPoint?.ToString() ?? "unknown";
        var remoteEndpoint = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
        DiscoveryDiagnosticLog.Record($"[{connectionTag}] TCP handler started: local={localEndpoint}, remote={remoteEndpoint}.");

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
            DiscoveryDiagnosticLog.Record($"[{connectionTag}] Initial identity received from '{plainIdentity.DeviceName}' ({plainIdentity.DeviceId}), protocol {plainIdentity.ProtocolVersion}, via {remoteEndpoint}.");

            // Android initiates TLS after sending its first, unencrypted identity line.
            // The certificate is intentionally accepted provisionally here; its CN,
            // key type and secure identity are checked after the TLS handshake.
            sslStream = new SslStream(
                networkStream,
                leaveInnerStreamOpen: true,
                (_, certificate, _, _) =>
                {
                    if (certificate is null) return false;
                    try
                    {
                        var der = certificate.GetRawCertData();
                        using var candidate = X509CertificateLoader.LoadCertificate(der);
                        ValidatePeerCertificate(candidate, plainIdentity.DeviceId);
                        return !_trustedDevices.Contains(plainIdentity.DeviceId) ||
                               _trustedDevices.MatchesCertificate(plainIdentity.DeviceId, der);
                    }
                    catch (Exception validationError)
                    {
                        DiscoveryDiagnosticLog.Record($"Peer certificate rejected for '{plainIdentity.DeviceName}': {validationError.Message}");
                        return false;
                    }
                });

            // KDE Connect deliberately inverts TLS roles relative to TCP roles:
            // Android initiated this TCP connection, so Android is the TLS server.
            // We authenticate as the TLS client and provide our persistent certificate
            // when Android requests the client certificate.
            DiscoveryDiagnosticLog.Record($"[{connectionTag}] Starting TLS 1.2 client handshake with '{plainIdentity.DeviceName}' ({plainIdentity.DeviceId}).");
            await sslStream.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = plainIdentity.DeviceId,
                    // Use an explicit certificate context rather than relying on
                    // Schannel's issuer-list matching for KDE Connect's self-signed
                    // device certificate.
                    ClientCertificateContext = _clientCertificateContext,
                    EnabledSslProtocols = SslProtocols.Tls12,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                },
                handshakeToken);

            var remoteCertificate = sslStream.RemoteCertificate
                ?? throw new AuthenticationException("Android peer did not provide a client certificate.");

            var localCertificate = sslStream.LocalCertificate;
            DiscoveryDiagnosticLog.Record(
                $"[{connectionTag}] TLS result with '{plainIdentity.DeviceName}': " +
                $"protocol={sslStream.SslProtocol}, cipher={sslStream.NegotiatedCipherSuite}, " +
                $"mutual={sslStream.IsMutuallyAuthenticated}, " +
                $"localCertificate={(localCertificate is null ? "missing" : "present")}, " +
                $"localSubject='{localCertificate?.Subject ?? "none"}', " +
                $"localThumbprint='{localCertificate?.GetCertHashString() ?? "none"}', " +
                $"remoteSubject='{remoteCertificate.Subject}', " +
                $"remoteThumbprint='{remoteCertificate.GetCertHashString()}'.");

            if (!sslStream.IsMutuallyAuthenticated || sslStream.LocalCertificate is null)
            {
                throw new AuthenticationException(
                    "The TLS handshake completed without mutual certificate authentication; " +
                    "the KDE Connect peer did not receive the Mini Bridge device certificate.");
            }

            var certificateDer = remoteCertificate.Export(X509ContentType.Cert);
            using var parsedCertificate = X509CertificateLoader.LoadCertificate(certificateDer);

            // Match KDE Connect PC: send our secure identity immediately after
            // TLS, then read and validate the peer's secure identity.
            var secureIdentityPacket = CreateIdentityPacket(includeTcpPort: false);
            await WriteLineAsync(sslStream, secureIdentityPacket, handshakeToken);
            DiscoveryDiagnosticLog.Record(
                $"[{connectionTag}] Sent secure identity: id={_identity.DeviceId}, name='{_deviceName}', " +
                $"type=desktop, protocol={ProtocolVersion}, incomingCapabilities=2, outgoingCapabilities=2, " +
                $"bytes={secureIdentityPacket.Length}.");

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
            DiscoveryDiagnosticLog.Record(
                $"[{connectionTag}] Secure identity received and validated: id={secureIdentity.DeviceId}, " +
                $"name='{secureIdentity.DeviceName}', type={secureIdentity.DeviceType}, " +
                $"protocol={secureIdentity.ProtocolVersion}, certificateSHA256={Convert.ToHexString(SHA256.HashData(certificateDer))}.");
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
                certificateDer,
                _trustedDevices.MatchesCertificate(secureIdentity.DeviceId, certificateDer));

            session = new PeerSession(peer, client, sslStream,
                peer.IsPaired ? PairingState.Paired : PairingState.NotPaired);
            DiscoveryDiagnosticLog.Record($"[{connectionTag}] Registering peer '{peer.Name}' ({peer.DeviceId}), paired={peer.IsPaired}.");
            RegisterPeer(session);

            await ReadPeerPacketsAsync(session, cancellationToken);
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
            DiscoveryDiagnosticLog.Record($"[{connectionTag}] TCP/TLS discovery failed for local={localEndpoint}, remote={remoteEndpoint}: {exception}");
            Debug.WriteLine($"KDE Connect peer handshake ended: {exception}");
        }
        finally
        {
            if (session is not null)
            {
                DiscoveryDiagnosticLog.Record($"[{connectionTag}] Peer disconnected: '{session.Device.Name}' ({session.Device.DeviceId}) at {session.Device.Address}.");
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

    private async Task ReadPeerPacketsAsync(PeerSession session, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await ReadLineAsync(session.Stream, cancellationToken);
            if (PairingProtocol.TryParse(Encoding.UTF8.GetBytes(line), out var pair, out var timestamp))
            {
                await HandlePairingPacketAsync(session, pair, timestamp);
            }
            else if (TryParseClipboardImageHeader(line, session.Device.DeviceId, out var imageHeader) &&
                     imageHeader is not null)
            {
                DiscoveryDiagnosticLog.Record(
                    $"Accepted clipboard image metadata from '{session.Device.Name}': transfer={imageHeader.TransferId[..Math.Min(8, imageHeader.TransferId.Length)]}, mime={imageHeader.MimeType}, bytes={imageHeader.PayloadSize}, payloadPort={imageHeader.PayloadPort}.");
                bool isPaired;
                lock (session.SyncRoot)
                {
                    isPaired = session.PairingState == PairingState.Paired;
                }

                if (!isPaired)
                {
                    DiscoveryDiagnosticLog.Record($"Ignored clipboard image packet from unpaired device '{session.Device.Name}'.");
                }
                else if (IsImagePluginEnabledForDevice?.Invoke(session.Device.DeviceId) == true)
                {
                    await ReceiveClipboardImageAsync(session, imageHeader);
                }
                else
                {
                    DiscoveryDiagnosticLog.Record($"Ignored clipboard image payload from '{session.Device.Name}': the local image plugin is disabled for this peer.");
                }
            }
            else if (IsClipboardImagePacket(line))
            {
                DiscoveryDiagnosticLog.Record(
                    $"Rejected incoming clipboard image metadata from '{session.Device.Name}': packetType matched but required fields or validation failed; jsonBytes={Encoding.UTF8.GetByteCount(line)}.");
            }
            else if (ClipboardTextProtocol.TryParse(line, out var clipboardPacket) &&
                     clipboardPacket is not null)
            {
                bool isPaired;
                lock (session.SyncRoot)
                {
                    isPaired = session.PairingState == PairingState.Paired;
                }

                if (isPaired)
                {
                    ClipboardTextPacketReceived?.Invoke(session.Device, clipboardPacket);
                    DiscoveryDiagnosticLog.Record(
                        $"Received {clipboardPacket.Type} from paired device '{session.Device.Name}'; chars={clipboardPacket.Content.Length}.");
                }
                else
                {
                    DiscoveryDiagnosticLog.Record(
                        $"Ignored clipboard packet from unpaired device '{session.Device.Name}'.");
                }
            }
            else
            {
                DiscoveryDiagnosticLog.Record($"Ignored unsupported packet from '{session.Device.Name}'.");
            }
        }
    }

    private async Task HandlePairingPacketAsync(PeerSession session, bool pair, long? timestamp)
    {
        if (!pair)
        {
            var wasPaired = false;
            var wasPending = false;
            lock (session.SyncRoot)
            {
                wasPaired = session.PairingState == PairingState.Paired;
                wasPending = session.PairingState is PairingState.Requested or PairingState.RequestedByPeer or PairingState.Accepting;
                if (wasPaired || wasPending)
                {
                    if (wasPaired) _trustedDevices.Remove(session.Device.DeviceId);
                    CancelPairingTimeout(session);
                    session.PairingState = PairingState.NotPaired;
                    if (wasPaired) session.Device = session.Device with { IsPaired = false };
                }
            }

            if (wasPaired)
            {
                DiscoveryDiagnosticLog.Record($"Peer unpaired '{session.Device.Name}'.");
                PairingStateChanged?.Invoke(session.Device, false);
            }
            else if (wasPending)
            {
                PairingStateChanged?.Invoke(session.Device with { IsPaired = false }, false);
            }
            return;
        }

        bool incomingRequest = false;
        bool crossedRequest = false;
        PairingState? completionState = null;
        string? verificationCode = null;

        lock (session.SyncRoot)
        {
            switch (session.PairingState)
            {
                case PairingState.NotPaired:
                    if (timestamp is null || !PairingProtocol.IsTimestampValid(timestamp.Value))
                    {
                        DiscoveryDiagnosticLog.Record($"Rejected pairing request from '{session.Device.Name}': missing or invalid timestamp.");
                        return;
                    }

                    session.PairingTimestamp = timestamp.Value;
                    session.PairingState = PairingState.RequestedByPeer;
                    StartPairingTimeout(session, TimeSpan.FromSeconds(25), PairingState.RequestedByPeer);
                    verificationCode = GetVerificationCode(session, session.PairingTimestamp);
                    incomingRequest = true;
                    break;

                case PairingState.Requested:
                    completionState = PairingState.Requested;
                    break;

                case PairingState.RequestedByPeer:
                    crossedRequest = true;
                    break;

                case PairingState.Accepting:
                    completionState = PairingState.Accepting;
                    break;

                case PairingState.Paired:
                    return;
            }
        }

        if (incomingRequest && verificationCode is not null)
        {
            DiscoveryDiagnosticLog.Record($"Incoming pairing request from '{session.Device.Name}'.");
            PairingRequestReceived?.Invoke(session.Device, verificationCode);
        }
        else if (crossedRequest)
        {
            await AcceptPairingAsync(session);
        }
        else if (completionState is not null)
        {
            await CompletePairingAsync(session, completionState.Value);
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

        lock (_knownPeersLock)
        {
            if (_knownPeers.TryGetValue(session.Device.DeviceId, out var knownPeer))
            {
                _knownPeers[session.Device.DeviceId] = knownPeer with
                {
                    NextReconnectAt = DateTimeOffset.MaxValue,
                    ReconnectDelay = InitialReconnectDelay
                };
            }
        }

        DeviceDiscovered?.Invoke(session.Device);
        SetStatus($"Подключено устройств: {count}");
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
            ScheduleReconnect(session.Device.DeviceId);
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

    private byte[] CreateIdentityPacket(
        bool includeTcpPort,
        string? targetDeviceId = null,
        int? targetProtocolVersion = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["deviceId"] = _identity.DeviceId,
            ["deviceName"] = _deviceName,
            ["protocolVersion"] = ProtocolVersion,
            ["deviceType"] = "desktop",
            ["incomingCapabilities"] = new[]
            {
                ClipboardTextProtocol.ClipboardPacketType,
                ClipboardTextProtocol.ClipboardConnectPacketType,
                ClipboardImagePacketType
            },
            ["outgoingCapabilities"] = new[]
            {
                ClipboardTextProtocol.ClipboardPacketType,
                ClipboardTextProtocol.ClipboardConnectPacketType,
                ClipboardImagePacketType
            }
        };

        if (includeTcpPort)
        {
            body["tcpPort"] = _tcpPort;
        }

        if (targetDeviceId is not null)
        {
            body["targetDeviceId"] = targetDeviceId;
            body["targetProtocolVersion"] = targetProtocolVersion ?? ProtocolVersion;
        }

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
                GetOptionalInt32(body, "targetProtocolVersion"),
                GetOptionalInt32(body, "tcpPort"));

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

    private void SetStatus(string message) => StatusChanged?.Invoke(LocalizationService.T(message));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shutdown.Cancel();
        _listener?.Stop();
        _udpListener?.Dispose();

        if (_mdnsDiscovery is not null)
        {
            _mdnsDiscovery.PeerDiscovered -= OnMdnsPeerDiscovered;
            _mdnsDiscovery.Dispose();
            _mdnsDiscovery = null;
        }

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

    private sealed record ClipboardImageHeader(
        string TransferId,
        string MimeType,
        string Sha256,
        long PayloadSize,
        int PayloadPort);

    private sealed record KnownPeer(
        IdentityPacket Identity,
        IPAddress Address,
        DateTimeOffset NextReconnectAt,
        TimeSpan ReconnectDelay);

    private sealed record IdentityPacket(
        string DeviceId,
        string DeviceName,
        string DeviceType,
        int ProtocolVersion,
        string? TargetDeviceId,
        int? TargetProtocolVersion,
        int? TcpPort);

    private enum PairingState
    {
        NotPaired,
        Requested,
        RequestedByPeer,
        Accepting,
        Paired
    }

    private sealed class PeerSession(
        DiscoveredDevice device,
        TcpClient client,
        SslStream stream,
        PairingState pairingState) : IDisposable
    {
        public DiscoveredDevice Device { get; set; } = device;
        public TcpClient Client { get; } = client;
        public SslStream Stream { get; } = stream;
        public object SyncRoot { get; } = new();
        public SemaphoreSlim SendLock { get; } = new(1, 1);
        public PairingState PairingState { get; set; } = pairingState;
        public long PairingTimestamp { get; set; }
        public CancellationTokenSource? PairingTimeout { get; set; }

        public void Dispose()
        {
            PairingTimeout?.Cancel();
            PairingTimeout?.Dispose();
            SendLock.Dispose();
            Stream.Dispose();
            Client.Dispose();
        }
    }
}
