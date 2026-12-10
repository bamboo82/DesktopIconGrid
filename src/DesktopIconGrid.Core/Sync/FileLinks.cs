namespace DesktopIconGrid.Core.Sync;

/// <summary>
/// Which entries are links that are neither followed nor read (0.20.0 review 70 E1): a symbolic link, or a junction or
/// mount point, i.e. a reparse point with a link target. Any other reparse point is an ordinary file or folder: OneDrive
/// tags every file and folder of its own as one, downloaded or not, and so do deduplicated volumes; those are walked,
/// read and sent. One rule for a folder sent directly and for the cards and signals read from the sync folder.
/// </summary>
public static class FileLinks
{
    /// <summary>
    /// Whether <paramref name="entry"/> is a link. Its link target is read only for a reparse point (no file's content is
    /// read, so an online-only file is not downloaded); one whose target cannot be read counts as a link, not followed.
    /// </summary>
    public static bool IsLink(FileSystemInfo entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var attributes = entry.Attributes;
        if ((attributes & FileAttributes.ReparsePoint) == 0)
        {
            return false;
        }

        try
        {
            return IsLink(attributes, entry.LinkTarget);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>The rule by what an entry says of itself: a reparse point that has a link target.</summary>
    public static bool IsLink(FileAttributes attributes, string? linkTarget) =>
        (attributes & FileAttributes.ReparsePoint) != 0 && linkTarget is not null;
}
