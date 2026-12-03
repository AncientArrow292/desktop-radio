using System.Diagnostics;

namespace GtaRadio.Playback;

internal static partial class SpotifyApiPlayback
{
    private static readonly Lazy<string?> ComputerName = new(ReadComputerName);

    private static partial string GetSettingsDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "Application Support", "Desktop Radio");

    private static partial string GetDisplayName() => "Desktop Radio";

    private static partial bool MatchesDesktopName(string? deviceName) =>
        deviceName is not null && (
            string.Equals(deviceName, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(deviceName, ComputerName.Value, StringComparison.OrdinalIgnoreCase));

    private static string? ReadComputerName()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return null;
        }

        try
        {
            using var query = Process.Start(new ProcessStartInfo("/usr/sbin/scutil")
            {
                ArgumentList = { "--get", "ComputerName" },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            return query?.StandardOutput.ReadToEnd().Trim();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}

internal static class SpotifyDesktopStartup
{
    public static bool TryStartIfClosed() => !IsRunning() && StartMinimized();

    public static bool IsRunning()
    {
        var processes = Process.GetProcessesByName("Spotify");
        foreach (var process in processes)
        {
            process.Dispose();
        }
        return processes.Length > 0;
    }

    public static bool StartMinimized()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return false;
        }

        using var process = Process.Start(new ProcessStartInfo("/usr/bin/open")
        {
            ArgumentList = { "-g", "-a", "Spotify" }
        });
        return process is not null;
    }

    // macOS opens Spotify in the background via open -g.
    public static bool TryHideMinimizedWindow() => false;
}
