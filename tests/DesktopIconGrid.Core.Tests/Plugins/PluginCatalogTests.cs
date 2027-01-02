using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using static DesktopIconGrid.Core.Tests.Plugins.PluginSamples;

namespace DesktopIconGrid.Core.Tests.Plugins;

/// <summary>What is found in folders, and the window's two lists.</summary>
[Collection("This device")]
public sealed class PluginCatalogTests : IDisposable
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    private readonly string _folder = Directory.CreateTempSubdirectory("dig-scan-").FullName;
    private readonly string? _device = ThisDevice.Id;

    public PluginCatalogTests() => ThisDevice.Id = "pc-a";

    public void Dispose()
    {
        ThisDevice.Id = _device;
        Directory.Delete(_folder, recursive: true);
    }

    private PluginPlace Place(string name, PluginPlaceKind kind = PluginPlaceKind.Folder) => new(Directory.CreateDirectory(Path.Combine(_folder, name)).FullName, kind);

    private static string NameOf(byte[] package)
    {
        using var opened = PluginPackage.Open(new MemoryStream(package));
        return PluginPackage.SharedName(opened.Manifest, opened.Hash);
    }

    [Fact]
    public async Task Packages_are_found_on_a_folders_own_level_and_others_are_named_with_their_reason()
    {
        var place = Place("a");
        Write(place.Folder, "b.digplugin", Package());
        Write(place.Folder, "a.DIGPLUGIN", Version("1.3.0"));
        Write(place.Folder, "broken.digplugin", [1, 2, 3]);
        Write(place.Folder, "later.digplugin", Package(With(("minApp", "\"0.22.0\""))));
        Write(place.Folder, "api.digplugin", Package(With(("api", "2"))));
        Write(place.Folder, "format.digplugin", Package(With(("format", "2"))));
        Write(place.Folder, "Weather-1.9.0-0000000000000000.digplugin", Package()); // seen without its hash
        Write(place.Folder, "other.zip", Package());
        Write(Path.Combine(place.Folder, "below"), "c.digplugin", Package());
        var before = Directory.GetFileSystemEntries(place.Folder, "*", SearchOption.AllDirectories);

        var result = Assert.Single(await new PluginScan(App).LookAsync([place], Long));
        Assert.Equal((PluginPlaceState.Looked, false), (result.State, result.IsCut));
        Assert.Equal(["a.DIGPLUGIN", "b.digplugin"], result.Found.Select(found => Path.GetFileName(found.FilePath)));
        Assert.Equal(new PluginVersion(1, 3, 0), result.Found[0].Manifest.Version);
        Assert.Equal(
            [("api.digplugin", PluginProblem.NeedsNewerBar), ("broken.digplugin", PluginProblem.NoZip), ("format.digplugin", PluginProblem.NeedsNewerBar),
             ("later.digplugin", PluginProblem.NeedsNewerBar), ("Weather-1.9.0-0000000000000000.digplugin", PluginProblem.NameIsNotContent)],
            result.Refused.Select(refused => (Path.GetFileName(refused.FilePath), refused.Problem)));
        Assert.Equal(before, Directory.GetFileSystemEntries(place.Folder, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task In_the_sync_place_a_name_must_say_what_the_file_is()
    {
        var place = Place("sync", PluginPlaceKind.Sync);
        var package = Package();
        Write(place.Folder, NameOf(package), package);
        Write(place.Folder, NameOf(package).Replace(".digplugin", " (1).digplugin"), package); // a sync program's second copy
        Write(place.Folder, "mine.digplugin", package);
        var scan = new PluginScan(App);
        Write(place.Folder, "Weather-1.2.0-0000000000000000.digplugin", package); // a lie only its whole content shows
        var result = Assert.Single(await scan.LookAsync([place], Long));
        Assert.Equal(["Weather-1.2.0-0000000000000000.digplugin", NameOf(package)], result.Found.Select(found => Path.GetFileName(found.FilePath)).Order(StringComparer.Ordinal));
        Assert.All(result.Found, found => Assert.Null(found.Hash)); // nothing is read whole for the list
        foreach (var found in result.Found)
        {
            var (read, refused) = await scan.ReadWholeAsync(found);
            var isTrue = Path.GetFileName(found.FilePath) == NameOf(package);
            Assert.Equal(isTrue, read is not null);
            Assert.Equal(isTrue ? null : PluginProblem.NameIsNotContent, refused?.Problem);
        }

        Assert.Equal(64, Assert.Single(Assert.Single(await scan.LookAsync([place], Long)).Found, found => found.Hash is not null).Hash!.Length); // and then known
        Assert.All(result.Refused, refused => Assert.Equal(PluginProblem.NameIsNotContent, refused.Problem));
        Assert.Equal(2, result.Refused.Count);
    }

    [Fact]
    public async Task What_did_not_change_is_not_read_again()
    {
        var place = Place("a");
        var file = Write(place.Folder, "a.digplugin", Package());
        Write(place.Folder, "bad.digplugin", [1]);
        var scan = new PluginScan(App);
        await scan.LookAsync([place], Long);
        var again = Assert.Single(await scan.LookAsync([place], Long));
        Assert.Equal(2, scan.Opened);
        Assert.Single(again.Found);
        Assert.Single(again.Refused);
        File.WriteAllBytes(file, Version("2.0.0"));
        Assert.Equal(new PluginVersion(2, 0, 0), Assert.Single(Assert.Single(await scan.LookAsync([place], Long)).Found).Manifest.Version);
        Assert.Equal(3, scan.Opened);
    }

    [Fact]
    public async Task A_folder_that_does_not_answer_holds_no_one_and_one_that_is_gone_is_said()
    {
        var (slow, quick) = (Place("slow"), Place("quick"));
        Write(quick.Folder, "a.digplugin", Package());
        using var release = new ManualResetEventSlim();
        var scan = new PluginScan(App) { Before = place => { if (place == slow) { release.Wait(); } } };
        var gone = new PluginPlace(Path.Combine(_folder, "gone"), PluginPlaceKind.Folder);
        var looking = scan.LookAsync([slow, quick, gone], TimeSpan.FromSeconds(3));
        var results = await looking.WaitAsync(Long);
        var (begun, before) = (0, scan.Before);
        scan.Before = place => { Interlocked.Increment(ref begun); before!(place); };
        var again = (await scan.LookAsync([slow, quick], TimeSpan.FromSeconds(1)).WaitAsync(Long)).Select(result => result.State).ToList();
        Assert.Equal([PluginPlaceState.NoAnswer, PluginPlaceState.Looked], again);
        Assert.Equal(1, begun); // the one that hangs has no second thread (review 93 X9)
        release.Set();
        Assert.Equal(PluginPlaceState.Looked, Assert.Single(await scan.LookAsync([slow], Long)).State);
        Assert.Equal([PluginPlaceState.TooSlow, PluginPlaceState.Looked, PluginPlaceState.NotReachable], results.Select(result => result.State));
        Assert.Single(results[1].Found);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.LookAsync([quick], Long, cancelled.Token));
    }

    /// <summary>Review 85 P1, P9 and the tests wanted: one file's trouble is its own.</summary>
    [Fact]
    public async Task One_odd_file_costs_no_other()
    {
        var place = Place("a");
        Write(place.Folder, "good.digplugin", Package());
        Write(place.Folder, "online.digplugin", Package());
        Write(place.Folder, "fault.digplugin", Package());
        Write(place.Folder, "zip64.digplugin", PluginPackageTests.WithZip64Sizes(long.MaxValue, long.MaxValue));
        var expected = new List<string> { "fault.digplugin", "online.digplugin", "zip64.digplugin" };
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(place.Folder, "link.digplugin"), Path.Combine(place.Folder, "good.digplugin")); // not followed, not listed
            File.CreateSymbolicLink(Path.Combine(_folder, "b.digplugin"), "/proc/self/mem");
        }

        var scan = new PluginScan(App)
        {
            AttributesOf = file => file.Name.StartsWith("online", StringComparison.Ordinal) ? (FileAttributes)0x400000
                : file.Name.StartsWith("fault", StringComparison.Ordinal) ? throw new InvalidOperationException("whatever") : file.Attributes,
        };
        var result = Assert.Single(await scan.LookAsync([place], Long));
        Assert.Equal(PluginPlaceState.Looked, result.State);
        var good = Assert.Single(result.Found);
        Assert.Equal(expected, result.Refused.Select(refused => Path.GetFileName(refused.FilePath)));
        Assert.Equal([PluginProblem.NotReadable, PluginProblem.OnlineOnly, PluginProblem.TooLarge], result.Refused.Select(refused => refused.Problem));

        Assert.Equal(PluginProblem.OnlineOnly, (await scan.ReadWholeAsync(good with { FilePath = Path.Combine(place.Folder, "online.digplugin") })).Refused!.Problem);
        Assert.Equal(PluginProblem.NotReadable, (await scan.ReadWholeAsync(good with { FilePath = Path.Combine(place.Folder, "gone.digplugin") })).Refused!.Problem);
        Assert.Equal(PluginProblem.NotReadable, (await scan.ReadWholeAsync(good with { FilePath = Path.Combine(place.Folder, "fault.digplugin") })).Refused!.Problem);
    }

    /// <summary>What is remembered goes by size and date, which a file can keep: installing takes what is there then (P10).</summary>
    [Fact]
    public async Task What_is_remembered_is_never_what_is_installed()
    {
        var place = Place("a");
        var file = Write(place.Folder, "a.digplugin", Version("1.2.0", "one"));
        var date = File.GetLastWriteTimeUtc(file);
        var scan = new PluginScan(App);
        var found = (await scan.ReadWholeAsync(Assert.Single(Assert.Single(await scan.LookAsync([place], Long)).Found))).Found!;
        File.WriteAllBytes(file, Version("1.2.0", "two"));
        File.SetLastWriteTimeUtc(file, date);
        Assert.Equal(found.Hash, Assert.Single(Assert.Single(await scan.LookAsync([place], Long)).Found).Hash); // the list is deceived
        using var package = PluginPackage.Open(file);
        var (_, approval) = new PluginStore(_folder, App).Install(package);
        Assert.NotEqual(found.Hash, approval.Hash);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))), approval.Hash);
    }

    [Fact]
    public async Task The_folders_and_packages_are_counted()
    {
        var (many, last) = (Place("many"), Place("last"));
        var package = Package();
        for (var i = 0; i < 201; i++)
        {
            Write(many.Folder, $"{i:000}.digplugin", i < 150 ? package : [1]);
        }

        Write(last.Folder, "a.digplugin", package);
        var places = new List<PluginPlace> { many, last };
        places.AddRange(Enumerable.Range(0, PluginScan.MaxPlaces - 1).Select(i => Place($"p{i}")));
        var results = await new PluginScan(App).LookAsync(places, Long);
        Assert.Equal((200, true), (results[0].Found.Count + results[0].Refused.Count, results[0].IsCut)); // whichever the folder gave first
        Assert.Equal((0, true), (results[1].Found.Count, results[1].IsCut)); // 200 in all
        Assert.Equal(PluginScan.MaxPlaces + 1, results.Count);
        Assert.Equal(PluginPlaceState.NotLooked, results[^1].State);
    }

    [Fact]
    public void The_lists_say_what_is_installed_and_how_what_was_found_relates_to_it()
    {
        var store = new PluginStore(_folder, App);
        var trust = new PluginTrust(null);
        var arrivals = new PluginArrivals(null);
        string Install(byte[] bytes, bool approve = true)
        {
            using var package = PluginPackage.Open(new MemoryStream(bytes));
            var (_, approval) = store.Install(package);
            if (approve)
            {
                trust.Approve(approval);
            }

            return package.Hash;
        }

        FoundPlugin Found(byte[] bytes, string at = "x")
        {
            using var package = PluginPackage.Open(new MemoryStream(bytes));
            return new FoundPlugin(new PluginPlace(at, PluginPlaceKind.Folder), at, bytes.Length, package.Hash, null, package.Manifest);
        }

        static byte[] Other(string id, string name) => Package(With(("id", $"\"{id}\""), ("name", $$"""{"en":"{{name}}"}""")));

        var installed = Install(Version("1.2.0"));
        Install(Version("1.3.0"), approve: false); // came with the data folder from another PC
        var waiting = Install(Other("com.example.alpha", "Alpha"), approve: false);
        var news = Other("com.example.new", "New");
        arrivals.Add(Found(news).Hash!, "LAPTOP", DateTimeOffset.UnixEpoch);
        FoundPlugin[] found = [Found(Version("1.2.0")), Found(Version("1.4.0"), "one"), Found(Version("1.4.0"), "two"), Found(Version("1.5.0")), Found(Version("1.1.0")), Found(Version("1.2.0", "other")), Found(news)];

        PluginCatalog Make(PluginSituation situation, params BuildFolderPlugin[] folders) => PluginCatalog.Make(PluginCatalog.Known(store, trust), folders, found, situation, arrivals);
        PluginSituation Of(PluginRun run, bool paused = false, params string[] disabled) => new(paused, disabled.ToHashSet(), new Dictionary<string, PluginRun> { ["com.example.weather"] = run });

        var catalog = Make(Of(PluginRun.Running));
        Assert.Equal([("Alpha", PluginState.Waiting, waiting), ("Weather", PluginState.Running, installed)], catalog.Installed.Select(entry => (entry.Manifest.Name.En, entry.State, entry.Installed!.Hash)));
        Assert.Equal(new PluginVersion(1, 5, 0), catalog.Installed[1].Update!.Manifest.Version);
        Assert.Null(catalog.Installed[0].Update);
        Assert.Equal(
            [("New", "1.2.0", PluginRelation.New, "LAPTOP"), ("Weather", "1.5.0", PluginRelation.Update, null), ("Weather", "1.4.0", PluginRelation.Update, null),
             ("Weather", "1.2.0", PluginRelation.SameVersion, null), ("Weather", "1.1.0", PluginRelation.Older, null)],
            catalog.Available.Select(entry => (entry.Found.Manifest.Name.En, entry.Found.Manifest.Version.ToString(), entry.Relation, entry.FromPc)));
        Assert.Equal("one", catalog.Available[2].Found.FilePath); // the same file twice is one

        PluginState State(PluginSituation situation) => Make(situation).Installed[1].State;
        Assert.Equal(PluginState.Starting, State(Of(PluginRun.None)));
        Assert.Equal(PluginState.Stopped, State(Of(PluginRun.Stopped)));
        Assert.Equal(PluginState.Changed, State(Of(PluginRun.Changed)));
        Assert.Equal(PluginState.Paused, State(Of(PluginRun.Running, paused: true)));
        Assert.Equal(PluginState.Disabled, State(Of(PluginRun.Running, paused: true, "com.example.weather")));
        Assert.Equal(PluginState.Waiting, Make(Of(PluginRun.None, true, "com.example.alpha")).Installed[0].State);

        // A build folder stands in for the installed one on this PC, and has no update.
        var built = Assert.Single(Make(Of(PluginRun.Running), new BuildFolderPlugin("build", Manifest, IsApproved: true)).Installed, entry => entry.BuildFolder is not null);
        Assert.Equal(("build", PluginState.Running, installed), (built.BuildFolder, built.State, built.Installed!.Hash));
        Assert.Null(built.Update);

        // One that is not approved waits on a line of its own, and the installed one runs on (review 85 P4).
        var lines = Make(Of(PluginRun.Running), new BuildFolderPlugin("build", Manifest, IsApproved: false)).Installed.Where(entry => entry.Manifest.Id == "com.example.weather").ToList();
        Assert.Equal([(null, PluginState.Running), ("build", PluginState.Waiting)], lines.Select(entry => (entry.BuildFolder, entry.State)).OrderBy(line => line.BuildFolder));

        // Before they are read whole: what a name says is believed for the list only, and the same version is not called another.
        FoundPlugin Unread(byte[] bytes, string? claims) => Found(bytes) with { Hash = null, ClaimedHash = claims, FilePath = claims ?? "free" };
        found = [Unread(Version("1.2.0"), installed[..16]), Unread(Version("1.2.0"), null), Unread(news, Found(news).Hash![..16]), Found(news)];
        Assert.Equal([("New", PluginRelation.New, "LAPTOP"), ("Weather", PluginRelation.NotKnownYet, null)], Make(Of(PluginRun.Running)).Available.Select(entry => (entry.Found.Manifest.Name.En, entry.Relation, entry.FromPc)));
    }
}
