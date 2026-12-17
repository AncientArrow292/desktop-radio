# Desktop Radio

Desktop Radio is a Windows tray app for tuning between stations using your Spotify Premium account. Station clocks advance while you listen elsewhere or turn the radio off. Tune back in to hear the current point in the rotation.

[Download the Windows beta and read the setup instructions](https://github.com/AncientArrow292/desktop-radio/releases).

Each listener creates their own Spotify Developer app and signs in with their own Spotify Premium account. Desktop Radio asks for the Client ID from that app and uses Spotify's sign-in page. See the [Windows install and setup guide](packaging/windows/RELEASE-NOTES.md) and the [privacy policy](PRIVACY.txt).

## Build the Windows beta

On Windows with the .NET 8 SDK, run:

```powershell
.\packaging\windows\Build-Installers.ps1 -Version 0.2.0
```

The script builds x64 and x86 installers and writes their SHA-256 checksums.

## Listening modes and spoken audio

- Open **Listening mode** from the tray for vehicle, parked, portable, room, or venue listening. Change the Spotify output in **Spotify settings** to rejoin the station on another device.
- **Venue radio** adds **Mudline FM** to the dial and makes two posters available. Read them to unlock **After Hours** and **Island Relay**.
- Open **Spoken radio and podcasts** to add local recordings for either talk station and play local episodes on demand. Local spoken audio has an independent volume slider.
- Use **Mute music and keep captions** to keep the captions going silently. With **Controller shortcuts** enabled, double-tap D-pad Left to turn the radio off or double-tap Y in Vehicle mode to keep it playing while parked.

## macOS preview

The Mac preview is built for Apple Silicon and Intel by [GitHub Actions](https://github.com/AncientArrow292/desktop-radio/actions/workflows/macos-preview.yml). See the [Mac build and test instructions](packaging/macos/README.md).
