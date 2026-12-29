namespace DesktopIconGrid.Core.Drives.Elevated;

/// <summary>How the helper ended, as its exit code: it has no window, the bar says it in words.</summary>
public enum ElevatedExit
{
    Done = 0,
    Failed = 1,
    BadArguments = 2,
    NotElevated = 3,

    /// <summary>The run was not started from the copy in Program Files.</summary>
    WrongPlace = 4,

    /// <summary>Another Windows account answered the question: its drives would not be this user's.</summary>
    WrongUser = 5,

    /// <summary>Somebody else than administrators may write to the copy or its folders.</summary>
    NotProtected = 6,
    CopyFailed = 7,
    TaskFailed = 8,

    /// <summary>The drive list could not be read: nothing was changed.</summary>
    ListUnreadable = 9,

    /// <summary>The data folder is not this user's: they do not own it, and it is not in their profile.</summary>
    WrongFolder = 10,
}

/// <summary>What the helper found of itself and of the folder it was given, all of it asked of Windows.</summary>
/// <param name="Exe">Its own path.</param>
/// <param name="ProgramFiles">Windows' folder, not the environment's.</param>
/// <param name="FolderOwner">The SID that owns the data folder.</param>
/// <param name="Profile">The profile folder of the user it runs as.</param>
public sealed record ElevatedFacts(bool IsElevated, string? Exe, string ProgramFiles, string Version, string User, string Folder, string? FolderOwner, string? Profile)
{
    /// <summary>Why the run is refused, or <see cref="ElevatedExit.Done"/>.</summary>
    public ElevatedExit Check() =>
        !IsElevated ? ElevatedExit.NotElevated
        : !string.Equals(Exe, ElevatedNames.ExePath(ProgramFiles, Version), StringComparison.OrdinalIgnoreCase) ? ElevatedExit.WrongPlace
        : CheckFolder();

    /// <summary>The data folder is the user's: they own it, or it is in their profile.</summary>
    public ElevatedExit CheckFolder() =>
        DrivePaths.KindOf(Folder) == DriveKind.Refused ? ElevatedExit.BadArguments
        : string.Equals(FolderOwner, User, StringComparison.OrdinalIgnoreCase) || IsIn(Profile, Folder) ? ElevatedExit.Done
        : ElevatedExit.WrongFolder;

    private static bool IsIn(string? parent, string folder) =>
        DrivePaths.KindOf(parent) != DriveKind.Refused && (DrivePaths.Clean(folder) + @"\").StartsWith(DrivePaths.Clean(parent).TrimEnd('\\') + @"\", StringComparison.OrdinalIgnoreCase);
}
