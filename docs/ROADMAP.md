# Implementation roadmap

## Stage 0 — repository and UI shell

- [x] Create a Windows-native WPF application shell.
- [x] Make the compact clipboard panel the startup window; add drag positioning and tray hide/exit behaviour.
- [x] Store settings beside the executable for portable use.
- [x] Record Android-side protocol facts before implementing networking.
- [x] Add the compact window's persistent three-section navigation and section switching.
- [x] Complete the compact Clipboard section's local-history layout, confirmed clear action and history cards.
- [x] Add an expanded application layout using the same content sections and navigation state as compact mode.
- [x] Add the Devices section's collapsible connected/available groups and truthful empty states; device cards and per-device detail view still require discovery/pairing.
- [x] Implement application-wide Settings controls and connect them to persistent preferences, Windows auto-start, theme selection and data backup/restore.
- [ ] Build and launch on Windows to verify compact/expanded switching, resizing, navigation and position persistence.
- [x] Add a minimize-to-taskbar control in expanded mode.
- [x] Add a persistent topmost toggle shared by compact and expanded modes.
- [x] Apply a compact rounded scrollbar style to the app's scrollable sections.

## Stage 0.1 — approved interface specification

### Compact window: Clipboard section

- [x] Keep the compact window fixed-size and draggable; do not add user resizing.
- [x] Header: “Буфер обмена” and small app name on the left; toggle between compact and expanded layouts, plus hide-to-tray on the right.
- [x] Add functional “Все” and “Закреплённые” history tabs and a visible “Очистить” action with confirmation; clear includes pinned entries.
- [x] “Очистить” clears the entire local history only after a confirmation prompt. Warn that pinned entries are also cleared.
- [x] Keep functional filters “Все”, “Текст”, “Изображения”. “Все” displays text and image records; the other filters restrict the list to the chosen content type.
- [x] Show saved history as separate compact cards below the filters.
- [x] Each card shows source and time, a text/image preview, copy/apply-to-Windows-clipboard, individual delete and pin/unpin controls.
- [x] Image previews scale within the card's content area without overflowing or covering controls.
- [x] Copy applies that entry to the local Windows clipboard. Delete removes only that entry. Pinning affects the pinned tab and clear-history confirmation.
- [ ] Keep history local to this Windows installation; do not create shared/cloud history.
- [ ] History count and retention defaults remain undecided; do not invent them.

### Bottom navigation

- [x] Add persistent bottom navigation with exactly three sections: “Буфер”, “Устройства”, “Настройки”.
- [x] The selected section replaces the main content area while retaining the shared application frame.
- [x] Provide the same logical sections in expanded mode with a left-side navigation rail.

### Devices section

- [x] Show two collapsible categories: “Подключённые устройства” and “Доступные устройства” with truthful empty states; discovery and real device cards remain pending.
- [ ] Connected peers appear as compact device cards/tabs showing their device name and a manual “Отправить буфер обмена” action. The action sends the current Windows clipboard to that peer directly from its card, without opening device details.
- [ ] Selecting the device name/card opens its details.
- [ ] Device plugin preferences are stored separately per peer, keyed by stable KDE Connect device ID.
- [ ] Device details contain two plugin sections, each expandable like a spoiler:
  - **Clipboard — text:** main enable checkbox in the plugin header. Expanded options: checkbox for automatically sending clipboard changes from this Windows device; checkbox for allowing password-manager-marked content to be sent.
  - **Clipboard — images:** main enable checkbox in the plugin header. Expanded options: checkbox for automatically sending image clipboard changes; maximum outgoing image size in MiB.
- [ ] Main plugin switch enables/disables that plugin for the selected peer. Automatic-send checkboxes control automatic sending only; they must not disable manual send.
- [ ] Do not add a separate manual-send toggle or invent a special packet. Manual send follows KDE Connect semantics and is per peer.
- [ ] Android plugins remain manually enabled/disabled by the user on Android. The Windows client must not remotely change Android plugin settings.
- [ ] Available devices are discovered but not yet paired; selecting one proceeds through the normal KDE Connect pairing flow.

### Settings section

Only application-wide preferences belong here; per-device plugin preferences do not.

- [x] Application-wide auto-start toggle (current-user Windows Run key).
- [x] Theme selection: automatic (Windows app theme), light, dark.
- [x] Startup window selection: compact mini-window or ordinary window (applied on next launch).
- [x] Backup and restore for settings and local clipboard history, including image files. Restore validates the archive and creates a safety backup before replacing data. Future device identity/certificates and pairing data are intentionally excluded until their storage format exists.
- [x] About information and a working link to the GitHub project.

## Stage 0.2 — local clipboard history

- [x] Implement event-driven Windows clipboard monitoring for Unicode text and images exposed through the Windows/WPF image clipboard format; captured images are normalized to PNG.
- [x] Add the local history record model and JSON metadata storage (content type, source device, timestamp, pinned state).
- [ ] Distinguish local clipboard changes from received peer updates to prevent echo loops and duplicates.
- [x] Implement functional All/Pinned tabs and All/Text/Images filters.
- [x] Implement card preview, copy/apply, pin/unpin, individual delete and confirmed clear-all.
- [x] Add separate image-file storage with streaming writes, MIME validation, the 128 MiB ceiling, SHA-256 metadata and orphan/temp-file cleanup.
- [x] Connect local image capture and preview loading; reject empty and over-limit clipboard image payloads. Network transfer recovery remains part of the later image protocol stage.
- [x] Implement pinned filtering and confirmed clear-all including pinned entries; runtime UX verification on Windows remains pending.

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

- [x] Implement auto-start, theme and startup-window preferences.
- [x] Implement safe backup/restore for settings and local history; device identity remains outside the backup scope until implemented.
- [x] Add About information and the repository link.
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
