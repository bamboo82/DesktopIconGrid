using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Core.Launching;

/// <summary>
/// Whether a shortcut's target is missing on this PC: a cheap existence check of local paths only. Links, shell and
/// special locations, UNC paths and bare program names (found through PATH or App Paths) are never called missing, nor
/// is anything on a network or removable drive, where a check could hang or the drive may simply not be plugged in.
/// </summary>
public static class LocationProbe
{
    /// <summary>
    /// The path to check for <paramref name="location"/> (environment variables expanded, quotes removed), or
    /// <see langword="null"/> when it is not a path on a drive letter.
    /// </summary>
    public static string? CheckablePath(string? location)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            return null;
        }

        var expanded = Environment.ExpandEnvironmentVariables(location.Trim().Trim('"')).Trim();
        if (LaunchPlanner.IsSpecial(expanded) || LaunchPlanner.IsShellNamespace(expanded) || LaunchPlanner.IsUri(expanded))
        {
            return null;
        }

        return expanded.Length >= 3 && char.IsAsciiLetter(expanded[0]) && expanded[1] == ':' && expanded[2] is '\\' or '/'
            ? expanded
            : null;
    }

    /// <summary>
    /// True when the shortcut's path on this PC (<see cref="ShortcutItem.EffectiveLocation"/>) is a local path that names
    /// neither a file nor a folder. <paramref name="isSlowStorage"/> tells network and removable drives apart (they are
    /// skipped); <paramref name="exists"/> defaults to the file system.
    /// </summary>
    public static bool IsMissing(ShortcutItem shortcut, Func<string, bool> isSlowStorage, Func<string, bool>? exists = null)
    {
        ArgumentNullException.ThrowIfNull(shortcut);
        ArgumentNullException.ThrowIfNull(isSlowStorage);
        var path = CheckablePath(shortcut.EffectiveLocation);
        if (path is null || isSlowStorage(path))
        {
            return false;
        }

        return !(exists ?? Exists)(path);
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>
    /// The path a look is about for <paramref name="location"/> (0.20.0 plan 45 WP4): a path on a drive letter as
    /// <see cref="CheckablePath"/> gives it, or a UNC path (<c>\\server\share\…</c>) with a server and a share;
    /// <see langword="null"/> otherwise (also for <c>\\?\</c> and <c>\\.\</c> device paths).
    /// </summary>
    public static string? LookablePath(string? location)
    {
        if (CheckablePath(location) is { } onDrive)
        {
            return onDrive;
        }

        if (string.IsNullOrWhiteSpace(location))
        {
            return null;
        }

        var expanded = Environment.ExpandEnvironmentVariables(location.Trim().Trim('"')).Trim();
        return RootOf(expanded) is not null && expanded.StartsWith(@"\\", StringComparison.Ordinal) ? expanded : null;
    }

    /// <summary>
    /// The root of <paramref name="path"/>: <c>E:\</c> for a path on a drive letter (upper case), <c>\\server\share\</c>
    /// for a UNC path; <see langword="null"/> for anything else, a UNC path without a share, or a device path.
    /// </summary>
    public static string? RootOf(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        if (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/')
        {
            return $"{char.ToUpperInvariant(path[0])}:\\";
        }

        if (path.Length < 5 || !path.StartsWith(@"\\", StringComparison.Ordinal) || path[2] is '?' or '.' or '\\')
        {
            return null;
        }

        var parts = path[2..].Split('\\', '/');
        return parts.Length >= 2 && parts[0].Length > 0 && parts[1].Length > 0 ? $@"\\{parts[0]}\{parts[1]}\" : null;
    }

    /// <summary>
    /// Where the shortcut's path on this PC lives (no I/O): its <see cref="StorageKind"/>, the path a look is about and
    /// its root. A UNC path is always <see cref="StorageKind.Slow"/>; a drive letter's kind comes from
    /// <paramref name="storageOf"/> (the drive table).
    /// </summary>
    public static (StorageKind Kind, string? Path, string? Root) Classify(ShortcutItem shortcut, Func<string, StorageKind> storageOf)
    {
        ArgumentNullException.ThrowIfNull(shortcut);
        ArgumentNullException.ThrowIfNull(storageOf);
        var path = LookablePath(shortcut.EffectiveLocation);
        if (path is null || RootOf(path) is not { } root)
        {
            return (StorageKind.None, null, null);
        }

        var kind = path.StartsWith(@"\\", StringComparison.Ordinal) ? StorageKind.Slow : storageOf(path);
        return (kind, path, root);
    }
}
