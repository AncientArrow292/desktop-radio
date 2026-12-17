# Desktop Radio for Windows

Desktop Radio is a tray utility for private Spotify listening. Tune into the current point in a station's rotation. Station clocks continue while you listen elsewhere or turn the radio off. This build includes text station tiles.

Each listener sets up their own Spotify Developer app and signs in with their own Spotify Premium account. You will need your developer app's Client ID.

## Install

- Use **win-x64.msi** for 64-bit Windows. Use **win-x86.msi** for 32-bit Windows 10 22H2. Find your system type in **Settings → System → About**.
- Run the installer and open **Desktop Radio** from Start. The icon appears in the Windows notification area, possibly under the hidden-icons arrow.
- Close Desktop Radio through its tray menu before upgrading or uninstalling. Uninstalling removes the app and Start shortcut. Local Spotify settings remain under `%LOCALAPPDATA%\Gta6Radio`.
- These beta installers are unsigned, so Windows may display a publisher warning. Compare the downloaded file's SHA-256 hash with `SHA256SUMS.txt` before installing.

## Connect Spotify

1. Use a Spotify Premium account. Install and sign in to Spotify on the PC. An available Spotify Connect device can also play the radio.
2. The first launch opens **Spotify settings** for profiles that still need to connect. It is also in the Desktop Radio tray menu. In your own Spotify Developer Dashboard, create or open a Web API app and add this exact redirect URI, including the final slash. [Spotify Developer Dashboard](https://developer.spotify.com/dashboard)

   ```text
   http://127.0.0.1:48765/callback/
   ```

3. Paste your app's **Client ID** and choose **Continue to Spotify**. Sign in with your own Premium account and approve the connection in your browser. The radio uses PKCE and requires only the Client ID.
4. Choose **Test connection** to check access and refresh the device list. Use **This computer** for automatic local Spotify startup, or select another Spotify device and choose **Use device**.

**Disconnect Spotify** removes the saved Client ID, tokens, and device selection, clears your listening history, and turns history off. The local policy is available from **Spotify settings**. [Privacy policy](../../PRIVACY.txt)

Use **Ctrl + Shift + Alt + O** for power and **Ctrl + Shift + Alt + R** for the selector. Use **Left / Right** while the selector is open, or **Ctrl + Shift + Alt + Left / Right** to tune with it closed.

The beta package contains no account configuration or credentials. The app stores its Spotify configuration and authorization tokens in the current Windows user's local app data. If **Test connection** reports an access error, check the account's Premium status and access under **Users Management** in your developer app. Spotify applies request quotas to each developer account. [Spotify quota modes](https://developer.spotify.com/documentation/web-api/concepts/quota-modes)

## Radio library

Open **Radio library** from the tray to save up to six preset stations with configurable **Ctrl + Shift + Alt** shortcuts, import or export station lists, or enable a local **Recently heard** list. Add a station by entering one `Artist - Song` per line. Shared JSON files include station names and tracks only. **Recently heard** is off by default and has an **Open in Spotify** action.

The tray reports missing devices, Spotify rate-limit retry times, and temporary service errors. The radio retries HTTP 503 automatically and follows Spotify's retry time when supplied. After an internet drop, it reconnects while the radio is on, starts Spotify in the background if needed, and resumes the station if playback stopped. Turning the radio off cancels recovery. If your developer account's quota runs out, wait and use **Test connection** before tuning again. Exit pauses playback started by the radio.

For portable or parked listening, use **Listening mode** in the tray. **Venue radio** gives you access to **Mudline FM** and two posters that add permanent stations to your dial. Open **Spoken radio and podcasts** to add your local spoken recordings for either talk station or to play an episode on demand. See the desktop controls for music mute, local volume, and controller shortcuts. [Listening controls](../../README.md#listening-modes-and-spoken-audio)

## Build and publish

Run the following on Windows with the .NET 8 SDK. The script installs the pinned WiX CLI into the project's temporary tools folder when needed and writes the two MSIs and their checksums to `artifacts/windows/0.2.0`.

```powershell
.\packaging\windows\Build-Installers.ps1 -Version 0.2.0
```

For a GitHub beta, create a pre-release for the version and attach the two MSIs and `SHA256SUMS.txt`. Use the installation and Spotify setup sections above as the release description. The build script produces the release variant with text tiles and no bundled station artwork or Spotify credentials.

## macOS

The station catalog and selection logic are already shared .NET code. The WPF overlay, notification-area icon, global shortcuts, desktop blur, and Spotify app startup use Windows APIs. A Mac version needs a macOS shell for those features. It should be built and tested on a Mac, then signed with Developer ID and notarized for normal distribution. [WPF platform support](https://learn.microsoft.com/dotnet/desktop/wpf/overview) · [Apple notarization](https://developer.apple.com/documentation/security/notarizing-macos-software-before-distribution)
