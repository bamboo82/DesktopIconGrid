using System.Text.Json;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Plugins;

/// <param name="Pc">The name of the PC that sent it, as the inbox knew it then.</param>
public sealed record PluginArrival(string Hash, string Pc, DateTimeOffset Arrived);

/// <summary>
/// Which PC sent which package, written down when it arrives: a file in the receive folder says it no more after a restart. Local,
/// never synced and never imported. It is for the window's words only and decides nothing.
/// </summary>
public sealed class PluginArrivals
{
    public const string FileName = "plugin-arrivals.json";
    public const int MaxEntries = 200;
    public const int MaxPcName = 64;

    private const long MaxFileBytes = 1 << 20;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly Lock _gate = new();
    private readonly string? _filePath;
    private List<PluginArrival> _entries;

    public PluginArrivals(string? filePath)
    {
        _filePath = filePath;
        _entries = Load(filePath);
    }

    /// <summary>The newest arrival of the package with this SHA-256.</summary>
    public PluginArrival? Of(string hash)
    {
        lock (_gate)
        {
            return _entries.Find(entry => string.Equals(entry.Hash, hash, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Notes an arrival; true when this PC had not sent the package before (the notice is shown once for each). A name is noted as it can be shown.</summary>
    public bool Add(string hash, string pc, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(hash);
        ArgumentNullException.ThrowIfNull(pc);
        var entry = new PluginArrival(hash.ToLowerInvariant(), Shown(pc), now);
        lock (_gate)
        {
            var isNew = !_entries.Exists(other => other.Hash == entry.Hash && other.Pc == entry.Pc);
            if (IsWhole(entry))
            {
                _entries = [entry, .. _entries.Where(other => other.Hash != entry.Hash || other.Pc != entry.Pc).Take(MaxEntries - 1)];
                Save();
            }

            return isNew;
        }
    }

    private static string Shown(string pc)
    {
        var name = ShowableText.Mend(DirectStory.Printable(pc, MaxPcName), string.Empty).Trim();
        return name.Length == 0 || !ShowableText.Is(name) ? "?" : name;
    }

    private static bool IsWhole(PluginArrival? entry) =>
        entry is { Hash.Length: 64, Pc.Length: > 0 and <= MaxPcName } && entry.Hash.All(char.IsAsciiHexDigitLower) && ShowableText.Is(entry.Pc);

    private static List<PluginArrival> Load(string? filePath)
    {
        try
        {
            return filePath is null || !File.Exists(filePath) || new FileInfo(filePath).Length > MaxFileBytes
                ? []
                : [.. (JsonSerializer.Deserialize<List<PluginArrival>>(File.ReadAllBytes(filePath), Json) ?? []).Where(IsWhole).Take(MaxEntries)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return []; // then a package is "found in" its folder
        }
    }

    private void Save()
    {
        if (_filePath is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            File.WriteAllBytes(_filePath + ".tmp", JsonSerializer.SerializeToUtf8Bytes(_entries, Json));
            File.Move(_filePath + ".tmp", _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Warning("Plugins", $"Where a plugin came from could not be noted: {ex.Message}");
        }
    }
}
