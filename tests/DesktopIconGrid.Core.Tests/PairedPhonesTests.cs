using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Remote;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Core.Tests;

/// <summary>0.21.0 plan 55 WP0a: the paired phones, their file, and what a phone may do.</summary>
[Collection("This device")]
public sealed class PairedPhonesTests : IDisposable
{
    private const string ThisPc = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string OtherPc = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Secret = "the-phones-own-key";

    private static readonly DateTimeOffset Now = new(2027, 1, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Directory.CreateTempSubdirectory("dig-phones-").FullName;
    private readonly string? _id = ThisDevice.Id;
    private readonly bool _ofThisMachine = ThisDevice.IsOfThisMachine;
    private DateTimeOffset _now = Now;

    public PairedPhonesTests()
    {
        ThisDevice.Id = ThisPc;
        ThisDevice.IsOfThisMachine = true;
    }

    public void Dispose()
    {
        ThisDevice.Id = _id;
        ThisDevice.IsOfThisMachine = _ofThisMachine;
        Directory.Delete(_folder, recursive: true);
    }

    private string FilePath => Path.Combine(_folder, PairedPhones.FileName);

    /// <summary>As after a start of the program: everything comes from the file.</summary>
    private PairedPhones Phones(string user = "me") => new(FilePath, new FakeProtector(user), () => _now);

    private PairedPhone Phone(string name = "Pixel", string key = Secret) => new(PairedPhone.NewId(), name, new PhoneKey("test", key), _now, _now);

    [Fact]
    public void A_phone_is_kept_changed_and_removed()
    {
        var phone = Phone();
        Assert.Equal((PhoneTicks.Media, false), (phone.Ticks, phone.WithoutAsking)); // at pairing
        Assert.Equal(PhoneSaved.Saved, Phones().Add(phone));
        Assert.Equal(phone, Assert.Single(Phones().List()));

        _now = Now.AddDays(2);
        Assert.Equal(PhoneSaved.Saved, Phones().Change(phone.Id, p => p with { Name = "  My\nphone ", Ticks = PhoneTicks.Media | PhoneTicks.Input | PhoneTicks.Power, WithoutAsking = true, LastSeen = Now.AddDays(1), Key = new("x", "y"), Id = OtherPc, Paired = Now.AddDays(9) }));
        Assert.Equal(phone with { Name = "Myphone", Ticks = PhoneTicks.Media | PhoneTicks.Input | PhoneTicks.Power, WithoutAsking = true, LastSeen = Now.AddDays(1) }, Phones().Find(phone.Id));

        Assert.True(Phones().Remove(phone.Id));
        Assert.Empty(Phones().List());
        Assert.Equal(PhoneSaved.Gone, Phones().Change(phone.Id, p => p));
        Assert.Single(Directory.GetFiles(_folder)); // no temporary file is left
    }

    [Fact]
    public void Names_and_ids_are_fit_to_show_and_to_find()
    {
        Assert.Equal("?", PairedPhone.NameOf(" \u202E\n"));
        Assert.Equal("?", PairedPhone.NameOf(null));
        Assert.Equal("王的手機", PairedPhone.NameOf("王的\u200F手機"));
        Assert.Equal("👨\u200D👩\u200D👧 ❤\uFE0F\u200D🔥", PairedPhone.NameOf("👨\u200D👩\u200D👧\u200D ❤\uFE0F\u200D🔥\u200D"));
        Assert.Equal("ab🙂", PairedPhone.NameOf("a\u200Db\u200D🙂\u200D\u200B"));
        Assert.Equal(string.Concat(Enumerable.Repeat("👩\u200D💻", 32)), PairedPhone.NameOf(string.Concat(Enumerable.Repeat("👩\u200D💻", 50)))); // whole ones, up to 160 units
        Assert.Equal("🙂📱", PairedPhone.NameOf("🙂\uD83D📱\uDE42"));
        Assert.Equal(string.Concat(Enumerable.Repeat("🙂", PairedPhone.MaxNameLength)), PairedPhone.NameOf(string.Concat(Enumerable.Repeat("🙂", 100))));
        Assert.True(PairedPhone.NameOf("a" + new string('\u0301', 5000)).Length <= 4 * PairedPhone.MaxNameLength);
        Assert.Equal(PairedPhone.NameOf(new string('a', 39) + " b"), PairedPhone.NameOf(PairedPhone.NameOf(new string('a', 39) + " b")));
        Assert.Equal(PairedPhone.MaxNameLength, PairedPhone.NameOf(new string('a', 500)).Length);
        Assert.True(PairedPhone.IsId(PairedPhone.NewId()));
        Assert.NotEqual(PairedPhone.NewId(), PairedPhone.NewId());
        Assert.False(PairedPhone.IsId("../../x") || PairedPhone.IsId(null) || PairedPhone.IsId(ThisPc.ToUpperInvariant()));
    }

    [Fact]
    public void There_are_at_most_four_and_nothing_unusable()
    {
        var phones = Phones();
        for (var i = 0; i < PairedPhones.MaxPhones; i++)
        {
            Assert.Equal(PhoneSaved.Saved, phones.Add(Phone($"P{i}") with { Paired = Now.AddMinutes(i) }));
        }

        Assert.Equal(PhoneSaved.Full, phones.Add(Phone()));
        phones.Remove(phones.List()[0].Id);
        Assert.Equal(PhoneSaved.Refused, phones.Add(phones.List()[0])); // there already
        Assert.Equal(PhoneSaved.Refused, phones.Add(Phone(key: "")));
        Assert.Equal(PhoneSaved.Refused, phones.Add(Phone(key: new string('k', PhoneKey.MaxValueLength + 1))));
        Assert.Equal(PhoneSaved.Refused, phones.Add(Phone() with { Id = "me" }));
        Assert.Equal(PhoneSaved.Refused, new PairedPhones(FilePath, new FailingProtector()).Add(Phone()));
        Assert.Equal(["P1", "P2", "P3"], Phones().List().Select(p => p.Name));
    }

    [Fact]
    public void Pairing_gives_media_and_nothing_else_and_only_known_ticks_are_kept()
    {
        var phones = Phones();
        var phone = Phone() with { Ticks = PhoneTicks.All, WithoutAsking = true };
        phones.Add(phone);
        Assert.Equal((PhoneTicks.Media, false), (phones.Find(phone.Id)!.Ticks, phones.Find(phone.Id)!.WithoutAsking));
        phones.Change(phone.Id, p => p with { Ticks = (PhoneTicks)(-1) });
        Assert.Equal((PhoneTicks)63, Phones().Find(phone.Id)!.Ticks);
    }

    [Fact]
    public void The_longest_paired_is_first()
    {
        var phones = Phones();
        foreach (var (name, day) in new[] { ("C", 3), ("A", 1), ("B", 2) })
        {
            phones.Add(Phone(name) with { Paired = Now.AddDays(-day) });
        }

        Assert.Equal(["C", "B", "A"], phones.List().Select(p => p.Name));
        Assert.Equal(["C", "B", "A"], Phones().List().Select(p => p.Name));
    }

    // ---- the seal (review 82 P1) ----

    private JsonObject Root() => JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();

    [Fact]
    public void Nothing_beside_the_seal_gives_a_phone_anything()
    {
        var phone = Phone();
        Phones().Add(phone);
        var written = File.ReadAllText(FilePath);
        void Edited(Action<JsonObject> edit, PairedPhone? expected)
        {
            var root = JsonNode.Parse(written)!.AsObject();
            edit(root["phones"]![0]!.AsObject());
            File.WriteAllText(FilePath, root.ToJsonString());
            Assert.Equal(expected, Phones().List().SingleOrDefault());
        }

        Edited(node => node["ticks"] = 63, phone);
        Edited(node => node["input"] = true, phone);
        Edited(node => node["withoutAsking"] = true, phone);
        Edited(node => node["name"] = "The owner's own", phone);
        Edited(node => node["lastSeen"] = "2099-01-01T00:00:00.0000000+00:00", phone);
        Edited(node => node["id"] = OtherPc, null);
        Edited(node => node["device"] = OtherPc, null);
        Edited(node => node.Remove("sealed"), null);
        Edited(node => node["sealed"] = "x", null);
        Edited(node => node["sealed"] = 5, null);

        // Moved to this PC's id from another PC's entry.
        ThisDevice.Id = OtherPc;
        Edited(node => node["device"] = OtherPc, null);
    }

    [Fact]
    public void A_seal_moved_to_another_phones_entry_opens_neither()
    {
        var (all, media) = (Phone("All", "key-a"), Phone("Media", "key-b"));
        Phones().Add(all);
        Phones().Add(media);
        Phones().Change(all.Id, p => p with { Ticks = PhoneTicks.All, WithoutAsking = true });
        var root = Root();
        var nodes = root["phones"]!.AsArray();
        var of = nodes.ToDictionary(node => (string)node!["id"]!, node => node!.AsObject());
        of[media.Id]["sealed"] = (string?)of[all.Id]["sealed"];
        File.WriteAllText(FilePath, root.ToJsonString());
        Assert.Equal("All", Assert.Single(Phones().List()).Name);
    }

    [Theory]
    [InlineData("\"lastSeen\":\"2027", "\"lastSeen\":\"00:00\",\"x\":\"2027")]
    [InlineData("\"ticks\":1", "\"ticks\":\"1\"")]
    [InlineData("\"ticks\":1", "\"ticks\":1,\"ticks\":63")]
    [InlineData("\"form\":\"phone/1\"", "\"form\":\"phone/2\"")]
    public void What_is_sealed_is_read_strictly_and_what_cannot_be_read_stays(string from, string to)
    {
        var phone = Phone();
        Phones().Add(phone);
        var protector = new FakeProtector("me");
        var root = Root();
        var plain = protector.Unprotect((string)root["phones"]![0]!["sealed"]!)!;
        Assert.Contains(from, plain, StringComparison.Ordinal);
        var value = protector.Protect(plain.Replace(from, to, StringComparison.Ordinal));
        root["phones"]![0]!["sealed"] = value;
        File.WriteAllText(FilePath, root.ToJsonString());

        var phones = Phones();
        Assert.Empty(phones.List());
        Assert.Equal(PhoneSaved.Saved, phones.Add(Phone("Another"))); // P8: a newer version's entry is not this one's to delete
        Assert.Equal(2, Root()["phones"]!.AsArray().Count);
        Assert.Contains(Root()["phones"]!.AsArray(), node => (string?)node!["sealed"] == value);
    }

    [Fact]
    public void A_phone_not_seen_for_90_days_goes_when_the_file_is_read()
    {
        var (old, seen) = (Phone("Old"), Phone("Seen"));
        Phones().Add(old);
        Phones().Add(seen);
        _now = Now + PairedPhones.KeptUnseen;
        Assert.Equal(2, Phones().List().Count);
        Phones().Change(seen.Id, p => p with { LastSeen = _now });

        _now += TimeSpan.FromMinutes(1);
        Assert.Equal("Seen", Assert.Single(Phones().List()).Name);
        Assert.DoesNotContain(old.Id, File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void A_phone_not_seen_for_90_days_does_not_get_in_either()
    {
        var phone = Phone();
        var phones = Phones(); // a bar that runs for months
        phones.Add(phone);
        _now += PairedPhones.KeptUnseen;
        Assert.Equal(_now, phones.Arrives(phone.Id)!.LastSeen);
        Assert.Equal(_now, Phones().Find(phone.Id)!.LastSeen);
        _now += PairedPhones.KeptUnseen + TimeSpan.FromSeconds(1);
        Assert.Null(phones.Arrives(phone.Id));
        Assert.Empty(phones.List());
        Assert.Empty(Phones().List());
        Assert.Null(phones.Arrives("nobody"));
    }

    [Fact]
    public void A_time_ahead_of_the_clock_counts_as_now()
    {
        var phone = Phone();
        var phones = Phones();
        phones.Add(phone with { LastSeen = Now.AddYears(50) });
        Assert.Equal(Now, phones.Find(phone.Id)!.LastSeen);
        phones.Change(phone.Id, p => p with { LastSeen = Now.AddYears(50) });
        Assert.Equal(Now, Phones().Find(phone.Id)!.LastSeen);

        _now = Now.AddDays(-1); // the clock was ahead when the phone was seen
        Assert.Equal(_now, Phones().Find(phone.Id)!.LastSeen);
        _now += PairedPhones.KeptUnseen + TimeSpan.FromHours(1);
        Assert.Empty(Phones().List()); // the cut time was saved
    }

    [Fact]
    public void The_key_is_nowhere_in_plain_and_pairs_nothing_for_another_user_or_pc()
    {
        var phone = Phone();
        Phones().Add(phone);
        Assert.Equal(-1, File.ReadAllBytes(FilePath).AsSpan().IndexOf(Encoding.UTF8.GetBytes(Secret)));
        Assert.DoesNotContain(Secret, $"{phone}", StringComparison.Ordinal);

        Assert.Empty(Phones("another").List());
        ThisDevice.Id = OtherPc;
        Assert.Empty(Phones().List());
        Phones().Add(Phone("Other")); // a portable copy's file goes from PC to PC: each has its own
        Assert.Equal("Other", Assert.Single(Phones().List()).Name);
        ThisDevice.Id = ThisPc;
        Assert.Equal("Pixel", Assert.Single(Phones().List()).Name);
    }

    [Fact]
    public void Without_this_pcs_own_id_a_phone_is_paired_until_the_program_ends()
    {
        ThisDevice.IsOfThisMachine = false;
        var phones = Phones();
        Assert.Equal(PhoneSaved.UntilTheEnd, phones.Add(Phone()));
        Assert.Single(phones.List());
        Assert.False(File.Exists(FilePath));
        Assert.Empty(Phones().List());

        // P7: the id is known later in the run; what the file has for this PC stays, and what was paired goes in.
        ThisDevice.IsOfThisMachine = true;
        Phones().Add(Phone("Before"));
        ThisDevice.IsOfThisMachine = false;
        phones = Phones();
        phones.Add(Phone("Now"));
        Assert.Equal("Now", Assert.Single(phones.List()).Name);
        ThisDevice.IsOfThisMachine = true;
        Assert.Equal(["Before", "Now"], phones.List().Select(p => p.Name).Order());
        Assert.Equal(["Before", "Now"], Phones().List().Select(p => p.Name).Order());
    }

    [Fact]
    public void A_removal_holds_when_the_file_cannot_be_written()
    {
        var phone = Phone();
        var phones = Phones();
        phones.Add(phone);
        File.Delete(FilePath);
        Directory.CreateDirectory(FilePath); // nothing can be moved in its place
        Assert.False(phones.Remove(phone.Id));
        Assert.Empty(phones.List());
        Assert.Null(phones.Find(phone.Id));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void A_tick_taken_away_is_reported_and_written_when_it_can_be()
    {
        var phone = Phone();
        var phones = Phones();
        phones.Add(phone);
        phones.Change(phone.Id, p => p with { Ticks = PhoneTicks.All });
        var before = File.ReadAllText(FilePath);
        File.Delete(FilePath);
        Directory.CreateDirectory(FilePath); // nothing can be moved in its place

        Assert.Equal(PhoneSaved.UntilTheEnd, phones.Change(phone.Id, p => p with { Ticks = PhoneTicks.Media }));
        Assert.Equal(PhoneTicks.Media, phones.Find(phone.Id)!.Ticks);
        Directory.Delete(FilePath);
        File.WriteAllText(FilePath, before); // as it was: the file still allows all
        Assert.Equal(PhoneTicks.All, Phones().Find(phone.Id)!.Ticks);

        Assert.Single(phones.List()); // any use
        Assert.Equal(PhoneTicks.Media, Phones().Find(phone.Id)!.Ticks);
        Assert.Equal(PhoneSaved.Saved, phones.Change(phone.Id, p => p));
    }

    [Fact]
    public void A_change_is_made_on_the_phone_as_it_is_and_outside_the_lock()
    {
        var phone = Phone();
        var phones = Phones();
        phones.Add(phone);
        var runs = 0;
        var saved = phones.Change(phone.Id, p =>
        {
            if (runs++ == 0)
            {
                // Another change comes in between, from another thread: a lock held here would stop it.
                Assert.True(Task.Run(() => phones.Change(phone.Id, q => q with { Name = "Between" })).Wait(TimeSpan.FromSeconds(10)));
            }

            return p with { Ticks = PhoneTicks.Bar };
        });
        Assert.Equal((PhoneSaved.Saved, 2), (saved, runs));
        Assert.Equal(("Between", PhoneTicks.Bar), (Phones().Find(phone.Id)!.Name, Phones().Find(phone.Id)!.Ticks));
        Assert.Equal(PhoneSaved.Gone, phones.Change(phone.Id, p =>
        {
            phones.Remove(phone.Id);
            return p;
        }));
        Assert.Empty(phones.List());
    }

    [Fact]
    public void A_file_that_would_be_too_large_to_read_again_is_not_written()
    {
        Phones().Add(Phone());
        var root = Root();
        root["later"] = new string('x', (int)PairedPhones.MaxFileBytes - 1500);
        File.WriteAllText(FilePath, root.ToJsonString());
        var phones = Phones();
        phones.Add(Phone("Two"));
        Assert.Equal(PhoneSaved.UntilTheEnd, phones.Add(Phone("Three")));
        Assert.True(new FileInfo(FilePath).Length <= PairedPhones.MaxFileBytes);
        Assert.Contains("Pixel", Phones().List().Select(p => p.Name));
        Assert.Empty(Directory.GetFiles(_folder, "*.corrupt-*"));
    }

    [Fact]
    public void A_newer_versions_file_pairs_nothing_and_stays()
    {
        Phones().Add(Phone());
        var root = Root();
        root["version"] = 2;
        File.WriteAllText(FilePath, root.ToJsonString());
        var phones = Phones();
        Assert.Empty(phones.List());
        Assert.Equal(PhoneSaved.UntilTheEnd, phones.Add(Phone("New")));
        Assert.Equal(root.ToJsonString(), File.ReadAllText(FilePath));
    }

    [Fact]
    public void A_file_that_cannot_be_read_just_now_pairs_nothing_and_is_not_written_over()
    {
        var (gone, stays) = (Phone("Gone"), Phone("Stays"));
        Phones().Add(gone);
        Phones().Add(stays);
        var phones = Phones();
        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Empty(phones.List());
            Assert.False(phones.Remove(gone.Id));
            Assert.Equal(PhoneSaved.UntilTheEnd, phones.Add(Phone("New")));
        }

        // The next use alone brings both into the file (review 82 P3): no other change has to come.
        Assert.Equal(["New", "Stays"], phones.List().Select(p => p.Name).Order());
        Assert.Equal(["New", "Stays"], Phones().List().Select(p => p.Name).Order());
    }

    [Fact]
    public void Only_a_removal_during_the_lock_is_written_too()
    {
        var phone = Phone();
        Phones().Add(phone);
        var phones = Phones();
        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(phones.Remove(phone.Id));
        }

        Assert.Empty(phones.List());
        Assert.Empty(Phones().List());
    }

    [Fact]
    public void What_a_newer_version_wrote_stays()
    {
        var phone = Phone();
        Phones().Add(phone);
        var root = JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
        root["later"] = 1;
        root["phones"]![0]!["colour"] = "red";
        root["phones"]!.AsArray().Add("something else");
        File.WriteAllText(FilePath, root.ToJsonString());

        Phones().Change(phone.Id, p => p with { Ticks = PhoneTicks.Bar });
        root = JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
        Assert.Equal(1, (int)root["later"]!);
        var entry = root["phones"]!.AsArray().OfType<JsonObject>().Single();
        Assert.Equal("red", (string?)entry["colour"]);
        Assert.Contains(root["phones"]!.AsArray(), node => node is JsonValue);
        Assert.Equal(PhoneTicks.Bar, Phones().Find(phone.Id)!.Ticks);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"phones\":{}}")]
    [InlineData("{\"phones\":[{\"id\":\"a\",\"id\":\"b\"}]}")]
    public void A_file_that_is_not_ours_is_kept_aside_and_pairs_nothing(string text)
    {
        File.WriteAllText(FilePath, text);
        Assert.Empty(Phones().List());
        Assert.Equal(text, File.ReadAllText(Assert.Single(Directory.GetFiles(_folder, "phones.json.corrupt-*"))));
        Assert.Equal(PhoneSaved.Saved, Phones().Add(Phone()));
    }

    [Fact]
    public async Task No_phone_goes_with_sync_restore_import_the_history_or_a_card()
    {
        var phone = Phone("Marked phone");
        Phones().Add(phone);
        var layoutFile = Path.Combine(_folder, LayoutStorage.FileName);
        var layout = new LauncherLayout { Items = [new ShortcutItem { Name = "Editor", Location = @"C:\ed.exe" }] };
        new LayoutStorage(layoutFile).Save(layout);

        // Each place gets what the program puts there from this data folder.
        var elsewhere = Directory.CreateTempSubdirectory("dig-phones-out-").FullName;
        try
        {
            var sync = Directory.CreateDirectory(Path.Combine(elsewhere, "sync")).FullName;
            var auth = new GoogleAuthorization(new HttpClient(), new InMemoryTokenStore(), () => new OAuthClientCredentials("id", "secret"));
            var service = new SyncService(auth, new GoogleDriveClient(new HttpClient(), auth), new SyncSettings { DeviceName = "PC-1", SyncFolder = sync }, () => { });
            var copy = await service.SaveProfileAsync("Home", layout, CancellationToken.None);
            var restored = await service.LoadProfileAsync(copy, CancellationToken.None);
            new LayoutStorage(Path.Combine(elsewhere, "restored.json")).Save(restored.Layout);

            var imported = DataImport.Run(_folder, Path.Combine(elsewhere, "import"), null, Now, ThisPc);
            Assert.Null(imported.Problem);
            Assert.DoesNotContain(PairedPhones.FileName, imported.Copied);
            Assert.False(File.Exists(Path.Combine(elsewhere, "import", PairedPhones.FileName)));

            new LayoutHistory(Path.Combine(elsewhere, "history"), () => Now).Record(layoutFile, force: true);
            var card = NeighborCards.Make(ThisPc, "PC-1", ["192.168.1.2"], Now, "0.21.0");
            File.WriteAllText(Path.Combine(elsewhere, "card.json"), JsonSerializer.Serialize(card));

            var files = Directory.GetFiles(elsewhere, "*", SearchOption.AllDirectories);
            Assert.True(files.Length >= 5, string.Join(", ", files));
            foreach (var file in files)
            {
                var text = File.ReadAllText(file);
                Assert.DoesNotContain(phone.Id, text, StringComparison.Ordinal);
                Assert.DoesNotContain("Marked phone", text, StringComparison.Ordinal);
                Assert.NotEqual(PairedPhones.FileName, Path.GetFileName(file));
            }

            // And none comes in with an import over this folder.
            var before = File.ReadAllText(FilePath);
            File.WriteAllText(Path.Combine(elsewhere, "import", PairedPhones.FileName), "{}");
            DataImport.Run(Path.Combine(elsewhere, "import"), _folder, null, Now, ThisPc);
            Assert.Equal(before, File.ReadAllText(FilePath));
        }
        finally
        {
            Directory.Delete(elsewhere, recursive: true);
        }
    }

    // ---- what a phone may do ----

    [Fact]
    public void Every_message_has_one_name_and_is_found_by_it()
    {
        var kinds = Enum.GetValues<PhoneMessage>().Where(kind => kind != PhoneMessage.Unknown).ToList();
        Assert.All(kinds, kind => Assert.Equal(kind, PhoneMessages.KindOf(PhoneMessages.NameOf(kind))));
        Assert.Equal(kinds.Count, kinds.Select(PhoneMessages.NameOf).Distinct().Count());
        Assert.All(new[] { null, "", "Move", " move", "run", "command", "unknown", "0", "11" }, name => Assert.Equal(PhoneMessage.Unknown, PhoneMessages.KindOf(name)));
    }

    [Fact]
    public void Each_tick_allows_its_own_messages_and_no_other()
    {
        var expected = new Dictionary<PhoneTicks, PhoneMessage[]>
        {
            [PhoneTicks.None] = [PhoneMessage.Holding, PhoneMessage.Pause, PhoneMessage.Resume, PhoneMessage.WatchPads],
            [PhoneTicks.Media] = [PhoneMessage.WatchMedia, PhoneMessage.MediaCommand, PhoneMessage.Seek, PhoneMessage.Volume, PhoneMessage.ProgramVolume, PhoneMessage.BrowserKey],
            [PhoneTicks.Input] = [PhoneMessage.PointerMove, PhoneMessage.PointerButton, PhoneMessage.Wheel, PhoneMessage.Key, PhoneMessage.Text],
            [PhoneTicks.Bar] = [PhoneMessage.WatchBar, PhoneMessage.StartItem, PhoneMessage.OpenWorkspace],
            [PhoneTicks.Windows] = [PhoneMessage.WatchWindows, PhoneMessage.WindowForward, PhoneMessage.WindowClose],
            [PhoneTicks.Send] = [PhoneMessage.SendText, PhoneMessage.SendFile, PhoneMessage.ReadClipboard],
            [PhoneTicks.Power] = [PhoneMessage.Lock, PhoneMessage.ScreenOff, PhoneMessage.Sleep],
        };
        var all = expected.Keys.Aggregate((a, b) => a | b);
        foreach (var kind in Enum.GetValues<PhoneMessage>().Where(k => k is not (PhoneMessage.Unknown or PhoneMessage.PadButton)))
        {
            var needs = expected.Single(entry => entry.Value.Contains(kind)).Key;
            Assert.Equal(new PhoneVerdict(true), PhoneMessages.Check(kind, needs));
            Assert.Equal(new PhoneVerdict(needs == PhoneTicks.None, needs), PhoneMessages.Check(kind, all & ~needs));
        }
    }

    [Fact]
    public void An_unknown_message_is_refused_whatever_is_ticked()
    {
        const PhoneTicks All = (PhoneTicks)63;
        Assert.Equal(new PhoneVerdict(false), PhoneMessages.Check(PhoneMessage.Unknown, All));
        Assert.Equal(new PhoneVerdict(false), PhoneMessages.Check((PhoneMessage)999, All));
    }

    [Fact]
    public void A_pads_button_needs_the_ticks_of_what_it_does()
    {
        Assert.False(PhoneMessages.Check(PhoneMessage.PadButton, (PhoneTicks)63).Allowed); // not said what it does
        Assert.True(PhoneMessages.Check(PhoneMessage.PadButton, PhoneTicks.Media, PhoneTicks.Media).Allowed);
        Assert.Equal(new PhoneVerdict(false, PhoneTicks.Input), PhoneMessages.Check(PhoneMessage.PadButton, PhoneTicks.Media, PhoneTicks.Media | PhoneTicks.Input));
    }

    private sealed class FakeProtector(string owner) : ISecretProtector
    {
        public string Protect(string secret) => Convert.ToBase64String(Encoding.UTF8.GetBytes(owner + "\n" + secret));

        public string? Unprotect(string protectedValue)
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue)).Split('\n', 2);
            return parts[0] == owner ? parts[1] : null;
        }
    }

    private sealed class FailingProtector : ISecretProtector
    {
        public string Protect(string secret) => throw new InvalidOperationException(secret);

        public string? Unprotect(string protectedValue) => throw new InvalidOperationException(protectedValue);
    }
}
