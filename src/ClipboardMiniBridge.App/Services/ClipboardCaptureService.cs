using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Clipboard = System.Windows.Clipboard;
using TextDataFormat = System.Windows.TextDataFormat;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ClipboardMiniBridge.Services;

internal sealed record CapturedClipboardContent(
    string Fingerprint,
    string? Text,
    byte[]? ImagePng,
    bool IsSensitive = false,
    long TimestampUnixMs = 0,
    long EventId = 0,
    uint SequenceBefore = 0,
    uint SequenceAfter = 0,
    int? ImageWidth = null,
    int? ImageHeight = null,
    string? PngFingerprint = null,
    string? PixelFingerprint = null,
    bool MatchesLastObserved = false,
    bool MatchesLastProgrammatic = false,
    string? OwnWriteMarker = null);

/// <summary>
/// Receives native WM_CLIPBOARDUPDATE notifications. It does not poll the clipboard.
/// All clipboard reads and writes are performed on the WPF dispatcher thread.
/// </summary>
internal sealed class ClipboardCaptureService : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;
    private const string OwnWriteClipboardFormat = "application/x-clipboard-mini-bridge-image-write";
    private const uint GlobalMemoryMoveable = 0x0002;
    private const uint GlobalMemoryZeroInit = 0x0040;

    private readonly Window _window;
    private readonly Dispatcher _dispatcher;
    private HwndSource? _source;
    private bool _started;
    private bool _disposed;
    private long _notificationCounter;
    private string? _lastObservedFingerprint;
    private string? _lastProgrammaticFingerprint;
    private string? _lastProgrammaticImageWriteToken;
    private string? _lastProgrammaticImagePixelFingerprint;
    private string? _lastProgrammaticImagePngFingerprint;
    private uint? _lastProgrammaticSequenceNumber;
    private string? _currentText;
    private long _currentTextTimestampUnixMs;
    private bool _currentTextIsSensitive;
    private byte[]? _currentImagePng;

    public (string Text, long TimestampUnixMs, bool IsSensitive)? GetCurrentTextSnapshot()
    {
        VerifyDispatcher();
        return _currentText is null
            ? null
            : (_currentText, _currentTextTimestampUnixMs, _currentTextIsSensitive);
    }

    public byte[]? GetCurrentImageSnapshot()
    {
        VerifyDispatcher();
        return _currentImagePng?.ToArray();
    }

    public event Action<CapturedClipboardContent>? ClipboardChanged;

    public ClipboardCaptureService(Window window)
    {
        _window = window;
        _dispatcher = window.Dispatcher;
    }

    public void Start()
    {
        if (_disposed || _started)
        {
            return;
        }

        if (!_window.IsLoaded)
        {
            _window.Loaded += Window_Loaded;
            return;
        }

        AttachListener();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _window.Loaded -= Window_Loaded;
        AttachListener();
    }

    private void AttachListener()
    {
        if (_started || _disposed)
        {
            return;
        }

        var handle = new WindowInteropHelper(_window).Handle;
        _source = HwndSource.FromHwnd(handle);
        if (_source is null || !AddClipboardFormatListener(handle))
        {
            _source = null;
            return;
        }

        _source.AddHook(WindowMessageHook);
        _started = true;
        CaptureCurrentClipboard();
    }

    private IntPtr WindowMessageHook(
        IntPtr hwnd,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message == WmClipboardUpdate)
        {
            handled = true;
            var eventId = Interlocked.Increment(ref _notificationCounter);
            var notificationSequence = GetClipboardSequenceNumber();
            DiscoveryDiagnosticLog.Record(
                $"WM_CLIPBOARDUPDATE event={eventId} sequence={notificationSequence}.");
            _dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                () => CaptureCurrentClipboard(eventId, notificationSequence));
        }

        return IntPtr.Zero;
    }

    private void CaptureCurrentClipboard(long eventId = 0, uint notificationSequence = 0)
    {
        if (_disposed)
        {
            return;
        }

        var sequenceBefore = GetClipboardSequenceNumber();
        CapturedClipboardContent? captured;
        string? ownWriteMarker = null;
        try
        {
            captured = TryReadClipboard(out ownWriteMarker);
        }
        catch (Exception exception) when (
            exception is ExternalException or InvalidOperationException or InvalidDataException)
        {
            DiscoveryDiagnosticLog.Record(
                $"Clipboard capture failed: event={eventId}, notificationSequence={notificationSequence}, " +
                $"sequenceBefore={sequenceBefore}, sequenceAfter={GetClipboardSequenceNumber()}, " +
                $"error={exception.GetType().Name}: {exception.Message}.");
            // Another process may temporarily own the clipboard, or the image may
            // exceed the supported storage ceiling. Never block or crash the UI.
            return;
        }

        var sequenceAfter = GetClipboardSequenceNumber();
        if (sequenceBefore != sequenceAfter ||
            (notificationSequence != 0 && notificationSequence != sequenceBefore))
        {
            DiscoveryDiagnosticLog.Record(
                $"Clipboard capture discarded as stale/unstable: event={eventId}, " +
                $"notificationSequence={notificationSequence}, sequenceBefore={sequenceBefore}, sequenceAfter={sequenceAfter}.");
            return;
        }

        if (captured is null)
        {
            var formatSummary = GetClipboardFormatSummary();
            var sequenceAfterFormats = GetClipboardSequenceNumber();
            DiscoveryDiagnosticLog.Record(
                $"Clipboard capture result=unsupported-or-empty: event={eventId}, notificationSequence={notificationSequence}, " +
                $"sequenceBefore={sequenceBefore}, sequenceAfter={sequenceAfterFormats}, " +
                $"sequenceStable={sequenceBefore == sequenceAfterFormats}, " +
                $"ownWriteMarker={(ownWriteMarker is null ? "none" : "present")}, " +
                $"markerMatchesPending={string.Equals(ownWriteMarker, _lastProgrammaticImageWriteToken, StringComparison.Ordinal)}, " +
                $"formats={formatSummary}.");

            // A genuinely observed unsupported clipboard format ends the consecutive-content run.
            // An empty clipboard or a temporarily unavailable read does not.
            if (!string.Equals(formatSummary, "none", StringComparison.Ordinal) &&
                !formatSummary.StartsWith("unavailable:", StringComparison.Ordinal) &&
                !ContainsPotentialImageFormat(formatSummary))
            {
                _lastObservedFingerprint = null;
                ClearProgrammaticWrite();
                _currentText = null;
                _currentTextTimestampUnixMs = 0;
                _currentTextIsSensitive = false;
                _currentImagePng = null;
            }
            return;
        }

        var matchesObserved = string.Equals(
            captured.Fingerprint, _lastObservedFingerprint, StringComparison.Ordinal);
        var markerMatches = captured.ImagePng is not null &&
            string.Equals(captured.OwnWriteMarker, _lastProgrammaticImageWriteToken, StringComparison.Ordinal);
        // The sequence is only a correlation to this exact programmatic write,
        // never the deduplication key for user-copied images.
        var sequenceMatches = captured.ImagePng is not null &&
            _lastProgrammaticSequenceNumber is uint expectedSequence && expectedSequence == sequenceBefore;
        var matchesProgrammatic = captured.ImagePng is not null
            ? sequenceMatches || (markerMatches && MatchesProgrammaticImage(captured))
            : string.Equals(captured.Fingerprint, _lastProgrammaticFingerprint, StringComparison.Ordinal);
        captured = captured with
        {
            EventId = eventId,
            SequenceBefore = sequenceBefore,
            SequenceAfter = sequenceAfter,
            MatchesLastObserved = matchesObserved,
            MatchesLastProgrammatic = matchesProgrammatic
        };

        DiscoveryDiagnosticLog.Record(
            $"Clipboard capture result={(captured.ImagePng is not null ? "image" : "text")}: " +
            $"event={eventId}, notificationSequence={notificationSequence}, " +
            $"sequenceBefore={sequenceBefore}, sequenceAfter={sequenceAfter}, " +
            $"sequenceStable={sequenceBefore == sequenceAfter}, " +
            $"imageSize={(captured.ImageWidth is int width && captured.ImageHeight is int height ? $"{width}x{height}" : "n/a")}, " +
            $"pngSha256={captured.PngFingerprint ?? "n/a"}, pixelSha256={captured.PixelFingerprint ?? "n/a"}, " +
            $"matchesLastObserved={matchesObserved}, matchesLastProgrammatic={matchesProgrammatic}, " +
            $"ownWriteMarker={(captured.OwnWriteMarker is null ? "none" : "present")}, " +
            $"markerMatchesPending={markerMatches}, programmaticSequenceMatches={sequenceMatches}.");

        if (matchesProgrammatic)
        {
            var reason = sequenceMatches ? "clipboard-sequence" : markerMatches ? "native-marker-and-pixels" : "content-fingerprint";
            DiscoveryDiagnosticLog.Record(
                $"Clipboard capture suppressed as programmatic echo: event={eventId}, reason={reason}.");
            _lastObservedFingerprint = captured.Fingerprint;
            ClearProgrammaticWrite();
            return;
        }

        if (captured.OwnWriteMarker is not null && _lastProgrammaticImageWriteToken is not null && !markerMatches)
        {
            DiscoveryDiagnosticLog.Record($"Clipboard own-write marker did not match the pending write: event={eventId}.");
        }

        if (matchesObserved)
        {
            DiscoveryDiagnosticLog.Record($"Clipboard capture suppressed by existing fingerprint check: event={eventId}.");
            ClearProgrammaticWrite();
            return;
        }

        _lastObservedFingerprint = captured.Fingerprint;
        ClearProgrammaticWrite();
        DiscoveryDiagnosticLog.Record($"Clipboard capture accepted: event={eventId}.");
        _currentText = captured.Text;
        _currentTextTimestampUnixMs = captured.Text is null ? 0 : captured.TimestampUnixMs;
        _currentTextIsSensitive = captured.Text is not null && captured.IsSensitive;
        _currentImagePng = captured.ImagePng?.ToArray();
        ClipboardChanged?.Invoke(captured);
    }

    public void UpdateCurrentTextTimestamp(long timestampUnixMs)
    {
        VerifyDispatcher();
        if (_currentText is not null && timestampUnixMs > _currentTextTimestampUnixMs)
        {
            _currentTextTimestampUnixMs = timestampUnixMs;
        }
    }

    public void SetText(string text, long timestampUnixMs = 0, bool isSensitive = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        VerifyDispatcher();

        Clipboard.SetText(text, TextDataFormat.UnicodeText);
        ClearProgrammaticWrite();
        _lastProgrammaticFingerprint = CreateTextFingerprint(text);
        _lastObservedFingerprint = _lastProgrammaticFingerprint;
        _currentText = text;
        _currentImagePng = null;
        _currentTextTimestampUnixMs = timestampUnixMs > 0
            ? timestampUnixMs
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _currentTextIsSensitive = isSensitive;
    }

    public void SetImage(byte[] pngBytes)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        VerifyDispatcher();

        using var stream = new MemoryStream(pngBytes, writable: false);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();

        var png = EncodePng(bitmap);
        var pngFingerprint = CreateImageFingerprint(png);
        string? pixelFingerprint = null;
        try
        {
            pixelFingerprint = CreatePixelFingerprint(bitmap);
        }
        catch (Exception exception) when (
            exception is ArgumentException or ExternalException or InvalidOperationException or
            NotSupportedException or OverflowException)
        {
            DiscoveryDiagnosticLog.Record(
                $"Programmatic image pixel fingerprint unavailable: {exception.GetType().Name}: {exception.Message}.");
        }

        var writeToken = Guid.NewGuid().ToString("N");
        var dataObject = new System.Windows.DataObject();
        dataObject.SetImage(bitmap);
        dataObject.SetData(OwnWriteClipboardFormat, writeToken, autoConvert: false);
        Clipboard.SetDataObject(dataObject, copy: true);

        // WPF/OLE can lose custom IDataObject formats after delayed bitmap rendering.
        // Store the same origin token as a native HGLOBAL clipboard format as well.
        var nativeMarkerWritten = TryWriteNativeOwnWriteMarker(writeToken);
        var sequenceAfterMarker = GetClipboardSequenceNumber();
        var markerReadback = nativeMarkerWritten ? TryReadNativeOwnWriteMarker() : null;
        var clipboardOwner = GetClipboardOwner();
        _ = GetWindowThreadProcessId(clipboardOwner, out var ownerProcessId);
        var clipboardOwnedByThisProcess = clipboardOwner != IntPtr.Zero &&
            ownerProcessId == (uint)Environment.ProcessId;
        var sequenceAfterVerification = GetClipboardSequenceNumber();
        var nativeMarkerConfirmed = nativeMarkerWritten &&
            string.Equals(markerReadback, writeToken, StringComparison.Ordinal) &&
            clipboardOwnedByThisProcess;
        var programmaticSequenceStable = sequenceAfterMarker == sequenceAfterVerification;
        var programmaticSequenceCorrelated = clipboardOwnedByThisProcess && programmaticSequenceStable;

        ClearProgrammaticWrite();
        _lastObservedFingerprint = pixelFingerprint ?? pngFingerprint;
        _lastProgrammaticImagePixelFingerprint = pixelFingerprint;
        _lastProgrammaticImagePngFingerprint = pngFingerprint;
        _lastProgrammaticFingerprint = pixelFingerprint ?? pngFingerprint;
        _lastProgrammaticImageWriteToken = writeToken;
        _lastProgrammaticSequenceNumber = programmaticSequenceCorrelated && sequenceAfterVerification != 0
            ? sequenceAfterVerification
            : null;
        _currentImagePng = png;
        DiscoveryDiagnosticLog.Record(
            $"Programmatic image clipboard write completed: nativeMarkerWritten={nativeMarkerWritten}, " +
            $"nativeMarkerConfirmed={nativeMarkerConfirmed}, sequenceStable={programmaticSequenceStable}, " +
            $"sequenceCorrelated={programmaticSequenceCorrelated}, " +
            $"ownerIsThisProcess={clipboardOwnedByThisProcess}, sequence={_lastProgrammaticSequenceNumber}.");
        _currentText = null;
        _currentTextTimestampUnixMs = 0;
        _currentTextIsSensitive = false;
    }

    private void VerifyDispatcher()
    {
        if (!_dispatcher.CheckAccess())
        {
            throw new InvalidOperationException("Clipboard access must run on the UI thread.");
        }
    }

    private static CapturedClipboardContent? TryReadClipboard(out string? ownWriteMarker)
    {
        // Prefer the native marker; WPF/OLE remains a compatibility fallback.
        ownWriteMarker = TryReadNativeOwnWriteMarker();
        var clipboardData = Clipboard.GetDataObject();
        ownWriteMarker ??= clipboardData?.GetDataPresent(OwnWriteClipboardFormat, autoConvert: false) == true
            ? clipboardData.GetData(OwnWriteClipboardFormat, autoConvert: false) as string
            : null;
        var isSensitive = IsClipboardContentSensitive();

        if (Clipboard.ContainsImage())
        {
            var bitmap = Clipboard.GetImage();
            if (bitmap is not null)
            {
                var png = EncodePng(bitmap);
                if (png.LongLength > ClipboardHistoryStore.MaximumImageSizeBytes)
                {
                    throw new InvalidDataException("The clipboard image exceeds the 128 MiB limit.");
                }

                var pngFingerprint = CreateImageFingerprint(png);
                string? pixelFingerprint = null;
                try
                {
                    pixelFingerprint = CreatePixelFingerprint(bitmap);
                }
                catch (Exception exception) when (
                    exception is ArgumentException or ExternalException or
                    InvalidOperationException or NotSupportedException or OverflowException)
                {
                    // Pixel hashing is diagnostic-only; it must never prevent
                    // the original PNG clipboard capture from being processed.
                    DiscoveryDiagnosticLog.Record(
                        $"Clipboard pixel fingerprint unavailable: {exception.GetType().Name}: {exception.Message}.");
                }

                return new CapturedClipboardContent(
                    pixelFingerprint ?? pngFingerprint,
                    null,
                    png,
                    IsSensitive: isSensitive,
                    TimestampUnixMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ImageWidth: bitmap.PixelWidth,
                    ImageHeight: bitmap.PixelHeight,
                    PngFingerprint: pngFingerprint,
                    PixelFingerprint: pixelFingerprint,
                    OwnWriteMarker: ownWriteMarker);
            }
        }

        if (Clipboard.ContainsText(TextDataFormat.UnicodeText))
        {
            var text = Clipboard.GetText(TextDataFormat.UnicodeText);
            if (!string.IsNullOrEmpty(text))
            {
                return new CapturedClipboardContent(
                    CreateTextFingerprint(text),
                    text,
                    null,
                    isSensitive,
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            }
        }

        return null;
    }

    private bool TryWriteNativeOwnWriteMarker(string token)
    {
        var format = RegisterClipboardFormat(OwnWriteClipboardFormat);
        if (format == 0)
        {
            DiscoveryDiagnosticLog.Record("Native clipboard marker registration failed.");
            return false;
        }

        var bytes = Encoding.ASCII.GetBytes(token);
        var memory = GlobalAlloc(GlobalMemoryMoveable | GlobalMemoryZeroInit, new UIntPtr((uint)bytes.Length));
        if (memory == IntPtr.Zero)
        {
            DiscoveryDiagnosticLog.Record($"Native clipboard marker allocation failed: win32Error={Marshal.GetLastWin32Error()}.");
            return false;
        }

        var opened = false;
        try
        {
            var owner = new WindowInteropHelper(_window).Handle;
            for (var attempt = 0; attempt < 5 && !opened; attempt++)
            {
                opened = OpenClipboard(owner);
                if (!opened)
                {
                    Thread.Sleep(10);
                }
            }

            if (!opened)
            {
                DiscoveryDiagnosticLog.Record($"Native clipboard marker could not open clipboard: win32Error={Marshal.GetLastWin32Error()}.");
                return false;
            }

            var pointer = GlobalLock(memory);
            if (pointer == IntPtr.Zero)
            {
                DiscoveryDiagnosticLog.Record($"Native clipboard marker lock failed: win32Error={Marshal.GetLastWin32Error()}.");
                return false;
            }

            try
            {
                Marshal.Copy(bytes, 0, pointer, bytes.Length);
            }
            finally
            {
                _ = GlobalUnlock(memory);
            }

            if (SetClipboardData(format, memory) == IntPtr.Zero)
            {
                DiscoveryDiagnosticLog.Record($"Native clipboard marker publication failed: win32Error={Marshal.GetLastWin32Error()}.");
                return false;
            }

            // Ownership of the movable global-memory block transfers to Windows.
            memory = IntPtr.Zero;
            return true;
        }
        finally
        {
            if (opened)
            {
                _ = CloseClipboard();
            }

            if (memory != IntPtr.Zero)
            {
                _ = GlobalFree(memory);
            }
        }
    }

    private static string? TryReadNativeOwnWriteMarker()
    {
        var format = RegisterClipboardFormat(OwnWriteClipboardFormat);
        if (format == 0 || !OpenClipboard(IntPtr.Zero))
        {
            return null;
        }

        try
        {
            var memory = GetClipboardData(format);
            if (memory == IntPtr.Zero)
            {
                return null;
            }

            var size = GlobalSize(memory).ToUInt64();
            if (size is < 32 or > 128)
            {
                return null;
            }

            var pointer = GlobalLock(memory);
            if (pointer == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                var bytes = new byte[(int)size];
                Marshal.Copy(pointer, bytes, 0, bytes.Length);
                var marker = Encoding.ASCII.GetString(bytes).TrimEnd('\0');
                return Guid.TryParseExact(marker, "N", out _) ? marker : null;
            }
            finally
            {
                _ = GlobalUnlock(memory);
            }
        }
        finally
        {
            _ = CloseClipboard();
        }
    }

    private bool MatchesProgrammaticImage(CapturedClipboardContent captured)
    {
        if (captured.PixelFingerprint is not null && _lastProgrammaticImagePixelFingerprint is not null)
        {
            return string.Equals(
                captured.PixelFingerprint,
                _lastProgrammaticImagePixelFingerprint,
                StringComparison.Ordinal);
        }

        return captured.PngFingerprint is not null &&
            string.Equals(
                captured.PngFingerprint,
                _lastProgrammaticImagePngFingerprint,
                StringComparison.Ordinal);
    }

    private void ClearProgrammaticWrite()
    {
        _lastProgrammaticFingerprint = null;
        _lastProgrammaticImageWriteToken = null;
        _lastProgrammaticImagePixelFingerprint = null;
        _lastProgrammaticImagePngFingerprint = null;
        _lastProgrammaticSequenceNumber = null;
    }

    private static bool ContainsPotentialImageFormat(string formatSummary)
    {
        string[] imageFormats =
        {
            "Bitmap",
            "DeviceIndependentBitmap",
            "PNG",
            "JFIF",
            "JPEG",
            "TIFF",
            OwnWriteClipboardFormat
        };

        return formatSummary
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(format => imageFormats.Contains(format, StringComparer.OrdinalIgnoreCase));
    }

    private static string GetClipboardFormatSummary()
    {
        try
        {
            var formats = Clipboard.GetDataObject()?.GetFormats();
            return formats is null || formats.Length == 0
                ? "none"
                : string.Join(",", formats.Take(16));
        }
        catch (Exception exception) when (
            exception is ExternalException or InvalidOperationException or IOException)
        {
            return $"unavailable:{exception.GetType().Name}";
        }
    }

    private static bool IsClipboardContentSensitive()
    {
        try
        {
            var data = Clipboard.GetDataObject();
            if (data is null || !data.GetDataPresent("x-kde-passwordManagerHint"))
            {
                return false;
            }

            var marker = data.GetData("x-kde-passwordManagerHint");
            return marker switch
            {
                string text => string.Equals(text, "secret", StringComparison.OrdinalIgnoreCase),
                byte[] bytes => string.Equals(Encoding.ASCII.GetString(bytes), "secret", StringComparison.OrdinalIgnoreCase),
                MemoryStream stream => string.Equals(Encoding.ASCII.GetString(stream.ToArray()), "secret", StringComparison.OrdinalIgnoreCase),
                _ => false
            };
        }
        catch (Exception exception) when (
            exception is ExternalException or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    private static byte[] EncodePng(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static string CreateTextFingerprint(string text)
    {
        var bytes = Encoding.UTF8.GetBytes("text\0" + text);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static string CreateImageFingerprint(byte[] pngBytes)
    {
        var prefix = Encoding.UTF8.GetBytes("image\0");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(prefix);
        hash.AppendData(pngBytes);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string CreatePixelFingerprint(BitmapSource bitmap)
    {
        var normalized = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        normalized.Freeze();

        var width = checked((int)normalized.PixelWidth);
        var height = checked((int)normalized.PixelHeight);
        var pixelsPerChunk = 256 * 1024;
        var buffer = new byte[checked(Math.Min(width, pixelsPerChunk) * 4)];

        var header = Encoding.UTF8.GetBytes($"image-pixels-bgra32\0{width}x{height}\0");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(header);

        // Hash bounded horizontal chunks so a large decoded bitmap does not
        // require allocating a second full-size pixel buffer for diagnostics.
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width;)
            {
                var chunkWidth = Math.Min(pixelsPerChunk, width - x);
                var chunkBytes = checked(chunkWidth * 4);
                normalized.CopyPixels(
                    new Int32Rect(x, y, chunkWidth, 1),
                    buffer,
                    chunkBytes,
                    0);
                hash.AppendData(buffer, 0, chunkBytes);
                x += chunkWidth;
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _window.Loaded -= Window_Loaded;

        if (_source is not null)
        {
            _source.RemoveHook(WindowMessageHook);
            RemoveClipboardFormatListener(_source.Handle);
            _source = null;
        }

        _started = false;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormat(string format);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr newOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr memory);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint format);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern UIntPtr GlobalSize(IntPtr memory);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardOwner();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
