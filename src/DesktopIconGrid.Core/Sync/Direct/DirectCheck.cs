using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace DesktopIconGrid.Core.Sync.Direct;

/// <summary>
/// One step of 檢查連線 (0.19.0 plan 47 W3.2): its line, whether it passed, and what to do when it did not. A step can
/// pass with a warning (<paramref name="Warn"/>): written at Warning, it blocks nothing.
/// </summary>
public sealed record CheckStep(bool Passed, string Line, string? Fix = null, bool Warn = false)
{
    /// <summary>Written at Warning: it failed, or it passed with a warning.</summary>
    public bool IsWarning => !Passed || Warn;
}

/// <summary>
/// The lines of 檢查連線 (plan 47 W3.2), one per step, each beginning <c>Check:</c> and naming the PC checked (so the log
/// filtered by that PC shows its whole check; what is the same for every PC is found once and written for each), made
/// from what was found so they are tested without a network; <see cref="Closing"/> picks the closing line. Nothing new is
/// contacted by the check: only the sync place and the STUN server the setting already names.
/// </summary>
public static class DirectCheck
{
    /// <summary>The version that has the direct connection.</summary>
    public static readonly Version FirstDirect = new(0, 19, 0);

    /// <summary>How long the STUN server is waited for.</summary>
    public static readonly TimeSpan StunWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Step 1: the sync place (<paramref name="place"/>; none when no place is set up), written and cleaned in this PC's
    /// own signal folder in <paramref name="took"/>, or not (<paramref name="error"/>).
    /// </summary>
    public static CheckStep Place(string who, string? place, TimeSpan took, string? error) => place is null
        ? new CheckStep(false, $"Check: {who}: no sync place is set up", "choose a sync folder or Google Drive in Sync across PCs")
        : error is null
            ? new CheckStep(true, $"Check: {who}: the sync place ({place}) can be written and cleaned up in {(int)Math.Round(took.TotalMilliseconds)} ms")
            : new CheckStep(false, $"Check: {who}: the sync place ({place}) cannot be written: {error}", "wait for the sync place, or see Sync across PCs");

    /// <summary>Step 2: this PC's card in the sync place.</summary>
    public static CheckStep ThisCard(string who, NeighborCard? own, DateTimeOffset now) => own is null
        ? new CheckStep(false, $"Check: {who}: this PC's card is not in the sync place", "wait for the sync place")
        : new CheckStep(true, $"Check: {who}: this PC's card is there{Age(own.Updated, now)}");

    /// <summary>
    /// Step 3: the other PC's card: there, its age (a card changes only when that PC's name or addresses change, so its age
    /// says little of whether that PC runs), its version, and whether both PCs list an address on a common network.
    /// </summary>
    public static CheckStep OtherCard(string who, NeighborCard? card, NeighborCard? own, DateTimeOffset now)
    {
        if (card is null)
        {
            return new CheckStep(false, $"Check: {who}: its card is not in the sync place", "start the bar on that PC, with its card shared");
        }

        var version = card.Version is { } text && Version.TryParse(text.Split('-', '+')[0], out var parsed) ? parsed : null;
        var line = $"Check: {who}: its card is there{Age(card.Updated, now)}, version {(version is null ? "not said (before 0.19.0)" : DirectStory.PrintableName(card.Version))}";
        if (version is null || version < FirstDirect)
        {
            return new CheckStep(false, $"{line}: that PC's version has no direct connection", "update the bar on that PC");
        }

        return CommonNetwork(own?.Addresses ?? [], card.Addresses) is { } common
            ? new CheckStep(true, $"{line}; both are on {common}")
            : new CheckStep(true, $"{line}; no common network: the connection has to go across the internet");
    }

    /// <summary>
    /// A network both lists of addresses are on, as <c>192.168.1.x</c> (IPv4, the same first three parts); none when they
    /// share none. A loopback or link-local address counts for nothing.
    /// </summary>
    public static string? CommonNetwork(IEnumerable<string> ours, IEnumerable<string> theirs)
    {
        static IEnumerable<string> Nets(IEnumerable<string> addresses) => addresses
            .Select(text => IPAddress.TryParse(text, out var address) ? address : null)
            .Where(address => address is { AddressFamily: AddressFamily.InterNetwork } && !IPAddress.IsLoopback(address) && address.GetAddressBytes()[0..2] is not [169, 254])
            .Select(address => string.Join('.', address!.GetAddressBytes()[..3]) + ".x");

        var mine = Nets(ours).ToHashSet(StringComparer.Ordinal);
        return Nets(theirs).FirstOrDefault(mine.Contains);
    }

    /// <summary>
    /// Step 4: the STUN server; skipped when the box is empty. One that does not answer fails only for two PCs without a
    /// common network (<paramref name="sameNetwork"/> false); on one network it is a warning and the closing line does
    /// not blame it.
    /// </summary>
    public static CheckStep Stun(string who, string? server, TimeSpan? answeredIn, bool sameNetwork)
    {
        if (string.IsNullOrEmpty(server))
        {
            return new CheckStep(true, $"Check: {who}: the STUN server is skipped: none is set, so only PCs on the same network connect");
        }

        return answeredIn is { } took
            ? new CheckStep(true, $"Check: {who}: the STUN server {DirectStory.PrintableName(server)} answered in {(int)Math.Round(took.TotalMilliseconds)} ms")
            : new CheckStep(sameNetwork, $"Check: {who}: the STUN server {DirectStory.PrintableName(server)} did not answer within {(int)StunWait.TotalSeconds} s: across the internet will not work; the same network still can", "check the STUN server in Settings, or put both PCs on one network", Warn: true);
    }

    /// <summary>Step 5: the connection now: online (for how long, which way), or the last reason and what comes next.</summary>
    public static CheckStep Connection(string who, TimeSpan? onlineFor, string? way, DirectStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (onlineFor is { } span)
        {
            return new CheckStep(true, $"Check: {who}: online for {DirectStory.Span(span)}{(way is null ? string.Empty : $", {way}")}");
        }

        var next = status.WaitsForOffer
            ? "this PC waits for its offer"
            : status.NextTry is { } due ? $"next try at {DirectStory.Clock(due)}" : "no try has ended yet";
        return new CheckStep(false, $"Check: {who}: not online; last: {status.LastLine ?? "nothing yet"}; {next}", "turn its direct connection on, and allow the program in Windows' firewall on both PCs");
    }

    /// <summary>
    /// The closing line (step 6): everything needed is there (online, or nothing failed), or the first step that failed
    /// and what to do about it. <paramref name="online"/>: the connection is online now, whatever a step said.
    /// </summary>
    public static CheckStep Closing(string who, IReadOnlyList<CheckStep> steps, bool online)
    {
        ArgumentNullException.ThrowIfNull(steps);
        return !online && steps.FirstOrDefault(step => !step.Passed) is { } failed
            ? new CheckStep(false, $"Check: {who}: not connected yet: {failed.Fix ?? "see the lines above"}")
            : new CheckStep(true, $"Check: {who}: everything needed is there");
    }

    private static string Age(DateTimeOffset? updated, DateTimeOffset now) =>
        updated is { } at ? $", updated {DirectStory.Span(now - at)} ago" : string.Empty;
}

/// <summary>The check's limits (plan 47 W3.2): one check at a time, at most one for a PC every 10 s.</summary>
public sealed class DirectCheckGate
{
    public static readonly TimeSpan PerPc = TimeSpan.FromSeconds(10);

    private readonly object _lock = new();
    private readonly Dictionary<string, DateTimeOffset> _checked = new(StringComparer.OrdinalIgnoreCase);
    private bool _running;

    /// <summary>Whether a check runs now (the button is greyed).</summary>
    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _running;
            }
        }
    }

    /// <summary>
    /// Starts a check of <paramref name="ids"/> at <paramref name="now"/>: the PCs it may check (none checked in the last
    /// 10 s); none at all while another check runs.
    /// </summary>
    public IReadOnlyList<string>? TryStart(IEnumerable<string> ids, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (_running)
            {
                return null;
            }

            var allowed = ids.Where(id => !_checked.TryGetValue(id, out var at) || now - at >= PerPc || at > now).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var id in allowed)
            {
                _checked[id] = now;
            }

            _running = allowed.Count > 0;
            return allowed;
        }
    }

    /// <summary>The check that ran has ended.</summary>
    public void Done()
    {
        lock (_lock)
        {
            _running = false;
        }
    }
}

/// <summary>
/// 立即重試's limit (review 65 Z1): at most one by-hand retry a PC every 10 s, the check's rule. Each retry that goes
/// writes an offer or a ready to the sync place and, on the offering side, asks the STUN server again, so clicks in a
/// row must not become a stream of them; the back-off is what a retry clears, so it cannot be the limit.
/// </summary>
public sealed class DirectRetryGate
{
    public static readonly TimeSpan PerPc = DirectCheckGate.PerPc;

    private readonly object _lock = new();
    private readonly Dictionary<string, DateTimeOffset> _asked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a by-hand retry of <paramref name="id"/> may go at <paramref name="now"/>: none went in the last 10 s (a
    /// clock set back does not hold it). One that may is counted from now; one that may not changes nothing.
    /// </summary>
    public bool TryTake(string id, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(id);
        lock (_lock)
        {
            if (_asked.TryGetValue(id, out var at) && now - at < PerPc && at <= now)
            {
                return false;
            }

            _asked[id] = now;
            return true;
        }
    }
}

/// <summary>Asks a STUN server once (plan 47 W3.2 step 4): how long it took to answer, or none.</summary>
public interface IStunProbe
{
    Task<TimeSpan?> AskAsync(string server, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>
/// One STUN binding request over UDP to the server the setting names (RFC 5389): the time until an answer with the same
/// transaction id came. What the answer says (this PC's outside address) is not read.
/// </summary>
public sealed class StunProbe : IStunProbe
{
    public const int DefaultPort = 3478;

    public async Task<TimeSpan?> AskAsync(string server, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(server);
        if (!TrySplit(server, out var host, out var port))
        {
            return null;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            var watch = Stopwatch.StartNew();
            var address = (await Dns.GetHostAddressesAsync(host, limit.Token).ConfigureAwait(false))
                .FirstOrDefault(candidate => candidate.AddressFamily == AddressFamily.InterNetwork)
                ?? (await Dns.GetHostAddressesAsync(host, limit.Token).ConfigureAwait(false)).FirstOrDefault();
            if (address is null)
            {
                return null;
            }

            using var udp = new UdpClient(address.AddressFamily);
            var request = Request(out var transaction);
            await udp.SendAsync(request, new IPEndPoint(address, port), limit.Token).ConfigureAwait(false);
            while (true)
            {
                var answer = await udp.ReceiveAsync(limit.Token).ConfigureAwait(false);
                if (IsAnswerTo(answer.Buffer, transaction))
                {
                    return watch.Elapsed;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException)
        {
            return null;
        }
    }

    /// <summary><c>host:port</c>, <c>host</c> (port 3478), or <c>[v6]:port</c>.</summary>
    public static bool TrySplit(string server, out string host, out int port)
    {
        host = server.Trim();
        port = DefaultPort;
        if (host.StartsWith(':'))
        {
            return false;
        }

        if (host.StartsWith('[') && host.IndexOf(']', StringComparison.Ordinal) is var close and > 0)
        {
            var rest = host[(close + 1)..];
            host = host[1..close];
            return rest.Length == 0 || (rest.StartsWith(':') && int.TryParse(rest[1..], out port) && port is > 0 and < 65536);
        }

        var colon = host.LastIndexOf(':');
        if (colon > 0 && host.IndexOf(':', StringComparison.Ordinal) == colon)
        {
            if (!int.TryParse(host[(colon + 1)..], out port) || port is <= 0 or >= 65536)
            {
                return false;
            }

            host = host[..colon];
        }

        return host.Length > 0;
    }

    /// <summary>A binding request: type 0x0001, no attributes, the magic cookie and a random 12-byte transaction id.</summary>
    public static byte[] Request(out byte[] transaction)
    {
        transaction = new byte[12];
        Random.Shared.NextBytes(transaction);
        var request = new byte[20];
        request[1] = 0x01;
        request[4] = 0x21;
        request[5] = 0x12;
        request[6] = 0xA4;
        request[7] = 0x42;
        transaction.CopyTo(request, 8);
        return request;
    }

    /// <summary>A binding success or error response that carries <paramref name="transaction"/>.</summary>
    public static bool IsAnswerTo(byte[] answer, byte[] transaction) =>
        answer is { Length: >= 20 }
        && ((answer[0] << 8) | answer[1]) is 0x0101 or 0x0111
        && answer.AsSpan(4, 4).SequenceEqual(new byte[] { 0x21, 0x12, 0xA4, 0x42 })
        && answer.AsSpan(8, 12).SequenceEqual(transaction);
}
