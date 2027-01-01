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
    /// (<see cref="Confirm"/>); holds the place of the unreadable file. A file, so that a restart before the answer does not
    /// make an empty bar the right one.
    /// </summary>
    public string UnconfirmedPath => FilePath + ".unconfirmed";

    /// <summary>How long a file that another program holds is tried again before the load gives up (<see cref="LoadResult.IsBusy"/>).</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(2);

    public LoadResult Load()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var result = LoadOnce();
            if (!result.IsBusy || watch.Elapsed >= Patience)
            {
                return result;
            }

            Thread.Sleep(100);
        }
    }

    /// <summary>The user said that the bar is right, or chose another: from now on it is uploaded and tidied up after as always.</summary>
    public void Confirm()
    {
        try
        {
            File.Delete(UnconfirmedPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.AppLog.Default.Warning("Layout", $"{UnconfirmedPath} could not be deleted; the question comes again at the next start: {ex.Message}");
        }
    }

    private LoadResult LoadOnce()
    {
        _loadedNewerVersion = null;
        _newerVersionPreserved = false;

        var main = Read(FilePath, out var layout, out var error);
        if (main == Outcome.Read)
        {
            return Finish(layout, corruptBackup: null, error: null, recoveredFromBackup: false);
        }

        // Nothing is moved or replaced while one of the two files cannot be looked at: it may be the better bar.
        if (main == Outcome.Busy)
        {
            return Busy(error);
        }

        var backup = Read(BackupPath, out var fromBackup, out var backupError);
        if (backup == Outcome.Busy)
        {
            return Busy(backupError);
        }

        string? quarantined = null;
        if (main == Outcome.Unreadable)
        {
            // Keep it for inspection and fall back to the last good save.
            quarantined = QuarantineCorruptFile(out var cannotMove);
            if (quarantined is null)
            {
                return Busy(cannotMove); // the next save would put it in the good backup's place
            }
        }

        if (main == Outcome.Missing && backup == Outcome.Missing && !File.Exists(UnconfirmedPath))
        {
            return new LoadResult(new LauncherLayout(), IsFirstRun: true, CorruptFileBackupPath: null, Error: null);
        }

        if (main == Outcome.Unreadable || backup != Outcome.Missing)
        {
            MarkUnconfirmed(quarantined);
        }

        return backup == Outcome.Read
            ? Finish(fromBackup, quarantined, main == Outcome.Unreadable ? error : null, recoveredFromBackup: true)
            : Finish(new LauncherLayout(), quarantined, main == Outcome.Unreadable ? error ?? CoreStrings.Layout_Empty : backupError, recoveredFromBackup: false);
    }

    private static LoadResult Busy(string? error) => new(new LauncherLayout(), IsFirstRun: false, CorruptFileBackupPath: null, error) { IsBusy = true };

    private void MarkUnconfirmed(string? quarantined)
    {
        try
        {
            File.WriteAllText(UnconfirmedPath, quarantined ?? string.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.AppLog.Default.Warning("Layout", $"{UnconfirmedPath} could not be written: {ex.Message}"); // this start still asks
        }
    }

    /// <summary>The place of the unreadable file the mark names, when there is a mark; empty when it names none.</summary>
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

        var json = JsonSerializer.Serialize(layout, JsonOptions);
        History.Record(FilePath);
        var tempPath = Path.Combine(Directory, Path.GetRandomFileName() + ".tmp");
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(FilePath))
            {
                File.Replace(tempPath, FilePath, BackupPath, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, FilePath);
            }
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

    private LoadResult Finish(LauncherLayout layout, string? corruptBackup, string? error, bool recoveredFromBackup)
    {
        layout.Settings ??= new LauncherSettings();
        layout.Items ??= [];
        layout.Version = LauncherLayout.FormatOf(layout.Version);
        int? newerVersion = layout.Version > LauncherLayout.CurrentVersion ? layout.Version : null;
        _loadedNewerVersion = newerVersion;
        var failedNow = corruptBackup is not null || error is not null || recoveredFromBackup;
        var since = UnconfirmedSince();
        return new LoadResult(layout, IsFirstRun: false, corruptBackup, error)
        {
            RecoveredFromBackup = recoveredFromBackup,
            NewerVersion = newerVersion,
            IsUnconfirmed = failedNow || since is not null,
            UnreadableKeptAt = corruptBackup ?? (string.IsNullOrEmpty(since) ? null : since),
        };
    }

    private enum Outcome
    {
        Read,
        Missing,

        /// <summary>It was read and is no layout.</summary>
        Unreadable,

        /// <summary>It is there and could not be read: another program holds it, or this user may not.</summary>
        Busy,
    }

    private static Outcome Read(string path, out LauncherLayout layout, out string? error)
    {
        layout = new LauncherLayout();
        error = null;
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
            return Outcome.Busy;
        }

        try
        {
            if (JsonSerializer.Deserialize<LauncherLayout>(json, JsonOptions) is { } parsed)
            {
                layout = parsed;
                return Outcome.Read;
            }

            error = CoreStrings.Layout_Empty;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            error = ex.Message;
        }

        return Outcome.Unreadable;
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

    private string? QuarantineCorruptFile(out string? error)
    {
        var quarantinePath = $"{FilePath}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
        error = null;
        try
        {
            File.Move(FilePath, quarantinePath, overwrite: true);
            return quarantinePath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return null;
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
    /// A file is there and could not be read, or moved aside, for as long as it was tried: no bar may start from this, since its
    /// first save would put something older in the file's place.
    /// </summary>
    public bool IsBusy { get; init; }

    /// <summary>
    /// The layout is not what the user last saw: this load failed, or an earlier one did and the user has not yet said that the
    /// bar is right (<see cref="LayoutStorage.Confirm"/>). Until then it is not uploaded and no picture is deleted for it.
    /// </summary>
    public bool IsUnconfirmed { get; init; }

    /// <summary>Where the unreadable file of this or the earlier load was kept; <see langword="null"/> when there was none.</summary>
    public string? UnreadableKeptAt { get; init; }
}
