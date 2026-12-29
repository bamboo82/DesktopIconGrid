namespace DesktopIconGrid.Core.Drives;

/// <summary>
/// Windows' own calls for drive letters (0.20.0 plan 52 WP1); the app has them, tests a fake. Each may hang on a dead
/// server, so only <see cref="DriveDesk"/> calls them, on a thread of their own. They return Windows' error code, 0 when
/// done. No process is started, and a password is only ever an argument.
/// </summary>
public interface IDriveMaker
{
    /// <summary>What is behind the letter now.</summary>
    DriveLook Look(char letter);

    /// <summary>Makes the drive: for a network path as <paramref name="user"/> with <paramref name="password"/>, or as the Windows sign-in with neither.</summary>
    int Make(DriveMapping mapping, string? user, string? password);

    /// <summary>Removes the drive the mapping made: its own definition only. <paramref name="force"/> although files are open.</summary>
    int Remove(DriveMapping mapping, bool force);

    /// <summary>Gives the mapping's drive its label for this Windows user, or with an empty one takes the list's own away. Never fails a drive.</summary>
    void Label(DriveMapping mapping, string label);
}
