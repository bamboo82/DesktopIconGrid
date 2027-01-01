using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace PluginSpike;

/// <summary>
/// The start the real program would get: one <c>Main</c> of our own that looks for the host mode before anything of WPF or of
/// the bar. Each way is a method of its own, so that compiling this one loads none of their assemblies.
/// </summary>
internal static class Program
{
    public const string HostArgument = "--plugin-host";

    [STAThread]
    private static int Main(string[] args)
    {
        var began = Stopwatch.GetTimestamp();
        return args is [HostArgument, ..] ? Host(args[1..], began)
            : args is ["--sleep"] ? Sleep()
            : args is ["--hold", ..] ? Hold(args[1..])
            : args is ["--check", ..] ? RunCheck(args[1..])
            : Window();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Host(string[] args, long began) => HostMain.Run(args, began);

    /// <summary>A program a plugin started.</summary>
    private static int Sleep()
    {
        Thread.Sleep(TimeSpan.FromMinutes(2));
        return 0;
    }

    /// <summary>A bar with hosts, for the check to kill.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Hold(string[] args) => Check.Hold(args);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunCheck(string[] args)
    {
        // A window program has no console of its own: the one it was started from, when its output goes nowhere else.
        if (!Console.IsOutputRedirected && Native.AttachConsole(-1))
        {
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
        }

        return new Check(Console.WriteLine).Run(args);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Window() => CheckWindow.Show();
}
