using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace GtaRadio.Windows;

internal static class RadioRestart
{
    private const string ProcessName = "GtaRadio.Windows";
    internal const string RestartMutexName = "GtaRadio.Windows.Restart";
    private const int GracefulExitWaitMs = 10000;
    private const int ForcedExitWaitMs = 5000;

    internal static string ExitSignalName(int processId) => $"GtaRadio.Windows.Exit.{processId}";

    internal static Task ClosePreviousInstancesAsync() => Task.Run(ClosePreviousInstances);

    private static void ClosePreviousInstances()
    {
        using var current = Process.GetCurrentProcess();
        var candidates = Process.GetProcessesByName(ProcessName);
        try
        {
            foreach (var candidate in candidates)
            {
                if (candidate.Id != current.Id && IsRadioInstance(candidate, current.SessionId))
                {
                    CloseInstance(candidate);
                }
            }
        }
        finally
        {
            foreach (var candidate in candidates)
            {
                candidate.Dispose();
            }
        }
    }

    private static bool IsRadioInstance(Process process, int sessionId)
    {
        try
        {
            if (process.HasExited || process.SessionId != sessionId)
            {
                return false;
            }
            var path = process.MainModule?.FileName;
            return path is not null && AssemblyName.GetAssemblyName(path).Name == ProcessName;
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static void CloseInstance(Process process)
    {
        if (EventWaitHandle.TryOpenExisting(ExitSignalName(process.Id), out var exit))
        {
            using (exit)
            {
                exit.Set();
            }
            if (process.WaitForExit(GracefulExitWaitMs))
            {
                return;
            }
        }

        // Older builds have no exit signal. Only terminate a verified radio process in this session.
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
            return;
        }
        if (!process.WaitForExit(ForcedExitWaitMs))
        {
            throw new InvalidOperationException($"A previous {App.DisplayName} instance is still running.");
        }
    }
}
