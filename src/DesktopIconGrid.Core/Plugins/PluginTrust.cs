using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Core.Plugins;

/// <summary>A package approved on this PC: its SHA-256 and that of every file as it was unpacked.</summary>
public sealed record PluginApproval(string Id, string Version, string Hash, IReadOnlyDictionary<string, string> Files);

/// <summary>
/// The plugins approved on this PC (plan 56), kept as <see cref="SpecialIcons.CommandTrust"/> keeps its approvals: in a file of the
/// local data folder that is never synced and never imported, by <see cref="ThisDevice.Id"/>; without a key of this PC's own an
/// approval lasts until the program ends. A package is approved by what it is, a build folder (開發模式) by where it is.
/// </summary>
public sealed class PluginTrust
{
    public const string FileName = "plugin-trust.json";

    /// <summary>The most approvals kept; the oldest go first.</summary>
    public const int MaxEntries = 64;

    /// <summary>64 packages of 500 files fit; a longer file is none of ours.</summary>
    private const long MaxFileBytes = 16L << 20;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly Lock _gate = new();
    private readonly string? _filePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly List<Entry> _session = [];
    private List<Entry> _entries;

    /// <param name="filePath">The file; <see langword="null"/> keeps approvals in memory only (tests).</param>
    public PluginTrust(string? filePath, Func<DateTimeOffset>? clock = null)
    {
        _filePath = filePath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _entries = Load(filePath);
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

    public bool IsFolderApproved(string folder) => Mine().Exists(entry => Same(entry.Folder, Normal(folder)));

    /// <summary>Approves and saves; false when it holds only until the program ends.</summary>
    public bool Approve(PluginApproval approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        if (!IsWhole(approval))
        {
            throw new ArgumentException("no whole approval", nameof(approval));
        }

        return Add(new Entry(Device, _clock(), approval with { Hash = approval.Hash.ToLowerInvariant() }, null), entry => Same(entry.Package?.Hash, approval.Hash));
    }

    /// <summary>Approves a build folder, whatever lies in it from now on; false when it holds only until the program ends.</summary>
    public bool ApproveFolder(string folder)
    {
        var path = Normal(folder);
        return Add(new Entry(Device, _clock(), null, path), entry => Same(entry.Folder, path));
    }

    /// <summary>A removed plugin's approvals go with it, every PC's: its files were theirs too. False when the file could not be written.</summary>
    public bool RemovePlugin(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return RemoveAll(entry => entry.Package?.Id == id);
    }

    /// <summary>One version's approval, after an update took its place.</summary>
    public bool RemovePackage(string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        return RemoveAll(entry => Same(entry.Package?.Hash, hash));
    }

    public bool RemoveFolder(string folder)
    {
        var path = Normal(folder);
        return RemoveAll(entry => entry.Device == Device && Same(entry.Folder, path));
    }

    private static string Device => ThisDevice.Id ?? string.Empty;

    private static bool Same(string? one, string? other) => one is not null && string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    private static string Normal(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        return Path.IsPathFullyQualified(folder) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) : throw new ArgumentException("no full path", nameof(folder));
    }

    private static bool IsWhole(PluginApproval? approval) =>
        approval is { Files: { Count: > 0 and <= PluginPackage.MaxEntries } files } && PluginManifest.IsId(approval.Id) && PluginVersion.Parse(approval.Version) is not null
        && IsHash(approval.Hash) && files.All(file => file.Key is not null && PluginPaths.IsPlain(file.Key) && IsHash(file.Value));

    private static bool IsHash(string? text) => text is { Length: 64 } && text.All(char.IsAsciiHexDigit);

    private List<Entry> Mine()
    {
        lock (_gate)
        {
            // Without a key of this PC's own the id travels with the data folder, so the file says nothing about this PC.
            return ThisDevice.IsOfThisMachine ? [.. _entries.Where(entry => entry.Device == Device)] : [.. _session];
        }
    }

    private bool Add(Entry entry, Predicate<Entry> isSame)
    {
        bool isKept;
        lock (_gate)
        {
            isKept = ThisDevice.IsOfThisMachine;
            if (isKept)
            {
                _entries.RemoveAll(other => other.Device == entry.Device && isSame(other));
                _entries.Add(entry);
                _entries = [.. _entries.OrderByDescending(other => other.Approved).Take(MaxEntries)];
                isKept = Save();
            }
            else
            {
                _session.RemoveAll(isSame);
                _session.Add(entry);
            }
        }

        if (!ThisDevice.IsOfThisMachine)
        {
            AppLog.Default.Info("Plugins", "Approved until the program ends: this PC's own id could not be read, so nothing is saved as approved here");
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return isKept;
    }

    private bool RemoveAll(Predicate<Entry> isGone)
    {
        bool changed;
        var saved = true;
        lock (_gate)
        {
            changed = _session.RemoveAll(isGone) > 0;
            if (_entries.RemoveAll(isGone) > 0)
            {
                changed = true;
                saved = Save();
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
                ? [.. approved.Where(entry => entry is { Device: not null } && (entry.Folder is not null ? entry.Package is null && Path.IsPathFullyQualified(entry.Folder) : IsWhole(entry.Package))).Take(MaxEntries)]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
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
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Warning("Plugins", $"The approved plugins could not be saved: {ex.Message}");
            return false;
        }
    }

    private sealed record Entry(string Device, DateTimeOffset Approved, PluginApproval? Package, string? Folder);

    private sealed record TrustFile(int Version, List<Entry> Approved);
}
