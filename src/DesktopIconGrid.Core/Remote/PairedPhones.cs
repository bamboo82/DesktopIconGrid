using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Core.Remote;

public enum PhoneSaved
{
    Saved,

    /// <summary>It holds, but only until the program ends: the file could not be written, or this PC's own id is not known.</summary>
    UntilTheEnd,

    /// <summary>There are <see cref="PairedPhones.MaxPhones"/> already.</summary>
    Full,

    /// <summary>Not kept at all: its key could not be protected, or is not one.</summary>
    Refused,
}

/// <summary>
/// The phones paired with this PC, in <see cref="FileName"/> in the data folder (0.21.0 plan 55, rule 1). This PC's alone:
/// no sync, restore, import, layout history or card reads or writes it; each entry names its PC (<see cref="ThisDevice.Id"/>)
/// and its key is protected for this Windows user, so a copy of the folder elsewhere pairs nothing. What a newer version
/// wrote in it stays. Read at the first use and kept in memory from then on, where a removal holds even when the file cannot be written.
/// </summary>
/// <param name="filePath">The file; <see langword="null"/> keeps the phones in memory only (tests).</param>
/// <param name="protector">The app gives Windows' DPAPI for the current user.</param>
public sealed class PairedPhones(string? filePath, ISecretProtector protector, Func<DateTimeOffset>? clock = null)
{
    public const string FileName = "phones.json";

    /// <summary>The most phones paired with this PC at a time.</summary>
    public const int MaxPhones = 4;

    /// <summary>A phone not seen for this long is dropped when the phones are read.</summary>
    public static readonly TimeSpan KeptUnseen = TimeSpan.FromDays(90);

    /// <summary>A file larger than this is no file of this app's.</summary>
    public const long MaxFileBytes = 256 * 1024;

    private static readonly (string Name, PhoneTicks Tick)[] TickNames =
    [
        ("media", PhoneTicks.Media), ("input", PhoneTicks.Input), ("bar", PhoneTicks.Bar),
        ("windows", PhoneTicks.Windows), ("send", PhoneTicks.Send), ("power", PhoneTicks.Power),
    ];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly List<PairedPhone> _phones = [];

    private bool _read;

    /// <summary>Removed in this run: a file that could not be read or written then does not bring them back.</summary>
    private readonly HashSet<string> _ended = [];

    /// <summary>The phones of this PC, the longest paired first.</summary>
    public IReadOnlyList<PairedPhone> List()
    {
        lock (_gate)
        {
            EnsureRead();
            return [.. _phones];
        }
    }

    public PairedPhone? Find(string id) => List().FirstOrDefault(phone => phone.Id == id);

    public PhoneSaved Add(PairedPhone phone)
    {
        ArgumentNullException.ThrowIfNull(phone);
        lock (_gate)
        {
            EnsureRead();
            if (!PairedPhone.IsId(phone.Id) || !phone.Key.IsUsable || _phones.Any(p => p.Id == phone.Id) || Protected(phone.Key.Value) is null)
            {
                return PhoneSaved.Refused;
            }

            if (_phones.Count >= MaxPhones)
            {
                return PhoneSaved.Full;
            }

            _phones.Add(phone with { Name = PairedPhone.NameOf(phone.Name) });
            return Save() ? PhoneSaved.Saved : PhoneSaved.UntilTheEnd;
        }
    }

    /// <summary>
    /// Changes the phone's name, ticks, box or when it was seen; its id, its key and when it was paired stay. False when it
    /// is not there (removed meanwhile): then nothing comes back.
    /// </summary>
    public bool Change(string id, Func<PairedPhone, PairedPhone> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_gate)
        {
            EnsureRead();
            var index = _phones.FindIndex(phone => phone.Id == id);
            if (index < 0)
            {
                return false;
            }

            var old = _phones[index];
            var changed = change(old);
            changed = changed with { Id = old.Id, Key = old.Key, Paired = old.Paired, Name = PairedPhone.NameOf(changed.Name) };
            if (changed != old)
            {
                _phones[index] = changed;
                Save();
            }

            return true;
        }
    }

    /// <summary>The phone is out from now on. False when the file still has it, so it would be back after a restart: the window says so.</summary>
    public bool Remove(string id)
    {
        lock (_gate)
        {
            EnsureRead();
            _ended.Add(id);
            _phones.RemoveAll(phone => phone.Id == id);
            return Save();
        }
    }

    private static string? ThisPc() => ThisDevice.IsOfThisMachine && !string.IsNullOrWhiteSpace(ThisDevice.Id) ? ThisDevice.Id : null;

    private void EnsureRead()
    {
        if (_read)
        {
            return;
        }

        if (filePath is null || ThisPc() is not { } pc)
        {
            _read = true;
            return;
        }

        if (!ReadFile(out var root))
        {
            return; // there, but not readable just now: no phone until it is
        }

        _read = true;
        var now = _clock();
        var dropped = false;
        foreach (var node in Entries(root).OfType<JsonObject>().Where(node => IsOf(node, pc)))
        {
            if (PhoneOf(node, now) is not { } phone || _phones.Any(p => p.Id == phone.Id) || _ended.Contains(phone.Id))
            {
                continue;
            }

            if (now - phone.LastSeen > KeptUnseen)
            {
                dropped = true;
                AppLog.Default.Info("Phones", $"The phone \"{phone.Name}\" was not seen for {KeptUnseen.TotalDays:0} days and is no longer paired");
            }
            else if (_phones.Count < MaxPhones)
            {
                _phones.Add(phone);
            }
        }

        if (dropped)
        {
            Save();
        }
    }

    private PairedPhone? PhoneOf(JsonObject node, DateTimeOffset now)
    {
        if (Text(node, "id") is not { } id || !PairedPhone.IsId(id)
            || Text(node, "name") is not { } name
            || node["key"] is not JsonObject key || Text(key, "kind") is not { } kind || Text(key, "value") is not { } kept
            || Time(node, "paired") is not { } paired || Time(node, "lastSeen") is not { } seen
            || Plain(kept) is not { } value || new PhoneKey(kind, value) is not { IsUsable: true } usable)
        {
            return null;
        }

        var ticks = TickNames.Where(tick => IsTrue(node, tick.Name)).Aggregate(PhoneTicks.None, (all, tick) => all | tick.Tick);

        // A time ahead of the clock would never grow old.
        return new PairedPhone(id, PairedPhone.NameOf(name), usable, paired, seen > now ? now : seen, ticks, IsTrue(node, "withoutAsking"));
    }

    /// <summary>
    /// Puts this PC's phones as they are in memory into the file, beside the other PCs' and what else is there. An entry of
    /// this PC that is no phone here (removed, dropped, not readable) goes.
    /// </summary>
    private bool Save()
    {
        if (filePath is null)
        {
            return true;
        }

        if (ThisPc() is not { } pc)
        {
            AppLog.Default.Info("Phones", "This PC's own id could not be read: its phones are paired until the program ends");
            return false;
        }

        if (!_read || !ReadFile(out var root))
        {
            return false; // phones in the file that were not read yet must not be written over
        }

        var entries = Entries(root);
        var old = entries.OfType<JsonObject>().Where(node => IsOf(node, pc)).ToList();
        old.ForEach(node => entries.Remove(node));
        foreach (var phone in _phones)
        {
            var node = old.FirstOrDefault(entry => Text(entry, "id") == phone.Id) ?? new JsonObject();
            if (node["key"] is not JsonObject key || Text(key, "kind") != phone.Key.Kind || Text(key, "value") is not { } kept || Plain(kept) != phone.Key.Value)
            {
                if (Protected(phone.Key.Value) is not { } value)
                {
                    return false;
                }

                node["key"] = new JsonObject { ["kind"] = phone.Key.Kind, ["value"] = value };
            }

            node["device"] = pc;
            node["id"] = phone.Id;
            node["name"] = phone.Name;
            node["paired"] = phone.Paired.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
            node["lastSeen"] = phone.LastSeen.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
            foreach (var (name, tick) in TickNames)
            {
                node[name] = phone.Ticks.HasFlag(tick);
            }

            node["withoutAsking"] = phone.WithoutAsking;
            entries.Add(node);
        }

        return Write(root);
    }

    private string? Protected(string value)
    {
        try
        {
            return protector.Protect(value);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Default.Warning("Phones", $"A phone's key could not be protected: {ex.GetType().Name}");
            return null;
        }
    }

    private string? Plain(string kept)
    {
        try
        {
            return protector.Unprotect(kept);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Default.Debug("Phones", $"A phone's key cannot be read here: {ex.GetType().Name}");
            return null;
        }
    }

    private static bool IsOf(JsonNode? node, string pc) => node is JsonObject entry && Text(entry, "device") == pc;

    private static string? Text(JsonObject node, string member) => node[member] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>Only a plain <c>true</c> allows anything.</summary>
    private static bool IsTrue(JsonObject node, string member) => node[member] is JsonValue value && value.TryGetValue<bool>(out var set) && set;

    private static DateTimeOffset? Time(JsonObject node, string member) =>
        Text(node, member) is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null;

    private static JsonArray Entries(JsonObject root)
    {
        if (root["phones"] is not JsonArray phones)
        {
            root["phones"] = phones = [];
        }

        return phones;
    }

    /// <summary>False when the file is there and cannot be read just now: then it is not written over. One that is not this app's JSON is kept aside.</summary>
    private bool ReadFile(out JsonObject root)
    {
        root = new JsonObject { ["version"] = 1 };
        try
        {
            var info = new FileInfo(filePath!);
            if (!info.Exists)
            {
                return true;
            }

            if (info.Length <= MaxFileBytes)
            {
                try
                {
                    if (JsonNode.Parse(File.ReadAllBytes(filePath!)) is JsonObject read && read["phones"] is null or JsonArray)
                    {
                        foreach (var entry in Entries(read).OfType<JsonObject>())
                        {
                            _ = entry["id"]; // a member named twice is found now
                            _ = (entry["key"] as JsonObject)?["kind"];
                        }

                        root = read;
                        return true;
                    }
                }
                catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
                {
                    AppLog.Default.Debug("Phones", $"The file of the paired phones is not the JSON this app writes: {ex.GetType().Name}");
                }
            }

            var aside = $"{filePath}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Move(filePath!, aside);
            AppLog.Default.Warning("Phones", $"The paired phones could not be read; the file is kept as {Path.GetFileName(aside)}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Warning("Phones", $"The paired phones cannot be read just now: {ex.GetType().Name}");
            return false;
        }
    }

    private bool Write(JsonObject root)
    {
        var temporary = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath!))!);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(JsonSerializer.SerializeToUtf8Bytes(root, Json));
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, filePath!, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Warning("Phones", $"The paired phones could not be written: {ex.GetType().Name}");
            try
            {
                File.Delete(temporary);
            }
            catch (Exception left) when (left is IOException or UnauthorizedAccessException)
            {
                AppLog.Default.Debug("Phones", $"{Path.GetFileName(temporary)} could not be deleted");
            }

            return false;
        }
    }
}
