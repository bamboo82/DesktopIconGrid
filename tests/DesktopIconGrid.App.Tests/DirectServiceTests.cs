using System.IO;
using System.Net.Http;
using DesktopIconGrid.Core;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.App.Tests;

/// <summary>
/// 0.19.0 plan 44 WP3: two PCs in one process, each with its own settings and the other's card, sharing one sync folder;
/// real links over this machine's address. They come online, go offline when one turns the switch off or its card goes,
/// and come back.
/// </summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class DirectServiceTests(WpfThread wpf) : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dig-direct-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class Pc
    {
        public required SyncSettings Settings { get; init; }

        public required FakeNeighbors Neighbors { get; init; }

        public DirectService? Service { get; set; }

        public string Id => Settings.DeviceId;
    }

    [Fact]
    public void Two_PCs_come_online_go_offline_when_one_turns_it_off_or_its_card_goes_and_come_back()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var quiet = (DirectService.FolderQuiet, DirectService.TickEvery);
        DirectService.FolderQuiet = TimeSpan.FromMilliseconds(200);
        DirectService.TickEvery = TimeSpan.FromMilliseconds(500);
        var a = NewPc("Study");
        var b = NewPc("Laptop");
        a.Neighbors.List.Add(new NeighborCard(b.Id, "Laptop", [], DateTimeOffset.UtcNow));
        b.Neighbors.List.Add(new NeighborCard(a.Id, "Study", [], DateTimeOffset.UtcNow));
        var changes = 0;
        try
        {
            wpf.Invoke(() =>
            {
                foreach (var pc in new[] { a, b })
                {
                    pc.Service = new DirectService(Sync(pc.Settings), pc.Neighbors, System.Windows.Threading.Dispatcher.CurrentDispatcher);
                    pc.Service.OnlineChanged += (_, _) => changes++;
                    pc.Service.Start();
                }
            });

            Assert.True(Until(() => Holds(() => a.Service!.IsOnline(b.Id) && b.Service!.IsOnline(a.Id))), "the two PCs did not come online");
            Assert.True(Holds(() => changes >= 2));
            var signal = Path.Combine(_folder, SignalMessages.FolderName);
            Assert.True(Until(() => Directory.GetFiles(signal, "*.json", SearchOption.AllDirectories).Length == 0), "a signal message was left");

            // The PC whose id sorts higher turns the switch off: both are offline within seconds, and its folder is emptied.
            var (lower, higher) = SignalMessages.Offers(a.Id, b.Id) ? (a, b) : (b, a);
            wpf.Invoke(() => higher.Service!.Setting = false);
            Assert.False(higher.Settings.DirectConnect);
            Assert.True(Until(() => Holds(() => !lower.Service!.IsOnline(higher.Id) && !higher.Service!.IsOnline(lower.Id))), "the switch did not close the connection");

            // On again there; then the offering PC turns its switch off and on, which is a try at once: they are back.
            // (The answering PC's own way back, its ready, is the next test's.)
            wpf.Invoke(() =>
            {
                higher.Service!.Setting = true;
                lower.Service!.Setting = false;
            });
            wpf.Settle();
            wpf.Invoke(() => lower.Service!.Setting = true);
            Assert.True(Until(() => Holds(() => lower.Service!.IsOnline(higher.Id) && higher.Service!.IsOnline(lower.Id))), "they did not come back");

            // The other PC's card goes (removed from Neighbors here): that connection closes, nothing is accepted from it.
            wpf.Invoke(() =>
            {
                lower.Neighbors.List.Clear();
                lower.Neighbors.Raise();
            });
            Assert.True(Until(() => Holds(() => !lower.Service!.IsOnline(higher.Id) && !higher.Service!.IsOnline(lower.Id))), "a card that went did not close its connection");
        }
        finally
        {
            (DirectService.FolderQuiet, DirectService.TickEvery) = quiet;
            wpf.Invoke(() =>
            {
                a.Service?.Dispose();
                b.Service?.Dispose();
            });
        }
    }

    [Fact]
    public void The_PC_that_answers_starts_after_the_offer_went_unanswered_and_its_ready_brings_them_online_within_seconds()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Review 59: the offer waits (here 1.5 s for two minutes), is taken back, and that PC is held back a minute. The
        // other PC starts then: its ready starts the back-off over, so they are online long before the minute.
        var quiet = (DirectService.FolderQuiet, DirectService.TickEvery, DirectService.AnswerWait);
        DirectService.FolderQuiet = TimeSpan.FromMilliseconds(200);
        DirectService.TickEvery = TimeSpan.FromMilliseconds(500);
        DirectService.AnswerWait = TimeSpan.FromSeconds(1.5);
        var a = NewPc("Study");
        var b = NewPc("Laptop");
        var (lower, higher) = SignalMessages.Offers(a.Id, b.Id) ? (a, b) : (b, a);
        lower.Neighbors.List.Add(new NeighborCard(higher.Id, "Higher", [], DateTimeOffset.UtcNow));
        higher.Neighbors.List.Add(new NeighborCard(lower.Id, "Lower", [], DateTimeOffset.UtcNow));
        var higherFolder = Path.Combine(_folder, SignalMessages.FolderName, higher.Id.ToLowerInvariant());
        try
        {
            wpf.Invoke(() =>
            {
                lower.Service = new DirectService(Sync(lower.Settings), lower.Neighbors, System.Windows.Threading.Dispatcher.CurrentDispatcher);
                lower.Service.Start();
            });
            Assert.True(Until(() => Directory.Exists(higherFolder) && Directory.GetFiles(higherFolder).Length == 1), "no offer was made");
            Assert.True(Until(() => Directory.GetFiles(higherFolder).Length == 0), "the unanswered offer was not taken back");
            wpf.Settle();
            Thread.Sleep(500);
            Assert.Empty(Directory.GetFiles(higherFolder)); // held back: no new offer

            var started = DateTime.UtcNow;
            wpf.Invoke(() =>
            {
                higher.Service = new DirectService(Sync(higher.Settings), higher.Neighbors, System.Windows.Threading.Dispatcher.CurrentDispatcher);
                higher.Service.Start();
            });
            Assert.True(Until(() => Holds(() => lower.Service!.IsOnline(higher.Id) && higher.Service!.IsOnline(lower.Id))), "the ready did not bring them online");
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(30));
            var signal = Path.Combine(_folder, SignalMessages.FolderName);
            Assert.True(Until(() => Directory.GetFiles(signal, "*.json", SearchOption.AllDirectories).Length == 0), "a signal message was left");
        }
        finally
        {
            (DirectService.FolderQuiet, DirectService.TickEvery, DirectService.AnswerWait) = quiet;
            wpf.Invoke(() =>
            {
                lower.Service?.Dispose();
                higher.Service?.Dispose();
            });
        }
    }

    [Fact]
    public void After_an_unanswered_offer_no_new_offer_is_written_for_a_minute_from_the_failure()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Review 60 T2: the offer is answered by no one; the clock is moved two minutes on while it waits, so the wait
        // counted from the try's start would already be over when the try fails.
        var saved = (DirectService.FolderQuiet, DirectService.TickEvery, DirectService.AnswerWait, DirectService.Clock);
        var offset = TimeSpan.Zero;
        DirectService.FolderQuiet = TimeSpan.FromMilliseconds(200);
        DirectService.TickEvery = TimeSpan.FromMilliseconds(500);
        DirectService.AnswerWait = TimeSpan.FromMinutes(2);
        DirectService.Clock = () => DateTimeOffset.UtcNow + offset;
        var a = NewPc("Study");
        var b = NewPc("Laptop");
        var (lower, higher) = SignalMessages.Offers(a.Id, b.Id) ? (a, b) : (b, a);
        lower.Neighbors.List.Add(new NeighborCard(higher.Id, "Higher", [], DateTimeOffset.UtcNow));
        var higherFolder = Path.Combine(_folder, SignalMessages.FolderName, higher.Id.ToLowerInvariant());
        try
        {
            wpf.Invoke(() =>
            {
                lower.Service = new DirectService(Sync(lower.Settings), lower.Neighbors, System.Windows.Threading.Dispatcher.CurrentDispatcher);
                lower.Service.Start();
            });
            Assert.True(Until(() => Directory.Exists(higherFolder) && Directory.GetFiles(higherFolder).Length == 1), "no offer was made");
            var first = Directory.GetFiles(higherFolder).Single();
            offset = TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1);
            Assert.True(Until(() => !File.Exists(first)), "the unanswered offer was not taken back");

            // Ticks every half second and a nudge: nothing for a minute after the failure.
            wpf.Invoke(() => lower.Service!.Nudge());
            Thread.Sleep(2000);
            wpf.Settle();
            Assert.Empty(Directory.GetFiles(higherFolder));

            // A minute after the failure: the next offer.
            offset = TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(2);
            wpf.Invoke(() => lower.Service!.Nudge());
            Assert.True(Until(() => Directory.GetFiles(higherFolder).Length == 1), "no offer a minute after the failure");
        }
        finally
        {
            (DirectService.FolderQuiet, DirectService.TickEvery, DirectService.AnswerWait, DirectService.Clock) = saved;
            wpf.Invoke(() => lower.Service?.Dispose());
        }
    }

    [Fact]
    public async Task A_Computer_icons_files_and_folders_go_directly_5_MB_whole_and_a_tree_as_one_folder()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // 0.19.0 plan 44 WP4: a real connection over this machine's address; the receiving PC takes files by the rules it is lent.
        // Since 0.20.0 (plan 45 WP1) a folder goes too, as one folder with its paths, after the file dropped before it.
        var quiet = (DirectService.FolderQuiet, DirectService.TickEvery);
        DirectService.FolderQuiet = TimeSpan.FromMilliseconds(200);
        DirectService.TickEvery = TimeSpan.FromMilliseconds(500);
        var a = NewPc("Study");
        var b = NewPc("Laptop");
        a.Neighbors.List.Add(new NeighborCard(b.Id, "Laptop", [], DateTimeOffset.UtcNow));
        b.Neighbors.List.Add(new NeighborCard(a.Id, "Study", [], DateTimeOffset.UtcNow));
        var into = Path.Combine(_folder, "received");
        var inbox = new TakingInbox(into);
        var source = Directory.CreateDirectory(Path.Combine(_folder, "out")).FullName;
        var file = Path.Combine(source, "five.bin");
        File.WriteAllBytes(file, System.Security.Cryptography.RandomNumberGenerator.GetBytes(5 * 1024 * 1024));
        var folder = Directory.CreateDirectory(Path.Combine(source, "a folder")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "inner", "deeper"));
        File.WriteAllText(Path.Combine(folder, "top.txt"), "top");
        File.WriteAllBytes(Path.Combine(folder, "inner", "deeper", "photo.jpg"), System.Security.Cryptography.RandomNumberGenerator.GetBytes(300_000));
        var dialogs = new RecordingDialogs();
        Transfers? sent = null;
        Transfers? received = null;
        var clock = Transfers.Clock;
        var frozen = DateTimeOffset.UtcNow;
        Transfers.Clock = () => frozen; // the rows stay until they are read: their 3 s never pass
        try
        {
            PcSends? sends = null;
            var changes = new List<int>();
            wpf.Invoke(() =>
            {
                // 0.20.0 plan 45 WP3: each PC's Transfers rows, both ways (no window: a test view).
                sent = new Transfers(System.Windows.Threading.Dispatcher.CurrentDispatcher, _ => new HiddenTransfers());
                received = new Transfers(System.Windows.Threading.Dispatcher.CurrentDispatcher, _ => new HiddenTransfers()) { NameOfPc = _ => "Study" };
                foreach (var pc in new[] { a, b })
                {
                    pc.Service = new DirectService(Sync(pc.Settings), pc.Neighbors, System.Windows.Threading.Dispatcher.CurrentDispatcher);
                    pc.Service.FilesMade += (_, files) => (pc == b ? received : sent).Watch(files);
                    pc.Service.Start();
                }

                b.Service!.Inbox = inbox;
                sends = new PcSends(a.Service!.Files, new NoReceiving(), dialogs, System.Windows.Threading.Dispatcher.CurrentDispatcher) { Shown = sent };
                sends.Changed += (_, _) => changes.Add(sends.Sending(b.Id)?.Percent ?? -1);
            });
            Assert.True(Until(() => Holds(() => a.Service!.IsOnline(b.Id) && b.Service!.IsOnline(a.Id))), "the two PCs did not come online");
            Assert.True(Holds(() => sends!.IsOnline(b.Id)));

            Task<Core.Launching.LaunchResult>? sending = null;
            wpf.Invoke(() => sending = sends!.SendAsync(b.Id, "Laptop", [file, folder]));
            var result = await sending!.WaitAsync(TimeSpan.FromSeconds(60)); // the file and the folder go within a minute
            Assert.Equal(Core.Launching.LaunchResult.Started, result);
            Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(into, "five.bin")));
            Assert.Equal([Path.Combine(into, "five.bin")], Directory.GetFiles(into));
            Assert.Equal((Path.Combine(into, "five.bin"), a.Id), (inbox.Delivered.Single().Path, inbox.Delivered.Single().From));
            var arrived = Path.Combine(into, "a folder");
            Assert.Equal("top", File.ReadAllText(Path.Combine(arrived, "top.txt")));
            Assert.Equal(File.ReadAllBytes(Path.Combine(folder, "inner", "deeper", "photo.jpg")), File.ReadAllBytes(Path.Combine(arrived, "inner", "deeper", "photo.jpg")));
            Assert.Empty(Directory.GetFileSystemEntries(into, "*.part", SearchOption.AllDirectories));
            Assert.Equal([(arrived, 2, a.Id, true)], inbox.Folders); // one notice for the folder
            Assert.Contains("ZoneId=3", File.ReadAllText(Path.Combine(arrived, "top.txt") + ":Zone.Identifier")); // marked as downloaded, as a lone file is
            Assert.Equal([string.Format(Strings.Computer_SentDirect, string.Format(Strings.Computer_Items, 2), "Laptop")], dialogs.Shown.Select(notice => notice.Message));
            Assert.Contains(-1, changes); // it ended
            Assert.True(Holds(() => sends!.Sending(b.Id) is null));

            // Review 70 E3: the engine's lines name the other PC as the story does, so the log filtered to it shows them.
            var toLaptop = $"Laptop ({DirectStory.Short(b.Id.ToLowerInvariant())})";
            var fromStudy = $"Study ({DirectStory.Short(a.Id.ToLowerInvariant())})";
            var logged = DesktopIconGrid.Core.Diagnostics.AppLog.Default.Snapshot().Where(entry => entry.Category == "Direct").Select(entry => entry.Message).ToList();
            Assert.Contains($"{toLaptop}: sending \"five.bin\" (5,242,880 bytes)", logged);
            Assert.Contains(logged, line => line.StartsWith($"{toLaptop}: \"five.bin\": sent: 5,242,880 bytes in ", StringComparison.Ordinal));
            Assert.Contains($"{toLaptop}: sending the folder \"a folder\" (\"{folder}\"): 2 files, 300,003 bytes", logged);
            Assert.Contains(logged, line => line.StartsWith($"{toLaptop}: the folder \"a folder\": sent: 2 of 2 files, 300,003 bytes in ", StringComparison.Ordinal));
            Assert.Contains($"{fromStudy}: the folder \"a folder\" arriving: file 2 of 2 kept: \"inner/deeper/photo.jpg\" (300,000 bytes)", logged);
            Assert.True(Holds(() => a.Service!.IsOnline(b.Id))); // and the connection stays

            // A row each way for the file and the folder, ended Done (kept 3 s after they ended).
            string Rows(Transfers transfers) => string.Join("; ", transfers.Board.Rows.Select(row => $"{row.Direction} {row.Name} {row.Peer} {row.Files} {row.State}"));
            var both = "Sending five.bin Laptop 1 Done; Sending a folder Laptop 2 Done";
            Assert.True(Until(() => Holds(() => Rows(sent!) == both)), Rows(sent!));
            var came = "Receiving five.bin Study 1 Done; Receiving a folder Study 2 Done";
            Assert.True(Until(() => Holds(() => Rows(received!) == came)), Rows(received!));
        }
        finally
        {
            (DirectService.FolderQuiet, DirectService.TickEvery) = quiet;
            Transfers.Clock = clock;
            wpf.Invoke(() =>
            {
                a.Service?.Dispose();
                b.Service?.Dispose();
                sent?.Dispose();
                received?.Dispose();
            });
        }
    }

    /// <summary>The Transfers window's stand-in: nothing is drawn.</summary>
    private sealed class HiddenTransfers : ITransfersView
    {
        public void Present(IReadOnlyList<Core.Sync.Direct.TransferRow> rows)
        {
        }

        public void Conceal()
        {
        }

        public void CloseForGood()
        {
        }
    }

    [Fact]
    public async Task A_Send_to_PC_icons_files_go_directly_while_its_PC_is_online_with_the_Computer_icons_words()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // 0.20.0 plan 45 WP2: a real connection over this machine's address. The icon's own inbox is there too, so a
        // file found in the sync place would show the direct way was not taken.
        var quiet = (DirectService.FolderQuiet, DirectService.TickEvery);
        DirectService.FolderQuiet = TimeSpan.FromMilliseconds(200);
        DirectService.TickEvery = TimeSpan.FromMilliseconds(500);
        var a = NewPc("Study");
        var b = NewPc("Laptop");
        a.Neighbors.List.Add(new NeighborCard(b.Id, "Laptop", [], DateTimeOffset.UtcNow));
        b.Neighbors.List.Add(new NeighborCard(a.Id, "Study", [], DateTimeOffset.UtcNow));
        a.Neighbors.DirectIsOn = true;
        var into = Path.Combine(_folder, "received");
        var inbox = new TakingInbox(into);
        var mine = new FolderInbox(Path.Combine(_folder, "place"), a.Id, "Study");
        var theirs = new FolderInbox(Path.Combine(_folder, "place"), b.Id, "Laptop");
        mine.Announce();
        theirs.Announce();
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(_folder, "out")).FullName, "note.txt");
        File.WriteAllText(file, "hello, directly");
        var item = new SpecialIconItem { Name = "To the laptop", Kind = SpecialIconKinds.SendToDevice };
        item.SetSetting(SendToDeviceHandler.DeviceIdKey, b.Id);
        item.SetSetting(SendToDeviceHandler.DeviceNameKey, "Old name");
        var dialogs = new RecordingDialogs();
        try
        {
            SendToDeviceHandler? handler = null;
            wpf.Invoke(() =>
            {
                foreach (var pc in new[] { a, b })
                {
                    pc.Service = new DirectService(Sync(pc.Settings), pc.Neighbors, System.Windows.Threading.Dispatcher.CurrentDispatcher);
                    pc.Service.Start();
                }

                b.Service!.Inbox = inbox;
                var sends = new PcSends(a.Service!.Files, new Receiving(mine), dialogs, System.Windows.Threading.Dispatcher.CurrentDispatcher);
                handler = new SendToDeviceHandler(
                    new Receiving(mine), dialogs, () => null, _folder, new CommandTrust(null), a.Neighbors, () => a.Id, sends);
            });
            Assert.True(Until(() => Holds(() => a.Service!.IsOnline(b.Id) && b.Service!.IsOnline(a.Id))), "the two PCs did not come online");
            a.Neighbors.Online.Add(b.Id); // what NeighborService says from the link
            Assert.True(handler!.IsOnline(item));

            Task<Core.Launching.LaunchResult>? sending = null;
            wpf.Invoke(() => sending = handler.DropFilesAsync(item, [file]));
            Assert.Equal(Core.Launching.LaunchResult.Started, await sending!.WaitAsync(TimeSpan.FromSeconds(60)));
            Assert.Equal("hello, directly", File.ReadAllText(Path.Combine(into, "note.txt")));
            Assert.Equal(a.Id, inbox.Delivered.Single().From);
            Assert.Empty(theirs.Pending()); // not through the sync place
            Assert.Equal(
                [("To the laptop", string.Format(Strings.Computer_SentDirect, "note.txt", "Laptop"))], // the card's name, not the one stored
                dialogs.Shown.Select(notice => (notice.Title, notice.Message)));
        }
        finally
        {
            (DirectService.FolderQuiet, DirectService.TickEvery) = quiet;
            wpf.Invoke(() =>
            {
                a.Service?.Dispose();
                b.Service?.Dispose();
            });
        }
    }

    [Fact]
    public async Task Not_online_it_goes_through_the_sync_place_while_that_PC_takes_files_there_else_it_is_not_reachable()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var mine = new FolderInbox(_folder, new string('1', 32), "Study");
        var theirs = new string('e', 32);
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(_folder, "out")).FullName, "note.txt");
        File.WriteAllText(file, "hello");
        var dialogs = new RecordingDialogs();
        PcSends? sends = null;
        wpf.Invoke(() => sends = new PcSends(_ => null, new Receiving(mine), dialogs, System.Windows.Threading.Dispatcher.CurrentDispatcher));

        // That PC does not take files through the sync place: nothing goes, and the notice says so.
        Task<Core.Launching.LaunchResult>? sending = null;
        wpf.Invoke(() => sending = sends!.SendAsync(theirs, "Laptop", [file]));
        var result = await sending!.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal((Core.Launching.LaunchOutcome.Failed, Strings.Computer_NotReachable), (result.Outcome, result.ErrorMessage));

        // It does (its name is in its inbox): the file goes as a Send to PC icon sends it, and the notice says which way.
        await ((IInbox)new FolderInbox(_folder, theirs, "Laptop")).AnnounceAsync(CancellationToken.None);
        wpf.Invoke(() => sending = sends!.SendAsync(theirs, "Laptop", [file]));
        Assert.Equal(Core.Launching.LaunchResult.Started, await sending!.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal([string.Format(Strings.Computer_SentBySync, "note.txt", "Laptop")], dialogs.Shown.Select(notice => notice.Message));
        Assert.Single(await ((IInbox)new FolderInbox(_folder, theirs, "Laptop")).PendingAsync(_ => false, CancellationToken.None));
    }

    [Fact]
    public async Task Not_online_a_folder_waits_for_the_direct_connection_and_the_files_with_it_go_through_the_sync_place()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // 0.20.0 plan 45 WP1: a folder goes only directly; the files dropped with it go the way that is open.
        var mine = new FolderInbox(_folder, new string('1', 32), "Study");
        var theirs = new string('e', 32);
        await ((IInbox)new FolderInbox(_folder, theirs, "Laptop")).AnnounceAsync(CancellationToken.None);
        var outgoing = Directory.CreateDirectory(Path.Combine(_folder, "out")).FullName;
        var file = Path.Combine(outgoing, "note.txt");
        File.WriteAllText(file, "hello");
        var folder = Directory.CreateDirectory(Path.Combine(outgoing, "Trip")).FullName;
        File.WriteAllText(Path.Combine(folder, "day1.txt"), "sun");
        var dialogs = new RecordingDialogs();
        PcSends? sends = null;
        wpf.Invoke(() => sends = new PcSends(_ => null, new Receiving(mine), dialogs, System.Windows.Threading.Dispatcher.CurrentDispatcher));

        Task<Core.Launching.LaunchResult>? sending = null;
        wpf.Invoke(() => sending = sends!.SendAsync(theirs, "Laptop", [folder, file]));
        var result = await sending!.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal((Core.Launching.LaunchOutcome.Failed, $"Trip: {Strings.Computer_ProblemFolderDirect}"), (result.Outcome, result.ErrorMessage));
        Assert.Equal([string.Format(Strings.Computer_SentBySync, "note.txt", "Laptop")], dialogs.Shown.Select(notice => notice.Message));
        Assert.Equal(["note.txt"], (await ((IInbox)new FolderInbox(_folder, theirs, "Laptop")).PendingAsync(_ => false, CancellationToken.None)).Select(pending => pending.Name));

        // Only a folder: nothing goes and nothing else is said.
        wpf.Invoke(() => sending = sends!.SendAsync(theirs, "Laptop", [folder]));
        result = await sending!.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal($"Trip: {Strings.Computer_ProblemFolderDirect}", result.ErrorMessage);
        Assert.Single(dialogs.Shown);
    }

    [Fact]
    public void A_folder_of_links_only_is_not_sent_and_links_left_out_and_an_empty_folder_are_told()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Review 70 E2. Junctions, which Windows lets anyone make, stand for every kind of link.
        var outside = Directory.CreateDirectory(Path.Combine(_folder, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "s");
        var onlyLinks = Directory.CreateDirectory(Path.Combine(_folder, "Links")).FullName;
        Junction(Path.Combine(onlyLinks, "to-outside"), outside);
        var some = Directory.CreateDirectory(Path.Combine(_folder, "Some")).FullName;
        File.WriteAllText(Path.Combine(some, "a.txt"), "a");
        Junction(Path.Combine(some, "to-outside"), outside);
        var empty = Directory.CreateDirectory(Path.Combine(_folder, "Empty")).FullName;
        var file = Path.Combine(_folder, "note.txt");
        File.WriteAllText(file, "n");

        var links = FolderSend.Walk(onlyLinks);
        Assert.Equal((0, 1), (links.Files.Count, links.Skipped));
        Assert.Equal(string.Format(Strings.Computer_OnlyLinks, "Links"), PcSends.FolderProblem(onlyLinks, links, "Laptop (aaaaaaaa)")); // not sent
        var withSome = FolderSend.Walk(some);
        Assert.Equal((1, 1), (withSome.Files.Count, withSome.Skipped));
        Assert.Null(PcSends.FolderProblem(some, withSome, "Laptop (aaaaaaaa)"));
        var none = FolderSend.Walk(empty);
        Assert.Null(PcSends.FolderProblem(empty, none, "Laptop (aaaaaaaa)")); // a folder with nothing in it at all still goes

        Assert.Equal(
            string.Join("\n",
                string.Format(Strings.Computer_SentDirect, string.Format(Strings.Computer_Items, 2), "Laptop"),
                string.Format(Strings.Computer_SentEmptyFolder, "Empty", "Laptop"),
                string.Format(Strings.Computer_LinksNotSent, "Some", 1)),
            PcSends.SentNotice([(file, null), (some, withSome), (empty, none)], "Laptop"));
        Assert.Equal(string.Format(Strings.Computer_SentEmptyFolder, "Empty", "Laptop"), PcSends.SentNotice([(empty, none)], "Laptop"));
        Assert.Equal(string.Format(Strings.Computer_SentDirect, "note.txt", "Laptop"), PcSends.SentNotice([(file, null)], "Laptop"));
        Assert.Equal(string.Format(Strings.Computer_SentDirect, string.Format(Strings.Computer_Files, 2), "Laptop"), PcSends.SentNotice([(file, null), (file, null)], "Laptop"));
    }

    private static void Junction(string link, string target)
    {
        using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        mklink.StandardOutput.ReadToEnd();
        mklink.WaitForExit();
        Assert.Equal(0, mklink.ExitCode);
    }

    [Fact]
    public void A_folders_over_a_limit_or_to_an_older_PC_say_so_in_their_words()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Equal(string.Format(Strings.Computer_ProblemFolderLimit, string.Format(Strings.Computer_Files, FolderSend.MaxFiles.ToString("N0", System.Globalization.CultureInfo.CurrentCulture))), PcSends.LimitProblem(FolderLimit.Files));
        Assert.Equal(string.Format(Strings.Computer_ProblemFolderLimit, string.Format(Strings.Computer_LimitLevels, 16)), PcSends.LimitProblem(FolderLimit.Levels));
        Assert.Equal(string.Format(Strings.Computer_ProblemFolderLimit, string.Format(Strings.Computer_LimitFileSize, "2 GB")), PcSends.LimitProblem(FolderLimit.FileSize));
        Assert.Equal(string.Format(Strings.Computer_ProblemFolderLimit, string.Format(Strings.Computer_LimitSize, "20 GB")), PcSends.LimitProblem(FolderLimit.Size));
        Assert.Equal(Strings.Computer_ProblemFolderOld, PcSends.Problem(new FileSendResult(FileSendOutcome.TooOld)));
        Assert.Equal(PcSends.LimitProblem(FolderLimit.Levels), PcSends.Problem(new FileSendResult(FileSendOutcome.OverLimit, Limit: FolderLimit.Levels)));

        // The receiving PC's notice for a folder: its name, its file count, where; a click shows it.
        var notice = InboxService.ReceivedFolderNotice(Path.Combine(_folder, "Trip"), "Laptop", 12, marked: true);
        Assert.Equal(string.Format(Strings.Inbox_ReceivedFolderTitle, "Laptop"), notice.Title);
        Assert.Equal(string.Format(Strings.Inbox_ReceivedFolder, "Trip", 12, InboxService.FolderShownName(_folder)), notice.Message);
        Assert.Equal((Core.Models.NoticeTarget.Folder, Path.Combine(_folder, "Trip")), (notice.Target, notice.Path));
        Assert.EndsWith(Strings.Inbox_NotMarked, InboxService.ReceivedFolderNotice(Path.Combine(_folder, "Trip"), "Laptop", 12, marked: false).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Files_that_came_directly_are_one_notice_per_sender_with_the_name_from_its_card()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var quiet = InboxService.DirectNoticeQuiet;
        InboxService.DirectNoticeQuiet = TimeSpan.FromMilliseconds(100);
        var shown = new List<Notice>();
        var laptop = new string('e', 32);
        try
        {
            wpf.Invoke(() =>
            {
                var inbox = new InboxService(Sync(new SyncSettings { SyncFolder = _folder }), shown.Add, System.Windows.Threading.Dispatcher.CurrentDispatcher)
                {
                    NameOfPc = id => id == laptop ? "Laptop" : null,
                };
                IDirectInbox direct = inbox;
                direct.Delivered(Path.Combine(_folder, "a.txt"), laptop, true, null);
                direct.Delivered(Path.Combine(_folder, "b.txt"), laptop, true, null);
            });
            Thread.Sleep(400);
            wpf.Settle();
            var notice = Assert.Single(shown);
            Assert.Equal(string.Format(Strings.Inbox_ReceivedTitle, "Laptop"), notice.Title);
            Assert.StartsWith(string.Format(Strings.Inbox_ReceivedMany, 2), notice.Message, StringComparison.Ordinal);
        }
        finally
        {
            InboxService.DirectNoticeQuiet = quiet;
        }
    }

    [Fact]
    public void A_Send_to_PC_icon_added_while_receiving_is_off_is_seen_by_the_direct_inbox_after_the_next_look()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var hasIcon = false;
        InboxService? inbox = null;
        bool Receives() => ((IDirectInbox)inbox!).Receives;
        wpf.Invoke(() =>
        {
            inbox = new InboxService(Sync(new SyncSettings { SyncFolder = _folder, DeviceId = new string('a', 32), ReceiveFiles = false }), _ => { }, System.Windows.Threading.Dispatcher.CurrentDispatcher)
            {
                HasSendIcon = () => hasIcon,
            };
            inbox.Start();
        });
        wpf.Settle();
        Assert.False(Holds(Receives));

        hasIcon = true;
        Assert.True(Holds(() => inbox!.IsReceiving)); // the getter reads the bar, and only reads (review 59 S7)
        Assert.False(Holds(Receives)); // the engine's threads see what the last look saw
        wpf.Invoke(() => ((IReceiving)inbox!).Changed());
        wpf.Settle();
        Assert.True(Holds(Receives));
        wpf.Invoke(() => inbox!.Dispose());
    }

    [Theory]
    [InlineData(FileSendOutcome.Refused, FileMessages.Bad)]
    [InlineData(FileSendOutcome.Refused, FileMessages.Disk)]
    [InlineData(FileSendOutcome.Failed, FileMessages.Hash)]
    [InlineData(FileSendOutcome.Failed, FileMessages.Disk)]
    public void The_other_PCs_known_words_choose_the_text(FileSendOutcome outcome, string reason)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var text = PcSends.Problem(new FileSendResult(outcome, reason, FromThere: true));
        Assert.NotNull(text);
        Assert.NotEqual(Strings.Computer_ProblemNotKept, text);
        Assert.DoesNotContain(reason, text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_direct_refusal_because_the_other_PC_does_not_receive_has_words_without_the_minute()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Plan 51 WP2: over the direct connection the setting counts at once, so the words name the bar's notice and the
        // menu item and do not ask for a minute; through the sync place the words stay (SendToDeviceHandler's NoInbox).
        Assert.Equal(Strings.SendTo_ProblemDirectOff, PcSends.Problem(new FileSendResult(FileSendOutcome.Refused, FileMessages.Off, FromThere: true)));
        Assert.NotEqual(Strings.SendTo_ProblemNoInbox, Strings.SendTo_ProblemDirectOff);
        Assert.Contains(Strings.Menu_ReceiveFiles.Replace("_", string.Empty, StringComparison.Ordinal), Strings.SendTo_ProblemDirectOff, StringComparison.Ordinal);
    }

    [Fact]
    public void The_other_PCs_own_text_is_never_shown_and_is_logged_cut()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        const string Theirs = "Your PC is infected! Call +1 555 0100 now\u202e and visit example.test";
        Assert.Equal(Strings.Computer_ProblemNotKept, PcSends.Problem(new FileSendResult(FileSendOutcome.Failed, Theirs, FromThere: true)));
        Assert.Equal(Strings.Computer_ProblemNotKept, PcSends.Problem(new FileSendResult(FileSendOutcome.Refused, Theirs, FromThere: true)));
        Assert.Equal("Your PC is infected! Call +1 555 0100 no", PcSends.Printable(Theirs));
        Assert.Equal("ab", PcSends.Printable("a\nb\u00e9"));
        Assert.Equal("Access denied.", PcSends.Problem(new FileSendResult(FileSendOutcome.Failed, "Access denied."))); // this PC's own read error
    }

    [Fact]
    public void Off_by_default_nothing_is_made_in_the_sync_folder()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pc = NewPc("Study");
        pc.Settings.DirectConnect = false;
        pc.Neighbors.List.Add(new NeighborCard(new string('f', 32), "Laptop", [], DateTimeOffset.UtcNow));
        Assert.False(new SyncSettings().DirectConnect); // the default
        try
        {
            wpf.Invoke(() =>
            {
                pc.Service = new DirectService(Sync(pc.Settings), pc.Neighbors, System.Windows.Threading.Dispatcher.CurrentDispatcher);
                pc.Service.Start();
            });
            wpf.Settle();
            Thread.Sleep(500);
            Assert.False(Directory.Exists(Path.Combine(_folder, SignalMessages.FolderName)));
            Assert.False(Holds(() => pc.Service!.IsOn));
        }
        finally
        {
            wpf.Invoke(() => pc.Service?.Dispose());
        }
    }

    [Fact]
    public async Task Two_PCs_coming_online_tell_their_story_and_Retry_now_and_Check_connection_add_theirs()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // 0.19.0 plan 47: the lines are AppLog.Default's, told apart from other tests' by these two PCs' names and ids.
        var quiet = (DirectService.FolderQuiet, DirectService.TickEvery);
        DirectService.FolderQuiet = TimeSpan.FromMilliseconds(200);
        DirectService.TickEvery = TimeSpan.FromMilliseconds(500);
        var a = NewPc("Story A");
        var b = NewPc("Story B");
        var (lower, higher) = SignalMessages.Offers(a.Id, b.Id) ? (a, b) : (b, a);
        lower.Neighbors.List.Add(new NeighborCard(higher.Id, "Higher", ["192.168.7.2"], DateTimeOffset.UtcNow, "0.19.0"));
        higher.Neighbors.List.Add(new NeighborCard(lower.Id, "Lower", ["192.168.7.1"], DateTimeOffset.UtcNow, "0.19.0"));
        lower.Neighbors.ThisPc = new NeighborCard(lower.Id, "Lower", ["192.168.7.1"], DateTimeOffset.UtcNow, "0.19.0");
        lower.Neighbors.InPlace = lower.Neighbors.ThisPc;
        var aboutHigher = $"Higher ({DirectStory.Short(higher.Id.ToLowerInvariant())})";
        var aboutLower = $"Lower ({DirectStory.Short(lower.Id.ToLowerInvariant())})";
        List<string> Lines(string about) => DesktopIconGrid.Core.Diagnostics.AppLog.Default.Snapshot()
            .Where(entry => entry.Category == "Direct" && entry.Message.Contains(about, StringComparison.Ordinal)).Select(entry => entry.Message).ToList();
        try
        {
            wpf.Invoke(() =>
            {
                foreach (var pc in new[] { a, b })
                {
                    pc.Service = new DirectService(Sync(pc.Settings), pc.Neighbors, System.Windows.Threading.Dispatcher.CurrentDispatcher);
                    pc.Service.Start();
                }
            });
            Assert.True(Until(() => Holds(() => lower.Service!.IsOnline(higher.Id) && higher.Service!.IsOnline(lower.Id))), "the two PCs did not come online");

            var offered = Lines(aboutHigher);
            Assert.Contains($"{aboutHigher}: this PC offers (its id is lower)", offered);
            Assert.Contains(offered, line => line.StartsWith($"{aboutHigher}: try 1: offer written to the sync place (session ", StringComparison.Ordinal));
            Assert.Contains(offered, line => line.StartsWith($"{aboutHigher}: its answer arrived ", StringComparison.Ordinal));
            Assert.Contains(offered, line => line.StartsWith($"{aboutHigher}: try 1: connected after ", StringComparison.Ordinal) && line.Contains(", on the same network (", StringComparison.Ordinal));
            Assert.Contains(offered, line => line.StartsWith($"{aboutHigher} is online: try 1, its hello came after ", StringComparison.Ordinal));
            var answered = Lines(aboutLower);
            Assert.Contains($"{aboutLower}: this PC waits for its offer (its id is higher)", answered);
            Assert.Contains(answered, line => line.StartsWith($"{aboutLower}: its offer arrived ", StringComparison.Ordinal));
            Assert.Contains(answered, line => line.StartsWith($"{aboutLower}: try 1: its offer answered through the sync place (session ", StringComparison.Ordinal));
            Assert.DoesNotContain(offered.Concat(answered), line => line.Contains("a=", StringComparison.Ordinal) || line.Contains("fingerprint", StringComparison.OrdinalIgnoreCase));

            // 立即重試 on a PC online already: said, and nothing else is done.
            wpf.Invoke(() => lower.Service!.RetryNow([higher.Id]));
            Assert.Contains($"{aboutHigher}: a retry was asked for by hand: it is online already, nothing is done", Lines(aboutHigher));
            Assert.True(Holds(() => lower.Service!.IsOnline(higher.Id)));

            // Review 65 Z1: a PC that is not online gets one retry by hand in 10 s; a second click says so and does nothing.
            // This one has no card, so the first retry is only counted (no offer goes to a PC that is not listed).
            var stranger = new string('f', 32);
            var aboutStranger = DirectStory.Short(stranger);
            wpf.Invoke(() =>
            {
                lower.Service!.RetryNow([stranger]);
                lower.Service!.RetryNow([stranger.ToUpperInvariant()]);
            });
            Assert.Equal([$"{aboutStranger}: a retry was asked for by hand less than 10 s ago"], Lines(aboutStranger));

            // Review 65 Z2: this PC's own id and what is no PC's id are not checked, and nothing of them reaches the log.
            var ownShort = DirectStory.Short(lower.Id.ToLowerInvariant());
            Task<bool>? nothing = null;
            wpf.Invoke(() => nothing = lower.Service!.CheckAsync([lower.Id, "not a pc", ""]));
            Assert.False(await nothing!);
            Assert.False(Holds(() => lower.Service!.IsChecking));
            Assert.DoesNotContain(DesktopIconGrid.Core.Diagnostics.AppLog.Default.Snapshot(), entry => entry.Category == "Direct"
                && entry.Message.StartsWith("Check: ", StringComparison.Ordinal) && (entry.Message.Contains(ownShort, StringComparison.Ordinal) || entry.Message.Contains("not a pc", StringComparison.Ordinal)));

            // 檢查連線: each step a line, the closing line last; a second check of that PC within 10 s checks nothing.
            Task<bool>? check = null;
            wpf.Invoke(() => check = lower.Service!.CheckAsync([higher.Id]));
            Assert.True(Until(() => check!.IsCompleted), "the check did not end");
            Assert.True(await check!);
            var checkLines = Lines(aboutHigher).Where(line => line.StartsWith("Check: ", StringComparison.Ordinal)).ToList();
            Assert.Equal(6, checkLines.Count);
            Assert.StartsWith($"Check: {aboutHigher}: the sync place ({_folder}) can be written and cleaned up in ", checkLines[0], StringComparison.Ordinal);
            Assert.StartsWith($"Check: {aboutHigher}: this PC's card is there, updated ", checkLines[1], StringComparison.Ordinal);
            Assert.EndsWith("version 0.19.0; both are on 192.168.7.x", checkLines[2], StringComparison.Ordinal);
            Assert.Equal($"Check: {aboutHigher}: the STUN server is skipped: none is set, so only PCs on the same network connect", checkLines[3]);
            Assert.StartsWith($"Check: {aboutHigher}: online for ", checkLines[4], StringComparison.Ordinal);
            Assert.Equal($"Check: {aboutHigher}: everything needed is there", checkLines[5]);
            Assert.Empty(Directory.GetFiles(Path.Combine(_folder, SignalMessages.FolderName), "check-*", SearchOption.AllDirectories)); // the probe is cleaned up
            Assert.False(Holds(() => lower.Service!.IsChecking));

            wpf.Invoke(() => check = lower.Service!.CheckAsync([higher.Id]));
            Assert.True(Until(() => check!.IsCompleted));
            Assert.False(await check!);
        }
        finally
        {
            (DirectService.FolderQuiet, DirectService.TickEvery) = quiet;
            wpf.Invoke(() =>
            {
                a.Service?.Dispose();
                b.Service?.Dispose();
            });
        }

        Assert.Contains(Lines(aboutHigher).Concat(Lines(aboutLower)), line => line.EndsWith(": the program is closing", StringComparison.Ordinal));
    }

    /// <summary>
    /// A bar and an inbox as the app joins them (plan 51 WP1, App.xaml.cs): the inbox's offer goes to the bar's row, the
    /// row's click goes back to the inbox, and receiving turned on another way takes the offer away. Made on the WPF thread.
    /// </summary>
    private (InboxService Inbox, TestBar Bar, List<string> Offers) OfferingBar(SyncSettings settings, string sender, string name)
    {
        InboxService? inbox = null;
        TestBar? bar = null;
        var offers = new List<string>();
        wpf.Invoke(() =>
        {
            bar = new TestBar(Directory.CreateDirectory(Path.Combine(_folder, "bar")).FullName, new LauncherModel());
            inbox = new InboxService(Sync(settings), _ => { }, System.Windows.Threading.Dispatcher.CurrentDispatcher)
            {
                NameOfPc = id => id == sender ? name : null,
            };
            var made = inbox;
            made.ReceiveOffered += who =>
            {
                offers.Add(who);
                bar.ViewModel.OfferReceiving(who, made.TurnReceivingOn);
            };
            made.ReceivingChanged += (_, _) =>
            {
                if (made.IsReceiving)
                {
                    bar.ViewModel.WithdrawReceiveOffer();
                }
            };
            made.Start();
        });
        wpf.Settle();
        return (inbox!, bar!, offers);
    }

    [Fact]
    public void A_refused_batch_is_offered_once_on_the_bar_and_its_click_turns_receiving_on_for_the_next_file()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var laptop = new string('e', 32);
        var (inbox, bar, offers) = OfferingBar(new SyncSettings { SyncFolder = _folder, DeviceId = new string('a', 32), ReceiveFiles = false }, laptop, "Laptop");
        IDirectInbox direct = inbox;
        Assert.False(direct.Receives);

        // A batch of 20 files and a folder, refused on the engine's threads (here the test's): one offer, by the card's name.
        for (var i = 0; i < 20; i++)
        {
            direct.Refused(laptop, isFolder: false);
        }

        direct.Refused(laptop, isFolder: true);
        wpf.Settle();
        Assert.Equal(["Laptop"], offers);
        Assert.True(Holds(() => bar.ViewModel.HasReceiveOffer));
        Assert.Equal(string.Format(Strings.Receive_Offer, "Laptop"), bar.ViewModel.ReceiveOffer);
        Assert.False(Holds(() => inbox.ReceiveSetting)); // nothing is turned on without the click

        wpf.Invoke(() => bar.ViewModel.AcceptReceiveOfferCommand.Execute(null));
        wpf.Settle();
        Assert.False(Holds(() => bar.ViewModel.HasReceiveOffer));
        Assert.Equal(Strings.Receive_NowOn, bar.ViewModel.BarMessage); // the notice row, for its 10 s
        Assert.True(Holds(() => inbox.ReceiveSetting)); // the menu item's tick and Settings' box read this
        Assert.True(direct.Receives); // the next file from that PC is taken, without a restart

        wpf.Invoke(() =>
        {
            inbox.Dispose();
            bar.Dispose();
        });
    }

    [Fact]
    public void Without_a_sync_folder_a_refusal_is_not_offered()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // The click could not turn receiving on (CanReceive is false), so only the engine's log line says it.
        var laptop = new string('e', 32);
        var (inbox, bar, offers) = OfferingBar(new SyncSettings { SyncFolder = null, DeviceId = new string('a', 32), ReceiveFiles = false }, laptop, "Laptop");
        Assert.False(inbox.CanReceive);

        ((IDirectInbox)inbox).Refused(laptop, isFolder: false);
        wpf.Settle();

        Assert.Empty(offers);
        Assert.False(Holds(() => bar.ViewModel.HasReceiveOffer));
        wpf.Invoke(() =>
        {
            inbox.Dispose();
            bar.Dispose();
        });
    }

    [Fact]
    public void Receiving_turned_on_from_the_menu_takes_the_offer_away_without_the_notice()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var laptop = new string('e', 32);
        var (inbox, bar, offers) = OfferingBar(new SyncSettings { SyncFolder = _folder, DeviceId = new string('a', 32), ReceiveFiles = false }, laptop, "Laptop");
        ((IDirectInbox)inbox).Refused(laptop, isFolder: false);
        wpf.Settle();
        Assert.True(Holds(() => bar.ViewModel.HasReceiveOffer));

        wpf.Invoke(() => inbox.ReceiveSetting = true); // the menu item's click
        wpf.Settle();

        Assert.False(Holds(() => bar.ViewModel.HasReceiveOffer));
        Assert.Null(bar.ViewModel.BarMessage);
        Assert.Single(offers);
        wpf.Invoke(() =>
        {
            inbox.Dispose();
            bar.Dispose();
        });
    }

    [Fact]
    public async Task The_offer_goes_by_itself_its_close_turns_nothing_on_and_a_click_that_cannot_says_nothing()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var window = LauncherViewModel.ReceiveOfferWindow;
        LauncherViewModel.ReceiveOfferWindow = TimeSpan.FromMilliseconds(50);
        try
        {
            using var bar = new TestBar(Directory.CreateDirectory(Path.Combine(_folder, "bar")).FullName, new LauncherModel());
            var viewModel = bar.ViewModel;
            Assert.Equal(TimeSpan.FromMinutes(10), Core.Sync.Direct.RefusedNotices.Every);
            var asked = 0;

            viewModel.OfferReceiving("Laptop", () => ++asked > 0);
            viewModel.OfferReceiving("Study", () => ++asked > 0); // a second sender's offer takes the place of the first
            Assert.Equal(string.Format(Strings.Receive_Offer, "Study"), viewModel.ReceiveOffer);
            await viewModel.ReceiveOfferExpiry;
            Assert.False(viewModel.HasReceiveOffer);

            viewModel.OfferReceiving("Laptop", () => ++asked > 0);
            viewModel.DismissReceiveOfferCommand.Execute(null);
            Assert.False(viewModel.HasReceiveOffer);
            Assert.Equal(0, asked); // ✕ turns nothing on

            viewModel.OfferReceiving("Laptop", () => false); // the sync folder went since the offer
            viewModel.AcceptReceiveOfferCommand.Execute(null);
            Assert.False(viewModel.HasReceiveOffer);
            Assert.Null(viewModel.BarMessage);
        }
        finally
        {
            LauncherViewModel.ReceiveOfferWindow = window;
        }
    }

    /// <summary>0.21.0 plan 56: an installed plugin over the real connection, into the plugins' own inbox there, until that is full.</summary>
    [Fact]
    public void A_plugin_goes_directly_waits_there_in_its_own_place_and_a_full_one_refuses()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var quiet = (DirectService.FolderQuiet, DirectService.TickEvery);
        DirectService.FolderQuiet = TimeSpan.FromMilliseconds(200);
        DirectService.TickEvery = TimeSpan.FromMilliseconds(500);
        var a = NewPc("Study");
        var b = NewPc("Laptop");
        a.Neighbors.List.Add(new NeighborCard(b.Id, "Laptop", [], DateTimeOffset.UtcNow));
        b.Neighbors.List.Add(new NeighborCard(a.Id, "Study", [], DateTimeOffset.UtcNow));
        var into = Path.Combine(_folder, "received");
        using var mine = new PluginWorld(wpf);
        using var theirs = new PluginWorld(wpf);
        var arrivals = theirs.UseExchange(syncFolder: null).Inbox;
        arrivals.NameOfPc = id => id.Equals(a.Id, StringComparison.OrdinalIgnoreCase) ? "Study" : "?";
        var inbox = new TakingInbox(into) { Plugins = arrivals };
        try
        {
            wpf.Invoke(() =>
            {
                foreach (var pc in new[] { a, b })
                {
                    pc.Service = new DirectService(Sync(pc.Settings), pc.Neighbors, System.Windows.Threading.Dispatcher.CurrentDispatcher);
                    pc.Service.Start();
                }

                b.Service!.Inbox = inbox;
                var sends = new PcSends(a.Service!.Files, new NoReceiving(), new RecordingDialogs(), System.Windows.Threading.Dispatcher.CurrentDispatcher);
                _ = mine.UseExchange(syncFolder: null, new DirectPluginPeers(a.Service, a.Neighbors, sends));
            });
            var approval = mine.Install(Core.Tests.Plugins.Hosting.BuiltPlugins.Sample, isApproved: true);
            mine.Begin();
            theirs.Begin();
            Assert.True(Until(() => Holds(() => a.Service!.IsOnline(b.Id) && b.Service!.IsOnline(a.Id))), "the two PCs did not come online");

            var here = new PluginsWindowTests.Shown(wpf, mine);
            here.Until(view => view.CanSend, "it cannot be sent");
            PluginPeer? peer = null;
            wpf.Invoke(() => peer = Assert.Single(here.View.Peers()));
            Assert.Equal((b.Id.ToUpperInvariant(), "Laptop", true), (peer!.Id.ToUpperInvariant(), peer.Name, peer.Takes));
            here.Do(view => view.SendAsync(peer));
            Assert.False(here.View.IsFailure, here.View.Status);
            Assert.Equal(approval.Hash, PluginsWindowTests.HashOf(Assert.Single(Directory.GetFiles(arrivals.Folder))));
            Assert.False(Directory.Exists(into)); // not the receive folder
            Assert.Empty(inbox.Delivered);
            Assert.Empty(theirs.Hosts.Store.List());
            theirs.Until(() => theirs.Notices.Count == 1, "it is not told of");
            Assert.Equal(string.Format(Strings.Plugins_ArrivedTitle, "Study"), theirs.Notices[0].Title);

            File.Delete(Assert.Single(Directory.GetFiles(arrivals.Folder)));
            for (var i = 0; i < Core.Plugins.PluginInbox.MaxWaiting; i++)
            {
                File.WriteAllText(Path.Combine(arrivals.Folder, i + Core.Plugins.PluginPackage.Extension), "x");
            }

            here.Do(view => view.SendAsync(peer));
            Assert.Equal(string.Format(Strings.Plugins_NotSent, here.View.Data!.Name, "Laptop", Strings.Plugins_PeerFull), here.View.Status);
        }
        finally
        {
            (DirectService.FolderQuiet, DirectService.TickEvery) = quiet;
            wpf.Invoke(() =>
            {
                a.Service?.Dispose();
                b.Service?.Dispose();
            });
        }
    }

    private Pc NewPc(string name) => new()
    {
        Settings = new SyncSettings { SyncFolder = _folder, DeviceName = name, DirectConnect = true, StunServer = string.Empty },
        Neighbors = new FakeNeighbors(),
    };

    private static SyncService Sync(SyncSettings settings)
    {
        var auth = new GoogleAuthorization(new HttpClient(), new InMemoryTokenStore(), () => settings.Credentials, _ => throw new GoogleAuthException("No browser in tests."));
        return new SyncService(auth, new NoDrive(), settings, () => { });
    }

    private bool Holds(Func<bool> check)
    {
        var holds = false;
        wpf.Invoke(() => holds = check());
        return holds;
    }

    private static bool Until(Func<bool> condition)
    {
        for (var i = 0; i < 600; i++)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(50);
        }

        return condition();
    }

    /// <summary>The receiving rules a PC lends its connections: it takes everything into one folder.</summary>
    private sealed class TakingInbox(string folder) : IDirectInbox
    {
        public List<(string Path, string From)> Delivered { get; } = [];

        public bool Receives => true;

        public Core.Plugins.PluginInbox? Plugins { get; init; }

        public (string Folder, string? FellBackFrom) Target() => (folder, null);

        public long? FreeBytes(string folder) => null;

        public bool Mark(string path) => InboxService.MarkAsDownloaded(path);

        void IDirectInbox.Delivered(string path, string fromId, bool marked, string? fellBackFrom)
        {
            lock (Delivered)
            {
                Delivered.Add((path, fromId));
            }
        }

        public List<(string Path, int Files, string From, bool Marked)> Folders { get; } = [];

        void IDirectInbox.DeliveredFolder(string path, int files, string fromId, bool marked, string? fellBackFrom)
        {
            lock (Folders)
            {
                Folders.Add((path, files, fromId, marked));
            }
        }

        void IDirectInbox.Refused(string fromId, bool isFolder)
        {
        }
    }

    private sealed class NoReceiving : IReceiving
    {
        public IInbox? Current() => null;

        public bool ReceiveSetting => false;

        public void Opened()
        {
        }

        public void Changed()
        {
        }
    }

    private sealed class Receiving(IInbox inbox) : IReceiving
    {
        public IInbox? Current() => inbox;

        public bool ReceiveSetting => true;

        public void Opened()
        {
        }

        public void Changed()
        {
        }
    }

    private sealed class NoDrive : IDriveClient
    {
        public Task<DriveUser> GetUserAsync(CancellationToken cancellationToken) => throw new InvalidOperationException();

        public Task<IReadOnlyList<DriveFile>> ListFilesAsync(CancellationToken cancellationToken) => throw new InvalidOperationException();

        public Task<DriveFile> UploadJsonAsync(string fileName, string json, IReadOnlyDictionary<string, string> appProperties, string? existingFileId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException();

        public Task<string> DownloadTextAsync(string fileId, CancellationToken cancellationToken) => throw new InvalidOperationException();

        public Task DeleteAsync(string fileId, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }
}
