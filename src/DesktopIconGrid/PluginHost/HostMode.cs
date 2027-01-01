using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using DesktopIconGrid.Core.Plugins.Hosting;

namespace DesktopIconGrid.PluginHost;

/// <summary>
/// The exe as a plugin's host: two inherited pipes and <see cref="PluginHostMain"/>. This file names nothing of WPF and nothing of the
/// bar: no App, no log, no data location, no device, no command line of the bar's. Wrong arguments end with an exit code and no window.
/// </summary>
internal static class HostMode
{
    private const uint NoErrorBoxes = 0x8003; // SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX

    /// <param name="args">The handle of the pipe to read and of the one to write, and nothing else.</param>
    public static int Run(string[] args)
    {
        if (args.Length != 2)
        {
            return PluginHostMain.WrongArguments;
        }

        _ = SetErrorMode(NoErrorBoxes); // a plugin that crashes shows no window of Windows' own
        AnonymousPipeClientStream input;
        AnonymousPipeClientStream output;
        try
        {
            input = new AnonymousPipeClientStream(PipeDirection.In, args[0]);
            output = new AnonymousPipeClientStream(PipeDirection.Out, args[1]);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return PluginHostMain.WrongArguments;
        }

        var code = PluginHostMain.Run(input, output, FrameworkNames());
        Environment.Exit(code); // also with a thread of the plugin's still running
        return code;
    }

    /// <summary>The framework's assemblies as the compiler saw them (the project file writes the list): everything else in this exe is the bar's.</summary>
    private static HashSet<string> FrameworkNames()
    {
        using var reader = new StreamReader(typeof(HostMode).Assembly.GetManifestResourceStream("framework.txt")!);
        return [.. reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }

    [DllImport("kernel32")]
    private static extern uint SetErrorMode(uint mode);
}
