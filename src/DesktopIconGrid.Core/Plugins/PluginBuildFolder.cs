namespace DesktopIconGrid.Core.Plugins;

/// <summary>What kind of drive a path is on; an interface so that tests need no drives.</summary>
public interface IPluginDrives
{
    DriveType TypeOf(string path);
}

/// <summary>Windows' own answer, which does no I/O on the drive.</summary>
public sealed class PluginDrives : IPluginDrives
{
    public DriveType TypeOf(string path)
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(path)!).DriveType;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return DriveType.Unknown;
        }
    }
}

/// <summary>Where files from elsewhere arrive on this PC: the sync place and the receive folder, those that are set.</summary>
public sealed record PluginFolderRules(IPluginDrives Drives, IReadOnlyList<string> Arriving);

/// <summary>
/// Which folders may be approved for 開發模式 (entry 267, review 85 P4). Whatever is written into such a folder runs without a
/// question, so it is the one way from "it arrived" to "it runs": only a folder on a drive fixed in this PC, reached through no
/// link, neither in nor around a folder that files from elsewhere arrive in.
/// </summary>
public static class PluginBuildFolder
{
    /// <summary>The manifest lying in a build folder, or <see langword="null"/>.</summary>
    public static PluginManifest? ManifestOf(string source)
    {
        try
        {
            var file = new FileInfo(Path.Combine(source, PluginManifest.FileName));
            return file.LinkTarget is null && file.Length <= PluginManifest.MaxBytes ? PluginManifest.Parse(File.ReadAllBytes(file.FullName)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PluginException)
        {
            return null;
        }
    }

    /// <exception cref="PluginException"><see cref="PluginProblem.FolderNotAllowed"/>, with the reason for the log.</exception>
    public static void Check(string folder, PluginFolderRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var path = Normal(folder);
        if (rules.Drives.TypeOf(path) != DriveType.Fixed)
        {
            throw No("no fixed drive");
        }

        foreach (var arriving in rules.Arriving.Where(place => !string.IsNullOrWhiteSpace(place)))
        {
            string place;
            try
            {
                place = Normal(arriving);
            }
            catch (PluginException)
            {
                continue; // a share, say: no folder on a fixed drive is in it
            }

            if (IsIn(path, place) || IsIn(place, path))
            {
                throw No($"files arrive in {place}");
            }
        }

        try
        {
            for (var at = new DirectoryInfo(path); at is not null; at = at.Parent)
            {
                if (at.LinkTarget is not null)
                {
                    throw No($"{at.FullName} is a link");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw No(ex.Message);
        }
    }

    /// <summary>The folder's full path in one form, without a look at the drive.</summary>
    /// <exception cref="PluginException">It is no full path on a drive letter: a relative one, a share, <c>\\?\</c>.</exception>
    public static string Normal(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var isOnDrive = folder.Length >= 3 && char.IsAsciiLetter(folder[0]) && folder[1] == ':' && folder[2] is ('\\' or '/');
        if (folder.StartsWith(@"\\", StringComparison.Ordinal) || folder.StartsWith("//", StringComparison.Ordinal)
            || (OperatingSystem.IsWindows() ? !isOnDrive : !Path.IsPathRooted(folder))) // elsewhere only for the tests
        {
            throw No("no full path on a drive");
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    }

    private static bool IsIn(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static PluginException No(string why) => new(PluginProblem.FolderNotAllowed, why);
}
