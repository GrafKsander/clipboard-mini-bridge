# Clipboard Mini Bridge

A lightweight Windows clipboard client for KDE Connect-compatible Android devices.

The project is independent of KDE Connect for Windows. It is intended to handle text and image clipboard synchronization while allowing the full KDE Connect desktop application to continue providing its other features.

## Current status

**Early UI and settings prototype.** The current application is only a WPF shell:

- editable device display name (limited to 32 characters using the Android-side filtering rules);
- expandable text and image plugin sections with independent enable switches;
- text options for automatic sharing and password-manager-marked clipboard content;
- image option for automatic sharing and an outgoing image size limit (1–128 MiB, default 50 MiB);
- default plugin settings plus a settings map keyed by KDE Connect device ID, ready for the device list;
- portable settings stored in a `data` directory beside the executable.

The displayed plugin controls currently save local preferences only. They do not start or stop network or clipboard synchronization. Until device discovery and pairing exist, the window edits the default settings profile; paired devices will have independent settings.

KDE Connect discovery, TLS, pairing, packet transport and clipboard synchronization are **not implemented yet**. Manual clipboard sending is not implemented in this prototype; when added, it will follow KDE Connect's manual-send behavior rather than being controlled by the automatic-sharing options.

## Compatibility references

The text plugin defaults and manual-send separation were checked against the KDE Connect PC fork's `clipboardplugin.cpp` and `kdeconnect_clipboard_config.qml`. The Android fork's image plugin currently accepts image payloads up to 128 MiB and enables the plugin by default. The Mini Client's outgoing image limit is therefore capped at 128 MiB.

## Technology

- C# / .NET 10
- WPF
- No third-party NuGet packages in the initial prototype

## Build

Install the .NET 10 SDK on Windows, then run:

```powershell
dotnet build .\src\ClipboardMiniBridge.App\ClipboardMiniBridge.App.csproj
dotnet run --project .\src\ClipboardMiniBridge.App\ClipboardMiniBridge.App.csproj
```

The project targets Windows because WPF and the Windows clipboard APIs are Windows-specific.

## Portable data

The prototype stores settings under:

```
<data beside executable>\data\settings.json
```

This location is intentional for the planned portable distribution. Keep the whole folder together when moving the application. Do not place the application in a write-protected directory if it needs to save settings.

## Protocol notes

See [docs/PROTOCOL.md](docs/PROTOCOL.md) for source-verified compatibility details and [docs/ROADMAP.md](docs/ROADMAP.md) for implementation stages.

## Scope

- Android users enable or disable the Android clipboard plugins themselves.
- The client must never remotely change Android plugin settings.
- The standard KDE Connect text clipboard protocol remains unchanged.
- Image clipboard synchronization is a separate capability implemented by the Android fork.
- This client is not a replacement for the full KDE Connect desktop application.

## Licensing

No license has been selected for this repository yet. No Android-fork source code has been copied into this prototype. Review the applicable KDE Connect licensing and dependency terms before choosing a license or reusing implementation code.
