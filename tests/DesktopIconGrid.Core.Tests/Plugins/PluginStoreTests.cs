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
        _store = new PluginStore(_data);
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
        var (plugin, files) = _store.Install(opened);
        return (plugin, new PluginApproval(opened.Manifest.Id, opened.Manifest.Version.ToString(), opened.Hash, files));
    }

    private string[] InRoot => [.. Directory.GetFileSystemEntries(_store.Root).Select(Path.GetFileName).Order()!];

    [Fact]
    public void A_package_is_installed_to_its_own_place_with_itself_beside_it()
    {
        var bytes = Package();
        var (plugin, approval) = Install(bytes);
        Assert.Equal(Path.Combine(_data, "plugins", "com.example.weather", "1.2.0-" + approval.Hash[..8]), plugin.Folder);
        Assert.Equal(["lib/Weather.dll", "plugin.json"], approval.Files.Keys.Order());
        Assert.Null(PluginStore.FirstChange(plugin.Folder, approval.Files));
        Assert.Equal(bytes, File.ReadAllBytes(plugin.PackageFile));
        Assert.Equal(["com.example.weather"], InRoot); // nothing temporary left
        Assert.Equal(plugin, Assert.Single(_store.List()));
        using (var again = PluginStore.OpenPackage(plugin))
        {
            Assert.Equal(approval.Hash, again.Hash);
        }

        Assert.Equal(plugin, Install(bytes).Plugin); // twice is once
        File.WriteAllText(Path.Combine(plugin.Folder, "lib", "Weather.dll"), "changed");
        Install(bytes); // and mends what someone changed
        Assert.Null(PluginStore.FirstChange(plugin.Folder, approval.Files));
        Assert.Equal(["com.example.weather"], InRoot);

        File.WriteAllBytes(plugin.PackageFile, Version("1.2.0"));
        Assert.Equal(PluginProblem.Changed, ProblemOf(() => PluginStore.OpenPackage(plugin)));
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
    public void An_approval_is_this_pcs_alone_and_is_kept()
    {
        var (_, approval) = Install(Package());
        var trust = new PluginTrust(TrustFile);
        Assert.Null(trust.ApprovalOf(approval.Hash));
        var changes = 0;
        trust.Changed += (_, _) => changes++;
        Assert.True(trust.Approve(approval));
        Assert.True(trust.ApproveFolder(Path.Combine(_data, "build") + Path.DirectorySeparatorChar));
        Assert.Equal(2, changes);

        var again = new PluginTrust(TrustFile);
        Assert.Equal(approval.Files, again.ApprovalOf(approval.Hash.ToUpperInvariant())!.Files);
        Assert.True(again.IsFolderApproved(Path.Combine(_data, "build")));
        Assert.False(again.IsFolderApproved(Path.Combine(_data, "build", "sub")));
        Assert.Throws<ArgumentException>(() => again.ApproveFolder("build"));

        ThisDevice.Id = "pc-b"; // the data folder on a stick
        Assert.Null(again.ApprovalOf(approval.Hash));
        Assert.Empty(again.Approvals);
        Assert.False(again.IsFolderApproved(Path.Combine(_data, "build")));
        again.Approve(approval);
        Assert.True(again.RemovePlugin(approval.Id)); // its files go for both
        ThisDevice.Id = "pc-a";
        Assert.Null(new PluginTrust(TrustFile).ApprovalOf(approval.Hash));
        Assert.True(again.RemoveFolder(Path.Combine(_data, "build")));
        Assert.False(new PluginTrust(TrustFile).IsFolderApproved(Path.Combine(_data, "build")));
    }

    [Fact]
    public void Without_this_pcs_own_key_an_approval_ends_with_the_program()
    {
        var (_, approval) = Install(Package());
        new PluginTrust(TrustFile).Approve(approval);
        ThisDevice.IsOfThisMachine = false;
        var trust = new PluginTrust(TrustFile);
        Assert.Null(trust.ApprovalOf(approval.Hash)); // the file may be another PC's
        Assert.False(trust.Approve(approval));
        Assert.False(trust.ApproveFolder(_data));
        Assert.NotNull(trust.ApprovalOf(approval.Hash));
        Assert.True(trust.IsFolderApproved(_data));
        Assert.Null(new PluginTrust(TrustFile).ApprovalOf(approval.Hash));
        trust.RemovePlugin(approval.Id);
        Assert.Null(trust.ApprovalOf(approval.Hash));
    }

    [Fact]
    public void The_oldest_of_more_than_64_go()
    {
        var now = DateTimeOffset.UnixEpoch;
        var trust = new PluginTrust(TrustFile, () => now = now.AddMinutes(1));
        PluginApproval Of(int i) => new("a.b", "1.0.0", i.ToString("x64"), new Dictionary<string, string> { ["plugin.json"] = new('0', 64) });
        for (var i = 0; i < 65; i++)
        {
            trust.Approve(Of(i));
        }

        trust = new PluginTrust(TrustFile);
        Assert.Equal(64, trust.Approvals.Count);
        Assert.Null(trust.ApprovalOf(Of(0).Hash));
        Assert.NotNull(trust.ApprovalOf(Of(64).Hash));
        Assert.True(trust.RemovePackage(Of(64).Hash));
        Assert.Equal(63, trust.Approvals.Count);
        Assert.Throws<ArgumentException>(() => trust.Approve(Of(1) with { Files = new Dictionary<string, string> { ["../a"] = new('0', 64) } }));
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
        Assert.False(arrivals.Add(hash, "DESK", DateTimeOffset.UnixEpoch.AddDays(1))); // no second notice
        Assert.Equal("DESK", new PluginArrivals(file).Of(hash.ToUpperInvariant())!.Pc);
        Assert.Null(arrivals.Of(new string('b', 64)));
        Assert.True(arrivals.Add(new string('c', 64), "a\u202Eb", DateTimeOffset.UnixEpoch));
        Assert.Null(arrivals.Of(new string('c', 64)));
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

        string Hash(params (string, string?)[] settings) => tile.HashOf(settings.Select(setting => KeyValuePair.Create(setting.Item1, setting.Item2!)));
        var hash = Hash(("a", "1"), ("b", "2"));
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash, Hash(("b", "2"), ("a", "1"), ("c", null))); // the order says nothing, and neither does no value
        Assert.NotEqual(hash, Hash(("a", "1"), ("b", "2"), ("c", "")));
        Assert.NotEqual(hash, Hash(("a", "1b"), ("", "2")));
        Assert.NotEqual(hash, Hash(("A", "1"), ("b", "2")));
        Assert.NotEqual(hash, new PluginTile(tile.Id, "alarm").HashOf([new("a", "1"), new("b", "2")]));

        Assert.True(PluginTile.Fits(new Dictionary<string, string> { ["a"] = new('天', 5461) }));
        Assert.False(PluginTile.Fits(new Dictionary<string, string> { ["ab"] = new('天', 5461) }));

        var file = Path.Combine(_data, CommandTrust.FileName);
        var trust = new CommandTrust(file);
        Assert.False(trust.IsApproved(hash));
        Assert.True(trust.ApprovePluginTile(hash));
        Assert.True(new CommandTrust(file).IsApproved(hash));
        Assert.Contains("\"kind\": \"plugin-tile\"", File.ReadAllText(file), StringComparison.Ordinal);
        trust.ApprovePadButtons([], keep: []); // the pads' clean-up leaves it
        Assert.True(trust.IsApproved(hash));
    }
}
