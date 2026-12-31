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

    /// <summary>The phone is not paired (removed meanwhile): nothing was changed.</summary>
    Gone,
}

/// <summary>
/// The phones paired with this PC, in <see cref="FileName"/> in the data folder (0.21.0 plan 55, rule 1). This PC's alone:
/// no sync, restore, import, layout history or card reads or writes it. All that counts of a phone (its id and PC, its key, its
/// ticks, whether it is asked about) is sealed together for this Windows user (review 82 P1), so who can write the folder can take
/// a phone away, or put an old file back, but cannot give one a tick. The plain members beside the seal are for people to read;
/// nothing is taken from them. What this version cannot read stays in the file and pairs nothing.
/// </summary>
/// <remarks>
/// Kept in memory from the first read on. A change that could not be written holds in memory, is reported, and is written at the
/// next use that can (review 82 P2, P3).
/// </remarks>
/// <param name="filePath">The file; <see langword="null"/> keeps the phones in memory only (tests).</param>
/// <param name="protector">The app gives Windows' DPAPI for the current user, which also tells a changed value.</param>
public sealed class PairedPhones(string? filePath, ISecretProtector protector, Func<DateTimeOffset>? clock = null)
{
    public const string FileName = "phones.json";

    /// <summary>The most phones paired with this PC at a time.</summary>
    public const int MaxPhones = 4;

    /// <summary>A phone not seen for this long is dropped when the phones are read, and when it comes.</summary>
    public static readonly TimeSpan KeptUnseen = TimeSpan.FromDays(90);

    /// <summary>A file larger than this is no file of this app's; none is written.</summary>
    public const long MaxFileBytes = 256 * 1024;

    private const int FileVersion = 1;

    /// <summary>What a seal of this form holds; a newer version's other form is not opened.</summary>
    private const string SealForm = "phone/1";

    private static readonly TimeSpan SaidAgain = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);

    /// <summary>In the order they were paired.</summary>
    private readonly List<PairedPhone> _phones = [];

    /// <summary>Removed in this run: a file that could not be read or written then does not bring them back.</summary>
    private readonly HashSet<string> _ended = [];

    private bool _read;

    /// <summary>The file does not say what memory does.</summary>
    private bool _unwritten;

    private DateTimeOffset? _said;

    /// <summary>The phones of this PC, the longest paired first.</summary>
    public IReadOnlyList<PairedPhone> List()
    {
        lock (_gate)
        {
            Refresh();
            return [.. _phones];
        }
    }

    public PairedPhone? Find(string id) => List().FirstOrDefault(phone => phone.Id == id);

    /// <summary>
    /// A phone that connects: the phone, seen now, or <see langword="null"/> when it is not paired, or no longer since it was not seen
    /// for <see cref="KeptUnseen"/>. Its proof of its key comes after this.
    /// </summary>
    public PairedPhone? Arrives(string id)
    {
        lock (_gate)
        {
            Refresh();
            var index = _phones.FindIndex(phone => phone.Id == id);
            if (index < 0)
            {
                return null;
            }

            var phone = _phones[index];
            if (IsTooOld(phone))
            {
                Drop(phone);
                Store();
                return null;
            }

            _phones[index] = phone = phone with { LastSeen = _clock() };
            Store();
            return phone;
        }
    }

    /// <summary>Pairs a phone, with 媒體與音量 and nothing else whatever <paramref name="phone"/> says: the owner ticks the rest afterwards.</summary>
    public PhoneSaved Add(PairedPhone phone)
    {
        ArgumentNullException.ThrowIfNull(phone);
        lock (_gate)
        {
            Refresh();
            var added = Fit(phone) with { Ticks = PhoneTicks.Media, WithoutAsking = false };
            if (!PairedPhone.IsId(phone.Id) || !phone.Key.IsUsable || _ended.Contains(phone.Id) || _phones.Any(p => p.Id == phone.Id) || Sealed(added, string.Empty, null) is null)
            {
                return PhoneSaved.Refused;
            }

            if (_phones.Count >= MaxPhones)
            {
                return PhoneSaved.Full;
            }

            _phones.Add(added);
            Sort();
            return Store() ? PhoneSaved.Saved : PhoneSaved.UntilTheEnd;
        }
    }

    /// <summary>
    /// Changes the phone's name, ticks, box or when it was seen; its id, its key and when it was paired stay.
    /// <see cref="PhoneSaved.UntilTheEnd"/> says that the file still has it as it was: a tick taken away would be back after a
    /// restart unless a later use can write it, and the window says so.
    /// </summary>
    /// <param name="change">Runs outside the lock, and again when the phone was changed meanwhile.</param>
    public PhoneSaved Change(string id, Func<PairedPhone, PairedPhone> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        while (true)
        {
            if (Find(id) is not { } old)
            {
                return PhoneSaved.Gone;
            }

            var wanted = change(old);
            lock (_gate)
            {
                var index = _phones.FindIndex(phone => phone.Id == id);
                if (index < 0)
                {
                    return PhoneSaved.Gone;
                }

                if (_phones[index] != old)
                {
                    continue;
                }

                var changed = Fit(wanted with { Id = old.Id, Key = old.Key, Paired = old.Paired });
                if (changed != old)
                {
                    _phones[index] = changed;
                    Store();
                }

                return _unwritten ? PhoneSaved.UntilTheEnd : PhoneSaved.Saved;
            }
        }
    }

    /// <summary>The phone is out from now on. False when the file still has it, so it would be back after a restart unless a later use can write it: the window says so.</summary>
    public bool Remove(string id)
    {
        lock (_gate)
        {
            Refresh();
            _ended.Add(id);
            _phones.RemoveAll(phone => phone.Id == id);
            return Store();
        }
    }

    private static string? ThisPc() => ThisDevice.IsOfThisMachine && !string.IsNullOrWhiteSpace(ThisDevice.Id) ? ThisDevice.Id : null;

    /// <summary>As it may be kept: a name fit to show, known ticks only, and no time ahead of the clock, which would never grow old.</summary>
    private PairedPhone Fit(PairedPhone phone) => phone with
    {
        Name = PairedPhone.NameOf(phone.Name),
        Ticks = phone.Ticks & PhoneTicks.All,
        LastSeen = phone.LastSeen > _clock() ? _clock() : phone.LastSeen,
    };

    private bool IsTooOld(PairedPhone phone) => _clock() - phone.LastSeen > KeptUnseen;

    private void Drop(PairedPhone phone)
    {
        _phones.Remove(phone);
        _ended.Add(phone.Id);
        AppLog.Default.Info("Phones", $"The phone \"{phone.Name}\" was not seen for {KeptUnseen.TotalDays:0} days and is no longer paired");
    }

    private void Sort() => _phones.Sort((a, b) => a.Paired != b.Paired ? a.Paired.CompareTo(b.Paired) : string.CompareOrdinal(a.Id, b.Id));

    /// <summary>At each use: reads the file when that was not possible yet, and writes what it has not taken yet.</summary>
    private void Refresh()
    {
        if (!_read)
        {
            ReadPhones();
        }

        if (_read && _unwritten)
        {
            Store();
        }
    }

    private void ReadPhones()
    {
        if (filePath is null)
        {
            _read = true;
            return;
        }

        if (ThisPc() is not { } pc || ReadFile() is not { } root)
        {
            return; // no phone but those of this run, until the file or this PC's id can be read
        }

        _read = true;
        _unwritten |= _phones.Count > 0; // paired before the file could be read
        foreach (var phone in Entries(root).Select(node => Opened(node, pc)).OfType<PairedPhone>().OrderBy(phone => phone.Paired).ThenBy(phone => phone.Id, StringComparer.Ordinal))
        {
            var fit = Fit(phone);
            _unwritten |= fit != phone;
            if (_ended.Contains(phone.Id))
            {
                _unwritten = true; // removed before the file could be read
            }
            else if (IsTooOld(fit))
            {
                Drop(fit);
                _unwritten = true;
            }
            else if (_phones.Count < MaxPhones && _phones.All(p => p.Id != phone.Id))
            {
                _phones.Add(fit);
            }
        }

        Sort();
    }

    /// <summary>
    /// Puts this PC's phones as they are in memory into the file, beside what else is there: other PCs' entries, and any this
    /// version cannot open. True when the file has them.
    /// </summary>
    private bool Store()
    {
        _unwritten = !Save();
        return !_unwritten;
    }

    private bool Save()
    {
        if (filePath is null)
        {
            return true;
        }

        if (ThisPc() is not { } pc)
        {
            Say(() => AppLog.Default.Info("Phones", "This PC's own id could not be read: its phones are paired until the program ends"));
            return false;
        }

        if (!_read || ReadFile() is not { } root)
        {
            return false; // phones in the file that were not read yet must not be written over
        }

        var entries = Entries(root);
        var old = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var node in entries.OfType<JsonObject>().ToList())
        {
            if (Opened(node, pc) is { } phone)
            {
                entries.Remove(node);
                old.TryAdd(phone.Id, node);
            }
        }

        foreach (var phone in _phones)
        {
            var node = old.GetValueOrDefault(phone.Id) ?? new JsonObject();
            if (Sealed(phone, pc, Contents(node)) is not { } value)
            {
                return false;
            }

            node["device"] = pc;
            node["id"] = phone.Id;
            node["name"] = phone.Name;
            node["lastSeen"] = TextOf(phone.LastSeen);
            node["sealed"] = value;
            entries.Add(node);
        }

        return Write(root);
    }

    // ---- the seal ----

    /// <param name="before">What the seal held, so that a newer version's additions stay.</param>
    private string? Sealed(PairedPhone phone, string pc, JsonObject? before)
    {
        var contents = before ?? new JsonObject();
        contents["form"] = SealForm;
        contents["device"] = pc;
        contents["id"] = phone.Id;
        contents["name"] = phone.Name;
        contents["keyKind"] = phone.Key.Kind;
        contents["key"] = phone.Key.Value;
        contents["paired"] = TextOf(phone.Paired);
        contents["lastSeen"] = TextOf(phone.LastSeen);
        contents["ticks"] = (int)phone.Ticks;
        contents["withoutAsking"] = phone.WithoutAsking;
        try
        {
            return protector.Protect(contents.ToJsonString());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Say(() => AppLog.Default.Warning("Phones", $"A phone's key could not be protected: {ex.GetType().Name}"));
            return null;
        }
    }

    private JsonObject? Contents(JsonObject node)
    {
        try
        {
            return Text(node, "sealed") is { } value && protector.Unprotect(value) is { } plain && JsonNode.Parse(plain) is JsonObject contents && Text(contents, "form") == SealForm
                ? contents : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null; // sealed by another user or PC, changed, or not a seal; what it was is not logged
        }
    }

    /// <summary>The phone an entry holds: only what its seal says, and only when that names this PC and the entry's own id.</summary>
    private PairedPhone? Opened(JsonNode? entry, string pc)
    {
        if (entry is not JsonObject node || Text(node, "device") != pc || Contents(node) is not { } contents)
        {
            return null;
        }

        try
        {
            return Text(contents, "device") == pc && Text(contents, "id") is { } id && PairedPhone.IsId(id) && Text(node, "id") == id
                && Text(contents, "name") is { } name && Text(contents, "keyKind") is { } kind && Text(contents, "key") is { } value
                && new PhoneKey(kind, value) is { IsUsable: true } key
                && Time(contents, "paired") is { } paired && Time(contents, "lastSeen") is { } seen
                && contents["ticks"] is JsonValue number && number.TryGetValue<int>(out var ticks)
                && contents["withoutAsking"] is JsonValue box && box.TryGetValue<bool>(out var withoutAsking)
                    ? new PairedPhone(id, name, key, paired, seen, (PhoneTicks)ticks, withoutAsking) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null; // a member named twice
        }
    }

    // ---- the file ----

    private static string? Text(JsonObject node, string member) => node[member] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string TextOf(DateTimeOffset time) => time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    /// <summary>A whole time as <see cref="TextOf"/> writes it; "00:00" would otherwise be today for ever.</summary>
    private static DateTimeOffset? Time(JsonObject node, string member) =>
        DateTimeOffset.TryParseExact(Text(node, member), "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

    /// <summary>What may be tried at every use is said once a minute at most.</summary>
    private void Say(Action say)
    {
        var now = _clock();
        if (_said is not { } said || now - said >= SaidAgain || now < said)
        {
            _said = now;
            say();
        }
    }

    private static JsonArray Entries(JsonObject root)
    {
        if (root["phones"] is not JsonArray phones)
        {
            root["phones"] = phones = [];
        }

        return phones;
    }

    /// <summary>
    /// The file, a new one when there is none; <see langword="null"/> when it is there and cannot be read just now, or is of a newer
    /// form: then it is not written over. One that is not this app's JSON is kept aside.
    /// </summary>
    private JsonObject? ReadFile()
    {
        try
        {
            var info = new FileInfo(filePath!);
            if (!info.Exists)
            {
                return new JsonObject { ["version"] = FileVersion };
            }

            if (info.Length <= MaxFileBytes)
            {
                try
                {
                    if (JsonNode.Parse(File.ReadAllBytes(filePath!)) is JsonObject read)
                    {
                        if (read["version"] is JsonValue version && version.TryGetValue<int>(out var number) && number > FileVersion)
                        {
                            Say(() => AppLog.Default.Warning("Phones", "The paired phones were written by a newer version: none is paired here, and the file stays as it is"));
                            return null;
                        }

                        if (read["phones"] is null or JsonArray)
                        {
                            foreach (var entry in Entries(read).OfType<JsonObject>())
                            {
                                _ = entry["id"]; // a member named twice is found now
                            }

                            return read;
                        }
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
            return new JsonObject { ["version"] = FileVersion };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say(() => AppLog.Default.Warning("Phones", $"The paired phones cannot be read just now: {ex.GetType().Name}"));
            return null;
        }
    }

    private bool Write(JsonObject root)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(root, Json);
        if (bytes.Length > MaxFileBytes)
        {
            Say(() => AppLog.Default.Warning("Phones", $"The paired phones are not written: with what else is in the file they would be {bytes.Length} bytes, more than is read again"));
            return false;
        }

        var temporary = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath!))!);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, filePath!, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say(() => AppLog.Default.Warning("Phones", $"The paired phones could not be written: {ex.GetType().Name}"));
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
