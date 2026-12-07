using System.IO;

namespace GtaRadio.Playback;

internal static partial class SpotifyApiPlayback
{
    private static partial string GetSettingsDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gta6Radio");

    private static partial string GetDisplayName() => Windows.App.DisplayName;
    private static partial bool MatchesDesktopName(string? deviceName) =>
        string.Equals(deviceName, Environment.MachineName, StringComparison.OrdinalIgnoreCase);

}
