using System.Net.NetworkInformation;
using System.Reflection;
using System.Windows.Threading;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Services;

/// <summary>
/// The direct connection between the owner's PCs (0.19.0 plan 44 WP3): while this PC's switch is on (and its card is
/// shared), one connection with each other PC that has a card, at most eight by name. The PC whose id sorts lower offers
/// through the sync place; the other answers. A connection is <em>online</em> once its channel opened and each side's
/// hello passed (<see cref="DirectPeer"/>). Everything that touches the sync place or the engine's gathering runs on a
/// worker; the state (<see cref="IsOnline"/>, the tries) lives on the dispatcher's thread.
/// </summary>
/// <remarks>
/// A try: at start, when a card appears or changes, when the switch goes on, 5 s after the network's addresses change,
/// and after a connection closed; a failed try waits 1, 2, 5, then 15 minutes for that PC. The own signal folder is
/// looked at once a minute, 2 s after a sync folder says it changed, and every 5 s while an offer waits (two minutes).
/// The PC that answers writes a ready (review 59) at the same moments, and when a connection it answered closed without
/// having been online: the PC that offers then tries at once, at most once a minute for it.
/// </remarks>
public sealed class DirectService : IDisposable
{
    /// <summary>How long the folder's change notices are gathered before one look.</summary>
    internal static TimeSpan FolderQuiet { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>How long after the last address change a try is made.</summary>
    internal static TimeSpan AddressQuiet { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How often the connections' keep-alives and deadlines are looked at, and the folder while an offer waits.</summary>
    internal static TimeSpan TickEvery { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a connection may take to come online once its answer is there.</summary>
    internal static TimeSpan OpenWait { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The time the tries, the back-off and the messages go by; moved on in tests.</summary>
    internal static Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>How long an offer waits for its answer (<see cref="SignalDesk.AnswerWait"/>); shorter in tests.</summary>
    internal static TimeSpan AnswerWait { get; set; } = SignalDesk.AnswerWait;

    private readonly SyncService _sync;
    private readonly INeighbors _neighbors;
    private readonly Dispatcher _dispatcher;
    private readonly Func<PeerLinkOptions, IPeerLink> _makeLink;
    private readonly DispatcherTimer _minute;
    private readonly DispatcherTimer _tick;
    private readonly DispatcherTimer _folderSettle;
    private readonly DispatcherTimer _addressesSettle;
    private readonly DirectBackOff _backOff = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset?> _cardsSeen = new(StringComparer.OrdinalIgnoreCase);
    private readonly DirectReadies _readies = new();
    private DateTime _readyDropLogged;
    private readonly FolderWatch _watch;
    private SignalDesk? _desk;
    private DriveSignals? _drive;
    private string? _driveFor;
    private bool _wasOn;
    private bool _shownOn;
    private bool _busy;
    private bool _again;
    private bool _lookFailed;
    private bool _started;
    private bool _disposed;

    public DirectService(SyncService sync, INeighbors neighbors, Dispatcher dispatcher, Func<PeerLinkOptions, IPeerLink>? makeLink = null)
    {
        _sync = sync;
        _neighbors = neighbors;
        _dispatcher = dispatcher;
        _makeLink = makeLink ?? (options => new PeerLink(options));
        _minute = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => Step(), dispatcher);
        _minute.Stop();
        _tick = new DispatcherTimer(TickEvery, DispatcherPriority.Background, (_, _) => Tick(), dispatcher);
        _tick.Stop();
        _folderSettle = new DispatcherTimer(FolderQuiet, DispatcherPriority.Background, (timer, _) => Settled((DispatcherTimer)timer!), dispatcher);
        _folderSettle.Stop();
        _addressesSettle = new DispatcherTimer(AddressQuiet, DispatcherPriority.Background, (timer, _) => Settled((DispatcherTimer)timer!), dispatcher);
        _addressesSettle.Stop();
        _watch = new FolderWatch("Direct", () => _dispatcher.InvokeAsync(() => Restart(_folderSettle), DispatcherPriority.Background));
    }

    /// <summary>A PC came online or went offline; raised on the dispatcher's thread.</summary>
    public event EventHandler? OnlineChanged;

    /// <summary>The owner's switch on this PC, in <c>sync.json</c> (WP5 shows it).</summary>
    public bool Setting
    {
        get => _sync.Settings.DirectConnect;
        set
        {
            if (_sync.Settings.DirectConnect != value)
            {
                _sync.Settings.DirectConnect = value;
                _sync.SaveSettings();
                AppLog.Default.Info("Direct", value ? "The direct connection to the other PCs is on" : "The direct connection to the other PCs is off: the connections close");
                Nudge();
            }
        }
    }

    /// <summary>
    /// What Settings' Save keeps (WP5): the switch and the STUN server (<see langword="null"/> the default, empty none), in
    /// <c>sync.json</c>; then a step. A new STUN server is asked at the next try; connections made stay.
    /// </summary>
    public void Apply(bool on, string? stunServer)
    {
        if (!string.Equals(_sync.Settings.StunServer, stunServer, StringComparison.Ordinal))
        {
            _sync.Settings.StunServer = stunServer;
            _sync.SaveSettings();
            AppLog.Default.Info("Direct", stunServer is null ? "The direct connection asks the default STUN server" : stunServer.Length == 0 ? "The direct connection asks no STUN server: only PCs on the same network connect" : "The direct connection asks another STUN server");
        }

        Setting = on;
        Nudge();
    }

    /// <summary>Whether the connection works now: the switch and the card's share on, and a sync place set up.</summary>
    public bool IsOn => _sync.Settings.DirectConnect && _sync.Settings.ShareNeighbors && Place() is not null;

    /// <summary>The PC <paramref name="id"/>'s connection is open and its hello passed.</summary>
    public bool IsOnline(string? id) => id is not null && _entries.TryGetValue(id, out var entry) && entry.Peer.IsOnline;

    /// <summary>The online connection to <paramref name="id"/>, for sending (WP4); <see langword="null"/> when not online.</summary>
    public DirectPeer? Online(string? id) => id is not null && _entries.TryGetValue(id, out var entry) && entry.Peer.IsOnline ? entry.Peer : null;

    /// <summary>The files to and from <paramref name="id"/> over its online connection (WP4); <see langword="null"/> when not online.</summary>
    public FileTransfers? Files(string? id) => id is not null && _entries.TryGetValue(id, out var entry) && entry.Peer.IsOnline ? entry.Files : null;

    /// <summary>This PC's receiving rules for files that come directly (the inbox's own); none refuses them all.</summary>
    public IDirectInbox? Inbox { get; set; }

    /// <summary>The PCs online now.</summary>
    public IReadOnlyList<string> OnlineIds => _entries.Where(pair => pair.Value.Peer.IsOnline).Select(pair => pair.Key).ToList();

    /// <summary>A connection was made with this PC (offered here, or answered here); for tests and the log.</summary>
    internal event EventHandler<DirectPeer>? PeerMade;

    /// <summary>The watcher standing now; for tests.</summary>
    internal FolderWatch Watcher => _watch;

    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        _neighbors.CardsChanged += OnCardsChanged;
        NetworkChange.NetworkAddressChanged += OnAddressChanged;
        _minute.Start();
        _tick.Start();
        OnCardsChanged(this, EventArgs.Empty);
    }

    /// <summary>Something this depends on may have changed (the switch, the sync place, the share): a step now.</summary>
    public void Nudge()
    {
        if (_started && !_disposed)
        {
            _dispatcher.InvokeAsync(Step, DispatcherPriority.Background);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _neighbors.CardsChanged -= OnCardsChanged;
        NetworkChange.NetworkAddressChanged -= OnAddressChanged;
        _minute.Stop();
        _tick.Stop();
        _folderSettle.Stop();
        _addressesSettle.Stop();
        foreach (var entry in _entries.Values.ToList())
        {
            entry.Peer.Dispose();
        }

        _entries.Clear();
        _watch.Dispose();
    }

    private static string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0";

    /// <summary>The sync folder's signal place, or Drive's while signed in and not on a folder; else none.</summary>
    internal ISignalPlace? Place()
    {
        var settings = _sync.Settings;
        if (!FolderInbox.IsDeviceId(settings.DeviceId))
        {
            return null;
        }

        if (_sync.UsesFolder && settings.SyncFolder is { } folder)
        {
            return new FolderSignals(folder);
        }

        if (!_sync.UsesFolder && _sync.IsGoogleConnected && _sync.Files is { } files)
        {
            if (_drive is null || !string.Equals(_driveFor, settings.AccountEmail, StringComparison.OrdinalIgnoreCase))
            {
                _drive = new DriveSignals(files, settings.AccountEmail);
                _driveFor = settings.AccountEmail;
            }

            return _drive;
        }

        return null;
    }

    /// <summary>A card that came or changed is tried at once (its back-off starts over); a card that went closes its connection.</summary>
    private void OnCardsChanged(object? sender, EventArgs e)
    {
        var now = _neighbors.Cards.ToDictionary(card => card.Id, card => card.Updated, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, updated) in now)
        {
            if (!_cardsSeen.TryGetValue(id, out var seen) || seen != updated)
            {
                _backOff.Reset(id);
                _readies.Now(id); // the offerer's card came or changed: this PC says it is here (when it answers that one)
            }
        }

        _cardsSeen.Clear();
        foreach (var pair in now)
        {
            _cardsSeen[pair.Key] = pair.Value;
        }

        Step();
    }

    private void OnAddressChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(() => Restart(_addressesSettle), DispatcherPriority.Background);

    private void Restart(DispatcherTimer timer)
    {
        if (!_disposed)
        {
            timer.Stop();
            timer.Start();
        }
    }

    private void Settled(DispatcherTimer timer)
    {
        timer.Stop();
        if (timer == _addressesSettle)
        {
            foreach (var id in _cardsSeen.Keys)
            {
                _backOff.Reset(id); // a network that came back: every PC is tried at once
                _readies.Now(id);
            }
        }

        Step();
    }

    /// <summary>Every 5 s: the keep-alives and deadlines, and a look while an offer waits for its answer.</summary>
    private void Tick()
    {
        foreach (var entry in _entries.Values.ToList())
        {
            entry.Peer.Tick();
        }

        if (_desk?.IsWaiting == true)
        {
            Step();
        }
    }

    private async void Step()
    {
        try
        {
            await StepAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Default.Warning("Direct", $"A step of the direct connection failed: {ex.Message}"); // async void: nothing escapes
        }
    }

    /// <summary>One step: connections that should not be closed, the folder looked at, answers taken, offers answered, PCs offered to.</summary>
    private async Task StepAsync()
    {
        if (_disposed || !_started)
        {
            return;
        }

        if (_busy)
        {
            _again = true;
            return;
        }

        var settings = _sync.Settings;
        var place = Place();
        var ownId = settings.DeviceId.ToLowerInvariant();
        var on = settings.DirectConnect && settings.ShareNeighbors && place is not null;
        if (on != _shownOn)
        {
            _shownOn = on; // the map's words and the icons' lines show only while it is on (WP6)
            OnlineChanged?.Invoke(this, EventArgs.Empty);
        }

        var peers = on ? DirectBackOff.Peers(_neighbors.Cards, ownId).Select(card => card.Id.ToLowerInvariant()).ToHashSet() : [];

        // A PC whose card went (removed, sharing off there, out of the eight), or everything when off: closed.
        foreach (var id in _entries.Keys.Where(id => !peers.Contains(id)).ToList())
        {
            Drop(id, failed: false);
        }

        if (!on)
        {
            await SwitchedOffAsync(place);
            return;
        }

        if (_desk is null || _desk.OwnId != ownId)
        {
            _desk = new SignalDesk(ownId, AnswerWait);
        }

        if (!_wasOn)
        {
            foreach (var id in peers)
            {
                _readies.Now(id); // at the start while on, and when the switch went on
            }
        }

        var desk = _desk;
        var now = Clock();
        var stun = settings.EffectiveStunServer;
        var expired = desk.Expired(now);
        foreach (var offer in expired)
        {
            if (_entries.TryGetValue(offer.To, out var entry) && entry.Session == offer.Session)
            {
                AppLog.Default.Info("Direct", $"{Short(offer.To)} did not answer within {AnswerWait.TotalMinutes:0.#} minutes");
                Drop(offer.To, failed: true);
            }
        }

        var toOffer = peers.Where(id => SignalMessages.Offers(ownId, id) && !_entries.ContainsKey(id) && _backOff.IsDue(id, now.UtcDateTime)).ToList();
        var toReady = _readies.Take(id => peers.Contains(id) && SignalMessages.Offers(id, ownId) && !_entries.ContainsKey(id), now.UtcDateTime);
        _wasOn = true;
        _busy = true;
        try
        {
            // The sync place and the engine's gathering (up to 5 s) on a worker: a share that does not answer must not
            // freeze the bar (review 56 N1).
            var (messages, offered, failedOffers) = await Task.Run(async () =>
            {
                _watch.Watch((place as FolderSignals)?.MakeOwnFolder(ownId));
                foreach (var offer in expired)
                {
                    await TryAsync(() => place!.WithdrawAsync(offer, CancellationToken.None));
                }

                foreach (var id in toReady)
                {
                    var (ready, before) = desk.Ready(id, Clock());
                    if (before is not null)
                    {
                        await TryAsync(() => place!.WithdrawAsync(before, CancellationToken.None)); // at most one waits there
                    }

                    try
                    {
                        await place!.WriteAsync(ready, CancellationToken.None).ConfigureAwait(false);
                        AppLog.Default.Info("Direct", $"Told {Short(id)} that this PC is here");
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        AppLog.Default.Info("Direct", $"{Short(id)} could not be told that this PC is here: {ex.Message}");
                    }
                }

                var messages = await desk.LookAsync(place!, peers.Contains, now, CancellationToken.None).ConfigureAwait(false);
                var offered = new List<(IPeerLink Link, SignalMessage Offer)>();
                var failed = new List<string>();
                foreach (var id in toOffer)
                {
                    var link = _makeLink(new PeerLinkOptions(stun));
                    try
                    {
                        var sdp = await link.OfferAsync(CancellationToken.None).ConfigureAwait(false);
                        var offer = desk.Offer(id, sdp, Clock());
                        await place!.WriteAsync(offer, CancellationToken.None).ConfigureAwait(false);
                        offered.Add((link, offer));
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        link.Dispose();
                        desk.Forget(id);
                        failed.Add(id);
                        AppLog.Default.Info("Direct", $"No offer could be made to {Short(id)}: {ex.Message}");
                    }
                }

                return (messages, offered, failed);
            });
            _lookFailed = false;

            foreach (var id in failedOffers)
            {
                _backOff.Failed(id, Clock().UtcDateTime);
            }

            foreach (var (link, offer) in offered)
            {
                if (_disposed || !peers.Contains(offer.To))
                {
                    link.Dispose();
                    continue;
                }

                Add(new Entry(offer.To, offer.Session, Offerer: true,
                    new DirectPeer(link, ownId, offer.To, offer.Session, now + AnswerWait + OpenWait, () => Clock(), Version)));
                AppLog.Default.Info("Direct", $"Offered a connection to {Short(offer.To)}");
            }

            var toAnswer = new List<SignalMessage>();
            foreach (var message in messages)
            {
                if (message.Kind == SignalKind.Answer)
                {
                    TakeAnswer(message);
                }
                else if (message.Kind == SignalKind.Ready)
                {
                    TakeReady(message, desk);
                }
                else if (peers.Contains(message.From))
                {
                    if (_entries.ContainsKey(message.From))
                    {
                        Drop(message.From, failed: false); // that PC started over (it restarted, or lost the connection first)
                    }

                    toAnswer.Add(message);
                }
            }

            if (toAnswer.Count > 0)
            {
                var answered = await Task.Run(async () =>
                {
                    var made = new List<(IPeerLink Link, SignalMessage Offer)>();
                    foreach (var offer in toAnswer)
                    {
                        var link = _makeLink(new PeerLinkOptions(stun));
                        try
                        {
                            var sdp = await link.AnswerAsync(offer.Sdp, CancellationToken.None).ConfigureAwait(false);
                            await place!.WriteAsync(desk.Answer(offer, sdp, Clock()), CancellationToken.None).ConfigureAwait(false);
                            made.Add((link, offer));
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            link.Dispose();
                            AppLog.Default.Info("Direct", $"The offer of {Short(offer.From)} could not be answered: {ex.Message}");
                        }
                    }

                    return made;
                });
                foreach (var (link, offer) in answered)
                {
                    if (_disposed || _entries.ContainsKey(offer.From))
                    {
                        link.Dispose();
                        continue;
                    }

                    Add(new Entry(offer.From, offer.Session, Offerer: false,
                        new DirectPeer(link, ownId, offer.From, offer.Session, Clock() + OpenWait, () => Clock(), Version)));
                    AppLog.Default.Info("Direct", $"Answered the offer of {Short(offer.From)}");
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_lookFailed)
            {
                AppLog.Default.Warning("Direct", $"The signal messages could not be looked at: {ex.Message}"); // once until a look works
            }

            _lookFailed = true;
        }
        finally
        {
            _busy = false;
            if (_again && !_disposed)
            {
                _again = false;
                Step();
            }
        }
    }

    /// <summary>The switch went off (or the share, or the place): once, this PC's signal folder is emptied.</summary>
    private async Task SwitchedOffAsync(ISignalPlace? place)
    {
        var wasOn = _wasOn;
        _wasOn = false;
        var desk = _desk;
        _desk = null;
        _readies.Clear();
        if (!wasOn)
        {
            if (_watch.IsWatching)
            {
                _ = Task.Run(() => _watch.Watch(null));
            }

            return;
        }

        _busy = true;
        try
        {
            await Task.Run(async () =>
            {
                _watch.Watch(null);
                if (place is not null && desk is not null)
                {
                    foreach (var ready in desk.TakeReadies())
                    {
                        await TryAsync(() => place.WithdrawAsync(ready, CancellationToken.None)); // this PC is not there now
                    }

                    await desk.ClearAsync(place, CancellationToken.None).ConfigureAwait(false);
                }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Default.Info("Direct", $"This PC's signal folder could not be emptied: {ex.Message}");
        }
        finally
        {
            _busy = false;
            if (_again && !_disposed)
            {
                _again = false;
                Step();
            }
        }
    }

    private void TakeAnswer(SignalMessage answer)
    {
        if (!_entries.TryGetValue(answer.From, out var entry) || !entry.Offerer || entry.Session != answer.Session)
        {
            return; // the desk took it for a waiting session; the try ended meanwhile
        }

        try
        {
            entry.Peer.Link.TakeAnswer(answer.Sdp);
            AppLog.Default.Info("Direct", $"{Short(answer.From)} answered; connecting");
        }
        catch (PeerLinkException ex)
        {
            AppLog.Default.Info("Direct", $"The answer of {Short(answer.From)} was refused: {ex.Message}");
            Drop(answer.From, failed: true);
        }
    }

    /// <summary>
    /// A ready from a PC that answers this one: when there is no connection and no waiting offer to it, its back-off
    /// starts over and a step follows (an offer), at most once a minute for it; else it is dropped, logged at most once a
    /// minute (review 59).
    /// </summary>
    private void TakeReady(SignalMessage ready, SignalDesk desk)
    {
        var now = Clock().UtcDateTime;
        if (!_entries.ContainsKey(ready.From) && desk.Waiting(ready.From) is null && _backOff.Ready(ready.From, now))
        {
            AppLog.Default.Info("Direct", $"{Short(ready.From)} says it is here: it is tried now");
            _again = true;
            return;
        }

        if (now - _readyDropLogged >= DirectBackOff.ReadyEvery)
        {
            _readyDropLogged = now;
            AppLog.Default.Info("Direct", $"A ready from {Short(ready.From)} is dropped: a connection or an offer is there, or one was honoured within a minute");
        }
    }

    private void Add(Entry entry)
    {
        _entries[entry.Id] = entry;
        var peer = entry.Peer;
        entry.Files = new FileTransfers(peer, Inbox); // before the channel opens: no file message comes before it
        peer.OnlineChanged += (_, _) => _dispatcher.InvokeAsync(() => OnPeerOnlineChanged(entry), DispatcherPriority.Normal);
        peer.Closed += (_, _) => _dispatcher.InvokeAsync(() => OnPeerClosed(entry), DispatcherPriority.Normal);
        PeerMade?.Invoke(this, peer);
        if (peer.IsClosed)
        {
            OnPeerClosed(entry);
        }
    }

    private void OnPeerOnlineChanged(Entry entry)
    {
        if (_disposed || !_entries.TryGetValue(entry.Id, out var current) || !ReferenceEquals(current, entry))
        {
            return;
        }

        if (entry.Peer.IsOnline)
        {
            entry.WasOnline = true;
            _backOff.Reset(entry.Id);
            _readies.Online(entry.Id);
            AppLog.Default.Info("Direct", $"{Short(entry.Id)} is online");
        }

        OnlineChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A connection closed: a try again at once after one that was online; else that PC waits its turn.</summary>
    private void OnPeerClosed(Entry entry)
    {
        if (_disposed || !_entries.TryGetValue(entry.Id, out var current) || !ReferenceEquals(current, entry))
        {
            return;
        }

        _entries.Remove(entry.Id);
        entry.Peer.Dispose();
        if (entry.WasOnline)
        {
            AppLog.Default.Info("Direct", $"{Short(entry.Id)} is offline");
            _backOff.Reset(entry.Id);
            OnlineChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (entry.Offerer)
        {
            AppLog.Default.Info("Direct", $"The connection to {Short(entry.Id)} did not open");
            _backOff.Failed(entry.Id, Clock().UtcDateTime); // the wait counts from now (review 60 T2)
        }
        else
        {
            _readies.Failed(entry.Id, Clock().UtcDateTime); // it says it is here again when that PC's wait is over (T1)
        }

        Step();
    }

    /// <summary>Closes the connection to <paramref name="id"/> now; a failed try holds that PC back.</summary>
    private void Drop(string id, bool failed)
    {
        if (!_entries.Remove(id, out var entry))
        {
            return;
        }

        _desk?.Forget(id);
        var wasOnline = entry.Peer.IsOnline;
        entry.Peer.Dispose();
        entry.Files?.Dispose(); // what was arriving is deleted, what was going ends as closed
        if (failed)
        {
            _backOff.Failed(id, Clock().UtcDateTime); // the wait counts from now (review 60 T2)
        }

        if (wasOnline)
        {
            OnlineChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static async Task TryAsync(Func<Task> call)
    {
        try
        {
            await call().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Default.Debug("Direct", $"A signal message of this PC could not be taken back: {ex.Message}");
        }
    }

    private static string Short(string id) => id[..Math.Min(8, id.Length)];

    private sealed record Entry(string Id, string Session, bool Offerer, DirectPeer Peer)
    {
        public bool WasOnline { get; set; }

        /// <summary>The files both ways on this connection (WP4), made with it.</summary>
        public FileTransfers? Files { get; set; }
    }
}
