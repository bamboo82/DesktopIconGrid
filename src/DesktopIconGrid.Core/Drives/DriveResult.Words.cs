using DesktopIconGrid.Core.Resources;

namespace DesktopIconGrid.Core.Drives;

/// <summary>The words, apart from the reasons: the elevated helper is compiled without any texts.</summary>
public readonly partial record struct DriveResult
{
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
        DriveFailure.PasswordForgotten => CoreStrings.Drives_PasswordForgotten,
        _ => CoreStrings.Drives_Other,
    };
}
