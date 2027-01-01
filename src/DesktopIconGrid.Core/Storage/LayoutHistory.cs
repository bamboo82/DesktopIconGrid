using System.Globalization;
using System.Text.Json;
using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Core.Storage;

/// <summary>One kept copy of the layout: when it was saved, and what it holds.</summary>
/// <param name="Kind">Which file it was, or files when they held the same, for one kept at a start that did not read <c>layout.json</c> cleanly; none for one kept before a save.</param>
public sealed record LayoutHistoryEntry(string FilePath, DateTimeOffset SavedAt, int Shortcuts, int Groups, LayoutFileKind? Kind = null);

/// <summary>
/// Earlier layouts, kept in <c>history\</c> next to <c>layout.json</c> so a change can be undone later: before a save
/// overwrites the file, the file as it was is copied there, at most once per <see cref="Interval"/> (a session of
/// dragging icons is one entry, not fifty), and only the newest <see cref="MaxEntries"/> are kept. The files found at a start
/// that did not go well are kept too, each under a name that says which it was (<see cref="Keep"/>), counted on their own, and
/// none of them goes while the bar is held (<see cref="KeepsAllStarts"/>). The history stays on this PC and is never synced.
/// </summary>
public sealed class LayoutHistory
{
    public const int MaxEntries = 20;

    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    private const string Prefix = "layout-";
    private const string Format = "yyyyMMdd-HHmmss-fff";

    private static readonly IReadOnlyList<KeyValuePair<LayoutFileKind, string>> Names =
    [
        new(LayoutFileKind.Main, "-layout"),
        new(LayoutFileKind.Backup, "-bak"),
        new(LayoutFileKind.Meanwhile, "-meanwhile"),
        new(LayoutFileKind.Chosen, "-chosen"),
    ];

    private readonly Func<DateTimeOffset> _clock;
    private readonly LayoutFiles _files;

    public LayoutHistory(string directory, Func<DateTimeOffset>? clock = null)
        : this(directory, clock, LayoutFiles.Disk)
    {
    }

    internal LayoutHistory(string directory, Func<DateTimeOffset>? clock, LayoutFiles files)
    {
        Directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _files = files;
    }

    public string Directory { get; }

    /// <summary>While the bar is held, every file found at its starts stays, however many there are: one of them may be the right bar.</summary>
    internal bool KeepsAllStarts { get; set; }

    /// <summary>
    /// Keeps <paramref name="layoutFile"/> as it is now, unless the newest entry is younger than <see cref="Interval"/>
    /// (always with <paramref name="force"/>, as before a restore), then drops the entries beyond <see cref="MaxEntries"/>.
    /// A file that is not there yet, or a copy that fails, keeps nothing: the history never stops a save.
    /// </summary>
    /// <returns>Whether it was kept.</returns>
    public bool Record(string layoutFile, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(layoutFile);
        try
        {
            if (!_files.IsThere(layoutFile))
            {
                return false;
            }

            var newest = Files().FirstOrDefault(file => file.Kind is null); // one kept at a start says nothing of the file about to be replaced
            if (!force && newest is not null && _clock() - newest.SavedAt < Interval)
            {
                return false;
            }

            Add(_files.Read(layoutFile), null);
            return true;
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            Diagnostics.AppLog.Default.Warning("Layout", $"An earlier layout could not be kept in {Directory}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Keeps a file found at a start, as it is and whatever the interval says, under a name with its <paramref name="kind"/>; once
    /// only, when the same bytes are kept so already.
    /// </summary>
    /// <returns>Whether its bytes are here now: only then may something else be written in its place.</returns>
    internal bool Keep(string layoutFile, LayoutFileKind kind) => Keep(layoutFile, kind, out _);

    /// <param name="added">The new entry, when one was made.</param>
    internal bool Keep(string layoutFile, LayoutFileKind kind, out string? added)
    {
        added = null;
        try
        {
            var bytes = _files.Read(layoutFile);
            foreach (var kept in Starts())
            {
                if (_files.Read(kept.Path).AsSpan().SequenceEqual(bytes))
                {
                    AlsoCalled(kept.Path, kept.Kind, kind);
                    return true;
                }
            }

            added = Add(bytes, kind);
            return _files.IsThere(added);
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            Diagnostics.AppLog.Default.Warning("Layout", $"{layoutFile} could not be kept in {Directory}: {ex.Message}");
            return false;
        }
    }

    /// <summary>The files kept at starts, oldest first.</summary>
    internal IEnumerable<(string Path, LayoutFileKind Kind)> Starts() =>
        Files().Where(file => file.Kind is not null).Reverse().Select(file => (file.Path, file.Kind!.Value));

    /// <summary>Gives an entry the name of another file that held the same: the list then says both.</summary>
    private void AlsoCalled(string path, LayoutFileKind had, LayoutFileKind kind)
    {
        if ((had | kind) == had)
        {
            return;
        }

        try
        {
            var name = Path.GetFileNameWithoutExtension(path)[..(Prefix.Length + Format.Length)];
            _files.Move(path, Path.Combine(Directory, name + Suffix(had | kind) + ".json"), overwrite: false);
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            Diagnostics.AppLog.Default.Warning("Layout", $"{path} could not be renamed: {ex.Message}"); // what it holds is there all the same
        }
    }

    private static string Suffix(LayoutFileKind kinds) => string.Concat(Names.Where(pair => kinds.HasFlag(pair.Key)).Select(pair => pair.Value));

    /// <summary>
    /// Writes an entry and lets the oldest go beyond <see cref="MaxEntries"/>; never the one just written, which a clock set back
    /// makes the oldest, nor any found at a start when it is such a one or the bar is held.
    /// </summary>
    private string Add(byte[] bytes, LayoutFileKind? kind)
    {
        _files.MakeFolder(Directory);
        string target;
        var now = _clock();
        do
        {
            target = Path.Combine(Directory, Prefix + now.UtcDateTime.ToString(Format, CultureInfo.InvariantCulture) + (kind is { } which ? Suffix(which) : string.Empty) + ".json");
            now += TimeSpan.FromMilliseconds(1); // two in one moment are two
        }
        while (_files.IsThere(target));

        _files.WriteNew(target, bytes);
        var files = Files();
        foreach (var old in files.Where(file => file.Kind is null).Skip(MaxEntries)
            .Concat(KeepsAllStarts || kind is not null ? [] : files.Where(file => file.Kind is not null).Skip(MaxEntries))
            .Where(file => file.Path != target))
        {
            try
            {
                _files.Delete(old.Path);
            }
            catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
            {
                Diagnostics.AppLog.Default.Warning("Layout", $"{old.Path} could not be deleted: {ex.Message}"); // the new one is kept all the same
            }
        }

        return target;
    }

    /// <summary>The kept layouts, newest first, with what each holds; one that cannot be read is left out.</summary>
    public IReadOnlyList<LayoutHistoryEntry> List()
    {
        var entries = new List<LayoutHistoryEntry>();
        foreach (var (path, savedAt, kind) in Files())
        {
            if (Read(path, _files) is { } layout)
            {
                var shortcuts = layout.Items.OfType<ShortcutItem>().Count() + layout.Items.OfType<GroupItem>().Sum(g => g.Items.OfType<ShortcutItem>().Count());
                entries.Add(new LayoutHistoryEntry(path, savedAt, shortcuts, layout.Items.OfType<GroupItem>().Count(), kind));
            }
        }

        return entries;
    }

    /// <summary>The layout a kept file holds, or <see langword="null"/> when it cannot be read.</summary>
    public static LauncherLayout? Read(string filePath) => Read(filePath, LayoutFiles.Disk);

    private static LauncherLayout? Read(string filePath, LayoutFiles files)
    {
        try
        {
            var layout = LayoutStorage.Parse(LayoutStorage.TextOf(files.Read(filePath)));
            if (layout is not null)
            {
                layout.Items ??= [];
                layout.Version = LauncherLayout.FormatOf(layout.Version);
            }

            return layout;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private sealed record Kept(string Path, DateTimeOffset SavedAt, LayoutFileKind? Kind);

    /// <summary>The kept files, when each was saved and which file it was (from its name), newest first.</summary>
    private List<Kept> Files()
    {
        var files = new List<Kept>();
        foreach (var path in _files.List(Directory, Prefix + "*.json"))
        {
            var name = Path.GetFileNameWithoutExtension(path)[Prefix.Length..];
            var stamp = name.Length > Format.Length ? name[..Format.Length] : name;
            var which = name[stamp.Length..];
            LayoutFileKind? kind = null;
            foreach (var (one, suffix) in Names)
            {
                if (which.StartsWith(suffix, StringComparison.Ordinal))
                {
                    kind = (kind ?? 0) | one;
                    which = which[suffix.Length..];
                }
            }

            if (which.Length == 0
                && DateTime.TryParseExact(stamp, Format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var savedAt))
            {
                files.Add(new Kept(path, new DateTimeOffset(savedAt, TimeSpan.Zero), kind));
            }
        }

        return files.OrderByDescending(file => file.SavedAt).ThenByDescending(file => file.Path, StringComparer.Ordinal).ToList();
    }
}
