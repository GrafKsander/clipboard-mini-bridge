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
- The expand control switches between compact and expanded layouts; both layouts share the same sections and navigation state.

### Bottom navigation

- The compact interface has three persistent bottom navigation sections: “Буфер”, “Устройства”, “Настройки”.
- The selected section replaces the main content area while retaining the shared application frame.
- “Буфер” is the default content shown in the compact window.
- Section switching is implemented locally; no network or clipboard backend is implied by the navigation.
- The ordinary window should expose the same logical sections in an expanded layout; navigation and state should not diverge between modes.

### Current compact UI implementation (first interface pass)

- The old header gear/settings shortcut and the top-level “Отправить сейчас” status row have been removed.
- The header contains the app title, a working compact/expanded mode toggle, and the existing hide-to-tray control.
- The persistent bottom navigation switches among Buffer, Devices and Settings sections.
- The Buffer section retains distinct underlined All/Pinned history tabs and separate All/Text/Images filter chips. Both currently change visual selection only; actual filtering awaits local history storage. The scrollable content area fills the available viewport for a centered empty state and is prepared for future history cards.
- A visible “Очистить” button is present but disabled while there are no history records and no history backend. Do not present it as a working action yet.
- Devices now has collapsible “Подключённые устройства” and “Доступные устройства” groups with explicit empty states. Counts remain zero placeholders because discovery is not implemented; no fake peers are shown.
- Settings now has functional controls for current-user Windows auto-start, System/Light/Dark themes, startup window mode, ZIP backup/restore of settings and local clipboard history, and a working GitHub About link.
- Per-device cards/details, discovery, pairing and per-device plugin controls remain unimplemented.
- The empty-history state remains user-facing and contains no development-stage messaging; no fake clipboard entries are generated.
- Fixed dimensions, drag movement, saved position, close-to-tray behaviour and explicit tray Exit are preserved in the code path.

### Clipboard section

- First row: “Все” and “Закреплённые” tabs; a visible “Очистить” action sits on the same row.
- “Очистить” clears the entire local clipboard history only after a confirmation prompt. Warn that pinned entries are included.
- Second row: filters “Все”, “Текст”, “Изображения”. “Все” displays text and image records; the other filters restrict the list to the chosen content type.
- History appears below the filters as separate compact cards.
- Each card shows source device name and time, then a short text preview or image preview.
- Each card has a copy/apply-to-Windows-clipboard button, an individual delete (×) control, and a pin/unpin control in the lower-right corner.
- Image previews must fit within the card's content area, preserving card bounds and not overflowing, covering text, or obscuring controls. Use appropriate scaling/cropping based on image aspect ratio.
- Individual delete removes only that record. Pinning controls inclusion in the Pinned tab.
- History is local to this Windows installation; it is not shared/cloud history.
- Exact history count and retention defaults have not been agreed. Do not invent them.

### Devices section

- Show two collapsible categories: “Подключённые устройства” and “Доступные устройства”.
- Connected peers appear as compact device cards/tabs showing their device name and a manual “Отправить буфер обмена” action. The action sends the current Windows clipboard to that peer directly from its card, without opening device details.
- Selecting the device name/card opens its details.
- Device plugin preferences are stored separately per peer, keyed by stable KDE Connect device ID.
- Device details contain two plugin sections, each expandable like a spoiler:
  - **Clipboard — text:** main enable checkbox in the plugin header. Expanded options: checkbox for automatically sending clipboard changes from this Windows device; checkbox for allowing password-manager-marked content to be sent.
  - **Clipboard — images:** main enable checkbox in the plugin header. Expanded options: checkbox for automatically sending image clipboard changes; maximum outgoing image size in MiB.
- Main plugin switch enables/disables that plugin for the selected peer. Automatic-send checkboxes control automatic sending only; they must not disable the manual send action.
- Do not add a separate manual-send toggle or invent a special packet. Manual send follows KDE Connect semantics and is per peer.
- The outgoing image size preference applies to Windows-to-peer sending, both automatic and manual; the Android receiver still enforces its own protocol limit.
- Password filtering is an outgoing Windows-to-Android concern. Incoming Android content is not filtered by the Windows outgoing-password preference.
- “Available devices” are discovered but not yet paired; selecting one proceeds through the normal KDE Connect pairing flow. Do not display available devices as connected peers.

### Global Settings section

Only application-wide preferences belong here; per-device plugin preferences do not.

- Auto-start toggle.
- Theme: automatic, light, dark.
- Startup window mode: compact mini-window or ordinary window.
- Backup and restore currently cover settings and local clipboard history (metadata plus image files). Device identity/certificates and pairing data are deliberately excluded until that subsystem exists.
- About information and a link to the GitHub project.

## Current implementation status

Repository: `GrafKsander/clipboard-mini-bridge`
Working branch: `main`
Last inspected commit before this UI implementation: `b91dfb83be4e1731f57c1b364c1964b568a31e1b`.

- WPF shell targets `net10.0-windows` and enables Windows Forms only for the native system-tray icon.
- The compact window is the startup window, fixed-size and draggable; its close control hides it to the tray.
- The tray menu can reopen the panel or exit the application. Window position is persisted in `data/settings.json`.
- Settings are stored beside the executable in `data/settings.json`.
- `AppSettings` contains default plugin settings and a dictionary keyed by KDE Connect device ID.
- The shared `MainWindow` hosts all three sections. Global application settings are now functional in that shared UI; the older `SettingsWindow` form remains unused and must not be reopened as a separate settings surface.
- Local Windows clipboard capture and local history UI are implemented in source: a native clipboard-change listener feeds the history store, and the Buffer section renders persisted entries with filters, pin/delete/copy and confirmed clear-all. Windows runtime validation is still pending.
- Discovery, TLS, pairing, packet transport and clipboard synchronization are not implemented.
- Expanded mode uses a left-side navigation rail and the same content sections as compact mode. Switching modes preserves the selected section; the compact mode returns to fixed dimensions.
- The user has verified the Buffer section and window controls on Windows. The current global Settings implementation is source-only until the next Windows build and runtime test; device discovery and pairing remain unimplemented.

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

## Local history storage foundation

Implemented in the current source pass:

- `ClipboardHistoryEntry` models text/image records with a stable GUID, UTC timestamp, optional source device ID/name, pinned state, and type-specific content metadata.
- `ClipboardHistoryStore` persists metadata to `data/history/items.json`, under the same beside-the-executable data directory used by `settings.json`.
- Image bytes are stored separately in `data/history/images/`; JSON contains only a generated image filename, MIME type, byte length and SHA-256 digest. No Base64 image payloads are written to metadata.
- Image writes stream through a temporary file, enforce the verified 128 MiB ceiling before writing beyond it, compute SHA-256, and move the completed file into place only after the stream is fully read. Empty, unsupported-MIME and oversized images are rejected.
- Supported MIME types match the current Android image plugin list: JPEG/JPG, PNG, WebP, GIF, BMP, HEIC/HEIF and AVIF.
- Store operations cover listing, adding text/image records, pin/unpin, individual deletion and clear-all. Metadata replacement is atomic; failed image metadata commits remove the newly written image file.
- Image filenames are generated by the store and validated as GUID-based names before resolving paths. Startup cleanup removes only managed orphan image files and this store's temporary files.
- Image writes and history mutations share a lock, preventing clear/delete cleanup from racing an in-progress image save. If valid JSON contains rejected records, orphan-image cleanup is skipped so potentially recoverable image files are not removed.
- A malformed JSON metadata file is preserved and reported as invalid rather than silently replaced. Missing image files do not cause unrelated history records to be discarded.
- No retention period or maximum record count is applied because neither has been approved.

## Windows clipboard capture and history UI

Implemented in source:

- `ClipboardCaptureService` registers the WPF window with the Windows clipboard listener API (`AddClipboardFormatListener`) and reacts to `WM_CLIPBOARDUPDATE`; it does not poll the clipboard.
- Clipboard reads run on the WPF dispatcher. Unicode text is captured as text; image content exposed by the Windows/WPF image clipboard format is encoded to PNG and stored with MIME `image/png`.
- Images larger than the local 128 MiB ceiling are rejected. The store writes image bytes to a separate file and persists only metadata.
- A SHA-256 fingerprint suppresses repeated clipboard notifications for unchanged content and suppresses the app's own copy-to-clipboard actions from being re-added as new history entries.
- The Buffer UI now loads persisted history on startup and renders separate cards with source/time, text or image preview, copy, delete and pin/unpin actions.
- All/Pinned tabs and All/Text/Images filters now change the actual visible collection. Clear-all prompts for confirmation and explicitly warns that pinned records are included.
- Copying a text record applies the original full text; copying an image record applies the saved image to the Windows clipboard. The self-write fingerprint prevents immediate echo into history.
- The clipboard listener is detached when the application window is actually closed. Hiding to tray leaves the listener active, as expected for background capture.
- The application does not capture the current clipboard merely on startup; it starts recording after subsequent Windows clipboard-change notifications.

This stage is local Windows clipboard history only. It does not yet receive remote KDE Connect packets or distinguish peer-originated updates; those will be integrated with the protocol transport in later stages. No retention period or maximum record count has been introduced.

Source edits have not been compiled or exercised on Windows. The native listener, WPF clipboard formats, preview rendering and clipboard application must be runtime-tested on Windows before being treated as verified behaviour.


## Source verification before implementation

Consult `docs/PROTOCOL.md` for the checked identity, capability, text packet, image packet, payload, LAN and pairing details. Re-check actual sender and receiver source before implementing each stage.

In particular, inspect:
- KDE Connect PC clipboard plugin and configuration for automatic sharing, password-manager clipboard markers, image/file limits and manual send behaviour;
- Android text plugin and `ClipboardListener` for password classification and per-device preference;
- Android image plugin sender and receiver, including MIME, payload transfer, hash, limits and duplicate handling;
- KDE Connect plugin loading/packet dispatch to understand what disabling a plugin means for incoming packets and manual actions;
- Windows clipboard APIs for reliable text/image capture, source tracking and applying received/history items;
- Re-check Windows startup registration and theme integration if those services are modified.

Do not replace password-manager marker detection with heuristic string/password guessing. Match the actual KDE Connect PC implementation.

## Development constraints

- Inspect repository status, branch, remotes and current files before making changes.
- Keep `main` history linear unless repository rules or explicit user approval say otherwise. Avoid unnecessary branches and Actions runs.
- Make the smallest coherent change. Preserve the existing Android fork and its working text/image behaviour.
- Separate source inspection, automated tests, successful compilation and real Windows/Android runtime testing in reports.
- Never claim Windows behaviour is verified based only on a Linux cross-build.
- Ask before destructive operations, publishing releases, changing secrets/permissions or triggering costly workflows.


## First Windows build failure — 2026-12-20

The first `Windows x64 build` workflow run on commit `f8850c795b561ead6bc81830b80d3624af9a9076` completed checkout, .NET 10 setup and restore, then failed during compilation with:

- `ClipboardHistoryStore.cs`: `Stream` was unresolved because `System.IO` was not imported. Added the explicit `using System.IO;` directive.
- `MainWindow.xaml.cs`: `Brush` was ambiguous because Windows Forms and WPF namespaces are both enabled by the project. Added an explicit alias to `System.Windows.Media.Brush` so the navigation brush fields unambiguously use WPF.

The workflow definition itself required no change. These source corrections have been committed; a new Windows build is still required to confirm compilation and reveal any subsequent errors. Do not treat the build as successful until the workflow completes and the artifact is uploaded.


## Follow-up Windows build failure (2026-12-20)

The first rerun used the corrected commit and exposed additional compile-time namespace collisions caused by enabling both WPF and Windows Forms. Explicit aliases now select WPF `Brushes`, `Color`, `ColorConverter`, `MessageBox`, `Clipboard`, and `TextDataFormat`. Navigation alignment enum references are fully qualified to avoid member/type name resolution conflicts. These are source fixes only; a subsequent Windows Actions build is still required to verify compilation.


## Window controls and visual polish (2026-12-20)

- Added a dedicated minimize-to-taskbar button in expanded mode; the compact window does not show this control.
- Added a pin/topmost toggle to the shared header, available in both compact and expanded modes. The selected state is persisted in `data/settings.json` and restored on startup.
- Added a narrow rounded WPF scrollbar template for the application's vertical scroll areas, with hover and drag feedback.
- These changes are source-level only until a fresh Windows build and runtime check. Verify topmost behaviour across both window modes, persistence after restart, minimizing/restoring from the taskbar, and scrollbar dragging/wheel scrolling.


## Global application settings implementation (2026-12-20)

- Connected the auto-start checkbox to the current user's Windows Run registry key. No administrator rights or machine-wide registry changes are used. The UI reads the actual registration state on startup.
- Added theme modes: System reads the Windows AppsUseLightTheme preference when the app starts or the selection changes; Light and Dark apply explicit palettes. Shared WPF brushes are dynamic resources so the existing interface, navigation, cards and scrollbar update together.
- Added startup window preference. It is saved immediately and applied on the next application launch; changing it does not unexpectedly resize the currently open window.
- Added ZIP backup/restore for settings.json and the complete local history directory (metadata and image files). The archive is restricted to known data paths, validates settings/history metadata, rejects duplicate/unsupported paths and enforces a 4 GiB expanded-size ceiling.
- Before restore, the current settings and history are backed up to a separate ZIP beside the executable. Restore replaces only settings and history, leaving unrelated/future data such as device identity untouched.
- Added a working GitHub project link in About.
- Device certificates and pairing identity are not included because the device identity/pairing subsystem has not yet been implemented.
- These are source changes only. Build and Windows runtime checks are required for registry permissions, theme rendering, startup mode, backup creation, restore validation, and rollback behaviour.


## Backup archive safety limits

- Backup and restore are limited to 4 GiB of uncompressed application data so an archive created by this version is always within its own restore limit.
- Individual history image files must be non-empty and no larger than the local 128 MiB image storage limit.
- Restore checks that each image record references an included, correctly named image file before replacing current data.
- ZIP archives contain clipboard contents and may therefore contain sensitive material. Users should store and transfer backup files accordingly.

## Follow-up Windows build failure — auto-start path namespace (2026-12-20)

- The Windows x64 workflow run on commit `2dc05091f041faad934bbb58d577fd97ffde60fb` completed checkout and .NET restore, then failed during C# compilation.
- All four compiler errors were `CS0103` in `AutoStartService.cs`: `Path` was not found at the path normalization and registry-value construction call sites.
- Added an explicit `using System.IO;` import to `AutoStartService.cs`, matching the explicit namespace-import approach already used for other framework types in this WPF project.
- This is a source-level correction only. A new manually triggered Windows x64 workflow run is required to confirm compilation; no Actions run was started as part of this fix.
