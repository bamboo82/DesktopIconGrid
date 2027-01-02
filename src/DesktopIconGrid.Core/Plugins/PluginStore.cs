namespace DesktopIconGrid.Core.Plugins;

/// <param name="HashStart">The first 16 of the package's SHA-256, as its folder's name has them; the whole is the trust's, or the package's own, and only the whole stands for a package.</param>
/// <param name="Folder">The unpacked files.</param>
/// <param name="PackageFile">The package itself, kept beside the folder: what is approved on another PC, sent and put into the sync place.</param>
public sealed record InstalledPlugin(string Id, PluginVersion Version, string HashStart, string Folder, string PackageFile);

/// <summary>
/// The installed plugins of a data folder: <c>plugins\&lt;id&gt;\&lt;version&gt;-&lt;first 16 of its hash&gt;\</c> and beside each the package it came
/// from. Installing approves nothing: that is <see cref="PluginTrust"/>'s, and what it approved is compared with what lies here
/// before every start (<see cref="FirstChange"/>). A folder is never changed once it is there.
/// </summary>
public sealed class PluginStore
{
    public const string FolderName = "plugins";

    private const string Temporary = ".tmp-";

    /// <param name="app">This bar: a package for a later one is not installed.</param>
    public PluginStore(string dataDirectory, PluginVersion app)
    {
        App = app;
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        Root = Path.Combine(dataDirectory, FolderName);
    }

    public string Root { get; }

    /// <summary>The bar whose plugins these are.</summary>
    public PluginVersion App { get; }

    /// <summary>How much of a package's hash its place's name has. Fewer only in tests, where two packages must share a place.</summary>
    internal int HashDigits { get; init; } = 16;

    /// <summary>
    /// Installs a package and gives what an approval of it holds: made from a copy on this PC's own drive, so that what is hashed,
    /// unpacked and kept is one content, on a share without locks too (review 85 P11).
    /// </summary>
    /// <param name="package">As it was shown to the user: a copy with another hash is refused.</param>
    /// <exception cref="PluginException">The package is refused; nothing of it is left.</exception>
    /// <exception cref="IOException">It could not be written, or the same version is in use.</exception>
    public (InstalledPlugin Plugin, PluginApproval Approval) Install(PluginPackage package, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var temporary = NewTemporary();
        try
        {
            var copy = Path.Combine(temporary, "package");
            using (var to = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                package.CopyTo(to);
            }

            var unpacked = Path.Combine(temporary, "files");
            InstalledPlugin plugin;
            PluginApproval approval;
            using (var own = PluginPackage.Open(copy))
            {
                if (own.Hash != package.Hash)
                {
                    throw new PluginException(PluginProblem.ChangedMeanwhile, "the package changed while it was copied");
                }

                if (!own.Manifest.RunsOn(App))
                {
                    throw new PluginException(PluginProblem.NeedsNewerBar, $"api {own.Manifest.Api}, minApp {own.Manifest.MinApp}");
                }

                plugin = PlaceOf(own.Manifest.Id, own.Manifest.Version, own.Hash[..HashDigits]);
                if (IsAnothers(plugin, own.Hash))
                {
                    throw new PluginException(PluginProblem.PlaceTaken, plugin.Folder);
                }

                approval = new PluginApproval(own.Manifest.Id, own.Manifest.Version.ToString(), own.Hash, own.UnpackTo(unpacked, cancellationToken));
            }

            Directory.CreateDirectory(Path.GetDirectoryName(plugin.Folder)!);
            if (Directory.Exists(plugin.Folder) && FirstChange(plugin.Folder, approval.Files) is not null)
            {
                Directory.Move(plugin.Folder, Path.Combine(temporary, "before")); // someone changed it: this one is as the package has it
            }

            if (!Directory.Exists(plugin.Folder))
            {
                Directory.Move(unpacked, plugin.Folder);
            }

            BetweenMoves?.Invoke();
            File.Move(copy, plugin.PackageFile, overwrite: true);
            return (plugin, approval);
        }
        finally
        {
            Discard(temporary);
        }
    }

    /// <summary>For tests: where a program that ends leaves a folder without its package.</summary>
    internal Action? BetweenMoves { get; set; }

    /// <summary>Whether the package kept at a place is whole, belongs there, and is another one than <paramref name="hash"/> (review 85 P3).</summary>
    private static bool IsAnothers(InstalledPlugin place, string hash)
    {
        try
        {
            using var kept = OpenPackage(place, hash: null);
            return kept.Hash != hash;
        }
        catch (PluginException)
        {
            return false; // none, or a damaged one, which installing mends
        }
    }

    /// <summary>Everything installed, by id and version. A folder whose name is none of ours is left alone and not listed.</summary>
    public IReadOnlyList<InstalledPlugin> List()
    {
        var found = new List<InstalledPlugin>();
        foreach (var id in Folders(Root).Where(PluginManifest.IsId))
        {
            foreach (var name in Folders(Path.Combine(Root, id)))
            {
                if (Read(id, name) is { } place)
                {
                    found.Add(place);
                }
            }
        }

        return [.. found.OrderBy(plugin => plugin.Id, StringComparer.Ordinal).ThenBy(plugin => plugin.Version).ThenBy(plugin => plugin.HashStart, StringComparer.Ordinal)];
    }

    private static IReadOnlyList<string> Folders(string folder)
    {
        try
        {
            return [.. new DirectoryInfo(folder).EnumerateDirectories().Where(entry => entry.LinkTarget is null).Select(entry => entry.Name)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return []; // no plugins yet
        }
    }

    /// <summary>The place a folder's name says, or <see langword="null"/> when it is none of ours.</summary>
    private InstalledPlugin? Read(string id, string name) =>
        name.Split('-') is [var number, var hash] && PluginVersion.Parse(number) is { } version && IsHashStart(hash) && PluginManifest.IsId(id) ? PlaceOf(id, version, hash) : null;

    private bool IsHashStart(string text) => text.Length == HashDigits && text.All(char.IsAsciiHexDigitLower);

    /// <summary>The package an installed plugin came from, read anew and compared with its place's name and <paramref name="hash"/>.</summary>
    /// <param name="hash">The whole hash it must have, where one is approved; <see langword="null"/> only where none is.</param>
    /// <exception cref="PluginException">It is not there, or is another one now.</exception>
    public static PluginPackage OpenPackage(InstalledPlugin plugin, string? hash)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        var package = PluginPackage.Open(plugin.PackageFile);
        var isIt = false;
        try
        {
            isIt = package.Manifest.Id == plugin.Id && package.Manifest.Version == plugin.Version && package.Hash.StartsWith(plugin.HashStart, StringComparison.Ordinal)
                && (hash is null || string.Equals(package.Hash, hash, StringComparison.OrdinalIgnoreCase));
            if (isIt)
            {
                return package;
            }
        }
        finally
        {
            if (!isIt)
            {
                package.Dispose();
            }
        }

        throw new PluginException(PluginProblem.Changed, plugin.PackageFile);
    }

    /// <summary>The unpacked files with their sizes, for the window; none when they cannot be read.</summary>
    public static IReadOnlyList<PluginFile> FilesIn(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        try
        {
            return [.. PluginFolder.Files(folder).Take(PluginPackage.MaxEntries).Select(file => new PluginFile(file.Path, file.File.Length)).OrderBy(file => file.Path, StringComparer.Ordinal)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PluginException)
        {
            return [];
        }
    }

    /// <summary>
    /// The first difference between a folder and the files approved for it, or <see langword="null"/> when there is none: one that
    /// changed, one that is missing, one more, or a link. To be asked before every start. It finds an exchange by mistake or by a
    /// sync program, not a program that runs as the user and is quicker (plan 56, Q6).
    /// </summary>
    public static string? FirstChange(string folder, IReadOnlyDictionary<string, string> approved)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(approved);
        try
        {
            var seen = 0;
            foreach (var (path, file) in PluginFolder.Files(folder))
            {
                if (!approved.TryGetValue(path, out var hash) || !string.Equals(hash, PluginFolder.HashOf(file.FullName), StringComparison.OrdinalIgnoreCase))
                {
                    return path;
                }

                seen++;
            }

            return seen == approved.Count ? null : approved.Keys.FirstOrDefault(path => !File.Exists(Path.Combine(folder, path))) ?? folder;
        }
        catch (PluginException ex)
        {
            return ex.Detail;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Removes a plugin with all its versions, once its host has ended; false when a file is still in use, and then all of it is
    /// still there. Nothing but this PC's <c>plugins\</c> is touched.
    /// </summary>
    public bool Remove(string id)
    {
        if (!PluginManifest.IsId(id))
        {
            throw new ArgumentException("no plugin id", nameof(id));
        }

        return MoveAway([Path.Combine(Root, id)]);
    }

    /// <summary>Removes one version, after an update took its place.</summary>
    public bool Remove(InstalledPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        var place = Read(plugin.Id, $"{plugin.Version}-{plugin.HashStart}") ?? throw new ArgumentException("no installed plugin", nameof(plugin)); // paths are made here, not taken
        return MoveAway([place.Folder, place.PackageFile]);
    }

    /// <summary>
    /// Deletes what an install or a removal that was cut short left behind: temporary folders, and of a plugin's folder and its
    /// package the one without the other. Before any host starts.
    /// </summary>
    public void CleanUp()
    {
        if (!Directory.Exists(Root))
        {
            return;
        }

        foreach (var name in Folders(Root).Where(name => name.StartsWith(Temporary, StringComparison.Ordinal)))
        {
            Discard(Path.Combine(Root, name));
        }

        foreach (var id in Folders(Root).Where(PluginManifest.IsId))
        {
            var folder = Path.Combine(Root, id);
            try
            {
                var halves = Folders(folder).Select(name => Read(id, name)).OfType<InstalledPlugin>().Where(place => !File.Exists(place.PackageFile))
                    .Concat(Directory.GetFiles(folder, "*" + PluginPackage.Extension).Select(file => Read(id, Path.GetFileNameWithoutExtension(file))).OfType<InstalledPlugin>().Where(place => !Directory.Exists(place.Folder)))
                    .ToList();
                foreach (var half in halves)
                {
                    Diagnostics.AppLog.Default.Info("Plugins", $"{half.Folder} was half installed and is removed");
                    Remove(half);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Diagnostics.AppLog.Default.Warning("Plugins", $"{folder} could not be tidied up: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// A folder is moved first and deleted then: Windows refuses the move while a file in it is open, so none is left half deleted. It
    /// does not refuse for an assembly that is only loaded, which cannot be deleted either: that is asked before. A file that a scanner
    /// has for a moment is waited for. When one cannot be moved, those before it go back.
    /// </summary>
    private bool MoveAway(string[] paths)
    {
        for (var i = 1; ; i++)
        {
            if (TryMoveAway(paths) is not { } problem)
            {
                return true;
            }

            if (i == Tries)
            {
                Diagnostics.AppLog.Default.Warning("Plugins", $"Not removed: {problem}");
                return false;
            }

            Thread.Sleep(100);
        }
    }

    private const int Tries = 5;

    /// <returns>What stood in the way, with the file's name, or <see langword="null"/>.</returns>
    private string? TryMoveAway(string[] paths)
    {
        var temporary = NewTemporary();
        var moved = new Stack<(string From, string To)>();
        try
        {
            foreach (var file in paths.SelectMany(FilesOf))
            {
                try
                {
                    if (File.GetAttributes(file) is var attributes && attributes.HasFlag(FileAttributes.ReadOnly))
                    {
                        File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly); // it could not be deleted so either
                    }

                    new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose(); // Windows refuses to have a loaded one written to
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return $"{file}: {ex.Message}";
                }
            }

            foreach (var path in paths)
            {
                var to = Path.Combine(temporary, $"{moved.Count}");
                if (Move(path, to))
                {
                    moved.Push((path, to));
                }
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                while (moved.TryPop(out var last))
                {
                    Move(last.To, last.From);
                }
            }
            catch (Exception back) when (back is IOException or UnauthorizedAccessException)
            {
                Diagnostics.AppLog.Default.Warning("Plugins", $"A plugin was removed only in part: {back.Message}"); // CleanUp does the rest
            }

            return ex.Message;
        }
        finally
        {
            Discard(temporary);
        }

        // Not through a link: what it points to is not ours.
        static IEnumerable<string> FilesOf(string path) => Directory.Exists(path)
            ? Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint })
            : File.Exists(path) ? [path] : [];

        static bool Move(string from, string to)
        {
            if (Directory.Exists(from))
            {
                Directory.Move(from, to);
                return true;
            }

            if (File.Exists(from))
            {
                File.Move(from, to);
                return true;
            }

            return false;
        }
    }

    private string NewTemporary()
    {
        var folder = Path.Combine(Root, Temporary + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static void Discard(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.AppLog.Default.Warning("Plugins", $"{folder} could not be deleted yet: {ex.Message}"); // CleanUp, at a later start
        }
    }

    private InstalledPlugin PlaceOf(string id, PluginVersion version, string hashStart)
    {
        var folder = Path.Combine(Root, id, $"{version}-{hashStart}");
        return new InstalledPlugin(id, version, hashStart, folder, folder + PluginPackage.Extension);
    }
}
