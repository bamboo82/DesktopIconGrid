using System.Net;
using DesktopIconGrid.Core.Diagnostics;

namespace DesktopIconGrid.Core.Sync;

/// <summary>A card as a listing of the place shows it, before it is read: enough to tell whether it changed.</summary>
/// <param name="Locator">The file's path in a sync folder, its file id on Drive.</param>
public sealed record NeighborStamp(string Id, string Locator, long Size, DateTimeOffset? Modified);

/// <summary>
/// Where the cards are (0.18.0 plan 42 WP1): the <c>neighbors</c> folder of the sync folder, or of the app's folder on
/// Google Drive. Only files named for a device id are listed; nothing else there is read, changed or deleted.
/// </summary>
public interface INeighborPlace
{
    /// <summary>Tells one place from another: the book starts over at a new place.</summary>
    string Key { get; }

    Task<IReadOnlyList<NeighborStamp>> ListAsync(CancellationToken cancellationToken);

    /// <summary>The card's bytes, at most <see cref="NeighborCards.MaxBytes"/> + 1 of them (so a grown card reads as too large).</summary>
    Task<byte[]> ReadAsync(NeighborStamp stamp, CancellationToken cancellationToken);

    /// <summary>Writes this PC's card (the folder is made when missing).</summary>
    Task WriteAsync(NeighborCard card, CancellationToken cancellationToken);

    /// <summary>Deletes this PC's card; true when there was one.</summary>
    Task<bool> DeleteAsync(string id, CancellationToken cancellationToken);
}

/// <summary>The cards in a sync folder (OneDrive, Dropbox, a share): <c>&lt;sync folder&gt;\neighbors\&lt;id&gt;.json</c>.</summary>
public sealed class FolderNeighbors(string syncFolder) : INeighborPlace
{
    private readonly string _folder = Path.Combine(syncFolder, NeighborCards.FolderName);

    /// <summary>
    /// A sync folder that is not there (a share that dropped, a drive not plugged in) is a failed look, not "no cards":
    /// the map keeps what it last read and no Computer icon is said to be gone (review 57 Q3). Nothing is made there
    /// either, so a sync folder that went away is not made again by a card.
    /// </summary>
    private void SyncFolderIsThere()
    {
        if (!Directory.Exists(syncFolder))
        {
            throw new DirectoryNotFoundException($"The sync folder \"{syncFolder}\" is not there.");
        }
    }

    public string Key => "folder:" + Path.GetFullPath(_folder).ToUpperInvariant();

    /// <summary>The <c>neighbors</c> folder itself, which the app watches.</summary>
    public string Folder => _folder;

    public Task<IReadOnlyList<NeighborStamp>> ListAsync(CancellationToken cancellationToken)
    {
        SyncFolderIsThere();
        if (!Directory.Exists(_folder))
        {
            return Task.FromResult<IReadOnlyList<NeighborStamp>>([]); // a sync folder without cards yet: none
        }

        var stamps = new List<NeighborStamp>();
        foreach (var file in new DirectoryInfo(_folder).EnumerateFiles("*.json"))
        {
            if (NeighborCards.IdOf(file.Name) is { } id && (file.Attributes & FileAttributes.Directory) == 0 && !FileLinks.IsLink(file)) // a link is not read; OneDrive's own files are (review 70 E1)
            {
                stamps.Add(new NeighborStamp(id, file.FullName, file.Length, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero)));
            }
        }

        return Task.FromResult<IReadOnlyList<NeighborStamp>>(stamps);
    }

    public async Task<byte[]> ReadAsync(NeighborStamp stamp, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stamp);
        await using var stream = new FileStream(stamp.Locator, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
        var buffer = new byte[NeighborCards.MaxBytes + 1];
        var read = 0;
        int got;
        while (read < buffer.Length && (got = await stream.ReadAsync(buffer.AsMemory(read), cancellationToken).ConfigureAwait(false)) > 0)
        {
            read += got;
        }

        return buffer[..read];
    }

    public Task WriteAsync(NeighborCard card, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(card);
        SyncFolderIsThere();
        Directory.CreateDirectory(_folder);
        var target = Path.Combine(_folder, NeighborCards.FileName(card.Id));
        var part = target + ".part";
        File.WriteAllBytes(part, NeighborCards.Serialize(card)); // whole or not at all: a sync client never sees half a card
        File.Move(part, target, overwrite: true);
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken)
    {
        SyncFolderIsThere(); // "deleted" only where it was looked for
        var target = Path.Combine(_folder, NeighborCards.FileName(id));
        if (!File.Exists(target))
        {
            return Task.FromResult(false);
        }

        File.Delete(target);
        return Task.FromResult(true);
    }
}

/// <summary>
/// The cards in the app's folder on Google Drive: <c>DesktopIconGrid/neighbors/&lt;id&gt;.json</c>, under the scope the
/// app already has. Folder ids are kept while they are good; a "not found" looks them up again at the next call.
/// </summary>
public sealed class DriveNeighbors(IDriveFiles files, string? account) : INeighborPlace
{
    private string? _folderId;

    public string Key => "drive:" + (account ?? string.Empty).ToUpperInvariant();

    public Task<IReadOnlyList<NeighborStamp>> ListAsync(CancellationToken cancellationToken) => Guarded<IReadOnlyList<NeighborStamp>>(async () =>
    {
        if (await FolderAsync(create: false, cancellationToken).ConfigureAwait(false) is not { } folder)
        {
            return [];
        }

        var stamps = new List<NeighborStamp>();
        foreach (var entry in await files.ListChildrenAsync(folder, cancellationToken).ConfigureAwait(false))
        {
            if (!entry.IsFolder && NeighborCards.IdOf(entry.Name) is { } id)
            {
                stamps.Add(new NeighborStamp(id, entry.Id, entry.Size ?? long.MaxValue, entry.ModifiedTime));
            }
        }

        return stamps;
    });

    public Task<byte[]> ReadAsync(NeighborStamp stamp, CancellationToken cancellationToken) => Guarded(async () =>
    {
        ArgumentNullException.ThrowIfNull(stamp);
        if (stamp.Size > NeighborCards.MaxBytes)
        {
            return new byte[NeighborCards.MaxBytes + 1]; // not downloaded: too large is all it says
        }

        using var buffer = new CappedStream(NeighborCards.MaxBytes + 1);
        await files.DownloadAsync(stamp.Locator, buffer, null, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    });

    public Task WriteAsync(NeighborCard card, CancellationToken cancellationToken) => Guarded<bool>(async () =>
    {
        ArgumentNullException.ThrowIfNull(card);
        var folder = (await FolderAsync(create: true, cancellationToken).ConfigureAwait(false))!;
        var name = NeighborCards.FileName(card.Id);
        var existing = (await files.ListChildrenAsync(folder, cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(entry => !entry.IsFolder && string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));
        var bytes = NeighborCards.Serialize(card);
        using var content = new MemoryStream(bytes);
        await files.UploadAsync(folder, name, "application/json", content, bytes.Length, existing?.Id, null, cancellationToken).ConfigureAwait(false);
        return true;
    });

    public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken) => Guarded(async () =>
    {
        if (await FolderAsync(create: false, cancellationToken).ConfigureAwait(false) is not { } folder)
        {
            return false;
        }

        var name = NeighborCards.FileName(id);
        var mine = (await files.ListChildrenAsync(folder, cancellationToken).ConfigureAwait(false))
            .Where(entry => !entry.IsFolder && string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var entry in mine)
        {
            await files.DeleteEntryAsync(entry.Id, cancellationToken).ConfigureAwait(false);
        }

        return mine.Count > 0;
    });

    /// <summary>The <c>neighbors</c> folder: the oldest when two PCs made one at once, so every PC uses the same.</summary>
    private async Task<string?> FolderAsync(bool create, CancellationToken cancellationToken)
    {
        if (_folderId is not null)
        {
            return _folderId;
        }

        var app = await files.AppFolderIdAsync(cancellationToken).ConfigureAwait(false);
        var found = await FoldersAsync(app, cancellationToken).ConfigureAwait(false);
        if (found.Count == 0)
        {
            if (!create)
            {
                return null;
            }

            var made = await files.CreateFolderAsync(app, NeighborCards.FolderName, cancellationToken).ConfigureAwait(false);
            found = await FoldersAsync(app, cancellationToken).ConfigureAwait(false);
            if (found.Count == 0)
            {
                found = [made];
            }
        }

        return _folderId = found[0].Id;
    }

    private async Task<List<DriveEntry>> FoldersAsync(string app, CancellationToken cancellationToken) =>
        (await files.ListChildrenAsync(app, cancellationToken).ConfigureAwait(false))
            .Where(entry => entry.IsFolder && entry.Name == NeighborCards.FolderName)
            .OrderBy(entry => entry.CreatedTime ?? entry.ModifiedTime ?? DateTimeOffset.MaxValue).ThenBy(entry => entry.Id, StringComparer.Ordinal)
            .ToList();

    private async Task<T> Guarded<T>(Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (DriveException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            _folderId = null; // the folder went on Drive: looked up again next time
            throw;
        }
    }

    /// <summary>Keeps at most <paramref name="limit"/> bytes of a download; the rest is dropped.</summary>
    private sealed class CappedStream(int limit) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) => base.Write(buffer, offset, Math.Max(0, Math.Min(count, limit - (int)Length)));

        public override void Write(ReadOnlySpan<byte> buffer) => base.Write(buffer[..Math.Max(0, Math.Min(buffer.Length, limit - (int)Length))]);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// The other PCs' cards as this PC last read them (0.18.0 plan 42 WP1). A look lists the place and reads only the cards
/// whose size or time changed; at most <see cref="NeighborCards.MaxCards"/> are read, the newest first. A card that
/// fails the rules is passed over and logged once (until it changes), never deleted: it is another PC's file.
/// </summary>
public sealed class NeighborBook
{
    private readonly Dictionary<string, (NeighborStamp Stamp, NeighborCard? Card)> _read = new(StringComparer.OrdinalIgnoreCase);
    private string? _placeKey;
    private bool _toldTooMany;

    /// <summary>The other PCs' cards that passed, by name (case ignored).</summary>
    public IReadOnlyList<NeighborCard> Cards =>
        _read.Values.Select(entry => entry.Card).OfType<NeighborCard>()
            .OrderBy(card => card.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(card => card.Id, StringComparer.Ordinal).ToList();

    /// <summary>The card of <paramref name="id"/>, when it is there and passed.</summary>
    public NeighborCard? Find(string? id) =>
        id is not null && _read.TryGetValue(id, out var entry) ? entry.Card : null;

    /// <summary>Everything forgotten: no place is used now.</summary>
    public bool Clear()
    {
        var had = _read.Values.Any(entry => entry.Card is not null);
        _read.Clear();
        _placeKey = null;
        return had;
    }

    /// <summary>One card dropped at once (removed from Neighbors here), until a look finds it again.</summary>
    public bool Forget(string id) => _read.Remove(id);

    /// <summary>Reads what changed at <paramref name="place"/>; true when the cards that passed are not what they were.</summary>
    public async Task<bool> RefreshAsync(INeighborPlace place, string ownId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(place);
        var before = Cards;
        if (!string.Equals(_placeKey, place.Key, StringComparison.Ordinal))
        {
            _read.Clear();
            _placeKey = place.Key;
        }

        var listed = (await place.ListAsync(cancellationToken).ConfigureAwait(false))
            .Where(stamp => !string.Equals(stamp.Id, ownId, StringComparison.OrdinalIgnoreCase))
            .GroupBy(stamp => stamp.Id, StringComparer.OrdinalIgnoreCase).Select(same => same.First())
            .OrderByDescending(stamp => stamp.Modified ?? DateTimeOffset.MinValue)
            .ToList();
        if (listed.Count > NeighborCards.MaxCards)
        {
            if (!_toldTooMany)
            {
                AppLog.Default.Warning("Neighbors", $"{listed.Count} cards are in the sync place; only the newest {NeighborCards.MaxCards} are read");
                _toldTooMany = true;
            }

            listed = listed.Take(NeighborCards.MaxCards).ToList();
        }

        foreach (var gone in _read.Keys.Except(listed.Select(stamp => stamp.Id), StringComparer.OrdinalIgnoreCase).ToList())
        {
            _read.Remove(gone);
        }

        foreach (var stamp in listed)
        {
            if (_read.TryGetValue(stamp.Id, out var known) && known.Stamp.Size == stamp.Size && known.Stamp.Modified == stamp.Modified)
            {
                continue; // unchanged: not read again
            }

            NeighborCard? card = null;
            var problem = NeighborCardProblem.TooLarge;
            if (stamp.Size <= NeighborCards.MaxBytes)
            {
                try
                {
                    var bytes = await place.ReadAsync(stamp, cancellationToken).ConfigureAwait(false);
                    card = NeighborCards.Read(NeighborCards.FileName(stamp.Id), bytes, out problem);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue; // being written: read at the next look
                }
            }

            if (card is null)
            {
                AppLog.Default.Info("Neighbors", $"The card {NeighborCards.FileName(stamp.Id)} is passed over: {problem}");
            }

            _read[stamp.Id] = (stamp, card);
        }

        var after = Cards;
        return before.Count != after.Count || before.Zip(after).Any(pair => !Same(pair.First, pair.Second));
    }

    private static bool Same(NeighborCard a, NeighborCard b) => a.SaysTheSameAs(b) && a.Updated == b.Updated && a.Receives == b.Receives;

    /// <summary>
    /// One PC's card as it is at <paramref name="place"/> now, read past any book (0.19.0 plan 47's check, which asks
    /// whether this PC's own card is there); none when it is not there, too large or not a card.
    /// </summary>
    public static async Task<NeighborCard?> ReadOneAsync(INeighborPlace place, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(place);
        var stamp = (await place.ListAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(stamp => string.Equals(stamp.Id, id, StringComparison.OrdinalIgnoreCase));
        if (stamp is null || stamp.Size > NeighborCards.MaxBytes)
        {
            return null;
        }

        var bytes = await place.ReadAsync(stamp, cancellationToken).ConfigureAwait(false);
        return NeighborCards.Read(NeighborCards.FileName(stamp.Id), bytes, out _);
    }
}

/// <summary>
/// Writes this PC's card only when it says something new (0.18.0 plan 42 WP1): the name or the addresses differ from the
/// card as last written to this place, or since 0.20.0 whether this PC receives (plan 51 WP3, with the card's time kept).
/// The first time in a run, or at a new place, the card there is read first, so a start does not rewrite it unless it
/// does not say whether this PC receives yet. No heartbeat: <c>updated</c> is the time of the last change of the name
/// or the addresses.
/// </summary>
public sealed class NeighborSharing
{
    private NeighborCard? _written;
    private string? _writtenTo;
    private string? _withdrawnFrom;

    /// <summary>Writes <paramref name="wanted"/> unless it says what the card at <paramref name="place"/> says; true when written.</summary>
    public async Task<bool> ShareAsync(INeighborPlace place, NeighborCard wanted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(wanted);
        _withdrawnFrom = null;
        if (!string.Equals(_writtenTo, place.Key, StringComparison.Ordinal))
        {
            _written = await OwnAsync(place, wanted.Id, cancellationToken).ConfigureAwait(false);
            _writtenTo = place.Key;
        }

        if (wanted.SaysTheSameAs(_written))
        {
            if (wanted.Receives is null || wanted.Receives == _written!.Receives)
            {
                return false;
            }

            // Only whether this PC receives changed (plan 51 WP3), or the card there does not say yet: written again,
            // keeping its time, which says when the name or the addresses last changed (a Computer icon follows that).
            wanted = wanted with { Updated = _written.Updated };
        }

        await place.WriteAsync(wanted, cancellationToken).ConfigureAwait(false);
        _written = wanted;
        return true;
    }

    /// <summary>Deletes this PC's card, once per place while sharing stays off; true when one was deleted.</summary>
    public async Task<bool> WithdrawAsync(INeighborPlace place, string ownId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(place);
        if (string.Equals(_withdrawnFrom, place.Key, StringComparison.Ordinal))
        {
            return false;
        }

        var removed = await place.DeleteAsync(ownId, cancellationToken).ConfigureAwait(false);
        _withdrawnFrom = place.Key;
        _written = null;
        _writtenTo = null;
        return removed;
    }

    private static async Task<NeighborCard?> OwnAsync(INeighborPlace place, string ownId, CancellationToken cancellationToken)
    {
        var stamp = (await place.ListAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(s => string.Equals(s.Id, ownId, StringComparison.OrdinalIgnoreCase));
        if (stamp is null || stamp.Size > NeighborCards.MaxBytes)
        {
            return null;
        }

        try
        {
            return NeighborCards.Read(NeighborCards.FileName(ownId), await place.ReadAsync(stamp, cancellationToken).ConfigureAwait(false), out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
