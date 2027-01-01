using System.ComponentModel;
using System.Diagnostics;

namespace DesktopIconGrid.Core.Launching;

/// <summary>Starts processes through the shell and maps the usual failures to a <see cref="LaunchResult"/>.</summary>
public static class ProcessLauncher
{
    private const int ErrorCancelled = 1223;

    private static readonly Lock Direct = new();

    /// <summary>
    /// <see cref="Process.Start(ProcessStartInfo)"/>, through which every program of the bar's goes. One started without the shell inherits
    /// what can be inherited at that moment, so none is started while <see cref="Alone"/> has something that one program only is to get.
    /// </summary>
    public static Process? StartNow(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        if (startInfo.UseShellExecute)
        {
            return Process.Start(startInfo); // inherits nothing, and may stand at Windows' question for a long time
        }

        lock (Direct)
        {
            return Process.Start(startInfo);
        }
    }

    /// <summary>Does this while no program is started by <see cref="StartNow"/> without the shell.</summary>
    public static T Alone<T>(Func<T> does)
    {
        ArgumentNullException.ThrowIfNull(does);
        lock (Direct)
        {
            return does();
        }
    }

    public static LaunchResult Start(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        try
        {
            var process = StartNow(startInfo);
            return process is null ? LaunchResult.Started : LaunchResult.Started with { Process = process };
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return LaunchResult.Cancelled;
        }
        catch (Exception ex) when (ex is Win32Exception
                                   or InvalidOperationException
                                   or FileNotFoundException
                                   or DirectoryNotFoundException
                                   or PlatformNotSupportedException)
        {
            return LaunchResult.Failure(ex.Message);
        }
    }
}
