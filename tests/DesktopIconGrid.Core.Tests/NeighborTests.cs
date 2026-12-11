using System.Net;
using System.Text;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Core.Tests;

/// <summary>0.18.0 plan 42 WP1: each PC's card in the sync place, its addresses, and how cards are written and read.</summary>
public sealed class NeighborTests : IDisposable
{
    private const string Me = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Laptop = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Office = "cccccccccccccccccccccccccccccccc";

    private static readonly DateTimeOffset Noon = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private readonly string _sync = Directory.CreateTempSubdirectory("dig-neighbors-").FullName;

    public void Dispose() => Directory.Delete(_sync, recursive: true);

    private string CardPath(string id) => Path.Combine(_sync, NeighborCards.FolderName, NeighborCards.FileName(id));

    private void Plant(string fileName, string json)
    {
        Directory.CreateDirectory(Path.Combine(_sync, NeighborCards.FolderName));
        File.WriteAllText(Path.Combine(_sync, NeighborCards.FolderName, fileName), json);
    }

    private static string Json(string id, string name, params string[] addresses) =>
        $$"""{"id":"{{id}}","name":{{System.Text.Json.JsonSerializer.Serialize(name)}},"addresses":[{{string.Join(",", addresses.Select(a => System.Text.Json.JsonSerializer.Serialize(a)))}}],"updated":"2026-12-01T08:00:00Z","version":"0.18.0"}""";

    private static AddressCandidate Up(string address, bool temporary = false) => new(IPAddress.Parse(address), true, false, false, temporary);

    // ----- addresses -----

    [Fact]
    public void Addresses_are_IPv4_first_without_link_local_loopback_tunnels_temporary_or_down_interfaces()
    {
        var chosen = NeighborAddresses.Choose(
        [
            Up("2001:db8::1"),
            Up("192.168.1.10"),
            Up("169.254.3.4"),
            Up("fe80::1"),
            Up("fd12:3456::7"),
            Up("2001:db8::99", temporary: true),
            new AddressCandidate(IPAddress.Parse("10.0.0.5"), InterfaceUp: false, Loopback: false, Tunnel: false),
            new AddressCandidate(IPAddress.Loopback, true, Loopback: true, Tunnel: false),
            new AddressCandidate(IPAddress.Parse("2001:0:1::1"), true, false, Tunnel: true),
            Up("192.168.1.10"),
        ]);

        Assert.Equal(["192.168.1.10", "2001:db8::1", "fd12:3456::7"], chosen);
    }

    [Theory]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.9", true)]
    [InlineData("8.8.8.8", true)]
    [InlineData("169.254.1.1", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("224.0.0.251", false)]
    [InlineData("2606:4700::1", true)]
    [InlineData("fc00::1", true)]
    [InlineData("fd00::5", true)]
    [InlineData("fe80::1", false)]
    [InlineData("::1", false)]
    [InlineData("ff02::1", false)]
    [InlineData("fec0::1", false)]
    public void Which_addresses_may_be_on_a_card(string address, bool counts) =>
        Assert.Equal(counts, NeighborAddresses.Counts(IPAddress.Parse(address)));

    [Fact]
    public void At_most_eight_addresses()
    {
        var many = Enumerable.Range(1, 12).Select(i => Up($"192.168.0.{i}"));
        Assert.Equal(NeighborCards.MaxAddresses, NeighborAddresses.Choose(many).Count);
    }

    [Fact]
    public void Within_each_family_an_interface_with_a_gateway_comes_first_and_the_limit_counts_after_that()
    {
        AddressCandidate Virtual(string address) => new(IPAddress.Parse(address), true, false, false);
        AddressCandidate Real(string address) => new(IPAddress.Parse(address), true, false, false, HasGateway: true);
        var candidates = Enumerable.Range(1, 8).Select(i => Virtual($"172.20.0.{i}")) // WSL, Docker, Hyper-V first in Windows' list
            .Append(Virtual("fd00::99"))
            .Append(Real("2001:db8::1"))
            .Append(Real("192.168.1.10"))
            .Append(Real("192.168.1.11"));

        var chosen = NeighborAddresses.Choose(candidates);

        Assert.Equal(NeighborCards.MaxAddresses, chosen.Count);
        Assert.Equal(["192.168.1.10", "192.168.1.11", "172.20.0.1", "172.20.0.2"], chosen.Take(4));
        Assert.DoesNotContain("2001:db8::1", chosen); // IPv4 first still: the eight are filled before IPv6
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("fe80::1")]
    [InlineData("::ffff:10.0.0.1")]
    public void A_cards_address_this_PC_would_not_give_is_dropped_on_reading(string address)
    {
        var card = NeighborCards.Read(NeighborCards.FileName(Laptop), Encoding.UTF8.GetBytes(Json(Laptop, "Laptop", address, "192.168.1.20")), out _);

        Assert.Equal(["192.168.1.20"], card!.Addresses);
        Assert.Equal(["192.168.1.20"], NeighborCards.Make(Laptop, "Laptop", [address, "192.168.1.20"], Noon, null).Addresses); // and on writing
    }

    // ----- one card -----

    [Fact]
    public void A_card_reads_back_as_it_was_written()
    {
        var card = NeighborCards.Make(Me.ToUpperInvariant(), "  Study  ", ["192.168.1.10", "fd00::5"], Noon.ToOffset(TimeSpan.FromHours(8)), "0.18.0");

        var read = NeighborCards.Read(NeighborCards.FileName(Me), NeighborCards.Serialize(card), out var problem);

        Assert.Equal(NeighborCardProblem.None, problem);
        Assert.Equal((Me, "Study", Noon, "0.18.0"), (read!.Id, read.Name, read.Updated!.Value, read.Version));
        Assert.Equal(["192.168.1.10", "fd00::5"], read.Addresses);
        Assert.Equal(TimeSpan.Zero, read.Updated.Value.Offset);
        Assert.True(read.SaysTheSameAs(card));
    }

    [Fact]
    public void A_card_whose_id_is_not_its_file_name_or_not_a_device_id_is_not_taken()
    {
        Assert.Null(NeighborCards.Read(NeighborCards.FileName(Laptop), Encoding.UTF8.GetBytes(Json(Office, "Office")), out var problem));
        Assert.Equal(NeighborCardProblem.WrongId, problem);
        Assert.Null(NeighborCards.Read("notes.json", Encoding.UTF8.GetBytes(Json(Office, "Office")), out problem));
        Assert.Equal(NeighborCardProblem.WrongId, problem);
        Assert.Null(NeighborCards.Read("xyz.json", Encoding.UTF8.GetBytes(Json("xyz", "Office")), out problem));
        Assert.Equal(NeighborCardProblem.WrongId, problem);
    }

    [Fact]
    public void A_card_that_is_too_large_or_not_JSON_is_not_taken()
    {
        Assert.Null(NeighborCards.Read(NeighborCards.FileName(Laptop), new byte[NeighborCards.MaxBytes + 1], out var problem));
        Assert.Equal(NeighborCardProblem.TooLarge, problem);
        Assert.Null(NeighborCards.Read(NeighborCards.FileName(Laptop), "{ not json"u8, out problem));
        Assert.Equal(NeighborCardProblem.NotJson, problem);
        Assert.Null(NeighborCards.Read(NeighborCards.FileName(Laptop), "null"u8, out problem));
        Assert.Equal(NeighborCardProblem.NotJson, problem);
    }

    [Fact]
    public void Addresses_are_taken_only_as_they_parse_and_written_back_from_the_parsed_value()
    {
        var json = Json(Laptop, "Laptop", "192.168.001.020", "10.1", " 192.168.1.20 ", " fd00:0:0::5 ", "evil.example.com", "192.168.1.20; rm -rf", "", "fd00::5", "FD00::5");

        var card = NeighborCards.Read(NeighborCards.FileName(Laptop), Encoding.UTF8.GetBytes(json), out _);

        Assert.Equal(["192.168.1.20", "fd00::5"], card!.Addresses); // octal and short IPv4 forms are not taken
    }

    [Fact]
    public void A_name_is_trimmed_cut_to_sixty_and_one_not_shown_as_written_is_the_ids_start()
    {
        Assert.Equal("Laptop", NeighborCards.NameFitToShow("  Laptop \t", Laptop));
        Assert.Equal(60, NeighborCards.NameFitToShow(new string('x', 90), Laptop).Length);
        Assert.Equal("bbbbbbbb", NeighborCards.NameFitToShow("Lap‮top", Laptop));
        Assert.Equal("bbbbbbbb", NeighborCards.NameFitToShow("Lap\ntop", Laptop));
        Assert.Equal("bbbbbbbb", NeighborCards.NameFitToShow("   ", Laptop));
        Assert.Equal("bbbbbbbb", NeighborCards.NameFitToShow(null, Laptop));
        Assert.Equal("書房的電腦", NeighborCards.NameFitToShow("書房的電腦", Laptop));
    }

    // ----- whether the PC receives (0.20.0 plan 51 WP3) -----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_cards_receives_reads_back_as_it_was_written(bool receives)
    {
        var card = NeighborCards.Make(Me, "Study", ["192.168.1.10"], Noon, "0.20.0", receives);

        var bytes = NeighborCards.Serialize(card);
        var read = NeighborCards.Read(NeighborCards.FileName(Me), bytes, out var problem);

        Assert.Equal(NeighborCardProblem.None, problem);
        Assert.Equal(receives, read!.Receives);
        Assert.Contains($"\"receives\": {(receives ? "true" : "false")}", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.Equal(card, read with { Addresses = card.Addresses }); // the list is another instance; all else is equal
    }

    [Fact]
    public void A_card_that_does_not_say_has_no_receives_and_writes_none()
    {
        var old = NeighborCards.Read(NeighborCards.FileName(Laptop), Encoding.UTF8.GetBytes(Json(Laptop, "Laptop", "192.168.1.20")), out var problem);
        Assert.Equal(NeighborCardProblem.None, problem);
        Assert.Null(old!.Receives); // a card from 0.18.0 or 0.19.0

        var bytes = NeighborCards.Serialize(NeighborCards.Make(Me, "Study", [], Noon, "0.20.0"));
        Assert.DoesNotContain("receives", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("1")]
    [InlineData("null")]
    [InlineData("{\"on\":true}")]
    [InlineData("[true]")]
    public void A_receives_that_is_not_true_or_false_is_not_known_and_the_card_is_still_taken(string value)
    {
        var json = Json(Laptop, "Laptop", "192.168.1.20").TrimEnd('}') + ",\"receives\":" + value + ",\"later\":1}";

        var card = NeighborCards.Read(NeighborCards.FileName(Laptop), Encoding.UTF8.GetBytes(json), out var problem);

        Assert.Equal(NeighborCardProblem.None, problem);
        Assert.Equal(("Laptop", (bool?)null), (card!.Name, card.Receives));
        Assert.Equal(["192.168.1.20"], card.Addresses); // what comes after the field is read too
    }

    /// <summary>The card as 0.18.0 and 0.19.0 read it: these five members, System.Text.Json's web defaults (unknown ones skipped).</summary>
    private sealed class StoredBefore020
    {
        public string? Id { get; set; }

        public string? Name { get; set; }

        public List<string?>? Addresses { get; set; }

        public DateTimeOffset? Updated { get; set; }

        public string? Version { get; set; }
    }

    [Fact]
    public void A_reader_before_0_20_0_reads_a_card_with_receives_as_before()
    {
        // NeighborCards.Read is unchanged since 0.18.0 (cd91b83) but for the field: Deserialize<Stored> with these options.
        var bytes = NeighborCards.Serialize(NeighborCards.Make(Me, "Study", ["192.168.1.10", "fd00::5"], Noon, "0.20.0", receives: false));
        var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true };

        var old = System.Text.Json.JsonSerializer.Deserialize<StoredBefore020>(bytes, options);

        Assert.Equal((Me, "Study", "0.20.0", Noon), (old!.Id, old.Name, old.Version, old.Updated!.Value));
        Assert.Equal(["192.168.1.10", "fd00::5"], old.Addresses!);
        Assert.True(bytes.Length < NeighborCards.MaxBytes);
    }

    [Fact]
    public async Task A_change_of_receiving_alone_writes_the_card_again_keeping_its_time()
    {
        var place = new FolderNeighbors(_sync);
        var sharing = new NeighborSharing();
        Assert.True(await sharing.ShareAsync(place, NeighborCards.Make(Me, "Study", ["192.168.1.10"], Noon, "0.20.0", receives: false), default));

        Assert.False(await sharing.ShareAsync(place, NeighborCards.Make(Me, "Study", ["192.168.1.10"], Noon.AddHours(1), "0.20.0", receives: false), default));
        Assert.True(await sharing.ShareAsync(place, NeighborCards.Make(Me, "Study", ["192.168.1.10"], Noon.AddHours(2), "0.20.0", receives: true), default));
        var card = NeighborCards.Read(NeighborCards.FileName(Me), File.ReadAllBytes(CardPath(Me)), out _);
        Assert.Equal((true, Noon), (card!.Receives, card.Updated!.Value)); // the time says when the name or the addresses changed

        Assert.False(await sharing.ShareAsync(place, NeighborCards.Make(Me, "Study", ["192.168.1.10"], Noon.AddHours(3), "0.20.0"), default)); // not known: kept
        Assert.True(await sharing.ShareAsync(place, NeighborCards.Make(Me, "Den", ["192.168.1.10"], Noon.AddHours(4), "0.20.0", receives: true), default));
        Assert.Equal(Noon.AddHours(4), NeighborCards.Read(NeighborCards.FileName(Me), File.ReadAllBytes(CardPath(Me)), out _)!.Updated!.Value);
    }

    [Fact]
    public async Task A_card_from_before_0_20_0_is_written_once_with_receives_at_the_first_start()
    {
        Plant(NeighborCards.FileName(Me), Json(Me, "Study", "192.168.1.10")); // written by 0.19.0, with its time and version
        var place = new FolderNeighbors(_sync);
        var sharing = new NeighborSharing();

        Assert.True(await sharing.ShareAsync(place, NeighborCards.Make(Me, "Study", ["192.168.1.10"], Noon, "0.20.0", receives: true), default));
        var card = NeighborCards.Read(NeighborCards.FileName(Me), File.ReadAllBytes(CardPath(Me)), out _);
        Assert.Equal((true, "0.20.0", new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero)), (card!.Receives, card.Version, card.Updated!.Value));
        Assert.False(await sharing.ShareAsync(place, NeighborCards.Make(Me, "Study", ["192.168.1.10"], Noon.AddHours(1), "0.20.0", receives: true), default));
    }

    [Fact]
    public async Task The_book_sees_another_PCs_change_of_receiving()
    {
        var place = new FolderNeighbors(_sync);
        Plant(NeighborCards.FileName(Laptop), Json(Laptop, "Laptop", "192.168.1.20"));
        var book = new NeighborBook();
        Assert.True(await book.RefreshAsync(place, Me, default));
        Assert.Null(book.Find(Laptop)!.Receives);

        Plant(NeighborCards.FileName(Laptop), Json(Laptop, "Laptop", "192.168.1.20").TrimEnd('}') + ",\"receives\":false}");
        File.SetLastWriteTimeUtc(CardPath(Laptop), DateTime.UtcNow.AddMinutes(1));

        Assert.True(await book.RefreshAsync(place, Me, default)); // only the field changed, the time did not
        Assert.False(book.Find(Laptop)!.Receives);
    }

    // ----- a sync folder -----

    [Fact]
    public async Task This_PCs_card_is_written_only_when_its_name_or_addresses_change()
    {
        var place = new FolderNeighbors(_sync);
        var sharing = new NeighborSharing();

        Assert.True(await sharing.ShareAsync(place, NeighborCards.Make(Me, "Study", ["192.168.1.10"], Noon, "0.18.0"), default));
        var written = File.GetLastWriteTimeUtc(CardPath(Me));
        Assert.False(await sharing.ShareAsync(place, NeighborCards.Make(Me, "Study", ["192.168.1.10"], Noon.AddHours(1), "0.18.0"), default));
        Assert.Equal(written, File.GetLastWriteTimeUtc(CardPath(Me)));

        Assert.True(await sharing.ShareAsync(place, NeighborCards.Make(Me, "Study", ["192.168.1.11"], Noon.AddHours(2), "0.18.0"), default));
        Assert.True(await sharing.ShareAsync(place, NeighborCards.Make(Me, "Den", ["192.168.1.11"], Noon.AddHours(3), "0.18.0"), default));
        var card = NeighborCards.Read(NeighborCards.FileName(Me), File.ReadAllBytes(CardPath(Me)), out _);
        Assert.Equal(("Den", Noon.AddHours(3)), (card!.Name, card.Updated!.Value));
        Assert.False(File.Exists(CardPath(Me) + ".part"));
    }

    [Fact]
    public async Task A_start_does_not_rewrite_a_card_that_already_says_the_same()
    {
        Plant(NeighborCards.FileName(Me), Json(Me, "Study", "192.168.1.10"));
        var before = File.ReadAllText(CardPath(Me));

        Assert.False(await new NeighborSharing().ShareAsync(new FolderNeighbors(_sync), NeighborCards.Make(Me, "Study", ["192.168.1.10"], Noon, "0.18.0"), default));
        Assert.Equal(before, File.ReadAllText(CardPath(Me)));
    }

    [Fact]
    public async Task Turned_off_the_card_is_deleted_once_and_the_others_are_still_read()
    {
        var place = new FolderNeighbors(_sync);
        var sharing = new NeighborSharing();
        await sharing.ShareAsync(place, NeighborCards.Make(Me, "Study", ["192.168.1.10"], Noon, null), default);
        Plant(NeighborCards.FileName(Laptop), Json(Laptop, "Laptop", "192.168.1.20"));

        Assert.True(await sharing.WithdrawAsync(place, Me, default));
        Assert.False(File.Exists(CardPath(Me)));
        Assert.False(await sharing.WithdrawAsync(place, Me, default)); // once per place

        var book = new NeighborBook();
        Assert.True(await book.RefreshAsync(place, Me, default));
        Assert.Equal("Laptop", Assert.Single(book.Cards).Name);
    }

    [Fact]
    public async Task The_book_reads_the_others_skips_its_own_and_bad_cards_and_follows_changes()
    {
        var place = new FolderNeighbors(_sync);
        Plant(NeighborCards.FileName(Me), Json(Me, "Study", "192.168.1.10"));
        Plant(NeighborCards.FileName(Laptop), Json(Laptop, "Laptop", "192.168.1.20"));
        Plant(NeighborCards.FileName(Office), Json(Laptop, "Not the office")); // its id is not its name
        Plant("readme.json", "{}");
        Plant("notes.txt", "hello");
        var book = new NeighborBook();

        Assert.True(await book.RefreshAsync(place, Me, default));
        Assert.Equal(["Laptop"], book.Cards.Select(card => card.Name));
        Assert.True(File.Exists(CardPath(Office))); // another PC's file: never deleted

        Assert.False(await book.RefreshAsync(place, Me, default)); // nothing changed

        Plant(NeighborCards.FileName(Office), Json(Office, "Office", "10.0.0.7"));
        File.SetLastWriteTimeUtc(CardPath(Office), DateTime.UtcNow.AddMinutes(1));
        Assert.True(await book.RefreshAsync(place, Me, default));
        Assert.Equal(["Laptop", "Office"], book.Cards.Select(card => card.Name));
        Assert.Equal("10.0.0.7", book.Find(Office)!.Addresses[0]);

        File.Delete(CardPath(Laptop));
        Assert.True(await book.RefreshAsync(place, Me, default));
        Assert.Null(book.Find(Laptop));
    }

    [Fact]
    public async Task A_sync_folder_that_is_not_there_is_a_failed_look_and_nothing_is_made_there()
    {
        // Review 57 Q3: a share that dropped or a drive not plugged in is not "no cards".
        var share = Path.Combine(_sync, "share");
        var place = new FolderNeighbors(share);
        Directory.CreateDirectory(share);
        Assert.Empty(await place.ListAsync(default)); // there, without cards yet: none
        Directory.CreateDirectory(place.Folder);
        File.WriteAllText(Path.Combine(place.Folder, NeighborCards.FileName(Laptop)), Json(Laptop, "Laptop", "192.168.1.20"));
        var book = new NeighborBook();
        Assert.True(await book.RefreshAsync(place, Me, default));

        Directory.Move(share, share + "-away"); // unplugged
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => book.RefreshAsync(place, Me, default));
        Assert.Equal(["Laptop"], book.Cards.Select(card => card.Name)); // the cards as last read
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => place.WriteAsync(NeighborCards.Make(Me, "Study", [], Noon, null), default));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => place.DeleteAsync(Laptop, default));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => new NeighborSharing().ShareAsync(place, NeighborCards.Make(Me, "Study", [], Noon, null), default));
        Assert.False(Directory.Exists(share)); // a card does not make the sync folder again

        Directory.Move(share + "-away", share); // back
        Assert.False(await book.RefreshAsync(place, Me, default));
        Assert.Equal(["Laptop"], book.Cards.Select(card => card.Name));
    }

    [Fact]
    public async Task At_most_sixty_four_cards_are_read_the_newest_first()
    {
        var place = new FolderNeighbors(_sync);
        for (var i = 0; i < NeighborCards.MaxCards + 6; i++)
        {
            var id = i.ToString("x32");
            Plant(NeighborCards.FileName(id), Json(id, $"PC {i:00}"));
            File.SetLastWriteTimeUtc(CardPath(id), Noon.UtcDateTime.AddMinutes(i));
        }

        var book = new NeighborBook();
        await book.RefreshAsync(place, Me, default);

        Assert.Equal(NeighborCards.MaxCards, book.Cards.Count);
        Assert.Null(book.Find(0.ToString("x32"))); // the oldest are left out
        Assert.NotNull(book.Find((NeighborCards.MaxCards + 5).ToString("x32")));
    }

    [Fact]
    public async Task A_card_removed_here_comes_back_at_the_next_look_and_a_new_place_starts_over()
    {
        Plant(NeighborCards.FileName(Laptop), Json(Laptop, "Laptop"));
        var book = new NeighborBook();
        await book.RefreshAsync(new FolderNeighbors(_sync), Me, default);

        Assert.True(book.Forget(Laptop));
        Assert.Empty(book.Cards);
        Assert.True(await book.RefreshAsync(new FolderNeighbors(_sync), Me, default));
        Assert.Single(book.Cards);

        var other = Directory.CreateTempSubdirectory("dig-neighbors-other-").FullName;
        try
        {
            Assert.True(await book.RefreshAsync(new FolderNeighbors(other), Me, default));
            Assert.Empty(book.Cards);
            Assert.False(book.Clear());
        }
        finally
        {
            Directory.Delete(other, recursive: true);
        }
    }

    // ----- Google Drive -----

    [Fact]
    public async Task On_Drive_the_cards_are_in_the_apps_neighbors_folder_and_a_large_one_is_not_downloaded()
    {
        var drive = new MemoryDrive();
        var place = new DriveNeighbors(drive, "someone@example.com");
        var sharing = new NeighborSharing();

        Assert.Empty(await place.ListAsync(default)); // nothing made by a look
        Assert.Equal(0, drive.Count);

        Assert.True(await sharing.ShareAsync(place, NeighborCards.Make(Me, "Study", ["192.168.1.10"], Noon, "0.18.0"), default));
        var folder = Assert.Single(drive.FoldersNamed("app", NeighborCards.FolderName));
        Assert.Contains("\"Study\"", drive.TextOf(drive.IdOf(folder, NeighborCards.FileName(Me))), StringComparison.Ordinal);
        Assert.True(await sharing.ShareAsync(place, NeighborCards.Make(Me, "Den", ["192.168.1.10"], Noon, "0.18.0"), default));
        Assert.Single(drive.FoldersNamed("app", NeighborCards.FolderName));
        Assert.Contains("\"Den\"", drive.TextOf(drive.IdOf(folder, NeighborCards.FileName(Me))), StringComparison.Ordinal); // replaced, not added

        drive.Plant(folder, NeighborCards.FileName(Laptop), Json(Laptop, "Laptop", "fd00::20"));
        drive.Plant(folder, NeighborCards.FileName(Office), Json(Office, "Office") + new string(' ', NeighborCards.MaxBytes));
        var book = new NeighborBook();
        var downloads = drive.Downloads;

        Assert.True(await book.RefreshAsync(place, Me, default));
        Assert.Equal(["Laptop"], book.Cards.Select(card => card.Name));
        Assert.Equal(downloads + 1, drive.Downloads); // the large one is not fetched

        Assert.False(await book.RefreshAsync(place, Me, default));
        Assert.Equal(downloads + 1, drive.Downloads); // unchanged: not fetched again

        Assert.True(await sharing.WithdrawAsync(place, Me, default));
        Assert.Throws<InvalidOperationException>(() => drive.IdOf(folder, NeighborCards.FileName(Me)));
    }

    [Fact]
    public async Task On_Drive_a_neighbors_folder_deleted_in_a_browser_is_looked_up_again()
    {
        var drive = new MemoryDrive();
        var place = new DriveNeighbors(drive, "someone@example.com");
        await place.WriteAsync(NeighborCards.Make(Me, "Study", [], Noon, null), default);
        drive.Remove(Assert.Single(drive.FoldersNamed("app", NeighborCards.FolderName)));

        await Assert.ThrowsAsync<DriveException>(() => place.ListAsync(default));
        Assert.Empty(await place.ListAsync(default));
        await place.WriteAsync(NeighborCards.Make(Me, "Study", [], Noon, null), default);
        Assert.Single(await place.ListAsync(default));
    }

    // ----- the switch -----

    [Fact]
    public void The_switch_is_on_unless_turned_off_and_lives_in_this_PCs_sync_json()
    {
        var store = new SyncSettingsStore(Path.Combine(_sync, SyncSettingsStore.FileName));
        File.WriteAllText(store.FilePath, "{\"deviceName\":\"Study\"}"); // a sync.json from before 0.18.0
        Assert.True(store.Load().ShareNeighbors);

        store.Save(new SyncSettings { ShareNeighbors = false });
        Assert.False(store.Load().ShareNeighbors);
        Assert.Contains("\"shareNeighbors\": false", File.ReadAllText(store.FilePath), StringComparison.Ordinal);
    }
}
