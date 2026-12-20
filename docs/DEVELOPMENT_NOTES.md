# Development notes (internal)

This file keeps implementation context out of the public README. Update it when project decisions or verified source behaviour change.

Last updated: 2026-12-20

## Product boundaries

- This is a separate, lightweight Windows clipboard client. It is not a replacement for KDE Connect for Windows.
- It should coexist with KDE Connect PC. Users can disable KDE Connect PC's clipboard plugin while leaving its other plugins enabled.
- Android and Windows communicate using KDE Connect discovery, identity, pairing, security and packet formats. Do not invent a parallel protocol.
- The Android text clipboard plugin remains the standard KDE Connect plugin and must stay compatible with ordinary KDE Connect Android.
- Image clipboard is a separate extension implemented in the user's Android fork.
- No relay dependency in the first release. Relay remains an optional future fallback.
- Do not remotely enable, disable or modify Android plugin settings.

## Approved UI specification (2026-12-20)

This specification supersedes the earlier prototype arrangement in which a gear button opened the original settings form. The gear/settings shortcut in the compact clipboard header is not part of the approved design. Plugin settings must not be placed in global application Settings.

### Compact window and header

- The compact window is the primary clipboard interface.
- Fixed dimensions: the user cannot resize it.
- It remains draggable; preserve and restore its last position.
- Header left: “Буфер обмена” with the application name in smaller text below.
- Header right: a control to open/switch to the ordinary (expanded) application window, and a close control that hides the app to the system tray.
- Closing the compact window must not terminate the process. The tray provides reopen and explicit Exit.
- The expand control is not a settings shortcut.

### Bottom navigation

- The compact interface has three persistent bottom navigation sections: “Буфер”, “Устройства”, “Настройки”.
- The selected section replaces the main content area while retaining the shared application frame.
- “Буфер” is the default content shown in the compact window.
- The ordinary window should expose the same logical sections in an expanded layout; navigation and state should not diverge between modes.

### Clipboard section

- First row: “Все” and “Закреплённые” tabs; a visible “Очистить” button sits on the same row.
- “Очистить” clears the entire local clipboard history only after a confirmation prompt. Warn that pinned entries are included.
- Second row: filters “Все”, “Текст”, “Изображения”. “Все” displays text and image records; the other filters restrict the list to the chosen content type.
- History appears below the filters as separate compact cards.
- Each card shows source device name and time, then a short text preview or image preview.
- Each card has a copy/apply-to-Windows-clipboard button, an individual delete (×) control, and a pin/unpin control in the lower-right corner.
- Image previews must fit within the card's content area, preserving card bounds and not overflowing, covering text, or obscuring controls. Use appropriate scaling/cropping based on image aspect ratio.
- Individual delete removes only that record. Pinning controls inclusion in the Pinned tab.
- History is local to this Windows installation; it is not shared/cloud history.
- Exact history count and retention defaults have not been agreed. Do not invent them.
- The previous three-dot overflow menu is replaced by the visible “Очистить” button.

### Devices section

- Show two collapsible categories: “Подключённые устройства” and “Доступные устройства”.
- Connected peers appear as compact device cards/tabs showing their device name and a manual “Отправить буфер обмена” action. The action sends the current Windows clipboard to that peer directly from its card, without opening device details.
- Selecting the device name/card opens its details.
- Device plugin preferences are stored separately per peer, keyed by stable KDE Connect device ID.
- Device details contain two plugin sections, each expandable like a spoiler:
  - **Clipboard — text:** main enable checkbox in the plugin header. Expanded options: checkbox for automatically sending clipboard changes from this Windows device; checkbox for allowing password-manager-marked clipboard content to be sent.
  - **Clipboard — images:** main enable checkbox in the plugin header. Expanded options: checkbox for automatically sending image clipboard changes; maximum outgoing image size in MiB.
- Main plugin switch enables/disables that plugin for the selected peer. Automatic-send checkboxes control automatic sending only; they must not disable the manual send action.
- Do not add a separate manual-send toggle or invent a special packet. Manual send follows KDE Connect semantics and is per peer.
- The outgoing image size preference applies to Windows-to-peer sending, both automatic and manual; the Android receiver still enforces its own protocol limit.
- Password filtering is an outgoing Windows-to-Android concern. Incoming Android content is not filtered by the Windows outgoing-password preference.
- “Available devices” are discovered but not yet paired; selecting one proceeds through the normal KDE Connect pairing flow. Do not display available devices as connected.

### Global Settings section

Only application-wide preferences belong here; per-device plugin preferences do not.

- Auto-start toggle.
- Theme: automatic, light, dark.
- Startup window mode: compact mini-window or ordinary window.
- Backup and restore. Define backup scope and safe restore behaviour before implementation; consider settings, history, device identity/certificates and pairing data so restoring does not accidentally overwrite or detach identity.
- About information and a link to the GitHub project.

## Current implementation status

Repository: `GrafKsander/clipboard-mini-bridge`
Working branch: `main`
Last inspected branch head before these documentation commits: `acf55c37c6ffbc90f57234c741a516a5f2b49da9`.

- WPF shell targets `net10.0-windows` and enables Windows Forms only for the native system-tray icon.
- The compact clipboard window is the startup window; it is draggable, fixed-size, and its close button hides it to the tray.
- The tray menu can reopen the panel or exit the application. Window position is persisted in `data/settings.json`.
- Settings are stored beside the executable in `data/settings.json`.
- `AppSettings` contains default plugin settings and a dictionary keyed by KDE Connect device ID.
- `SettingsWindow.xaml` / `SettingsWindow.xaml.cs` currently retain the earlier form with device name and default plugin preferences. This is prototype code and must be reorganized to match the approved sections: device name in global Settings; plugin preferences only inside each selected device's details. Do not simply keep the old form behind a header gear button.
- `MainWindow.xaml` / `MainWindow.xaml.cs` currently implement only the compact clipboard shell, not the approved three-section navigation or the complete card layout. The previous footer status strip is not the required bottom navigation.
- The current compact header still has a settings gear where the expand-to-ordinary-window control belongs.
- The current overflow action is an informational placeholder; replace it with the visible confirmed “Очистить” action when local history exists.
- The controls currently save local preferences only. They are not connected to network or clipboard event handlers.
- Local clipboard capture/history storage and history item actions are not implemented; the current panel shows an empty-state explanation rather than fabricated entries.
- Discovery, TLS, pairing, packet transport and clipboard synchronization are not implemented.
- The original settings-form baseline was successfully published for Windows x64 by Actions at commit `cef225be77a416c747180bc82ac2684fb53b8d1f`.
- Compact-window/tray changes were committed after that build and have not yet been compiled or launched on Windows. Do not treat the earlier build as validation of the current UI.
- The approved UI specification has now been recorded in `docs/ROADMAP.md` and this file. Documentation updates do not mean the UI implementation is complete.

## Defaults and limits

Current prototype defaults:
- text plugin enabled;
- text automatic sharing enabled;
- sending password-manager-marked content allowed;
- image plugin enabled;
- image automatic sharing enabled;
- outgoing image limit 50 MiB.

The prototype image size field accepts 1–128 MiB. The 128 MiB ceiling comes from the current Android image plugin receiver limit. Re-check Android source if that limit changes.

These are current prototype defaults, not immutable protocol requirements. Keep defaults aligned with the relevant KDE Connect PC/Android source behaviour and user decisions.

## Source verification before implementation

Consult `docs/PROTOCOL.md` for the checked identity, capability, text packet, image packet, payload, LAN and pairing details. Re-check actual sender and receiver source before implementing each stage.

In particular, inspect:
- KDE Connect PC clipboard plugin and configuration for automatic sharing, password-manager clipboard markers, image/file limits and manual send behaviour;
- Android text plugin and `ClipboardListener` for password classification and per-device preference;
- Android image plugin sender and receiver, including MIME, payload transfer, hash, limits and duplicate handling;
- KDE Connect plugin loading/packet dispatch to understand what disabling a plugin means for incoming packets and manual actions;
- Windows clipboard APIs for reliable text/image capture, source tracking and applying received/history items;
- Windows startup registration and theme integration before implementing the global settings.

Do not replace password-manager marker detection with heuristic string/password guessing. Match the actual KDE Connect PC implementation.

## Development constraints

- Inspect repository status, branch, remotes and current files before making changes.
- Keep `main` history linear unless repository rules or explicit user approval say otherwise. Avoid unnecessary branches and Actions runs.
- Make the smallest coherent change. Preserve the existing Android fork and its working text/image behaviour.
- Separate source inspection, automated tests, successful compilation and real Windows/Android runtime testing in reports.
- Never claim Windows behaviour is verified based only on a Linux cross-build.
- Ask before destructive operations, publishing releases, changing secrets/permissions or triggering costly workflows.
