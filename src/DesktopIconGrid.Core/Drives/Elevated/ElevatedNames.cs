namespace DesktopIconGrid.Core.Drives.Elevated;

/// <summary>
/// Where the elevated drive helper is and what its task is called (0.20.0 plan 53), the same for the bar and the helper.
/// Windows paths put together by hand, since this also runs in the tests elsewhere.
/// </summary>
public static class ElevatedNames
{
    public const string Exe = "DesktopIconGrid.ElevatedDrives.exe";

    public const string Run = "--run";
    public const string Register = "--register";
    public const string Unregister = "--unregister";

    /// <summary>The Task Scheduler folder.</summary>
    public const string TaskFolder = @"\DesktopIconGrid";

    /// <summary>The purpose the remembered passwords are protected under, the app's and the helper's.</summary>
    public const string AccountsPurpose = "DesktopIconGrid.Accounts.v1";

    /// <summary>One task for each Windows user: another user's registration must not take this one's place.</summary>
    public static string TaskName(string sid) => $"DesktopIconGrid elevated drives {sid}";

    public static string Parent(string programFiles) => programFiles.TrimEnd('\\') + @"\DesktopIconGrid";

    /// <summary>Everything of this option is in here, so removing it leaves nothing: the copies, and each user's state.</summary>
    public static string Root(string programFiles) => Parent(programFiles) + @"\ElevatedDrives";

    public static string ExePath(string programFiles, string version) => $@"{Root(programFiles)}\{version}\{Exe}";

    public static string Users(string programFiles) => Root(programFiles) + @"\users";

    public static string StateFile(string programFiles, string sid) => $@"{Users(programFiles)}\{sid}.json";

    public static string LogFile(string programFiles, string sid) => $@"{Users(programFiles)}\{sid}.log";

    /// <summary>The version a copy at <paramref name="exe"/> is, or none when it is not one of this option's places.</summary>
    public static string? VersionOf(string programFiles, string? exe)
    {
        var root = Root(programFiles) + @"\";
        if (exe is null || !exe.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var parts = exe[root.Length..].Split('\\');
        return parts.Length == 2 && string.Equals(parts[1], Exe, StringComparison.OrdinalIgnoreCase) && IsVersion(parts[0]) ? parts[0] : null;
    }

    public static bool IsVersion(string text) => text.Length is > 0 and <= 32 && text.All(c => char.IsAsciiDigit(c) || c == '.') && Version.TryParse(text, out _);

    /// <summary>
    /// The task's literal argument, or none for a folder that cannot be one: a <c>%</c> or <c>$(</c> would be filled in when
    /// the task runs (from the user's environment, or by whoever starts it), and a quote would end the argument.
    /// </summary>
    public static string? RunArguments(string folder)
    {
        if (DrivePaths.KindOf(folder) == DriveKind.Refused || folder.Contains('%') || folder.Contains("$(", StringComparison.Ordinal))
        {
            return null;
        }

        var kept = DrivePaths.Clean(folder);
        return $"{Run} \"{kept}{(kept.EndsWith('\\') ? "\\" : string.Empty)}\""; // a last backslash is doubled before the quote
    }
}
