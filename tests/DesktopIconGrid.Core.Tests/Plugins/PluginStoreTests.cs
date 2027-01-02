using System.Text.Json.Nodes;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Core.Sync;
using static DesktopIconGrid.Core.Tests.Plugins.PluginSamples;

namespace DesktopIconGrid.Core.Tests.Plugins;

/// <summary>Installing, the check before a start, the approvals and who sent what.</summary>
[Collection("This device")]
public sealed class PluginStoreTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dig-plugins-").FullName;
    private readonly string? _device = ThisDevice.Id;
    private readonly PluginStore _store;

    public PluginStoreTests()
    {
        ThisDevice.Id = "pc-a";
        _store = new PluginStore(_data, App);
    }

    public void Dispose()
    {
        ThisDevice.Id = _device;
        ThisDevice.IsOfThisMachine = true;
        Directory.Delete(_data, recursive: true);
    }

    private string TrustFile => Path.Combine(_data, PluginTrust.FileName);

    private (InstalledPlugin Plugin, PluginApproval Approval) Install(byte[] package)
    {
        using var opened = PluginPackage.Open(new MemoryStream(package));
        return _store.Install(opened);
    }

    private string[] InRoot => [.. Directory.GetFileSystemEntries(_store.Root).Select(Path.GetFileName).Order()!];

    [Fact]
    public void A_package_is_installed_to_its_own_place_with_itself_beside_it()
    {
        var bytes = Package();
        var (plugin, approval) = Install(bytes);
        Assert.Equal(Path.Combine(_data, "plugins", "com.example.weather", "1.2.0-" + approval.Hash[..16]), plugin.Folder);
        Assert.Equal(["lib/Weather.dll", "plugin.json"], approval.Files.Keys.Order());
        Assert.Null(PluginStore.FirstChange(plugin.Folder, approval.Files));
        Assert.Equal(bytes, File.ReadAllBytes(plugin.PackageFile));
        Assert.Equal(["com.example.weather"], InRoot); // nothing temporary left
        Assert.Equal(plugin, Assert.Single(_store.List()));
        using (var again = PluginStore.OpenPackage(plugin, approval.Hash))
        {
            Assert.Equal(approval.Hash, again.Hash);
        }

        Assert.Equal(plugin, Install(bytes).Plugin); // twice is once
        File.WriteAllText(Path.Combine(plugin.Folder, "lib", "Weather.dll"), "changed");
        Install(bytes); // and mends what someone changed
        Assert.Null(PluginStore.FirstChange(plugin.Folder, approval.Files));
        Assert.Equal(["com.example.weather"], InRoot);

        File.WriteAllBytes(plugin.PackageFile, Version("1.2.0"));
        Assert.Equal(PluginProblem.Changed, ProblemOf(() => PluginStore.OpenPackage(plugin, approval.Hash)));
    }

    [Fact]
    public void Any_change_is_found_before_a_start()
    {
        var (plugin, approval) = Install(Package());
        var library = Path.Combine(plugin.Folder, "lib", "Weather.dll");
        string? Change() => PluginStore.FirstChange(plugin.Folder, approval.Files);

        File.WriteAllText(library, "not reallY"); // as long as before
        Assert.Equal("lib/Weather.dll", Change());
        File.Delete(library);
        Assert.Equal("lib/Weather.dll", Change());
        File.WriteAllText(library, "not really");
        Assert.Null(Change());

        var extra = Path.Combine(plugin.Folder, "lib", "version.dll"); // one a program would load from there
        File.WriteAllText(extra, "");
        Assert.Equal("lib/version.dll", Change());
        File.Delete(extra);
        if (!OperatingSystem.IsWindows())
        {
            File.Move(library, library + "2");
            File.CreateSymbolicLink(library, library + "2");
            Assert.NotNull(Change());
        }

        Directory.Delete(plugin.Folder, recursive: true);
        Assert.NotNull(Change());
    }

    [Fact]
    public void An_install_that_is_refused_leaves_nothing_and_an_old_rest_is_cleaned_up()
    {
        using (var package = PluginPackage.Open(new MemoryStream(Package())))
        {
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => _store.Install(package, cancelled.Token));
        }

        Assert.Empty(InRoot);
        Directory.CreateDirectory(Path.Combine(_store.Root, ".tmp-1", "files"));
        Directory.CreateDirectory(Path.Combine(_store.Root, "My notes"));
        Directory.CreateDirectory(Path.Combine(_store.Root, "com.example.weather", "backup"));
        Assert.Empty(_store.List()); // none of ours
        _store.CleanUp();
        Assert.Equal(["My notes", "com.example.weather"], InRoot.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_copy_nobody_approved_goes_at_the_start_when_another_version_is_approved()
    {
        var trust = new PluginTrust(null);
        var (old, approval) = Install(Version("1.0.0"));
        var (left, _) = Install(Version("1.1.0")); // the bar ended while its question stood
        var (waits, _) = Install(Package(With(("id", "\"com.example.other\""))));
        PluginCatalog.DropLeftOver(_store, trust);
        Assert.Equal(3, _store.List().Count); // none is approved: each of them waits
        trust.Approve(approval);

        // Until then a file of it that the user gives is not hidden by the copy.
        using var package = PluginPackage.Open(left.PackageFile);
        var found = new FoundPlugin(new PluginPlace("x", PluginPlaceKind.Folder), "x.digplugin", 1, package.Hash, null, package.Manifest);
        var situation = new PluginSituation(false, new HashSet<string>(), new Dictionary<string, PluginRun>());
        Assert.Equal(PluginRelation.Update, Assert.Single(PluginCatalog.Make(PluginCatalog.Known(_store, trust), [], [found], situation, new PluginArrivals(null)).Available).Relation);
        package.Dispose();

        PluginCatalog.DropLeftOver(_store, trust);
        Assert.Equal([waits, old], _store.List().OrderBy(plugin => plugin.Id, StringComparer.Ordinal));
        Assert.Equal(["lib/Weather.dll", "plugin.json", "readme.txt"], PluginStore.FilesIn(old.Folder).Select(file => file.Path));
        Assert.Empty(PluginStore.FilesIn(left.Folder));
    }

    [Fact]
    public void An_approval_that_could_not_be_taken_out_of_the_file_is_tried_again()
    {
        var (_, approval) = Install(Package());
        var tiles = new CommandTrust(Path.Combine(_data, "tiles.json"));
        var trust = new PluginTrust(TrustFile);
        foreach (var file in new[] { TrustFile, Path.Combine(_data, "tiles.json") })
        {
            trust.Approve(approval);
            Assert.True(tiles.ApprovePluginTile(new string('a', 64), approval.Id));
            Directory.CreateDirectory(file + ".tmp"); // nothing can be written in its place
            Assert.False(trust.RemovePlugin(approval.Id, tiles));
            Assert.Null(trust.ApprovalOf(approval.Hash)); // now it counts no more in any case
            Assert.False(trust.RemovePlugin(approval.Id, tiles));
            Directory.Delete(file + ".tmp");
        }

        Assert.True(trust.RemovePlugin(approval.Id, tiles));
        Assert.Null(new PluginTrust(TrustFile).ApprovalOf(approval.Hash));
        Assert.False(new CommandTrust(Path.Combine(_data, "tiles.json")).IsApproved(new string('a', 64)));
    }

    [Fact]
    public async Task A_file_the_user_gave_is_read_once_as_long_as_it_stays_the_same()
    {
        var file = Path.Combine(_data, "one.digplugin");
        File.WriteAllBytes(file, Version("1.0.0"));
        var scan = new PluginScan(App);
        var first = (await scan.ReadFileAsync(file)).Found!;
        Assert.Equal(first, (await scan.ReadFileAsync(file)).Found);
        Assert.Equal(1, scan.Opened);
        File.WriteAllBytes(file, Version("1.1.0"));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal("1.1.0", (await scan.ReadFileAsync(file)).Found!.Manifest.Version.ToString());
        Assert.Equal(2, scan.Opened);
    }

    [Fact]
    public void Removing_takes_one_version_or_all_and_nothing_else()
    {
        var old = Install(Version("1.0.0")).Plugin;
        var now = Install(Version("1.1.0")).Plugin;
        Install(Package(With(("id", "\"com.example.other\""))));
        Assert.Equal([old, now], _store.List().Where(plugin => plugin.Id == "com.example.weather"));
        Assert.True(_store.Remove(old));
        Assert.False(File.Exists(old.PackageFile));
        Assert.True(Directory.Exists(now.Folder));
        if (OperatingSystem.IsWindows())
        {
            using var held = new FileStream(Path.Combine(now.Folder, "plugin.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.False(_store.Remove("com.example.weather")); // its host still runs
            Assert.True(File.Exists(now.PackageFile));
        }

        Assert.True(_store.Remove("com.example.weather"));
        Assert.Equal(["com.example.other"], InRoot);
        Assert.True(_store.Remove("com.example.weather")); // gone already
        Assert.Throws<ArgumentException>(() => _store.Remove(".."));
    }

    [Fact]
    public void A_read_only_file_is_removed_and_one_that_is_held_for_a_moment_is_waited_for()
    {
        var plugin = Install(Package()).Plugin;
        foreach (var file in new[] { plugin.PackageFile, Path.Combine(plugin.Folder, "plugin.json") })
        {
            File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
        }

        Assert.True(_store.Remove("com.example.weather"));
        Assert.Empty(InRoot);

        if (OperatingSystem.IsWindows())
        {
            plugin = Install(Package()).Plugin;
            var held = new FileStream(Path.Combine(plugin.Folder, "plugin.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
            var letGo = new Thread(() =>
            {
                Thread.Sleep(150);
                held.Dispose();
            }); // of its own: a timer waits for a free thread, which comes too late while many tests run
            letGo.Start();
            Assert.True(_store.Remove(plugin));
            letGo.Join();
        }
    }

    [Fact]
    public void An_approval_is_this_pcs_alone_and_is_kept()
    {
        var (_, approval) = Install(Package());
        var trust = new PluginTrust(TrustFile);
        Assert.Null(trust.ApprovalOf(approval.Hash));
        var changes = 0;
        trust.Changed += (_, _) => changes++;
        Assert.Equal(PluginApproved.Kept, trust.Approve(approval));
        Assert.Equal(PluginApproved.Kept, trust.ApproveFolder(Path.Combine(_data, "build") + Path.DirectorySeparatorChar, "com.example.built", Anywhere));
        Assert.Equal(2, changes);

        var again = new PluginTrust(TrustFile);
        Assert.Equal(approval.Files, again.ApprovalOf(approval.Hash.ToUpperInvariant())!.Files);
        Assert.True(again.IsFolderApproved(Path.Combine(_data, "build"), "com.example.built", Anywhere));
        Assert.False(again.IsFolderApproved(Path.Combine(_data, "build", "sub"), "com.example.built", Anywhere));
        Assert.False(again.IsFolderApproved(Path.Combine(_data, "build"), approval.Id, Anywhere)); // it says it is another plugin now

        ThisDevice.Id = "pc-b"; // the data folder on a stick
        Assert.Null(again.ApprovalOf(approval.Hash));
        Assert.Empty(again.Approvals);
        Assert.False(again.IsFolderApproved(Path.Combine(_data, "build"), "com.example.built", Anywhere));
        again.Approve(approval);
        Assert.True(again.RemovePlugin(approval.Id, new CommandTrust(null))); // its files go for both
        ThisDevice.Id = "pc-a";
        Assert.Null(new PluginTrust(TrustFile).ApprovalOf(approval.Hash));
        Assert.True(again.RemoveFolder(Path.Combine(_data, "build")));
        Assert.False(new PluginTrust(TrustFile).IsFolderApproved(Path.Combine(_data, "build"), "com.example.built", Anywhere));
    }

    [Fact]
    public void Without_this_pcs_own_key_an_approval_ends_with_the_program()
    {
        var (_, approval) = Install(Package());
        new PluginTrust(TrustFile).Approve(approval);
        ThisDevice.IsOfThisMachine = false;
        var trust = new PluginTrust(TrustFile);
        Assert.Null(trust.ApprovalOf(approval.Hash)); // the file may be another PC's
        Assert.Equal(PluginApproved.UntilExit, trust.Approve(approval));
        Assert.Equal(PluginApproved.UntilExit, trust.ApproveFolder(_data, approval.Id, Anywhere));
        Assert.NotNull(trust.ApprovalOf(approval.Hash));
        Assert.True(trust.IsFolderApproved(_data, approval.Id, Anywhere));
        Assert.Null(new PluginTrust(TrustFile).ApprovalOf(approval.Hash));
        var tiles = new CommandTrust(null);
        tiles.ApprovePluginTile(approval.Hash, approval.Id);
        trust.RemovePlugin(approval.Id, tiles);
        Assert.Null(trust.ApprovalOf(approval.Hash));
        Assert.False(trust.IsFolderApproved(_data, approval.Id, Anywhere));
        Assert.False(tiles.IsApproved(approval.Hash));
    }

    private static PluginApproval Of(int i) => new("a.b", "1.0.0", i.ToString("x64"), new Dictionary<string, string> { ["plugin.json"] = new('0', 64) });

    [Fact]
    public void The_65th_is_refused_and_each_pc_has_its_own_64()
    {
        var now = DateTimeOffset.UnixEpoch;
        var trust = new PluginTrust(TrustFile, () => now = now.AddMinutes(-1)); // a clock set back changes nothing
        for (var i = 0; i < 63; i++)
        {
            Assert.Equal(PluginApproved.Kept, trust.Approve(Of(i)));
        }

        Assert.Equal(PluginApproved.Kept, trust.ApproveFolder(_data, "a.b", Anywhere)); // a folder counts too
        Assert.Equal(PluginApproved.Full, trust.Approve(Of(64)));
        Assert.Equal(PluginApproved.Full, trust.ApproveFolder(Path.Combine(_data, "other"), "a.b", Anywhere));
        Assert.Equal(PluginApproved.Kept, trust.Approve(Of(5))); // one that is there again is no more
        Assert.Null(trust.ApprovalOf(Of(64).Hash));

        ThisDevice.Id = "pc-b";
        for (var i = 100; i < 164; i++)
        {
            Assert.Equal(PluginApproved.Kept, trust.Approve(Of(i)));
        }

        Assert.Equal(64, new PluginTrust(TrustFile).Approvals.Count);
        ThisDevice.Id = "pc-a";
        trust = new PluginTrust(TrustFile);
        Assert.Equal(63, trust.Approvals.Count);
        Assert.NotNull(trust.ApprovalOf(Of(0).Hash));
        Assert.True(trust.RemovePackage(Of(0).Hash));
        Assert.Equal(PluginApproved.Kept, trust.Approve(Of(64)));
        Assert.Throws<ArgumentException>(() => trust.Approve(Of(1) with { Files = new Dictionary<string, string> { ["../a"] = new('0', 64) } }));
    }

    /// <summary>Review 94 Y1.</summary>
    [Fact]
    public void Only_an_approval_that_is_in_the_file_can_stay_behind_in_it()
    {
        var trust = new PluginTrust(TrustFile);
        Assert.Equal(PluginApproved.Kept, trust.Approve(Of(0)));
        Directory.CreateDirectory(TrustFile + ".tmp"); // nothing can be written
        Assert.Equal(PluginApproved.UntilExit, trust.Approve(Of(1)));
        Assert.True(trust.RemovePackage(Of(1).Hash)); // an update took its place
        Assert.True(trust.RemovePackage(Of(1).Hash)); // and it is installed again

        Assert.Equal(PluginApproved.UntilExit, trust.Approve(Of(0))); // the same one again: the older approval is still there
        Assert.False(trust.RemovePackage(Of(0).Hash));
        Assert.False(trust.RemovePackage(Of(0).Hash));
        Assert.Null(trust.ApprovalOf(Of(0).Hash));
        Assert.NotNull(new PluginTrust(TrustFile).ApprovalOf(Of(0).Hash));
        Directory.Delete(TrustFile + ".tmp");
        Assert.True(trust.RemovePackage(Of(0).Hash));
        Assert.Empty(new PluginTrust(TrustFile).Approvals);
    }

    [Fact]
    public void Of_more_in_a_file_the_newest_are_kept()
    {
        new PluginTrust(TrustFile, () => DateTimeOffset.UnixEpoch).Approve(Of(0));
        var file = JsonNode.Parse(File.ReadAllText(TrustFile))!;
        var list = file["approved"]!.AsArray();
        for (var i = 1; i < 70; i++)
        {
            var more = list[0]!.DeepClone();
            more["approved"] = DateTimeOffset.UnixEpoch.AddDays(i);
            more["package"]!["hash"] = Of(i).Hash;
            list.Add(more);
        }

        File.WriteAllText(TrustFile, file.ToJsonString());
        var trust = new PluginTrust(TrustFile);
        Assert.Equal(64, trust.Approvals.Count);
        Assert.Null(trust.ApprovalOf(Of(5).Hash));
        Assert.NotNull(trust.ApprovalOf(Of(69).Hash));
    }

    /// <summary>Review 85 P4: the one way from "it arrived" to "it runs".</summary>
    [Fact]
    public void A_build_folder_something_could_arrive_in_is_refused()
    {
        var trust = new PluginTrust(null);
        PluginProblem Refused(string folder, PluginFolderRules rules) => ProblemOf(() => trust.ApproveFolder(folder, "a.b", rules));
        foreach (var folder in new[] { "build", "..\\build", @"\\server\share\build", "//server/share", @"\\?\C:\build", @"\\.\C:\build", @"\\?\UNC\server\share", "C:build" })
        {
            Assert.Equal(PluginProblem.FolderNotAllowed, Refused(folder, Anywhere));
        }

        var build = Directory.CreateDirectory(Path.Combine(_data, "sync", "dev", "build")).FullName;
        foreach (var type in new[] { DriveType.Network, DriveType.Removable, DriveType.CDRom, DriveType.Unknown, DriveType.NoRootDirectory, DriveType.Ram })
        {
            Assert.Equal(PluginProblem.FolderNotAllowed, Refused(build, new PluginFolderRules(new FakeDrives(type), [])));
        }

        PluginFolderProblem? Why(string folder, PluginFolderRules rules) => Assert.Throws<PluginException>(() => PluginBuildFolder.Check(folder, rules)).Folder;
        Assert.Equal(
            (PluginFolderProblem.NoPathOnDrive, PluginFolderProblem.NoFixedDrive, PluginFolderProblem.FilesArrive),
            (Why(@"\\server\share", Anywhere), Why(build, new PluginFolderRules(new FakeDrives(DriveType.Removable), [])), Why(build, new PluginFolderRules(new FakeDrives(), [build]))));
        foreach (var data in new[] { build, Path.Combine(build, "data"), Path.GetDirectoryName(build)! })
        {
            Assert.Equal(PluginFolderProblem.BarData, Why(build, new PluginFolderRules(new FakeDrives(), [], data)));
        }

        PluginBuildFolder.Check(build, new PluginFolderRules(new FakeDrives(), [], build + "-2"));
        Assert.Equal(PluginProblem.NoManifest, ProblemOf(() => PluginBuildFolder.Read(build, Anywhere, new PluginVersion(9, 0, 0))));

        PluginFolderRules Arriving(params string[] folders) => new(new FakeDrives(), folders);
        Assert.Equal(PluginProblem.FolderNotAllowed, Refused(build, Arriving(Path.Combine(_data, "sync")))); // in it
        Assert.Equal(PluginProblem.FolderNotAllowed, Refused(build, Arriving("", build.ToUpperInvariant() + Path.DirectorySeparatorChar))); // it itself
        Assert.Equal(PluginProblem.FolderNotAllowed, Refused(Path.Combine(_data, "sync"), Arriving(build))); // around it
        Assert.Equal(PluginProblem.FolderNotAllowed, Refused(Path.Combine(_data, "other", "..", "sync"), Arriving(Path.Combine(_data, "sync"))));
        trust.ApproveFolder(build, "a.b", Arriving(Path.Combine(_data, "sy"), @"\\server\share"));
        Assert.True(trust.IsFolderApproved(build, "a.b", Anywhere));
        Assert.False(trust.IsFolderApproved(build, "a.b", Arriving(Path.Combine(_data, "sync")))); // the sync place was moved there since

        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(_data, "link"), Path.Combine(_data, "sync"));
            Assert.Equal(PluginProblem.FolderNotAllowed, Refused(Path.Combine(_data, "link", "dev"), Anywhere));
        }
    }

    /// <summary>Two packages whose hashes begin alike; with the real 16 digits nobody finds one.</summary>
    [Fact]
    public void A_package_is_its_whole_hash_and_never_takes_anothers_place()
    {
        var store = new PluginStore(_data, App) { HashDigits = 2 };
        InstalledPlugin first;
        PluginApproval approval;
        using (var package = PluginPackage.Open(new MemoryStream(Version("1.0.0"))))
        {
            (first, approval) = store.Install(package);
        }

        var other = Enumerable.Range(0, 100_000).Select(i => Version("1.0.0", $"{i}"))
            .First(bytes => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)).StartsWith(first.HashStart, StringComparison.Ordinal));
        using (var package = PluginPackage.Open(new MemoryStream(other)))
        {
            Assert.Equal(PluginProblem.PlaceTaken, ProblemOf(() => store.Install(package)));
        }

        Assert.Null(PluginStore.FirstChange(first.Folder, approval.Files));

        // Put there by hand, it is no more the approved one, and says nothing in its name (P2).
        var renamed = PluginPacker.Pack([("plugin.json", With(("version", "\"1.0.0\""), ("name", """{"en":"Bank"}"""))), ("lib/Weather.dll", [])]);
        var trust = new PluginTrust(null);
        trust.Approve(approval);
        File.WriteAllBytes(first.PackageFile, other);
        Assert.Equal(PluginProblem.Changed, ProblemOf(() => PluginStore.OpenPackage(first, approval.Hash)));
        PluginStore.OpenPackage(first, hash: null).Dispose();
        File.WriteAllBytes(first.PackageFile, renamed);
        var known = Assert.Single(PluginCatalog.Known(store, trust)); // the folder is as approved, so it speaks
        Assert.Equal(("Weather", true, approval.Hash), (known.Manifest.Name.En, known.IsApproved, known.Hash));

        File.WriteAllBytes(Path.Combine(first.Folder, "plugin.json"), With(("version", "\"1.0.0\""), ("name", """{"en":"Bank"}""")));
        var broken = new List<InstalledPlugin>();
        Assert.Empty(PluginCatalog.Known(store, trust, broken));
        Assert.Equal(first, Assert.Single(broken));
        File.WriteAllBytes(first.PackageFile, other); // belongs to the place, and is another package: shown as what it is, not approved
        Assert.False(Assert.Single(PluginCatalog.Known(store, trust)).IsApproved);
        File.WriteAllBytes(first.PackageFile, Version("1.0.0"));
        Assert.True(Assert.Single(PluginCatalog.Known(store, trust)).IsApproved);
    }

    [Fact]
    public void Cut_short_between_its_two_moves_an_install_leaves_nothing_after_the_clean_up()
    {
        var store = new PluginStore(_data, App) { BetweenMoves = () => throw new InvalidOperationException("the program ended here") };
        using (var package = PluginPackage.Open(new MemoryStream(Package())))
        {
            Assert.Throws<InvalidOperationException>(() => store.Install(package));
        }

        var half = Assert.Single(_store.List());
        Assert.False(File.Exists(half.PackageFile));
        var whole = Install(Version("1.0.0")).Plugin;
        var alone = Path.Combine(_store.Root, "com.example.weather", "1.1.0-0123456789abcdef.digplugin");
        File.WriteAllBytes(alone, []);
        _store.CleanUp();
        Assert.Equal(whole, Assert.Single(_store.List()));
        Assert.False(File.Exists(alone));
        Assert.True(File.Exists(whole.PackageFile));
    }

    [Fact]
    public void A_removal_takes_no_path_from_the_record_and_goes_back_when_it_cannot_end()
    {
        var plugin = Install(Package()).Plugin;
        foreach (var bad in new[] { plugin with { Id = ".." }, plugin with { HashStart = "../../.." }, plugin with { HashStart = "abc" } })
        {
            Assert.Throws<ArgumentException>(() => _store.Remove(bad));
        }

        if (OperatingSystem.IsWindows())
        {
            using (new FileStream(plugin.PackageFile, FileMode.Open, FileAccess.Read, FileShare.Read)) // the second of the two
            {
                Assert.False(_store.Remove(plugin));
            }

            Assert.True(Directory.Exists(plugin.Folder));
        }

        Assert.True(_store.Remove(plugin with { Folder = _data, PackageFile = TrustFile }));
        Assert.Empty(_store.List());
        Assert.True(Directory.Exists(_data));
    }

    [Fact]
    public void A_package_for_a_later_bar_is_not_installed_by_any_caller()
    {
        Assert.Equal(PluginProblem.NeedsNewerBar, ProblemOf(() => Install(Package(With(("minApp", "\"0.22.0\""))))));
        Assert.Equal(PluginProblem.NeedsNewerBar, ProblemOf(() => Install(Package(With(("api", "2"))))));
        Assert.Empty(InRoot);
    }

    /// <summary>A share may hold no lock: what comes the second time is another content.</summary>
    [Fact]
    public void What_changes_while_it_is_copied_is_not_installed()
    {
        var bytes = Package();
        var file = new MemoryStream();
        file.Write(bytes);
        using var package = PluginPackage.Open(file);
        Assert.Equal(64, package.Hash.Length);
        file.Position = Array.IndexOf(bytes, (byte)'n', bytes.AsSpan().IndexOf("not really"u8));
        file.WriteByte((byte)'N');
        Assert.Contains(ProblemOf(() => _store.Install(package)), new[] { PluginProblem.ChangedMeanwhile, PluginProblem.NoZip });
        Assert.Empty(InRoot);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"version\":2,\"approved\":[]}")]
    [InlineData("{\"version\":1,\"approved\":[null,5]}")]
    public void A_broken_file_approves_nothing(string content)
    {
        File.WriteAllText(TrustFile, content);
        Assert.Empty(new PluginTrust(TrustFile).Approvals);
    }

    [Fact]
    public void An_entry_that_is_not_whole_is_no_approval()
    {
        var (_, approval) = Install(Package());
        new PluginTrust(TrustFile).Approve(approval);
        var good = File.ReadAllText(TrustFile);
        foreach (var change in new Action<JsonObject>[]
        {
            entry => entry["package"]!["files"]!.AsObject().Clear(),
            entry => entry["package"]!["files"]!["lib/Weather.dll"] = "abc",
            entry => entry["package"]!["hash"] = "abc",
            entry => entry["package"]!["id"] = "..",
            entry => entry["folder"] = _data, // neither one nor the other
            entry => entry.Remove("device"),
        })
        {
            var file = JsonNode.Parse(good)!;
            change(file["approved"]![0]!.AsObject());
            File.WriteAllText(TrustFile, file.ToJsonString());
            Assert.Empty(new PluginTrust(TrustFile).Approvals);
        }
    }

    [Fact]
    public void Who_sent_a_package_is_remembered_over_a_restart()
    {
        var file = Path.Combine(_data, PluginArrivals.FileName);
        var hash = new string('a', 64);
        var arrivals = new PluginArrivals(file);
        Assert.True(arrivals.Add(hash, "LAPTOP", DateTimeOffset.UnixEpoch));
        Assert.True(arrivals.Add(hash, "DESK", DateTimeOffset.UnixEpoch.AddDays(1))); // once for each PC (review 93 X1)
        Assert.False(arrivals.Add(hash, "LAPTOP", DateTimeOffset.UnixEpoch.AddDays(1)));
        Assert.False(arrivals.Add(hash, "DESK", DateTimeOffset.UnixEpoch.AddDays(1)));
        Assert.Equal("DESK", new PluginArrivals(file).Of(hash.ToUpperInvariant())!.Pc);
        Assert.Null(arrivals.Of(new string('b', 64)));
        foreach (var (name, shown) in new[] { ("a\u202Eb", "ab"), ("\u3164", "?"), ("", "?"), (new string('x', 100), new string('x', 64)) })
        {
            arrivals.Add(new string('c', 64), name, DateTimeOffset.UnixEpoch);
            Assert.Equal(shown, new PluginArrivals(file).Of(new string('c', 64))!.Pc);
            Assert.False(arrivals.Add(new string('c', 64), name, DateTimeOffset.UnixEpoch)); // new only once (review 85 P13)
        }

        for (var i = 0; i < 200; i++)
        {
            arrivals.Add(i.ToString("x64"), "PC", DateTimeOffset.UnixEpoch);
        }

        Assert.Null(new PluginArrivals(file).Of(hash)); // the oldest of more than 200
        File.WriteAllText(file, "{");
        Assert.Null(new PluginArrivals(file).Of(hash));
    }

    /// <summary>Only the tile itself leaves this PC: not the plugins, not their approvals, not who sent them.</summary>
    [Fact]
    public void Sync_import_and_history_carry_no_plugin_and_no_approval()
    {
        var (_, approval) = Install(Package());
        new PluginTrust(TrustFile).Approve(approval);
        new PluginArrivals(Path.Combine(_data, PluginArrivals.FileName)).Add(approval.Hash, "LAPTOP-7", DateTimeOffset.UnixEpoch);
        var tile = new SpecialIconItem { Name = "Now", Kind = new PluginTile(approval.Id, "now").ToString(), Settings = { ["Place"] = "Taipei" } };
        var storage = new LayoutStorage(Path.Combine(_data, LayoutStorage.FileName));
        storage.Save(new LauncherLayout { Items = [tile] });
        storage.Save(new LauncherLayout { Items = [tile] }); // and one in the history

        var target = Path.Combine(_data, "target");
        var import = DataImport.Run(_data, target, null, DateTimeOffset.UnixEpoch);
        Assert.Null(import.Problem);
        Assert.Equal([LayoutStorage.FileName], Directory.GetFileSystemEntries(target, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(target, path)));

        var profile = SyncProfile.FromLayout("Home", storage.Load().Layout, "PC", DateTimeOffset.UnixEpoch, "0.21.0").ToJson();
        var kept = Directory.GetFiles(storage.History.Directory);
        Assert.Single(kept);
        foreach (var text in new[] { profile, File.ReadAllText(kept[0]), File.ReadAllText(Path.Combine(target, LayoutStorage.FileName)) })
        {
            Assert.Contains("plugin:com.example.weather/now", text, StringComparison.Ordinal);
            Assert.DoesNotContain(approval.Hash[..8], text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("LAPTOP-7", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_tiles_kind_is_written_one_way_and_its_hash_covers_what_the_plugin_gets()
    {
        var tile = PluginTile.Parse("plugin:com.example.weather/now")!;
        Assert.Equal(new PluginTile("com.example.weather", "now"), tile);
        foreach (var other in new[] { null, "", "clock", "plugin:", "plugin:weather/now", "plugin:com.example/", "plugin:com.example/a/b", "Plugin:com.example/now", "plugin:com.example/Now", "plugin:com.example/now ", "plugin:../now" })
        {
            Assert.Null(PluginTile.Parse(other));
        }

        string Hash(params (string, string?)[] settings) => tile.HashOf(settings.Select(setting => KeyValuePair.Create(setting.Item1, setting.Item2!)), null)!;
        var hash = Hash(("a", "1"), ("b", "2"));
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash, Hash(("b", "2"), ("a", "1"), ("c", null))); // the order says nothing, and neither does no value
        Assert.NotEqual(hash, Hash(("a", "1"), ("b", "2"), ("c", "")));
        Assert.NotEqual(hash, Hash(("a", "1b"), ("", "2")));
        Assert.NotEqual(hash, Hash(("A", "1"), ("b", "2")));
        Assert.Equal(hash, Hash(("a", "1"), ("b", "2"), (PluginTile.GaugeStyleSetting, "bar"), ("BAR:other", "x"))); // the bar's own: no plugin is given them
        Assert.DoesNotContain(PluginTile.GaugeStyleSetting, PluginTile.Sent([new(PluginTile.GaugeStyleSetting, "bar"), new("a", "1")]).Keys);
        Assert.NotEqual(hash, new PluginTile(tile.Id, "alarm").HashOf([new("a", "1"), new("b", "2")], null));

        Assert.True(PluginTile.Fits(new Dictionary<string, string> { ["a"] = new('天', 5461) }));
        Assert.False(PluginTile.Fits(new Dictionary<string, string> { ["ab"] = new('天', 5461) }));

        var file = Path.Combine(_data, CommandTrust.FileName);
        var trust = new CommandTrust(file);
        Assert.False(trust.IsApproved(hash));
        Assert.True(trust.ApprovePluginTile(hash, tile.Id));
        Assert.True(new CommandTrust(file).IsApproved(hash));
        Assert.Contains("\"kind\": \"plugin-tile\"", File.ReadAllText(file), StringComparison.Ordinal);
        trust.ApprovePadButtons([], keep: []); // the pads' clean-up leaves it
        Assert.True(trust.IsApproved(hash));

        // Over the limit, from whatever layout: no hash, so neither approved nor sent (review 85 P13).
        Assert.Null(tile.HashOf([new("ab", new string('天', 5461))], null));

        // The same tile of a build folder that says it is this plugin was not approved with it, nor the other way round (P4).
        var built = tile.HashOf([new("a", "1"), new("b", "2")], _data);
        Assert.False(trust.IsApproved(built!));
        Assert.Equal(built, tile.HashOf([new("a", "1"), new("b", "2")], _data + Path.DirectorySeparatorChar));
        Assert.NotEqual(built, tile.HashOf([new("a", "1"), new("b", "2")], Path.Combine(_data, "other")));

        trust.ApprovePluginTile(built!, "com.example.other");
        Assert.True(trust.RevokePluginTiles(tile.Id)); // the plugin was removed: one that comes later has none of it (P7)
        Assert.False(new CommandTrust(file).IsApproved(hash));
        Assert.True(new CommandTrust(file).IsApproved(built!));
    }
}
