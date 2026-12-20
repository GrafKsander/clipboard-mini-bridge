# KDE Connect compatibility notes

These notes record protocol facts checked against the Android fork's `development` source on 2026-12-20. They are an interoperability reference, not copied implementation code. Re-check them against the Android source before implementing each transport stage.

## Identity packet

The Android implementation currently advertises protocol version **8**.

The identity packet type is:

- `kdeconnect.identity`

Its body contains:

- `deviceId`
- `deviceName`
- `protocolVersion`
- `deviceType`
- `incomingCapabilities`
- `outgoingCapabilities`

For the Mini Client:

- `deviceType` should be `desktop`;
- the device ID must contain 32–38 characters from `A-Z`, `a-z`, `0-9`, underscore or hyphen; the Android implementation generates a 32-character UUID without hyphens;
- the display name is filtered and limited to 32 characters;
- the device ID and certificate must remain stable across restarts.

The Android name filter removes these characters: double quote, apostrophe, comma, semicolon, colon, period, exclamation mark, question mark, parentheses, square brackets and angle brackets.

## Capability direction

In the Android implementation:

- `incomingCapabilities` is built from plugin packet types the Android device can receive;
- `outgoingCapabilities` is built from packet types the Android device can send.

Both clipboard plugins declare the same packet types for receiving and sending. Therefore the Mini Client must advertise the corresponding packet types in **both** capability arrays if it implements both directions.

Android matches plugins against packet capabilities. The Android plugin class names are local implementation keys; they are not separate identity capability strings. Advertising capabilities does not remotely enable or change Android plugin settings.

## Text clipboard

The standard text plugin uses:

- `kdeconnect.clipboard`
- `kdeconnect.clipboard.connect`

Both are supported and sent by the Android plugin.

### Live update

Packet type: `kdeconnect.clipboard`

Body:

- `content`: clipboard text

### Initial connection update

Packet type: `kdeconnect.clipboard.connect`

Body:

- `timestamp`: clipboard update time in milliseconds since Unix epoch;
- `content`: clipboard text, when available.

The Android receiver ignores a connect packet with an unknown timestamp (zero) or a timestamp older than its current clipboard update.

The standard text plugin must remain compatible with ordinary KDE Connect Android. Do not replace it with a custom text packet.

## Image clipboard (Android fork extension)

Packet type:

- `kdeconnect.clipboard.image`

It is supported and sent by the Android image plugin.

The packet body contains:

- `transferId`: transfer identifier, maximum 128 characters;
- `sourceDeviceId`: sender's KDE Connect device ID;
- `mimeType`;
- `sha256`: lowercase or uppercase hexadecimal SHA-256 digest (64 hex characters; Android normalizes it to lowercase);
- `filename`.

The packet also carries a binary payload. A URI or filename alone is not the image transfer.

The Android receiver currently accepts these MIME types:

- `image/jpeg`, `image/jpg`
- `image/png`
- `image/webp`
- `image/gif`
- `image/bmp`
- `image/heic`, `image/heif`
- `image/avif`

The current Android-side maximum image size is **128 MiB**. The receiver checks the source device ID, payload presence and size, transfer ID, MIME type and SHA-256 digest. It also suppresses recently received duplicate transfer IDs.

The Mini Client must implement equivalent validation, bounded buffering/streaming, duplicate suppression and cleanup. A failed or truncated transfer must not update the Windows clipboard.

## Packet envelope and payload transport

A packet is serialized as a newline-terminated JSON object containing:

- `id`
- `type`
- `body`
- optional `payloadSize`
- optional `payloadTransferInfo`

For payload packets, the Android LAN implementation opens a separate TCP payload socket, advertises its port in `payloadTransferInfo.port`, and transfers the payload over a TLS socket. The payload socket uses the KDE Connect LAN payload port range beginning at 1739. The payload stream must be read to completion and verified before applying the image to the clipboard.

## LAN discovery and connection

The Android LAN provider currently uses:

- UDP discovery/broadcast port: **1716**;
- TCP identity connection port range: **1716–1764**;
- payload transfer port range beginning at **1739**.

The discovery identity packet includes `tcpPort`. A connecting peer sends an identity packet over TCP. The Android implementation then performs a TLS handshake and exchanges identity packets securely. The implementation also validates target device/protocol fields when supplied and rate-limits repeated connection attempts.

Do not treat an unencrypted discovery identity packet as proof of device identity.

## Pairing and certificate identity

Pairing packet type:

- `kdeconnect.pair`

The body uses `pair: true` for a pairing request/acceptance and `pair: false` for unpairing. For protocol version 8, pairing requests include a timestamp in Unix seconds. The Android implementation checks that the timestamp is within 30 minutes of the local clock.

The Android implementation uses a persistent X.509 certificate whose common name is the device ID. For trusted devices it validates the peer certificate against the stored certificate. The Android source currently configures TLS 1.2 for this connection.

The pairing verification code is derived from both public keys and the pairing timestamp and displayed as eight uppercase hexadecimal characters. Pairing must remain a user-confirmed operation; do not silently trust unknown peers.

## Implementation cautions

1. Keep device ID, private key and certificate stable. Regenerating identity unexpectedly breaks existing trust.
2. Persist identity material securely; never commit it to Git.
3. Separate discovery from authenticated trust. UDP discovery is not authentication.
4. Do not enable Android plugins remotely. The user controls those settings on Android.
5. Prevent clipboard echo loops and duplicate/stale updates on both endpoints.
6. Enforce size limits before allocating memory; stream image payloads to a temporary file.
7. Verify the full payload and digest before setting the Windows clipboard.
8. Clean up partial files and close sockets/streams after cancellation, timeout or failure.
9. Test text and image in both directions with the actual Android fork and ordinary KDE Connect Android for text compatibility.
