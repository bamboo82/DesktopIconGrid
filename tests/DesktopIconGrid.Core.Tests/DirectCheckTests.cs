using System.Net;
using System.Net.Sockets;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Tests;

/// <summary>檢查連線 (0.19.0 plan 47 W3.2): each step's line, the closing line, the two limits, and the STUN question.</summary>
public class DirectCheckTests
{
    private const string Who = "PP1 (e48334aa)";
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 11, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_sync_place_passes_when_written_and_cleaned_up()
    {
        var passed = DirectCheck.Place(Who, @"D:\Sync", TimeSpan.FromMilliseconds(123.4), null);
        var failed = DirectCheck.Place(Who, "Google Drive", TimeSpan.Zero, "the network is down");
        var none = DirectCheck.Place(Who, null, TimeSpan.Zero, null);

        Assert.Equal(@"Check: PP1 (e48334aa): the sync place (D:\Sync) can be written and cleaned up in 123 ms", passed.Line);
        Assert.True(passed.Passed);
        Assert.False(passed.IsWarning);
        Assert.Equal("Check: PP1 (e48334aa): the sync place (Google Drive) cannot be written: the network is down", failed.Line);
        Assert.False(failed.Passed);
        Assert.True(failed.IsWarning);
        Assert.Equal("wait for the sync place, or see Sync across PCs", failed.Fix);
        Assert.Equal("Check: PP1 (e48334aa): no sync place is set up", none.Line);
        Assert.False(none.Passed);
    }

    [Fact]
    public void This_pcs_card_is_there_with_its_age_or_not()
    {
        var card = new NeighborCard(new string('1', 32), "書房", ["192.168.1.20"], Now - TimeSpan.FromMinutes(3), "0.19.0");

        Assert.Equal("Check: PP1 (e48334aa): this PC's card is there, updated 3 min ago", DirectCheck.ThisCard(Who, card, Now).Line);
        Assert.Equal("Check: PP1 (e48334aa): this PC's card is not in the sync place", DirectCheck.ThisCard(Who, null, Now).Line);
        Assert.False(DirectCheck.ThisCard(Who, null, Now).Passed);
    }

    [Fact]
    public void The_other_pcs_card_tells_its_age_version_and_common_network()
    {
        var own = new NeighborCard(new string('1', 32), "書房", ["192.168.1.20", "10.0.0.4"], Now);
        var same = new NeighborCard(new string('e', 32), "PP1", ["192.168.1.31"], Now - TimeSpan.FromDays(2), "0.19.0");
        var apart = same with { Addresses = ["172.16.5.9"], Updated = Now - TimeSpan.FromSeconds(40) };
        var old = same with { Version = "0.18.0" };
        var unsaid = same with { Version = null };

        var sameStep = DirectCheck.OtherCard(Who, same, own, Now);
        Assert.True(sameStep.Passed);
        Assert.Equal("Check: PP1 (e48334aa): its card is there, updated 2 days ago, version 0.19.0; both are on 192.168.1.x", sameStep.Line);
        Assert.Equal("Check: PP1 (e48334aa): its card is there, updated 40 s ago, version 0.19.0; no common network: the connection has to go across the internet", DirectCheck.OtherCard(Who, apart, own, Now).Line);

        var oldStep = DirectCheck.OtherCard(Who, old, own, Now);
        Assert.False(oldStep.Passed);
        Assert.Equal("Check: PP1 (e48334aa): its card is there, updated 2 days ago, version 0.18.0: that PC's version has no direct connection", oldStep.Line);
        Assert.Equal("update the bar on that PC", oldStep.Fix);
        Assert.False(DirectCheck.OtherCard(Who, unsaid, own, Now).Passed);
        Assert.True(DirectCheck.OtherCard(Who, same with { Version = "0.19.1-beta" }, own, Now).Passed);

        var gone = DirectCheck.OtherCard(Who, null, own, Now);
        Assert.False(gone.Passed);
        Assert.Equal("Check: PP1 (e48334aa): its card is not in the sync place", gone.Line);
        Assert.Equal("start the bar on that PC, with its card shared", gone.Fix);
    }

    [Fact]
    public void A_common_network_leaves_out_loopback_link_local_and_ipv6()
    {
        Assert.Equal("192.168.1.x", DirectCheck.CommonNetwork(["127.0.0.1", "192.168.1.20"], ["192.168.1.31", "127.0.0.1"]));
        Assert.Null(DirectCheck.CommonNetwork(["127.0.0.1", "169.254.3.4"], ["127.0.0.1", "169.254.3.9"]));
        Assert.Null(DirectCheck.CommonNetwork(["fe80::1", "2001:db8::1"], ["fe80::2", "2001:db8::2"]));
        Assert.Null(DirectCheck.CommonNetwork(["not an address"], ["not an address"]));
        Assert.Null(DirectCheck.CommonNetwork([], ["10.0.0.1"]));
    }

    [Fact]
    public void The_stun_server_answers_is_skipped_or_warns()
    {
        var answered = DirectCheck.Stun(Who, "stun.l.google.com:19302", TimeSpan.FromMilliseconds(35), sameNetwork: false);
        Assert.Equal("Check: PP1 (e48334aa): the STUN server stun.l.google.com:19302 answered in 35 ms", answered.Line);
        Assert.True(answered.Passed);

        var skipped = DirectCheck.Stun(Who, null, null, sameNetwork: false);
        Assert.Equal("Check: PP1 (e48334aa): the STUN server is skipped: none is set, so only PCs on the same network connect", skipped.Line);
        Assert.True(skipped.Passed);

        var apart = DirectCheck.Stun(Who, "stun.example.org", null, sameNetwork: false);
        Assert.Equal("Check: PP1 (e48334aa): the STUN server stun.example.org did not answer within 5 s: across the internet will not work; the same network still can", apart.Line);
        Assert.False(apart.Passed);
        Assert.True(apart.IsWarning);

        var together = DirectCheck.Stun(Who, "stun.example.org", null, sameNetwork: true);
        Assert.True(together.Passed); // a warning that blocks nothing: the same network connects without it
        Assert.True(together.IsWarning);
    }

    [Fact]
    public void The_connection_says_how_long_and_which_way_or_why_not()
    {
        var online = DirectCheck.Connection(Who, TimeSpan.FromSeconds(148), "on the same network (192.168.1.20 ↔ 192.168.1.31)", new DirectStatus(null, false, null));
        Assert.Equal("Check: PP1 (e48334aa): online for 2 min 28 s, on the same network (192.168.1.20 ↔ 192.168.1.31)", online.Line);
        Assert.True(online.Passed);

        var due = Now + TimeSpan.FromMinutes(2);
        var waiting = DirectCheck.Connection(Who, null, null, new DirectStatus(due, false, "try 3: did not answer within 2 min: the offer was taken but no answer came back"));
        Assert.Equal($"Check: PP1 (e48334aa): not online; last: try 3: did not answer within 2 min: the offer was taken but no answer came back; next try at {DirectStory.Clock(due)}", waiting.Line);
        Assert.False(waiting.Passed);

        Assert.Equal("Check: PP1 (e48334aa): not online; last: nothing yet; this PC waits for its offer", DirectCheck.Connection(Who, null, null, new DirectStatus(null, true, null)).Line);
    }

    [Fact]
    public void The_closing_line_names_the_first_failure_and_its_fix()
    {
        var passed = new CheckStep(true, "a");
        var warned = new CheckStep(true, "b", "never said", Warn: true);
        var failedCard = new CheckStep(false, "c", "start the bar on that PC, with its card shared");
        var notOnline = new CheckStep(false, "d", "turn its direct connection on, and allow the program in Windows' firewall on both PCs");

        Assert.Equal("Check: PP1 (e48334aa): everything needed is there", DirectCheck.Closing(Who, [passed, warned, passed], online: false).Line);
        Assert.Equal("Check: PP1 (e48334aa): not connected yet: start the bar on that PC, with its card shared", DirectCheck.Closing(Who, [passed, warned, failedCard, notOnline], online: false).Line);
        Assert.Equal("Check: PP1 (e48334aa): not connected yet: turn its direct connection on, and allow the program in Windows' firewall on both PCs", DirectCheck.Closing(Who, [passed, notOnline], online: false).Line);
        Assert.True(DirectCheck.Closing(Who, [failedCard], online: true).Passed); // online now, whatever a step said
        Assert.False(DirectCheck.Closing(Who, [failedCard], online: false).Passed);
    }

    [Fact]
    public void One_check_at_a_time_and_a_pc_at_most_once_in_ten_seconds()
    {
        var gate = new DirectCheckGate();
        string[] both = ["aaaa", "bbbb"];

        Assert.Equal(both, gate.TryStart(both, Now));
        Assert.True(gate.IsRunning);
        Assert.Null(gate.TryStart(["cccc"], Now)); // one runs
        gate.Done();
        Assert.False(gate.IsRunning);

        Assert.Equal(["cccc"], gate.TryStart(["AAAA", "cccc"], Now + TimeSpan.FromSeconds(9)));
        gate.Done();
        Assert.Empty(gate.TryStart(["aaaa"], Now + TimeSpan.FromSeconds(9.9))!);
        Assert.False(gate.IsRunning); // nothing to check: nothing runs
        Assert.Equal(["aaaa", "bbbb"], gate.TryStart(both, Now + TimeSpan.FromSeconds(10)));
        gate.Done();
        Assert.Equal(["aaaa"], gate.TryStart(["aaaa"], Now - TimeSpan.FromHours(1))); // a clock set back does not hold it
    }

    [Fact]
    public void A_retry_by_hand_goes_at_most_once_in_ten_seconds_a_pc()
    {
        // Review 65 Z1: each retry that goes writes to the sync place and may ask the STUN server.
        var gate = new DirectRetryGate();

        Assert.Equal(TimeSpan.FromSeconds(10), DirectRetryGate.PerPc);
        Assert.True(gate.TryTake("aaaa", Now));
        Assert.False(gate.TryTake("aaaa", Now));
        Assert.False(gate.TryTake("AAAA", Now + TimeSpan.FromSeconds(9.9))); // the same PC however its id is written
        Assert.True(gate.TryTake("bbbb", Now + TimeSpan.FromSeconds(1))); // another PC has its own 10 s
        Assert.True(gate.TryTake("aaaa", Now + TimeSpan.FromSeconds(10))); // a refused click did not move the start
        Assert.False(gate.TryTake("aaaa", Now + TimeSpan.FromSeconds(19.9)));
        Assert.True(gate.TryTake("aaaa", Now + TimeSpan.FromSeconds(20)));
        Assert.True(gate.TryTake("bbbb", Now - TimeSpan.FromHours(1))); // a clock set back does not hold it
        Assert.False(gate.TryTake("bbbb", Now - TimeSpan.FromHours(1) + TimeSpan.FromSeconds(5)));
    }

    [Theory]
    [InlineData("stun.l.google.com:19302", "stun.l.google.com", 19302)]
    [InlineData("stun.example.org", "stun.example.org", 3478)]
    [InlineData(" 192.0.2.1:5000 ", "192.0.2.1", 5000)]
    [InlineData("[2001:db8::1]:3479", "2001:db8::1", 3479)]
    [InlineData("[2001:db8::1]", "2001:db8::1", 3478)]
    public void A_stun_server_is_split_into_host_and_port(string server, string host, int port)
    {
        Assert.True(StunProbe.TrySplit(server, out var splitHost, out var splitPort));
        Assert.Equal(host, splitHost);
        Assert.Equal(port, splitPort);
    }

    [Theory]
    [InlineData("host:abc")]
    [InlineData("host:0")]
    [InlineData("host:70000")]
    [InlineData(":3478")]
    [InlineData("[::1]x")]
    public void A_stun_server_that_is_not_one_is_refused(string server) => Assert.False(StunProbe.TrySplit(server, out _, out _));

    [Fact]
    public void Only_an_answer_to_the_request_counts()
    {
        var request = StunProbe.Request(out var transaction);
        var answer = (byte[])request.Clone();
        answer[0] = 0x01;
        answer[1] = 0x01;
        var other = (byte[])answer.Clone();
        other[19] ^= 0xff;

        Assert.Equal(20, request.Length);
        Assert.Equal(0x0001, (request[0] << 8) | request[1]);
        Assert.True(StunProbe.IsAnswerTo(answer, transaction));
        Assert.False(StunProbe.IsAnswerTo(other, transaction));
        Assert.False(StunProbe.IsAnswerTo(request, transaction)); // a request is no answer
        Assert.False(StunProbe.IsAnswerTo(answer[..19], transaction));
    }

    [Fact]
    public async Task A_stun_server_on_this_pc_is_timed_and_a_silent_one_is_not()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)server.Client.LocalEndPoint!).Port;
        var answering = Task.Run(async () =>
        {
            var request = await server.ReceiveAsync();
            var answer = request.Buffer.ToArray();
            answer[1] = 0x01;
            answer[0] = 0x01;
            await server.SendAsync(answer, request.RemoteEndPoint);
        });

        var took = await new StunProbe().AskAsync($"127.0.0.1:{port}", TimeSpan.FromSeconds(5), CancellationToken.None);
        await answering;
        Assert.NotNull(took);
        Assert.True(took < TimeSpan.FromSeconds(5));

        using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var silentPort = ((IPEndPoint)silent.Client.LocalEndPoint!).Port;
        Assert.Null(await new StunProbe().AskAsync($"127.0.0.1:{silentPort}", TimeSpan.FromMilliseconds(300), CancellationToken.None));
    }
}
