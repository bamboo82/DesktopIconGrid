using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Storage;

namespace DesktopIconGrid.Core.Plugins;

/// <summary>The paths inside a package, with <c>/</c> between the parts.</summary>
internal static class PluginPaths
{
    public const int MaxLength = 150;

    private static readonly System.Buffers.SearchValues<char> Refused = System.Buffers.SearchValues.Create("\\:*?\"<>|");

    /// <summary>
    /// Whether <paramref name="path"/> names a file below its folder the same way on every PC: no step up, no root, no drive or
    /// stream, no device, nothing Windows would drop from a name, and nothing the list in the approval window could not show.
    /// </summary>
    public static bool IsPlain(string path) =>
        path.Length is > 0 and <= MaxLength
        && path.AsSpan().IndexOfAny(Refused) < 0
        && ShowableText.Is(path)
        && !path.EnumerateRunes().Any(rune => rune.Value is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF)) // two names that look alike
        && path.Split('/').All(part => part.Length > 0 && part[0] != ' ' && part[^1] is not (' ' or '.') && !FileNames.IsDeviceName(part));

    /// <summary>
    /// Whether the paths can lie in one folder on Windows: no two the same whatever their capitals, and none that is a file and a
    /// folder at once. The first that cannot is given.
    /// </summary>
    public static string? FirstClash(IEnumerable<string> paths)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (!files.Add(path) || folders.Contains(path))
            {
                return path;
            }

            for (var end = path.LastIndexOf('/'); end > 0; end = path.LastIndexOf('/', end - 1))
            {
                if (files.Contains(path[..end]))
                {
                    return path;
                }

                folders.Add(path[..end]);
            }
        }

        return null;
    }
}
