using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Storage;

namespace DesktopIconGrid.Core.Drives;

/// <summary>
/// This PC's drive list in <see cref="FileName"/> next to the layout (0.20.0 plan 52 WP1), one block per PC by
/// <see cref="ThisDevice.Id"/> as <c>usage.json</c> has them, so a portable copy does not make one PC's drives on another.
/// Never synced or imported. The file is read and written as a tree: other PCs' blocks, members a newer version wrote and
/// entries this version cannot read go back as they were. One that is not this app's JSON is kept beside it as
/// <c>drives.json.corrupt-&lt;date&gt;</c>; one that cannot be read just now is never written over.
/// </summary>
public sealed class DriveMappings
{
    public const string FileName = "drives.json";
    public const int MaxMappings = 64;
    public const long MaxFileBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly object _gate = new();
    private readonly string _path;
    private readonly string? _pc;
    private DriveList _current = DriveList.Empty;

    /// <param name="thisPc">This PC's key; by default <see cref="ThisDevice.Id"/> when it is this machine's own. Without one nothing is read or written.</param>
    public DriveMappings(string filePath, Func<string?>? thisPc = null)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        _path = filePath;
        var pc = thisPc is not null ? thisPc() : ThisDevice.IsOfThisMachine ? ThisDevice.Id : null;
        _pc = string.IsNullOrWhiteSpace(pc) ? null : pc;
    }

    /// <summary>The list as last read or written.</summary>
    public DriveList Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>Reads this PC's list; one that cannot be read just now leaves <see cref="Current"/> as it was.</summary>
    public DriveList Load()
    {
        lock (_gate)
        {
            if (_pc is not null && Read(out var root))
            {
                _current = ListOf(root?["pcs"]?[_pc] as JsonObject);
            }

            return _current;
        }
    }

    /// <summary>
    /// Reads the file again, applies <paramref name="change"/> to this PC's list and writes it. False when nothing was
    /// written: the file cannot be read or written just now, the PC's key is not known, or the list would be too long.
    /// </summary>
    public bool Update(Func<DriveList, DriveList> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_gate)
        {
            if (_pc is null || !Read(out var root))
            {
                return false;
            }

            root ??= [];
            if (root["pcs"] is not JsonObject pcs)
            {
                root["pcs"] = pcs = [];
            }

            if (pcs[_pc] is not JsonObject block)
            {
                pcs[_pc] = block = [];
            }

            var wanted = change(ListOf(block));
            if (wanted.Mappings.Count > MaxMappings || wanted.Mappings.Select(mapping => mapping.Letter).Distinct().Count() != wanted.Mappings.Count)
            {
                return false;
            }

            root["version"] ??= 1;
            Compose(block, wanted);
            if (!Write(root))
            {
                return false;
            }

            _current = wanted;
            return true;
        }
    }

    private static DriveList ListOf(JsonObject? block) =>
        block is null
            ? DriveList.Empty
            : new DriveList(
                Entries(block).Select(entry => entry.Mapping).ToList(),
                BoolOf(block["createAtStart"], true),
                BoolOf(block["notifyFailures"], true),
                BoolOf(block["hideOthers"], false));

    /// <summary>The entries this version can read, with their nodes: the first of each letter, at most <see cref="MaxMappings"/>.</summary>
    private static List<(JsonObject Node, DriveMapping Mapping)> Entries(JsonObject block)
    {
        var entries = new List<(JsonObject, DriveMapping)>();
        var letters = new HashSet<char>();
        foreach (var node in (block["drives"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (entries.Count < MaxMappings
                && TextOf(node["letter"]) is { Length: 1 } letter
                && DriveMapping.Make(letter[0], TextOf(node["path"]), TextOf(node["label"]), TextOf(node["user"]), BoolOf(node["connectAtStart"], true)) is { } mapping
                && letters.Add(mapping.Letter))
            {
                entries.Add((node, mapping));
            }
        }

        return entries;
    }

    private static void Compose(JsonObject block, DriveList wanted)
    {
        block["createAtStart"] = wanted.CreateAtStart;
        block["notifyFailures"] = wanted.NotifyFailures;
        block["hideOthers"] = wanted.HideOthers;
        var read = Entries(block);
        var array = block["drives"] as JsonArray ?? [];
        var unread = array.Where(node => !read.Any(entry => ReferenceEquals(entry.Node, node))).Select(node => node?.DeepClone()).ToList();
        var drives = new JsonArray();
        foreach (var mapping in wanted.Mappings)
        {
            // An entry whose letter changed is found by its path, so what a newer version wrote in it goes along.
            var old = read.FirstOrDefault(entry => entry.Mapping.Letter == mapping.Letter).Node
                ?? read.FirstOrDefault(entry => DrivePaths.Same(entry.Mapping.Path, mapping.Path) && wanted.Find(entry.Mapping.Letter) is null).Node;
            var node = old?.DeepClone() as JsonObject ?? [];
            node["letter"] = mapping.Letter.ToString();
            node["path"] = mapping.Path;
            node["label"] = mapping.Label;
            node["user"] = mapping.User;
            node["connectAtStart"] = mapping.ConnectAtStart;
            drives.Add(node);
        }

        foreach (var node in unread)
        {
            drives.Add(node);
        }

        block["drives"] = drives;
    }

    /// <summary>False when the file is there and cannot be used just now; true with none when there is no file (or it was set aside).</summary>
    private bool Read(out JsonObject? root)
    {
        root = null;
        try
        {
            var info = new FileInfo(_path);
            if (!info.Exists)
            {
                return true;
            }

            if (info.Length <= MaxFileBytes)
            {
                try
                {
                    if (JsonNode.Parse(File.ReadAllBytes(_path)) is JsonObject read && read["pcs"] is null or JsonObject)
                    {
                        Touch(read); // a member named twice is found now, not at the write
                        root = read;
                        return true;
                    }
                }
                catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
                {
                    AppLog.Default.Debug("Drives", $"The drive list is not the JSON this app writes: {ex.GetType().Name}");
                }
            }

            var aside = $"{_path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Move(_path, aside);
            AppLog.Default.Warning("Drives", $"The drive list could not be read as this app's; it is kept as {Path.GetFileName(aside)} and the list begins anew");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Warning("Drives", $"The drive list cannot be read just now: {ex.Message}");
            return false;
        }
    }

    /// <summary>Every object built now (a JsonObject finds a repeated member only when it is first asked).</summary>
    private static void Touch(JsonNode? node)
    {
        if (node is JsonObject members)
        {
            foreach (var (_, member) in members)
            {
                Touch(member);
            }
        }
        else if (node is JsonArray items)
        {
            foreach (var item in items)
            {
                Touch(item);
            }
        }
    }

    private bool Write(JsonObject root)
    {
        var temporary = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(JsonSerializer.SerializeToUtf8Bytes(root, Json));
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, _path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Warning("Drives", $"The drive list could not be written: {ex.Message}");
            try
            {
                File.Delete(temporary);
            }
            catch (Exception left) when (left is IOException or UnauthorizedAccessException)
            {
                AppLog.Default.Debug("Drives", $"{Path.GetFileName(temporary)} could not be deleted");
            }

            return false;
        }
    }

    private static string? TextOf(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool BoolOf(JsonNode? node, bool otherwise) => node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : otherwise;
}
