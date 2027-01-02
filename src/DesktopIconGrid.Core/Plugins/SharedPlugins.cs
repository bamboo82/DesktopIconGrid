using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Core.Plugins;

/// <summary>A package in the sync place as its list shows it, before anything of it is read.</summary>
/// <param name="Locator">Its path in a sync folder, its file id on Drive.</param>
public sealed record SharedPluginFile(string Name, string Locator, long Size, DateTimeOffset? Modified)
{
    /// <summary>The first 16 of the hash, as the name says; <see langword="null"/> for a name that says none.</summary>
    public string? ClaimedHash => PluginPackage.ClaimOf(Name)?.Hash;
}

/// <summary>
/// The folder <c>plugins\</c> in the sync place (0.21.0 plan 56): a sync folder's, or the one under the app's own folder on Google
/// Drive. Others can write there, so what is in it is only ever offered: nothing of it is installed, approved or tidied away by itself.
/// Only packages are listed, written and deleted.
/// </summary>
public interface ISharedPlugins
{
    /// <summary>Tells one place from another.</summary>
    string Key { get; }

    Task<IReadOnlyList<SharedPluginFile>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Lists with what each package says of itself: its list and its manifest are read, nothing is unpacked or kept.</summary>
    Task<PluginPlaceResult> LookAsync(PluginScan scan, TimeSpan each, CancellationToken cancellationToken);

    /// <summary>Puts a package there under <paramref name="name"/>, whole or not at all; one of that name stays as it is.</summary>
    Task UploadAsync(string name, Stream package, CancellationToken cancellationToken);

    /// <summary>Copies a package to <paramref name="target"/>; a longer one than a package may be ends with <see cref="PluginProblem.TooLarge"/>.</summary>
    Task FetchAsync(SharedPluginFile file, Stream target, CancellationToken cancellationToken);

    Task DeleteAsync(SharedPluginFile file, CancellationToken cancellationToken);
}

/// <summary>What an upload of this PC's packages did.</summary>
/// <param name="Seen">The first 16 of each hash that is in the place now or was put there before: none of them is put there again by itself.</param>
/// <param name="NoRoom">The names of those for which the place has no room.</param>
public sealed record PluginUpload(int Uploaded, IReadOnlyList<string> Seen, IReadOnlyList<string> NoRoom);

public static class SharedPlugins
{
    public const string FolderName = "plugins";

    /// <summary>All packages in the place together; nothing more is put there beyond it.</summary>
    public const long MaxTotalBytes = 500L << 20;

    /// <summary>How many hashes a PC remembers to have seen there.</summary>
    public const int MaxSeen = 500;

    /// <summary>
    /// Puts the packages of this PC's approved plugins into the place, each once: one that was there and was deleted, here or on
    /// another PC, does not come back. Only the packages as they were approved; no data, no password, no approval.
    /// </summary>
    public static async Task<PluginUpload> UploadAsync(ISharedPlugins place, IEnumerable<KnownPlugin> installed, IReadOnlyCollection<string> seen, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(installed);
        ArgumentNullException.ThrowIfNull(seen);
        var there = await place.ListAsync(cancellationToken).ConfigureAwait(false);
        var total = there.Sum(file => Math.Max(0, file.Size));
        var claimed = there.Select(file => file.ClaimedHash).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var known = seen.ToHashSet(StringComparer.Ordinal);
        var noRoom = new List<string>();
        var uploaded = 0;
        foreach (var plugin in installed.Where(plugin => plugin.IsApproved))
        {
            var hash = plugin.Hash[..16];
            if (claimed.Contains(hash) || known.Contains(hash))
            {
                known.Add(hash);
                continue;
            }

            try
            {
                using var package = PluginStore.OpenPackage(plugin.Place, plugin.Hash); // held: nobody writes to it until it is there
                var name = PluginPackage.SharedName(package.Manifest, package.Hash);
                await using var bytes = new FileStream(plugin.Place.PackageFile, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                if (total + bytes.Length > MaxTotalBytes)
                {
                    noRoom.Add(name);
                    AppLog.Default.Warning("Plugins", $"{name} is not put into the sync place: with it the packages there would be over {MaxTotalBytes >> 20} MB");
                    continue;
                }

                await place.UploadAsync(name, bytes, cancellationToken).ConfigureAwait(false);
                total += bytes.Length;
                uploaded++;
                known.Add(hash);
                AppLog.Default.Info("Plugins", $"{name} was put into the sync place for the other PCs ({bytes.Length:N0} bytes)");
            }
            catch (PluginException ex)
            {
                AppLog.Default.Warning("Plugins", $"{plugin.Place.Id} {plugin.Place.Version} is not put into the sync place: {ex.Message}");
            }
        }

        return new PluginUpload(uploaded, [.. known.Order(StringComparer.Ordinal).TakeLast(MaxSeen)], noRoom);
    }
}

/// <summary><c>&lt;sync folder&gt;\plugins\</c>.</summary>
public sealed class FolderSharedPlugins(string syncFolder) : ISharedPlugins
{
    private const string PartEnding = ".part";

    public string Folder { get; } = Path.Combine(Path.GetFullPath(syncFolder), SharedPlugins.FolderName);

    public string Key => "folder:" + Folder.ToUpperInvariant();

    public Task<IReadOnlyList<SharedPluginFile>> ListAsync(CancellationToken cancellationToken) => Task.Run<IReadOnlyList<SharedPluginFile>>(() =>
    {
        SyncFolderIsThere();
        return !Directory.Exists(Folder) ? [] :
        [
            .. new DirectoryInfo(Folder).EnumerateFiles("*" + PluginPackage.Extension)
                .Where(file => !FileLinks.IsLink(file))
                .Select(file => new SharedPluginFile(file.Name, file.FullName, file.Length, file.LastWriteTimeUtc)),
        ];
    }, cancellationToken);

    public async Task<PluginPlaceResult> LookAsync(PluginScan scan, TimeSpan each, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scan);
        var place = new PluginPlace(Folder, PluginPlaceKind.Sync);
        var look = (await scan.LookAsync([place], each, cancellationToken).ConfigureAwait(false))[0];

        // The folder is made with the first package: until then a sync folder that answers is an empty place.
        return look.State == PluginPlaceState.NotReachable && await Task.Run(() => Directory.Exists(syncFolder), cancellationToken).WaitAsync(each, cancellationToken).ConfigureAwait(false) && !Directory.Exists(Folder)
            ? look with { State = PluginPlaceState.Looked }
            : look;
    }

    public Task UploadAsync(string name, Stream package, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        SyncFolderIsThere();
        var target = PathOf(name);
        if (File.Exists(target))
        {
            return; // its name says what it is, and whoever asks for it checks that
        }

        Directory.CreateDirectory(Folder);
        var part = target + PartEnding; // never listed half written
        try
        {
            await using (var to = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await package.CopyToAsync(to, cancellationToken).ConfigureAwait(false);
            }

            File.Move(part, target, overwrite: false);
        }
        catch (Exception ex)
        {
            File.Delete(part);
            if (ex is IOException && File.Exists(target))
            {
                return; // another PC was quicker
            }

            throw;
        }
    }, cancellationToken);

    public Task FetchAsync(SharedPluginFile file, Stream target, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(file);
        await using var from = new FileStream(PathOf(file.Name), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var limited = new LimitedStream(target);
        await from.CopyToAsync(limited, cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    public Task DeleteAsync(SharedPluginFile file, CancellationToken cancellationToken) => Task.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(file);
        SyncFolderIsThere();
        File.Delete(PathOf(file.Name));
    }, cancellationToken);

    /// <summary>A package's path in the folder, whatever a listing said of it.</summary>
    private string PathOf(string name) =>
        Path.GetFileName(name) == name && name.EndsWith(PluginPackage.Extension, StringComparison.OrdinalIgnoreCase) ? Path.Combine(Folder, name) : throw new PluginException(PluginProblem.BadPath, name);

    private void SyncFolderIsThere()
    {
        if (!Directory.Exists(syncFolder))
        {
            throw new DirectoryNotFoundException($"The sync folder \"{syncFolder}\" is not there.");
        }
    }
}

/// <summary>
/// <c>DesktopIconGrid/plugins/</c> on Google Drive, under the permission the app already has: it sees only what a bar put there. What a
/// package says of itself is read from its end and its manifest, without the rest.
/// </summary>
public sealed class DriveSharedPlugins(IDriveFiles files, string? account) : ISharedPlugins
{
    /// <summary>How the window names the place.</summary>
    public const string ShownFolder = "Google Drive/DesktopIconGrid/" + SharedPlugins.FolderName;

    private string? _folderId;

    public string Key => "drive:" + (account ?? string.Empty).ToUpperInvariant();

    public async Task<IReadOnlyList<SharedPluginFile>> ListAsync(CancellationToken cancellationToken) =>
        await FolderAsync(create: false, cancellationToken).ConfigureAwait(false) is not { } folder ? [] :
        [
            .. (await Guarded(() => files.ListChildrenAsync(folder, cancellationToken)).ConfigureAwait(false))
                .Where(entry => !entry.IsFolder && entry.Name.EndsWith(PluginPackage.Extension, StringComparison.OrdinalIgnoreCase))
                .Select(entry => new SharedPluginFile(entry.Name, entry.Id, entry.Size ?? long.MaxValue, entry.ModifiedTime)),
        ];

    public async Task<PluginPlaceResult> LookAsync(PluginScan scan, TimeSpan each, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scan);
        var place = new PluginPlace(ShownFolder, PluginPlaceKind.Sync);
        var found = new List<FoundPlugin>();
        var refused = new List<RefusedPluginFile>();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(each);
        try
        {
            var all = await ListAsync(limit.Token).ConfigureAwait(false);
            foreach (var file in all.OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase).Take(PluginScan.MaxPackages))
            {
                var (one, problem) = await Task.Run(
                    () => scan.Read(place, $"{ShownFolder}/{ShowableText.Mend(file.Name, "\uFFFD")}", file, () => new RangeStream(file.Size, (from, count) => files.DownloadRangeAsync(file.Locator, from, count, limit.Token))), limit.Token).ConfigureAwait(false);
                if (one is not null)
                {
                    found.Add(one);
                }
                else
                {
                    refused.Add(problem!);
                }
            }

            return new PluginPlaceResult(place, PluginPlaceState.Looked, found, refused, all.Count > PluginScan.MaxPackages);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new PluginPlaceResult(place, PluginPlaceState.TooSlow, found, refused, false);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or DriveException or InvalidOperationException)
        {
            AppLog.Default.Info("Plugins", $"The plugins on Google Drive could not be listed: {ex.Message}");
            return new PluginPlaceResult(place, PluginPlaceState.NotReachable, found, refused, false);
        }
    }

    public async Task UploadAsync(string name, Stream package, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(package);
        var folder = (await FolderAsync(create: true, cancellationToken).ConfigureAwait(false))!;
        await Guarded(() => files.UploadAsync(folder, name, "application/octet-stream", package, package.Length, existingFileId: null, progress: null, cancellationToken)).ConfigureAwait(false);
    }

    public async Task FetchAsync(SharedPluginFile file, Stream target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        await using var limited = new LimitedStream(target);
        await files.DownloadAsync(file.Locator, limited, progress: null, cancellationToken).ConfigureAwait(false);
    }

    public Task DeleteAsync(SharedPluginFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        return files.DeleteEntryAsync(file.Locator, cancellationToken);
    }

    /// <summary>A folder deleted on Drive is looked for anew the next time.</summary>
    private async Task<T> Guarded<T>(Func<Task<T>> work)
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (DriveException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            _folderId = null;
            throw;
        }
    }

    private async Task<string?> FolderAsync(bool create, CancellationToken cancellationToken)
    {
        if (_folderId is { } known)
        {
            return known;
        }

        var app = await files.AppFolderIdAsync(cancellationToken).ConfigureAwait(false);
        var folder = await OldestAsync().ConfigureAwait(false);
        if (folder is null && create)
        {
            var made = await files.CreateFolderAsync(app, SharedPlugins.FolderName, cancellationToken).ConfigureAwait(false);
            folder = await OldestAsync().ConfigureAwait(false) ?? made.Id; // another PC may have made one at the same moment
        }

        return _folderId = folder;

        async Task<string?> OldestAsync() => (await files.ListChildrenAsync(app, cancellationToken).ConfigureAwait(false))
            .Where(entry => entry.IsFolder && entry.Name == SharedPlugins.FolderName)
            .OrderBy(entry => entry.CreatedTime ?? entry.ModifiedTime ?? DateTimeOffset.MaxValue).ThenBy(entry => entry.Id, StringComparer.Ordinal)
            .FirstOrDefault()?.Id;
    }
}

/// <summary>Writes on to another stream until more came than a package may have; that one stays open.</summary>
internal sealed class LimitedStream(Stream target) : Stream
{
    private long _left = PluginPackage.MaxBytes;

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        Take(buffer.Length);
        target.Write(buffer);
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Take(buffer.Length);
        return target.WriteAsync(buffer, cancellationToken);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush() => target.Flush();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    private void Take(int count)
    {
        if ((_left -= count) < 0)
        {
            throw new PluginException(PluginProblem.TooLarge, "download");
        }
    }
}

/// <summary>
/// A file elsewhere, read in pieces as they are asked for and each kept: a zip's list is at its end, and its manifest is one small entry.
/// Reading blocks, so only on a thread that may.
/// </summary>
internal sealed class RangeStream(long length, Func<long, int, Task<byte[]>> fetch) : Stream
{
    internal const int PieceSize = 64 * 1024;

    private readonly Dictionary<long, byte[]> _pieces = [];

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => length;

    public override long Position { get; set; }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (buffer.Length == 0 || Position >= length || Position < 0)
        {
            return 0;
        }

        var number = Position / PieceSize;
        if (!_pieces.TryGetValue(number, out var piece))
        {
            var from = number * PieceSize;
            var size = (int)Math.Min(PieceSize, length - from);
            try
            {
                piece = fetch(from, size).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is not (IOException or OutOfMemoryException))
            {
                throw new IOException(ex.Message, ex); // the file could not be read, which says nothing about what is in it
            }

            if (piece.Length != size)
            {
                throw new EndOfStreamException("The file is shorter than its list says.");
            }

            _pieces[number] = piece;
        }

        var at = (int)(Position % PieceSize);
        var read = Math.Min(buffer.Length, piece.Length - at);
        piece.AsSpan(at, read).CopyTo(buffer);
        Position += read;
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => Position + offset,
        _ => length + offset,
    };

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
