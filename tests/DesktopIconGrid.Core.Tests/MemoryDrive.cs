using System.Net;
using System.Text;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Core.Tests;

/// <summary>Files and folders by id, with a parent each; the app folder is "app".</summary>
internal sealed class MemoryDrive : IDriveFiles
{
    private readonly Dictionary<string, (string Parent, string Name, bool IsFolder, byte[] Content, DateTimeOffset Modified)> _entries = [];
    private int _next;

    public bool FailDeletes { get; set; }

    public int Count => _entries.Count;

    public int Uploads { get; private set; }

    public int Downloads { get; private set; }

    /// <summary>Called before a folder is made: another PC may make one at the same moment.</summary>
    public Action<string, string>? BeforeCreate { get; set; }

    public Task<string> AppFolderIdAsync(CancellationToken cancellationToken) => Task.FromResult("app");

    public Task<DriveEntry?> GetEntryAsync(string id, CancellationToken cancellationToken) =>
        Task.FromResult(_entries.TryGetValue(id, out var e) ? Entry(id, e) : null);

    public Task<IReadOnlyList<DriveEntry>> ListChildrenAsync(string folderId, CancellationToken cancellationToken)
    {
        Exists(folderId);
        return Task.FromResult<IReadOnlyList<DriveEntry>>(_entries.Where(pair => pair.Value.Parent == folderId).Select(pair => Entry(pair.Key, pair.Value)!).ToList());
    }

    /// <summary>As Drive answers for a folder that was deleted.</summary>
    private void Exists(string folderId)
    {
        if (folderId != "app" && !_entries.ContainsKey(folderId))
        {
            throw new DriveException("File not found.", HttpStatusCode.NotFound);
        }
    }

    public Task<DriveEntry> CreateFolderAsync(string parentId, string name, CancellationToken cancellationToken)
    {
        BeforeCreate?.Invoke(parentId, name);
        Exists(parentId);
        var id = $"id{_next++}";
        _entries[id] = (parentId, name, true, [], DateTimeOffset.UnixEpoch.AddSeconds(_next));
        return Task.FromResult(Entry(id, _entries[id])!);
    }

    public Task<DriveEntry> UploadAsync(string parentId, string name, string mimeType, Stream content, long length, string? existingFileId, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        Exists(parentId);
        using var buffer = new MemoryStream();
        content.CopyTo(buffer);
        Uploads++;
        var id = existingFileId ?? $"id{_next++}";
        _entries[id] = (parentId, name, false, buffer.ToArray(), DateTimeOffset.UnixEpoch.AddSeconds(_next++));
        AfterUpload?.Invoke(parentId, name);
        return Task.FromResult(Entry(id, _entries[id])!);
    }

    public Task DownloadAsync(string fileId, Stream destination, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        Downloads++;
        destination.Write(_entries[fileId].Content);
        return Task.CompletedTask;
    }

    /// <summary>The bytes asked for in pieces.</summary>
    public long RangeBytes { get; private set; }

    public Task<byte[]> DownloadRangeAsync(string fileId, long from, int count, CancellationToken cancellationToken)
    {
        RangeBytes += count;
        return Task.FromResult(_entries[fileId].Content.AsSpan((int)from, count).ToArray());
    }

    public void Plant(string parentId, string name, byte[] content) => _entries[$"id{_next++}"] = (parentId, name, false, content, DateTimeOffset.UnixEpoch.AddSeconds(_next));

    public void Plant(string parentId, string name, byte[] content, DateTimeOffset made) => _entries[$"id{_next++}"] = (parentId, name, false, content, made);

    /// <summary>One of Drive's own kinds, which has no size.</summary>
    public void PlantWithoutSize(string parentId, string name)
    {
        _withoutSize.Add($"id{_next}");
        Plant(parentId, name, Array.Empty<byte>());
    }

    private readonly HashSet<string> _withoutSize = [];

    /// <summary>Called once an upload is there: another PC's may come at the same moment.</summary>
    public Action<string, string>? AfterUpload { get; set; }

    /// <summary>Everything that is there, with each file's bytes.</summary>
    public IReadOnlyList<(string Name, byte[] Content)> Everything => [.. _entries.Values.Select(entry => (entry.Name, entry.Content))];

    public Task DeleteEntryAsync(string id, CancellationToken cancellationToken)
    {
        if (FailDeletes)
        {
            throw new DriveException("no");
        }

        _entries.Remove(id);
        return Task.CompletedTask;
    }

    public Task ExportAsync(string fileId, string exportMimeType, Stream destination, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Puts a file somewhere as someone else with access to the account might.</summary>
    public void Plant(string parentId, string name, string text) =>
        _entries[$"id{_next++}"] = (parentId, name, false, Encoding.UTF8.GetBytes(text), DateTimeOffset.UnixEpoch.AddSeconds(_next));

    /// <summary>A folder made at <paramref name="made"/>, as another PC might have made it.</summary>
    public string PlantFolder(string parentId, string name, DateTimeOffset made)
    {
        var id = $"id{_next++}";
        _entries[id] = (parentId, name, true, [], made);
        return id;
    }

    /// <summary>Deletes on Drive, as the user might in a browser (the folder's content goes with it).</summary>
    public void Remove(string id)
    {
        foreach (var child in _entries.Where(pair => pair.Value.Parent == id).Select(pair => pair.Key).ToList())
        {
            Remove(child);
        }

        _entries.Remove(id);
    }

    public string TextOf(string id) => Encoding.UTF8.GetString(_entries[id].Content);

    public IReadOnlyList<string> FoldersNamed(string parentId, string name) =>
        _entries.Where(pair => pair.Value.Parent == parentId && pair.Value.Name == name && pair.Value.IsFolder).Select(pair => pair.Key).ToList();

    public string IdOf(string parentId, string name) => _entries.Single(pair => pair.Value.Parent == parentId && pair.Value.Name == name).Key;

    private DriveEntry? Entry(string id, (string Parent, string Name, bool IsFolder, byte[] Content, DateTimeOffset Modified) e) =>
        new(id, e.Name, e.IsFolder ? DriveEntry.FolderMimeType : "application/octet-stream", e.IsFolder || _withoutSize.Contains(id) ? null : e.Content.Length, e.Modified, CreatedTime: e.Modified);
}
