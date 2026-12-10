using System.Security.Cryptography;
using System.Text.Json;

namespace DesktopIconGrid.Core.Sync.Direct;

/// <summary>An offer, an answer, or the answering PC's word that it is there (review 59).</summary>
public enum SignalKind
{
    Offer,
    Answer,

    /// <summary>
    /// From the PC that answers (its id sorts higher) to the one that offers: "I am here now, try me". No SDP. Its only
    /// effect: that PC's back-off starts over and a step follows, when there is no connection and no waiting offer to it.
    /// </summary>
    Ready,
}

/// <summary>
/// One signal message (0.19.0 plan 44 WP2): the whole offer or the whole answer of one try, from one PC to another,
/// through the sync place. One file each way, never trickled. A <see cref="SignalKind.Ready"/> has an empty SDP.
/// </summary>
/// <param name="Session">32 hex characters; the offer's, repeated by its answer; a ready's own.</param>
/// <param name="Created">When it was written (UTC).</param>
public sealed record SignalMessage(string From, string To, string Session, SignalKind Kind, string Sdp, DateTimeOffset Created);

/// <summary>Why a signal message was not taken.</summary>
public enum SignalProblem
{
    None,

    /// <summary>Over <see cref="SignalMessages.MaxBytes"/>.</summary>
    TooLarge,

    /// <summary>Not the JSON this program writes, or a field missing.</summary>
    NotJson,

    /// <summary><c>from</c> or <c>to</c> is not a device id, <c>to</c> is not this PC, or <c>from</c> and the session are not the file's name.</summary>
    WrongIds,

    /// <summary>The sender has no card in Neighbors (it was removed, or it shares nothing).</summary>
    NoCard,

    /// <summary><c>created</c> is more than <see cref="SignalMessages.MaxAge"/> away from now.</summary>
    TooOld,

    /// <summary>The SDP is not one data section with a fingerprint and nothing else.</summary>
    BadSdp,

    /// <summary>
    /// An offer from the PC that should answer (its id sorts higher), a ready from the PC that should offer, an answer for
    /// a session this PC did not offer, or a session the desk took before (review 59 S1).
    /// </summary>
    Unexpected,
}

/// <summary>
/// The signal messages' file names, their JSON, and the rules a message read from the sync place must pass. A message is
/// another PC's file, so it is data: anything that fails is dropped (and the file deleted by its addressee), never acted on.
/// </summary>
public static class SignalMessages
{
    /// <summary>The folder in the sync place: <c>signal\&lt;to id&gt;\&lt;from id&gt;-&lt;session&gt;.json</c>.</summary>
    public const string FolderName = "signal";

    /// <summary>A message's largest size: an SDP with every candidate is a few kilobytes.</summary>
    public const int MaxBytes = 64 * 1024;

    /// <summary>At most this many waiting messages are read in one look.</summary>
    public const int MaxPerLook = 16;

    /// <summary>A message is taken only this close to now, either way (two PCs' clocks differ a little), and deleted by its addressee after it.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>A new session: 32 hex characters from the system's random generator.</summary>
    public static string NewSession() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>The message's file name in its addressee's folder.</summary>
    public static string FileName(string from, string session) => $"{from.ToLowerInvariant()}-{session.ToLowerInvariant()}.json";

    /// <summary>The name of the check's probe file (plan 47 W3.2): not a message's (<see cref="NameOf"/> refuses it), so nothing reads it.</summary>
    public static string ProbeName() => $"check-{Guid.NewGuid():N}.tmp";

    /// <summary>The sender and session a file name says, or <see langword="null"/> for any other name.</summary>
    public static (string From, string Session)? NameOf(string fileName)
    {
        if (fileName is not { Length: 32 + 1 + 32 + 5 } || !fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || fileName[32] != '-')
        {
            return null;
        }

        var from = fileName[..32];
        var session = fileName[33..65];
        return FolderInbox.IsDeviceId(from) && FolderInbox.IsDeviceId(session) ? (from.ToLowerInvariant(), session.ToLowerInvariant()) : null;
    }

    /// <summary>
    /// Who offers: the PC whose device id sorts lower (ordinal, case ignored). The other only answers, so two PCs never
    /// offer to each other at once.
    /// </summary>
    public static bool Offers(string ownId, string otherId) =>
        string.CompareOrdinal(ownId.ToLowerInvariant(), otherId.ToLowerInvariant()) < 0;

    public static byte[] Serialize(SignalMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return JsonSerializer.SerializeToUtf8Bytes(
            new Stored
            {
                From = message.From.ToLowerInvariant(),
                To = message.To.ToLowerInvariant(),
                Session = message.Session.ToLowerInvariant(),
                Kind = message.Kind switch { SignalKind.Offer => "offer", SignalKind.Answer => "answer", _ => "ready" },
                Sdp = message.Kind == SignalKind.Ready ? string.Empty : message.Sdp,
                Created = message.Created.ToUniversalTime(),
            },
            Json);
    }

    /// <summary>
    /// A message read from the file <paramref name="fileName"/> in this PC's folder, under the rules: at most
    /// <see cref="MaxBytes"/>; <c>from</c> and <c>to</c> device ids, <c>to</c> this PC, <c>from</c> and the session the
    /// file's name; the sender has a card (<paramref name="hasCard"/>); <c>created</c> within <see cref="MaxAge"/> of
    /// <paramref name="now"/>; the SDP one data section with a fingerprint (<see cref="IsDataOnly"/>); an offer only from
    /// the PC that offers, a ready (no SDP) only from the PC that answers. Whether an answer is for a session this PC
    /// offered, and whether a session was taken before, is the desk's (<see cref="SignalDesk"/>).
    /// Never throws for what the file holds.
    /// </summary>
    public static SignalMessage? Read(string fileName, ReadOnlySpan<byte> content, string ownId, Func<string, bool> hasCard, DateTimeOffset now, out SignalProblem problem)
    {
        ArgumentNullException.ThrowIfNull(hasCard);
        if (content.Length > MaxBytes)
        {
            problem = SignalProblem.TooLarge;
            return null;
        }

        Stored? stored;
        try
        {
            stored = JsonSerializer.Deserialize<Stored>(content, Json);
        }
        catch (JsonException)
        {
            problem = SignalProblem.NotJson;
            return null;
        }

        var kind = stored?.Kind switch
        {
            "offer" => SignalKind.Offer,
            "answer" => (SignalKind?)SignalKind.Answer,
            "ready" => SignalKind.Ready,
            _ => null,
        };
        if (stored is null || kind is null || (stored.Sdp is null && kind != SignalKind.Ready) || stored.Created is null)
        {
            problem = SignalProblem.NotJson;
            return null;
        }

        var name = NameOf(fileName);
        if (name is not { } named
            || !FolderInbox.IsDeviceId(stored.From) || !FolderInbox.IsDeviceId(stored.To) || !FolderInbox.IsDeviceId(stored.Session)
            || !string.Equals(stored.To, ownId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(stored.From, named.From, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(stored.Session, named.Session, StringComparison.OrdinalIgnoreCase)
            || string.Equals(stored.From, ownId, StringComparison.OrdinalIgnoreCase))
        {
            problem = SignalProblem.WrongIds;
            return null;
        }

        var from = stored.From!.ToLowerInvariant();
        if (!hasCard(from))
        {
            problem = SignalProblem.NoCard;
            return null;
        }

        var created = stored.Created.Value.ToUniversalTime();
        if ((now - created).Duration() > MaxAge)
        {
            problem = SignalProblem.TooOld;
            return null;
        }

        if (kind == SignalKind.Ready ? !string.IsNullOrEmpty(stored.Sdp) : !IsDataOnly(stored.Sdp!))
        {
            problem = SignalProblem.BadSdp; // a ready carries no SDP (review 59)
            return null;
        }

        if ((kind == SignalKind.Offer && !Offers(from, ownId)) || (kind == SignalKind.Ready && !Offers(ownId, from)))
        {
            problem = SignalProblem.Unexpected; // offers come from the lower id, readies from the higher one
            return null;
        }

        problem = SignalProblem.None;
        return new SignalMessage(from, ownId.ToLowerInvariant(), stored.Session!.ToLowerInvariant(), kind.Value, kind == SignalKind.Ready ? string.Empty : stored.Sdp!, created);
    }

    /// <summary>
    /// The SDP has exactly one media section, a data channel's (<c>m=application … DTLS/SCTP …</c>), and a fingerprint
    /// (<c>a=fingerprint:</c> with a hash name and hex pairs); no audio, no video, no second section, no character but
    /// printable ones, tabs and line ends.
    /// </summary>
    public static bool IsDataOnly(string sdp)
    {
        ArgumentNullException.ThrowIfNull(sdp);
        if (!sdp.StartsWith("v=0", StringComparison.Ordinal) || sdp.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
        {
            return false;
        }

        var lines = sdp.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        var media = lines.Where(line => line.StartsWith("m=", StringComparison.Ordinal)).ToList();
        if (media.Count != 1 || !media[0].StartsWith("m=application ", StringComparison.Ordinal) || !media[0].Contains("DTLS/SCTP", StringComparison.Ordinal))
        {
            return false;
        }

        return lines.Any(IsFingerprint);
    }

    private static bool IsFingerprint(string line)
    {
        const string Prefix = "a=fingerprint:";
        if (!line.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // SHA-2 only, each with its own length (review 59 S4): no SHA-1, no short hash.
        var parts = line[Prefix.Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var count = parts.Length != 2 ? 0 : parts[0].ToLowerInvariant() switch
        {
            "sha-256" => 32,
            "sha-384" => 48,
            "sha-512" => 64,
            _ => 0,
        };
        var pairs = count == 0 ? [] : parts[1].Split(':');
        return count > 0 && pairs.Length == count && pairs.All(pair => pair.Length == 2 && pair.All(char.IsAsciiHexDigit));
    }

    private sealed class Stored
    {
        public string? From { get; set; }

        public string? To { get; set; }

        public string? Session { get; set; }

        public string? Kind { get; set; }

        public string? Sdp { get; set; }

        public DateTimeOffset? Created { get; set; }
    }
}
