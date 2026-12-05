using System.IO;
using System.Net.Http;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;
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
