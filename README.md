# Clipboard Mini Bridge

A lightweight Windows clipboard client for KDE Connect-compatible Android devices.

> **AI-assisted / vibe-coded project:** developed with the help of AI tools, with architecture, implementation decisions and verification reviewed throughout development.

The project is independent of KDE Connect for Windows. It is intended to handle text and image clipboard synchronization while allowing the full KDE Connect desktop application to continue providing its other features.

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

The application is designed to store its settings under:

```
<data beside executable>\data\settings.json
```

This location is intentional for the planned portable distribution. Keep the whole folder together when moving the application. Do not place the application in a write-protected directory if it needs to save settings.

## Project documentation

- [Protocol compatibility notes](docs/PROTOCOL.md)
- [Implementation roadmap](docs/ROADMAP.md)

## Scope

- Android users enable or disable the Android clipboard plugins themselves.
- The client must never remotely change Android plugin settings.
- The standard KDE Connect text clipboard protocol remains unchanged.
- Image clipboard synchronization is a separate capability implemented by the Android fork.
- This client is not a replacement for the full KDE Connect desktop application.

## Licensing

No license has been selected for this repository yet. No Android-fork source code has been copied into this prototype. Review the applicable KDE Connect licensing and dependency terms before choosing a license or reusing implementation code.
