# Desktop Radio macOS preview

The macOS version reuses the Windows station catalog, selection state, and Spotify playback API. It has a menu-bar icon, a five-station selector, Spotify sign-in, radio power, random mid-song starts, and in-session station bookmarks. After tuning in, it plays the station in list order and wraps to the first song. Tuning from the menu works with the selector closed. The left and right arrow keys tune while the selector has focus, and Escape hides it.

## Package the preview

From the project root, use Python 3 and the .NET 8 SDK.

```sh
python packaging/macos/build.py osx-arm64
python packaging/macos/build.py osx-x64
```

The archives appear in `artifacts/macos/0.2.1`. Choose a fresh `--output` folder to rebuild the same version. The packages include the .NET runtime. On macOS the build also applies and validates a local ad hoc signature. A build produced on Windows skips that macOS signing step.

The [macOS preview workflow](../../.github/workflows/macos-preview.yml) builds both architectures and attaches their ZIP files to a GitHub Actions run. The workflow needs the build sources on its default branch, including `src/GtaRadio.Core`, `src/GtaRadio.Mac`, `src/Shared`, and `packaging/macos`. It can be run manually from the Actions tab. It uses ad hoc signatures and requires no Apple credentials.

## Verify on a Mac

1. Build on the Mac or download the matching architecture from the GitHub Actions run. For regular distribution, sign with a Developer ID Application certificate and notarize the packaged app.
2. Open the app and check that the menu-bar icon stays available after closing the selector. Use it to reopen the selector and tune in both directions.
3. Use **Connect Spotify** in the menu. Register the loopback URI below in your Spotify developer app. Use an authorized Spotify Premium account and sign in to the Spotify desktop app at least once.

   ```text
   http://127.0.0.1:48765/callback/
   ```

4. Turn on the radio, switch stations, then return to the first station to check the remembered track position. Check song and artist text when the next track starts. Let a short station wrap back to its first song. Turn the radio off and confirm Spotify stopped. Repeat with Spotify closed to check background startup.

Global shortcuts and live desktop blur are pending. macOS launch, menu-bar behavior, Spotify sign-in, and playback still need verification on a Mac.
