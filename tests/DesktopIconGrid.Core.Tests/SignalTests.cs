using System.Text;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Tests;

/// <summary>0.19.0 plan 44 WP2: the signal messages through the sync place, and the rules a message from another PC must pass.</summary>
public sealed class SignalTests : IDisposable
{
    /// <summary>A data-only offer as the engine writes it (the plan's spike).</summary>
    internal const string Sdp =
        "v=0\r\no=- 45644 0 IN IP4 127.0.0.1\r\ns=sipsorcery\r\nt=0 0\r\na=group:BUNDLE 0\r\n"
        + "m=application 40730 UDP/DTLS/SCTP webrtc-datachannel\r\nc=IN IP4 192.0.2.2\r\na=ice-ufrag:AIQI\r\na=ice-pwd:FXQLWIVUZNCETSLVQFYUGIFR\r\n"
        + "a=fingerprint:sha-256 FE:04:39:E0:25:80:FF:CC:E4:73:94:93:F0:B2:61:EB:73:C1:68:B6:97:3C:1D:DB:7C:4E:09:C8:F0:EB:FE:69\r\n"
        + "a=setup:actpass\r\na=candidate:2808241884 1 udp 2113937663 192.0.2.2 40730 typ host generation 0\r\na=end-of-candidates\r\n"
        + "a=mid:0\r\na=sctp-port:5000\r\na=max-message-size:262144\r\n";

    // Low offers to High (its id sorts lower); High only answers.
    private static readonly string Low = new('1', 32);
    private static readonly string High = new('e', 32);
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow; // a sync folder's files carry the real clock's times

    private readonly string _sync = Directory.CreateTempSubdirectory("dig-signal-").FullName;

    public void Dispose() => Directory.Delete(_sync, recursive: true);

    private static bool AnyCard(string id) => true;

    private static byte[] Json(string from, string to, string session, string kind, string sdp, DateTimeOffset created) =>
        SignalMessages.Serialize(new SignalMessage(from, to, session, kind switch { "offer" => SignalKind.Offer, "ready" => SignalKind.Ready, _ => SignalKind.Answer }, sdp, created));

    private static SignalMessage? ReadAt(string to, byte[] bytes, string from, string session, out SignalProblem problem, Func<string, bool>? hasCard = null) =>
        SignalMessages.Read(SignalMessages.FileName(from, session), bytes, to, hasCard ?? AnyCard, Now, out problem);

    [Fact]
    public void The_lower_id_offers_and_the_other_only_answers()
    {
        Assert.True(SignalMessages.Offers(Low, High));
        Assert.False(SignalMessages.Offers(High, Low));
        Assert.True(SignalMessages.Offers(Low.ToUpperInvariant(), High)); // case ignored
        Assert.False(SignalMessages.Offers(Low, Low));
    }

    [Fact]
    public void A_message_round_trips_and_its_name_says_its_sender_and_session()
    {
        var session = SignalMessages.NewSession();
        Assert.True(FolderInbox.IsDeviceId(session));
        Assert.NotEqual(session, SignalMessages.NewSession());
        var read = ReadAt(High, Json(Low, High, session, "offer", Sdp, Now.AddMinutes(-1)), Low, session, out var problem);
        Assert.Equal(SignalProblem.None, problem);
        Assert.Equal(new SignalMessage(Low, High, session, SignalKind.Offer, Sdp, Now.AddMinutes(-1)), read);
        Assert.Equal((Low, session), SignalMessages.NameOf(SignalMessages.FileName(Low.ToUpperInvariant(), session)));
        foreach (var name in new[] { "x.json", Low + ".json", Low + "-" + session + ".json.part", Low + "_" + session + ".json", "zz" + Low[2..] + "-" + session + ".json" })
        {
            Assert.Null(SignalMessages.NameOf(name));
        }
    }

    [Fact]
    public void Hostile_messages_are_dropped_with_the_reason()
    {
        var s = SignalMessages.NewSession();
        var other = SignalMessages.NewSession();
        var third = new string('5', 32);
        var cases = new (byte[] Bytes, string FileFrom, string FileSession, SignalProblem Problem, Func<string, bool>? HasCard)[]
        {
            (new byte[SignalMessages.MaxBytes + 1], Low, s, SignalProblem.TooLarge, null),
            (Encoding.UTF8.GetBytes("not json"), Low, s, SignalProblem.NotJson, null),
            (Encoding.UTF8.GetBytes("{\"from\":\"" + Low + "\"}"), Low, s, SignalProblem.NotJson, null),
            (Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Json(Low, High, s, "offer", Sdp, Now)).Replace("\"offer\"", "\"call\"")), Low, s, SignalProblem.NotJson, null),
            (Json(Low, third, s, "offer", Sdp, Now), Low, s, SignalProblem.WrongIds, null), // not to this PC
            (Json(third, High, s, "offer", Sdp, Now), Low, s, SignalProblem.WrongIds, null), // not the file's sender
            (Json(Low, High, other, "offer", Sdp, Now), Low, s, SignalProblem.WrongIds, null), // not the file's session
            (Json(High, High, s, "offer", Sdp, Now), High, s, SignalProblem.WrongIds, null), // from this PC itself
            (Json("not-a-device-id-not-a-device-id!", High, s, "offer", Sdp, Now), Low, s, SignalProblem.WrongIds, null),
            (Json(Low, High, s, "offer", Sdp, Now), Low, s, SignalProblem.NoCard, _ => false), // removed, or shares nothing
            (Json(Low, High, s, "offer", Sdp, Now.AddMinutes(-11)), Low, s, SignalProblem.TooOld, null),
            (Json(Low, High, s, "offer", Sdp, Now.AddMinutes(11)), Low, s, SignalProblem.TooOld, null), // from the future
            (Json(Low, High, s, "offer", Sdp.Replace("m=application", "m=audio"), Now), Low, s, SignalProblem.BadSdp, null),
            (Json(Low, High, s, "offer", Sdp + "m=audio 9 UDP/TLS/RTP/SAVPF 111\r\n", Now), Low, s, SignalProblem.BadSdp, null),
            (Json(Low, High, s, "offer", Sdp + "m=application 9 UDP/DTLS/SCTP webrtc-datachannel\r\n", Now), Low, s, SignalProblem.BadSdp, null),
            (Json(Low, High, s, "offer", Sdp.Replace("a=fingerprint:sha-256 FE:04", "a=fingerprint:sha-256 ZZ:04"), Now), Low, s, SignalProblem.BadSdp, null),
            (Json(Low, High, s, "offer", Sdp.Replace("a=fingerprint:", "a=fingerprints:"), Now), Low, s, SignalProblem.BadSdp, null),
            (Json(Low, High, s, "offer", Sdp.Replace("a=fingerprint:sha-256 FE:04:39:E0:", "a=fingerprint:sha-1 "), Now), Low, s, SignalProblem.BadSdp, null), // SHA-1, 20 pairs (review 59 S4)
            (Json(Low, High, s, "offer", Sdp.Replace("a=fingerprint:sha-256 FE:04:39:E0:", "a=fingerprint:sha-256 "), Now), Low, s, SignalProblem.BadSdp, null), // 28 pairs
            (Json(Low, High, s, "offer", Sdp.Replace("a=fingerprint:sha-256", "a=fingerprint:sha-384"), Now), Low, s, SignalProblem.BadSdp, null), // 32 pairs for SHA-384
            (Json(Low, High, s, "offer", Sdp.Replace("s=sipsorcery", "s=sip\u0007sorcery"), Now), Low, s, SignalProblem.BadSdp, null),
            (Json(Low, High, s, "offer", Sdp.Replace("UDP/DTLS/SCTP", "UDP/RTP"), Now), Low, s, SignalProblem.BadSdp, null),
            (Json(Low, High, s, "offer", "hello", Now), Low, s, SignalProblem.BadSdp, null),
        };

        foreach (var (bytes, fileFrom, fileSession, expected, hasCard) in cases)
        {
            Assert.Null(ReadAt(High, bytes, fileFrom, fileSession, out var problem, hasCard));
            Assert.Equal(expected, problem);
        }

        // An offer from the PC that should answer: High never offers to Low.
        Assert.Null(ReadAt(Low, Json(High, Low, s, "offer", Sdp, Now), High, s, out var wrongWay));
        Assert.Equal(SignalProblem.Unexpected, wrongWay);
        // A file that is not named as a message is not one.
        Assert.Null(SignalMessages.Read("notes.json", Json(Low, High, s, "offer", Sdp, Now), High, AnyCard, Now, out var unnamed));
        Assert.Equal(SignalProblem.WrongIds, unnamed);
    }

    [Fact]
    public async Task An_offer_and_its_answer_go_through_a_sync_folder_and_are_deleted_by_their_addressees()
    {
        var place = new FolderSignals(_sync);
        var low = new SignalDesk(Low);
        var high = new SignalDesk(High);

        var offer = low.Offer(High, Sdp, Now);
        await place.WriteAsync(offer, CancellationToken.None);
        Assert.True(low.IsWaiting);
        Assert.Equal(offer.Session, low.Waiting(High));
        Assert.True(File.Exists(Path.Combine(_sync, "signal", High, SignalMessages.FileName(Low, offer.Session))));

        var got = Assert.Single(await high.LookAsync(place, AnyCard, Now.AddSeconds(2), CancellationToken.None));
        Assert.Equal(offer, got);
        Assert.Empty(Directory.GetFiles(place.FolderOf(High))); // read, so deleted
        Assert.Empty(await high.LookAsync(place, AnyCard, Now.AddSeconds(3), CancellationToken.None));

        var answer = high.Answer(got, Sdp, Now.AddSeconds(3));
        await place.WriteAsync(answer, CancellationToken.None);
        var back = Assert.Single(await low.LookAsync(place, AnyCard, Now.AddSeconds(4), CancellationToken.None));
        Assert.Equal((SignalKind.Answer, offer.Session, High), (back.Kind, back.Session, back.From));
        Assert.False(low.IsWaiting);
        Assert.Empty(Directory.GetFiles(place.FolderOf(Low)));
        Assert.True(Directory.Exists(place.FolderOf(High))); // nobody deletes a PC's folder
    }

    [Fact]
    public async Task An_answer_is_taken_only_for_the_session_this_PC_offered_and_still_waits_on()
    {
        var place = new FolderSignals(_sync);
        var low = new SignalDesk(Low);
        var offer = low.Offer(High, Sdp, Now);

        // An answer in another session, then one from a PC this one did not offer to: dropped and deleted.
        await place.WriteAsync(new SignalMessage(High, Low, SignalMessages.NewSession(), SignalKind.Answer, Sdp, Now), CancellationToken.None);
        var stranger = new string('f', 32);
        await place.WriteAsync(new SignalMessage(stranger, Low, offer.Session, SignalKind.Answer, Sdp, Now), CancellationToken.None);
        Assert.Empty(await low.LookAsync(place, AnyCard, Now, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(place.FolderOf(Low)));
        Assert.True(low.IsWaiting);

        // The offer waits two minutes, then it has failed and its answer is no longer taken.
        Assert.Empty(low.Expired(Now.AddSeconds(119)));
        Assert.Equal([offer], low.Expired(Now.AddMinutes(2)));
        await place.WriteAsync(new SignalMessage(High, Low, offer.Session, SignalKind.Answer, Sdp, Now.AddMinutes(2)), CancellationToken.None);
        Assert.Empty(await low.LookAsync(place, AnyCard, Now.AddMinutes(2), CancellationToken.None));
    }

    [Fact]
    public async Task A_look_deletes_what_is_older_than_ten_minutes_reads_sixteen_at_most_and_answers_only_the_newest_offer_of_a_PC()
    {
        var place = new FolderSignals(_sync);
        var high = new SignalDesk(High);
        var folder = place.FolderOf(High);

        // A message left long ago: deleted unread.
        var old = new SignalMessage(Low, High, SignalMessages.NewSession(), SignalKind.Offer, Sdp, Now.AddMinutes(-30));
        await place.WriteAsync(old, CancellationToken.None);
        File.SetLastWriteTimeUtc(Path.Combine(folder, SignalMessages.FileName(Low, old.Session)), Now.AddMinutes(-30).UtcDateTime);
        // Other files there are not the program's: left alone.
        File.WriteAllText(Path.Combine(folder, "readme.txt"), "x");

        // Twenty offers from twenty PCs that offer to this one (their ids sort lower), each written just now.
        var senders = Enumerable.Range(0, 20).Select(i => (i + 1).ToString("x2") + new string('0', 30)).ToList();
        foreach (var sender in senders)
        {
            await place.WriteAsync(new SignalMessage(sender, High, SignalMessages.NewSession(), SignalKind.Offer, Sdp, Now), CancellationToken.None);
        }

        var first = await high.LookAsync(place, AnyCard, Now, CancellationToken.None);
        Assert.Equal(SignalMessages.MaxPerLook, first.Count);
        Assert.False(File.Exists(Path.Combine(folder, SignalMessages.FileName(Low, old.Session))));
        Assert.True(File.Exists(Path.Combine(folder, "readme.txt")));
        Assert.Equal(4, Directory.GetFiles(folder, "*.json").Length);
        Assert.Equal(4, (await high.LookAsync(place, AnyCard, Now, CancellationToken.None)).Count);

        // A PC that tried twice before this look: only its newest offer is taken.
        var first1 = new SignalMessage(Low, High, SignalMessages.NewSession(), SignalKind.Offer, Sdp, Now.AddSeconds(-30));
        var second = new SignalMessage(Low, High, SignalMessages.NewSession(), SignalKind.Offer, Sdp, Now.AddSeconds(-5));
        await place.WriteAsync(first1, CancellationToken.None);
        await place.WriteAsync(second, CancellationToken.None);
        Assert.Equal([second], await high.LookAsync(place, AnyCard, Now, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(folder, "*.json"));
    }

    [Fact]
    public async Task A_sync_folder_that_is_not_there_is_a_failed_look_and_nothing_is_made_there()
    {
        var gone = Path.Combine(_sync, "gone");
        var place = new FolderSignals(gone);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => place.ListAsync(High, CancellationToken.None));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => place.WriteAsync(new SignalMessage(Low, High, SignalMessages.NewSession(), SignalKind.Offer, Sdp, Now), CancellationToken.None));
        Assert.False(Directory.Exists(gone));
    }

    [Fact]
    public async Task On_Drive_the_messages_go_under_the_apps_folder_and_a_look_reads_and_deletes_them()
    {
        var drive = new MemoryDrive();
        var place = new DriveSignals(drive, "someone@example.com");
        var low = new SignalDesk(Low);
        var high = new SignalDesk(High);
        var at = DateTimeOffset.UnixEpoch.AddSeconds(30); // the memory drive's clock

        Assert.Empty(await place.ListAsync(High, CancellationToken.None)); // nothing made by a look
        Assert.Equal(0, drive.Count);

        var offer = low.Offer(High, Sdp, at);
        await place.WriteAsync(offer, CancellationToken.None);
        var signal = drive.IdOf("app", "signal");
        var highFolder = drive.IdOf(signal, High);
        Assert.Equal(SignalMessages.FileName(Low, offer.Session), Assert.Single(await drive.ListChildrenAsync(highFolder, CancellationToken.None)).Name);

        Assert.Equal(offer, Assert.Single(await high.LookAsync(place, AnyCard, at, CancellationToken.None)));
        Assert.Empty(await drive.ListChildrenAsync(highFolder, CancellationToken.None));

        await place.WriteAsync(high.Answer(offer, Sdp, at), CancellationToken.None);
        Assert.Equal(SignalKind.Answer, Assert.Single(await low.LookAsync(place, AnyCard, at, CancellationToken.None)).Kind);
        Assert.Single(drive.FoldersNamed("app", "signal"));

        // A folder deleted on Drive is looked up again, not written into blindly.
        drive.Remove(highFolder);
        await Assert.ThrowsAsync<DriveException>(() => place.WriteAsync(low.Offer(High, Sdp, at), CancellationToken.None));
        await place.WriteAsync(low.Offer(High, Sdp, at), CancellationToken.None);
        Assert.Single(await place.ListAsync(High, CancellationToken.None));
    }

    [Fact]
    public void A_failed_try_waits_1_2_5_then_15_minutes_for_that_PC_and_a_good_one_starts_over()
    {
        var backOff = new DirectBackOff();
        var start = new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc);
        Assert.True(backOff.IsDue(High, start));
        Assert.True(backOff.Failed(High, start));
        Assert.False(backOff.IsDue(High, start.AddSeconds(50)));
        Assert.True(backOff.IsDue(High, start.AddMinutes(1)));
        Assert.True(backOff.IsDue(Low, start)); // another PC is not held back
        Assert.False(backOff.Failed(High, start.AddMinutes(1)));
        Assert.False(backOff.IsDue(High, start.AddMinutes(2.5)));
        Assert.True(backOff.IsDue(High, start.AddMinutes(3)));
        backOff.Failed(High, start.AddMinutes(3));
        Assert.True(backOff.IsDue(High, start.AddMinutes(8)));
        backOff.Failed(High, start.AddMinutes(8));
        backOff.Failed(High, start.AddMinutes(23));
        Assert.False(backOff.IsDue(High, start.AddMinutes(37)));
        Assert.True(backOff.IsDue(High, start.AddMinutes(38)));
        backOff.Reset(High);
        Assert.True(backOff.IsDue(High, start.AddMinutes(23)));
    }

    [Fact]
    public void A_ready_has_no_SDP_comes_only_from_the_PC_that_answers_and_passes_the_other_rules()
    {
        var s = SignalMessages.NewSession();
        var ready = ReadAt(Low, Json(High, Low, s, "ready", string.Empty, Now), High, s, out var problem);
        Assert.Equal(SignalProblem.None, problem);
        Assert.Equal((SignalKind.Ready, High, Low, s, string.Empty), (ready!.Kind, ready.From, ready.To, ready.Session, ready.Sdp));
        Assert.Contains("\"sdp\":\"\"", Encoding.UTF8.GetString(Json(High, Low, s, "ready", Sdp, Now)), StringComparison.Ordinal); // never written with one

        // Without the field at all: taken.
        var bare = $$"""{"from":"{{High}}","to":"{{Low}}","session":"{{s}}","kind":"ready","created":"{{Now:O}}"}""";
        Assert.NotNull(ReadAt(Low, Encoding.UTF8.GetBytes(bare), High, s, out problem));

        // With an SDP: dropped, as is a ready from the PC that offers, one without a card, an old one, and one not to this PC.
        var withSdp = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Json(High, Low, s, "offer", Sdp, Now)).Replace("\"offer\"", "\"ready\"", StringComparison.Ordinal));
        Assert.Null(ReadAt(Low, withSdp, High, s, out problem));
        Assert.Equal(SignalProblem.BadSdp, problem);
        Assert.Null(ReadAt(High, Json(Low, High, s, "ready", string.Empty, Now), Low, s, out problem));
        Assert.Equal(SignalProblem.Unexpected, problem);
        Assert.Null(ReadAt(Low, Json(High, Low, s, "ready", string.Empty, Now), High, s, out problem, _ => false));
        Assert.Equal(SignalProblem.NoCard, problem);
        Assert.Null(ReadAt(Low, Json(High, Low, s, "ready", string.Empty, Now.AddMinutes(-11)), High, s, out problem));
        Assert.Equal(SignalProblem.TooOld, problem);
        Assert.Null(ReadAt(Low, Json(High, new string('f', 32), s, "ready", string.Empty, Now), High, s, out problem));
        Assert.Equal(SignalProblem.WrongIds, problem);
        Assert.Null(ReadAt(Low, new byte[SignalMessages.MaxBytes + 1], High, s, out problem));
        Assert.Equal(SignalProblem.TooLarge, problem);
    }

    [Fact]
    public async Task A_new_ready_takes_back_the_one_before_so_at_most_one_waits_and_the_offerer_takes_it_once()
    {
        var place = new FolderSignals(_sync);
        var high = new SignalDesk(High);
        var low = new SignalDesk(Low);
        var (first, none) = high.Ready(Low, Now);
        Assert.Null(none);
        await place.WriteAsync(first, CancellationToken.None);
        var (second, before) = high.Ready(Low, Now.AddSeconds(1));
        Assert.Equal(first, before);
        await place.WithdrawAsync(before!, CancellationToken.None);
        await place.WriteAsync(second, CancellationToken.None);
        Assert.Equal([Path.Combine(place.FolderOf(Low), SignalMessages.FileName(High, second.Session))], Directory.GetFiles(place.FolderOf(Low)));

        Assert.Equal(second, Assert.Single(await low.LookAsync(place, AnyCard, Now.AddSeconds(2), CancellationToken.None)));
        Assert.False(low.IsWaiting); // a ready is no offer of this PC's
        await place.WriteAsync(second, CancellationToken.None); // put back: the same session is not taken again
        Assert.Empty(await low.LookAsync(place, AnyCard, Now.AddSeconds(3), CancellationToken.None));
        Assert.Equal([second], high.TakeReadies());
        Assert.Empty(high.TakeReadies());
    }

    [Fact]
    public async Task An_offer_put_back_after_it_was_answered_changes_nothing_and_a_new_session_starts_over()
    {
        var place = new FolderSignals(_sync);
        var low = new SignalDesk(Low);
        var high = new SignalDesk(High);
        var offer = low.Offer(High, Sdp, Now);
        await place.WriteAsync(offer, CancellationToken.None);
        var got = Assert.Single(await high.LookAsync(place, AnyCard, Now.AddSeconds(1), CancellationToken.None));
        await place.WriteAsync(high.Answer(got, Sdp, Now.AddSeconds(1)), CancellationToken.None);
        Assert.Single(await low.LookAsync(place, AnyCard, Now.AddSeconds(2), CancellationToken.None));

        // The same file again (a sync client restoring it, a copy of an old folder): read, deleted, dropped (review 59 S1).
        await place.WriteAsync(offer, CancellationToken.None);
        Assert.Empty(await high.LookAsync(place, AnyCard, Now.AddMinutes(9), CancellationToken.None));
        Assert.Empty(Directory.GetFiles(place.FolderOf(High)));
        // The same answer again: dropped too.
        await place.WriteAsync(high.Answer(got, Sdp, Now.AddSeconds(1)), CancellationToken.None);
        Assert.Empty(await low.LookAsync(place, AnyCard, Now.AddSeconds(30), CancellationToken.None));

        // A new session from the same PC is a new try.
        var again = low.Offer(High, Sdp, Now.AddMinutes(1));
        await place.WriteAsync(again, CancellationToken.None);
        Assert.Equal(again, Assert.Single(await high.LookAsync(place, AnyCard, Now.AddMinutes(1), CancellationToken.None)));
    }

    [Fact]
    public void A_ready_starts_that_PCs_back_off_over_at_most_once_a_minute()
    {
        var backOff = new DirectBackOff();
        var start = new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc);
        backOff.Failed(High, start);
        backOff.Failed(High, start.AddMinutes(1));
        Assert.False(backOff.IsDue(High, start.AddMinutes(1.5)));

        Assert.True(backOff.Ready(High, start.AddMinutes(1.5)));
        Assert.True(backOff.IsDue(High, start.AddMinutes(1.5)));
        backOff.Failed(High, start.AddMinutes(1.5));
        Assert.False(backOff.Ready(High, start.AddMinutes(2.4))); // within the minute: read and dropped
        Assert.False(backOff.IsDue(High, start.AddMinutes(2.4)));
        Assert.True(backOff.Ready(Low, start.AddMinutes(2.4))); // another PC has its own minute
        Assert.True(backOff.Ready(High, start.AddMinutes(2.5)));
        Assert.True(backOff.IsDue(High, start.AddMinutes(2.5)));
    }

    [Fact]
    public void After_failed_connections_the_answerers_readies_go_at_1_2_and_5_minutes_and_a_card_change_starts_over()
    {
        // Review 60 T1: two PCs that cannot reach each other do not try every minute.
        var readies = new DirectReadies();
        var start = new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc);
        static bool Any(string id) => true;
        readies.Now(Low);
        Assert.Equal([Low], readies.Take(Any, start)); // at the start: at once
        Assert.Empty(readies.Take(Any, start));

        var failedAt = start;
        foreach (var wait in new[] { 1, 2, 5 })
        {
            readies.Failed(Low, failedAt);
            Assert.Empty(readies.Take(Any, failedAt.AddMinutes(wait).AddSeconds(-6)));
            var due = failedAt.AddMinutes(wait);
            Assert.Equal([Low], readies.Take(Any, due));
            Assert.Empty(readies.Take(Any, due.AddMinutes(30))); // once for each failure
            failedAt = due.AddSeconds(40); // the next try failed 40 s after that ready
        }

        // A card that changed, the switch, an address change: at once, and the count starts over.
        readies.Failed(Low, failedAt);
        readies.Now(Low);
        Assert.Equal([Low], readies.Take(Any, failedAt));
        readies.Failed(Low, failedAt);
        Assert.Empty(readies.Take(Any, failedAt.AddSeconds(50)));
        Assert.Equal([Low], readies.Take(Any, failedAt.AddMinutes(1)));

        // A connection that came online starts it over too; one that is due while a try runs here is dropped.
        readies.Failed(Low, failedAt);
        readies.Online(Low);
        readies.Failed(Low, failedAt.AddMinutes(10));
        Assert.Equal([Low], readies.Take(Any, failedAt.AddMinutes(11)));
        readies.Failed(Low, failedAt.AddMinutes(20));
        Assert.Empty(readies.Take(_ => false, failedAt.AddMinutes(22)));
        Assert.Empty(readies.Take(Any, failedAt.AddMinutes(40)));
    }

    [Fact]
    public void At_most_eight_PCs_are_connected_to_the_first_by_name()
    {
        var cards = Enumerable.Range(0, 10)
            .Select(i => new NeighborCard((i + 1).ToString("x2") + new string('a', 30), "PC " + (char)('J' - i), [], Now))
            .Append(new NeighborCard(High, "Aaa (this PC)", [], Now))
            .ToList();
        var peers = DirectBackOff.Peers(cards, High);
        Assert.Equal(DirectBackOff.MaxPeers, peers.Count);
        Assert.Equal(["PC A", "PC B", "PC C", "PC D", "PC E", "PC F", "PC G", "PC H"], peers.Select(card => card.Name));
    }
}
