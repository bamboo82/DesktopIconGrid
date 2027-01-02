using System.Net;
using System.Text;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;
using DesktopIconGrid.Core.Tests.Sync;
using static DesktopIconGrid.Core.Tests.Plugins.PluginSamples;

namespace DesktopIconGrid.Core.Tests.Plugins;

/// <summary>0.21.0 plan 56, step two: plugins between PCs, through the sync place and over the direct connection.</summary>
[Collection("This device")]
public sealed class PluginExchangeTests : IDisposable
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);
    private static readonly string Low = new('1', 32);
    private static readonly string High = new('e', 32);

    private readonly string? _device = ThisDevice.Id;
    private readonly string _root = Directory.CreateTempSubdirectory("dig-exchange-").FullName;

    public PluginExchangeTests() => ThisDevice.Id = "pc-a";

    public void Dispose()
    {
        ThisDevice.Id = _device;
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>A PC's plugins, with one that is approved and one that is not.</summary>
    private sealed class Pc
    {
        public Pc(string data)
        {
            Data = data;
            Store = new PluginStore(data, App);
            Trust = new PluginTrust(Path.Combine(data, PluginTrust.FileName));
        }

        public string Data { get; }

        public PluginStore Store { get; }

        public PluginTrust Trust { get; }

        public IReadOnlyList<KnownPlugin> Known => PluginCatalog.Known(Store, Trust);

        public KnownPlugin Install(byte[] package, bool isApproved = true)
        {
            using var opened = PluginPackage.Open(new MemoryStream(package));
            var approval = Store.Install(opened).Approval;
            if (isApproved)
            {
                Trust.Approve(approval);
            }

            return Known.Single(plugin => plugin.Hash == approval.Hash);
        }
    }

    private Pc NewPc(string name) => new(Directory.CreateDirectory(Path.Combine(_root, name)).FullName);

    private static string NameOf(byte[] package)
    {
        using var opened = PluginPackage.Open(new MemoryStream(package));
        return PluginPackage.SharedName(opened.Manifest, opened.Hash);
    }

    /// <summary>The same on a sync folder and on Google Drive.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Approved_packages_go_up_once_are_offered_fetched_and_deleted_for_good(bool isDrive)
    {
        var drive = new MemoryDrive();
        var sync = Directory.CreateDirectory(Path.Combine(_root, "sync")).FullName;
        ISharedPlugins place = isDrive ? new DriveSharedPlugins(drive, "me") : new FolderSharedPlugins(sync);
        var scan = new PluginScan(App);
        var empty = await place.LookAsync(scan, Long, CancellationToken.None);
        Assert.Equal((PluginPlaceState.Looked, 0), (empty.State, empty.Found.Count)); // it is made with the first package
        Assert.False(Directory.Exists(Path.Combine(sync, "plugins")));

        var a = NewPc("a");
        var package = Package(null, ("lib/big.bin", RandomOf(300_000)));
        var mine = a.Install(package);
        a.Install(Version("3.0.0"), isApproved: false);
        var up = await SharedPlugins.UploadAsync(place, a.Known, [], CancellationToken.None);
        Assert.Equal((1, mine.Hash[..16]), (up.Uploaded, Assert.Single(up.Seen)));
        var listed = Assert.Single(await place.ListAsync(CancellationToken.None));
        Assert.Equal((NameOf(package), (long)package.Length, mine.Hash[..16]), (listed.Name, listed.Size, listed.ClaimedHash));
        Assert.Equal(0, (await SharedPlugins.UploadAsync(place, a.Known, [], CancellationToken.None)).Uploaded); // it is there

        var look = await place.LookAsync(scan, Long, CancellationToken.None);
        var found = Assert.Single(look.Found);
        Assert.Equal((PluginPlaceState.Looked, "com.example.weather", null, listed), (look.State, found.Manifest.Id, found.Hash, found.Shared));
        if (isDrive)
        {
            Assert.InRange(drive.RangeBytes, 1, 2 * RangeStream.PieceSize); // not the whole of it for a list
            Assert.Equal(0, drive.Downloads);
            var before = drive.RangeBytes;
            await place.LookAsync(scan, Long, CancellationToken.None);
            Assert.Equal(before, drive.RangeBytes); // and remembered
        }

        using var fetched = new MemoryStream();
        await place.FetchAsync(listed, fetched, CancellationToken.None);
        Assert.Equal(package, fetched.ToArray());

        // Deleted by someone, it does not come back by itself; a later version goes up.
        await place.DeleteAsync(listed, CancellationToken.None);
        Assert.Empty(await place.ListAsync(CancellationToken.None));
        Assert.Equal(0, (await SharedPlugins.UploadAsync(place, a.Known, up.Seen, CancellationToken.None)).Uploaded);
        Assert.Empty(await place.ListAsync(CancellationToken.None));
        a.Install(Version("1.3.0"));
        var later = await SharedPlugins.UploadAsync(place, a.Known, up.Seen, CancellationToken.None);
        Assert.Equal((1, 2), (later.Uploaded, later.Seen.Count));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_does_not_fit_or_is_no_longer_what_was_approved_stays_here(bool isDrive)
    {
        var drive = new MemoryDrive();
        var sync = Directory.CreateDirectory(Path.Combine(_root, "sync")).FullName;
        ISharedPlugins place = isDrive ? new DriveSharedPlugins(drive, "me") : new FolderSharedPlugins(sync);
        var a = NewPc("a");
        var mine = a.Install(Package());
        if (!isDrive)
        {
            Directory.CreateDirectory(Path.Combine(sync, "plugins"));
            using (var large = File.Create(Path.Combine(sync, "plugins", "Large-1.0.0-0123456789abcdef.digplugin")))
            {
                large.SetLength(SharedPlugins.MaxTotalBytes - 10);
            }

            var full = await SharedPlugins.UploadAsync(place, a.Known, [], CancellationToken.None);
            Assert.Equal((0, NameOf(Package())), (full.Uploaded, Assert.Single(full.NoRoom)));
            Assert.Empty(full.Seen); // tried again when there is room
            Assert.Equal(PluginProblem.TooLarge, Assert.Single((await place.LookAsync(new PluginScan(App), Long, CancellationToken.None)).Refused).Problem);
            File.Delete(Path.Combine(sync, "plugins", "Large-1.0.0-0123456789abcdef.digplugin"));
        }

        File.WriteAllBytes(mine.Place.PackageFile, Version("1.2.0", "another"));
        Assert.Equal(0, (await SharedPlugins.UploadAsync(place, a.Known, [], CancellationToken.None)).Uploaded);
        Assert.Empty(await place.ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_forged_or_changed_package_is_found_out_when_it_is_read_and_a_link_out_of_the_place_is_refused()
    {
        var sync = Directory.CreateDirectory(Path.Combine(_root, "sync")).FullName;
        var place = new FolderSharedPlugins(sync);
        var (real, forged) = (Package(), Version("1.2.0", "forged"));
        Write(place.Folder, NameOf(real), forged); // the same id and version, under the name of the real one
        var scan = new PluginScan(App);
        var found = Assert.Single((await place.LookAsync(scan, Long, CancellationToken.None)).Found);
        var (whole, refused) = await scan.ReadWholeAsync(found);
        Assert.Null(whole);
        Assert.Equal((PluginProblem.NameIsNotContent, found.Shared), (refused!.Problem, refused.Shared));

        // Under a name of its own it is another package than the installed one, and says so.
        File.Delete(found.FilePath);
        Write(place.Folder, NameOf(forged), forged);
        var a = NewPc("a");
        a.Install(real);
        found = Assert.Single((await place.LookAsync(scan, Long, CancellationToken.None)).Found);
        var catalog = PluginCatalog.Make(a.Known, [], [found], new PluginSituation(false, new HashSet<string>(), new Dictionary<string, PluginRun>()), new PluginArrivals(null));
        Assert.NotEqual(PluginRelation.Update, Assert.Single(catalog.Available).Relation);
        Assert.Null(Assert.Single(catalog.Installed).Update);

        var outside = new SharedPluginFile("../outside.digplugin", "x", 1, null);
        await Assert.ThrowsAsync<PluginException>(() => place.DeleteAsync(outside, CancellationToken.None));
        await Assert.ThrowsAsync<PluginException>(() => place.FetchAsync(outside, Stream.Null, CancellationToken.None));
        await Assert.ThrowsAsync<PluginException>(() => place.DeleteAsync(new SharedPluginFile("layout.json", "x", 1, null), CancellationToken.None));
    }

    [Fact]
    public async Task A_sync_folder_that_is_gone_is_not_made_and_a_drive_that_fails_is_not_reachable()
    {
        var gone = Path.Combine(_root, "gone");
        var place = new FolderSharedPlugins(gone);
        Assert.Equal(PluginPlaceState.NotReachable, (await place.LookAsync(new PluginScan(App), Long, CancellationToken.None)).State);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => place.ListAsync(CancellationToken.None));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => place.UploadAsync(NameOf(Package()), new MemoryStream(Package()), CancellationToken.None));
        Assert.False(Directory.Exists(gone));

        var drive = new DriveSharedPlugins(new NoDrive(), "me");
        Assert.Equal(PluginPlaceState.NotReachable, (await drive.LookAsync(new PluginScan(App), Long, CancellationToken.None)).State);
    }

    [Fact]
    public async Task More_bytes_than_a_package_may_have_end_a_download()
    {
        var drive = new MemoryDrive();
        var folder = drive.PlantFolder("app", "plugins", DateTimeOffset.UnixEpoch);
        drive.Plant(folder, "Big-1.0.0-0123456789abcdef.digplugin", new byte[PluginPackage.MaxBytes + 1]);
        var place = new DriveSharedPlugins(drive, "me");
        var refused = Assert.Single((await place.LookAsync(new PluginScan(App), Long, CancellationToken.None)).Refused);
        Assert.Equal((PluginProblem.TooLarge, 0), (refused.Problem, drive.RangeBytes));
        var error = await Assert.ThrowsAsync<PluginException>(() => place.FetchAsync(refused.Shared!, Stream.Null, CancellationToken.None));
        Assert.Equal(PluginProblem.TooLarge, error.Problem);
    }

    [Fact]
    public async Task A_part_of_a_file_on_Drive_is_asked_for_and_the_whole_is_not_taken_instead()
    {
        var http = new FakeHttpHandler();
        var client = new GoogleDriveClient(new HttpClient(http), new Token());
        string? range = null;
        http.Enqueue(request =>
        {
            range = request.Headers.Range!.ToString();
            var answer = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent([7, 8, 9]) };
            answer.Content.Headers.ContentRange = new(100, 102, 5000);
            return answer;
        });
        Assert.Equal([7, 8, 9], await client.DownloadRangeAsync("id", 100, 3, CancellationToken.None));
        Assert.Equal("bytes=100-102", range);
        http.Enqueue(HttpStatusCode.OK, "the whole file");
        await Assert.ThrowsAsync<DriveException>(() => client.DownloadRangeAsync("id", 100, 3, CancellationToken.None));
    }

    /// <summary>Two PCs over the direct connection.</summary>
    private (FileTransfers Sender, PluginInbox Inbox, FileTransfersTests.FakeInbox Files, MemoryPeerLink Link, List<PluginArrived> Arrived) Connect(string version = "0.21.0")
    {
        var (low, high) = MemoryPeerLink.Pair();
        var openBy = DateTimeOffset.UtcNow.AddMinutes(1);
        var session = new string('5', 32);
        var a = new DirectPeer(low, Low, High, session, openBy, () => DateTimeOffset.UtcNow, "0.21.0");
        var b = new DirectPeer(high, High, Low, session, openBy, () => DateTimeOffset.UtcNow, version);
        var inbox = new PluginInbox(Path.Combine(_root, "b"), new PluginArrivals(Path.Combine(_root, "b", PluginArrivals.FileName))) { NameOfPc = id => id == Low ? "STUDY" : "?" };
        var files = new FileTransfersTests.FakeInbox(Path.Combine(_root, "received")) { Plugins = inbox };
        var arrived = new List<PluginArrived>();
        inbox.Arrived += arrived.Add;
        var sender = new FileTransfers(a, null);
        _ = new FileTransfers(b, files);
        low.Open();
        return (sender, inbox, files, low, arrived);
    }

    [Fact]
    public async Task A_plugin_sent_directly_waits_in_its_own_place_under_its_own_name()
    {
        var (sender, inbox, files, _, arrived) = Connect();
        var package = Package(null, ("lib/big.bin", RandomOf(100_000)));
        var file = Write(_root, "any", package);
        Assert.Equal(new FileSendResult(FileSendOutcome.Sent), await sender.SendPluginAsync(file, "Something else.exe", null, CancellationToken.None));

        var one = Assert.Single(arrived);
        Assert.Equal((Path.Combine(inbox.Folder, NameOf(package)), "STUDY", "com.example.weather"), (one.Path, one.Pc, one.Manifest.Id));
        Assert.Equal(package, File.ReadAllBytes(one.Path));
        Assert.Equal([one.Path], Directory.GetFiles(inbox.Folder));
        Assert.False(Directory.Exists(files.Folder)); // never among the received files
        Assert.Empty(files.Delivered);
        Assert.Equal("STUDY", new PluginArrivals(Path.Combine(_root, "b", PluginArrivals.FileName)).Of(one.Hash)!.Pc);

        // Once more is the same file; one that is installed already need not wait; an ordinary file goes where files go.
        await sender.SendPluginAsync(file, "again", null, CancellationToken.None);
        Assert.Single(Directory.GetFiles(inbox.Folder));
        Assert.True(inbox.Remove(one.Path));
        inbox.IsHere = hash => hash == one.Hash;
        Assert.Equal(FileSendOutcome.Sent, (await sender.SendPluginAsync(file, "again", null, CancellationToken.None)).Outcome);
        Assert.Empty(Directory.GetFiles(inbox.Folder));
        Assert.Equal(FileSendOutcome.Sent, (await sender.SendAsync(file, null, CancellationToken.None)).Outcome);
        Assert.Equal(["any"], Directory.GetFiles(files.Folder).Select(Path.GetFileName));
    }

    [Fact]
    public async Task What_cannot_wait_is_refused()
    {
        var (sender, inbox, files, link, arrived) = Connect();
        var file = Write(_root, "any", Package());

        files.Receives = false;
        Assert.Equal(new FileSendResult(FileSendOutcome.Refused, FileMessages.Off, FromThere: true), await sender.SendPluginAsync(file, "p", null, CancellationToken.None));
        Assert.Equal([(Low, false)], files.Refusals); // as for a file, the bar may offer to receive
        files.Receives = true;
        files.Plugins = null;
        Assert.Equal(FileMessages.Bad, (await sender.SendPluginAsync(file, "p", null, CancellationToken.None)).Reason);
        files.Plugins = inbox;

        var junk = Write(_root, "junk", Encoding.UTF8.GetBytes("no package"));
        Assert.Equal(new FileSendResult(FileSendOutcome.Failed, FileMessages.Bad, FromThere: true), await sender.SendPluginAsync(junk, "p.digplugin", null, CancellationToken.None));
        using (var large = File.Create(Path.Combine(_root, "large")))
        {
            large.SetLength(PluginPackage.MaxBytes + 1);
        }

        Assert.Equal(new FileSendResult(FileSendOutcome.Refused, FileMessages.TooLarge, FromThere: true), await sender.SendPluginAsync(Path.Combine(_root, "large"), "p", null, CancellationToken.None));
        Assert.Empty(Directory.Exists(inbox.Folder) ? Directory.GetFiles(inbox.Folder) : []);

        for (var i = 0; i < PluginInbox.MaxWaiting; i++)
        {
            Assert.Equal(FileSendOutcome.Sent, (await sender.SendPluginAsync(Write(_root, "one", Version($"1.0.{i}")), "p", null, CancellationToken.None)).Outcome);
        }

        Assert.Equal(new FileSendResult(FileSendOutcome.Refused, FileMessages.Full, FromThere: true), await sender.SendPluginAsync(file, "p", null, CancellationToken.None));
        Assert.Equal(PluginInbox.MaxWaiting, arrived.Count);

        // A kind this version does not know is no ordinary file.
        link.Send("""{"type":"file","transfer":"00000000000000000000000000000000","name":"a","size":1,"sha256":"0000000000000000000000000000000000000000000000000000000000000000","kind":"other"}""");
        Assert.False(Directory.Exists(files.Folder));
        Assert.Throws<ArgumentException>(() => inbox.Remove(file));
    }

    [Fact]
    public async Task An_older_bar_is_sent_no_plugin()
    {
        var (sender, _, files, link, _) = Connect("0.20.9");
        var before = link.Sent.Count;
        Assert.Equal(new FileSendResult(FileSendOutcome.TooOld), await sender.SendPluginAsync(Write(_root, "any", Package()), "p", null, CancellationToken.None));
        Assert.Equal(before, link.Sent.Count); // it would put it among the received files
        Assert.False(sender.TakesPlugins);
        Assert.True(sender.TakesFolders);
        Assert.Empty(files.Delivered);
    }

    [Fact]
    public async Task What_waits_too_long_is_dropped_and_what_never_came_whole_too()
    {
        var (sender, inbox, _, _, arrived) = Connect();
        var now = DateTimeOffset.UtcNow;
        inbox.Clock = () => now;
        await sender.SendPluginAsync(Write(_root, "old", Version("1.0.0")), "p", null, CancellationToken.None);
        now += TimeSpan.FromDays(29);
        await sender.SendPluginAsync(Write(_root, "new", Version("2.0.0")), "p", null, CancellationToken.None);
        var part = Write(inbox.Folder, "left" + FolderInbox.PartSuffix, [1]);
        inbox.Sweep();
        Assert.Equal(3, Directory.GetFiles(inbox.Folder).Length);
        now += TimeSpan.FromDays(2);
        inbox.Sweep();
        Assert.Equal([arrived[1].Path, part], Directory.GetFiles(inbox.Folder).Order(StringComparer.Ordinal));
        inbox.Sweep(withParts: true);
        Assert.Equal([arrived[1].Path], Directory.GetFiles(inbox.Folder));
    }

    /// <summary>Everything that leaves a PC by either road, searched for what must not.</summary>
    [Fact]
    public async Task Nothing_of_approvals_passwords_or_a_plugins_data_leaves_the_PC()
    {
        const string Mark = "MARK-THAT-MUST-NOT-LEAVE";
        var a = NewPc("a");
        var mine = a.Install(Package());
        foreach (var name in new[] { PluginSecrets.FileName, PluginArrivals.FileName, CommandTrustFile, LocalSettings.FileName, Path.Combine("plugin-data", mine.Place.Id, "notes.txt"), Path.Combine("plugins", mine.Place.Id, "beside.txt") })
        {
            Write(Path.GetDirectoryName(Path.Combine(a.Data, name))!, Path.GetFileName(name), Encoding.UTF8.GetBytes(Mark));
        }

        var trust = File.ReadAllText(Path.Combine(a.Data, PluginTrust.FileName));
        Assert.Contains(mine.Hash, trust, StringComparison.Ordinal);
        var sync = Directory.CreateDirectory(Path.Combine(_root, "sync")).FullName;
        var drive = new MemoryDrive();
        await SharedPlugins.UploadAsync(new FolderSharedPlugins(sync), a.Known, [], CancellationToken.None);
        await SharedPlugins.UploadAsync(new DriveSharedPlugins(drive, "me"), a.Known, [], CancellationToken.None);
        var (sender, _, _, link, _) = Connect();
        await sender.SendPluginAsync(mine.Place.PackageFile, "p", null, CancellationToken.None);

        var left = Directory.GetFiles(sync, "*", SearchOption.AllDirectories).Select(File.ReadAllBytes)
            .Concat(drive.Everything.Select(file => file.Content))
            .Concat(link.Sent.Select(message => message.Bytes ?? Encoding.UTF8.GetBytes(message.Text!))).ToList();
        Assert.Equal(3, left.Count(bytes => bytes.AsSpan().SequenceEqual(Package()))); // the package itself, by each of the three ways
        Assert.Equal(["plugins"], Directory.GetFileSystemEntries(sync).Select(Path.GetFileName));
        foreach (var bytes in left)
        {
            var text = Encoding.UTF8.GetString(bytes);
            Assert.DoesNotContain(Mark, text, StringComparison.Ordinal);
            Assert.DoesNotContain("pc-a", text, StringComparison.Ordinal); // the key of the approvals
            Assert.DoesNotContain("\"files\"", text, StringComparison.Ordinal);
        }
    }

    private const string CommandTrustFile = "command-trust.json";

    private static byte[] RandomOf(int length)
    {
        var bytes = new byte[length];
        new Random(5).NextBytes(bytes); // does not get smaller when packed
        return bytes;
    }

    private sealed class Token : IAccessTokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken) => Task.FromResult("token");

        public void InvalidateAccessToken()
        {
        }
    }

    private sealed class NoDrive : IDriveFiles
    {
        public Task<string> AppFolderIdAsync(CancellationToken cancellationToken) => throw new HttpRequestException("offline");

        public Task<DriveEntry?> GetEntryAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<DriveEntry>> ListChildrenAsync(string folderId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DriveEntry> CreateFolderAsync(string parentId, string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DriveEntry> UploadAsync(string parentId, string name, string mimeType, Stream content, long length, string? existingFileId, IProgress<long>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DownloadAsync(string fileId, Stream destination, IProgress<long>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ExportAsync(string fileId, string exportMimeType, Stream destination, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
