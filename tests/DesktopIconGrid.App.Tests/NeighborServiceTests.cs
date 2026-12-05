using System.IO;
using System.Net.Http;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.App.Tests;

/// <summary>0.18.0 plan 42 WP1: each PC's card in a sync folder, written, read, watched and taken away.</summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class NeighborServiceTests(WpfThread wpf) : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dig-neighbors-" + Guid.NewGuid().ToString("N"));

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

    [Fact]
    public async Task This_PC_writes_its_card_reads_the_others_follows_the_folder_and_takes_its_card_away_when_turned_off()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var cards = Path.Combine(_folder, NeighborCards.FolderName);
        Directory.CreateDirectory(cards);
        var other = SyncSettings.NewDeviceId();
        Write(cards, NeighborCards.Make(other, "Laptop", ["192.168.1.20"], DateTimeOffset.UtcNow, "0.18.0"));
        var settings = new SyncSettings { SyncFolder = _folder, DeviceName = "Study" };
        var own = Path.Combine(cards, NeighborCards.FileName(settings.DeviceId));
        NeighborService? service = null;
        var told = 0;
        var quiet = NeighborService.FolderQuiet;
        NeighborService.FolderQuiet = TimeSpan.FromMilliseconds(200);
        try
        {
            wpf.Invoke(() =>
            {
                service = new NeighborService(Sync(settings), System.Windows.Threading.Dispatcher.CurrentDispatcher);
                service.CardsChanged += (_, _) => told++;
                service.Start();
            });

            Assert.True(Until(() => File.Exists(own) && Holds(() => service!.Cards.Count == 1)), "this PC's card was not written or the other's not read");
            var mine = NeighborCards.Read(Path.GetFileName(own), File.ReadAllBytes(own), out _);
            Assert.Equal(("Study", settings.DeviceId), (mine?.Name, mine?.Id));
            Assert.Equal(("Laptop", other), Holds2(() => (service!.Cards[0].Name, service.Cards[0].Id)));
            Assert.Equal(1, Holds2(() => told));

            // A third PC's card comes: the folder says so, and the map follows without waiting for the minute.
            var third = SyncSettings.NewDeviceId();
            Write(cards, NeighborCards.Make(third, "Den", ["fd00::5"], DateTimeOffset.UtcNow, "0.18.0"));
            Assert.True(Until(() => Holds(() => service!.Cards.Count == 2)), "the folder's change was not followed");
            Assert.NotNull(Holds2(() => service!.Find(third)));

            // The watcher fails (a share that dropped): it is let go and the next look makes a new one (review 56 N2).
            var first = Holds2(() => service!.CurrentWatcher);
            Assert.NotNull(first);
            service!.OnFolderError(first!, new ErrorEventArgs(new IOException("The network name is no longer available.")));
            Assert.True(Until(() => service.CurrentWatcher is { } again && !ReferenceEquals(again, first)), "no new watcher was made after the error");

            // Turned off: this PC's card goes; the others are still seen.
            wpf.Invoke(() => service!.ShareSetting = false);
            Assert.True(Until(() => !File.Exists(own)), "this PC's card was not taken away");
            Assert.False(settings.ShareNeighbors);
            Assert.Equal(2, Holds2(() => service!.Cards.Count));

            // One removed here goes from the map at once.
            wpf.Invoke(() => service!.Forget(third));
            Assert.Null(Holds2(() => service!.Find(third)));

            // The map's ↻ (plan 42 WP2): done when the look ended, which read the third again (its card is still there).
            await Holds2(() => service!.RefreshAsync()).WaitAsync(TimeSpan.FromSeconds(10)); // throws when it did not end
            Assert.NotNull(Holds2(() => service!.Find(third)));

            // Remove from Neighbors: gone from the map and its card deleted from the folder, so the next look leaves it gone.
            Assert.True(await Holds2(() => service!.RemoveAsync(third)).WaitAsync(TimeSpan.FromSeconds(10)), "the card was not removed");
            Assert.False(File.Exists(Path.Combine(cards, NeighborCards.FileName(third))));
            await Holds2(() => service!.RefreshAsync()).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(["Laptop"], Holds2(() => service!.Cards.Select(card => card.Name).ToList()));
            Assert.Equal("Study", (await Holds2(() => service!.ThisPcAsync()).WaitAsync(TimeSpan.FromSeconds(10))).Name);
        }
        finally
        {
            NeighborService.FolderQuiet = quiet;
            wpf.Invoke(() => service?.Dispose());
        }
    }

    [Fact]
    public void A_look_asks_the_sync_folder_nothing_on_the_dispatchers_thread()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(_folder); // no neighbors folder in it yet, and this PC shares nothing: nothing is made
        var settings = new SyncSettings { SyncFolder = _folder, DeviceName = "Study", ShareNeighbors = false };
        var asked = new System.Collections.Concurrent.ConcurrentBag<int>();
        NeighborService? service = null;
        var dispatcherThread = 0;
        try
        {
            wpf.Invoke(() =>
            {
                dispatcherThread = Environment.CurrentManagedThreadId;
                service = new NeighborService(Sync(settings), System.Windows.Threading.Dispatcher.CurrentDispatcher)
                {
                    FolderExists = path =>
                    {
                        asked.Add(Environment.CurrentManagedThreadId);
                        return Directory.Exists(path);
                    },
                };
                service.Start();
                service.Nudge();
            });

            Assert.True(Until(() => asked.Count >= 2), "the folder was not looked for");
            Assert.DoesNotContain(dispatcherThread, asked); // a share that does not answer must not freeze the bar (review 56 N1)
            Assert.Null(Holds2(() => service!.CurrentWatcher));
            Assert.False(Directory.Exists(Path.Combine(_folder, NeighborCards.FolderName)));
        }
        finally
        {
            wpf.Invoke(() => service?.Dispose());
        }
    }

    [Fact]
    public async Task A_removal_names_only_another_PC_by_its_device_id()
    {
        // Review 57 Q4: this PC's card goes by the switch, and anything that is not a device id names no card.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var cards = Path.Combine(_folder, NeighborCards.FolderName);
        Directory.CreateDirectory(cards);
        var other = SyncSettings.NewDeviceId();
        Write(cards, NeighborCards.Make(other, "Laptop", ["192.168.1.20"], DateTimeOffset.UtcNow, "0.18.0"));
        var settings = new SyncSettings { SyncFolder = _folder, DeviceName = "Study" };
        var own = Path.Combine(cards, NeighborCards.FileName(settings.DeviceId));
        NeighborService? service = null;
        try
        {
            wpf.Invoke(() =>
            {
                service = new NeighborService(Sync(settings), System.Windows.Threading.Dispatcher.CurrentDispatcher);
                service.Start();
            });
            Assert.True(Until(() => File.Exists(own) && Holds(() => service!.Cards.Count == 1)), "the cards were not written and read");

            foreach (var id in new[] { settings.DeviceId, settings.DeviceId.ToUpperInvariant(), "not-an-id", "..\\" + other, string.Empty })
            {
                Assert.False(await Holds2(() => service!.RemoveAsync(id)).WaitAsync(TimeSpan.FromSeconds(10)), $"\"{id}\" was taken");
            }

            Assert.True(File.Exists(own));
            Assert.True(File.Exists(Path.Combine(cards, NeighborCards.FileName(other))));
            Assert.Equal(1, Holds2(() => service!.Cards.Count));
        }
        finally
        {
            wpf.Invoke(() => service?.Dispose());
        }
    }

    [Fact]
    public void Without_a_sync_place_there_is_no_card_and_no_map()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var settings = new SyncSettings { DeviceName = "Study" };
        NeighborService? service = null;
        try
        {
            wpf.Invoke(() =>
            {
                service = new NeighborService(Sync(settings), System.Windows.Threading.Dispatcher.CurrentDispatcher);
                service.Start();
            });
            wpf.Settle();

            Assert.Equal((false, 0), Holds2(() => (service!.HasPlace, service.Cards.Count)));
            Assert.True(settings.ShareNeighbors); // on unless turned off
        }
        finally
        {
            wpf.Invoke(() => service?.Dispose());
        }
    }

    [Fact]
    public void The_Send_to_PC_tab_carries_the_switch_to_Save()
    {
        var viewModel = new SettingsViewModel(new LauncherSettings());
        viewModel.UseThisPc(new ThisPcSettings("Study", false, null, @"C:\Users\Bo\Downloads", @"C:\Data", @"D:\Sync", SyncSetup.Folder, ShareNeighbors: true));

        Assert.True(viewModel.ShareNeighbors);
        viewModel.ShareNeighbors = false;
        Assert.Equal(new ThisPcChoice("Study", false, null, ShareNeighbors: false), viewModel.ToThisPc());

        viewModel.UseThisPc(new ThisPcSettings("Study", false, null, @"C:\Users\Bo\Downloads", @"C:\Data", null, SyncSetup.None, ShareNeighbors: false));
        Assert.False(viewModel.ShareNeighbors);
    }

    [Fact]
    public void The_direct_switch_needs_sharing_and_a_STUN_server_that_is_no_host_and_port_is_refused()
    {
        // 0.19.0 plan 44 WP5: off by default; the STUN box only while the switch is on; the default stored as none.
        var viewModel = new SettingsViewModel(new LauncherSettings());
        viewModel.UseThisPc(new ThisPcSettings("Study", false, null, @"C:\Users\Bo\Downloads", @"C:\Data", @"D:\Sync", SyncSetup.Folder));
        Assert.False(viewModel.DirectConnect);
        Assert.False(viewModel.StunEnabled);
        Assert.Equal(SyncSettings.DefaultStunServer, viewModel.StunText);

        viewModel.StunText = "not a server"; // while the box is not in use, nothing is said and Save keeps the stored one
        Assert.True(viewModel.CanSave);
        Assert.Null(viewModel.ToThisPc()!.StunServer);

        viewModel.DirectConnect = true;
        Assert.True(viewModel.StunEnabled);
        Assert.Equal(Strings.Neighbors_StunInvalid, viewModel.StunError);
        Assert.False(viewModel.CanSave);
        Assert.Equal(string.Format(Strings.Settings_FixOnTab, Strings.Settings_TabSendTo), viewModel.ProblemText);
        Assert.StartsWith("\u26A0 ", viewModel.SendToTab, StringComparison.Ordinal);
        foreach (var refused in new[] { "stun.example.org", "stun:stun.example.org:3478", "stun.example.org:70000", "stun.example.org:0" })
        {
            viewModel.StunText = refused;
            Assert.False(viewModel.CanSave, refused);
        }

        viewModel.StunText = " stun.example.org:3478 ";
        Assert.True(viewModel.CanSave);
        Assert.Equal(new ThisPcChoice("Study", false, null, true, true, "stun.example.org:3478"), viewModel.ToThisPc());
        viewModel.StunText = string.Empty;
        Assert.Equal(string.Empty, viewModel.ToThisPc()!.StunServer); // none: only the same network
        viewModel.StunText = SyncSettings.DefaultStunServer;
        Assert.Null(viewModel.ToThisPc()!.StunServer); // the default, as absent

        // Sharing off: the switch is greyed and off in effect, its value kept; the box is not in use, so nothing is refused.
        viewModel.StunText = "bad";
        viewModel.ShareNeighbors = false;
        Assert.False(viewModel.StunEnabled);
        Assert.True(viewModel.CanSave);
        Assert.True(viewModel.ToThisPc()!.DirectConnect);

        viewModel.UseThisPc(new ThisPcSettings("Study", false, null, @"C:\Users\Bo\Downloads", @"C:\Data", @"D:\Sync", SyncSetup.Folder, true, true, string.Empty));
        Assert.Equal((true, string.Empty), (viewModel.DirectConnect, viewModel.StunText));
    }

    private static void Write(string folder, NeighborCard card) =>
        File.WriteAllBytes(Path.Combine(folder, NeighborCards.FileName(card.Id)), NeighborCards.Serialize(card));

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

    private T Holds2<T>(Func<T> read)
    {
        T value = default!;
        wpf.Invoke(() => value = read());
        return value;
    }

    private static bool Until(Func<bool> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(50);
        }

        return condition();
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
