using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace GtaRadio.Playback;

internal static class SpotifyDesktopStartup
{
    private const int HideWindow = 0;
    private const int RestoreWindow = 9;
    private static IntPtr _hiddenWindow;

    private static string Executable => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Spotify", "Spotify.exe");

    public static bool TryStartIfClosed()
    {
        if (!File.Exists(Executable) || IsRunning())
        {
            return false;
        }

        StartMinimized();
        return true;
    }

    public static bool IsRunning() => AnySpotifyProcess(_ => true);

    public static bool TryHideMinimizedWindow()
    {
        return AnySpotifyProcess(process =>
        {
            var window = process.MainWindowHandle;
            if (window == IntPtr.Zero || !IsIconic(window) || !ShowWindowAsync(window, HideWindow))
            {
                return false;
            }

            Interlocked.Exchange(ref _hiddenWindow, window);
            return true;
        });
    }

    public static bool TryRestoreHiddenWindow()
    {
        var window = Interlocked.Exchange(ref _hiddenWindow, IntPtr.Zero);
        return window != IntPtr.Zero
            && GetWindowThreadProcessId(window, out var processId) != 0
            && AnySpotifyProcess(process => process.Id == processId)
            && ShowWindowAsync(window, RestoreWindow);
    }

    private static bool AnySpotifyProcess(Func<Process, bool> matches)
    {
        using var currentProcess = Process.GetCurrentProcess();
        var processes = Process.GetProcessesByName("Spotify");
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (process.SessionId == currentProcess.SessionId && !process.HasExited && matches(process))
                    {
                        return true;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    // Spotify may have exited while we were reading the process.
                }
            }

            return false;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    public static void StartMinimized()
    {
        var executable = Executable;
        if (!File.Exists(executable))
        {
            throw new InvalidOperationException("Automatic startup needs the Spotify desktop install. Open Spotify once to use this radio.");
        }

        try
        {
            // These are the switches Spotify uses for its own minimized Windows startup.
            using var started = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                Arguments = "--autostart --minimized",
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("Spotify could not start in the background. Open Spotify once and try again.", ex);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
