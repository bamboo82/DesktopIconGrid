using System.Globalization;
using DesktopIconGrid.Core.Resources;

namespace DesktopIconGrid.Core.Drives;

/// <summary>What is behind a letter that a mapping of the list did not make.</summary>
public enum DriveOwner
{
    None,

    /// <summary>A disk, a stick, an optical drive.</summary>
    Disk,

    /// <summary>A virtual drive (a definition to a folder).</summary>
    Subst,

    /// <summary>A network drive.</summary>
    Network,
}

/// <summary>What Windows says of a letter now.</summary>
/// <param name="Target">The folder of a virtual drive or the path of a network one.</param>
/// <param name="Live">False for a network drive Windows only remembers (not connected now).</param>
public readonly record struct DriveLook(DriveOwner Owner, string? Target = null, bool Live = true)
{
    public static DriveLook Nothing => new(DriveOwner.None);

    /// <summary>
    /// From <c>QueryDosDevice</c>'s first target and <c>WNetGetConnection</c>'s path: a <c>\??\</c> target is a virtual
    /// drive, a network path a network one, any other target a disk.
    /// </summary>
    public static DriveLook From(string? device, string? networkPath)
    {
        const string Links = @"\??\";
        if (device is not null && device.StartsWith(Links, StringComparison.Ordinal))
        {
            var target = device[Links.Length..];
            return new DriveLook(DriveOwner.Subst, target.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + target[4..] : target);
        }

        return !string.IsNullOrEmpty(networkPath)
            ? new DriveLook(DriveOwner.Network, networkPath, Live: device is not null)
            : device is null ? Nothing : new DriveLook(DriveOwner.Disk);
    }
}

public enum DriveStateKind
{
    /// <summary>No mapping and no drive.</summary>
    Free,

    /// <summary>The mapping's own drive is there.</summary>
    Connected,

    /// <summary>A mapping whose letter has nothing behind it.</summary>
    NotConnected,

    /// <summary>Something else is behind the letter.</summary>
    Taken,
}

/// <summary>A letter's state, and what is behind it when that is not the mapping's.</summary>
public readonly record struct DriveState(DriveStateKind Kind, DriveLook Look = default)
{
    /// <summary>
    /// The mapping's own drive is one of its kind to its path: Windows keeps no other mark of who made it, so another
    /// program's drive to the very same place counts as the list's.
    /// </summary>
    public static DriveState Of(DriveMapping? mapping, DriveLook look)
    {
        if (look.Owner == DriveOwner.None)
        {
            return new(mapping is null ? DriveStateKind.Free : DriveStateKind.NotConnected);
        }

        var owner = mapping?.Kind switch { DriveKind.Subst => DriveOwner.Subst, DriveKind.Network => DriveOwner.Network, _ => DriveOwner.None };
        return mapping is not null && look.Owner == owner && DrivePaths.Same(look.Target, mapping.Path)
            ? new(look.Live ? DriveStateKind.Connected : DriveStateKind.NotConnected, look)
            : new(DriveStateKind.Taken, look);
    }
}

public enum DriveFailure
{
    None,
    NotFound,
    WrongAccount,
    Denied,
    LetterTaken,
    OtherAccount,
    NoNetwork,
    NoFolder,
    FilesOpen,
    NoAnswer,
    PasswordNeeded,
    Other,
}

/// <summary>How a drive's making or removing ended: the words' reason, and Windows' code for the log only.</summary>
public readonly record struct DriveResult(DriveFailure Failure, int Code = 0)
{
    public static DriveResult Done => default;

    public bool Ok => Failure == DriveFailure.None;

    /// <summary>Windows' error code as a reason.</summary>
    public static DriveResult FromCode(DriveKind kind, int code) => new(
        code switch
        {
            0 => DriveFailure.None,
            2 or 3 => kind == DriveKind.Subst ? DriveFailure.NoFolder : DriveFailure.NotFound,
            53 or 67 or 1203 => DriveFailure.NotFound,
            86 or 1326 or 2202 => DriveFailure.WrongAccount,
            5 or 65 => DriveFailure.Denied,
            85 or 1202 => DriveFailure.LetterTaken,
            1219 => DriveFailure.OtherAccount,
            51 or 1222 or 1231 => DriveFailure.NoNetwork,
            121 => DriveFailure.NoAnswer,
            2401 or 2404 => DriveFailure.FilesOpen,
            _ => DriveFailure.Other,
        },
        code);

    /// <summary>The reason in the user's language, never a code; empty when it went well.</summary>
    public string Words => Failure switch
    {
        DriveFailure.None => string.Empty,
        DriveFailure.NotFound => CoreStrings.Drives_NotFound,
        DriveFailure.WrongAccount => CoreStrings.Drives_WrongAccount,
        DriveFailure.Denied => CoreStrings.Drives_Denied,
        DriveFailure.LetterTaken => CoreStrings.Drives_LetterTaken,
        DriveFailure.OtherAccount => CoreStrings.Drives_OtherAccount,
        DriveFailure.NoNetwork => CoreStrings.Drives_NoNetwork,
        DriveFailure.NoFolder => CoreStrings.Drives_NoFolder,
        DriveFailure.FilesOpen => CoreStrings.Drives_FilesOpen,
        DriveFailure.NoAnswer => CoreStrings.Drives_NoAnswer,
        DriveFailure.PasswordNeeded => CoreStrings.Drives_PasswordNeeded,
        _ => CoreStrings.Drives_Other,
    };

    /// <summary>For the log: the reason's name and the code.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Failure} (Windows {Code})");
}
