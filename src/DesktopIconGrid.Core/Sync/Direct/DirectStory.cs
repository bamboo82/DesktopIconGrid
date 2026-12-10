using System.Globalization;
using DesktopIconGrid.Core.Diagnostics;

namespace DesktopIconGrid.Core.Sync.Direct;

/// <summary>Why a connection to another PC ended or a try did not come online (0.19.0 plan 47 L5).</summary>
public enum DirectEnd
{
    None,

    /// <summary>The other PC closed it.</summary>
    ClosedThere,

    /// <summary>The engine said the connection failed: the network path was lost or never found.</summary>
    NetworkLost,

    /// <summary>Nothing came for <see cref="DirectPeer.SilenceLimit"/>.</summary>
    KeepAliveLost,

    /// <summary>A try did not come online in time once its answer was there.</summary>
    NotOpened,

    /// <summary>The first message on the channel was not the other PC's hello.</summary>
    BadHello,

    /// <summary>The other PC's card went (removed, its sharing off, out of the eight).</summary>
    CardGone,

    /// <summary>This PC's switch went off, or its card's sharing, or the sync place went.</summary>
    SwitchedOff,

    /// <summary>The sync place changed while a try waited.</summary>
    PlaceChanged,

    /// <summary>The program is closing.</summary>
    Closing,

    /// <summary>The other PC sent a new offer: it started over.</summary>
    StartedOver,

    /// <summary>The other PC's answer was refused by the engine.</summary>
    AnswerRefused,

    /// <summary>The offer was not answered in time (L7 says what is known); the try's end needs no line of its own.</summary>
    NoAnswer,

    /// <summary>A new try was asked for by hand (立即重試) while this one waited.</summary>
    ByHand,

    /// <summary>The other PC broke the rules of the file messages.</summary>
    BrokeRules,
}

/// <summary>What is known of the connection to one PC for its row on the Neighbors map (plan 47 W2.3).</summary>
/// <param name="NextTry">When this PC tries it again, when it offers and waits.</param>
/// <param name="WaitsForOffer">This PC answers it and waits for its offer.</param>
/// <param name="LastLine">The last line of why it is offline (L5 or L7), without the PC's name; the next try (L6) is the other two.</param>
public sealed record DirectStatus(DateTimeOffset? NextTry, bool WaitsForOffer, string? LastLine);

/// <summary>
/// The log's story of the direct connection (0.19.0 plan 47 WP1), category <c>Direct</c>: the settings it runs with (L1),
/// each try by its number (L2), how long the sync place took to carry a message (L3), the connection's own steps (L4),
/// why it is offline and for how long it was online (L5), the next try (L6), what is known of an offer not answered
/// (L7), the engine's details at Debug (L8), and nothing again while nothing changes (L9). Every line names the PC as
/// <c>NAME (e48334aa)</c>, its card's name made printable and cut at 40. Nothing of a signal message but its time is
/// written; addresses only of the chosen pair (Info) and as gathered (Debug); never an SDP, a fingerprint or a key.
/// </summary>
/// <remarks>Called on the dispatcher's thread and, for the engine's steps, on its threads: everything is under one lock.</remarks>
public sealed class DirectStory
{
    /// <summary>A message older than this, or from the future, says the clocks differ rather than that the place is slow.</summary>
    public static readonly TimeSpan ClocksDifferAfter = TimeSpan.FromMinutes(10);

    /// <summary>A message that took longer than this says the sync place is slow.</summary>
    public static readonly TimeSpan SlowAfter = TimeSpan.FromSeconds(30);

    /// <summary>The longest name written; longer ones are cut.</summary>
    public const int MaxNameLength = 40;

    private readonly object _lock = new();
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<string, string?> _nameOf;
    private readonly AppLog _log;
    private readonly Dictionary<string, Peer> _peers = new(StringComparer.OrdinalIgnoreCase);
    private string? _settingsSaid;

    public DirectStory(Func<DateTimeOffset> clock, Func<string, string?> nameOf, AppLog? log = null)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _nameOf = nameOf ?? throw new ArgumentNullException(nameof(nameOf));
        _log = log ?? AppLog.Default;
    }

    /// <summary>The PC as every line names it: <c>NAME (e48334aa)</c>, or the id's start alone without a name.</summary>
    public string Who(string id)
    {
        var name = PrintableName(_nameOf(id));
        return name.Length == 0 ? Short(id) : $"{name} ({Short(id)})";
    }

    /// <summary>
    /// Another PC's name as the log holds it: no control or invisible characters, one line, at most
    /// <see cref="MaxNameLength"/> characters (Chinese names stay: they are what the owner calls the PC).
    /// </summary>
    public static string PrintableName(string? name) => Printable(name, MaxNameLength);

    /// <summary>
    /// Text as the log holds it by <see cref="PrintableName"/>'s rule, at most <paramref name="max"/> characters: a file's
    /// or folder's name or path (0.20.0 review 70 E3).
    /// </summary>
    public static string Printable(string? text, int max)
    {
        var kept = new string((text ?? string.Empty)
            .Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) is not (UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned))
            .ToArray()).Trim();
        return kept.Length <= max ? kept : kept[..max];
    }

    public static string Short(string id) => id[..Math.Min(8, id.Length)];

    // ----- L1 ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The settings the connection runs with (L1): written when the switch goes on, at start with it on, when the sync
    /// place, the STUN server or the PCs change, and once when it is off (with <paramref name="offBecause"/>).
    /// </summary>
    public void Settings(string? offBecause, string? place, string? stun, string ownId, IEnumerable<string> peers)
    {
        var known = peers.OrderBy(id => id, StringComparer.Ordinal).ToList();
        var key = offBecause is not null ? "off:" + offBecause : $"on:{place}|{stun}|{ownId}|{string.Join(',', known)}";
        lock (_lock)
        {
            if (key == _settingsSaid)
            {
                return; // L9: said once
            }

            _settingsSaid = key;
        }

        if (offBecause is not null)
        {
            _log.Info("Direct", $"The direct connection is off: {offBecause}");
            return;
        }

        _log.Info("Direct", $"The direct connection is on: this PC ({Short(ownId)}) is reached through {place}; STUN server: {(string.IsNullOrEmpty(stun) ? "none (only PCs on the same network connect)" : stun)}");
        if (known.Count == 0)
        {
            _log.Info("Direct", "No other PC has a card in the sync place yet: nothing to connect to");
        }

        foreach (var id in known)
        {
            _log.Info("Direct", SignalMessages.Offers(ownId, id)
                ? $"{Who(id)}: this PC offers (its id is lower)"
                : $"{Who(id)}: this PC waits for its offer (its id is higher)");
        }
    }

    // ----- L2 and L4 --------------------------------------------------------------------------------------------

    /// <summary>
    /// A try with <paramref name="id"/> begins (L2): an offer is being made here, or its offer is being answered. Its
    /// number, counted from 1 since the program started, and its start, from which L4's seconds count. The engine's steps
    /// on <paramref name="link"/> are written as they come.
    /// </summary>
    public int Begin(string id, IPeerLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        int number;
        lock (_lock)
        {
            var peer = PeerOf(id);
            peer.Tries++;
            peer.TryStarted = _clock();
            peer.Connected = null;
            peer.NextTry = null; // under way: neither waiting for its time nor for its offer
            peer.WaitsForOffer = false;
            number = peer.Tries;
        }

        link.StepTaken += (_, step) => Stepped(id, number, step);
        return number;
    }

    /// <summary>The offer of try <paramref name="number"/> is in the sync place (L2).</summary>
    public void Offered(string id, int number, string session, bool byHand = false) =>
        _log.Info("Direct", $"{Who(id)}: try {number}: offer written to the sync place (session {Short(session)}){(byHand ? ", asked for by hand" : string.Empty)}");

    /// <summary>The answer of try <paramref name="number"/> is in the sync place (L2).</summary>
    public void Answered(string id, int number, string session) =>
        _log.Info("Direct", $"{Who(id)}: try {number}: its offer answered through the sync place (session {Short(session)})");

    /// <summary>No offer could be made, or no answer written (L2): the try ends at once.</summary>
    public void TryFailed(string id, int number, string what) =>
        _log.Info("Direct", $"{Who(id)}: try {number}: {what}");

    /// <summary>The channel of the try under way opened (L4).</summary>
    public void ChannelOpen(string id) => WithTry(id, (number, after) => $"try {number}: the channel is open after {Seconds(after)}");

    private void Stepped(string id, int number, PeerLinkStep step)
    {
        TimeSpan after;
        lock (_lock)
        {
            var peer = PeerOf(id);
            if (peer.Tries != number)
            {
                return; // a later try is under way: an old link's last words are not its
            }

            after = _clock() - peer.TryStarted;
            if (step.Kind == PeerLinkStepKind.Connected)
            {
                peer.Connected = Way(step);
            }
        }

        var who = Who(id);
        switch (step.Kind)
        {
            case PeerLinkStepKind.Gathering:
                _log.Info("Direct", $"{who}: try {number}: gathering this PC's addresses");
                break;
            case PeerLinkStepKind.Gathered:
                _log.Info("Direct", $"{who}: try {number}: addresses gathered after {Seconds(after)}: {step.OnThisNetwork} on this network, {step.FromStun} from the STUN server, {step.Relayed} relayed");
                break;
            case PeerLinkStepKind.StunNoAnswer:
                _log.Info("Direct", $"{who}: try {number}: the STUN server did not answer: across the internet will not work, the same network still can");
                break;
            case PeerLinkStepKind.Checking:
                _log.Info("Direct", $"{who}: try {number}: trying the address pairs after {Seconds(after)}");
                break;
            case PeerLinkStepKind.Connected:
                _log.Info("Direct", $"{who}: try {number}: connected after {Seconds(after)}, {Way(step)}");
                break;
            case PeerLinkStepKind.Failed:
                _log.Info("Direct", $"{who}: try {number}: the connection failed after {Seconds(after)} (network path lost)");
                break;
            case PeerLinkStepKind.ClosedThere:
                _log.Info("Direct", $"{who}: try {number}: the other PC closed the connection after {Seconds(after)}");
                break;
            case PeerLinkStepKind.Address:
                _log.Debug("Direct", $"{who}: try {number}: address gathered: {step.Text} {step.Local}");
                break;
            case PeerLinkStepKind.State:
                _log.Debug("Direct", $"{who}: try {number}: {step.Text}");
                break;
        }
    }

    /// <summary>Which way a connection went, in L4's words, with its chosen pair.</summary>
    public static string Way(PeerLinkStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        var pair = step.Local is null || step.Remote is null ? string.Empty : $"{step.Local} ↔ {step.Remote}";
        return step.SameNetwork
            ? $"on the same network{(pair.Length > 0 ? $" ({pair})" : string.Empty)}"
            : $"across the internet (through the STUN server's addresses{(pair.Length > 0 ? $": {pair}" : string.Empty)})";
    }

    /// <summary>How the connection to <paramref name="id"/> went, when it connected (for the check's step 5).</summary>
    public string? ConnectedWay(string id)
    {
        lock (_lock)
        {
            return _peers.TryGetValue(id, out var peer) ? peer.Connected : null;
        }
    }

    // ----- L3 ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// A message from <paramref name="id"/> was read (L3): how long the sync place took to carry it, from the time it says
    /// it was written. A time in the future or over 10 minutes old says the clocks differ instead.
    /// </summary>
    public void Arrived(string id, SignalKind kind, DateTimeOffset created)
    {
        var took = _clock() - created;
        var what = kind switch
        {
            SignalKind.Offer => "offer",
            SignalKind.Answer => "answer",
            _ => "word that it is here",
        };
        if (took < TimeSpan.Zero || took > ClocksDifferAfter)
        {
            _log.Info("Direct", $"{Who(id)}: its {what} arrived; the clocks of the two PCs differ by about {Math.Abs((long)Math.Round(took.TotalSeconds))} s");
            return;
        }

        _log.Info("Direct", $"{Who(id)}: its {what} arrived {Seconds(took)} after it was written there{(took > SlowAfter ? ": the sync place is slow, the connection waits on it" : string.Empty)}");
    }

    // ----- L5 ---------------------------------------------------------------------------------------------------

    /// <summary>The connection to <paramref name="id"/> is online: its hello passed (L4's last step).</summary>
    public void Online(string id)
    {
        TimeSpan after;
        int number;
        lock (_lock)
        {
            var peer = PeerOf(id);
            var now = _clock();
            after = now - peer.TryStarted;
            number = peer.Tries;
            peer.OnlineSince = now;
            peer.NextTry = null;
            peer.WaitsForOffer = false;
            peer.LastLine = null;
            peer.Said = null;
        }

        _log.Info("Direct", $"{Who(id)} is online: try {number}, its hello came after {Seconds(after)}");
    }

    /// <summary>How long <paramref name="id"/> has been online, while it is.</summary>
    public TimeSpan? OnlineFor(string id)
    {
        lock (_lock)
        {
            return _peers.TryGetValue(id, out var peer) && peer.OnlineSince is { } since ? _clock() - since : null;
        }
    }

    /// <summary>The connection to <paramref name="id"/>, which was online, ended (L5): why, and how long it was online.</summary>
    public void Offline(string id, DirectEnd why)
    {
        TimeSpan? online;
        lock (_lock)
        {
            var peer = PeerOf(id);
            online = peer.OnlineSince is { } since ? _clock() - since : null;
            peer.OnlineSince = null;
            peer.Connected = null;
        }

        var line = $"is offline{(online is { } span ? $" after {Span(span)}" : string.Empty)}: {Words(why)}";
        Remember(id, line);
        _log.Info("Direct", $"{Who(id)} {line}");
    }

    /// <summary>A try that never came online ended (L5): why.</summary>
    public void TryEnded(string id, DirectEnd why)
    {
        int number;
        lock (_lock)
        {
            number = PeerOf(id).Tries;
        }

        var line = $"try {number} ended: {Words(why)}";
        Remember(id, line);
        _log.Info("Direct", $"{Who(id)}: {line}");
    }

    /// <summary>L5's words for <paramref name="why"/>.</summary>
    public static string Words(DirectEnd why) => why switch
    {
        DirectEnd.ClosedThere => "the other PC closed it",
        DirectEnd.NetworkLost => "the connection failed (network path lost)",
        DirectEnd.KeepAliveLost => $"no keep-alive answer for {(int)DirectPeer.SilenceLimit.TotalSeconds} s",
        DirectEnd.NotOpened => "it did not come online in time after its answer",
        DirectEnd.BadHello => "its first message was not its hello",
        DirectEnd.CardGone => "its card is gone",
        DirectEnd.SwitchedOff => "the switch was turned off",
        DirectEnd.PlaceChanged => "the sync place changed",
        DirectEnd.Closing => "the program is closing",
        DirectEnd.StartedOver => "it started over with a new offer",
        DirectEnd.AnswerRefused => "its answer was refused",
        DirectEnd.NoAnswer => "no answer came",
        DirectEnd.ByHand => "a new try was asked for by hand",
        DirectEnd.BrokeRules => "it broke the rules of the file messages",
        _ => "the connection closed",
    };

    // ----- L6 ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// This PC tries <paramref name="id"/> again at <paramref name="due"/> (L6), after its <paramref name="wait"/>th wait
    /// (0: at once). Written once while it stays the same (L9).
    /// </summary>
    public void NextTry(string id, DateTimeOffset due, int wait)
    {
        var now = _clock();
        var line = due <= now || wait == 0
            ? "next try now"
            : $"next try at {Clock(due)} (in {Span(due - now)}; {Ordinal(wait)} wait)";
        lock (_lock)
        {
            var peer = PeerOf(id);
            peer.NextTry = due <= now ? now : due;
            peer.WaitsForOffer = false;
            if (!Say(peer, $"next:{due:O}|{wait}")) // the same try again: its "in …" moves on, it is not new
            {
                return;
            }
        }

        _log.Info("Direct", $"{Who(id)}: {line}");
    }

    /// <summary>This PC answers <paramref name="id"/> and waits for its offer (L6); written once while it stays so.</summary>
    public void WaitsForOffer(string id)
    {
        lock (_lock)
        {
            var peer = PeerOf(id);
            peer.NextTry = null;
            peer.WaitsForOffer = true;
            if (!Say(peer, "waits"))
            {
                return;
            }
        }

        _log.Info("Direct", $"{Who(id)}: waits for its offer");
    }

    /// <summary>A word from <paramref name="id"/> that it is here was honoured: it is tried now (L6).</summary>
    public void TriedNow(string id)
    {
        lock (_lock)
        {
            var peer = PeerOf(id);
            peer.NextTry = _clock();
            peer.Said = null;
        }

        _log.Info("Direct", $"{Who(id)}: tried now, it said it is here");
    }

    /// <summary>A word from <paramref name="id"/> that it is here was dropped, and which of its three reasons applied (L6).</summary>
    public void ReadyDropped(string id, string why) =>
        _log.Info("Direct", $"{Who(id)}: its word that it is here is dropped: {why}");

    /// <summary>This PC told <paramref name="id"/>, which offers to it, that it is here.</summary>
    public void ToldHere(string id, bool byHand = false) =>
        _log.Info("Direct", $"{Who(id)}: told it that this PC is here{(byHand ? ", asked for by hand" : string.Empty)}");

    // ----- L7 ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The offer of the try under way was not answered in <paramref name="waited"/> (L7), with what is known: whether the
    /// offer is still in the other PC's signal folder (<see langword="null"/>: it could not be told).
    /// </summary>
    public void NoAnswer(string id, TimeSpan waited, bool? offerStillThere)
    {
        int number;
        lock (_lock)
        {
            number = PeerOf(id).Tries;
        }

        var known = offerStillThere switch
        {
            true => "the offer was not taken: the other PC is not running, its switch is off, or the sync place has not carried it yet",
            false => "the offer was taken but no answer came back",
            null => "whether the offer was taken could not be told",
        };
        var line = $"try {number}: did not answer within {Span(waited)}: {known}";
        Remember(id, line);
        _log.Info("Direct", $"{Who(id)}: {line}");
    }

    // ----- L8 ---------------------------------------------------------------------------------------------------

    /// <summary>Nothing has come from <paramref name="id"/> for <paramref name="silent"/> (L8, Debug).</summary>
    public void KeepAliveMissed(string id, TimeSpan silent) =>
        _log.Debug("Direct", $"{Who(id)}: nothing came for {Span(silent)} (keep-alive missed)");

    // ----- W2.3 -------------------------------------------------------------------------------------------------

    /// <summary>What the map's row says on hovering its offline word (W2.3).</summary>
    public DirectStatus StatusOf(string id)
    {
        lock (_lock)
        {
            return _peers.TryGetValue(id, out var peer)
                ? new DirectStatus(peer.NextTry, peer.WaitsForOffer, peer.LastLine)
                : new DirectStatus(null, false, null);
        }
    }

    // ----- words ------------------------------------------------------------------------------------------------

    /// <summary>Seconds with a tenth under a minute ("2.1 s"), else as <see cref="Span"/>.</summary>
    public static string Seconds(TimeSpan span) => span < TimeSpan.FromMinutes(1)
        ? $"{Math.Max(0, span.TotalSeconds).ToString("0.0", CultureInfo.InvariantCulture)} s"
        : Span(span);

    /// <summary>A length of time in whole units: "40 s", "2 min 28 s", "1 h 5 min", "2 days".</summary>
    public static string Span(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        if (span < TimeSpan.FromMinutes(1))
        {
            return $"{(int)Math.Round(span.TotalSeconds)} s";
        }

        if (span < TimeSpan.FromHours(1))
        {
            return span.Seconds == 0 ? $"{(int)span.TotalMinutes} min" : $"{(int)span.TotalMinutes} min {span.Seconds} s";
        }

        if (span < TimeSpan.FromDays(1))
        {
            return span.Minutes == 0 ? $"{(int)span.TotalHours} h" : $"{(int)span.TotalHours} h {span.Minutes} min";
        }

        var days = (int)span.TotalDays;
        return days == 1 ? "1 day" : $"{days} days";
    }

    /// <summary>A time of day on this PC's clock, with seconds.</summary>
    public static string Clock(DateTimeOffset time) => time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>1st, 2nd, 3rd, 4th, … 11th, 12th, 13th, 21st.</summary>
    public static string Ordinal(int n) => (n % 100) is 11 or 12 or 13
        ? $"{n}th"
        : (n % 10) switch { 1 => $"{n}st", 2 => $"{n}nd", 3 => $"{n}rd", _ => $"{n}th" };

    private void WithTry(string id, Func<int, TimeSpan, string> line)
    {
        int number;
        TimeSpan after;
        lock (_lock)
        {
            var peer = PeerOf(id);
            number = peer.Tries;
            after = _clock() - peer.TryStarted;
        }

        _log.Info("Direct", $"{Who(id)}: {line(number, after)}");
    }

    private void Remember(string id, string line)
    {
        lock (_lock)
        {
            var peer = PeerOf(id);
            peer.LastLine = line;
            peer.Said = null; // an end: the next try's line is new again
        }
    }

    /// <summary>True when <paramref name="key"/> is not what was said last for this PC (L9).</summary>
    private static bool Say(Peer peer, string key)
    {
        if (key == peer.Said)
        {
            return false;
        }

        peer.Said = key;
        return true;
    }

    private Peer PeerOf(string id)
    {
        if (!_peers.TryGetValue(id, out var peer))
        {
            _peers[id] = peer = new Peer();
        }

        return peer;
    }

    private sealed class Peer
    {
        public int Tries { get; set; }

        public DateTimeOffset TryStarted { get; set; }

        public DateTimeOffset? OnlineSince { get; set; }

        public string? Connected { get; set; }

        public DateTimeOffset? NextTry { get; set; }

        public bool WaitsForOffer { get; set; }

        public string? LastLine { get; set; }

        public string? Said { get; set; }
    }
}
