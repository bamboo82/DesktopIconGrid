using DesktopIconGrid.Core.Diagnostics;

namespace DesktopIconGrid.Core.Sync.Direct;

/// <summary>
/// This PC's side of the signalling (0.19.0 plan 44 WP2): the offers it is waiting on, the readies it wrote, and a look at
/// its own folder. A look deletes what is older than <see cref="SignalMessages.MaxAge"/>, reads at most
/// <see cref="SignalMessages.MaxPerLook"/> of the rest (the newest), deletes each one it read, and returns those that
/// passed the rules: an offer or a ready from a PC that may send it, or an answer for a session this PC offered and still
/// waits on; never a session taken before (review 59 S1). Anything else is dropped and logged once.
/// </summary>
/// <remarks>
/// One look at a time. The offers waited on and the sessions taken are under a lock: the dispatcher asks
/// <see cref="IsWaiting"/> and calls <see cref="Forget"/> while a look or an offer runs on a worker (review 59 S6).
/// </remarks>
public sealed class SignalDesk(string ownId, TimeSpan? answerWait = null)
{
    /// <summary>How long an offer waits for its answer; after it the try has failed.</summary>
    public static readonly TimeSpan AnswerWait = TimeSpan.FromMinutes(2);

    private readonly TimeSpan _answerWait = answerWait ?? AnswerWait;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, SignalMessage> _offered = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SignalMessage> _readies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _taken = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SignalStamp> _handled = new(StringComparer.OrdinalIgnoreCase);

    public string OwnId { get; } = ownId.ToLowerInvariant();

    /// <summary>Whether an offer is waiting for its answer (Drive is then looked at every 5 s).</summary>
    public bool IsWaiting
    {
        get
        {
            lock (_lock)
            {
                return _offered.Count > 0;
            }
        }
    }

    /// <summary>The session of the offer to <paramref name="peer"/> still waiting, if any.</summary>
    public string? Waiting(string peer) => WaitingOffer(peer)?.Session;

    /// <summary>The offer to <paramref name="peer"/> still waiting, if any.</summary>
    public SignalMessage? WaitingOffer(string peer)
    {
        lock (_lock)
        {
            return _offered.GetValueOrDefault(peer);
        }
    }

    /// <summary>A new offer to <paramref name="peer"/>, kept as waiting; any earlier one to that PC is no longer waited on.</summary>
    public SignalMessage Offer(string peer, string sdp, DateTimeOffset now)
    {
        var offer = new SignalMessage(OwnId, peer.ToLowerInvariant(), SignalMessages.NewSession(), SignalKind.Offer, sdp, now.ToUniversalTime());
        lock (_lock)
        {
            _offered[offer.To] = offer;
        }

        return offer;
    }

    /// <summary>The answer to <paramref name="offer"/>, in its session.</summary>
    public SignalMessage Answer(SignalMessage offer, string sdp, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(offer);
        return new SignalMessage(OwnId, offer.From, offer.Session, SignalKind.Answer, sdp, now.ToUniversalTime());
    }

    /// <summary>
    /// A new ready to <paramref name="peer"/> (the PC that offers to this one), and the one written before to that PC,
    /// which the caller takes back before writing this one, so at most one waits there (review 59).
    /// </summary>
    public (SignalMessage Ready, SignalMessage? Before) Ready(string peer, DateTimeOffset now)
    {
        var ready = new SignalMessage(OwnId, peer.ToLowerInvariant(), SignalMessages.NewSession(), SignalKind.Ready, string.Empty, now.ToUniversalTime());
        lock (_lock)
        {
            _readies.Remove(ready.To, out var before);
            _readies[ready.To] = ready;
            return (ready, before);
        }
    }

    /// <summary>The readies written and not taken back: the switch went off, so they are taken back now.</summary>
    public IReadOnlyList<SignalMessage> TakeReadies()
    {
        lock (_lock)
        {
            var readies = _readies.Values.ToList();
            _readies.Clear();
            return readies;
        }
    }

    /// <summary>The offer to <paramref name="peer"/> is no longer waited on (the PC went, the switch went off).</summary>
    public void Forget(string peer)
    {
        lock (_lock)
        {
            _offered.Remove(peer);
        }
    }

    /// <summary>The offers that waited <see cref="AnswerWait"/> without an answer; they are no longer waited on.</summary>
    public IReadOnlyList<SignalMessage> Expired(DateTimeOffset now)
    {
        lock (_lock)
        {
            var expired = _offered.Values.Where(offer => now - offer.Created >= _answerWait).ToList();
            foreach (var offer in expired)
            {
                _offered.Remove(offer.To);
            }

            return expired;
        }
    }

    /// <summary>One look at this PC's folder at <paramref name="place"/>; what passed, oldest first.</summary>
    public async Task<IReadOnlyList<SignalMessage>> LookAsync(ISignalPlace place, Func<string, bool> hasCard, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(place);
        var listed = await place.ListAsync(OwnId, cancellationToken).ConfigureAwait(false);
        foreach (var gone in _handled.Keys.Except(listed.Select(stamp => stamp.Name), StringComparer.OrdinalIgnoreCase).ToList())
        {
            _handled.Remove(gone);
        }

        var waiting = new List<SignalStamp>();
        foreach (var stamp in listed)
        {
            if (stamp.Modified is { } modified && now - modified > SignalMessages.MaxAge)
            {
                await DeleteAsync(place, stamp, cancellationToken).ConfigureAwait(false); // left by a try that ended long ago
            }
            else if (!(_handled.TryGetValue(stamp.Name, out var seen) && seen.Size == stamp.Size && seen.Modified == stamp.Modified))
            {
                waiting.Add(stamp);
            }
        }

        var taken = new List<SignalMessage>();
        foreach (var stamp in waiting.OrderByDescending(stamp => stamp.Modified ?? DateTimeOffset.MinValue).Take(SignalMessages.MaxPerLook))
        {
            byte[] bytes;
            try
            {
                bytes = stamp.Size > SignalMessages.MaxBytes ? new byte[SignalMessages.MaxBytes + 1] : await place.ReadAsync(stamp, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue; // being written: read at the next look
            }

            _handled[stamp.Name] = stamp;
            await DeleteAsync(place, stamp, cancellationToken).ConfigureAwait(false);
            var message = SignalMessages.Read(stamp.Name, bytes, OwnId, hasCard, now, out var problem);
            if (message is not null && !Take(message, now))
            {
                message = null;
                problem = SignalProblem.Unexpected;
            }

            if (message is null)
            {
                AppLog.Default.Info("Direct", $"The signal message {stamp.Name} is dropped: {problem}");
                continue;
            }

            taken.Add(message);
        }

        // Two offers from one PC (it tried again before this look): only its newest is answered.
        return taken.GroupBy(message => (message.From, message.Kind))
            .Select(same => same.OrderByDescending(message => message.Created).First())
            .OrderBy(message => message.Created).ToList();
    }

    /// <summary>
    /// Whether <paramref name="message"/>, which passed the file's rules, is taken: an answer only for the session waited
    /// on; nothing in a session taken before. A session is remembered while a message of it could still pass
    /// (<see cref="SignalMessages.MaxAge"/> after the later of its <c>created</c> and now), so the same file put back
    /// changes nothing (review 59 S1).
    /// </summary>
    private bool Take(SignalMessage message, DateTimeOffset now)
    {
        lock (_lock)
        {
            foreach (var old in _taken.Where(pair => pair.Value < now).Select(pair => pair.Key).ToList())
            {
                _taken.Remove(old);
            }

            var key = message.From + "-" + message.Session;
            if (_taken.ContainsKey(key))
            {
                return false;
            }

            if (message.Kind == SignalKind.Answer)
            {
                if (!(_offered.TryGetValue(message.From, out var offer) && string.Equals(offer.Session, message.Session, StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }

                _offered.Remove(message.From); // answered: the try goes on with the connection
            }

            _taken[key] = (message.Created > now ? message.Created : now) + SignalMessages.MaxAge;
            return true;
        }
    }

    /// <summary>The switch went off: no offer is waited on, and every message in this PC's folder is deleted unread.</summary>
    public async Task ClearAsync(ISignalPlace place, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(place);
        lock (_lock)
        {
            _offered.Clear();
        }

        foreach (var stamp in await place.ListAsync(OwnId, cancellationToken).ConfigureAwait(false))
        {
            await DeleteAsync(place, stamp, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task DeleteAsync(ISignalPlace place, SignalStamp stamp, CancellationToken cancellationToken)
    {
        try
        {
            await place.DeleteAsync(stamp, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Debug("Direct", $"The signal message {stamp.Name} could not be deleted yet: {ex.Message}");
        }
    }
}

/// <summary>
/// When to try each PC again after a try failed (0.19.0 plan 44 WP2): 1, 2, 5, then every 15 minutes for that PC, the
/// inbox's own waits (<see cref="InboxBackOff"/>). A try that worked, or a PC whose card changed, starts over.
/// </summary>
public sealed class DirectBackOff
{
    /// <summary>At most this many PCs are connected to, the first by name.</summary>
    public const int MaxPeers = 8;

    private readonly Dictionary<string, InboxBackOff> _byPeer = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="peer"/> may be tried at <paramref name="now"/>.</summary>
    public bool IsDue(string peer, DateTime now) => !_byPeer.TryGetValue(peer, out var backOff) || backOff.IsDue(now);

    /// <summary>
    /// A try failed at <paramref name="failedAt"/>, from which the wait counts (review 60 T2: a try that waited two minutes
    /// for its answer would otherwise have its first waits over when they begin); true for the first failure since the
    /// last success.
    /// </summary>
    public bool Failed(string peer, DateTime failedAt)
    {
        if (!_byPeer.TryGetValue(peer, out var backOff))
        {
            _byPeer[peer] = backOff = new InboxBackOff();
        }

        return backOff.Failed(failedAt);
    }

    /// <summary>A try worked, or the PC's card changed: the next try is due at once.</summary>
    public void Reset(string peer) => _byPeer.Remove(peer);

    /// <summary>
    /// When <paramref name="peer"/> is tried next and after how many waits (plan 47 L6); none while nothing failed since
    /// the last success.
    /// </summary>
    public (DateTime Due, int Waits)? Next(string peer) =>
        _byPeer.TryGetValue(peer, out var backOff) && backOff.Failures > 0 ? (backOff.Due, backOff.Failures) : null;

    /// <summary>When a ready from <paramref name="peer"/> will be honoured again (plan 47 W3.1); none when it would be now.</summary>
    public DateTime? ReadyAgainAt(string peer, DateTime now) =>
        _readyAt.TryGetValue(peer, out var at) && now - at < ReadyEvery && at <= now ? at + ReadyEvery : null;

    /// <summary>How often a ready from one PC is honoured; the rest are read and dropped.</summary>
    public static readonly TimeSpan ReadyEvery = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, DateTime> _readyAt = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A ready from <paramref name="peer"/>, which answers this PC, came while there is no connection and no waiting offer
    /// to it: its back-off starts over, so the next step offers, unless a ready from it was honoured within
    /// <see cref="ReadyEvery"/> (review 59). True when honoured.
    /// </summary>
    public bool Ready(string peer, DateTime now)
    {
        foreach (var old in _readyAt.Where(pair => now - pair.Value >= ReadyEvery || pair.Value > now).Select(pair => pair.Key).ToList())
        {
            _readyAt.Remove(old);
        }

        if (_readyAt.ContainsKey(peer))
        {
            return false;
        }

        _readyAt[peer] = now;
        Reset(peer);
        return true;
    }

    /// <summary>The PCs to keep a connection with: those with a card, by name, at most <see cref="MaxPeers"/>.</summary>
    public static IReadOnlyList<NeighborCard> Peers(IEnumerable<NeighborCard> cards, string ownId) =>
        cards.Where(card => !string.Equals(card.Id, ownId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(card => card.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(card => card.Id, StringComparer.Ordinal)
            .Take(MaxPeers).ToList();
}

/// <summary>
/// When the answering PC writes a ready to a PC that offers to it (review 59, review 60 T1): at once at its start, when
/// its switch goes on, when that PC's card comes or changes, and after an address change (each starts that PC's count
/// over); after a connection it answered closed without having been online, only when that PC's own back-off is due
/// (1, 2, 5, then 15 minutes from the failure), so two PCs that cannot reach each other do not try every minute. A
/// connection that came online starts the count over too.
/// </summary>
public sealed class DirectReadies
{
    private readonly HashSet<string> _now = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _afterFailure = new(StringComparer.OrdinalIgnoreCase);
    private readonly DirectBackOff _backOff = new();

    /// <summary>A ready to <paramref name="peer"/> at the next step; its count starts over.</summary>
    public void Now(string peer)
    {
        _backOff.Reset(peer);
        _afterFailure.Remove(peer);
        _now.Add(peer);
    }

    /// <summary>The connection with <paramref name="peer"/> came online: its count starts over.</summary>
    public void Online(string peer)
    {
        _backOff.Reset(peer);
        _afterFailure.Remove(peer);
    }

    /// <summary>A connection this PC answered closed at <paramref name="now"/> without having been online.</summary>
    public void Failed(string peer, DateTime now)
    {
        _backOff.Failed(peer, now);
        _afterFailure.Add(peer);
    }

    /// <summary>
    /// The PCs to write a ready to now, of those <paramref name="may"/> allows (a PC that offers to this one, with no
    /// connection or try here). What is due and not allowed is dropped: a try under way ends in its own way.
    /// </summary>
    public IReadOnlyList<string> Take(Func<string, bool> may, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(may);
        var due = _now.Concat(_afterFailure.Where(peer => _backOff.IsDue(peer, now))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _now.Clear();
        foreach (var peer in due)
        {
            _afterFailure.Remove(peer);
        }

        return due.Where(may).ToList();
    }

    /// <summary>The switch went off: nothing waits.</summary>
    public void Clear()
    {
        _now.Clear();
        _afterFailure.Clear();
    }
}
