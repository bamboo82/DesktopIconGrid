using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Resources;

namespace DesktopIconGrid.Core.Storage;

/// <summary>
/// Loads and saves the layout file as JSON. Saves are durable (written through to disk, then swapped
/// in while the previous file becomes <c>layout.json.bak</c>); loading falls back to the backup.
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

    private int? _loadedNewerVersion;
    private bool _newerVersionPreserved;

    /// <summary>Where saves go instead of <see cref="FilePath"/>: <see cref="MeanwhilePath"/> or <see cref="ChosenPath"/>; <see langword="null"/> as a rule.</summary>
    private string? _savesTo;

    public LayoutStorage(string filePath, Func<DateTimeOffset>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = Path.GetFullPath(filePath);
        History = new LayoutHistory(Path.Combine(Path.GetDirectoryName(FilePath)!, "history"), clock);
    }

    /// <summary>Earlier layouts, kept before a save overwrites the file (<see cref="LayoutHistory"/>).</summary>
    public LayoutHistory History { get; }

    public string FilePath { get; }

    public string BackupPath => FilePath + ".bak";

    public string Directory => Path.GetDirectoryName(FilePath)!;

    /// <summary><c>%LocalAppData%\DesktopIconGrid\layout.json</c>, or next to the program in portable mode (<see cref="DataLocation"/>).</summary>
    public static string GetDefaultFilePath() => Path.Combine(DataLocation.Directory, FileName);

    /// <summary>
    /// Beside the layout from a load that failed until the user has said that the bar that came up instead is right
    /// (<see cref="Confirm"/>); names where the unreadable files were put, one a line. A file, so that a restart before the
    /// answer does not make an empty bar the right one.
    /// </summary>
    public string UnconfirmedPath => FilePath + ".unconfirmed";

    /// <summary>
    /// Where the bar is saved while <see cref="FilePath"/> is there and can be neither read nor moved (review 85 L1): nobody is
    /// without a bar, and the file is not written over. Once the file can be read it is the bar again, and this one goes to the
    /// history; once it can be moved, unread, this one takes its place.
    /// </summary>
    public string MeanwhilePath => FilePath + ".meanwhile";

    /// <summary>The same after the user has chosen that bar (<see cref="Confirm"/>): it takes the file's place as soon as the file can be moved.</summary>
    public string ChosenPath => FilePath + ".chosen";

    /// <summary>What a failed load can leave beside a layout of the usual name.</summary>
    internal static readonly string[] BesideNames = [FileName + ".unconfirmed", FileName + ".meanwhile", FileName + ".chosen"];

    /// <summary>How long a file that does not read is tried again before the load goes on without it.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The bar: the file, or what is left when it cannot be read (see <see cref="LoadResult"/>). Only when another program holds
    /// a file there is none yet (<see cref="LoadResult.IsBusy"/>): that may be over in a moment, so the user is asked.
    /// </summary>
    public LoadResult Load() => LoadOnce(isAnyway: false);

    /// <summary>The answer "start without it" to a file another program holds: it is left alone, and the bar is saved at <see cref="MeanwhilePath"/>.</summary>
    public LoadResult LoadAnyway() => LoadOnce(isAnyway: true);

    /// <summary>The user said that the bar is right, or chose another: from now on it is uploaded and tidied up after as always.</summary>
    public void Confirm()
    {
        try
        {
            if (_savesTo == MeanwhilePath)
            {
                _savesTo = ChosenPath;
                if (File.Exists(MeanwhilePath))
                {
                    File.Move(MeanwhilePath, ChosenPath, overwrite: true);
                }
            }

            File.Delete(UnconfirmedPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.AppLog.Default.Warning("Layout", $"The answer could not be noted beside {FilePath}; the question comes again at the next start: {ex.Message}");
        }
    }

    private LoadResult LoadOnce(bool isAnyway)
    {
        _loadedNewerVersion = null;
        _newerVersionPreserved = false;
        _savesTo = null;
        var until = isAnyway ? TimeSpan.Zero : Patience;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Outcome Look(string path, out LauncherLayout found, out string? problem)
        {
            while (true)
            {
                var outcome = Read(path, out found, out problem, out var mayPass);
                if (!mayPass || watch.Elapsed >= until)
                {
                    return outcome;
                }

                Thread.Sleep(100);
            }
        }

        switch (Look(ChosenPath, out var chosen, out var chosenError))
        {
            case Outcome.Read:
                _savesTo = ChosenPath;
                if (TakePlace())
                {
                    TryMove(ChosenPath, FilePath, out _);
                }

                return Finish(chosen);
            case Outcome.Busy when !isAnyway:
                return Busy(ChosenPath, chosenError);
            case Outcome.Unreadable:
                SetAside(ChosenPath, "corrupt", out _);
                break;
        }

        var main = Look(FilePath, out var layout, out var error);
        if (main == Outcome.Read)
        {
            var kept = File.Exists(MeanwhilePath) && History.Record(MeanwhilePath, force: true);
            if (kept)
            {
                TryDelete(MeanwhilePath);
            }

            return Finish(layout) with { IsMeanwhileInHistory = kept };
        }

        // Nothing is moved or replaced while one of the files is held: it may be the better bar.
        var meanwhile = Look(MeanwhilePath, out var fromMeanwhile, out _);
        var backup = Look(BackupPath, out var fromBackup, out var backupError);
        if (!isAnyway && (main == Outcome.Busy || backup == Outcome.Busy))
        {
            return main == Outcome.Busy ? Busy(FilePath, error) : Busy(BackupPath, backupError);
        }

        if (main == Outcome.Missing && backup == Outcome.Missing && meanwhile == Outcome.Missing && !File.Exists(UnconfirmedPath))
        {
            return new LoadResult(new LauncherLayout(), IsFirstRun: true, CorruptFileBackupPath: null, Error: null);
        }

        // What cannot be read is moved to a name of its own, the backup too, as the second save would replace it (L2). What cannot
        // even be moved stays, and the bar is saved beside it: an ordinary save would put it in the good backup's place.
        var isLeftAlone = main == Outcome.Busy || backup == Outcome.Busy;
        string? movedFile = null, movedBackup = null;
        if (!isLeftAlone && main == Outcome.Unreadable)
        {
            movedFile = SetAside(FilePath, "corrupt", out _);
            isLeftAlone = movedFile is null;
        }

        if (!isLeftAlone && backup == Outcome.Unreadable)
        {
            movedBackup = SetAside(BackupPath, "corrupt", out _);
            isLeftAlone = movedBackup is null;
        }

        if (isLeftAlone || (meanwhile == Outcome.Read && !TryMove(MeanwhilePath, FilePath, out _)))
        {
            _savesTo = MeanwhilePath;
        }

        var moved = new[] { movedFile, movedBackup }.OfType<string>().ToArray();
        if (moved.Length > 0 || !isLeftAlone)
        {
            MarkUnconfirmed(moved); // left alone it needs no mark: the next start finds it as it is
        }

        var (bar, isFromBackup) = meanwhile == Outcome.Read ? (fromMeanwhile, false) : backup == Outcome.Read ? (fromBackup, true) : (new LauncherLayout(), false);
        var result = Finish(bar, main is Outcome.Unreadable or Outcome.Busy ? error ?? CoreStrings.Layout_Empty : backup == Outcome.Read ? null : backupError);
        var places = new List<string>();
        places.AddRange(Lines(result.UnreadableKeptAt).Where(place => !moved.Contains(place))); // an earlier start's
        if (main is Outcome.Unreadable or Outcome.Busy)
        {
            places.Add(movedFile ?? FilePath);
        }

        if (backup is Outcome.Unreadable or Outcome.Busy)
        {
            places.Add(movedBackup ?? BackupPath);
        }

        return result with
        {
            CorruptFileBackupPath = movedFile,
            RecoveredFromBackup = isFromBackup,
            IsFromMeanwhile = meanwhile == Outcome.Read,
            IsUnconfirmed = true,
            UnreadableKeptAt = places.Count == 0 ? null : string.Join('\n', places),
        };
    }

    private static LoadResult Busy(string path, string? error) =>
        new(new LauncherLayout(), IsFirstRun: false, CorruptFileBackupPath: null, error) { IsBusy = true, UnreadableKeptAt = path };

    /// <summary>Makes <see cref="FilePath"/> free for the bar the user chose: what is there, and a backup that does not read, get names of their own.</summary>
    private bool TakePlace()
    {
        if (Read(BackupPath, out _, out _, out _) is not (Outcome.Read or Outcome.Missing) && SetAside(BackupPath, "replaced", out _) is null)
        {
            return false;
        }

        if (File.Exists(FilePath) && SetAside(FilePath, "replaced", out _) is null)
        {
            return false;
        }

        _savesTo = null;
        return true;
    }

    private static string[] Lines(string? text) => text?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    /// <summary>Adds to what the mark says already: the first file put aside is the user's own, and a later start must still name it (L3).</summary>
    private void MarkUnconfirmed(IEnumerable<string> moved)
    {
        try
        {
            File.WriteAllText(UnconfirmedPath, string.Join('\n', Lines(UnconfirmedSince()).Union(moved)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.AppLog.Default.Warning("Layout", $"{UnconfirmedPath} could not be written: {ex.Message}"); // this start still asks
        }
    }

    /// <summary>The places the mark names, when there is a mark; empty when it names none.</summary>
    private string? UnconfirmedSince()
    {
        try
        {
            return File.Exists(UnconfirmedPath) ? File.ReadAllText(UnconfirmedPath).Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    public void Save(LauncherLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        System.IO.Directory.CreateDirectory(Directory);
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

        History.Record(_savesTo ?? FilePath);
        var tempPath = Path.Combine(Directory, Path.GetRandomFileName() + ".tmp");
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            if (_savesTo is not null && (_savesTo != ChosenPath || !TakePlace()))
            {
                File.Move(tempPath, _savesTo, overwrite: true);
                return;
            }

            if (File.Exists(FilePath))
            {
                File.Replace(tempPath, FilePath, BackupPath, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, FilePath);
            }

            TryDelete(ChosenPath); // it is in its place now
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    private LoadResult Finish(LauncherLayout layout, string? error = null)
    {
        layout.Settings ??= new LauncherSettings();
        layout.Items ??= [];
        layout.Version = LauncherLayout.FormatOf(layout.Version);
        int? newerVersion = layout.Version > LauncherLayout.CurrentVersion ? layout.Version : null;
        _loadedNewerVersion = newerVersion;
        var since = UnconfirmedSince();
        return new LoadResult(layout, IsFirstRun: false, CorruptFileBackupPath: null, error)
        {
            NewerVersion = newerVersion,
            IsUnconfirmed = since is not null,
            UnreadableKeptAt = string.IsNullOrEmpty(since) ? null : since,
            SavedBeside = _savesTo,
        };
    }

    private enum Outcome
    {
        Read,
        Missing,

        /// <summary>It is no layout, or it cannot be read at all: a bad sector, rights.</summary>
        Unreadable,

        /// <summary>Another program holds it: the one trouble that passes by itself.</summary>
        Busy,
    }

    /// <param name="mayPass">The file could not be got at, which another look may mend.</param>
    private static Outcome Read(string path, out LauncherLayout layout, out string? error, out bool mayPass)
    {
        layout = new LauncherLayout();
        error = null;
        mayPass = false;
        string json;
        try
        {
            if (!File.Exists(path))
            {
                return Outcome.Missing;
            }

            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Outcome.Missing; // gone since the look
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            mayPass = true;
            return IsHeld(ex) ? Outcome.Busy : Outcome.Unreadable;
        }

        try
        {
            if (Parse(json) is { } parsed)
            {
                layout = parsed;
                return Outcome.Read;
            }

            error = CoreStrings.Layout_Empty;
        }
        catch (JsonException ex)
        {
            error = ex.Message;
        }

        return Outcome.Unreadable;
    }

    /// <summary>A sharing or lock violation, which only another program's open file gives.</summary>
    private static bool IsHeld(Exception ex) =>
        ex is IOException && ((ex.HResult & 0xFFFF) is 32 or 33 || (!OperatingSystem.IsWindows() && ex.HResult == 11)); // EWOULDBLOCK, for the tests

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
            UnknownProperties.Mend(layout?.ExtensionData);
            return layout;
        }
        catch (Exception ex) when (ex is not JsonException && IsContentError(ex))
        {
            throw new JsonException(ex.Message, ex);
        }
    }

    /// <summary>Before the first save over a layout written by a newer version, keep that original next to the file.</summary>
    private void PreserveNewerVersionOnce()
    {
        if (_loadedNewerVersion is not { } version || _newerVersionPreserved)
        {
            return;
        }

        _newerVersionPreserved = true;
        try
        {
            if (File.Exists(FilePath))
            {
                File.Copy(FilePath, $"{FilePath}.v{version}.json", overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort; the unknown items are preserved inside the normal save anyway.
        }
    }

    /// <summary>Gives a file a free name beside its own, which it returns; <see langword="null"/> when it cannot be moved.</summary>
    private static string? SetAside(string path, string why, out string? error)
    {
        var aside = $"{path}.{why}-{DateTime.Now:yyyyMMdd-HHmmss}";
        for (var i = 2; File.Exists(aside); i++)
        {
            aside = $"{path}.{why}-{DateTime.Now:yyyyMMdd-HHmmss}-{i}";
        }

        return TryMove(path, aside, out error) ? aside : null;
    }

    private static bool TryMove(string from, string to, out string? error)
    {
        error = null;
        try
        {
            File.Move(from, to);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            Diagnostics.AppLog.Default.Warning("Layout", $"{from} could not be moved to {to}: {ex.Message}");
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.AppLog.Default.Warning("Layout", $"{path} could not be deleted: {ex.Message}");
        }
    }
}

/// <summary>Outcome of <see cref="LayoutStorage.Load"/>. Always carries a usable layout, unless it <see cref="IsBusy"/>.</summary>
public sealed record LoadResult(LauncherLayout Layout, bool IsFirstRun, string? CorruptFileBackupPath, string? Error)
{
    /// <summary>True when the main file was missing or unreadable and <c>layout.json.bak</c> was used instead.</summary>
    public bool RecoveredFromBackup { get; init; }

    /// <summary>Set when the file was written by a newer version of the app; its unknown items are kept as placeholders.</summary>
    public int? NewerVersion { get; init; }

    /// <summary>
    /// Another program holds the file <see cref="UnreadableKeptAt"/> names, for as long as it was tried: the layout here is no
    /// bar. Load again, or <see cref="LayoutStorage.LoadAnyway"/>.
    /// </summary>
    public bool IsBusy { get; init; }

    /// <summary>
    /// The layout is not what the user last saw: this load failed, or an earlier one did and the user has not yet said that the
    /// bar is right (<see cref="LayoutStorage.Confirm"/>). Until then it is not uploaded and no picture is deleted for it.
    /// </summary>
    public bool IsUnconfirmed { get; init; }

    /// <summary>Where the unreadable files of this and an earlier load are, one a line; <see langword="null"/> when there are none.</summary>
    public string? UnreadableKeptAt { get; init; }

    /// <summary>The bar is the one that was saved beside a file that could not be read at an earlier start.</summary>
    public bool IsFromMeanwhile { get; init; }

    /// <summary>The file can be read again, and the bar that was used in the meantime is among the earlier layouts.</summary>
    public bool IsMeanwhileInHistory { get; init; }

    /// <summary>Where the bar is saved while its file is left alone; <see langword="null"/> when it is saved there as always.</summary>
    public string? SavedBeside { get; init; }
}
