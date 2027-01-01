using System.Security.Cryptography;

namespace DesktopIconGrid.Core.Plugins;

/// <summary>The files in a folder on this PC that is laid out like a package.</summary>
internal static class PluginFolder
{
    /// <summary>Every file below <paramref name="folder"/> with its path as a package writes it. A link to somewhere else is refused.</summary>
    /// <exception cref="PluginException"><see cref="PluginProblem.BadPath"/>.</exception>
    /// <param name="takes">Which paths to look at, a folder's with <c>/</c> at its end; all by default.</param>
    public static IEnumerable<(string Path, FileInfo File)> Files(string folder, Func<string, bool>? takes = null)
    {
        var root = new DirectoryInfo(folder);
        var options = new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false };
        var waiting = new Stack<(DirectoryInfo Folder, string Path)>([(root, string.Empty)]);
        while (waiting.TryPop(out var next))
        {
            foreach (var entry in next.Folder.EnumerateFileSystemInfos("*", options))
            {
                var path = next.Path + entry.Name;
                if (takes?.Invoke(entry is DirectoryInfo ? path + "/" : path) == false)
                {
                    continue;
                }

                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 && entry.LinkTarget is not null)
                {
                    throw new PluginException(PluginProblem.BadPath, path);
                }

                if (entry is DirectoryInfo below)
                {
                    waiting.Push((below, path + "/"));
                }
                else
                {
                    yield return (path, (FileInfo)entry);
                }
            }
        }
    }

    public static string HashOf(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
