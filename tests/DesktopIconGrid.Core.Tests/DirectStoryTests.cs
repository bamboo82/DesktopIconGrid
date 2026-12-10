using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Tests;

/// <summary>
/// The direct connection's story in the log (0.19.0 plan 47 WP1): what each side writes, in order, with a clock that is
/// moved by hand and connections in memory whose engine steps are told by the test.
/// </summary>
public class DirectStoryTests
{
    private static readonly string Lower = new('1', 32);
    private static readonly string Higher = new('e', 32);

    private readonly AppLog _log;
    private readonly DirectStory _story;
    private DateTimeOffset _now = new(2026, 12, 10, 11, 0, 0, TimeSpan.Zero);

    public DirectStoryTests()
    {
        _log = new AppLog(capacity: 1000, clock: () => _now);
        _story = new DirectStory(() => _now, id => id == Higher ? "PP1" : id == Lower ? "書房" : null, _log);
    }

    [Fact]
    public void The_offering_side_tells_its_try_from_the_offer_to_the_next_try()
    {
        _story.Settings(null, @"D:\Sync", "stun.l.google.com:19302", Lower, [Higher]);
        var (link, _) = MemoryPeerLink.Pair();
        var number = _story.Begin(Higher, link);
        link.Take(new PeerLinkStep(PeerLinkStepKind.Gathering));
        _now += TimeSpan.FromSeconds(0.3);
        link.Take(new PeerLinkStep(PeerLinkStepKind.Address) { Text = "host", Local = "192.168.1.20" });
        link.Take(new PeerLinkStep(PeerLinkStepKind.Gathered) { OnThisNetwork = 2, FromStun = 1 });
        _story.Offered(Higher, number, "1a2b3c4d5e6f708192a3b4c5d6e7f801");
        _now += TimeSpan.FromSeconds(40);
        _story.Arrived(Higher, SignalKind.Answer, _now - TimeSpan.FromSeconds(38));
        link.Take(new PeerLinkStep(PeerLinkStepKind.Checking));
        _now += TimeSpan.FromSeconds(2.1);
        link.Take(new PeerLinkStep(PeerLinkStepKind.Connected) { Local = "192.168.1.20", Remote = "192.168.1.31", SameNetwork = true });
        _story.ChannelOpen(Higher);
        _story.Online(Higher);
        Assert.Equal("on the same network (192.168.1.20 ↔ 192.168.1.31)", _story.ConnectedWay(Higher));
        _now += TimeSpan.FromSeconds(148);
        Assert.Equal(TimeSpan.FromSeconds(148), _story.OnlineFor(Higher));
        _story.Offline(Higher, DirectEnd.KeepAliveLost);
        var due = _now + TimeSpan.FromMinutes(1);
        _story.NextTry(Higher, due, 1);

        Assert.Equal(1, number);
        Assert.Equal(
            [
                @"The direct connection is on: this PC (11111111) is reached through D:\Sync; STUN server: stun.l.google.com:19302",
                "PP1 (eeeeeeee): this PC offers (its id is lower)",
                "PP1 (eeeeeeee): try 1: gathering this PC's addresses",
                "PP1 (eeeeeeee): try 1: addresses gathered after 0.3 s: 2 on this network, 1 from the STUN server, 0 relayed",
                "PP1 (eeeeeeee): try 1: offer written to the sync place (session 1a2b3c4d)",
                "PP1 (eeeeeeee): its answer arrived 38.0 s after it was written there: the sync place is slow, the connection waits on it",
                "PP1 (eeeeeeee): try 1: trying the address pairs after 40.3 s",
                "PP1 (eeeeeeee): try 1: connected after 42.4 s, on the same network (192.168.1.20 ↔ 192.168.1.31)",
                "PP1 (eeeeeeee): try 1: the channel is open after 42.4 s",
                "PP1 (eeeeeeee) is online: try 1, its hello came after 42.4 s",
                "PP1 (eeeeeeee) is offline after 2 min 28 s: no keep-alive answer for 60 s",
                $"PP1 (eeeeeeee): next try at {DirectStory.Clock(due)} (in 1 min; 1st wait)",
            ],
            Lines(LogLevel.Info));
        Assert.Contains("PP1 (eeeeeeee): try 1: address gathered: host 192.168.1.20", Lines(LogLevel.Debug));
        Assert.Null(_story.OnlineFor(Higher));
        Assert.Null(_story.ConnectedWay(Higher));
        var status = _story.StatusOf(Higher);
        Assert.Equal(due, status.NextTry);
        Assert.False(status.WaitsForOffer);
        Assert.Equal("is offline after 2 min 28 s: no keep-alive answer for 60 s", status.LastLine);
    }

    [Fact]
    public void The_answering_side_tells_its_try_and_then_waits_for_the_offer()
    {
        _story.Settings(null, "Google Drive", string.Empty, Higher, [Lower]);
        _story.Arrived(Lower, SignalKind.Offer, _now - TimeSpan.FromSeconds(3));
        var (_, link) = MemoryPeerLink.Pair();
        var number = _story.Begin(Lower, link);
        _now += TimeSpan.FromSeconds(0.1);
        link.Take(new PeerLinkStep(PeerLinkStepKind.Gathered) { OnThisNetwork = 1 });
        _story.Answered(Lower, number, "abcdef0123456789abcdef0123456789");
        link.Take(new PeerLinkStep(PeerLinkStepKind.Checking));
        _now += TimeSpan.FromSeconds(29.9);
        link.Take(new PeerLinkStep(PeerLinkStepKind.Failed));
        _story.TryEnded(Lower, DirectEnd.NetworkLost);
        _story.WaitsForOffer(Lower);
        _story.WaitsForOffer(Lower); // said once while it stays so

        Assert.Equal(
            [
                "The direct connection is on: this PC (eeeeeeee) is reached through Google Drive; STUN server: none (only PCs on the same network connect)",
                "書房 (11111111): this PC waits for its offer (its id is higher)",
                "書房 (11111111): its offer arrived 3.0 s after it was written there",
                "書房 (11111111): try 1: addresses gathered after 0.1 s: 1 on this network, 0 from the STUN server, 0 relayed",
                "書房 (11111111): try 1: its offer answered through the sync place (session abcdef01)",
                "書房 (11111111): try 1: trying the address pairs after 0.1 s",
                "書房 (11111111): try 1: the connection failed after 30.0 s (network path lost)",
                "書房 (11111111): try 1 ended: the connection failed (network path lost)",
                "書房 (11111111): waits for its offer",
            ],
            Lines(LogLevel.Info));
        var status = _story.StatusOf(Lower);
        Assert.True(status.WaitsForOffer);
        Assert.Null(status.NextTry);
        Assert.Equal("try 1 ended: the connection failed (network path lost)", status.LastLine);
    }

    [Fact]
    public void An_offer_not_answered_says_whether_it_was_taken()
    {
        var (link, _) = MemoryPeerLink.Pair();
        _story.Begin(Higher, link);
        _story.NoAnswer(Higher, TimeSpan.FromMinutes(2), offerStillThere: true);
        _story.Begin(Higher, link);
        _story.NoAnswer(Higher, TimeSpan.FromMinutes(2), offerStillThere: false);
        _story.NoAnswer(Higher, TimeSpan.FromMinutes(2), offerStillThere: null);

        Assert.Equal(
            [
                "PP1 (eeeeeeee): try 1: did not answer within 2 min: the offer was not taken: the other PC is not running, its switch is off, or the sync place has not carried it yet",
                "PP1 (eeeeeeee): try 2: did not answer within 2 min: the offer was taken but no answer came back",
                "PP1 (eeeeeeee): try 2: did not answer within 2 min: whether the offer was taken could not be told",
            ],
            Lines(LogLevel.Info));
        Assert.Equal("try 2: did not answer within 2 min: whether the offer was taken could not be told", _story.StatusOf(Higher).LastLine);
    }

    [Fact]
    public void A_message_from_the_future_or_too_old_says_the_clocks_differ()
    {
        _story.Arrived(Higher, SignalKind.Answer, _now + TimeSpan.FromSeconds(90));
        _story.Arrived(Higher, SignalKind.Ready, _now - TimeSpan.FromMinutes(15));
        _story.Arrived(Higher, SignalKind.Ready, _now - TimeSpan.FromSeconds(12));

        Assert.Equal(
            [
                "PP1 (eeeeeeee): its answer arrived; the clocks of the two PCs differ by about 90 s",
                "PP1 (eeeeeeee): its word that it is here arrived; the clocks of the two PCs differ by about 900 s",
                "PP1 (eeeeeeee): its word that it is here arrived 12.0 s after it was written there",
            ],
            Lines(LogLevel.Info));
    }

    [Fact]
    public void An_idle_minute_writes_nothing()
    {
        _story.Settings(null, @"D:\Sync", null, Lower, [Higher]);
        var due = _now + TimeSpan.FromMinutes(5);
        _story.NextTry(Higher, due, 3);
        var before = Lines(LogLevel.Debug).Count;

        _now += TimeSpan.FromMinutes(1);
        _story.Settings(null, @"D:\Sync", null, Lower, [Higher]);
        _story.NextTry(Higher, due, 3);
        _story.StatusOf(Higher);
        _story.OnlineFor(Higher);

        Assert.Equal(before, Lines(LogLevel.Debug).Count);
    }

    [Fact]
    public void The_settings_are_told_again_only_when_they_change()
    {
        _story.Settings("the switch is off", null, null, Lower, []);
        _story.Settings("the switch is off", null, null, Lower, []);
        _story.Settings(null, @"D:\Sync", null, Lower, []);
        _story.Settings(null, @"D:\Sync", null, Lower, [Higher]);

        Assert.Equal(
            [
                "The direct connection is off: the switch is off",
                @"The direct connection is on: this PC (11111111) is reached through D:\Sync; STUN server: none (only PCs on the same network connect)",
                "No other PC has a card in the sync place yet: nothing to connect to",
                @"The direct connection is on: this PC (11111111) is reached through D:\Sync; STUN server: none (only PCs on the same network connect)",
                "PP1 (eeeeeeee): this PC offers (its id is lower)",
            ],
            Lines(LogLevel.Info));
    }

    [Fact]
    public void An_old_link_says_nothing_once_a_new_try_began()
    {
        var (old, _) = MemoryPeerLink.Pair();
        var (fresh, _) = MemoryPeerLink.Pair();
        _story.Begin(Higher, old);
        _story.Begin(Higher, fresh);
        old.Take(new PeerLinkStep(PeerLinkStepKind.ClosedThere));
        fresh.Take(new PeerLinkStep(PeerLinkStepKind.Connected) { Local = "203.0.113.5", Remote = "198.51.100.7" });

        Assert.Equal(["PP1 (eeeeeeee): try 2: connected after 0.0 s, across the internet (through the STUN server's addresses: 203.0.113.5 ↔ 198.51.100.7)"], Lines(LogLevel.Debug));
    }

    [Fact]
    public void A_pc_is_named_by_its_card_made_printable_or_by_its_id_alone()
    {
        var story = new DirectStory(() => _now, id => id == Lower ? "書房\u202e\n" + new string('x', 60) : null, _log);

        Assert.Equal($"書房{new string('x', 38)} (11111111)", story.Who(Lower));
        Assert.Equal("eeeeeeee", story.Who(Higher));
        Assert.Equal(string.Empty, DirectStory.PrintableName("\u200b\t"));
    }

    [Theory]
    [InlineData(0, "0 s")]
    [InlineData(40, "40 s")]
    [InlineData(148, "2 min 28 s")]
    [InlineData(120, "2 min")]
    [InlineData(3900, "1 h 5 min")]
    [InlineData(86400, "1 day")]
    [InlineData(172800 + 3600, "2 days")]
    public void Spans_are_in_whole_units(int seconds, string expected) => Assert.Equal(expected, DirectStory.Span(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(1, "1st")]
    [InlineData(2, "2nd")]
    [InlineData(3, "3rd")]
    [InlineData(4, "4th")]
    [InlineData(11, "11th")]
    [InlineData(12, "12th")]
    [InlineData(13, "13th")]
    [InlineData(21, "21st")]
    public void Waits_are_counted_in_ordinals(int n, string expected) => Assert.Equal(expected, DirectStory.Ordinal(n));

    [Fact]
    public void Every_end_has_words_of_its_own()
    {
        var words = Enum.GetValues<DirectEnd>().Select(DirectStory.Words).ToList();

        Assert.Equal(words.Count, words.Distinct().Count());
        Assert.Equal("the other PC closed it", DirectStory.Words(DirectEnd.ClosedThere));
        Assert.Equal("its card is gone", DirectStory.Words(DirectEnd.CardGone));
        Assert.Equal("the switch was turned off", DirectStory.Words(DirectEnd.SwitchedOff));
        Assert.Equal("the sync place changed", DirectStory.Words(DirectEnd.PlaceChanged));
        Assert.Equal("the program is closing", DirectStory.Words(DirectEnd.Closing));
    }

    [Fact]
    public void A_link_tells_why_it_ended_before_it_closes()
    {
        var (a, b) = MemoryPeerLink.Pair();
        var seen = new List<string>();
        b.StepTaken += (_, step) => seen.Add(step.Kind.ToString());
        b.Closed += (_, _) => seen.Add("closed");
        a.Close();

        Assert.Equal(["ClosedThere", "closed"], seen);
    }

    private List<string> Lines(LogLevel least) =>
        _log.Snapshot().Where(entry => entry.Category == "Direct" && entry.Level >= least).Select(entry => entry.Message).ToList();
}
