namespace DesktopIconGrid.Core.Launching;

/// <summary>Why a shortcut's tile is grey (0.20.0 plan 45 WP4), or that it is not.</summary>
public enum MissingKind
{
    /// <summary>Not grey: the target is there, or nothing could be said yet.</summary>
    None,

    /// <summary>The target is not there (its drive or share answered).</summary>
    Missing,

    /// <summary>A drive letter with no drive behind it (a stick not plugged in): known without any I/O.</summary>
    NoDrive,

    /// <summary>The root (a network, removable or optical drive, or a share) did not answer within its look.</summary>
    NoReach,
}

/// <summary>
/// A tile's missing state: its kind and, for <see cref="MissingKind.NoDrive"/> and <see cref="MissingKind.NoReach"/>,
/// the root it is about (<c>E:\</c> or <c>\\server\share\</c>), which the tooltip names.
/// </summary>
public readonly record struct MissingState(MissingKind Kind, string? Root = null)
{
    public static MissingState None => default;

    public static MissingState Gone => new(MissingKind.Missing);

    public static MissingState NoDrive(string root) => new(MissingKind.NoDrive, root);

    public static MissingState NoReach(string root) => new(MissingKind.NoReach, root);

    /// <summary>Drawn grey: any kind but <see cref="MissingKind.None"/>.</summary>
    public bool IsMissing => Kind != MissingKind.None;

    /// <summary>
    /// The root as the tooltip names it: a drive as <c>E:</c>, a share without its last backslash
    /// (<c>\\server\share</c>); empty without a root.
    /// </summary>
    public string Shown => Root is null
        ? string.Empty
        : Root.Length == 3 && Root[1] == ':' ? Root[..2] : Root.TrimEnd('\\');
}

/// <summary>Where a shortcut's path lives, as far as the drive table says without any I/O (plan 45 WP4).</summary>
public enum StorageKind
{
    /// <summary>Not a path that is looked at (a link, a shell location, a bare program name).</summary>
    None,

    /// <summary>A fixed or RAM drive: looked at on the icon worker, as before 0.20.0.</summary>
    Local,

    /// <summary>A letter with no drive behind it.</summary>
    NoDrive,

    /// <summary>A network, removable or optical drive, or a UNC path: looked at only by <see cref="RootLooks"/>.</summary>
    Slow,
}
