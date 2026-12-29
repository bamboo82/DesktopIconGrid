using DesktopIconGrid.Core.SpecialIcons;

namespace DesktopIconGrid.Core.Drives;

/// <summary>What a mapping makes, told from its path alone (0.20.0 plan 52).</summary>
public enum DriveKind
{
    /// <summary>A path no drive is made for: relative, a device, with a quote or a control character.</summary>
    Refused,

    /// <summary>A local folder: a virtual drive (subst).</summary>
    Subst,

    /// <summary>A share or a folder in one: a network drive (SMB).</summary>
    Network,
}

/// <summary>The rule that tells a mapping's kind from its path, and paths as they are kept and compared.</summary>
public static class DrivePaths
{
    /// <summary>A path longer than this is refused.</summary>
    public const int MaxLength = 1024;

    private static readonly HashSet<string> Devices = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>The path as it is kept: trimmed, with backslashes, without a last one (a drive's root keeps its own).</summary>
    public static string Clean(string? path)
    {
        var text = (path ?? string.Empty).Trim().Replace('/', '\\');
        while (text.Length > 3 && text[^1] == '\\')
        {
            text = text[..^1];
        }

        return text;
    }

    public static DriveKind KindOf(string? path)
    {
        var text = Clean(path);
        if (text.Length is < 3 or > MaxLength || text.Any(c => char.IsControl(c) || c is '"' or '<' or '>' or '|' or '?' or '*'))
        {
            return DriveKind.Refused;
        }

        if (text.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = text[2..].Split('\\');
            return parts.Length >= 2 && parts.All(IsName) ? DriveKind.Network : DriveKind.Refused;
        }

        if (!char.IsAsciiLetter(text[0]) || text[1] != ':' || text[2] != '\\')
        {
            return DriveKind.Refused;
        }

        return text.Length == 3 || text[3..].Split('\\').All(IsName) ? DriveKind.Subst : DriveKind.Refused;
    }

    /// <summary>The server of a network path as the account memory names it (<c>\\server</c>, lower case); none for another path.</summary>
    public static string? ServerOf(string? path) =>
        KindOf(path) == DriveKind.Network ? @"\\" + Clean(path)[2..].Split('\\')[0].ToLowerInvariant() : null;

    public static bool Same(string? first, string? second) => string.Equals(Clean(first), Clean(second), StringComparison.OrdinalIgnoreCase);

    /// <summary>One part of a path: not empty, not <c>.</c> or <c>..</c>, no colon, and no device's name.</summary>
    private static bool IsName(string part) =>
        part.Trim().Length > 0 && part is not ("." or "..") && !part.Contains(':', StringComparison.Ordinal) && !Devices.Contains(part.Split('.')[0].TrimEnd());
}

/// <summary>
/// One drive this PC's list makes (0.20.0 plan 52 WP1). It holds no password, and nothing that says one is remembered:
/// that is the account memory's.
/// </summary>
/// <param name="Letter">A–Z.</param>
/// <param name="Path">A local folder (subst) or a network path (SMB), as <see cref="DrivePaths.Clean"/> keeps it.</param>
/// <param name="Label">At most <see cref="MaxLabel"/> characters; may be empty.</param>
/// <param name="User">For a network path only; empty is the Windows sign-in.</param>
/// <param name="ConnectAtStart">Made when the program starts, while the list's own switch is on.</param>
public sealed record DriveMapping(char Letter, string Path, string Label = "", string User = "", bool ConnectAtStart = true)
{
    public const int MaxLabel = 32;
    public const int MaxUser = 256;

    public DriveKind Kind => DrivePaths.KindOf(Path);

    /// <summary>The letter as Windows' calls and the window have it: <c>Y:</c>.</summary>
    public string Drive => Letter + ":";

    /// <summary>
    /// A mapping by the rules, or <see langword="null"/> when no drive could be made of it: a letter A–Z, a path that has a
    /// kind, and not a folder on the letter itself. A label or user name that would not be shown as written is dropped.
    /// </summary>
    public static DriveMapping? Make(char letter, string? path, string? label = null, string? user = null, bool connectAtStart = true)
    {
        letter = char.ToUpperInvariant(letter);
        var kept = DrivePaths.Clean(path);
        var kind = DrivePaths.KindOf(kept);
        if (!char.IsAsciiLetterUpper(letter) || kind == DriveKind.Refused || (kind == DriveKind.Subst && char.ToUpperInvariant(kept[0]) == letter))
        {
            return null;
        }

        return new DriveMapping(letter, kept, Text(label, MaxLabel), kind == DriveKind.Network ? Text(user, MaxUser) : string.Empty, connectAtStart);
    }

    private static string Text(string? text, int max)
    {
        var trimmed = (text ?? string.Empty).Trim();
        return !ShowableText.Is(trimmed) ? string.Empty : trimmed.Length > max ? trimmed[..max].TrimEnd() : trimmed;
    }
}

/// <summary>This PC's list and the window's three boxes.</summary>
/// <param name="CreateAtStart">Make the drives when the program starts.</param>
/// <param name="NotifyFailures">Say on the bar when a drive fails.</param>
/// <param name="HideOthers">Leave drives other software made out of the window's list.</param>
/// <param name="Elevated">
/// The letters connected now, for the elevated helper to make too (plan 53): it cannot see this sign-in's drives, and a drive
/// the user disconnected must go there as well. Letters in order, <c>XY</c>.
/// </param>
public sealed record DriveList(IReadOnlyList<DriveMapping> Mappings, bool CreateAtStart = true, bool NotifyFailures = true, bool HideOthers = false, string Elevated = "")
{
    public static DriveList Empty { get; } = new([]);

    public DriveMapping? Find(char letter) => Mappings.FirstOrDefault(mapping => mapping.Letter == char.ToUpperInvariant(letter));
}
