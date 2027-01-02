using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Core.SpecialIcons;

/// <summary>
/// The command tiles approved to run on this PC, by <see cref="CommandTileSettings.Hash"/> and <see cref="ThisDevice.Id"/>
/// (health checks, voice phrases and, since 0.21.0, the phone remote's pad buttons and plugins' tiles too, each by a hash of its own form).
/// Kept in a file of the local data folder that sync never uploads, so a tile that arrives with a copy from another PC
/// (or from a restored or imported layout) stays paused until someone approves it here. Saving the tile's properties
/// on this PC approves what was saved.
/// </summary>
public sealed class CommandTrust
{
    public const string FileName = "command-trust.json";

    /// <summary>The most approvals kept of all but pad buttons; the oldest go first.</summary>
    public const int MaxEntries = 500;

    /// <summary>
    /// The most approvals of pad buttons kept (0.21.0), counted by themselves: twenty full pads have 1160, and none of them may push out
    /// a command tile's, a health check's or a voice phrase's.
    /// </summary>
    public const int MaxPadEntries = 1500;

    private const string PadKind = "pad";

    /// <summary>A plugin's tile (<see cref="Plugins.PluginTile.HashOf"/>); counted with all but the pads.</summary>
    private const string PluginTileKind = "plugin-tile";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly object _gate = new();
    private readonly string? _filePath;
    private readonly Func<DateTimeOffset> _clock;
    private List<Entry> _entries;

    /// <summary>Approved while the device id is not this PC's own (<see cref="ThisDevice.IsOfThisMachine"/>): kept until the program ends.</summary>
    private readonly HashSet<string> _session = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The same for plugins' tiles, each with its plugin.</summary>
    private readonly Dictionary<string, string> _sessionPlugins = new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _sessionPads = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="filePath">The file; <see langword="null"/> keeps approvals in memory only (tests).</param>
    public CommandTrust(string? filePath, Func<DateTimeOffset>? clock = null)
    {
        _filePath = filePath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _entries = Load(filePath);
    }

    /// <summary>Raised after an approval changes (on the caller's thread).</summary>
    public event EventHandler? Changed;

    public bool IsApproved(string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        var device = Device;
        lock (_gate)
        {
            if (!ThisDevice.IsOfThisMachine)
            {
                // The id travels with the data folder, so the file says nothing about this PC (review 21).
                return _session.Contains(hash) || _sessionPads.Contains(hash) || _sessionPlugins.ContainsKey(hash);
            }

            return _entries.Any(e => e.Device == device && string.Equals(e.Hash, hash, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// Approves <paramref name="hash"/> on this PC and saves; false when it holds only until the app ends: the file could
    /// not be written, or this PC's own id is not known (<see cref="ThisDevice.IsOfThisMachine"/>).
    /// </summary>
    public bool Approve(string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        return Change([hash], kind: null, keep: null);
    }

    /// <summary>As <see cref="Approve"/> for the settings of a plugin's tile that decide what it does (0.21.0 plan 56).</summary>
    /// <param name="plugin">The plugin's id, with which the approval goes (<see cref="RevokePluginTiles"/>).</param>
    public bool ApprovePluginTile(string hash, string plugin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        ArgumentException.ThrowIfNullOrWhiteSpace(plugin);
        return Change([hash], PluginTileKind, keep: null, plugin);
    }

    /// <summary>
    /// Takes back every approval of a plugin's tiles, every PC's, as the plugin is removed: a later package with the same id must not
    /// have them (review 85 P7). False when the file could not be written.
    /// </summary>
    public bool RevokePluginTiles(string plugin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plugin);
        bool changed;
        var saved = true;
        lock (_gate)
        {
            changed = false;
            foreach (var hash in _sessionPlugins.Where(pair => pair.Value == plugin).Select(pair => pair.Key).ToList())
            {
                changed |= _sessionPlugins.Remove(hash);
            }

            var isOneGone = _entries.RemoveAll(e => e.Kind == PluginTileKind && e.Plugin == plugin) > 0;
            changed |= isOneGone;
            if (isOneGone || _isUnsaved)
            {
                saved = Save(); // one that could not be taken out of the file is tried again with the next
            }
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return saved;
    }

    /// <summary>
    /// As <see cref="Approve"/> for buttons of the phone remote's pads (<see cref="Remote.RemotePads"/>), several at once and written once.
    /// With <paramref name="keep"/>, this PC's pad approvals that are neither in it nor approved now are dropped.
    /// </summary>
    public bool ApprovePadButtons(IReadOnlyCollection<string> hashes, IReadOnlyCollection<string>? keep = null)
    {
        ArgumentNullException.ThrowIfNull(hashes);
        var once = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hash in hashes)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(hash);
            once.Add(hash);
        }

        return Change(once, PadKind, keep?.ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    private bool Change(HashSet<string> hashes, string? kind, HashSet<string>? keep, string? plugin = null)
    {
        var device = Device;
        var isKept = ThisDevice.IsOfThisMachine;
        bool changed;
        lock (_gate)
        {
            bool IsGone(string hash) => keep is not null && !keep.Contains(hash) && !hashes.Contains(hash);
            if (!isKept)
            {
                changed = _sessionPads.RemoveWhere(IsGone) > 0 | hashes.Count > 0;
                if (plugin is not null)
                {
                    foreach (var hash in hashes)
                    {
                        _sessionPlugins[hash] = plugin;
                    }
                }
                else
                {
                    (kind == PadKind ? _sessionPads : _session).UnionWith(hashes);
                }
            }
            else
            {
                changed = _entries.RemoveAll(e => e.Device == device && e.Kind == PadKind && IsGone(e.Hash)) > 0 | hashes.Count > 0;
                if (changed)
                {
                    var now = _clock();
                    _entries.RemoveAll(e => e.Device == device && hashes.Contains(e.Hash));
                    _entries.AddRange(hashes.Select(hash => new Entry(device, hash.ToLowerInvariant(), now, kind, plugin)));
                    if (_entries.Count(e => e.Kind != PadKind) > MaxEntries || _entries.Count(e => e.Kind == PadKind) > MaxPadEntries)
                    {
                        _entries = [.. _entries.GroupBy(e => e.Kind == PadKind).SelectMany(group => group.OrderByDescending(e => e.Approved).Take(group.Key ? MaxPadEntries : MaxEntries))];
                    }

                    isKept = Save();
                }
            }
        }

        if (!ThisDevice.IsOfThisMachine && hashes.Count > 0)
        {
            AppLog.Default.Info("Commands", "Approved until the program ends: this PC's own id could not be read, so nothing is saved as approved here");
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return isKept;
    }

    /// <summary>
    /// Takes back an approval on this PC and saves (a Send to PC icon whose box "This PC also receives files" was unticked,
    /// review 27); false when the file could not be written. Without this PC's own id only this run's approval is taken
    /// back, as only such an approval was given (<see cref="ThisDevice.IsOfThisMachine"/>).
    /// </summary>
    public bool Revoke(string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        var device = Device;
        var changed = false;
        var saved = true;
        lock (_gate)
        {
            changed = _session.Remove(hash) | _sessionPads.Remove(hash) | _sessionPlugins.Remove(hash);
            if (ThisDevice.IsOfThisMachine && _entries.RemoveAll(e => e.Device == device && string.Equals(e.Hash, hash, StringComparison.OrdinalIgnoreCase)) > 0)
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

    private static string Device => ThisDevice.Id ?? string.Empty;

    private static List<Entry> Load(string? filePath)
    {
        if (filePath is null || !File.Exists(filePath))
        {
            return [];
        }

        try
        {
            var file = JsonSerializer.Deserialize<TrustFile>(File.ReadAllBytes(filePath), Json);
            return file is { Version: 1, Approved: { } approved }
                ? approved.Where(e => e is { Device: not null, Hash.Length: 64 }).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Nothing approved: tiles stay paused, which is the safe way to be wrong.
            AppLog.Default.Warning("Commands", $"The approved commands could not be read: {ex.Message}");
            return [];
        }
    }

    private bool _isUnsaved;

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
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Warning("Commands", $"The approved commands could not be saved: {ex.Message}");
            _isUnsaved = true;
            return false;
        }
    }

    /// <param name="Kind"><see cref="PadKind"/> or <see cref="PluginTileKind"/>, or nothing for all others, as every version before 0.21.0 wrote them.</param>
    private sealed record Entry(string Device, string Hash, DateTimeOffset Approved, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Plugin = null);

    private sealed record TrustFile(int Version, List<Entry> Approved);
}
