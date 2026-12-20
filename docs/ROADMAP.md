# Implementation roadmap

## Stage 0 — repository and UI shell

- [x] Create a Windows-native WPF application shell.
- [x] Add editable device display name and local sync preferences.
- [x] Make the compact clipboard panel the startup window; add drag positioning and tray hide/exit behaviour.
- [ ] Implement local clipboard capture, persistent history, filters, pinning and item application.
- [x] Store settings beside the executable for portable use.
- [x] Record Android-side protocol facts before implementing networking.
- [ ] Build and launch on Windows.

## Stage 1 — identity and packet primitives

- [ ] Generate and persist a KDE Connect-compatible device ID.
- [ ] Generate and persist a matching X.509 certificate/private key.
- [ ] Implement packet JSON serialization and bounded newline framing.
- [ ] Add unit tests for identity validation and packet serialization.

## Stage 2 — LAN discovery and secure connection

- [ ] Implement UDP discovery on the KDE Connect LAN port.
- [ ] Implement TCP identity exchange and target validation.
- [ ] Implement TLS handshake and certificate pinning/trust.
- [ ] Verify compatibility with protocol version 8 on the Android fork.

## Stage 3 — pairing

- [ ] Implement protocol-v8 pairing request/accept/reject/unpair.
- [ ] Display the verification code and require explicit user confirmation.
- [ ] Persist trusted device certificates and pairing state.
- [ ] Handle reconnects, timeouts and clock mismatch.

## Stage 4 — text clipboard

- [ ] Implement `kdeconnect.clipboard`.
- [ ] Implement `kdeconnect.clipboard.connect`.
- [ ] Advertise both text packet types in both capability directions.
- [ ] Add echo-loop, duplicate and stale-update protection.
- [ ] Test against ordinary KDE Connect Android and the Android fork.

## Stage 5 — image clipboard

- [ ] Implement the `kdeconnect.clipboard.image` packet and separate TLS payload stream.
- [ ] Support the verified MIME types and 128 MiB Android-side limit.
- [ ] Verify payload size and SHA-256 before applying the image.
- [ ] Handle cancellation, timeouts, partial files and duplicate transfer IDs.
- [ ] Test both directions on real Windows and Android devices.

## Stage 6 — portable Windows delivery

- [ ] Publish a self-contained Windows x64 build.
- [ ] Verify that settings and identity stay beside the executable.
- [ ] Test upgrade/restart behaviour without losing pairing identity.
- [ ] Document coexistence with KDE Connect for Windows and disabling its clipboard plugin when this client owns clipboard sync.

## Scope exclusions for the first release

- No relay dependency.
- Clipboard history is local only; no cross-device shared history.
- No remote Android plugin configuration.
- No replacement for the full KDE Connect desktop application.
- No unrelated KDE Connect plugins.
