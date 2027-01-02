using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Core.Plugins;

/// <summary>A package approved on this PC: its SHA-256 and that of every file as it was unpacked.</summary>
public sealed record PluginApproval(string Id, string Version, string Hash, IReadOnlyDictionary<string, string> Files);

/// <summary>What became of an approval.</summary>
public enum PluginApproved
{
    Kept,

    /// <summary>It holds until the program ends: it could not be written, or this PC's own key is not known.</summary>
    UntilExit,

    /// <summary>Nothing was approved: this PC has <see cref="PluginTrust.MaxEntries"/> already, and none goes without a word.</summary>
    Full,
}

/// <summary>
/// The plugins approved on this PC (plan 56), kept as <see cref="SpecialIcons.CommandTrust"/> keeps its approvals: in a file of the
/// local data folder that is never synced and never imported, by <see cref="ThisDevice.Id"/>; without a key of this PC's own an
/// approval lasts until the program ends. A package is approved by what it is, a build folder (開發模式) by where it is and the id it had.
/// </summary>
public sealed class PluginTrust
{
    public const string FileName = "plugin-trust.json";

    /// <summary>The most approvals of one PC; the next is refused.</summary>
    public const int MaxEntries = 64;

    /// <summary>The most PCs a file says something about, as one on a stick does; those with the newest approvals.</summary>
    private const int MaxDevices = 16;

    /// <summary>64 packages of 500 files fit; a longer file is none of ours.</summary>
    private const long MaxFileBytes = 16L << 20;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly Lock _gate = new();
    private readonly string? _filePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly List<Entry> _session = [];
    private List<Entry> _entries;
    private bool _isUnsaved;

    /// <summary>What the file holds: as it was read, then as it was last written. An approval that never got there cannot come back with the next start (review 94 Y1).</summary>
    private List<Entry> _inFile;

    /// <param name="filePath">The file; <see langword="null"/> keeps approvals in memory only (tests).</param>
    public PluginTrust(string? filePath, Func<DateTimeOffset>? clock = null)
    {
        _filePath = filePath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _entries = Load(filePath);
        _inFile = [.. _entries];
    }

    /// <summary>Raised after an approval changes (on the caller's thread).</summary>
    public event EventHandler? Changed;

    /// <summary>The approval of the package with this SHA-256 on this PC, or <see langword="null"/>.</summary>
    public PluginApproval? ApprovalOf(string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        return Mine().Find(entry => Same(entry.Package?.Hash, hash))?.Package;
    }

    /// <summary>Every package approved on this PC.</summary>
    public IReadOnlyList<PluginApproval> Approvals => [.. Mine().Select(entry => entry.Package).OfType<PluginApproval>()];

    /// <summary>Whether a build folder is approved for the plugin it now says it is, and may still be one (<see cref="PluginBuildFolder.Check"/>).</summary>
    public bool IsFolderApproved(string folder, string id, PluginFolderRules rules)
    {
        try
        {
            PluginBuildFolder.Check(folder, rules); // the sync place or the receive folder may have been moved there since
            var path = PluginBuildFolder.Normal(folder);
            return Mine().Exists(entry => Same(entry.Folder, path) && entry.FolderId == id);
        }
        catch (PluginException)
        {
            return false;
        }
    }

    public PluginApproved Approve(PluginApproval approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        if (!IsWhole(approval))
        {
            throw new ArgumentException("no whole approval", nameof(approval));
        }

        return Add(new Entry(Device, _clock(), approval with { Hash = approval.Hash.ToLowerInvariant() }, null, null), entry => Same(entry.Package?.Hash, approval.Hash));
    }

    /// <summary>Approves a build folder for the plugin with this id, whatever lies in it from now on.</summary>
    /// <exception cref="PluginException">It may not be one (<see cref="PluginBuildFolder.Check"/>).</exception>
    public PluginApproved ApproveFolder(string folder, string id, PluginFolderRules rules)
    {
        PluginBuildFolder.Check(folder, rules);
        if (!PluginManifest.IsId(id))
        {
            throw new ArgumentException("no plugin id", nameof(id));
        }

        var path = PluginBuildFolder.Normal(folder);
        return Add(new Entry(Device, _clock(), null, path, id), entry => Same(entry.Folder, path));
    }

    /// <summary>
    /// A removed plugin's approvals go with it, its packages' and its build folders', every PC's: its files were theirs too. What was
    /// approved of its tiles goes too; else a later package of the same id would have it. False when the file could not be written.
    /// </summary>
    public bool RemovePlugin(string id, SpecialIcons.CommandTrust tiles)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(tiles);
        return RemoveAll(entry => entry.Package?.Id == id || entry.FolderId == id) & tiles.RevokePluginTiles(id);
    }

    /// <summary>One version's approval, after an update took its place.</summary>
    public bool RemovePackage(string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        return RemoveAll(entry => Same(entry.Package?.Hash, hash));
    }

    public bool RemoveFolder(string folder)
    {
        var path = PluginBuildFolder.Normal(folder);
        return RemoveAll(entry => entry.Device == Device && Same(entry.Folder, path));
    }

    private static string Device => ThisDevice.Id ?? string.Empty;

    private static bool Same(string? one, string? other) => one is not null && string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    private static bool IsWhole(PluginApproval? approval) =>
        approval is { Files: { Count: > 0 and <= PluginPackage.MaxEntries } files } && PluginManifest.IsId(approval.Id) && PluginVersion.Parse(approval.Version) is not null
        && IsHash(approval.Hash) && files.All(file => file.Key is not null && PluginPaths.IsPlain(file.Key) && IsHash(file.Value));

    private static bool IsWhole(Entry? entry) => entry is { Device: not null }
        && (entry.Folder is not null ? entry.Package is null && PluginManifest.IsId(entry.FolderId) : entry.FolderId is null && IsWhole(entry.Package));

    private static bool IsHash(string? text) => text is { Length: 64 } && text.All(char.IsAsciiHexDigit);

    private List<Entry> Mine()
    {
        lock (_gate)
        {
            // Without a key of this PC's own the id travels with the data folder, so the file says nothing about this PC.
            return ThisDevice.IsOfThisMachine ? [.. _entries.Where(entry => entry.Device == Device)] : [.. _session];
        }
    }

    private PluginApproved Add(Entry entry, Predicate<Entry> isSame)
    {
        PluginApproved result;
        lock (_gate)
        {
            var isMine = ThisDevice.IsOfThisMachine;
            var entries = isMine ? _entries : _session;
            bool IsReplaced(Entry other) => other.Device == entry.Device && isSame(other);
            if (entries.Count(other => other.Device == entry.Device && !IsReplaced(other)) >= MaxEntries)
            {
                return PluginApproved.Full;
            }

            entries.RemoveAll(IsReplaced);
            entries.Add(entry);
            result = isMine && Save() ? PluginApproved.Kept : PluginApproved.UntilExit;
        }

        if (!ThisDevice.IsOfThisMachine)
        {
            AppLog.Default.Info("Plugins", "Approved until the program ends: this PC's own id could not be read, so nothing is saved as approved here");
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return result;
    }

    /// <returns>False when one of them is still in the file; trouble with another one's is not theirs.</returns>
    private bool RemoveAll(Predicate<Entry> isGone)
    {
        bool changed;
        var saved = true;
        lock (_gate)
        {
            changed = _session.RemoveAll(isGone) > 0;
            var isOneGone = _entries.RemoveAll(isGone) > 0;
            changed |= isOneGone;
            if (isOneGone || _isUnsaved)
            {
                saved = Save() || !_inFile.Exists(isGone); // one that could not be taken out of the file is tried again with the next
            }
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return saved;
    }

    private static List<Entry> Load(string? filePath)
    {
        try
        {
            if (filePath is null || !File.Exists(filePath) || new FileInfo(filePath).Length > MaxFileBytes)
            {
                return [];
            }

            var file = JsonSerializer.Deserialize<TrustFile>(File.ReadAllBytes(filePath), Json);
            return file is { Version: 1, Approved: { } approved }
                ? [.. approved.Where(IsWhole).GroupBy(entry => entry.Device).Select(pc => pc.OrderByDescending(entry => entry.Approved).Take(MaxEntries).ToList())
                    .OrderByDescending(pc => pc[0].Approved).Take(MaxDevices).SelectMany(pc => pc)]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            // Nothing approved: plugins wait, which is the safe way to be wrong.
            AppLog.Default.Warning("Plugins", $"The approved plugins could not be read: {ex.Message}");
            return [];
        }
    }

    private bool Save()
    {
        if (_filePath is null)
        {
            return true;
        }

        var temporary = _filePath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(new TrustFile(1, _entries), Json));
            File.Move(temporary, _filePath, overwrite: true);
            _isUnsaved = false;
            _inFile = [.. _entries];
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Warning("Plugins", $"The approved plugins could not be saved: {ex.Message}");
            _isUnsaved = true;
            return false;
        }
    }

    private sealed record Entry(string Device, DateTimeOffset Approved, PluginApproval? Package, string? Folder, string? FolderId);

    private sealed record TrustFile(int Version, List<Entry> Approved);
}
