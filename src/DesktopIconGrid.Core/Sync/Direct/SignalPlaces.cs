using System.Net;

namespace DesktopIconGrid.Core.Sync.Direct;

/// <summary>A message as a listing of this PC's signal folder shows it, before it is read.</summary>
/// <param name="Name">The file's name (<see cref="SignalMessages.FileName"/>).</param>
/// <param name="Locator">The file's path in a sync folder, its file id on Drive.</param>
public sealed record SignalStamp(string Name, string Locator, long Size, DateTimeOffset? Modified);

/// <summary>
/// Where the signal messages are (0.19.0 plan 44 WP2): <c>signal\&lt;to id&gt;\</c> in the sync folder, or under the app's
/// folder on Google Drive. A PC lists, reads and deletes only in its own folder, and writes only its own messages into
/// another's; only files named as messages are listed; nobody deletes another PC's folder.
/// </summary>
public interface ISignalPlace
{
    /// <summary>Tells one place from another.</summary>
    string Key { get; }

    /// <summary>The messages waiting in <paramref name="ownId"/>'s folder (none when it is not there).</summary>
    Task<IReadOnlyList<SignalStamp>> ListAsync(string ownId, CancellationToken cancellationToken);

    /// <summary>A message's bytes, at most <see cref="SignalMessages.MaxBytes"/> + 1 of them (so a grown one reads as too large).</summary>
    Task<byte[]> ReadAsync(SignalStamp stamp, CancellationToken cancellationToken);

    /// <summary>Writes a message into its addressee's folder (made when missing), whole or not at all.</summary>
    Task WriteAsync(SignalMessage message, CancellationToken cancellationToken);

    /// <summary>Deletes a message from this PC's own folder.</summary>
    Task DeleteAsync(SignalStamp stamp, CancellationToken cancellationToken);

    /// <summary>
    /// Takes back this PC's own offer that was not answered, from its addressee's folder: a PC whose direct connection is
    /// off does not look there, so offers would wait for it. Only the file this PC wrote; nothing else there.
    /// </summary>
    Task WithdrawAsync(SignalMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// Whether <paramref name="message"/>, written by this PC, is still in its addressee's folder (plan 47 L7): not taken
    /// yet. Throws when the place cannot be asked.
    /// </summary>
    Task<bool> IsThereAsync(SignalMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// The check's first step (plan 47 W3.2): a small file is written in this PC's own signal folder and deleted again.
    /// Its name is not a signal message's, so nothing reads it. Throws when either fails.
    /// </summary>
    Task ProbeAsync(string ownId, CancellationToken cancellationToken);
}

/// <summary>The messages in a sync folder: <c>&lt;sync folder&gt;\signal\&lt;to id&gt;\&lt;from id&gt;-&lt;session&gt;.json</c>.</summary>
public sealed class FolderSignals(string syncFolder) : ISignalPlace
{
    private readonly string _root = Path.Combine(syncFolder, SignalMessages.FolderName);

    public string Key => "folder:" + Path.GetFullPath(_root).ToUpperInvariant();

    /// <summary>This PC's own folder, which the app watches.</summary>
    public string FolderOf(string ownId) => Path.Combine(_root, ownId.ToLowerInvariant());

    /// <summary>Makes this PC's own folder while its direct connection is on, so it can be watched before the first offer comes.</summary>
    public string MakeOwnFolder(string ownId)
    {
        SyncFolderIsThere();
        return Directory.CreateDirectory(FolderOf(ownId)).FullName;
    }

    public Task<IReadOnlyList<SignalStamp>> ListAsync(string ownId, CancellationToken cancellationToken)
    {
        SyncFolderIsThere();
        var folder = FolderOf(ownId);
        if (!Directory.Exists(folder))
        {
            return Task.FromResult<IReadOnlyList<SignalStamp>>([]);
        }

        var stamps = new List<SignalStamp>();
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.json"))
        {
            if (SignalMessages.NameOf(file.Name) is not null && (file.Attributes & FileAttributes.Directory) == 0 && !FileLinks.IsLink(file)) // a link is not read; OneDrive's own files are (review 70 E1)
            {
                stamps.Add(new SignalStamp(file.Name, file.FullName, file.Length, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero)));
            }
        }

        return Task.FromResult<IReadOnlyList<SignalStamp>>(stamps);
    }

    public async Task<byte[]> ReadAsync(SignalStamp stamp, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stamp);
        await using var stream = new FileStream(stamp.Locator, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
        var buffer = new byte[SignalMessages.MaxBytes + 1];
        var read = 0;
        int got;
        while (read < buffer.Length && (got = await stream.ReadAsync(buffer.AsMemory(read), cancellationToken).ConfigureAwait(false)) > 0)
        {
            read += got;
        }

        return buffer[..read];
    }

    public Task WriteAsync(SignalMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        SyncFolderIsThere();
        var folder = FolderOf(message.To);
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, SignalMessages.FileName(message.From, message.Session));
        var part = target + ".part"; // not "*.json": never listed half written
        File.WriteAllBytes(part, SignalMessages.Serialize(message));
        File.Move(part, target, overwrite: true);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(SignalStamp stamp, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stamp);
        File.Delete(stamp.Locator);
        return Task.CompletedTask;
    }

    public Task WithdrawAsync(SignalMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        SyncFolderIsThere();
        File.Delete(Path.Combine(FolderOf(message.To), SignalMessages.FileName(message.From, message.Session))); // nothing when it is gone
        return Task.CompletedTask;
    }

    /// <summary>A sync folder that is not there is a failed look, and nothing is made there (as for the cards, review 57 Q3).</summary>
    public Task<bool> IsThereAsync(SignalMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        SyncFolderIsThere();
        return Task.FromResult(File.Exists(Path.Combine(FolderOf(message.To), SignalMessages.FileName(message.From, message.Session))));
    }

    public Task ProbeAsync(string ownId, CancellationToken cancellationToken)
    {
        var probe = Path.Combine(MakeOwnFolder(ownId), SignalMessages.ProbeName());
        File.WriteAllBytes(probe, "check"u8.ToArray());
        File.Delete(probe);
        return Task.CompletedTask;
    }

    private void SyncFolderIsThere()
    {
        if (!Directory.Exists(syncFolder))
        {
            throw new DirectoryNotFoundException($"The sync folder \"{syncFolder}\" is not there.");
        }
    }
}

/// <summary>
/// The messages on Google Drive: <c>DesktopIconGrid/signal/&lt;to id&gt;/…</c> under the scope the app already has. The
/// oldest folder of a name is used when two PCs made one at once; folder ids are kept until Drive says "not found".
/// </summary>
public sealed class DriveSignals(IDriveFiles files, string? account) : ISignalPlace
{
    private readonly Dictionary<string, string> _folderIds = new(StringComparer.OrdinalIgnoreCase);
    private string? _rootId;

    public string Key => "drive:" + (account ?? string.Empty).ToUpperInvariant();

    public Task<IReadOnlyList<SignalStamp>> ListAsync(string ownId, CancellationToken cancellationToken) => Guarded<IReadOnlyList<SignalStamp>>(async () =>
    {
        if (await FolderOfAsync(ownId, create: false, cancellationToken).ConfigureAwait(false) is not { } folder)
        {
            return [];
        }

        return (await files.ListChildrenAsync(folder, cancellationToken).ConfigureAwait(false))
            .Where(entry => !entry.IsFolder && SignalMessages.NameOf(entry.Name) is not null)
            .Select(entry => new SignalStamp(entry.Name, entry.Id, entry.Size ?? long.MaxValue, entry.ModifiedTime))
            .ToList();
    });

    public Task<byte[]> ReadAsync(SignalStamp stamp, CancellationToken cancellationToken) => Guarded(async () =>
    {
        ArgumentNullException.ThrowIfNull(stamp);
        if (stamp.Size > SignalMessages.MaxBytes)
        {
            return new byte[SignalMessages.MaxBytes + 1]; // not downloaded: too large is all it says
        }

        using var buffer = new MemoryStream();
        await files.DownloadAsync(stamp.Locator, buffer, null, cancellationToken).ConfigureAwait(false);
        var bytes = buffer.ToArray();
        return bytes.Length > SignalMessages.MaxBytes ? bytes[..(SignalMessages.MaxBytes + 1)] : bytes;
    });

    public Task WriteAsync(SignalMessage message, CancellationToken cancellationToken) => Guarded<bool>(async () =>
    {
        ArgumentNullException.ThrowIfNull(message);
        var folder = (await FolderOfAsync(message.To, create: true, cancellationToken).ConfigureAwait(false))!;
        var bytes = SignalMessages.Serialize(message);
        using var content = new MemoryStream(bytes);
        await files.UploadAsync(folder, SignalMessages.FileName(message.From, message.Session), "application/json", content, bytes.Length, null, null, cancellationToken).ConfigureAwait(false);
        return true;
    });

    public Task DeleteAsync(SignalStamp stamp, CancellationToken cancellationToken) => Guarded(async () =>
    {
        ArgumentNullException.ThrowIfNull(stamp);
        await files.DeleteEntryAsync(stamp.Locator, cancellationToken).ConfigureAwait(false);
        return true;
    });

    public Task WithdrawAsync(SignalMessage message, CancellationToken cancellationToken) => Guarded(async () =>
    {
        ArgumentNullException.ThrowIfNull(message);
        if (await FolderOfAsync(message.To, create: false, cancellationToken).ConfigureAwait(false) is not { } folder)
        {
            return false;
        }

        var name = SignalMessages.FileName(message.From, message.Session);
        foreach (var entry in (await files.ListChildrenAsync(folder, cancellationToken).ConfigureAwait(false)).Where(entry => !entry.IsFolder && entry.Name == name))
        {
            await files.DeleteEntryAsync(entry.Id, cancellationToken).ConfigureAwait(false);
        }

        return true;
    });

    public Task<bool> IsThereAsync(SignalMessage message, CancellationToken cancellationToken) => Guarded(async () =>
    {
        ArgumentNullException.ThrowIfNull(message);
        if (await FolderOfAsync(message.To, create: false, cancellationToken).ConfigureAwait(false) is not { } folder)
        {
            return false;
        }

        var name = SignalMessages.FileName(message.From, message.Session);
        return (await files.ListChildrenAsync(folder, cancellationToken).ConfigureAwait(false)).Any(entry => !entry.IsFolder && entry.Name == name);
    });

    public Task ProbeAsync(string ownId, CancellationToken cancellationToken) => Guarded(async () =>
    {
        var folder = (await FolderOfAsync(ownId, create: true, cancellationToken).ConfigureAwait(false))!;
        var bytes = "check"u8.ToArray();
        using var content = new MemoryStream(bytes);
        var made = await files.UploadAsync(folder, SignalMessages.ProbeName(), "text/plain", content, bytes.Length, null, null, cancellationToken).ConfigureAwait(false);
        await files.DeleteEntryAsync(made.Id, cancellationToken).ConfigureAwait(false);
        return true;
    });

    private async Task<string?> FolderOfAsync(string id, bool create, CancellationToken cancellationToken)
    {
        if (_folderIds.TryGetValue(id, out var known))
        {
            return known;
        }

        if (_rootId is null)
        {
            var app = await files.AppFolderIdAsync(cancellationToken).ConfigureAwait(false);
            _rootId = await OldestAsync(app, SignalMessages.FolderName, create, cancellationToken).ConfigureAwait(false);
            if (_rootId is null)
            {
                return null;
            }
        }

        var folder = await OldestAsync(_rootId, id.ToLowerInvariant(), create, cancellationToken).ConfigureAwait(false);
        if (folder is not null)
        {
            _folderIds[id] = folder;
        }

        return folder;
    }

    private async Task<string?> OldestAsync(string parent, string name, bool create, CancellationToken cancellationToken)
    {
        async Task<List<DriveEntry>> Named() =>
            (await files.ListChildrenAsync(parent, cancellationToken).ConfigureAwait(false))
                .Where(entry => entry.IsFolder && entry.Name == name)
                .OrderBy(entry => entry.CreatedTime ?? entry.ModifiedTime ?? DateTimeOffset.MaxValue).ThenBy(entry => entry.Id, StringComparer.Ordinal)
                .ToList();

        var found = await Named().ConfigureAwait(false);
        if (found.Count == 0)
        {
            if (!create)
            {
                return null;
            }

            var made = await files.CreateFolderAsync(parent, name, cancellationToken).ConfigureAwait(false);
            found = await Named().ConfigureAwait(false);
            if (found.Count == 0)
            {
                found = [made];
            }
        }

        return found[0].Id;
    }

    private async Task<T> Guarded<T>(Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (DriveException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            _rootId = null; // a folder went on Drive: looked up again next time
            _folderIds.Clear();
            throw;
        }
    }
}
