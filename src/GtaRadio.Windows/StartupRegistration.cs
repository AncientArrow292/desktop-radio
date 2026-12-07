using Microsoft.Win32;
using System.Diagnostics;
using System.IO;

namespace GtaRadio.Windows;

internal static class StartupRegistration
{
    private const string RunKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
    private const string ValueName = "GtaRadioWindows";

    public static void TryEnableForPublishedBuild()
    {
        using var currentProcess = Process.GetCurrentProcess();
        var processPath = currentProcess.MainModule?.FileName;
        if (string.IsNullOrWhiteSpace(processPath) ||
            !processPath!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            // Do not register dotnet.exe when running from the development host.
            return;
        }

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            key?.SetValue(ValueName, $"\"{processPath}\"");
        }
        catch (UnauthorizedAccessException)
        {
            // Startup is a convenience; the app remains usable from the tray.
        }
        catch (IOException)
        {
            // Registry availability must not prevent the tray app from starting.
        }
    }
}

