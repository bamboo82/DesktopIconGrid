#if DEBUG
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Plugins;

namespace DesktopIconGrid.Services;

/// <summary>
/// For looking at plugins' tiles before the window 插件 exists (plan 56), in a Debug build only, and gone with that window:
/// <c>--plugin-dev &lt;build folder&gt;</c> approves that folder until the program ends, and its tiles stand in the menu 加入特殊圖示 under
/// <see cref="MenuText"/>. The Release program has none of this file (a test looks).
/// </summary>
internal static class PluginDevelopment
{
    public const string Argument = "--plugin-dev";

    public const string MenuText = "（開發）…";

    public static string? Folder { get; private set; }

    /// <summary>Takes the switch and its folder out of the command line, which knows neither.</summary>
    public static string[] Take(string[] args)
    {
        var at = Array.FindIndex(args, arg => arg.Equals(Argument, StringComparison.OrdinalIgnoreCase));
        if (at < 0 || at + 1 >= args.Length)
        {
            return args;
        }

        Folder = System.IO.Path.GetFullPath(args[at + 1]);
        return [.. args[..at], .. args[(at + 2)..]];
    }

    public static void Approve(PluginTrust trust, PluginFolderRules rules)
    {
        if (Folder is null)
        {
            return;
        }

        try
        {
            if (PluginBuildFolder.ManifestOf(Folder) is { } manifest)
            {
                trust.ApproveFolder(Folder, manifest.Id, rules);
                return;
            }

            AppLog.Default.Warning("Plugins", $"{Folder} has no plugin");
        }
        catch (PluginException ex)
        {
            AppLog.Default.Warning("Plugins", $"{Folder} cannot be used: {ex.Message}");
        }
    }
}
#endif
