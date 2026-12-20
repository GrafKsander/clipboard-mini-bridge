# Implementation roadmap

## Stage 0 — repository and UI shell

- [x] Create a Windows-native WPF application shell.
- [x] Make the compact clipboard panel the startup window; add drag positioning and tray hide/exit behaviour.
- [x] Store settings beside the executable for portable use.
- [x] Record Android-side protocol facts before implementing networking.
- [ ] Rework the compact window to match the approved three-section navigation and clipboard layout.
- [ ] Add the ordinary (expanded) application window and navigation between compact and ordinary modes.
- [ ] Implement the Devices section layout: collapsible connected/available groups, device cards and per-device detail view.
- [ ] Implement the Settings section layout for application-wide options only.
- [ ] Build and launch on Windows after the revised shell is implemented.

## Stage 0.1 — approved interface specification

### Compact window: Clipboard section

- [ ] Keep the compact window fixed-size and draggable; do not add user resizing.
- [ ] Header: “Буфер обмена” and small app name on the left; expand-to-ordinary-window and hide-to-tray controls on the right.
- [ ] Keep “Все” and “Закреплённые” history tabs.
- [ ] Replace the three-dot overflow control with a visible “Очистить” button. It clears local history only after confirmation; the confirmation must warn that pinned entries are also cleared.
- [ ] Keep filters “Все”, “Текст”, “Изображения”. “Все” displays both text and image entries; the other filters show only their respective content type.
- [ ] Show history as separate compact cards below the filters.
- [ ] Each card shows source device name and time, a short text preview or a contained image preview, a copy button, an individual delete control, and a pin/unpin control at the lower right.
- [ ] Image previews must scale/crop within the card's content area without overflowing or covering text/controls.
- [ ] Copy applies that entry to the local Windows clipboard. Delete removes only that entry. Pinning affects the pinned tab and clear-history confirmation.
- [ ] Keep history local to this Windows installation; do not create shared/cloud history.
- [ ] History count and retention defaults remain undecided; do not invent them.

### Bottom navigation

- [ ] Add persistent bottom navigation with exactly three sections: “Буфер”, “Устройства”, “Настройки”.
- [ ] The selected section controls the main content area. Do not put plugin settings behind a gear button in the clipboard header.
- [ ] The header expand control opens the ordinary window; it is not a settings shortcut.

### Devices section

- [ ] Show two collapsible categories: “Подключённые устройства” and “Доступные устройства”.
- [ ] Each connected device appears as a compact device card/tab showing its device name and a manual “Отправить буфер обмена” action. The action sends the current clipboard to that peer without opening its details.
- [ ] Selecting the device card/name opens that device's details and plugin settings.
- [ ] Device details are per peer, keyed by stable KDE Connect device ID.
- [ ] Text plugin: main enable checkbox in the plugin header; expandable details with checkboxes for automatic clipboard sending from this Windows device and sending password-manager-marked content.
- [ ] Image plugin: main enable checkbox in the plugin header; expandable details with a checkbox for automatic image clipboard sending and a maximum outgoing image size field in MiB.
- [ ] Plugin enable switches control that plugin for the selected peer. Automatic-send checkboxes control automatic sending only; they must not disable manual sending.
- [ ] Manual send is per connected device and follows KDE Connect semantics; do not invent a new packet or a separate manual-send enable toggle.
- [ ] Android plugins remain manually enabled/disabled by the user on Android. The Windows client must not remotely change Android plugin settings.
- [ ] Available devices are shown separately and can be selected for the normal KDE Connect pairing flow; do not present them as connected peers.

### Settings section

- [ ] Application-wide auto-start toggle.
- [ ] Theme selection: automatic, light, dark.
- [ ] Startup window selection: compact mini-window or ordinary window.
- [ ] Backup and restore controls for application settings, identity and history, with clear scope and safe restore behaviour to be specified before implementation.
- [ ] About section with application information and a link to the GitHub repository.
- [ ] Do not place per-device clipboard plugin settings in global Settings.

## Stage 0.2 — local clipboard history

- [ ] Implement Windows clipboard monitoring for text and supported image formats.
- [ ] Persist local history and metadata (content type, source device, timestamp, pinned state).
- [ ] Distinguish local clipboard changes from received peer updates to prevent echo loops and duplicates.
- [ ] Implement All/Pinned tabs and All/Text/Images filters.
- [ ] Implement card preview, copy/apply, pin/unpin, individual delete and confirmed clear-all.
- [ ] Handle image previews, MIME types, size limits, interrupted/invalid data and safe storage cleanup.
- [ ] Verify that pinned items and clear-all behaviour match the approved UX.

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
- [ ] Populate connected and available device groups from actual discovery/pairing state.

## Stage 4 — text clipboard

- [ ] Implement `kdeconnect.clipboard`.
- [ ] Implement `kdeconnect.clipboard.connect`.
- [ ] Advertise both text packet types in both capability directions.
- [ ] Add echo-loop, duplicate and stale-update protection.
- [ ] Implement per-device plugin enablement and automatic-send/password preferences.
- [ ] Wire the per-device manual-send action to the current clipboard.
- [ ] Test against ordinary KDE Connect Android and the Android fork.

## Stage 5 — image clipboard

- [ ] Implement the `kdeconnect.clipboard.image` packet and separate TLS payload stream.
- [ ] Support the verified MIME types and 128 MiB Android-side limit.
- [ ] Verify payload size and SHA-256 before applying the image.
- [ ] Handle cancellation, timeouts, partial files and duplicate transfer IDs.
- [ ] Implement per-device image plugin and automatic-send preferences, plus outgoing size limit.
- [ ] Test both directions on real Windows and Android devices.

## Stage 6 — application settings and portable Windows delivery

- [ ] Implement auto-start, theme and startup-window preferences.
- [ ] Implement safe backup/restore after defining exactly which data is included.
- [ ] Add About information and the repository link.
- [ ] Publish a self-contained Windows x64 build.
- [ ] Verify that settings, history and identity stay beside the executable.
- [ ] Test upgrade/restart behaviour without losing pairing identity.
- [ ] Document coexistence with KDE Connect for Windows and disabling its clipboard plugin when this client owns clipboard sync.

## Scope exclusions for the first release

- No relay dependency.
- Clipboard history is local only; no cross-device shared history.
- No remote Android plugin configuration.
- No replacement for the full KDE Connect desktop application.
- No unrelated KDE Connect plugins.
