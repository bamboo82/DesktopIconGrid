using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopIconGrid.Core.SpecialIcons;

namespace DesktopIconGrid.Core.Sync;

/// <summary>
/// One PC's card in the sync place (0.18.0 plan 42 WP1): its device id, its name, the network addresses it had when the
/// card was written, when that was (UTC) and the program's version. Addresses are only shown: nothing connects to them.
/// </summary>
/// <param name="Updated">When the name or the addresses last changed on that PC; not a heartbeat.</param>
/// <param name="Receives">
/// Whether that PC takes files now, as it said when it wrote the card (0.20.0 plan 51 WP3: what its direct inbox's rule
/// says); <see langword="null"/> when the card does not say (one written before 0.20.0, or a value that is not true or
/// false). Another PC's claim: it decides nothing here but a line of text, and a drop is still tried.
/// </param>
public sealed record NeighborCard(string Id, string Name, IReadOnlyList<string> Addresses, DateTimeOffset? Updated, string? Version = null, bool? Receives = null)
{
    /// <summary>
    /// The same PC with the same name and addresses, in the same order: nothing to write or to show again. Whether it
    /// receives is not compared here (a Computer icon keeps what this compares, and receiving is not kept on the bar):
    /// the card's writer and the book compare it beside this.
    /// </summary>
    public bool SaysTheSameAs(NeighborCard? other) =>
        other is not null
        && string.Equals(Id, other.Id, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Name, other.Name, StringComparison.Ordinal)
        && Addresses.SequenceEqual(other.Addresses, StringComparer.Ordinal);
}

/// <summary>Why a card was not taken. A card that is not taken is logged once and left where it is.</summary>
public enum NeighborCardProblem
{
    None,

    /// <summary>Over <see cref="NeighborCards.MaxBytes"/>: not read at all.</summary>
    TooLarge,

    /// <summary>Not the JSON a card is.</summary>
    NotJson,

    /// <summary>The id inside is missing, not a device id, or not the file's name.</summary>
    WrongId,
}

/// <summary>Reading and writing cards under the rules of plan 42 WP1.</summary>
public static class NeighborCards
{
    /// <summary>The folder of the cards in the sync folder, and in the app's folder on Google Drive.</summary>
    public const string FolderName = "neighbors";

    /// <summary>A card larger than this is not read.</summary>
    public const int MaxBytes = 16 * 1024;

    /// <summary>At most this many cards are read, the newest first.</summary>
    public const int MaxCards = 64;

    /// <summary>At most this many addresses are written or taken from a card.</summary>
    public const int MaxAddresses = 8;

    /// <summary>A name is cut to this many characters.</summary>
    public const int MaxNameLength = 60;

    private const int MaxVersionLength = 32;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The card's file name: the device id in lower case and <c>.json</c>.</summary>
    public static string FileName(string id) => id.ToLowerInvariant() + ".json";

    /// <summary>The device id a card's file name stands for, or <see langword="null"/> for any other file.</summary>
    public static string? IdOf(string fileName) =>
        fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && fileName[..^5] is var id && FolderInbox.IsDeviceId(id)
            ? id.ToLowerInvariant()
            : null;

    /// <summary>This PC's card as it is written: its id, its name fit to show, its addresses (already chosen), the time and version given.</summary>
    /// <param name="receives">Whether this PC takes files now (plan 51 WP3); <see langword="null"/> leaves it out of the card.</param>
    public static NeighborCard Make(string id, string name, IEnumerable<string> addresses, DateTimeOffset updated, string? version, bool? receives = null) =>
        new(id.ToLowerInvariant(), NameFitToShow(name, id), Clean(addresses), updated.ToUniversalTime(), Short(version), receives);

    public static byte[] Serialize(NeighborCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return JsonSerializer.SerializeToUtf8Bytes(
            new Stored { Id = card.Id, Name = card.Name, Addresses = [.. card.Addresses], Updated = card.Updated?.ToUniversalTime(), Version = card.Version, Receives = card.Receives },
            Json);
    }

    /// <summary>
    /// A card read from the file <paramref name="fileName"/>, under the rules above, or <see langword="null"/> with why
    /// it was not taken. Never throws for what the file holds.
    /// </summary>
    public static NeighborCard? Read(string fileName, ReadOnlySpan<byte> content, out NeighborCardProblem problem)
    {
        if (content.Length > MaxBytes)
        {
            problem = NeighborCardProblem.TooLarge;
            return null;
        }

        var fileId = IdOf(fileName);
        Stored? stored;
        try
        {
            stored = JsonSerializer.Deserialize<Stored>(content, Json);
        }
        catch (JsonException)
        {
            problem = NeighborCardProblem.NotJson;
            return null;
        }

        if (stored is null)
        {
            problem = NeighborCardProblem.NotJson;
            return null;
        }

        if (fileId is null || !FolderInbox.IsDeviceId(stored.Id) || !string.Equals(stored.Id, fileId, StringComparison.OrdinalIgnoreCase))
        {
            problem = NeighborCardProblem.WrongId;
            return null;
        }

        problem = NeighborCardProblem.None;
        return new NeighborCard(fileId, NameFitToShow(stored.Name, fileId), Clean(stored.Addresses ?? []), stored.Updated?.ToUniversalTime(), Short(stored.Version), stored.Receives);
    }

    /// <summary>
    /// A name as the map shows it: trimmed, at most <see cref="MaxNameLength"/> characters, and shown as written (no
    /// control, format or odd space characters, <see cref="CommandTileSettings.IsShowable"/>); else the id's first 8 characters.
    /// </summary>
    public static string NameFitToShow(string? name, string id)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length > MaxNameLength)
        {
            trimmed = trimmed[..MaxNameLength].TrimEnd();
        }

        return trimmed.Length == 0 || !CommandTileSettings.IsShowable(trimmed) ? id[..Math.Min(8, id.Length)].ToLowerInvariant() : trimmed;
    }

    /// <summary>
    /// The addresses that parse and that this PC would put on its own card (<see cref="NeighborAddresses.Counts"/>), each
    /// written back as the parsed value says it (so nothing else rides along), IPv4 only in its plain dotted form, without
    /// repeats, at most <see cref="MaxAddresses"/>. The same rule on reading and writing.
    /// </summary>
    internal static IReadOnlyList<string> Clean(IEnumerable<string?> addresses)
    {
        var kept = new List<string>();
        foreach (var text in addresses)
        {
            if (kept.Count == MaxAddresses)
            {
                break;
            }

            // IPv4 only in its plain dotted form: Windows reads "192.168.001.020" as octal and "10.1" as 10.0.0.1, so a
            // card that says one thing would show another.
            if (text is { Length: > 0 and <= 64 } && text.Trim() is var trimmed && IPAddress.TryParse(trimmed, out var address)
                && address.ToString() is var written
                && (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
                    || (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && written == trimmed))
                && NeighborAddresses.Counts(address) // a card's addresses keep the rule of our own: 0.19.0 connects to them (review 56 N3)
                && !kept.Contains(written, StringComparer.OrdinalIgnoreCase))
            {
                kept.Add(written);
            }
        }

        return kept;
    }

    private static string? Short(string? version)
    {
        var trimmed = version?.Trim();
        return string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxVersionLength || !trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+')
            ? null
            : trimmed;
    }

    private sealed class Stored
    {
        public string? Id { get; set; }

        public string? Name { get; set; }

        public List<string?>? Addresses { get; set; }

        public DateTimeOffset? Updated { get; set; }

        public string? Version { get; set; }

        /// <summary>
        /// Written only when known (plan 51 WP3). A reader before 0.20.0 passes the field over (System.Text.Json's default
        /// for a member it does not have), so its card is read as before.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        [JsonConverter(typeof(TrueOrFalse))]
        public bool? Receives { get; set; }
    }

    /// <summary>
    /// <c>true</c> or <c>false</c>; anything else (a string, a number, an object) is "not known" rather than a card that is
    /// not JSON, so a later version's other form of the field never costs the card (plan 51 WP3).
    /// </summary>
    private sealed class TrueOrFalse : JsonConverter<bool?>
    {
        public override bool HandleNull => true;

        public override bool? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.True:
                    return true;
                case JsonTokenType.False:
                    return false;
                case JsonTokenType.StartObject or JsonTokenType.StartArray:
                    reader.Skip();
                    return null;
                default:
                    return null;
            }
        }

        public override void Write(Utf8JsonWriter writer, bool? value, JsonSerializerOptions options)
        {
            if (value is { } known)
            {
                writer.WriteBooleanValue(known);
            }
            else
            {
                writer.WriteNullValue();
            }
        }
    }
}
