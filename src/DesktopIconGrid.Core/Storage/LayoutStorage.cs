using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Resources;

namespace DesktopIconGrid.Core.Storage;

/// <summary>
/// Loads and saves the layout file as JSON. Saves are durable (written through to disk, then swapped
/// in while the previous file becomes <c>layout.json.bak</c>); loading falls back to the other files there are.
/// <para>
/// A start is clean when <c>layout.json</c> reads and there is neither a mark (<see cref="UnconfirmedPath"/>) nor a
/// <see cref="ChosenPath"/> nor a <see cref="MeanwhilePath"/>, or when there is nothing at all in a folder that can be looked at, which is a first start. For every
/// other start there is one rule (review 86), which <c>LayoutStateTests</c> holds this class to in every state the files can be in:
/// </para>
/// <list type="number">
/// <item>Before the bar writes any layout file, every candidate that can be read (layout.json, .bak, .meanwhile, .chosen) is in the
/// history under a name that says which it was, and every one that cannot is moved to a name of its own. One for which neither could
/// be done is left, and is not written to in this run.</item>
/// <item>While the bar is held, no save moves or replaces <c>.bak</c>; the bar is saved as <c>layout.json</c> when that is free by
/// 1, else beside it.</item>
/// <item>The bar shown is .chosen when it reads, as the user said yes to it, else layout.json, else the later written of .bak and
/// .meanwhile; always held, and the result says which it is and which others there were.</item>
/// <item>The mark is on the disk before anything is moved, and names every file put aside, then and later, by its name in this
/// folder. Without a mark nothing is moved, and the bar is saved beside. A name the user has not been shown outlives the mark
/// (<see cref="PutAsidePath"/>).</item>
/// <item>The hold belongs to the data: a copy of the bar for another folder takes it along (<see cref="Hold"/>).</item>
/// <item><see cref="SavedTo"/> is where the bar is saved now, and the one place that knows.</item>
/// </list>
/// The hold ends with <see cref="Confirm"/>, once the bar is in <c>layout.json</c>.
/// </summary>
public sealed class LayoutStorage
{
    public const string ApplicationFolderName = "DesktopIconGrid";
    public const string FileName = "layout.json";

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        AllowOutOfOrderMetadataProperties = true,
        Converters = { new LauncherItemConverter() },
    };

    private readonly LayoutFiles _files;

    /// <summary>The files that could be neither kept in the history nor moved: nothing is written to them in this run.</summary>
    private readonly HashSet<string> _left = new(StringComparer.OrdinalIgnoreCase);

    private int? _loadedNewerVersion;
    private bool _newerVersionPreserved;

    /// <summary>Whether <see cref="Load"/> has looked: a storage that only saves takes the hold from what is on the disk.</summary>
    private bool _isKnown;

    private bool _isHeld;

    /// <summary>The last load ended with a question (<see cref="LoadResult.IsBusy"/>): there is no bar to confirm.</summary>
    private bool _isAsking;

    /// <summary>The names of files put aside that no message has said yet.</summary>
    private readonly List<string> _untold = [];

    /// <summary>The user has said that the bar is right, and it is not in its place yet: another program still holds the file, or nothing was saved.</summary>
    private bool _isChosen;

    /// <summary>Whether <see cref="SavedTo"/> holds the bar that runs; not yet when it came from another file.</summary>
    private bool _isSaved;

    /// <summary>The file the bar that runs was read from; <see langword="null"/> for an empty one.</summary>
    private string? _readFrom;

    public LayoutStorage(string filePath, Func<DateTimeOffset>? clock = null)
        : this(filePath, clock, LayoutFiles.Disk)
    {
    }

    internal LayoutStorage(string filePath, Func<DateTimeOffset>? clock, LayoutFiles files)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = Path.GetFullPath(filePath);
        SavedTo = FilePath;
        _files = files;
        History = new LayoutHistory(Path.Combine(Path.GetDirectoryName(FilePath)!, "history"), clock, files);
    }

    /// <summary>Earlier layouts, kept before a save overwrites the file (<see cref="LayoutHistory"/>).</summary>
    public LayoutHistory History { get; }

    /// <summary>The layout file, <c>layout.json</c>. For where the bar is now, see <see cref="SavedTo"/>.</summary>
    public string FilePath { get; }

    /// <summary>Where the bar is saved now: <see cref="FilePath"/>, or a file beside it while that one has to be left alone.</summary>
    public string SavedTo { get; private set; }

    public string BackupPath => FilePath + ".bak";

    public string Directory => Path.GetDirectoryName(FilePath)!;

    /// <summary><c>%LocalAppData%\DesktopIconGrid\layout.json</c>, or next to the program in portable mode (<see cref="DataLocation"/>).</summary>
    public static string GetDefaultFilePath() => Path.Combine(DataLocation.Directory, FileName);

    /// <summary>
    /// The mark: beside the layout from a start that was not clean until the user has said that the bar that came up is right
    /// (<see cref="Confirm"/>); names where the files put aside are, one a line. A file, so that a restart before the
    /// answer does not make an empty bar the right one.
    /// </summary>
    public string UnconfirmedPath => FilePath + ".unconfirmed";

    /// <summary>Where the bar is saved while <see cref="FilePath"/> has to be left alone; with <c>-2</c>, <c>-3</c>… when this one has to be too.</summary>
    public string MeanwhilePath => FilePath + ".meanwhile";

    /// <summary>The same after the user has chosen that bar (<see cref="Confirm"/>): it takes the file's place as soon as that can be moved in this run.</summary>
    public string ChosenPath => FilePath + ".chosen";

    /// <summary>The names of files put aside after the user was last shown any, when the hold has ended since; until <see cref="Told"/>.</summary>
    public string PutAsidePath => FilePath + ".put-aside";

    /// <summary>
    /// Called when a hold has ended for which files were put aside that no message named yet, with where they are; on the thread
    /// of the save or the answer that ended it.
    /// </summary>
    public Action<string>? PutAsideLater { get; set; }

    /// <summary>The bar that runs is held: nothing is uploaded or tidied up for it.</summary>
    public bool IsUnconfirmed => _isHeld && !_isChosen;

    /// <summary>How long a file that does not read is tried again before the load goes on without it.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Whether <paramref name="folder"/> has a bar, or what is left of one: <c>layout.json</c> may be put aside while its backup is the bar.</summary>
    public static bool IsIn(string folder)
    {
        var storage = new LayoutStorage(Path.Combine(folder, FileName));
        return File.Exists(storage.FilePath) || File.Exists(storage.UnconfirmedPath) || File.Exists(storage.ChosenPath) || File.Exists(storage.BackupPath)
            || storage.Meanwhiles().Count > 0;
    }

    /// <summary>The files a bar can have beside <c>layout.json</c>, those that are there: what a bar that comes from elsewhere puts aside.</summary>
    internal IReadOnlyList<string> Beside() =>
        [.. new[] { ChosenPath, BackupPath }.Concat(Meanwhiles()).Append(UnconfirmedPath).Where(File.Exists)];

    /// <summary>
    /// The bar, by the rule above. Only when another program holds a file that could be the better bar, or the folder cannot be
    /// reached, there is none yet (<see cref="LoadResult.IsBusy"/>): that may be over in a moment, so the user is asked.
    /// </summary>
    public LoadResult Load() => LoadOnce(isAnyway: false);

    /// <summary>The answer "start without it" to <see cref="LoadResult.IsBusy"/>: that file is left alone.</summary>
    public LoadResult LoadAnyway() => LoadOnce(isAnyway: true);

    /// <summary>One of the files at a start.</summary>
    private sealed record Found(LayoutFileKind Kind, string Path, Outcome Outcome, LauncherLayout? Layout, string? Error);

    private sealed record Mark(bool IsThere, IReadOnlyList<string> Names, bool IsReadable);

    /// <summary>What there is at a start, and what the rule makes of it; nothing is changed.</summary>
    private sealed record Situation(Mark Mark, IReadOnlyList<Found> Files, Found? Shown)
    {
        public Found Main => Files[0];

        public bool IsClean { get; init; }

        public bool IsFirst => !Mark.IsThere && Files.All(file => file.Outcome == Outcome.Missing);

        /// <summary>The file that may be a better bar than the one shown, and can perhaps be read in a moment.</summary>
        public Found? WorthWaitingFor
        {
            get
            {
                if (Shown?.Kind == LayoutFileKind.Chosen)
                {
                    return null;
                }

                var waits = Files.Where(file => file.Outcome is Outcome.Busy or Outcome.OutOfReach);
                return waits.FirstOrDefault(file => file.Kind == LayoutFileKind.Chosen && file.Outcome == Outcome.Busy)
                    ?? waits.FirstOrDefault(file => Shown?.Kind != LayoutFileKind.Main || file.Kind == LayoutFileKind.Chosen);
            }
        }
    }

    private Situation LookAround(TimeSpan patience)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Found Look(LayoutFileKind kind, string path)
        {
            while (true)
            {
                var found = Read(kind, path, out var mayPass);
                if (!mayPass || watch.Elapsed >= patience)
                {
                    return found;
                }

                Thread.Sleep(100);
            }
        }

        var mark = ReadMark();
        var files = new List<Found> { Look(LayoutFileKind.Main, FilePath), Look(LayoutFileKind.Chosen, ChosenPath) };
        var meanwhiles = Meanwhiles();
        if (files[0].Outcome == Outcome.Read && !mark.IsThere && files[1].Outcome == Outcome.Missing && meanwhiles.Count == 0)
        {
            return new Situation(mark, files, files[0]) { IsClean = true }; // every usual start: the backup is not even opened
        }

        files.Add(Look(LayoutFileKind.Backup, BackupPath));
        files.AddRange(meanwhiles.Select(path => Look(LayoutFileKind.Meanwhile, path)));
        var readable = files.Where(file => file.Outcome == Outcome.Read).ToList();
        var shown = readable.FirstOrDefault(file => file.Kind is LayoutFileKind.Chosen)
            ?? readable.FirstOrDefault(file => file.Kind is LayoutFileKind.Main)
            ?? readable.OrderByDescending(file => WrittenAt(file.Path)).ThenByDescending(file => file.Kind).FirstOrDefault(); // what the user last did
        return new Situation(mark, files, shown);
    }

    private LoadResult LoadOnce(bool isAnyway)
    {
        _loadedNewerVersion = null;
        _newerVersionPreserved = false;
        _left.Clear();
        _isKnown = true;
        _isHeld = _isChosen = _isSaved = _isAsking = History.KeepsAllStarts = false;
        _readFrom = null;
        _untold.Clear();
        SavedTo = FilePath;

        var found = LookAround(isAnyway ? TimeSpan.Zero : Patience);
        if (found.IsFirst)
        {
            return new LoadResult(new LauncherLayout(), IsFirstRun: true, CorruptFileBackupPath: null, Error: null);
        }

        if (found.IsClean)
        {
            Sweep();
            _untold.AddRange(ReadNames(PutAsidePath));
            return Finish(found.Shown, null, [], []);
        }

        _isHeld = History.KeepsAllStarts = true;
        var there = found.Files.Where(file => file.Outcome != Outcome.Missing).ToList();
        if (!isAnyway && found.WorthWaitingFor is { } busy)
        {
            _isAsking = true;
            _left.UnionWith(there.Select(file => file.Path)); // nothing was done for them; a save before the answer goes beside
            _left.Add(FilePath);
            SavedTo = FreeBeside();
            return new LoadResult(new LauncherLayout(), IsFirstRun: false, CorruptFileBackupPath: null, busy.Error)
            {
                IsBusy = true,
                IsOutOfReach = busy.Outcome == Outcome.OutOfReach,
                IsUnconfirmed = true,
                BusyFile = busy.Path,
                BusyKind = busy.Kind,
                Shown = found.Shown?.Kind,
            };
        }

        _untold.AddRange(ReadNames(PutAsidePath)); // an earlier hold's, not shown yet

        // The mark first, with the names the files are about to get; then the files; only then may anything be written.
        var aside = there.Where(file => file.Outcome == Outcome.Unreadable).ToDictionary(file => file.Path, file => FreeName(file.Path, "corrupt"));
        var isMarked = WriteMark(found.Mark, aside.Values);
        var kept = new List<LayoutFileKind>();
        foreach (var file in there)
        {
            var isSafe = file.Outcome switch
            {
                Outcome.Read => History.Keep(file.Path, file.Kind),
                Outcome.Unreadable => isMarked && TryMove(file.Path, aside[file.Path]),
                _ => false,
            };
            if (!isSafe)
            {
                _left.Add(file.Path);
            }
            else if (file.Outcome == Outcome.Read && file != found.Shown)
            {
                kept.Add(file.Kind);
            }
        }

        if (!isMarked && found.Main.Outcome != Outcome.Read)
        {
            _left.Add(FilePath); // a bar saved there would be a clean start the next time
        }

        // The chosen bar is shown before layout.json, so what is done with it goes on there until it takes that one's place.
        SavedTo = found.Shown?.Kind == LayoutFileKind.Chosen && !_left.Contains(ChosenPath) ? ChosenPath
            : _left.Contains(FilePath) ? FreeBeside()
            : FilePath;
        var error = found.Main.Error ?? (found.Shown is null ? there.Select(file => file.Error).FirstOrDefault(text => text is not null) : null);
        return Finish(found.Shown, error, kept.Distinct().ToArray(), there.Where(file => file.Outcome != Outcome.OutOfReach).Select(file => file.Path).Where(_left.Contains).ToArray()) with
        {
            IsMainMissing = found.Main.Outcome == Outcome.Missing,
            IsOutOfReach = there.Any(file => file.Outcome == Outcome.OutOfReach),
            CorruptFileBackupPath = aside.TryGetValue(FilePath, out var corrupt) && !_left.Contains(FilePath) ? corrupt : null,
        };
    }

    /// <summary>A file beside <see cref="FilePath"/> the bar may be saved to.</summary>
    private string FreeBeside()
    {
        var path = MeanwhilePath;
        for (var i = 2; _left.Contains(path); i++)
        {
            path = $"{MeanwhilePath}-{i}";
        }

        return path;
    }

    /// <summary>The files the bar was saved to beside <see cref="FilePath"/>, as they are there.</summary>
    private IReadOnlyList<string> Meanwhiles()
    {
        var usual = Path.GetFileName(MeanwhilePath);
        try
        {
            return [.. _files.List(Directory, usual + "*")
                .Where(path => Path.GetFileName(path) is var name
                    && (name.Length == usual.Length || (name[usual.Length] == '-' && name[(usual.Length + 1)..] is { Length: > 0 } number && number.All(char.IsAsciiDigit))))
                .Order(StringComparer.Ordinal)];
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            return [MeanwhilePath]; // the look at it says what the trouble is
        }
    }

    /// <summary>
    /// The user said that the bar is right, or chose another: it takes <see cref="FilePath"/>'s place, where a file that had to be
    /// left is put aside, and the hold ends. What cannot be done now, as the bar is not saved yet or another program still
    /// holds the file, is done with a later save.
    /// </summary>
    public void Confirm()
    {
        Know();
        if (!_isHeld || _isAsking)
        {
            return;
        }

        _isChosen = true;
        if (_isSaved)
        {
            Settle();
        }
    }

    private void Settle()
    {
        if (SavedTo != FilePath && !TakePlace())
        {
            if (SavedTo != ChosenPath && !_left.Contains(ChosenPath) && TryMove(SavedTo, ChosenPath, overwrite: true))
            {
                SavedTo = ChosenPath;
            }

            return;
        }

        EndHold();
    }

    /// <summary>Puts what is at <see cref="FilePath"/> aside, its new name in the mark first, and the bar there.</summary>
    private bool TakePlace()
    {
        try
        {
            if (_files.IsThere(FilePath))
            {
                // It may well be the good bar, which another program held when the program started: into the history too, where it
                // is found without a look into the folder (review 87 C1).
                if (Read(LayoutFileKind.Main, FilePath, out _).Outcome == Outcome.Read)
                {
                    History.Keep(FilePath, LayoutFileKind.Main);
                }

                if (!PutAside(FilePath, "replaced"))
                {
                    return false;
                }
            }
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            return false;
        }

        if (!TryMove(SavedTo, FilePath))
        {
            return false;
        }

        _left.Remove(FilePath);
        SavedTo = FilePath;
        return true;
    }

    /// <summary>Moves a file to a name of its own, which the mark says first; the user is told of it once the hold ends.</summary>
    private bool PutAside(string path, string why)
    {
        var aside = FreeName(path, why);
        if (!WriteMark(ReadMark(), [aside]) || !TryMove(path, aside))
        {
            return false;
        }

        _untold.Add(Path.GetFileName(aside));
        Diagnostics.AppLog.Default.Warning("Layout", $"{path} was put aside as {aside}");
        return true;
    }

    /// <summary>
    /// The bar is in its place: the files beside it go, each once it is in the history or aside, and the mark last. While another
    /// program holds one of them, the mark stays and the next save tries again: without it a later start would be a clean one, and
    /// would renew a backup nobody has seen.
    /// </summary>
    private void EndHold()
    {
        var isSeen = true;
        foreach (var path in Meanwhiles().Prepend(BackupPath).Prepend(ChosenPath))
        {
            var kind = path == ChosenPath ? LayoutFileKind.Chosen : path == BackupPath ? LayoutFileKind.Backup : LayoutFileKind.Meanwhile;
            switch (Read(kind, path, out _).Outcome)
            {
                case Outcome.Read when History.Keep(path, kind):
                    _left.Remove(path);
                    isSeen &= kind == LayoutFileKind.Backup || TryDelete(path);
                    break;
                case Outcome.Unreadable:
                    isSeen &= PutAside(path, "corrupt");
                    break;
                case Outcome.Missing:
                    break;
                default:
                    isSeen = false;
                    break;
            }
        }

        if (!isSeen || !WriteUntold())
        {
            return;
        }

        TryDelete(UnconfirmedPath);
        _isHeld = _isChosen = History.KeepsAllStarts = false;
        if (Shown(_untold) is { } untold)
        {
            PutAsideLater?.Invoke(untold);
        }
    }

    /// <summary>The names no message has said yet, on the disk before the mark that says them goes.</summary>
    private bool WriteUntold()
    {
        if (_untold.Count == 0)
        {
            return true;
        }

        try
        {
            PutInPlace(PutAsidePath, new UTF8Encoding(false).GetBytes(string.Join('\n', _untold.Distinct())));
            return true;
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            Diagnostics.AppLog.Default.Warning("Layout", $"{PutAsidePath} could not be written: {ex.Message}");
            return false;
        }
    }

    /// <summary>The user has been shown every file put aside so far (<see cref="LoadResult.UnreadableKeptAt"/>, <see cref="PutAsideLater"/>).</summary>
    public void Told()
    {
        _untold.Clear();
        try
        {
            if (_files.IsThere(PutAsidePath))
            {
                _files.Delete(PutAsidePath);
            }
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            Diagnostics.AppLog.Default.Warning("Layout", $"{PutAsidePath} could not be deleted: {ex.Message}"); // told once more at the next start
        }
    }

    private IReadOnlyList<string> ReadNames(string path)
    {
        try
        {
            return _files.IsThere(path) ? NamesIn(path) : [];
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            return [];
        }
    }

    /// <summary>The names a file lists, one a line, each without a folder: the folder may have been copied or have another letter since.</summary>
    private string[] NamesIn(string path) =>
        [.. TextOf(_files.Read(path)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(NameOf).Where(name => name.Length > 0)];

    private static string NameOf(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];

    /// <summary>Where files are, one a line, those that are there; <see langword="null"/> for none.</summary>
    private string? Shown(IEnumerable<string> names) =>
        ThoseThere(names.Distinct()) is { Length: > 0 } there ? string.Join('\n', there.Select(name => Path.Combine(Directory, name))) : null;

    /// <summary>For a storage that has not loaded: whether the bar on the disk is held.</summary>
    private void Know()
    {
        if (_isKnown)
        {
            return;
        }

        _isKnown = true;
        try
        {
            _isHeld = History.KeepsAllStarts = _files.IsThere(UnconfirmedPath) || _files.IsThere(ChosenPath) || Meanwhiles().Count > 0;
            _isSaved = _files.IsThere(FilePath);
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            _isHeld = History.KeepsAllStarts = true;
        }
    }

    /// <summary>
    /// The bar a start would show from this file's folder, for a copy of it while no bar runs there; nothing is changed.
    /// </summary>
    /// <returns>The file to copy, none when there is none; afterwards <see cref="IsUnconfirmed"/> says whether that bar is held.</returns>
    /// <exception cref="IOException">Another program holds a file that may be the better bar, or the folder cannot be reached.</exception>
    internal string? Peek()
    {
        var found = LookAround(Patience);
        if (found.WorthWaitingFor is { } busy)
        {
            throw new IOException(busy.Error);
        }

        _isKnown = true;
        _isHeld = !found.IsClean && !found.IsFirst;
        return found.Shown?.Path ?? (found.Main.Outcome == Outcome.Missing ? null : FilePath); // one that does not read is copied as it is
    }

    /// <summary>What goes with a held bar into another folder; nothing is changed.</summary>
    /// <param name="Aside">The files put aside here, which the mark there is to name, and those a start here would put aside.</param>
    /// <param name="Starts">The bars found at this one's starts, for the history there.</param>
    internal sealed record Held(IReadOnlyList<(string From, string Name)> Aside, IReadOnlyList<(string From, LayoutFileKind Kind)> Starts);

    /// <param name="copied">The file that is copied as the bar.</param>
    internal Held Hold(string copied)
    {
        var found = LookAround(TimeSpan.Zero);
        return new Held(
            [
                .. ThoseThere(found.Mark.Names).Select(name => (Path.Combine(Directory, name), name)),
                .. found.Files.Where(file => file.Outcome == Outcome.Unreadable && file.Path != copied).Select(file => (file.Path, NameOf(FreeName(file.Path, "corrupt")))),
            ],
            [.. History.Starts(), .. found.Files.Where(file => file.Outcome == Outcome.Read).Select(file => (file.Path, file.Kind))]);
    }

    /// <summary>Puts a mark here with <paramref name="names"/> only, for a bar that is being brought in.</summary>
    internal bool MarkWith(IEnumerable<string> names) => WriteMark(new Mark(false, [], true), names);

    /// <summary>
    /// Has <paramref name="more"/> in the mark beside what it says already: the first file put aside is the user's own, and a later
    /// start must still name it (review 85 L3).
    /// </summary>
    /// <returns>Whether the mark is on the disk with them.</returns>
    private bool WriteMark(Mark mark, IEnumerable<string> more)
    {
        var names = ThoseThere(mark.Names).Union(more.Select(NameOf)).ToArray();
        if (mark is { IsThere: true, IsReadable: true } && names.SequenceEqual(mark.Names))
        {
            return true;
        }

        if (!mark.IsReadable)
        {
            return false; // what it says would be lost
        }

        try
        {
            _files.MakeFolder(Directory);
            PutInPlace(UnconfirmedPath, new UTF8Encoding(false).GetBytes(string.Join('\n', names)));
            return true;
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            Diagnostics.AppLog.Default.Warning("Layout", $"{UnconfirmedPath} could not be written: {ex.Message}"); // this start still asks
            return false;
        }
    }

    private Mark ReadMark()
    {
        try
        {
            return _files.IsThere(UnconfirmedPath)
                ? new Mark(true, NamesIn(UnconfirmedPath), true)
                : new Mark(false, [], true);
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            return new Mark(true, [], false);
        }
    }

    /// <summary>Without the names a start that was cut short gave no file, and those of files the user has removed since.</summary>
    private string[] ThoseThere(IEnumerable<string> names) => [.. names.Where(name => MayBeThere(Path.Combine(Directory, name)))];

    private bool MayBeThere(string path)
    {
        try
        {
            return _files.IsThere(path);
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            return true; // on a drive that is away
        }
    }

    public void Save(LauncherLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        Know();
        _files.MakeFolder(Directory);
        PreserveNewerVersionOnce();

        string json;
        try
        {
            json = JsonSerializer.Serialize(layout, JsonOptions);
        }
        catch (Exception ex) when (IsContentError(ex))
        {
            throw new IOException(ex.Message, ex); // the callers tell the user of a save that failed; no content ends the program
        }

        History.Record(SavedTo);
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json);
        if (_isHeld)
        {
            SaveHeld(bytes);
        }
        else
        {
            PutInPlace(FilePath, bytes, keepsBackup: !_left.Contains(BackupPath));
        }

        _isSaved = true;
        if (_isChosen)
        {
            Settle();
        }
    }

    /// <summary>
    /// A file that could be read at the start can still be one nobody may write to, as under a virus scanner: then the bar goes
    /// beside it, like one that could not be read. When that fails too, it is the disk, and the caller says so.
    /// </summary>
    private void SaveHeld(byte[] bytes)
    {
        var place = SavedTo;
        var tried = new List<string>();
        while (true)
        {
            try
            {
                PutInPlace(SavedTo, bytes);
                if (tried.Count > 0)
                {
                    Diagnostics.AppLog.Default.Warning("Layout", $"{string.Join(", ", tried)} could not be written, so the bar is saved in {SavedTo}");
                }

                return;
            }
            catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
            {
                if (tried.Count == 9 || !(MayBeThere(SavedTo) && _left.Add(SavedTo)))
                {
                    _left.ExceptWith(tried);
                    SavedTo = place;
                    throw;
                }

                tried.Add(SavedTo);
                SavedTo = FreeBeside();
            }
        }
    }

    /// <summary>What a save or an import that was cut short left here. Only at a clean start: nothing of it is a bar then.</summary>
    private void Sweep()
    {
        try
        {
            foreach (var temporary in _files.List(Directory, Path.GetFileName(FilePath) + ".*.tmp"))
            {
                TryDelete(temporary);
            }

            foreach (var folder in _files.ListFolders(Directory, StagingPrefix + "*"))
            {
                _files.DeleteFolder(folder);
            }
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            Diagnostics.AppLog.Default.Warning("Layout", $"What an earlier run left in {Directory} could not be removed: {ex.Message}");
        }
    }

    /// <summary>The start of the name of the folder an import prepares everything in (<see cref="DataImport"/>).</summary>
    internal const string StagingPrefix = FileName + ".import-";

    /// <summary>Writes a file in full under a passing name and then gives it its own, in one step.</summary>
    /// <param name="keepsBackup">What was there becomes <see cref="BackupPath"/>.</param>
    private void PutInPlace(string path, byte[] bytes, bool keepsBackup = false)
    {
        var tempPath = $"{FilePath}.{Path.GetRandomFileName()}.tmp";
        try
        {
            _files.WriteNew(tempPath, bytes);
            if (keepsBackup && _files.IsThere(path))
            {
                try
                {
                    _files.Replace(tempPath, path, BackupPath);
                    return;
                }
                catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
                {
                    // Another program holds the backup: the bar is saved all the same, and the backup stays as it is.
                    Diagnostics.AppLog.Default.Warning("Layout", $"{BackupPath} could not be renewed: {ex.Message}");
                }
            }

            _files.Move(tempPath, path, overwrite: true);
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private LoadResult Finish(Found? shown, string? error, IReadOnlyList<LayoutFileKind> kept, IReadOnlyList<string> left)
    {
        var layout = shown?.Layout ?? new LauncherLayout();
        layout.Settings ??= new LauncherSettings();
        layout.Items ??= [];
        layout.Version = LauncherLayout.FormatOf(layout.Version);
        _readFrom = shown?.Path;
        _isSaved = shown is not null && shown.Path == SavedTo;
        _loadedNewerVersion = layout.Version > LauncherLayout.CurrentVersion ? layout.Version : null;
        return new LoadResult(layout, IsFirstRun: false, CorruptFileBackupPath: null, error)
        {
            NewerVersion = _loadedNewerVersion,
            IsUnconfirmed = _isHeld,
            Shown = shown?.Kind,
            AlsoKept = kept,
            UnreadableKeptAt = Shown(_isHeld ? ReadMark().Names.Concat(_untold) : _untold),
            LeftAsTheyAre = left.Count == 0 ? null : string.Join('\n', left),
            SavedBeside = SavedTo == FilePath ? null : SavedTo,
        };
    }

    private enum Outcome
    {
        Read,
        Missing,

        /// <summary>It is no layout, or it cannot be read at all: a bad sector, rights.</summary>
        Unreadable,

        /// <summary>Another program holds it: a trouble that passes by itself.</summary>
        Busy,

        /// <summary>The place cannot be looked at, so whether there is a file is not known: a stick that is not in, a share that does not answer.</summary>
        OutOfReach,
    }

    /// <param name="mayPass">The file could not be got at, which another look may mend.</param>
    private Found Read(LayoutFileKind kind, string path, out bool mayPass)
    {
        mayPass = false;
        var isThere = false;
        string json;
        try
        {
            isThere = _files.IsThere(path);
            if (!isThere)
            {
                return new Found(kind, path, Outcome.Missing, null, null);
            }

            json = TextOf(_files.Read(path));
        }
        catch (FileNotFoundException)
        {
            return new Found(kind, path, Outcome.Missing, null, null); // gone since the look
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            mayPass = true;
            var outcome = LayoutFiles.IsHeldByAnother(ex) ? Outcome.Busy
                : !isThere && ex is IOException ? Outcome.OutOfReach
                : Outcome.Unreadable;
            return new Found(kind, path, outcome, null, ex.Message);
        }

        try
        {
            return Parse(json) is { } parsed
                ? new Found(kind, path, Outcome.Read, parsed, null)
                : new Found(kind, path, Outcome.Unreadable, null, CoreStrings.Layout_Empty);
        }
        catch (JsonException ex)
        {
            return new Found(kind, path, Outcome.Unreadable, null, ex.Message);
        }
    }

    /// <summary>A file's text as <see cref="File.ReadAllText(string)"/> gives it: a byte order mark decides, else UTF-8.</summary>
    internal static string TextOf(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private DateTime WrittenAt(string path)
    {
        try
        {
            return _files.WrittenAt(path);
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>What .NET throws for JSON that is not what it says it is, half a character included.</summary>
    internal static bool IsContentError(Exception ex) => ex is JsonException or NotSupportedException or InvalidOperationException or FormatException or ArgumentException;

    /// <summary>
    /// The layout a text holds; <see cref="JsonException"/> for whatever is wrong with it. One reader for the file, its history and
    /// the import, so that what one reads the others do.
    /// </summary>
    internal static LauncherLayout? Parse(string json)
    {
        try
        {
            var layout = JsonSerializer.Deserialize<LauncherLayout>(json, JsonOptions);
            if (layout is { Items: null or { Count: 0 } } && !HasLayoutMembers(json))
            {
                throw new JsonException(CoreStrings.Layout_NotOne);
            }

            UnknownProperties.Mend(layout?.ExtensionData);
            return layout;
        }
        catch (Exception ex) when (ex is not JsonException && IsContentError(ex))
        {
            throw new JsonException(ex.Message, ex);
        }
    }

    /// <summary>
    /// Whether an object with no item says at least what a bar the program wrote always says: <c>{}</c> is JSON and no bar, and
    /// taken for an empty one it would be saved over the good backup and uploaded (review 87 C5).
    /// </summary>
    private static bool HasLayoutMembers(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        return document.RootElement.EnumerateObject().Any(member => member.Name.Equals("version", StringComparison.OrdinalIgnoreCase) || member.Name.Equals("items", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Before the first save of a layout written by a newer version, keep the file it came from next to the layout file.</summary>
    private void PreserveNewerVersionOnce()
    {
        if (_loadedNewerVersion is not { } version || _newerVersionPreserved || _readFrom is not { } from)
        {
            return;
        }

        _newerVersionPreserved = true;
        try
        {
            if (_files.IsThere(from))
            {
                PutInPlace($"{FilePath}.v{version}.json", _files.Read(from));
            }
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            // Best effort; the unknown items are preserved inside the normal save anyway.
        }
    }

    /// <summary>A name beside a file's own that no file has.</summary>
    private string FreeName(string path, string why)
    {
        var free = $"{path}.{why}-{DateTime.Now:yyyyMMdd-HHmmss}";
        var candidate = free;
        for (var i = 2; MayBeThere(candidate) && i < 1000; i++)
        {
            candidate = $"{free}-{i}";
        }

        return candidate;
    }

    private bool TryMove(string from, string to, bool overwrite = false)
    {
        try
        {
            _files.Move(from, to, overwrite);
            return true;
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            Diagnostics.AppLog.Default.Warning("Layout", $"{from} could not be moved to {to}: {ex.Message}");
            return false;
        }
    }

    private bool TryDelete(string path)
    {
        try
        {
            _files.Delete(path);
            return true;
        }
        catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
        {
            Diagnostics.AppLog.Default.Warning("Layout", $"{path} could not be deleted: {ex.Message}");
            return false;
        }
    }
}

/// <summary>Outcome of <see cref="LayoutStorage.Load"/>. Always carries a usable layout, unless it <see cref="IsBusy"/>.</summary>
public sealed record LoadResult(LauncherLayout Layout, bool IsFirstRun, string? CorruptFileBackupPath, string? Error)
{
    /// <summary>The file the bar came from; <see langword="null"/> for an empty one.</summary>
    public LayoutFileKind? Shown { get; init; }

    /// <summary>True when the main file was missing or unreadable and <c>layout.json.bak</c> was used instead.</summary>
    public bool RecoveredFromBackup => Shown == LayoutFileKind.Backup && !IsBusy;

    /// <summary>The other files of this start that could be read, all among the earlier layouts.</summary>
    public IReadOnlyList<LayoutFileKind> AlsoKept { get; init; } = [];

    /// <summary>Set when the file was written by a newer version of the app; its unknown items are kept as placeholders.</summary>
    public int? NewerVersion { get; init; }

    /// <summary>
    /// <see cref="BusyFile"/> could not be got at for as long as it was tried: the layout here is no bar. Load again, or
    /// <see cref="LayoutStorage.LoadAnyway"/>, which would show <see cref="Shown"/>.
    /// </summary>
    public bool IsBusy { get; init; }

    /// <summary>The folder could not be reached, so what is in it is not known; with <see cref="IsBusy"/>, that is the trouble.</summary>
    public bool IsOutOfReach { get; init; }

    /// <summary>There is no <c>layout.json</c>.</summary>
    public bool IsMainMissing { get; init; }

    public string? BusyFile { get; init; }

    public LayoutFileKind? BusyKind { get; init; }

    /// <summary>
    /// The layout may not be what the user last saw: this start was not clean, or an earlier one was not and the user has not yet
    /// said that the bar is right (<see cref="LayoutStorage.Confirm"/>). Until then it is not uploaded and no picture is deleted for it.
    /// </summary>
    public bool IsUnconfirmed { get; init; }

    /// <summary>
    /// Where the files put aside at this and earlier starts are, as the mark says, one a line; <see langword="null"/> when there are
    /// none. At a clean start, those put aside when the hold ended, if nobody was told (<see cref="LayoutStorage.Told"/>).
    /// </summary>
    public string? UnreadableKeptAt { get; init; }

    /// <summary>The files that could neither be kept among the earlier layouts nor moved, one a line: they are where they were.</summary>
    public string? LeftAsTheyAre { get; init; }

    /// <summary>Where the bar is saved while its file is left alone; <see langword="null"/> when it is saved there as always.</summary>
    public string? SavedBeside { get; init; }
}
