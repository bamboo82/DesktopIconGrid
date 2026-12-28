using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DesktopIconGrid.Core.Sync.Direct;
using DesktopIconGrid.Services;

namespace DesktopIconGrid.App.Tests;

/// <summary>
/// 0.19.0 plan 44 WP1: two links in one process over this machine's own address, the offer and answer handed across as
/// the sync place would hand them. Who the other PC is rests on the engine refusing a certificate that does not match the
/// fingerprint in the SDP, so that is shown both ways here. After the parallel tests, as the other tests with real links:
/// beside them, in the run's first seconds, the first link sometimes did not open within its 20 s (runs 341, 356, 360).
/// </summary>
[Collection(WpfWindowsCollection.Name)]
public sealed partial class PeerLinkTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    [GeneratedRegex(@"(a=fingerprint:sha-256 )([0-9A-F]{2})")]
    private static partial Regex Fingerprint();

    /// <summary>The SDP with its fingerprint's first byte changed, as a file changed on its way would be.</summary>
    internal static string ChangeFingerprint(string sdp)
    {
        var changed = Fingerprint().Replace(sdp, match => match.Groups[1].Value + (match.Groups[2].Value == "00" ? "11" : "00"), 1);
        Assert.NotEqual(sdp, changed);
        return changed;
    }

    private sealed class Watched : IDisposable
    {
        public Watched()
        {
            Link = new PeerLink(new PeerLinkOptions(null));
            Link.Opened += (_, _) => Opened.TrySetResult();
            Link.Closed += (_, _) => Closed.TrySetResult();
            Link.MessageReceived += (_, message) => Messages.Writer.TryWrite(message);
        }

        public PeerLink Link { get; }

        public TaskCompletionSource Opened { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public System.Threading.Channels.Channel<PeerMessage> Messages { get; } = System.Threading.Channels.Channel.CreateUnbounded<PeerMessage>();

        public void Dispose() => Link.Dispose();
    }

    private static async Task<(string Offer, string Answer)> Connect(Watched offerer, Watched answerer, Func<string, string>? changeOffer = null, Func<string, string>? changeAnswer = null)
    {
        var offer = await offerer.Link.OfferAsync(CancellationToken.None);
        var answer = await answerer.Link.AnswerAsync((changeOffer ?? (sdp => sdp))(offer), CancellationToken.None);
        offerer.Link.TakeAnswer((changeAnswer ?? (sdp => sdp))(answer));
        return (offer, answer);
    }

    [Fact]
    public async Task Two_links_open_and_carry_text_and_a_5_MB_file_whole_and_a_close_reaches_the_other_end()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var offerer = new Watched();
        using var answerer = new Watched();
        var (offer, answer) = await Connect(offerer, answerer);
        Assert.True(SignalMessages.IsDataOnly(offer) && SignalMessages.IsDataOnly(answer)); // the engine's SDP passes WP2's rule
        Assert.Contains("a=end-of-candidates", offer, StringComparison.Ordinal); // whole: every candidate in it
        await Task.WhenAll(offerer.Opened.Task, answerer.Opened.Task).WaitAsync(Wait);
        Assert.True(offerer.Link.IsOpen && answerer.Link.IsOpen);

        offerer.Link.Send("{\"type\":\"hello\"}");
        var hello = await answerer.Messages.Reader.ReadAsync().AsTask().WaitAsync(Wait);
        Assert.Equal("{\"type\":\"hello\"}", hello.Text);
        answerer.Link.Send("{\"type\":\"hello\",\"back\":true}");
        Assert.Equal("{\"type\":\"hello\",\"back\":true}", (await offerer.Messages.Reader.ReadAsync().AsTask().WaitAsync(Wait)).Text);

        // 5 MB in messages of 16 KB, holding back while more than 1 MB waits (the plan's file protocol).
        const int Size = 5 * 1024 * 1024;
        var bytes = RandomNumberGenerator.GetBytes(Size);
        var sending = Task.Run(async () =>
        {
            for (var offset = 0; offset < Size; offset += 16 * 1024)
            {
                while (offerer.Link.BufferedAmount > 1024 * 1024)
                {
                    await Task.Delay(5);
                }

                offerer.Link.Send(bytes, offset, Math.Min(16 * 1024, Size - offset));
            }
        });
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var received = 0;
        while (received < Size)
        {
            var message = await answerer.Messages.Reader.ReadAsync().AsTask().WaitAsync(Wait);
            Assert.NotNull(message.Bytes);
            Assert.True(message.Bytes.Length <= 16 * 1024);
            hash.AppendData(message.Bytes);
            received += message.Bytes.Length;
        }

        await sending.WaitAsync(Wait);
        Assert.Equal(Size, received);
        Assert.Equal(SHA256.HashData(bytes), hash.GetHashAndReset());

        offerer.Link.Close();
        await Task.WhenAll(offerer.Closed.Task, answerer.Closed.Task).WaitAsync(TimeSpan.FromSeconds(45));
        Assert.False(offerer.Link.IsOpen || answerer.Link.IsOpen);
    }

    [Fact]
    public async Task An_answer_whose_fingerprint_was_changed_never_opens()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var offerer = new Watched();
        using var answerer = new Watched();
        await Connect(offerer, answerer, changeAnswer: ChangeFingerprint);
        await offerer.Closed.Task.WaitAsync(Wait); // the offerer's DTLS check fails: the connection closes
        Assert.False(offerer.Opened.Task.IsCompleted);
        Assert.False(offerer.Link.IsOpen);
        await Task.Delay(1000);
        Assert.False(answerer.Opened.Task.IsCompleted); // nor does a channel open on the other side
    }

    [Fact]
    public async Task An_offer_whose_fingerprint_was_changed_never_opens()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var offerer = new Watched();
        using var answerer = new Watched();
        await Connect(offerer, answerer, changeOffer: ChangeFingerprint);
        await answerer.Closed.Task.WaitAsync(Wait); // the answerer's DTLS check fails
        Assert.False(answerer.Opened.Task.IsCompleted);
        await Task.Delay(1000);
        Assert.False(offerer.Opened.Task.IsCompleted);
        Assert.False(offerer.Link.IsOpen);
    }

    [Fact]
    public async Task An_offer_that_is_not_SDP_is_refused()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var answerer = new Watched();
        await Assert.ThrowsAnyAsync<Exception>(() => answerer.Link.AnswerAsync("v=0\r\nnot an offer", CancellationToken.None));
        Assert.False(answerer.Link.IsOpen);
    }
}
