# Clipboard Mini Bridge

A lightweight Windows clipboard client for KDE Connect-compatible Android devices. It provides text and image clipboard synchronization while remaining independent of the full KDE Connect desktop application.

Clipboard Mini Bridge is designed to coexist with KDE Connect for Windows: use this app for clipboard synchronization and keep the other KDE Connect desktop features. If both applications are running, disable the KDE Connect for Windows clipboard plugin to avoid competing clipboard handlers.

## Compatibility

- **Text clipboard:** uses the standard KDE Connect text clipboard protocol and is intended to work with the standard KDE Connect Android client as well as compatible forks.
- **Image clipboard:** uses a separate extension implemented by our [KDE Connect Android Shizuku fork](https://github.com/GrafKsander/kdeconnect-shizuku-fork). Install that Android fork to use image clipboard synchronization with this app. The extension is not supported by the standard KDE Connect Android or Windows desktop clients.
- Android users enable or disable their clipboard plugins manually. This application does not change Android plugin settings remotely.
- Clipboard Mini Bridge is not a replacement for the full KDE Connect desktop application.

## Technology

- C# / .NET 10
- WPF and Windows clipboard APIs
- BouncyCastle.Cryptography for the Android-compatible image payload TLS connection

## Build

Install the .NET 10 SDK on Windows, then run:

```powershell
dotnet build .\src\ClipboardMiniBridge.App\ClipboardMiniBridge.App.csproj
dotnet run --project .\src\ClipboardMiniBridge.App\ClipboardMiniBridge.App.csproj
```

The project targets Windows because WPF and the Windows clipboard APIs are Windows-specific.

## Portable data

The application stores its data beside the executable, under the `data` directory. For example:

```
<data beside executable>\data\settings.json
```

Keep the whole application folder together when moving the portable build. Do not place it in a write-protected directory if it needs to save settings, clipboard history or device identity.

## License

The Clipboard Mini Bridge source code is licensed under the MIT License. See [LICENSE](LICENSE).

Third-party dependencies retain their own licenses. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
