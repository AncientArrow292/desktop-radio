# Desktop Radio

Desktop Radio is a Windows tray app for tuning between stations using your Spotify Premium account. It starts partway through a song when you tune in and remembers each station's position while the radio is on.

[Download the Windows beta and read the setup instructions](https://github.com/AncientArrow292/desktop-radio/releases).

Each listener creates their own Spotify Developer app and signs in with their own Spotify Premium account. Desktop Radio asks for the Client ID from that app and uses Spotify's sign-in page. See the [Windows install and setup guide](packaging/windows/RELEASE-NOTES.md) and the [privacy policy](PRIVACY.txt).

## Build the Windows beta

On Windows with the .NET 8 SDK, run:

```powershell
.\packaging\windows\Build-Installers.ps1 -Version 0.1.5
```

The script builds x64 and x86 installers and writes their SHA-256 checksums.

## macOS preview

The Mac preview is built for Apple Silicon and Intel by [GitHub Actions](https://github.com/AncientArrow292/desktop-radio/actions/workflows/macos-preview.yml). See the [Mac build and test instructions](packaging/macos/README.md).
