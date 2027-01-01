using DesktopIconGrid.Core.SpecialIcons;

namespace DesktopIconGrid.Core.Plugins;

/// <summary>
/// What a plugin may have the bar open, as a double click in Explorer would: a page, or a file or folder by its full path. Nothing with
/// an argument, no other scheme and no device. Whether the file is there is asked where it is opened.
/// </summary>
public static class PluginOpenTarget
{
    public const int MaxLength = 2048;

    /// <summary>The target as it is opened and logged, or <see langword="null"/> when it is none.</summary>
    public static string? Of(string? target)
    {
        if (target is not { Length: > 0 and <= MaxLength } || !ShowableText.Is(target))
        {
            return null;
        }

        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.TryCreate(target, UriKind.Absolute, out var page) && page.Host.Length > 0 ? page.AbsoluteUri : null;
        }

        if (!Path.IsPathFullyQualified(target) || IsDevice(target))
        {
            return null;
        }

        var path = Path.GetFullPath(target);
        return IsDevice(path) || (OperatingSystem.IsWindows() && path.LastIndexOf(':') > 1) ? null : path; // no "NUL", and no stream beside a file
    }

    public static bool IsPage(string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !Path.IsPathFullyQualified(target);
    }

    private static bool IsDevice(string path) => path.Replace('/', '\\') is var text && (text.StartsWith(@"\\?\", StringComparison.Ordinal) || text.StartsWith(@"\\.\", StringComparison.Ordinal) || text.StartsWith(@"\??\", StringComparison.Ordinal));
}
