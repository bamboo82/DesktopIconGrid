using System.Runtime.CompilerServices;
using DesktopIconGrid.Core.Plugins.Hosting;

namespace DesktopIconGrid;

/// <summary>
/// The program's start (plan 56). The exe is also the host of a plugin when the bar starts it so, which is looked for first: before
/// anything of WPF or of the bar. Each way is a method of its own, so that compiling this one loads neither's assemblies.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args) => args is [PluginHostMain.Argument, ..] ? Host(args[1..]) : Bar();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Host(string[] args) => PluginHost.HostMode.Run(args);

    /// <summary>What WPF would generate.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Bar()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
