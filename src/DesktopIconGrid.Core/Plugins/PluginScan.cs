using System.Collections.Concurrent;

namespace DesktopIconGrid.Core.Plugins;

public enum PluginPlaceKind
{
    /// <summary><c>plugins\</c> in the sync place: a file's name must say what it is.</summary>
    Sync,

    /// <summary>What other PCs sent here for this (<see cref="PluginInbox"/>).</summary>
    Received,

    /// <summary>A folder the user named.</summary>
    Folder,
}

public sealed record PluginPlace(string Folder, PluginPlaceKind Kind);

public enum PluginPlaceState
{
    Looked,

    /// <summary>The folder is not there or cannot be read.</summary>
    NotReachable,

    /// <summary>It did not answer in time; what was found until then is given.</summary>
    TooSlow,

    /// <summary>A look from before has not come back yet, so no other was begun.</summary>
    NoAnswer,

    /// <summary>More folders than are looked into.</summary>
    NotLooked,
}

/// <summary>A package that could be installed here.</summary>
/// <param name="Hash">Its SHA-256 once it was read whole (<see cref="PluginScan.ReadWholeAsync"/>); until then <see langword="null"/>.</param>
/// <param name="ClaimedHash">The first 16 of it as the file's name says, or <see langword="null"/>; not looked into before <paramref name="Hash"/> is there.</param>
public sealed record FoundPlugin(PluginPlace Place, string FilePath, long Size, string? Hash, string? ClaimedHash, PluginManifest Manifest)
{
    /// <summary>The file as the sync place lists it, when it is there; of one on Google Drive <see cref="FilePath"/> is only its name for the window.</summary>
    public SharedPluginFile? Shared { get; init; }

    /// <summary>Whether it is, or says it is, the package with this hash.</summary>
    public bool IsOrSaysItIs(string hash) => Hash is not null ? Hash == hash : ClaimedHash is not null && hash.StartsWith(ClaimedHash, StringComparison.Ordinal);
}

/// <summary>A file with a package's ending that could not, and why.</summary>
public sealed record RefusedPluginFile(PluginPlace Place, string FilePath, PluginProblem Problem, string Detail)
{
    /// <summary>As <see cref="FoundPlugin.Shared"/>.</summary>
    public SharedPluginFile? Shared { get; init; }
}

/// <param name="IsCut">There were more files than are looked at.</param>
public sealed record PluginPlaceResult(PluginPlace Place, PluginPlaceState State, IReadOnlyList<FoundPlugin> Found, IReadOnlyList<RefusedPluginFile> Refused, bool IsCut);

/// <summary>
/// Looks for packages in folders, when the window asks. Each folder's own level only, files with the package's ending only, and
/// each folder on a thread of its own that is given up after a time: a share that does not answer holds no one. Nothing is
/// installed, moved or changed, a link is not followed, and a file kept online only is not read.
/// <para>
/// A look reads each package's list and manifest only; the whole is read, and its hash known, one at a time when the window asks
/// (<see cref="ReadWholeAsync"/>). What a file held is remembered by its path, size and date, which a file can keep while its content
/// changes: so what is remembered is for the list and nothing else. An approval is of the hash of the file as
/// <see cref="PluginStore.Install"/> reads it then, never of one from here (review 85 P10).
/// </para>
/// </summary>
public sealed class PluginScan(PluginVersion app)
{
    /// <summary>How many folders of their own a user can name.</summary>
    public const int MaxFolders = 16;

    /// <summary>Those and what other PCs sent here.</summary>
    public const int MaxPlaces = MaxFolders + 1;

    public const int MaxPackages = 200;

    /// <summary>When more files than this are remembered, they are forgotten: a user may go through many folders.</summary>
    private const int MaxRemembered = MaxPlaces * MaxPackages;

    /// <summary>FILE_ATTRIBUTE_OFFLINE, RECALL_ON_OPEN and RECALL_ON_DATA_ACCESS: reading the file would fetch it.</summary>
    private const FileAttributes OnlineOnly = (FileAttributes)0x441000;

    private readonly ConcurrentDictionary<string, Remembered> _remembered = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many packages were opened so far (tests: what is remembered is not read again).</summary>
    internal int Opened => _opened;

    private int _opened;

    /// <summary>The looks that have not come back, by folder: a share that hangs costs one thread and not one for each look (review 93 X9).</summary>
    private readonly ConcurrentDictionary<string, Task> _running = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For tests: called on the folder's thread before it is looked into.</summary>
    internal Action<PluginPlace>? Before { get; set; }

    /// <summary>For tests: the attributes of a file, which only a sync program sets, and a fault in the middle of one.</summary>
    internal Func<FileInfo, FileAttributes> AttributesOf { get; set; } = file => file.Attributes;

    /// <param name="each">How long one folder may take.</param>
    public async Task<IReadOnlyList<PluginPlaceResult>> LookAsync(IReadOnlyList<PluginPlace> places, TimeSpan each, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(places);
        if (_remembered.Count > MaxRemembered)
        {
            _remembered.Clear();
        }

        var looks = await Task.WhenAll(places.Take(MaxPlaces).Select(place => LookIntoAsync(place, each, cancellationToken))).ConfigureAwait(false);
        var results = new List<PluginPlaceResult>();
        var left = MaxPackages;
        foreach (var look in looks) // the limit for all in the places' order, whichever was quicker
        {
            var found = look.Found.Take(left).ToList();
            left -= found.Count;
            var refused = look.Refused.Take(left).ToList();
            left -= refused.Count;
            results.Add(look with { Found = found, Refused = refused, IsCut = look.IsCut || found.Count < look.Found.Count || refused.Count < look.Refused.Count });
        }

        results.AddRange(places.Skip(MaxPlaces).Select(place => new PluginPlaceResult(place, PluginPlaceState.NotLooked, [], [], false)));
        return results;
    }

    /// <summary>
    /// Reads a found package whole: the same with its <see cref="FoundPlugin.Hash"/>, or why it is refused after all. For the one the
    /// user chose, and in the background one after another for those that say nothing of themselves.
    /// </summary>
    public Task<(FoundPlugin? Found, RefusedPluginFile? Refused)> ReadWholeAsync(FoundPlugin found, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(found);
        return Whole();

        async Task<(FoundPlugin?, RefusedPluginFile?)> Whole()
        {
            var (whole, refused) = await ReadWholeAsync(found.Place, found.FilePath, cancellationToken).ConfigureAwait(false);
            return (whole is null ? null : whole with { Shared = found.Shared }, refused is null ? null : refused with { Shared = found.Shared });
        }
    }

    /// <summary>Reads one file whole that the user gave by name, wherever it is.</summary>
    public Task<(FoundPlugin? Found, RefusedPluginFile? Refused)> ReadFileAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return ReadWholeAsync(new PluginPlace(Path.GetDirectoryName(path) ?? string.Empty, PluginPlaceKind.Folder), path, cancellationToken);
    }

    private Task<(FoundPlugin? Found, RefusedPluginFile? Refused)> ReadWholeAsync(PluginPlace place, string path, CancellationToken cancellationToken)
    {
        return Task.Run<(FoundPlugin?, RefusedPluginFile?)>(() =>
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.LinkTarget is not null)
                {
                    throw new PluginException(PluginProblem.NotReadable, file.Name); // gone since the look, or a link now
                }

                if ((AttributesOf(file) & OnlineOnly) != 0)
                {
                    throw new PluginException(PluginProblem.OnlineOnly, file.Name);
                }

                var (size, written) = (file.Length, file.LastWriteTimeUtc);
                if (_remembered.TryGetValue(path, out var known) && known is { Hash: { } read, Manifest: { } manifest } && known.Size == size && known.Written == written
                    && PluginPackage.IsNameOf(file.Name, manifest, read, place.Kind == PluginPlaceKind.Sync) && manifest.RunsOn(app))
                {
                    return (new FoundPlugin(place, path, size, read, PluginPackage.ClaimOf(file.Name)?.Hash, manifest), null);
                }

                Interlocked.Increment(ref _opened);
                using var package = PluginPackage.Open(path);
                _remembered[path] = new Remembered(size, written, package.Hash, package.Manifest, null, string.Empty); // also of one that is not what its name says: the next look knows
                if (!PluginPackage.IsNameOf(file.Name, package.Manifest, package.Hash, place.Kind == PluginPlaceKind.Sync))
                {
                    throw new PluginException(PluginProblem.NameIsNotContent, package.Hash);
                }

                if (!package.Manifest.RunsOn(app))
                {
                    throw new PluginException(PluginProblem.NeedsNewerBar, $"api {package.Manifest.Api}, minApp {package.Manifest.MinApp}");
                }

                return (new FoundPlugin(place, path, size, package.Hash, PluginPackage.ClaimOf(file.Name)?.Hash, package.Manifest), null);
            }
            catch (PluginException ex)
            {
                return (null, new RefusedPluginFile(place, path, ex.Problem, ex.Detail));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return (null, new RefusedPluginFile(place, path, PluginProblem.NotReadable, new PluginException(PluginProblem.NotReadable, ex.Message).Detail));
            }
        }, cancellationToken);
    }

    private async Task<PluginPlaceResult> LookIntoAsync(PluginPlace place, TimeSpan each, CancellationToken cancellationToken)
    {
        var look = new Look(place);
        if (_running.TryGetValue(place.Folder, out var before) && await Task.WhenAny(before, Task.Delay(each, cancellationToken)).ConfigureAwait(false) != before)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return look.Result(PluginPlaceState.NoAnswer);
        }

        using var given = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = given.Token; // the look outlives `given` when it is given up
        var work = Task.Factory.StartNew(() => LookInto(look, token), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        _running[place.Folder] = work;
        var state = await Task.WhenAny(work, Task.Delay(each, cancellationToken)).ConfigureAwait(false) == work
            ? await work.ConfigureAwait(false)
            : PluginPlaceState.TooSlow;
        await given.CancelAsync().ConfigureAwait(false); // it stops at its next file; one that hangs in Windows is left alone
        cancellationToken.ThrowIfCancellationRequested();
        return look.Result(state);
    }

    private PluginPlaceState LookInto(Look look, CancellationToken cancellationToken)
    {
        try
        {
            Before?.Invoke(look.Place);
            var files = new List<FileInfo>();
            foreach (var file in new DirectoryInfo(look.Place.Folder).EnumerateFiles("*" + PluginPackage.Extension, new EnumerationOptions { AttributesToSkip = 0, MatchCasing = MatchCasing.CaseInsensitive }))
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return PluginPlaceState.TooSlow;
                }

                if (files.Count == MaxPackages)
                {
                    look.Cut(); // whichever the folder gave first: a folder is not read to its end for an order
                    break;
                }

                files.Add(file);
            }

            foreach (var file in files.OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return PluginPlaceState.TooSlow;
                }

                try
                {
                    LookAt(look, file);
                }
                catch (Exception ex)
                {
                    // Whatever one file does, the others are listed (review 85 P1).
                    look.Add(new RefusedPluginFile(look.Place, file.FullName, PluginProblem.NotReadable, new PluginException(PluginProblem.NotReadable, ex.Message).Detail));
                }
            }

            return PluginPlaceState.Looked;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return PluginPlaceState.NotReachable;
        }
    }

    private void LookAt(Look look, FileInfo file)
    {
        var attributes = AttributesOf(file);
        if ((attributes & FileAttributes.ReparsePoint) != 0 && file.LinkTarget is not null)
        {
            return; // a link to somewhere else; a sync program's own files are marked so too and are none
        }

        if ((attributes & OnlineOnly) != 0)
        {
            look.Add(new RefusedPluginFile(look.Place, file.FullName, PluginProblem.OnlineOnly, file.Name));
            return;
        }

        if (!_remembered.TryGetValue(file.FullName, out var known) || known.Size != file.Length || known.Written != file.LastWriteTimeUtc)
        {
            known = Read(file);
            if (known.Problem is not PluginProblem.NotReadable)
            {
                _remembered[file.FullName] = known; // one that is being written is looked at again
            }
        }

        var shared = look.Place.Kind == PluginPlaceKind.Sync ? new SharedPluginFile(file.Name, file.FullName, known.Size, known.Written) : null;
        var (found, refused) = Judge(look.Place, file.FullName, file.Name, known, shared);
        if (found is not null)
        {
            look.Add(found);
        }
        else
        {
            look.Add(refused!);
        }
    }

    /// <summary>Remembers what a package of the sync place turned out to be once it was fetched whole, so that the next look refuses one that lies in its name.</summary>
    public void Learn(SharedPluginFile file, PluginManifest manifest, string hash)
    {
        ArgumentNullException.ThrowIfNull(file);
        _remembered["drive:" + file.Locator] = new Remembered(file.Size, file.Modified?.UtcDateTime ?? default, hash, manifest, null, string.Empty);
    }

    /// <summary>
    /// Copies a package so that it can be looked at while nobody changes it: no more of it than a package may have, whatever it has become
    /// since it was listed, and not one that is only online (review 93 X2).
    /// </summary>
    public async Task CopyAsync(string path, string target, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        try
        {
            await using var to = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await CopyAsync(path, to, AttributesOf, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            File.Delete(target);
            throw;
        }
    }

    /// <summary>The one copy of a package's file, for the sync folder too (review 94 Y4).</summary>
    internal static async Task CopyAsync(string path, Stream target, Func<FileInfo, FileAttributes> attributesOf, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var file = new FileInfo(path);
        if (!file.Exists || Sync.FileLinks.IsLink(file))
        {
            throw new PluginException(PluginProblem.NotReadable, file.Name);
        }

        if ((attributesOf(file) & OnlineOnly) != 0)
        {
            throw new PluginException(PluginProblem.OnlineOnly, file.Name);
        }

        await using var limited = new LimitedStream(target);
        await using var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await from.CopyToAsync(limited, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A package that is not on a disk of this PC: what was read of it is remembered as a file's is, by its id, its size and its date.</summary>
    /// <param name="shown">Its name for the window.</param>
    /// <param name="open">Opens it for reading in pieces; called only for what is not remembered.</param>
    internal (FoundPlugin? Found, RefusedPluginFile? Refused) Read(PluginPlace place, string shown, SharedPluginFile file, Func<Stream> open)
    {
        if (file.Size < 0)
        {
            return (null, new RefusedPluginFile(place, shown, PluginProblem.NotReadable, "no size") { Shared = file }); // none of Drive's own kinds is a package
        }

        var (key, written) = ("drive:" + file.Locator, file.Modified?.UtcDateTime ?? default);
        if (!_remembered.TryGetValue(key, out var known) || known.Size != file.Size || known.Written != written)
        {
            known = file.Size > PluginPackage.MaxBytes ? new Remembered(file.Size, written, null, null, PluginProblem.TooLarge, $"{file.Size} bytes") : Read(() => PluginPackage.Open(open()), file.Size, written);
            if (known.Problem is not PluginProblem.NotReadable)
            {
                _remembered[key] = known;
            }
        }

        return Judge(place, shown, file.Name, known, file);
    }

    /// <summary>Whether what was read of a file can be offered from this place under this name.</summary>
    private (FoundPlugin? Found, RefusedPluginFile? Refused) Judge(PluginPlace place, string path, string name, Remembered known, SharedPluginFile? shared)
    {
        if (known.Manifest is not { } manifest)
        {
            return Refuse(known.Problem!.Value, known.Detail);
        }

        var claim = PluginPackage.ClaimOf(name);
        if (known.Hash is { } hash ? !PluginPackage.IsNameOf(name, manifest, hash, shared is not null) : claim is { } says ? says.Version != manifest.Version.ToString() : shared is not null)
        {
            return Refuse(PluginProblem.NameIsNotContent, known.Hash ?? name);
        }

        return manifest.RunsOn(app)
            ? (new FoundPlugin(place, path, known.Size, known.Hash, claim?.Hash, manifest) { Shared = shared }, null)
            : Refuse(PluginProblem.NeedsNewerBar, $"api {manifest.Api}, minApp {manifest.MinApp}");

        (FoundPlugin?, RefusedPluginFile?) Refuse(PluginProblem problem, string detail) => (null, new RefusedPluginFile(place, path, problem, detail) { Shared = shared });
    }

    private Remembered Read(FileInfo file) => Read(() => PluginPackage.Open(file.FullName), file.Length, file.LastWriteTimeUtc);

    private Remembered Read(Func<PluginPackage> open, long size, DateTime written)
    {
        Interlocked.Increment(ref _opened);
        try
        {
            using var package = open();
            return new Remembered(size, written, null, package.Manifest, null, string.Empty);
        }
        catch (PluginException ex)
        {
            return new Remembered(size, written, null, null, ex.Problem, ex.Detail);
        }
    }

    private sealed record Remembered(long Size, DateTime Written, string? Hash, PluginManifest? Manifest, PluginProblem? Problem, string Detail);

    /// <summary>What one folder gave so far; its thread may still be adding when the result is taken.</summary>
    private sealed class Look(PluginPlace place)
    {
        private readonly Lock _gate = new();
        private readonly List<FoundPlugin> _found = [];
        private readonly List<RefusedPluginFile> _refused = [];
        private bool _isCut;

        public PluginPlace Place => place;

        public void Add(FoundPlugin found)
        {
            lock (_gate)
            {
                _found.Add(found);
            }
        }

        public void Add(RefusedPluginFile refused)
        {
            lock (_gate)
            {
                _refused.Add(refused);
            }
        }

        public void Cut()
        {
            lock (_gate)
            {
                _isCut = true;
            }
        }

        public PluginPlaceResult Result(PluginPlaceState state)
        {
            lock (_gate)
            {
                return new PluginPlaceResult(place, state, [.. _found], [.. _refused], _isCut);
            }
        }
    }
}
