using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Tests;

/// <summary>0.19.0 plan 44 WP3: the hello first, Online, the keep-alive, and what closes a connection.</summary>
public sealed class DirectPeerTests
{
    private static readonly string Low = new('1', 32);
    private static readonly string High = new('e', 32);
    private static readonly string Session = new('5', 32);

    private DateTimeOffset _now = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);

    private (DirectPeer Low, DirectPeer High, MemoryPeerLink LowLink, MemoryPeerLink HighLink) Pair(string? highSession = null)
    {
        var (a, b) = MemoryPeerLink.Pair();
        var low = new DirectPeer(a, Low, High, Session, _now.AddSeconds(60), () => _now, "0.19.0");
        var high = new DirectPeer(b, High, Low, highSession ?? Session, _now.AddSeconds(60), () => _now, "0.19.0");
        return (low, high, a, b);
    }

    [Fact]
    public void Both_send_hello_first_and_are_online_when_the_others_passed()
    {
        var (low, high, lowLink, highLink) = Pair();
        var changes = 0;
        low.OnlineChanged += (_, _) => changes++;
        Assert.False(low.IsOnline);

        lowLink.Open();
        Assert.True(low.IsOnline && high.IsOnline);
        Assert.Equal(1, changes);
        Assert.Equal("0.19.0", low.PeerVersion);
        var hello = System.Text.Json.Nodes.JsonNode.Parse(lowLink.Sent[0].Text!)!;
        Assert.Equal(("hello", Low, Session, "0.19.0"), ((string?)hello["type"], (string?)hello["id"], (string?)hello["session"], (string?)hello["version"]));
        Assert.Single(highLink.Sent);

        // After the hello: messages are passed on, keep-alives are not.
        var passed = new List<PeerMessage>();
        high.MessageReceived += (_, message) => passed.Add(message);
        Assert.True(low.Send("{\"type\":\"file\"}"));
        Assert.True(low.Send([1, 2, 3], 0, 3));
        lowLink.Send("{\"type\":\"ping\"}");
        Assert.Equal(2, passed.Count);
        Assert.Equal("{\"type\":\"file\"}", passed[0].Text);
        Assert.Equal([1, 2, 3], passed[1].Bytes);

        // A close at one end: both go offline once.
        var closed = 0;
        high.Closed += (_, _) => closed++;
        low.Close();
        Assert.False(low.IsOnline || high.IsOnline);
        Assert.Equal(2, changes);
        Assert.Equal(1, closed);
        Assert.False(low.Send("late"));
    }

    [Theory]
    [InlineData("{\"type\":\"file\",\"name\":\"a\"}")] // not a hello first
    [InlineData("{\"type\":\"hello\",\"id\":\"eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee\",\"session\":\"55555555555555555555555555555555\"}")] // the receiver's own id
    [InlineData("{\"type\":\"hello\",\"id\":\"11111111111111111111111111111111\",\"session\":\"66666666666666666666666666666666\"}")] // another session
    [InlineData("{\"type\":\"hello\",\"id\":11,\"session\":\"55555555555555555555555555555555\"}")]
    [InlineData("hello")]
    [InlineData("")]
    public void Anything_but_the_expected_hello_first_closes_the_connection(string first)
    {
        var (_, high, lowLink, highLink) = Pair();
        lowLink.Open();
        var (a, b) = MemoryPeerLink.Pair();
        var peer = new DirectPeer(b, High, Low, Session, _now.AddSeconds(60), () => _now, "0.19.0");
        a.Open();
        a.Send(first);
        Assert.False(peer.IsOnline);
        Assert.True(peer.IsClosed);
        Assert.True(high.IsOnline); // the good pair is not touched
        Assert.NotNull(highLink);
    }

    [Fact]
    public void Bytes_or_a_long_text_before_the_hello_close_it()
    {
        var (a, b) = MemoryPeerLink.Pair();
        var peer = new DirectPeer(b, High, Low, Session, _now.AddSeconds(60), () => _now, "0.19.0");
        a.Open();
        a.Send([1, 2], 0, 2);
        Assert.True(peer.IsClosed);

        (a, b) = MemoryPeerLink.Pair();
        peer = new DirectPeer(b, High, Low, Session, _now.AddSeconds(60), () => _now, "0.19.0");
        a.Open();
        a.Send("{\"type\":\"hello\",\"id\":\"" + Low + "\",\"session\":\"" + Session + "\",\"pad\":\"" + new string('x', DirectPeer.MaxHelloBytes) + "\"}");
        Assert.True(peer.IsClosed);
    }

    [Fact]
    public void A_session_that_differs_between_the_two_ends_never_comes_online()
    {
        var (low, high, lowLink, _) = Pair(highSession: new string('6', 32));
        lowLink.Open();
        Assert.False(low.IsOnline || high.IsOnline);
        Assert.True(low.IsClosed && high.IsClosed);
    }

    [Fact]
    public void A_keep_alive_goes_every_20_seconds_and_60_seconds_of_silence_close_it()
    {
        var (low, high, lowLink, highLink) = Pair();
        lowLink.Open();
        var sentBefore = lowLink.Sent.Count;

        _now = _now.AddSeconds(19);
        low.Tick();
        Assert.Equal(sentBefore, lowLink.Sent.Count);
        _now = _now.AddSeconds(1);
        low.Tick();
        Assert.Equal("{\"type\":\"ping\"}", lowLink.Sent[^1].Text);

        // Both keep each other alive while both tick.
        for (var i = 0; i < 10; i++)
        {
            _now = _now.AddSeconds(20);
            low.Tick();
            high.Tick();
        }

        Assert.True(low.IsOnline && high.IsOnline);

        // The high side goes silent (it hangs): after 60 s without a word the low side closes.
        for (var i = 0; i < 3; i++)
        {
            _now = _now.AddSeconds(20);
            low.Tick();
        }

        Assert.True(low.IsClosed);
        Assert.False(high.IsOnline);
        Assert.NotNull(highLink);
    }

    [Fact]
    public void A_connection_not_online_by_its_deadline_is_closed()
    {
        var (a, _) = MemoryPeerLink.Pair();
        var peer = new DirectPeer(a, Low, High, Session, _now.AddSeconds(60), () => _now, "0.19.0");
        _now = _now.AddSeconds(59);
        peer.Tick();
        Assert.False(peer.IsClosed);
        _now = _now.AddSeconds(1);
        peer.Tick();
        Assert.True(peer.IsClosed);
    }

    [Fact]
    public async Task Clearing_this_PCs_folder_deletes_every_message_there_and_forgets_its_offers()
    {
        var sync = Directory.CreateTempSubdirectory("dig-signal-clear-").FullName;
        try
        {
            var place = new FolderSignals(sync);
            var desk = new SignalDesk(High);
            desk.Offer(new string('f', 32), "v=0", DateTimeOffset.UtcNow);
            await place.WriteAsync(new SignalMessage(Low, High, SignalMessages.NewSession(), SignalKind.Offer, SignalTests.Sdp, DateTimeOffset.UtcNow), CancellationToken.None);
            await place.WriteAsync(new SignalMessage(Low, High, SignalMessages.NewSession(), SignalKind.Offer, SignalTests.Sdp, DateTimeOffset.UtcNow), CancellationToken.None);
            await desk.ClearAsync(place, CancellationToken.None);
            Assert.Empty(Directory.GetFiles(place.FolderOf(High)));
            Assert.False(desk.IsWaiting);
        }
        finally
        {
            Directory.Delete(sync, recursive: true);
        }
    }
}
