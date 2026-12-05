using System.IO;
using System.Net.Http;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;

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
            // (The answering PC cannot ask for a try: only the lower id offers. Entry 203 says what that costs.)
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
    public async Task A_Computer_icons_files_go_directly_5_MB_whole_and_a_folder_is_refused()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // 0.19.0 plan 44 WP4: a real connection over this machine's address; the receiving PC takes files by the rules it is lent.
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
        var dialogs = new RecordingDialogs();
        try
        {
            ComputerSends? sends = null;
            var changes = new List<int>();
            wpf.Invoke(() =>
            {
                foreach (var pc in new[] { a, b })
                {
                    pc.Service = new DirectService(Sync(pc.Settings), pc.Neighbors, System.Windows.Threading.Dispatcher.CurrentDispatcher);
                    pc.Service.Start();
                }

                b.Service!.Inbox = inbox;
                sends = new ComputerSends(a.Service!.Files, new NoReceiving(), dialogs, System.Windows.Threading.Dispatcher.CurrentDispatcher);
                sends.Changed += (_, _) => changes.Add(sends.Sending(b.Id)?.Percent ?? -1);
            });
            Assert.True(Until(() => Holds(() => a.Service!.IsOnline(b.Id) && b.Service!.IsOnline(a.Id))), "the two PCs did not come online");
            Assert.True(Holds(() => sends!.IsOnline(b.Id)));

            Task<Core.Launching.LaunchResult>? sending = null;
            wpf.Invoke(() => sending = sends!.SendAsync(b.Id, "Laptop", [file, folder]));
            var result = await sending!.WaitAsync(TimeSpan.FromSeconds(60)); // the file goes within a minute
            Assert.Equal(Core.Launching.LaunchOutcome.Failed, result.Outcome);
            Assert.Equal($"a folder: {Strings.SendTo_ProblemNotAFile}", result.ErrorMessage);
            Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(into, "five.bin")));
            Assert.Equal([Path.Combine(into, "five.bin")], Directory.GetFiles(into));
            Assert.Equal((Path.Combine(into, "five.bin"), a.Id), (inbox.Delivered.Single().Path, inbox.Delivered.Single().From));
            Assert.Equal([string.Format(Strings.Computer_SentDirect, "five.bin", "Laptop")], dialogs.Shown.Select(notice => notice.Message));
            Assert.Contains(-1, changes); // it ended
            Assert.True(Holds(() => sends!.Sending(b.Id) is null));
            Assert.True(Holds(() => a.Service!.IsOnline(b.Id))); // and the connection stays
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
        ComputerSends? sends = null;
        wpf.Invoke(() => sends = new ComputerSends(_ => null, new Receiving(mine), dialogs, System.Windows.Threading.Dispatcher.CurrentDispatcher));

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
