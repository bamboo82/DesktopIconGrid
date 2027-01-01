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
        Write(place.Folder, "Weather-1.2.0-0000000000000000.digplugin", Package());
        Write(place.Folder, "other.zip", Package());
        Write(Path.Combine(place.Folder, "below"), "c.digplugin", Package());
        var before = Directory.GetFileSystemEntries(place.Folder, "*", SearchOption.AllDirectories);

        var result = Assert.Single(await new PluginScan(App).LookAsync([place], Long));
        Assert.Equal((PluginPlaceState.Looked, false), (result.State, result.IsCut));
        Assert.Equal(["a.DIGPLUGIN", "b.digplugin"], result.Found.Select(found => Path.GetFileName(found.FilePath)));
        Assert.Equal(new PluginVersion(1, 3, 0), result.Found[0].Manifest.Version);
        Assert.Equal(
            [("api.digplugin", PluginProblem.NeedsNewerBar), ("broken.digplugin", PluginProblem.NoZip), ("format.digplugin", PluginProblem.NeedsNewerBar),
             ("later.digplugin", PluginProblem.NeedsNewerBar), ("Weather-1.2.0-0000000000000000.digplugin", PluginProblem.NameIsNotContent)],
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
        var result = Assert.Single(await new PluginScan(App).LookAsync([place], Long));
        Assert.Equal(NameOf(package), Path.GetFileName(Assert.Single(result.Found).FilePath));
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
        release.Set();
        Assert.Equal([PluginPlaceState.TooSlow, PluginPlaceState.Looked, PluginPlaceState.NotReachable], results.Select(result => result.State));
        Assert.Single(results[1].Found);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.LookAsync([quick], Long, cancelled.Token));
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
        places.AddRange(Enumerable.Range(0, 7).Select(i => Place($"p{i}")));
        var results = await new PluginScan(App).LookAsync(places, Long);
        Assert.Equal((150, 50, true), (results[0].Found.Count, results[0].Refused.Count, results[0].IsCut));
        Assert.Equal((0, true), (results[1].Found.Count, results[1].IsCut)); // 200 in all
        Assert.Equal(9, results.Count);
        Assert.Equal(PluginPlaceState.NotLooked, results[8].State);
    }

    [Fact]
    public void The_lists_say_what_is_installed_and_how_what_was_found_relates_to_it()
    {
        var store = new PluginStore(_folder);
        var trust = new PluginTrust(null);
        var arrivals = new PluginArrivals(null);
        string Install(byte[] bytes, bool approve = true)
        {
            using var package = PluginPackage.Open(new MemoryStream(bytes));
            var (_, files) = store.Install(package);
            if (approve)
            {
                trust.Approve(new PluginApproval(package.Manifest.Id, package.Manifest.Version.ToString(), package.Hash, files));
            }

            return package.Hash;
        }

        FoundPlugin Found(byte[] bytes, string at = "x")
        {
            using var package = PluginPackage.Open(new MemoryStream(bytes));
            return new FoundPlugin(new PluginPlace(at, PluginPlaceKind.Folder), at, bytes.Length, package.Hash, package.Manifest);
        }

        static byte[] Other(string id, string name) => Package(With(("id", $"\"{id}\""), ("name", $$"""{"en":"{{name}}"}""")));

        var installed = Install(Version("1.2.0"));
        Install(Version("1.3.0"), approve: false); // came with the data folder from another PC
        var waiting = Install(Other("com.example.alpha", "Alpha"), approve: false);
        var news = Other("com.example.new", "New");
        arrivals.Add(Found(news).Hash, "LAPTOP", DateTimeOffset.UnixEpoch);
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
        var built = Assert.Single(Make(Of(PluginRun.Running), new BuildFolderPlugin("build", Manifest)).Installed, entry => entry.BuildFolder is not null);
        Assert.Equal(("build", PluginState.Running, installed), (built.BuildFolder, built.State, built.Installed!.Hash));
        Assert.Null(built.Update);
    }
}
