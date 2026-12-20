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

## UI decisions

- Device list and plugin settings are per paired device.
- Text and image plugins each have a main enable switch in the plugin header, aligned to the right.
- Each plugin section expands to show its own settings.
- Text settings:
  - automatically send clipboard changes from this Windows device;
  - allow sending password-manager-marked clipboard content.
- Image settings:
  - automatically send image clipboard changes from this Windows device;
  - maximum outgoing image size in MiB.
- The plugin main switch controls whether that plugin is active for the selected peer. The automatic-sharing switch only controls automatic sending; it must not disable manual sending.
- Do not add a separate manual-send toggle. Manual sending should follow the original KDE Connect PC/Android user-facing behaviour.
- The manual action is a per-device action that sends the current clipboard content to the selected peer. Verify exact enabled-plugin lifecycle and action availability in source before implementation; do not invent a special protocol or remotely change Android settings.
- Password filtering is an outgoing Windows-to-Android concern. Incoming Android content is not filtered by the Windows password setting.
- Image size limit applies to outgoing images, both automatic and manual, not incoming images. Enforce the Android receiver's protocol limit as well.
- Current UI prototype edits the default settings profile because device discovery/pairing is not implemented. Once devices exist, use stable KDE Connect device IDs as settings keys.

## Mini-window UX decisions (2026-12-20)

- The compact clipboard panel is the primary window shown at startup.
- The mini-window has no minimize button. Its close (×) action hides it to the system tray; the process remains running.
- The tray menu provides reopening the clipboard panel and an explicit Exit action. Only Exit terminates the app.
- The mini-window can be dragged by its header. Its last position is stored in the portable settings file and restored on the next launch.
- The mini-window shows the agreed local-history navigation: “Все” / “Закреплённые”, then “Все” / “Текст” / “Изображения”.
- The overflow menu is reserved for “Очистить буфер обмена”; clearing must require confirmation and warn that the whole local history, including pinned entries, will be affected.
- Incoming items are to be stored in local history; clicking an entry applies it to the Windows clipboard. Manual sending of the current clipboard is a separate per-device action. No “Принять буфер” button.
- Exact history count and retention defaults have not yet been agreed. Do not invent them.
- The settings gear opens the existing settings form as a separate window; device name and plugin defaults are not part of the compact clipboard panel.

## Current repository implementation

Repository: `GrafKsander/clipboard-mini-bridge`
Working branch: `main`

- WPF shell targets `net10.0-windows` and enables Windows Forms only for the native system-tray icon.
- The compact clipboard window is now the startup window; it is draggable, has no minimize control, and its close button hides it to the tray.
- The tray menu can reopen the panel or exit the application. Window position is persisted in `data/settings.json`.
- Settings are stored beside the executable in `data/settings.json`.
- `AppSettings` contains default plugin settings and a dictionary keyed by KDE Connect device ID.
- `SettingsWindow.xaml` / `SettingsWindow.xaml.cs` retain the previous device-name and plugin-default settings form.
- `MainWindow.xaml` / `MainWindow.xaml.cs` implement the compact clipboard panel shell and window-position persistence.
- The controls currently save local preferences only. They are not connected to network or clipboard event handlers.
- Local clipboard capture/history storage and history item actions are not implemented yet; the current mini-window intentionally shows an empty-state explanation rather than fabricated entries.
- Discovery, TLS, pairing, packet transport and clipboard synchronization are not implemented.
- The original settings-form baseline was successfully published for Windows x64 by Actions at commit `cef225be77a416c747180bc82ac2684fb53b8d1f`.
- The compact-window/tray changes were committed after that build and have not yet been compiled or launched on Windows. Do not treat the earlier build as validation of the new UI.

## Defaults and limits

Current prototype defaults:
- text plugin enabled;
- text automatic sharing enabled;
- sending password-manager-marked content allowed;
- image plugin enabled;
- image automatic sharing enabled;
- outgoing image limit 50 MiB.

The image size field accepts 1–128 MiB. The 128 MiB ceiling comes from the current Android image plugin receiver limit. Re-check Android source if that limit changes.

These are current prototype defaults, not immutable protocol requirements. Keep defaults aligned with the relevant KDE Connect PC/Android source behaviour and user decisions.

## Source verification before implementation

Consult `docs/PROTOCOL.md` for the checked identity, capability, text packet, image packet, payload, LAN and pairing details. Re-check actual sender and receiver source before implementing each stage.

In particular, inspect:
- KDE Connect PC clipboard plugin and configuration for automatic sharing, password-manager clipboard markers, image/file limits and manual send behaviour;
- Android text plugin and `ClipboardListener` for password classification and per-device preference;
- Android image plugin sender and receiver, including MIME, payload transfer, hash, limits and duplicate handling;
- KDE Connect plugin loading/packet dispatch to understand what disabling a plugin means for incoming packets and manual actions.

Do not replace password-manager marker detection with heuristic string/password guessing. Match the actual KDE Connect PC implementation.

## Development constraints

- Inspect repository status, branch, remotes and current files before making changes.
- Keep `main` history linear unless repository rules or explicit user approval say otherwise. Avoid unnecessary branches and Actions runs.
- Make the smallest coherent change. Preserve the existing Android fork and its working text/image behaviour.
- Separate source inspection, automated tests, successful compilation and real Windows/Android runtime testing in reports.
- Never claim Windows behaviour is verified based only on a Linux cross-build.
- Ask before destructive operations, publishing releases, changing secrets/permissions or triggering costly workflows.
