using DesktopIconGrid.Core.Diagnostics;

namespace DesktopIconGrid.Core.Sync.Direct;

/// <summary>
/// This PC's side of the signalling (0.19.0 plan 44 WP2): the offers it is waiting on, and a look at its own folder. A
/// look deletes what is older than <see cref="SignalMessages.MaxAge"/>, reads at most <see cref="SignalMessages.MaxPerLook"/>
/// of the rest (the newest), deletes each one it read, and returns those that passed the rules: an offer from a PC that
/// offers to this one, or an answer for a session this PC offered and still waits on. Anything else is dropped and logged
/// once. Not thread-safe: one look at a time, on one thread.
/// </summary>
public sealed class SignalDesk(string ownId)
{
    /// <summary>How long an offer waits for its answer; after it the try has failed.</summary>
    public static readonly TimeSpan AnswerWait = TimeSpan.FromMinutes(2);

    private readonly Dictionary<string, SignalMessage> _offered = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SignalStamp> _handled = new(StringComparer.OrdinalIgnoreCase);

    public string OwnId { get; } = ownId.ToLowerInvariant();

    /// <summary>Whether an offer is waiting for its answer (Drive is then looked at every 5 s).</summary>
    public bool IsWaiting => _offered.Count > 0;

    /// <summary>The session of the offer to <paramref name="peer"/> still waiting, if any.</summary>
    public string? Waiting(string peer) => _offered.TryGetValue(peer, out var offer) ? offer.Session : null;

    /// <summary>The offer to <paramref name="peer"/> still waiting, if any.</summary>
    public SignalMessage? WaitingOffer(string peer) => _offered.GetValueOrDefault(peer);

    /// <summary>A new offer to <paramref name="peer"/>, kept as waiting; any earlier one to that PC is no longer waited on.</summary>
    public SignalMessage Offer(string peer, string sdp, DateTimeOffset now)
    {
        var offer = new SignalMessage(OwnId, peer.ToLowerInvariant(), SignalMessages.NewSession(), SignalKind.Offer, sdp, now.ToUniversalTime());
        _offered[offer.To] = offer;
        return offer;
    }

    /// <summary>The answer to <paramref name="offer"/>, in its session.</summary>
    public SignalMessage Answer(SignalMessage offer, string sdp, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(offer);
        return new SignalMessage(OwnId, offer.From, offer.Session, SignalKind.Answer, sdp, now.ToUniversalTime());
    }

    /// <summary>The offer to <paramref name="peer"/> is no longer waited on (the PC went, the switch went off).</summary>
    public void Forget(string peer) => _offered.Remove(peer);

    /// <summary>The offers that waited <see cref="AnswerWait"/> without an answer; they are no longer waited on.</summary>
    public IReadOnlyList<SignalMessage> Expired(DateTimeOffset now)
    {
        var expired = _offered.Values.Where(offer => now - offer.Created >= AnswerWait).ToList();
        foreach (var offer in expired)
        {
            _offered.Remove(offer.To);
        }

        return expired;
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
            if (message is not null && message.Kind == SignalKind.Answer
                && !(_offered.TryGetValue(message.From, out var offer) && string.Equals(offer.Session, message.Session, StringComparison.OrdinalIgnoreCase)))
            {
                message = null;
                problem = SignalProblem.Unexpected;
            }

            if (message is null)
            {
                AppLog.Default.Info("Direct", $"The signal message {stamp.Name} is dropped: {problem}");
                continue;
            }

            if (message.Kind == SignalKind.Answer)
            {
                _offered.Remove(message.From); // answered: the try goes on with the connection
            }

            taken.Add(message);
        }

        // Two offers from one PC (it tried again before this look): only its newest is answered.
        return taken.GroupBy(message => (message.From, message.Kind))
            .Select(same => same.OrderByDescending(message => message.Created).First())
            .OrderBy(message => message.Created).ToList();
    }

    /// <summary>The switch went off: no offer is waited on, and every message in this PC's folder is deleted unread.</summary>
    public async Task ClearAsync(ISignalPlace place, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(place);
        _offered.Clear();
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

    /// <summary>A try begun at <paramref name="startedAt"/> failed; true for the first failure since the last success.</summary>
    public bool Failed(string peer, DateTime startedAt)
    {
        if (!_byPeer.TryGetValue(peer, out var backOff))
        {
            _byPeer[peer] = backOff = new InboxBackOff();
        }

        return backOff.Failed(startedAt);
    }

    /// <summary>A try worked, or the PC's card changed: the next try is due at once.</summary>
    public void Reset(string peer) => _byPeer.Remove(peer);

    /// <summary>The PCs to keep a connection with: those with a card, by name, at most <see cref="MaxPeers"/>.</summary>
    public static IReadOnlyList<NeighborCard> Peers(IEnumerable<NeighborCard> cards, string ownId) =>
        cards.Where(card => !string.Equals(card.Id, ownId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(card => card.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(card => card.Id, StringComparer.Ordinal)
            .Take(MaxPeers).ToList();
}
