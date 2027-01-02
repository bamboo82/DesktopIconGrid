using System.IO;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Tests.Plugins.Hosting;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

using static PluginsWindowTests;

/// <summary>Plugins between PCs (0.21.0 plan 56, review 92 B): two bars with one sync folder, searched folders, and what other PCs sent.</summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class PluginExchangeWindowTests(WpfThread wpf) : IDisposable
{
    private const string SampleId = "com.example.clock-words";
    private const string Words = "plugin:com.example.clock-words/words";

    private readonly string _sync = Directory.CreateTempSubdirectory("dig-plugin-sync-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_sync, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the machine is thrown away
        }
    }

    private string Shared => Path.Combine(_sync, SharedPlugins.FolderName);

    private string[] SharedFiles => Directory.Exists(Shared) ? Directory.GetFiles(Shared) : [];

    private void Share(PluginWorld world) => wpf.Invoke(() => world.Exchange!.IsSharing = true);

    [Fact]
    public void Installed_on_one_PC_offered_and_approved_on_the_other_updated_and_deleted_from_the_place()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var a = new PluginWorld(wpf);
        using var b = new PluginWorld(wpf);
        a.UseExchange(_sync);
        b.UseExchange(_sync);
        var tile = b.Add(new SpecialIconItem { Name = "Time in words", Kind = Words }); // as the synced layout brings it
        a.Begin();
        b.Begin();
        var onA = new Shown(wpf, a);
        var file = Pack(a, BuiltPlugins.Sample, "one");
        onA.Do(view => view.OpenFilesAsync([file]));
        Assert.Empty(SharedFiles); // off until somebody wants it
        Share(a);
        a.Until(() => SharedFiles.Length == 1, "it is not in the sync place");
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(SharedFiles[0]));

        // The other PC: the tile says so, and the window has it in both places. Nothing is here by itself.
        var onB = new Shown(wpf, b);
        b.ExpectPuzzle(tile, isGrey: true, PluginMark.None, string.Format(Strings.Plugin_NotHere, SampleId));
        onB.Until(view => view.Data is { Id: SampleId, Step: PluginStep.None } data && data.Group == Strings.Plugins_Missing && data.Hint == Strings.Plugins_MissingNowhere && !view.CanRemove, "the tile's plugin is not missed");
        wpf.Invoke(() => onB.View.IsSharing = true);
        b.ExpectPuzzle(tile, isGrey: true, PluginMark.None, string.Format(Strings.Plugin_NotHereOffered, SampleId));
        onB.Until(view => view.Rows.Any(row => row.Data is { Shared: not null, Step: PluginStep.Install } data && data.State == Strings.Plugins_FromSync && data.Group == Strings.Plugins_Available), "it is not offered");
        onB.Until(view => view.Rows.Any(row => row.Group == Strings.Plugins_Folders && row.Data.State == string.Format(Strings.Plugins_FolderFound, 1)), "the place has no line");
        Assert.Empty(b.Notices); // it was there before
        Assert.Empty(b.Hosts.Store.List());
        Assert.Empty(b.Hosts.Trust.Approvals);

        wpf.Invoke(() => onB.View.Select(SampleId));
        onB.Until(view => view.Data is { Step: PluginStep.Install, HasHint: true }, "the missing one has no button");
        onB.Do(view => view.StepAsync());
        var asked = Assert.Single(onB.Asked);
        Assert.Equal((HashOf(file), SharedFiles[0], Strings.Plugins_FromSyncNote), (asked.Hash, asked.From, asked.Note));
        b.UntilFace(tile);
        onB.Until(view => view.Data is { IsInstalled: true, Id: SampleId, Shared: not null } && view.CanDeleteShared && view.Rows.All(row => row.Group is var group && group != Strings.Plugins_Missing && group != Strings.Plugins_Available), "it is not installed alone");

        // A newer one: told of once, offered at the installed one, never by itself.
        onA.Do(view => view.OpenFilesAsync([Pack(a, BuiltPlugins.Sample, "two", "2.0.0")]));
        a.Until(() => SharedFiles.Length == 2, "the update is not in the sync place");
        Do(b, () => b.Exchange!.LookAsync(withFolders: false));
        var notice = Assert.Single(b.Notices);
        Assert.Equal((Strings.Plugins_SharedTitle, NoticeTarget.Plugins), (notice.Title, notice.Target));
        Assert.Contains("2.0.0", notice.Message, StringComparison.Ordinal);
        Do(b, () => b.Exchange!.LookAsync(withFolders: false));
        Assert.Single(b.Notices);
        onB.Until(view => view.Data is { IsInstalled: true, Version: "1.0.0", Update: not null, Badge: { } badge } && badge == Strings.Plugins_BadgeUpdate, "the installed one does not say that there is a newer one");
        wpf.Invoke(() => onB.View.SelectFile(notice.Path!));
        onB.Until(view => view.Data is { IsInstalled: false, Version: "2.0.0", Step: PluginStep.Update }, "the notice does not lead to it");
        wpf.Invoke(() => onB.View.Select(SampleId));
        onB.Do(view => view.UpdateAsync());
        Assert.Equal("1.0.0", onB.Asked[^1].Before?.ToString());
        onB.Until(view => view.Data is { IsInstalled: true, Version: "2.0.0", Update: null }, "it is not updated");

        // Deleted there: it stays installed on both, and neither puts it back.
        onB.ConfirmAnswer = false;
        onB.Do(view => view.DeleteSharedAsync());
        Assert.Equal(2, SharedFiles.Length);
        onB.ConfirmAnswer = true;
        onB.Do(view => view.DeleteSharedAsync());
        Assert.Contains("-1.0.0-", Assert.Single(SharedFiles), StringComparison.Ordinal);
        Do(b, b.Exchange!.ShareAsync);
        Do(a, a.Exchange!.ShareAsync);
        Assert.Single(SharedFiles);
        Assert.Equal("2.0.0", Assert.Single(b.Hosts.Store.List()).Version.ToString());

        // Nor with the tick taken away and set again (review 93 X6).
        foreach (var world in new[] { a, b })
        {
            wpf.Invoke(() => world.Exchange!.IsSharing = false);
            Share(world);
            Do(world, world.Exchange!.ShareAsync);
        }

        Assert.Single(SharedFiles);
        Assert.Equal(string.Format(Strings.Plugins_SharedUsed, PluginsViewModel.SizeText(new FileInfo(SharedFiles[0]).Length), 500), onB.View.SharedUsed);

        // The one left is older, and its own button takes it away for all.
        onB.Do(view => view.SearchAsync());
        onB.Until(view => view.Rows.Any(row => row.Data is { Step: PluginStep.InstallOlder, Badge: null }), "the older one is not listed");
        wpf.Invoke(() => onB.View.Selected = onB.View.Rows.Single(row => row.Data.Step == PluginStep.InstallOlder));
        Assert.Equal(Strings.Plugins_DeleteShared, onB.View.RemoveText);
        b.Sync.SharedPluginsSeen!.Remove(HashOf(file)[..16]);
        b.SaveSync = () => throw new IOException("the disk is full");
        onB.Do(view => view.RemoveAsync());
        Assert.Empty(SharedFiles);
        Assert.Equal((Strings.Plugins_SharedDeletedUnsaved, true), (onB.View.Status, onB.View.IsFailure)); // it is gone, and only the note of it is not kept (X7)
        Assert.Contains(HashOf(file)[..16], b.Sync.SharedPluginsSeen!);
    }

    [Fact]
    public void One_that_changed_since_it_was_listed_or_lies_about_itself_is_refused_and_a_place_that_is_away_says_so()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new PluginWorld(wpf);
        world.UseExchange(_sync);
        world.Begin();
        var good = Pack(world, BuiltPlugins.Sample, "good");
        var other = Pack(world, BuiltPlugins.Sample, "other", null, ("lib/extra.txt", "another content, the same id and version"));
        Directory.CreateDirectory(Shared);
        var name = $"Clock-1.0.0-{HashOf(good)[..16]}{PluginPackage.Extension}";
        File.Copy(good, Path.Combine(Shared, name));
        Share(world);
        var window = new Shown(wpf, world);
        window.Until(view => view.Data is { Step: PluginStep.Install, Shared: not null }, "it is not listed");

        File.Copy(other, Path.Combine(Shared, name), overwrite: true); // the list does not know yet
        window.Do(view => view.StepAsync());
        Assert.Empty(window.Asked);
        Assert.True(window.View.IsFailure);
        Assert.Contains(Strings.Plugins_ProblemBroken, window.View.Status, StringComparison.Ordinal);
        Assert.Empty(world.Hosts.Store.List());
        Assert.Empty(world.Hosts.Trust.Approvals);

        // Looked at anew, its list still cannot tell: only the whole file can, and it is read whole before anybody is asked.
        window.Do(view => view.SearchAsync());
        window.Until(view => view.Data is { Shared: not null }, "it is not listed");
        window.Do(view => view.StepAsync());
        Assert.Empty(window.Asked);

        // And once read, it is red, with no button but the one that takes it away (review 93 X4).
        window.Until(view => view.Data is { Step: PluginStep.None, HasProblem: true, Shared: not null } && view.CanRemove, "the lie is not shown");

        // The PC that has the real one puts it in its place.
        using (var real = new PluginWorld(wpf))
        {
            real.UseExchange(_sync);
            real.Begin();
            new Shown(wpf, real).Do(view => view.OpenFilesAsync([good]));
            Share(real);
            string? Real() => SharedFiles.FirstOrDefault(one => one.EndsWith(PluginPackage.Extension, StringComparison.Ordinal) && File.ReadAllBytes(one).AsSpan().SequenceEqual(File.ReadAllBytes(good)));
            real.Until(() => Real() is not null, "the real one is kept away by a name");
            File.Delete(Real()!); // what follows is about the other
        }

        // What is no package has its reason, no button, and can be taken away.
        File.WriteAllText(Path.Combine(Shared, name), "no zip");
        window.Do(view => view.SearchAsync());
        window.Until(view => view.Data is { Step: PluginStep.None, HasProblem: true, Shared: not null } && view.CanRemove, "it is not refused");

        var away = _sync + "-away";
        Directory.Move(_sync, away);
        try
        {
            window.Do(view => view.SearchAsync());
            Assert.Contains(window.View.Rows, row => row.Group == Strings.Plugins_Folders && row.Data.State == Strings.Plugins_FolderNotReadable);
            Assert.Equal(Strings.Plugins_ShareFailed, window.View.SharingProblem);
        }
        finally
        {
            Directory.Move(away, _sync);
        }

        window.Do(view => view.SearchAsync());
        Assert.Null(window.View.SharingProblem);
    }

    [Fact]
    public void Folders_the_user_names_are_searched_and_nothing_in_them_is_changed()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new PluginWorld(wpf);
        world.UseExchange(syncFolder: null);
        world.Begin();
        var window = new Shown(wpf, world);
        Assert.Equal((false, Strings.Plugins_ShareNoPlace), (window.View.CanShare, window.View.ShareTip));
        var folder = Directory.CreateDirectory(Path.Combine(world.Beside, "plugins")).FullName;
        var file = Path.Combine(folder, "mine.digplugin");
        File.Copy(Pack(world, BuiltPlugins.Sample, "one"), file);
        window.Do(view => view.SearchFolderAsync(folder));
        window.Do(view => view.SearchFolderAsync(folder + "-gone"));
        Assert.Equal([folder, folder + "-gone"], world.Bar.ViewModel.Local.PluginFolders);
        Assert.Equal(
            [string.Format(Strings.Plugins_FolderFound, 1), Strings.Plugins_FolderNotReadable],
            window.View.Rows.Where(row => row.Group == Strings.Plugins_Folders).Select(row => row.Data.State));

        wpf.Invoke(() => window.View.SelectFile(file));
        window.Until(view => view.Data is { Step: PluginStep.Install } data && data.State == file && !view.CanRemove, "the file is not offered");

        // It grew since it was listed: no more of it is copied than a package may have, and nothing stays (review 93 X2).
        string[] Temporary() => Directory.GetDirectories(Path.GetTempPath(), "dig-plugin-*").Where(one => !one.Contains("dig-plugin-sync-", StringComparison.Ordinal)).ToArray();
        var (small, left) = (File.ReadAllBytes(file), Temporary());
        using (var grown = File.OpenWrite(file))
        {
            grown.SetLength(PluginPackage.MaxBytes + 5);
        }

        window.Do(view => view.StepAsync());
        Assert.Empty(window.Asked);
        Assert.Contains(Strings.Plugins_ProblemTooLarge, window.View.Status, StringComparison.Ordinal);
        Assert.Equal(left, Temporary());
        File.WriteAllBytes(file, small);
        window.Do(view => view.SearchAsync());
        wpf.Invoke(() => window.View.SelectFile(file));
        window.Until(view => view.Data is { Step: PluginStep.Install } data && data.State == file, "the file is not offered");
        window.Do(view => view.StepAsync());
        Assert.Equal((file, string.Format(Strings.Plugins_FromFolderNote, folder)), (window.Asked[0].From, window.Asked[0].Note));
        Assert.True(File.Exists(file));

        // The same file under a name that says nothing is the installed one, and is not listed.
        window.Do(view => view.SearchAsync());
        window.Until(view => view.Rows.Any(row => row.Data.IsInstalled) && view.Rows.All(row => row.Group != Strings.Plugins_Available), "the installed one is offered again");

        wpf.Invoke(() => window.View.Selected = window.View.Rows.Single(row => row.Data.SearchedFolder == folder));
        Assert.Equal((Strings.Plugins_RemoveFolder, true, false), (window.View.RemoveText, window.View.CanRemove, window.View.HasStep));
        window.Do(view => view.RemoveAsync());
        Assert.Equal([folder + "-gone"], world.Bar.ViewModel.Local.PluginFolders);
        Assert.True(File.Exists(file));

        world.Change(local => local.PluginFolders = [.. Enumerable.Range(0, PluginScan.MaxFolders).Select(i => Path.Combine(folder, $"{i}"))]);
        window.Do(view => view.SearchFolderAsync(folder));
        Assert.True(window.View.IsFailure);
        Assert.Equal(PluginScan.MaxFolders, world.Bar.ViewModel.Local.PluginFolders!.Count);
    }

    [Fact]
    public void One_that_another_PC_sent_waits_is_told_of_and_is_installed_or_deleted()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new PluginWorld(wpf);
        var exchange = world.UseExchange(syncFolder: null);
        exchange.Inbox.NameOfPc = _ => "Study";
        world.Begin();
        var window = new Shown(wpf, world);
        Directory.CreateDirectory(exchange.Inbox.Folder);
        var packed = new Dictionary<string, string>();
        void Arrive(string name, string? version = null)
        {
            var part = Path.Combine(exchange.Inbox.Folder, name + ".part");
            File.Copy(packed.TryGetValue(name, out var made) ? made : packed[name] = Pack(world, BuiltPlugins.Sample, name, version), part);
            Assert.Null(exchange.Inbox.Take(part, new string('a', 32)));
        }

        Arrive("one");
        window.Until(view => view.Rows.Any(row => row.Data is { Received: not null } data && data.State == string.Format(Strings.Plugins_FromPc, "Study")), "it is not listed");
        Arrive("one"); // again
        wpf.Settle();
        var notice = Assert.Single(world.Notices);
        Assert.Equal((string.Format(Strings.Plugins_ArrivedTitle, "Study"), NoticeTarget.Plugins), (notice.Title, notice.Target));
        wpf.Invoke(() => window.View.SelectFile(notice.Path!));
        window.Until(view => view.Data is { Step: PluginStep.Install, Received: not null } && view.RemoveText == Strings.Plugins_RemoveReceived, "the notice does not lead to it");
        window.Do(view => view.StepAsync());
        Assert.Equal(string.Format(Strings.Plugins_FromPcNote, "Study"), window.Asked[0].Note);
        window.Until(view => view.Data is { IsInstalled: true, Id: SampleId }, "it is not installed");
        Assert.Empty(Directory.GetFiles(exchange.Inbox.Folder)); // it need not wait any more

        Arrive("two", "2.0.0");
        window.Until(view => view.Data is { IsInstalled: true, Update: not null }, "the update is not offered");
        void Choose() => wpf.Invoke(() => window.View.Selected = window.View.Rows.Single(row => row.Data.Received is not null));
        Choose();

        // Changed while it waits: refused, and its row is red at once (review 94 Y3).
        File.Copy(Pack(world, BuiltPlugins.Sample, "changed", "2.0.0", ("lib/extra.txt", "another content")), Assert.Single(Directory.GetFiles(exchange.Inbox.Folder)), overwrite: true);
        var asked = window.Asked.Count;
        window.Do(view => view.StepAsync());
        Assert.Equal(asked, window.Asked.Count);
        Assert.Contains(Strings.Plugins_ProblemBroken, window.View.Status, StringComparison.Ordinal);
        window.Until(view => view.Data is { Step: PluginStep.None, HasProblem: true, Received: not null } && view.CanRemove, "the changed one is not refused in the list");
        var confirmed = window.Confirmed;
        window.Do(view => view.RemoveAsync());
        Assert.Equal(confirmed, window.Confirmed); // it is no plugin: nobody is asked
        Assert.Empty(Directory.GetFiles(exchange.Inbox.Folder));

        Arrive("two");
        window.Until(view => view.Rows.Any(row => row.Data is { Received: not null, Step: PluginStep.Update }), "it is not listed again");
        Choose();
        window.ConfirmAnswer = false;
        window.Do(view => view.RemoveAsync());
        Assert.Single(Directory.GetFiles(exchange.Inbox.Folder));
        window.ConfirmAnswer = true;
        window.Do(view => view.RemoveAsync());
        Assert.Empty(Directory.GetFiles(exchange.Inbox.Folder));
        Assert.DoesNotContain(window.View.Rows, row => row.Data.Received is not null);
    }

    [Fact]
    public void As_administrator_the_places_are_listed_and_nothing_is_installed()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new PluginWorld(wpf, isAdministrator: true);
        world.UseExchange(_sync);
        Directory.CreateDirectory(Shared);
        var file = Pack(world, BuiltPlugins.Sample, "one");
        File.Copy(file, Path.Combine(Shared, $"Clock-1.0.0-{HashOf(file)[..16]}{PluginPackage.Extension}"));
        world.Begin();
        Share(world);
        var window = new Shown(wpf, world);
        window.Until(view => view.Data is { Step: PluginStep.Install, Shared: not null } && !view.CanInstall, "it is not listed");
        window.Do(view => view.StepAsync());
        window.Do(view => view.UpdateAsync());
        Assert.Empty(window.Asked);
        Assert.Empty(world.Hosts.Store.List());
    }

    [Fact]
    public void A_plugin_goes_to_the_PCs_that_are_connected_and_the_menu_says_which_cannot_take_it()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var peers = new Peers();
        using var world = new PluginWorld(wpf);
        world.UseExchange(syncFolder: null, peers);
        var approval = world.Install(BuiltPlugins.Sample, isApproved: true);
        const string Mark = "MARK-THAT-MUST-NOT-LEAVE";
        foreach (var file in new[] { Path.Combine("plugin-data", SampleId, "notes.txt"), Path.Combine("plugins", SampleId, "beside.txt"), PluginSecrets.FileName })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(world.Folder, file))!);
            File.WriteAllText(Path.Combine(world.Folder, file), Mark);
        }

        world.Begin();
        PluginsWindow? window = null;
        try
        {
            wpf.Invoke(() =>
            {
                window = new PluginsWindow(world.Desk);
                window.Show();
            });
            world.Until(() => window!.ViewModel is { CanSend: true, IsIdle: true }, "it cannot be sent");
            System.Windows.Controls.MenuItem[] Menu() => [.. window!.SendMenu().Items.Cast<System.Windows.Controls.MenuItem>()];
            wpf.Invoke(() =>
            {
                var none = Assert.Single(Menu());
                Assert.Equal((Strings.Plugins_SendNobody, false), (none.Header, none.IsEnabled));
                peers.List.AddRange([new PluginPeer("1", "Laptop", Takes: true), new PluginPeer("2", "Attic", Takes: false)]);
                Assert.Equal([("Laptop", true), (string.Format(Strings.Plugins_SendTooOld, "Attic"), false)], Menu().Select(item => (((System.Windows.Controls.TextBlock)item.Header).Text, item.IsEnabled)));
                Menu()[0].RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            });
            world.Until(() => window!.ViewModel.Status == string.Format(Strings.Plugins_Sent, window.ViewModel.Data!.Name, "Laptop"), "it does not say that it went");
            Assert.Equal([("1", approval.Hash)], peers.Sent);
            var gone = System.Text.Encoding.UTF8.GetString(peers.Bytes[0]); // what the desk chose to send (review 93 X9)
            Assert.Equal(approval.Hash, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(peers.Bytes[0])));
            Assert.DoesNotContain(Mark, gone, StringComparison.Ordinal);
            Assert.DoesNotContain(approval.Hash, gone, StringComparison.Ordinal);
            Assert.EndsWith($"-1.0.0-{approval.Hash[..16]}{PluginPackage.Extension}", peers.Names[0], StringComparison.Ordinal);

            peers.Problem = Strings.Plugins_PeerFull;
            wpf.Invoke(() => _ = window!.ViewModel.SendAsync(peers.List[0]));
            world.Until(() => window!.ViewModel is { IsFailure: true } view && view.Status.Contains(Strings.Plugins_PeerFull, StringComparison.Ordinal), "the refusal is not told");

            // A fault in what a click begins is said in the window, and ends nothing (X3).
            peers.Fault = new InvalidOperationException("nobody thought of this");
            wpf.Invoke(() => ((System.Windows.Controls.MenuItem)window!.SendMenu().Items[0]!).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent)));
            world.Until(() => window!.ViewModel is { IsFailure: true } view && view.Status.Contains("nobody thought of this", StringComparison.Ordinal), "the fault is not told");
            peers.Fault = null;
            var before = peers.Sent.Count;

            // What is kept is not the approved one any more: nothing goes.
            File.Copy(Pack(world, BuiltPlugins.Sample, "other", "3.0.0"), Assert.Single(world.Hosts.Store.List()).PackageFile, overwrite: true);
            wpf.Invoke(() => _ = window!.ViewModel.SendAsync(peers.List[0]));
            world.Until(() => window!.ViewModel.Status.Contains(Strings.Plugins_ProblemKeptChanged, StringComparison.Ordinal), "a changed one is sent");
            Assert.Equal(before, peers.Sent.Count);
        }
        finally
        {
            wpf.Invoke(() => window?.Close());
        }
    }

    /// <summary>The states that only other PCs bring, as pictures too.</summary>
    [Theory]
    [InlineData("zh-Hant", 1.0, true)]
    [InlineData("en-US", 1.0, false)]
    [InlineData("zh-Hans", 1.5, true)]
    public void The_window_with_an_update_a_missing_plugin_and_one_sent_here(string language, double scale, bool isFluent)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var before = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture;
        var ofThread = before;
        var wasFluent = DialogTheme.UseFluent;
        using var world = new PluginWorld(wpf);
        var exchange = world.UseExchange(_sync, new Peers());
        exchange.Inbox.NameOfPc = _ => "Study";
        world.Install(BuiltPlugins.Sample, isApproved: true);
        world.Add(new SpecialIconItem { Name = "Wanted", Kind = "plugin:com.example.test/shows" });
        world.Change(local => local.PluginFolders = [Path.Combine(world.Beside, "gone")]);
        Directory.CreateDirectory(Shared);
        var update = Pack(world, BuiltPlugins.Sample, "two", "2.0.0");
        File.Copy(update, Path.Combine(Shared, $"Clock-2.0.0-{HashOf(update)[..16]}{PluginPackage.Extension}"));
        Directory.CreateDirectory(exchange.Inbox.Folder);
        File.Copy(Pack(world, BuiltPlugins.Test, "test"), Path.Combine(exchange.Inbox.Folder, "x.part"));
        world.Begin();
        PluginsWindow? window = null;
        PluginApprovalWindow? approval = null;
        try
        {
            wpf.Invoke(() =>
            {
                ofThread = Thread.CurrentThread.CurrentUICulture;
                Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = new System.Globalization.CultureInfo(language);
                UiFonts.Configure(null, null, scale);
                DialogTheme.Configure(isFluent);
                exchange.Inbox.Take(Path.Combine(exchange.Inbox.Folder, "x.part"), new string('a', 32));
                exchange.IsSharing = true;
                window = new PluginsWindow(world.Desk);
                window.Show();
            });
            foreach (var (name, isIt) in new (string, Func<PluginRowData, bool>)[]
            {
                ("update", data => data.Update is not null),
                ("missing", data => data.Group == Strings.Plugins_Missing && data.Step == PluginStep.Install),
                ("received", data => data.Received is not null),
                ("shared", data => data is { IsInstalled: false, Shared: not null }),
                ("folder", data => data.SearchedFolder is not null && data.State == Strings.Plugins_FolderNotReadable),
            })
            {
                world.Until(() => window!.ViewModel.Rows.FirstOrDefault(row => isIt(row.Data)) is { } row && (window.ViewModel.Selected = row) == row, $"no {name}");
                wpf.Settle();
                wpf.Invoke(() =>
                {
                    window!.UpdateLayout();
                    Assert.Equal(window.ViewModel.HasSharedUsed, window.SharedUsedText.IsVisible);
                    var path = name == "folder" ? PluginWorld.Descendants(window).OfType<System.Windows.Controls.TextBlock>().Single(text => PathText.GetPath(text) is { Length: > 0 }) : null; // in view then
                    if (path is not null)
                    {
                        Assert.True(path is { IsVisible: true, ToolTip: string } && path.Text.EndsWith(Path.DirectorySeparatorChar + "gone", StringComparison.Ordinal), path.Text); // cut in its middle
                    }

                    if (window.RemoveButton.IsVisible)
                    {
                        // At the right end, whatever is chosen.
                        var row = (System.Windows.FrameworkElement)System.Windows.Media.VisualTreeHelper.GetParent(window.RemoveButton);
                        Assert.Equal(row.ActualWidth, window.RemoveButton.TranslatePoint(new System.Windows.Point(window.RemoveButton.ActualWidth, 0), row).X, 0.6);
                    }

                    Picture(window, $"Exchange-{name}-{language}-{scale * 100:0}{(isFluent ? "-fluent" : string.Empty)}");
                    ButtonsAreWhole(window);
                });
            }

            wpf.Invoke(() =>
            {
                var manifest = PluginManifest.Parse(File.ReadAllBytes(Path.Combine(BuiltPlugins.Sample, "plugin.json")));
                approval = new PluginApprovalWindow(new PluginToApprove(manifest, update, HashOf(update), [new PluginFileLine("lib/a.dll", 1000, PluginFileChange.New)], null) { Note = string.Format(Strings.Plugins_FromPcNote, "Study") });
                approval.Show();
                approval.UpdateLayout();
                Assert.True(approval.SourceNote.IsVisible);
                Picture(approval, $"Exchange-approval-{language}-{scale * 100:0}{(isFluent ? "-fluent" : string.Empty)}");
            });
        }
        finally
        {
            wpf.Invoke(() =>
            {
                approval?.Close();
                window?.Close();
                UiFonts.Configure(null);
                DialogTheme.Configure(wasFluent);
                Thread.CurrentThread.CurrentUICulture = ofThread!;
                System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = before;
            });
        }
    }

    private void Do(PluginWorld world, Func<Task> what)
    {
        Task? task = null;
        wpf.Invoke(() => task = what());
        world.Until(() => task!.IsCompleted, "it does not end");
        task!.GetAwaiter().GetResult();
        wpf.Settle();
    }

    private sealed class Peers : IPluginPeers
    {
        public List<PluginPeer> List { get; } = [];

        public List<(string Id, string Hash)> Sent { get; } = [];

        public List<string> Names { get; } = [];

        public List<byte[]> Bytes { get; } = [];

        public string? Problem { get; set; }

        public Exception? Fault { get; set; }

        public IReadOnlyList<PluginPeer> Now() => List;

        public Task<string?> SendAsync(PluginPeer peer, string package, string fileName)
        {
            using (var opened = PluginPackage.Open(package)) // beside the one the desk holds
            {
                Sent.Add((peer.Id, opened.Hash));
            }

            Names.Add(fileName);
            using (var file = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var all = new byte[file.Length];
                file.ReadExactly(all);
                Bytes.Add(all);
            }

            return Fault is not null ? Task.FromException<string?>(Fault) : Task.FromResult(Problem);
        }
    }
}
