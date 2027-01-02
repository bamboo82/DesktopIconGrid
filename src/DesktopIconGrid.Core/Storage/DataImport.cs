using System.Globalization;
using System.Text.Json;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Core.Storage;

/// <summary>What an import copied, what it kept aside, and what went wrong.</summary>
/// <param name="Copied">The files and folders copied, by name.</param>
/// <param name="KeptAside">The target's files that were in the way, as they are named now (<c>….before-import-&lt;date&gt;</c>).</param>
/// <param name="Problem">Why it stopped, when it did: then nothing was copied, and the target's files have their names again but for those in <paramref name="KeptAside"/>.</param>
public sealed record DataImportResult(IReadOnlyList<string> Copied, IReadOnlyList<string> KeptAside, string? Problem);

/// <summary>
/// Copies a bar's data from one data folder to another (0.13.0 WP1): this PC's bar into a portable copy, or the data to
/// the folder chosen in Settings. What makes the bar: <c>layout.json</c>, <c>workspaces.json</c>, <c>usage.json</c>,
/// and the folders of the files it uses, <c>icons\</c> (pictures from the web) and <c>sounds\</c> (recordings), with
/// the bar's paths to them made the target's (review 33 R4: a portable copy is made to travel). Not what belongs to one
/// copy or one PC: <c>command-trust.json</c> (approvals are given where a command runs), the Google sign-in,
/// <c>sync.json</c> (its link to an account or a folder, and the device id: two copies must not be one device),
/// <c>this-pc.json</c>, <c>drives.json</c> and <c>accounts.json</c> (a PC's own drives and passwords, plan 52), <c>phones.json</c> (the phones paired with a PC, plan 55), the plugins and
/// what is known of them (<c>plugins\</c>, <c>plugin-trust.json</c>, <c>plugin-arrivals.json</c>, <c>plugin-inbox\</c>, <c>plugin-data\</c>, <c>plugin-cache\</c>, <c>plugin-secrets.json</c>, plan 56), the logs, the layout's history and the Drive cache. A bar that is held (<see cref="LayoutStorage.IsUnconfirmed"/>) is held in the
/// target too, and brings the files found at its starts along in the history: a copy is no answer to the question whether it is the
/// right bar (review 86). Everything is prepared in a folder of its own in the target first, and only then changes places with what is
/// there; a step that fails takes the ones before it back (review 87). A file already in the target is renamed
/// <c>&lt;name&gt;.before-import-&lt;date&gt;</c> first: nothing is written over.
/// </summary>
public static class DataImport
{
    /// <summary>The files copied, in this order: the bar last.</summary>
    public static IReadOnlyList<string> Files { get; } = [WorkspacePositions.FileName, UsageLog.FileName, LayoutStorage.FileName];

    /// <summary>The folders of files the bar uses, copied whole before the bar; the background pictures since 0.15.0 (WP5).</summary>
    public static IReadOnlyList<string> Folders { get; } = ["icons", "sounds", Models.BackgroundImage.FolderName];

    /// <summary>The name a file in the way is given: <c>layout.json.before-import-20261121-093000</c>.</summary>
    public static string KeptAsideName(string path, DateTimeOffset now) =>
        $"{path}.before-import-{now.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}";

    /// <summary>Whether <paramref name="source"/> has a bar to bring.</summary>
    public static bool HasBar(string source) => LayoutStorage.IsIn(source);

    /// <summary>
    /// The file Settings leaves in a portable copy's data folder when its user asked to bring this PC's bar in: the bar
    /// restarts, and the start does it before it reads the bar, so the bar that asked writes nothing over it.
    /// </summary>
    public const string RequestFile = "import-this-pc.request";

    /// <summary>
    /// Whether a portable copy asks at start to use this PC's bar: its data is where <c>portable.txt</c> says, that folder
    /// is not <c>%LocalAppData%</c>'s and has no bar of its own yet, and <c>%LocalAppData%</c> has one.
    /// </summary>
    public static bool OffersThisPcBar(bool portable, string dataDirectory, string thisPcDirectory) =>
        portable
        && !DataLocation.SameFolder(dataDirectory, thisPcDirectory)
        && !HasBar(dataDirectory)
        && HasBar(thisPcDirectory);

    /// <param name="source">The data folder copied from.</param>
    /// <param name="target">The data folder copied to; made when missing.</param>
    /// <param name="appDrive">
    /// For a portable target, the drive its program runs from as <see cref="DataLocation.StorageDrive"/> gives it: the
    /// bar's paths on that drive are written with <c>%APPDRIVE%</c>, as a portable copy writes them when they are entered.
    /// </param>
    /// <param name="deviceId">This PC's id: of a shortcut's own locations, only this PC's is written so (review 33 R6).</param>
    /// <param name="running">
    /// The storage of the bar that runs in <paramref name="source"/>, when one does and has saved: what is copied is that bar,
    /// wherever it is saved now. Without one it is the bar a start would show there.
    /// </param>
    public static DataImportResult Run(string source, string target, string? appDrive, DateTimeOffset now, string? deviceId = null, LayoutStorage? running = null) =>
        Run(source, target, appDrive, now, deviceId, running, LayoutFiles.Disk);

    internal static DataImportResult Run(string source, string target, string? appDrive, DateTimeOffset now, string? deviceId, LayoutStorage? running, LayoutFiles files)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        if (DataLocation.SameFolder(source, target))
        {
            return new DataImportResult([], [], null); // nothing to bring
        }

        var copied = new List<string>();
        var swap = new Swap(files, now);
        string? staging = null;
        try
        {
            files.MakeFolder(target);
            foreach (var old in files.ListFolders(target, LayoutStorage.StagingPrefix + "*"))
            {
                files.DeleteFolder(old); // an import that was cut short
            }

            staging = Path.Combine(target, $"{LayoutStorage.StagingPrefix}{Guid.NewGuid():N}");
            files.MakeFolder(staging);
            var prepared = new List<string>();
            void Prepare(string from, string name)
            {
                var to = Path.Combine(staging, name);
                files.MakeFolder(Path.GetDirectoryName(to)!);
                files.Copy(from, to);
                prepared.Add(name);
            }

            foreach (var folder in Folders.Where(folder => Directory.Exists(Path.Combine(source, folder))))
            {
                foreach (var file in Directory.EnumerateFiles(Path.Combine(source, folder), "*", SearchOption.AllDirectories))
                {
                    Prepare(file, Path.GetRelativePath(source, file));
                }

                copied.Add(folder);
            }

            foreach (var name in Files.Where(name => name != LayoutStorage.FileName && File.Exists(Path.Combine(source, name))))
            {
                Prepare(Path.Combine(source, name), name);
                copied.Add(name);
            }

            var bar = running ?? new LayoutStorage(Path.Combine(source, LayoutStorage.FileName));
            var layout = running is null ? bar.Peek() : running.SavedTo;
            LayoutStorage.Held? held = null;
            if (layout is not null)
            {
                held = bar.IsUnconfirmed ? bar.Hold(layout) : null;
                CopyLayout(layout, Path.Combine(staging, LayoutStorage.FileName), source, target, appDrive, deviceId, files);
                held = held is null ? null : held with { Aside = PrepareAside(held, Path.Combine(staging, "aside"), files) };
                copied.Add(LayoutStorage.FileName);
            }

            // Everything that can be wrong with the source has gone wrong by now; from here on files only change their names.
            foreach (var name in prepared)
            {
                var to = Path.Combine(target, name);
                files.MakeFolder(Path.GetDirectoryName(to)!);
                swap.KeepAside(to, name);
                swap.Place(Path.Combine(staging, name), to);
            }

            if (layout is not null)
            {
                PlaceBar(Path.Combine(staging, LayoutStorage.FileName), new LayoutStorage(Path.Combine(target, LayoutStorage.FileName), null, files), held, swap, files);
            }

            return new DataImportResult(copied, swap.KeptAside, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            swap.PutBack();
            return new DataImportResult([], swap.KeptAside, ex.Message);
        }
        finally
        {
            try
            {
                if (staging is not null)
                {
                    files.DeleteFolder(staging);
                }
            }
            catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
            {
                Diagnostics.AppLog.Default.Warning("App", $"{staging} could not be removed: {ex.Message}"); // the next import does it, or a start there
            }
        }
    }

    /// <summary>The files put aside in the source, copied to <paramref name="folder"/>, as the mark that comes along names them.</summary>
    private static List<(string From, string Name)> PrepareAside(LayoutStorage.Held held, string folder, LayoutFiles files)
    {
        var prepared = new List<(string, string)>();
        files.MakeFolder(folder);
        foreach (var (from, name) in held.Aside)
        {
            var to = Path.Combine(folder, name);
            try
            {
                files.Copy(from, to);
                prepared.Add((to, name));
            }
            catch (Exception ex) when (LayoutFiles.IsTrouble(ex) && Path.GetFileName(from) != name)
            {
                // Still in its own place in the source, where nobody can read it: it stays there.
                Diagnostics.AppLog.Default.Warning("App", $"{from} could not be read, so it was not copied: {ex.Message}");
            }
        }

        return prepared;
    }

    /// <summary>
    /// Puts the bar in its place. Where there is another bar, the mark comes first and names where that one's files go, so that
    /// after an end at any point the next start there is a held one that names them; it goes last, unless the bar that came is held.
    /// </summary>
    private static void PlaceBar(string prepared, LayoutStorage there, LayoutStorage.Held? held, Swap swap, LayoutFiles files)
    {
        var inTheWay = there.Beside().Where(path => path != there.UnconfirmedPath).Concat(files.IsThere(there.FilePath) ? [there.FilePath] : []).ToList();
        var isMarked = held is not null || inTheWay.Count > 0 || files.IsThere(there.UnconfirmedPath);
        if (isMarked)
        {
            var names = new List<string>();
            foreach (var (from, name) in held?.Aside ?? [])
            {
                var to = swap.FreeName(Path.Combine(there.Directory, name));
                swap.Place(from, to);
                names.Add(to);
            }

            there.History.KeepsAllStarts = true;
            foreach (var (from, kind) in held?.Starts ?? [])
            {
                if (!there.History.Keep(from, kind, out var added))
                {
                    throw new IOException($"{from} → {there.History.Directory}");
                }

                if (added is not null)
                {
                    swap.Undo(() => files.Delete(added));
                }
            }

            swap.CopyAside(there.UnconfirmedPath);
            if (!there.MarkWith(names.Concat(inTheWay.Select(swap.AsideNameOf))))
            {
                throw new IOException(there.UnconfirmedPath);
            }
        }

        foreach (var path in inTheWay)
        {
            swap.KeepAside(path, Path.GetFileName(path)); // what is left there of another bar would be taken for this one's
        }

        swap.Place(prepared, there.FilePath);
        if (isMarked && held is null)
        {
            files.Delete(there.UnconfirmedPath);
        }
    }

    /// <summary>The steps of an import that change the target, each with what takes it back.</summary>
    private sealed class Swap(LayoutFiles files, DateTimeOffset now)
    {
        private readonly List<(Action Back, string? Shown)> _steps = [];

        /// <summary>The target's files that have another name now.</summary>
        public IReadOnlyList<string> KeptAside => [.. _steps.Select(step => step.Shown).OfType<string>()];

        public void Undo(Action back, string? shown = null) => _steps.Add((back, shown));

        public void Place(string from, string to)
        {
            files.Move(from, to, overwrite: false);
            Undo(() => files.Delete(to));
        }

        public string AsideNameOf(string path) => FreeName(KeptAsideName(path, now));

        /// <summary>Renames a file in the way to <see cref="KeptAsideName"/>, and notes it as <paramref name="shown"/> is named, kept aside.</summary>
        public void KeepAside(string path, string shown)
        {
            if (!files.IsThere(path))
            {
                return;
            }

            var aside = AsideNameOf(path);
            files.Move(path, aside, overwrite: false);
            Undo(() => files.Move(aside, path, overwrite: false), Path.Combine(Path.GetDirectoryName(shown) ?? string.Empty, Path.GetFileName(aside)));
        }

        /// <summary>The same for a file that is about to be written over, so that there is one at its place all the time.</summary>
        public void CopyAside(string path)
        {
            if (!files.IsThere(path))
            {
                Undo(() =>
                {
                    if (files.IsThere(path))
                    {
                        files.Delete(path);
                    }
                });
                return;
            }

            var aside = AsideNameOf(path);
            files.Copy(path, aside);
            Undo(() => files.Move(aside, path, overwrite: true), Path.GetFileName(aside));
        }

        /// <summary><paramref name="path"/>, or <c>path-2</c>, <c>path-3</c>… when a file of that name is there already.</summary>
        public string FreeName(string path)
        {
            var candidate = path;
            for (var number = 2; files.IsThere(candidate); number++)
            {
                candidate = $"{path}-{number}";
            }

            return candidate;
        }

        /// <summary>Takes every step back, the last first; what cannot be is left in <see cref="KeptAside"/>.</summary>
        public void PutBack()
        {
            var left = new List<(Action, string?)>();
            foreach (var step in Enumerable.Reverse(_steps))
            {
                try
                {
                    step.Back();
                }
                catch (Exception ex) when (LayoutFiles.IsTrouble(ex))
                {
                    left.Insert(0, step);
                    Diagnostics.AppLog.Default.Error("App", $"An import that failed could not be taken back in full{(step.Shown is null ? string.Empty : $", {step.Shown} keeps that name")}: {ex.Message}");
                }
            }

            _steps.Clear();
            _steps.AddRange(left);
        }
    }

    /// <summary>
    /// The bar, with its paths to the source's pictures made the target's and those on the program's drive written with
    /// <c>%APPDRIVE%</c>, written by the layout's own save. With nothing to change it is copied as it is; so is one that
    /// cannot be read (it is not moved aside in the source) and one written by a newer version (what this version does not
    /// know is not rewritten). The source is only read.
    /// </summary>
    private static void CopyLayout(string from, string to, string source, string target, string? appDrive, string? deviceId, LayoutFiles files)
    {
        LauncherLayout? layout;
        try
        {
            layout = LayoutStorage.Parse(LayoutStorage.TextOf(files.Read(from)));
        }
        catch (JsonException)
        {
            layout = null;
        }

        if (layout is null || LauncherLayout.FormatOf(layout.Version) > LauncherLayout.CurrentVersion)
        {
            files.WriteNew(to, files.Read(from));
            return;
        }

        layout.Settings ??= new LauncherSettings();
        layout.Items ??= [];
        var moved = WithFilesOf(layout, source, target);
        if (!moved && appDrive is null)
        {
            files.WriteNew(to, files.Read(from));
            return;
        }

        new LayoutStorage(to, null, files).Save(WithAppDrive(layout, appDrive, deviceId));
    }

    /// <summary>
    /// Points every icon of <paramref name="layout"/> that is a picture in the source's <c>icons\</c> to the same picture
    /// in the target's (review 33 R4); true when one was. A path is compared as it is used: variables expanded,
    /// <c>%APPDRIVE%</c> too, either separator. An item this version cannot read stays as it is. Recordings need nothing: their files are named after their icons.
    /// </summary>
    public static bool WithFilesOf(LauncherLayout layout, string source, string target)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var moved = false;
        foreach (var item in Walk(layout.Items))
        {
            if (item is not UnknownItem && item.IconPath is { } icon && Inside(icon, Path.Combine(source, "icons")) is { } rest)
            {
                item.IconPath = Path.Combine(target, "icons", rest);
                moved = true;
            }
        }

        return moved;
    }

    /// <summary>The part of <paramref name="path"/> under <paramref name="folder"/>, or <see langword="null"/> when it is not under it.</summary>
    private static string? Inside(string path, string folder)
    {
        var used = Environment.ExpandEnvironmentVariables(path.Trim()).Replace('/', '\\');
        var prefix = folder.Replace('/', '\\').TrimEnd('\\') + "\\";
        return used.Length > prefix.Length && used.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? used[prefix.Length..].Replace('\\', Path.DirectorySeparatorChar)
            : null;
    }

    /// <summary>
    /// <paramref name="layout"/> with every path on <paramref name="appDrive"/> written as <c>%APPDRIVE%</c>: each
    /// shortcut's shared location, start folder and icon, each group's and special icon's icon, and of the locations kept
    /// per PC only this PC's (<paramref name="deviceId"/>): another PC's own path on the same letter is that PC's
    /// (review 33 R6). The layout itself, unchanged, when there is no such drive.
    /// </summary>
    public static LauncherLayout WithAppDrive(LauncherLayout layout, string? appDrive, string? deviceId = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (appDrive is null)
        {
            return layout;
        }

        foreach (var item in Walk(layout.Items).Where(item => item is not UnknownItem))
        {
            if (item.IconPath is { } icon)
            {
                item.IconPath = DataLocation.WithAppDrive(icon, appDrive);
            }

            if (item is not ShortcutItem shortcut)
            {
                continue;
            }

            shortcut.Location = DataLocation.WithAppDrive(shortcut.Location, appDrive);
            if (shortcut.StartIn is { } startIn)
            {
                shortcut.StartIn = DataLocation.WithAppDrive(startIn, appDrive);
            }

            if (deviceId is not null && shortcut.Locations is { } byDevice && byDevice.TryGetValue(deviceId, out var own))
            {
                byDevice[deviceId] = DataLocation.WithAppDrive(own, appDrive);
            }
        }

        return layout;
    }

    private static IEnumerable<LauncherItem> Walk(IEnumerable<LauncherItem> items)
    {
        foreach (var item in items)
        {
            yield return item;
            if (item is GroupItem group)
            {
                foreach (var inner in Walk(group.Items))
                {
                    yield return inner;
                }
            }
        }
    }
}
