using System.Collections.Concurrent;
using System.Diagnostics;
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
/// having been online: the PC that offers then tries at once, at most once a minute for it. What happens is told in the
/// log as a story (0.19.0 plan 47, <see cref="DirectStory"/>); 立即重試 and 檢查連線 are <see cref="RetryNow"/> and
/// <see cref="CheckAsync"/>.
/// </remarks>
public sealed class DirectService : IDirectActions, IDisposable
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

    /// <summary>What asks the STUN server in the check; a fake in tests.</summary>
    internal static IStunProbe StunProbe { get; set; } = new StunProbe();

    /// <summary>Silence on an online connection this long is a missed keep-alive (plan 47 L8, Debug); it closes at <see cref="DirectPeer.SilenceLimit"/>.</summary>
    private static readonly TimeSpan KeepAliveMissedAfter = DirectPeer.KeepAliveEvery * 1.5;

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
    private readonly DirectStory _story;
    private readonly DirectCheckGate _checks = new();
    private readonly DirectRetryGate _retries = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _readyWritten = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _byHand = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SignalMessage> _toWithdraw = [];
    private string? _placeKey;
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
        _story = new DirectStory(() => Clock(), NameOf);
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

    /// <summary>A check began or ended (檢查連線 is greyed while one runs); raised on the dispatcher's thread.</summary>
    public event EventHandler? CheckingChanged;

    /// <summary>The log's story of the connection (plan 47 WP1).</summary>
    public DirectStory Story => _story;

    /// <summary>A check runs now.</summary>
    public bool IsChecking => _checks.IsRunning;

    /// <summary>
    /// What the map's row says of <paramref name="id"/> while it is offline (W2.3): the next try, or that this PC waits for
    /// its offer (the PC whose id is higher always does), and the last line of why.
    /// </summary>
    public DirectStatus StatusOf(string id)
    {
        var status = _story.StatusOf(id);
        var answers = !SignalMessages.Offers(_sync.Settings.DeviceId.ToLowerInvariant(), id.ToLowerInvariant());
        return answers && !_entries.ContainsKey(id) ? status with { NextTry = null, WaitsForOffer = true } : status;
    }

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

    /// <summary>A connection's file transfers were made, before its channel opens (the Transfers window watches what arrives, 0.20.0 plan 45 WP3).</summary>
    public event EventHandler<FileTransfers>? FilesMade;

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
            if (entry.Peer.IsOnline)
            {
                _story.Offline(entry.Id, DirectEnd.Closing);
            }

            entry.Peer.Dispose();
        }

        _entries.Clear();
        _watch.Dispose();
    }

    private static string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0";

    /// <summary>The other PC's name on its card, for the log's lines; read on the engine's threads too (the list is replaced whole).</summary>
    private string? NameOf(string id) => _neighbors.Cards.FirstOrDefault(card => string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase))?.Name;

    /// <summary>The sync place in the log's words: the folder, or Google Drive.</summary>
    private string? PlaceText() => _sync.UsesFolder ? _sync.Settings.SyncFolder : _sync.IsGoogleConnected ? "Google Drive" : null;

    /// <summary>Tells one sync place from another: a change ends the tries that wait in the old one.</summary>
    private string PlaceKey() => _sync.UsesFolder ? "folder:" + _sync.Settings.SyncFolder : "drive:" + _sync.Settings.AccountEmail;

    private static string OffBecause(SyncSettings settings, ISignalPlace? place) =>
        !settings.DirectConnect ? "the switch is off"
        : !settings.ShareNeighbors ? "this PC's card is not shared"
        : place is null ? "no sync place is set up" : "it is not set up";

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
            if (entry.Peer.IsOnline)
            {
                var silent = entry.Peer.SilentFor;
                if (silent >= KeepAliveMissedAfter && !entry.MissSaid)
                {
                    entry.MissSaid = true; // once in a silence (L8)
                    _story.KeepAliveMissed(entry.Id, silent);
                }
                else if (silent < DirectPeer.KeepAliveEvery)
                {
                    entry.MissSaid = false;
                }
            }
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
        var stun = settings.EffectiveStunServer;
        _story.Settings(on ? null : OffBecause(settings, place), PlaceText(), stun, ownId, peers); // L1, once while it stays

        // A PC whose card went (removed, sharing off there, out of the eight), or everything when off: closed.
        foreach (var id in _entries.Keys.Where(id => !peers.Contains(id)).ToList())
        {
            Drop(id, failed: false, on ? DirectEnd.CardGone : DirectEnd.SwitchedOff);
        }

        // Another sync place: the tries waiting in the old one end and are made again at once; online connections stay.
        var placeKey = on ? PlaceKey() : null;
        if (placeKey is not null && _placeKey is not null && placeKey != _placeKey)
        {
            foreach (var id in _entries.Where(pair => !pair.Value.Peer.IsOnline).Select(pair => pair.Key).ToList())
            {
                Drop(id, failed: false, DirectEnd.PlaceChanged);
                _backOff.Reset(id);
            }
        }

        _placeKey = placeKey;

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
        var expired = desk.Expired(now);

        // An offer not answered in time (L7): whether it is still in the other PC's folder is asked before it is taken back.
        var unanswered = expired.Where(offer => _entries.TryGetValue(offer.To, out var entry) && entry.Session == offer.Session).ToList();
        var stillThere = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var withdraw = expired.Concat(_toWithdraw).ToList();
        _toWithdraw.Clear();
        var toOffer = peers.Where(id => SignalMessages.Offers(ownId, id) && !_entries.ContainsKey(id) && _backOff.IsDue(id, now.UtcDateTime)).ToList();
        var toReady = _readies.Take(id => peers.Contains(id) && SignalMessages.Offers(id, ownId) && !_entries.ContainsKey(id), now.UtcDateTime);
        var byHand = toOffer.Concat(toReady).Where(_byHand.Remove).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _wasOn = true;
        _busy = true;
        try
        {
            // The sync place and the engine's gathering (up to 5 s) on a worker: a share that does not answer must not
            // freeze the bar (review 56 N1).
            var (messages, offered, failedOffers) = await Task.Run(async () =>
            {
                _watch.Watch((place as FolderSignals)?.MakeOwnFolder(ownId));
                foreach (var offer in withdraw)
                {
                    if (unanswered.Contains(offer))
                    {
                        try
                        {
                            stillThere[offer.Session] = await place!.IsThereAsync(offer, CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            AppLog.Default.Debug("Direct", $"Whether an offer was taken could not be told: {ex.Message}");
                        }
                    }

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
                        _readyWritten[id] = Clock();
                        _story.ToldHere(id, byHand.Contains(id));
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        AppLog.Default.Info("Direct", $"{_story.Who(id)}: could not be told that this PC is here: {ex.Message}");
                    }
                }

                var messages = await desk.LookAsync(place!, peers.Contains, now, CancellationToken.None).ConfigureAwait(false);
                var offered = new List<(IPeerLink Link, SignalMessage Offer)>();
                var failed = new List<string>();
                foreach (var id in toOffer)
                {
                    var link = _makeLink(new PeerLinkOptions(stun));
                    var number = _story.Begin(id, link);
                    try
                    {
                        var sdp = await link.OfferAsync(CancellationToken.None).ConfigureAwait(false);
                        var offer = desk.Offer(id, sdp, Clock());
                        await place!.WriteAsync(offer, CancellationToken.None).ConfigureAwait(false);
                        _story.Offered(id, number, offer.Session, byHand.Contains(id));
                        offered.Add((link, offer));
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        link.Dispose();
                        desk.Forget(id);
                        failed.Add(id);
                        _story.TryFailed(id, number, $"no offer could be made: {ex.Message}");
                    }
                }

                return (messages, offered, failed);
            });
            _lookFailed = false;

            foreach (var id in failedOffers)
            {
                _backOff.Failed(id, Clock().UtcDateTime);
                SayNextTry(id);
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
            }

            var toAnswer = new List<SignalMessage>();
            foreach (var message in messages)
            {
                _story.Arrived(message.From, message.Kind, message.Created); // L3: how long the sync place took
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
                        Drop(message.From, failed: false, DirectEnd.StartedOver); // it restarted, or lost the connection first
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
                        var number = _story.Begin(offer.From, link);
                        try
                        {
                            var sdp = await link.AnswerAsync(offer.Sdp, CancellationToken.None).ConfigureAwait(false);
                            await place!.WriteAsync(desk.Answer(offer, sdp, Clock()), CancellationToken.None).ConfigureAwait(false);
                            _story.Answered(offer.From, number, offer.Session);
                            made.Add((link, offer));
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            link.Dispose();
                            _story.TryFailed(offer.From, number, $"its offer could not be answered: {ex.Message}");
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
            foreach (var offer in unanswered)
            {
                if (_entries.TryGetValue(offer.To, out var entry) && entry.Session == offer.Session)
                {
                    _story.NoAnswer(offer.To, AnswerWait, stillThere.TryGetValue(offer.Session, out var there) ? there : null);
                    Drop(offer.To, failed: true, DirectEnd.NoAnswer);
                }
            }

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
        }
        catch (PeerLinkException ex)
        {
            AppLog.Default.Debug("Direct", $"{_story.Who(answer.From)}: the engine refused its answer: {ex.Message}");
            Drop(answer.From, failed: true, DirectEnd.AnswerRefused);
        }
    }

    /// <summary>
    /// A ready from a PC that answers this one: when there is no connection and no waiting offer to it, its back-off
    /// starts over and a step follows (an offer), at most once a minute for it; else it is dropped, logged at most once a
    /// minute with which of the three reasons it was (review 59, plan 47 L6).
    /// </summary>
    private void TakeReady(SignalMessage ready, SignalDesk desk)
    {
        var now = Clock().UtcDateTime;
        var connection = _entries.TryGetValue(ready.From, out var entry) ? entry : null;
        var waiting = desk.Waiting(ready.From) is not null;
        if (connection is null && !waiting && _backOff.Ready(ready.From, now))
        {
            _story.TriedNow(ready.From);
            _again = true;
            return;
        }

        if (now - _readyDropLogged >= DirectBackOff.ReadyEvery)
        {
            _readyDropLogged = now;
            _story.ReadyDropped(ready.From, connection is not null
                ? connection.Peer.IsOnline ? "it is online" : "a try with it is under way"
                : waiting ? "an offer to it waits for its answer" : "one was honoured less than a minute ago");
        }
    }

    private void Add(Entry entry)
    {
        _entries[entry.Id] = entry;
        var peer = entry.Peer;
        entry.Files = new FileTransfers(peer, Inbox) { WhoIs = _story.Who }; // before the channel opens: no file message comes before it
        FilesMade?.Invoke(this, entry.Files);
        peer.Link.Opened += (_, _) => _story.ChannelOpen(entry.Id); // L4: before the hello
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
            _story.Online(entry.Id);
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
        var why = entry.Peer.End;
        entry.Peer.Dispose();
        if (entry.WasOnline)
        {
            _story.Offline(entry.Id, why);
            _backOff.Reset(entry.Id);
            SayNext(entry);
            OnlineChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (entry.Offerer)
        {
            _story.TryEnded(entry.Id, why);
            _backOff.Failed(entry.Id, Clock().UtcDateTime); // the wait counts from now (review 60 T2)
            SayNextTry(entry.Id);
        }
        else
        {
            _story.TryEnded(entry.Id, why);
            _readies.Failed(entry.Id, Clock().UtcDateTime); // it says it is here again when that PC's wait is over (T1)
            _story.WaitsForOffer(entry.Id);
        }

        Step();
    }

    /// <summary>Closes the connection to <paramref name="id"/> now for <paramref name="why"/>; a failed try holds that PC back.</summary>
    private void Drop(string id, bool failed, DirectEnd why)
    {
        if (!_entries.Remove(id, out var entry))
        {
            return;
        }

        _desk?.Forget(id);
        var wasOnline = entry.Peer.IsOnline;
        entry.Peer.Dispose();
        entry.Files?.Dispose(); // what was arriving is deleted, what was going ends as closed
        if (wasOnline)
        {
            _story.Offline(id, why);
        }
        else if (why != DirectEnd.NoAnswer)
        {
            _story.TryEnded(id, why); // an unanswered offer's line (L7) said it already
        }

        if (failed)
        {
            _backOff.Failed(id, Clock().UtcDateTime); // the wait counts from now (review 60 T2)
            SayNextTry(id);
        }

        if (wasOnline)
        {
            OnlineChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>L6 after a failed try of a PC this one offers to: when, and after how many waits.</summary>
    private void SayNextTry(string id)
    {
        if (_backOff.Next(id) is { } next)
        {
            _story.NextTry(id, new DateTimeOffset(DateTime.SpecifyKind(next.Due, DateTimeKind.Utc)), next.Waits);
        }
    }

    /// <summary>L6 after an online connection ended: tried again at once, or this PC waits for its offer.</summary>
    private void SayNext(Entry entry)
    {
        if (entry.Offerer)
        {
            _story.NextTry(entry.Id, Clock(), 0);
        }
        else
        {
            _story.WaitsForOffer(entry.Id);
        }
    }

    /// <summary>
    /// The ids a by-hand action may act on: device ids only, lower case, each once, never this PC's own; anything else
    /// never reaches the gates, <see cref="DirectStory.Who"/> or the log (review 65 Z2).
    /// </summary>
    private static IEnumerable<string> OtherPcs(IEnumerable<string> ids, string ownId) =>
        ids.Select(id => id.ToLowerInvariant()).Distinct().Where(id => id != ownId && FolderInbox.IsDeviceId(id));

    /// <summary>
    /// 立即重試 (plan 47 W3.1) for <paramref name="ids"/>: a PC this one offers to is tried now, its back-off cleared (a
    /// try that waits for its answer is ended and its offer taken back first); one that offers to this PC is told that
    /// this PC is here, at most one such word a minute; one online already is left as it is. Other than that last, a PC
    /// gets at most one by-hand retry every 10 s, on both sides (review 65 Z1). Each is logged.
    /// </summary>
    public void RetryNow(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (!IsOn || _disposed)
        {
            return;
        }

        var ownId = _sync.Settings.DeviceId.ToLowerInvariant();
        foreach (var id in OtherPcs(ids, ownId))
        {
            if (IsOnline(id))
            {
                AppLog.Default.Info("Direct", $"{_story.Who(id)}: a retry was asked for by hand: it is online already, nothing is done");
            }
            else if (!_retries.TryTake(id, Clock()))
            {
                AppLog.Default.Info("Direct", $"{_story.Who(id)}: a retry was asked for by hand less than {(int)DirectRetryGate.PerPc.TotalSeconds} s ago");
            }
            else if (SignalMessages.Offers(ownId, id))
            {
                if (_entries.ContainsKey(id))
                {
                    if (_desk?.WaitingOffer(id) is { } waiting)
                    {
                        _toWithdraw.Add(waiting); // taken back at the next step, so the other PC answers only the new one
                    }

                    Drop(id, failed: false, DirectEnd.ByHand);
                }

                _backOff.Reset(id);
                _byHand.Add(id);
            }
            else if (_entries.ContainsKey(id))
            {
                AppLog.Default.Info("Direct", $"{_story.Who(id)}: a retry was asked for by hand: a try with it is under way and ends in its own way");
            }
            else if (_readyWritten.TryGetValue(id, out var at) && Clock() - at < DirectBackOff.ReadyEvery && at <= Clock())
            {
                AppLog.Default.Info("Direct", $"{_story.Who(id)}: a ready was sent less than a minute ago; the next can go at {DirectStory.Clock(at + DirectBackOff.ReadyEvery)}");
            }
            else
            {
                _readies.Now(id);
                _byHand.Add(id);
            }
        }

        Step();
    }

    /// <summary>
    /// 檢查連線 (plan 47 W3.2) for <paramref name="ids"/>: the sync place written and cleaned, this PC's card there, each
    /// PC's card, the STUN server, the connection now, and a closing line, each a <c>Direct</c> line beginning
    /// <c>Check:</c> (Info when it passed, Warning when not). One check at a time, and a PC at most once every 10 s; false
    /// when nothing was checked.
    /// </summary>
    public async Task<bool> CheckAsync(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var ownId = _sync.Settings.DeviceId.ToLowerInvariant();
        var wanted = OtherPcs(ids, ownId).ToList();
        if (wanted.Count == 0)
        {
            return false; // no other PC's id: nothing to check, and nothing reaches the log (review 65 Z2)
        }

        var allowed = _checks.TryStart(wanted, Clock());
        if (allowed is null)
        {
            return false; // one runs: the button is greyed
        }

        if (allowed.Count == 0)
        {
            AppLog.Default.Info("Direct", $"Check: the PCs asked for were checked less than {(int)DirectCheckGate.PerPc.TotalSeconds} s ago");
            return false;
        }

        CheckingChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            var settings = _sync.Settings;
            var place = Place();
            var placeText = PlaceText();
            var stun = settings.EffectiveStunServer;

            // What is the same for every PC is found once, on a worker: the place may be a share that does not answer.
            var (took, placeError, own) = await Task.Run(async () =>
            {
                if (place is null)
                {
                    return (TimeSpan.Zero, (string?)null, (NeighborCard?)null);
                }

                var watch = Stopwatch.StartNew();
                string? error = null;
                try
                {
                    await place.ProbeAsync(ownId, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    error = ex.Message;
                }

                var elapsed = watch.Elapsed;
                NeighborCard? card = null;
                try
                {
                    card = await _neighbors.CardInPlaceAsync(ownId).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    AppLog.Default.Debug("Direct", $"Check: this PC's card could not be read: {ex.Message}");
                }

                return (elapsed, error, card);
            });
            var stunAnswered = string.IsNullOrEmpty(stun) ? null : await StunProbe.AskAsync(stun, DirectCheck.StunWait, CancellationToken.None);
            var here = await _neighbors.ThisPcAsync();
            foreach (var id in allowed)
            {
                var who = _story.Who(id);
                var card = _neighbors.Cards.FirstOrDefault(card => string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase));
                var steps = new List<CheckStep>
                {
                    DirectCheck.Place(who, place is null ? null : placeText ?? "the sync place", took, placeError),
                    DirectCheck.ThisCard(who, own, Clock()),
                    DirectCheck.OtherCard(who, card, here, Clock()),
                    DirectCheck.Stun(who, stun, stunAnswered, card is not null && DirectCheck.CommonNetwork(here.Addresses, card.Addresses) is not null),
                    DirectCheck.Connection(who, _story.OnlineFor(id), _story.ConnectedWay(id), StatusOf(id)),
                };
                steps.Add(DirectCheck.Closing(who, steps, IsOnline(id)));
                foreach (var step in steps)
                {
                    if (step.IsWarning)
                    {
                        AppLog.Default.Warning("Direct", step.Line);
                    }
                    else
                    {
                        AppLog.Default.Info("Direct", step.Line);
                    }
                }
            }

            return true;
        }
        finally
        {
            _checks.Done();
            CheckingChanged?.Invoke(this, EventArgs.Empty);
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

    private sealed record Entry(string Id, string Session, bool Offerer, DirectPeer Peer)
    {
        public bool WasOnline { get; set; }

        /// <summary>A missed keep-alive was written for this silence (L8).</summary>
        public bool MissSaid { get; set; }

        /// <summary>The files both ways on this connection (WP4), made with it.</summary>
        public FileTransfers? Files { get; set; }
    }
}
