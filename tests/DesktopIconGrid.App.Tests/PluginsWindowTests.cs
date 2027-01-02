using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DesktopIconGrid.Core;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Plugins.Hosting;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Core.Tests.Plugins.Hosting;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>The window 插件, its approval and the menus (0.21.0 plan 56, review 91 B), with the real host and the sample.</summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class PluginsWindowTests(WpfThread wpf)
{
    private const string SampleId = "com.example.clock-words";
    private const string TestId = "com.example.test";
    private const string Words = "plugin:com.example.clock-words/words";

    [Fact]
    public void A_plugin_is_installed_approved_added_updated_turned_off_and_removed()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new PluginWorld(wpf);
        world.Begin();
        var window = new Shown(wpf, world);
        var file = Pack(world, BuiltPlugins.Sample, "one");
        var hash = HashOf(file);

        window.Do(view => view.OpenFilesAsync([file]));
        var asked = Assert.Single(window.Asked);
        Assert.Equal((hash, null, file), (asked.Hash, asked.Before, asked.From));
        Assert.Contains(asked.Files, line => line.Path == "lib/ClockWords.dll" && line.Size > 0 && line.Change == PluginFileChange.None);
        Assert.NotNull(world.Hosts.Trust.ApprovalOf(hash));
        window.Until(view => view.Data is { Id: SampleId, IsInstalled: true, Known: not null } data && data.State == Strings.Plugins_StateNoTiles, "it is not listed");
        window.Until(view => view.Data!.Kinds.Count == 2 && view.Data.Kinds.All(kind => kind.CanAdd), "its kinds cannot be added");

        wpf.Invoke(() => window.View.AddTile(window.View.Data!.Kinds[0]));
        var tile = Assert.IsType<SpecialIconItem>(Assert.Single(world.Bar.Model.Items));
        Assert.Equal(Words, tile.Kind);
        world.UntilFace(tile);
        window.Until(view =>
        {
            view.Tick();
            return view.Data!.State == string.Format(Strings.Plugins_StateRunning, 1);
        }, "it does not say that it runs");

        // An update: one file more, one changed.
        var later = Pack(world, BuiltPlugins.Sample, "two", "1.1.0", ("lib/new.txt", "new"));
        window.Do(view => view.OpenFilesAsync([later]));
        asked = window.Asked[^1];
        Assert.Equal((PluginVersion.Parse("1.0.0"), HashOf(later)), (asked.Before, asked.Hash));
        Assert.Equal(["lib/new.txt New", "plugin.json Changed"], asked.Files.Where(line => line.Change != PluginFileChange.None).Select(line => $"{line.Path} {line.Change}"));
        Assert.Equal(HashOf(later), Assert.Single(world.Hosts.Trust.Approvals).Hash);
        Assert.Equal("1.1.0", Assert.Single(world.Hosts.Store.List()).Version.ToString());
        window.Until(view => view.Data is { Version: "1.1.0", Id: SampleId }, "the new version is not listed");
        world.UntilFace(tile);

        wpf.Invoke(window.View.Switch);
        world.ExpectPuzzle(tile, isGrey: true, PluginMark.None, string.Format(Strings.Plugin_Disabled, window.View.Data!.Name));
        window.Until(view => view.Data is { IsDisabled: true } && view.SwitchText == Strings.Plugins_Enable, "it does not say that it is off");
        wpf.Invoke(window.View.Switch);
        world.UntilFace(tile);

        world.KeepSecret(tile, "code", "1234");
        var data = Path.Combine(world.Folder, PluginRunner.DataName, SampleId);
        Directory.CreateDirectory(data);
        window.Until(view => !view.Data!.IsDisabled && view.IsIdle, "it is still off");
        window.RemoveAnswer = null; // Cancel
        window.Do(view => view.RemoveAsync());
        Assert.Single(world.Hosts.Trust.Approvals);
        window.RemoveAnswer = true;
        window.Do(view => view.RemoveAsync());
        world.ExpectPuzzle(tile, isGrey: true, PluginMark.None, string.Format(Strings.Plugin_NotHere, SampleId));
        Assert.Empty(world.Hosts.Trust.Approvals);
        Assert.Empty(world.Hosts.Store.List());
        Assert.False(Directory.Exists(data));
        Assert.Null(world.SecretOf(tile, "code"));
        window.Until(view => view.Rows.Count == 1 && view.Rows[0].Data is { IsInstalled: false, Id: SampleId, Step: PluginStep.None } row && row.Group == Strings.Plugins_Missing && !view.IsFailure, "it is still listed"); // the tile asks for it
        Assert.Single(world.Bar.Model.Items); // the tile keeps its place
    }

    [Fact]
    public void Cancel_leaves_nothing_an_older_version_is_asked_about_twice_and_data_stay_without_the_tick()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new PluginWorld(wpf);
        world.Begin();
        var window = new Shown(wpf, world) { Answer = _ => false };
        var old = Pack(world, BuiltPlugins.Sample, "old");
        window.Do(view => view.OpenFilesAsync([old]));
        Assert.Single(window.Asked);
        Assert.Empty(world.Hosts.Store.List());
        Assert.Empty(world.Hosts.Trust.Approvals);
        window.Until(view => view.Data is { IsInstalled: false, Step: PluginStep.Install }, "the file is not listed any more");

        window.Answer = _ => true;
        var later = Pack(world, BuiltPlugins.Sample, "later", "2.0.0");
        window.Do(view => view.OpenFilesAsync([later]));
        window.Until(view => view.Rows.Any(row => row.Data is { Step: PluginStep.InstallOlder, Badge: null }), "the older file does not say what it is");
        window.Do(view => view.OpenFilesAsync([later]));
        Assert.Equal(Strings.Plugins_AlreadyHere, window.View.Status);

        window.ConfirmAnswer = false;
        window.Do(view => view.OpenFilesAsync([old]));
        Assert.Equal((1, "2.0.0"), (window.Confirmed, Assert.Single(world.Hosts.Trust.Approvals).Version));
        Assert.Equal("2.0.0", Assert.Single(world.Hosts.Store.List()).Version.ToString());
        window.ConfirmAnswer = true;
        window.Do(view => view.OpenFilesAsync([old]));
        Assert.Equal((2, "1.0.0"), (window.Confirmed, Assert.Single(world.Hosts.Trust.Approvals).Version));

        var data = Directory.CreateDirectory(Path.Combine(world.Folder, PluginRunner.DataName, SampleId)).FullName;
        window.RemoveAnswer = false;
        window.Until(view => view.IsIdle && view.Data is { Version: "1.0.0", IsInstalled: true }, "it is not chosen");
        window.Do(view => view.RemoveAsync());
        Assert.Empty(world.Hosts.Trust.Approvals);
        Assert.True(Directory.Exists(data));
    }

    [Fact]
    public void What_is_approved_is_what_was_shown_whatever_becomes_of_the_file()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new PluginWorld(wpf);
        world.Begin();
        var window = new Shown(wpf, world);
        var file = Pack(world, BuiltPlugins.Sample, "file");
        var first = HashOf(file);
        window.Do(view => view.DropFilesAsync([file, Path.Combine(world.Folder, "layout.json")]));
        Assert.Empty(window.Asked); // a drop only lists
        window.Until(view => view.Data is { Step: PluginStep.Install } data && data.Hash == first, "it is not listed");

        var second = Pack(world, BuiltPlugins.Sample, "second", "1.2.0");
        var third = Pack(world, BuiltPlugins.Sample, "third", "1.3.0");
        File.Copy(second, file, overwrite: true); // after it was listed
        window.Answer = _ =>
        {
            File.Copy(third, file, overwrite: true); // while the question is open
            return true;
        };
        window.Do(view => view.StepAsync());
        Assert.Equal(HashOf(second), Assert.Single(window.Asked).Hash);
        var place = Assert.Single(world.Hosts.Store.List());
        var approval = Assert.Single(world.Hosts.Trust.Approvals);
        Assert.Equal((HashOf(second), "1.2.0"), (approval.Hash, place.Version.ToString()));
        Assert.Null(PluginStore.FirstChange(place.Folder, approval.Files));
        Assert.Equal(HashOf(second), HashOf(place.PackageFile));

        // What is no package is listed with its reason, and has no button.
        var broken = Path.Combine(world.Folder, "broken.digplugin");
        File.WriteAllText(broken, "no zip");
        window.Do(view => view.OpenFilesAsync([broken]));
        Assert.True(window.View.Data is { Step: PluginStep.None, IsInstalled: false } row && row.Problem == Strings.Plugins_ProblemBroken);
        window.Do(view => view.RemoveAsync()); // off the list, without a question
        Assert.DoesNotContain(window.View.Rows, row => row.Data.Path == broken);
        Assert.True(File.Exists(broken));
    }

    [Fact]
    public void A_build_folder_is_loaded_exported_and_taken_off_and_a_refused_one_has_its_reason()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new PluginWorld(wpf);
        world.Begin();
        var window = new Shown(wpf, world);
        var folder = world.CopyOf(BuiltPlugins.Sample);

        world.Sync.SyncFolder = world.Beside; // it is in a place where files arrive
        window.Do(view => view.OpenFolderAsync(folder));
        Assert.Contains(Strings.Plugins_FolderFilesArrive, window.View.Status, StringComparison.Ordinal);
        world.Sync.SyncFolder = null;
        window.Do(view => view.OpenFolderAsync(@"\\server\share\build"));
        Assert.Contains(Strings.Plugins_FolderNotFixed, window.View.Status, StringComparison.Ordinal);
        var source = Directory.CreateDirectory(Path.Combine(world.Folder, "source")).FullName;
        File.Copy(Path.Combine(folder, "plugin.json"), Path.Combine(source, "plugin.json"));
        window.Do(view => view.OpenFolderAsync(source));
        Assert.Contains(Strings.Plugins_FolderBarData, window.View.Status, StringComparison.Ordinal);
        source = Directory.CreateDirectory(Path.Combine(world.Beside, "source")).FullName;
        File.Copy(Path.Combine(folder, "plugin.json"), Path.Combine(source, "plugin.json"));
        window.Do(view => view.OpenFolderAsync(source));
        Assert.Contains(Strings.Plugins_ProblemNoAssembly, window.View.Status, StringComparison.Ordinal);
        var link = Path.Combine(world.Beside, "link");
        Directory.CreateSymbolicLink(link, folder);
        window.Do(view => view.OpenFolderAsync(link));
        Assert.Contains(Strings.Plugins_FolderLink, window.View.Status, StringComparison.Ordinal);
        Directory.Delete(link);
        world.Hosts.Drives = new Stick();
        window.Do(view => view.OpenFolderAsync(folder));
        Assert.Contains(Strings.Plugins_FolderNotFixed, window.View.Status, StringComparison.Ordinal);
        world.Hosts.Drives = new PluginDrives();
        Assert.Empty(window.Asked);

        window.Do(view => view.OpenFolderAsync(folder));
        Assert.True(Assert.Single(window.Asked) is { IsFolder: true, Hash: null } asked && asked.From == folder);
        Assert.Equal([folder], world.Bar.ViewModel.Local.PluginBuildFolders);
        window.Until(view => view.Data is { IsInstalled: true, Id: SampleId } data && data.BuildFolder == folder && data.Badge == Strings.Plugins_BadgeDevelopment, "it is not listed");
        window.Until(view => view.Data!.Kinds.Count == 2 && view.Data.Kinds.All(kind => kind.CanAdd), "its kinds cannot be added");
        wpf.Invoke(() => window.View.AddTile(window.View.Data!.Kinds[0]));
        var tile = Assert.IsType<SpecialIconItem>(Assert.Single(world.Bar.Model.Items));
        world.UntilFace(tile);

        var exported = Path.Combine(world.Folder, "exported.digplugin");
        window.ExportTo = exported;
        window.Do(view => view.ExportAsync());
        Assert.Equal(HashOf(Pack(world, folder, "same")), HashOf(exported)); // the same files, the same package
        Assert.Contains(PluginsViewModel.GroupsOf(HashOf(exported)), window.View.Status, StringComparison.Ordinal);

        window.RemoveAnswer = false;
        window.Do(view => view.RemoveAsync());
        Assert.Null(world.Bar.ViewModel.Local.PluginBuildFolders);
        Assert.True(File.Exists(Path.Combine(folder, "plugin.json")));
        Assert.False(world.Hosts.Trust.IsFolderApproved(folder, SampleId, world.Hosts.RulesNow()));
        world.ExpectPuzzle(tile, isGrey: true, PluginMark.None, string.Format(Strings.Plugin_NotHere, SampleId));
    }

    private sealed class Stick : IPluginDrives
    {
        public DriveType TypeOf(string path) => DriveType.Removable;
    }

    /// <summary>Review 92 F7, F10 and the results nobody had seen.</summary>
    [Fact]
    public void Another_build_folder_takes_the_approval_of_the_one_before_and_an_installed_one_keeps_its_data()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new PluginWorld(wpf);
        world.Begin();
        var window = new Shown(wpf, world);
        window.Do(view => view.OpenFilesAsync([Pack(world, BuiltPlugins.Sample, "installed")]));
        var first = world.CopyOf(BuiltPlugins.Sample);
        var second = Path.Combine(world.Beside, "second");
        CopyFolder(first, second);
        window.Do(view => view.OpenFolderAsync(first));
        window.Do(view => view.OpenFolderAsync(second));
        Assert.Equal([second], world.Bar.ViewModel.Local.PluginBuildFolders);
        Assert.False(world.Hosts.Trust.IsFolderApproved(first, SampleId, world.Hosts.RulesNow()));
        Assert.True(world.Hosts.Trust.IsFolderApproved(second, SampleId, world.Hosts.RulesNow()));

        var data = Directory.CreateDirectory(Path.Combine(world.Folder, PluginRunner.DataName, SampleId)).FullName;
        window.Until(view => view.IsIdle && view.Data is { SharesData: true } row && row.BuildFolder == second && row.HasFiles, "it is not chosen");
        window.RemoveAnswer = true; // the window does not offer it
        window.Do(view => view.RemoveAsync());
        Assert.True(window.SharedData);
        Assert.True(Directory.Exists(data));
        Assert.Single(world.Hosts.Trust.Approvals);

        // Too many folders, whatever lies in them.
        world.Change(local => local.PluginBuildFolders = [.. Enumerable.Range(0, PluginBuildFolder.MaxFolders).Select(i => Path.Combine(world.Beside, $"gone-{i}"))]);
        window.Do(view => view.OpenFolderAsync(first));
        Assert.Equal(string.Format(Strings.Plugins_TooManyFolders, PluginBuildFolder.MaxFolders), window.View.Status);
    }

    [Fact]
    public void What_cannot_be_done_is_said_and_can_be_tried_again()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new PluginWorld(wpf);
        world.Begin();
        var window = new Shown(wpf, world);
        var trust = Path.Combine(world.Folder, PluginTrust.FileName);
        var file = Pack(world, BuiltPlugins.Sample, "one");

        // Full, and then as many as there can be with it.
        for (var i = 0; i < PluginTrust.MaxEntries; i++)
        {
            world.Hosts.Trust.Approve(new PluginApproval($"com.example.p{i}", "1.0.0", i.ToString("x64"), new Dictionary<string, string> { ["plugin.json"] = new string('0', 64) }));
        }

        window.Do(view => view.OpenFilesAsync([file]));
        Assert.Equal(string.Format(Strings.Plugins_TooManyApprovals, PluginTrust.MaxEntries), window.View.Status);
        Assert.Empty(world.Hosts.Store.List());
        for (var i = 0; i < PluginTrust.MaxEntries; i++)
        {
            world.Hosts.Trust.RemovePackage(i.ToString("x64"));
        }

        // Approved, and it cannot be written down.
        Directory.CreateDirectory(trust + ".tmp");
        window.Do(view => view.OpenFilesAsync([file]));
        Assert.Equal(Strings.Plugins_UntilExit, window.View.Status);

        // The approval cannot be taken out of the file: nothing is said to be removed.
        window.RemoveAnswer = true;
        window.Until(view => view.IsIdle && view.Data is { IsInstalled: true, Id: SampleId }, "it is not chosen");
        var name = window.View.Data!.Name;
        Directory.Delete(trust + ".tmp");
        world.Hosts.Trust.Approve(Assert.Single(world.Hosts.Trust.Approvals)); // written down after all: one that never was cannot stay behind (review 94 Y1)
        Directory.CreateDirectory(trust + ".tmp");
        window.Do(view => view.RemoveAsync());
        Assert.Equal(string.Format(Strings.Plugins_StillApproved, name), window.View.Status);
        Assert.Single(world.Hosts.Store.List());

        // Review 93 X8: with its files gone by hand that approval still lies in the file, and would count again at the next start. So it is not put back; another plugin is not its matter.
        var copy = Assert.Single(world.Hosts.Store.List());
        Directory.Delete(trust + ".tmp");
        world.Hosts.Trust.Approve(PluginTrustOf(file)); // kept in the file this time
        Directory.CreateDirectory(trust + ".tmp");
        world.Hosts.Trust.RemovePackage(HashOf(file));
        world.Hosts.Runner.Refresh();
        world.Until(() => world.Hosts.Store.Remove(copy.Id), "its files are still in use");
        var asked = window.Asked.Count;
        window.Do(view => view.OpenFilesAsync([file]));
        Assert.Equal((string.Format(Strings.Plugins_OldApprovalStays, name), true), (window.View.Status, window.View.IsFailure));
        Assert.Equal(asked, window.Asked.Count);
        Assert.Empty(world.Hosts.Store.List());
        window.Do(view => view.OpenFilesAsync([Pack(world, BuiltPlugins.Test, "another")]));
        Assert.Equal(Strings.Plugins_UntilExit, window.View.Status);
        Directory.Delete(trust + ".tmp");
        window.Do(view => view.OpenFilesAsync([file]));
        wpf.Invoke(() => window.View.Select(SampleId));
        window.Until(view => view.IsIdle && view.Data is { IsInstalled: true, Id: SampleId }, "it is not chosen");

        var place = Assert.Single(world.Hosts.Store.List(), one => one.Id == SampleId);
        using (new FileStream(Path.Combine(place.Folder, "lib", "ClockWords.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            window.Do(view => view.RemoveAsync());
            Assert.Equal(string.Format(Strings.Plugins_InUse, name), window.View.Status);
            Assert.Contains(world.Hosts.Store.List(), one => one.Id == SampleId);
        }

        var data = Directory.CreateDirectory(Path.Combine(world.Folder, PluginRunner.DataName, SampleId)).FullName;
        using (new FileStream(Path.Combine(data, "open.txt"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            window.Do(view => view.RemoveAsync());
            Assert.Equal(Strings.Plugins_DataLeft, window.View.Status);
            Assert.DoesNotContain(world.Hosts.Store.List(), one => one.Id == SampleId);
        }

        Assert.DoesNotContain(new PluginTrust(trust).Approvals, approval => approval.Id == SampleId);
    }

    private static PluginApproval PluginTrustOf(string file)
    {
        using var package = PluginPackage.Open(file);
        return new PluginApproval(package.Manifest.Id, package.Manifest.Version.ToString(), package.Hash, new Dictionary<string, string> { ["plugin.json"] = new string('0', 64) });
    }

    /// <summary>Review 92 F3, F4 and F10: what an earlier end of the bar or a deleted folder left behind decides nothing.</summary>
    [Fact]
    public void What_was_left_behind_neither_hides_a_file_nor_answers_for_the_user()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new PluginWorld(wpf);
        world.Begin();
        var window = new Shown(wpf, world);
        var file = Pack(world, BuiltPlugins.Sample, "one");
        window.Do(view => view.OpenFilesAsync([file]));
        var hash = HashOf(file);

        // Its files are deleted by hand, its approval is not.
        world.Hosts.Runner.Refresh();
        Assert.True(world.Hosts.Store.Remove(SampleId));
        Assert.NotNull(world.Hosts.Trust.ApprovalOf(hash));
        window.Answer = _ =>
        {
            Assert.Null(world.Hosts.Trust.ApprovalOf(hash)); // while it is asked about, it is not approved
            return false;
        };
        window.Do(view => view.OpenFilesAsync([file]));
        Assert.Equal(2, window.Asked.Count);
        Assert.Empty(world.Hosts.Store.List());
        Assert.Empty(world.Hosts.Trust.Approvals);

        // The bar ended while the question for a new version stood: the copy is there and the file is installed all the same.
        window.Answer = _ => true;
        window.Do(view => view.OpenFilesAsync([file]));
        var later = Pack(world, BuiltPlugins.Sample, "later", "2.0.0");
        using (var package = PluginPackage.Open(later))
        {
            world.Hosts.Store.Install(package);
        }

        // And a place whose package and folder say nothing any more.
        var broken = Path.Combine(world.Hosts.Store.Root, SampleId, "0.9.0-0123456789abcdef");
        Directory.CreateDirectory(broken);
        File.WriteAllText(broken + PluginPackage.Extension, "no zip");
        window.Do(view => view.OpenFilesAsync([later]));
        Assert.Equal(4, window.Asked.Count);
        Assert.Equal("2.0.0", Assert.Single(world.Hosts.Store.List()).Version.ToString());

        // Whatever ends the question takes the copy along.
        window.Answer = _ => throw new InvalidOperationException("a fault of the window's");
        window.Do(view => view.OpenFilesAsync([Pack(world, BuiltPlugins.Sample, "third", "3.0.0")]));
        Assert.True(window.View.IsFailure);
        Assert.Equal("2.0.0", Assert.Single(world.Hosts.Store.List()).Version.ToString());

        // The kept package is not the approved one any more: it is not given away.
        File.Copy(file, Assert.Single(world.Hosts.Store.List()).PackageFile, overwrite: true);
        window.ExportTo = Path.Combine(world.Folder, "exported.digplugin");
        window.Until(view => view.IsIdle && view.Data is { IsInstalled: true, Id: SampleId, Version: "2.0.0" }, "it is not chosen");
        window.Do(view => view.ExportAsync());
        Assert.Contains(Strings.Plugins_ProblemKeptChanged, window.View.Status, StringComparison.Ordinal);
        Assert.False(File.Exists(window.ExportTo));
    }

    [Fact]
    public void One_that_waits_is_approved_from_the_window_and_the_menus_say_it_waits()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new PluginWorld(wpf);
        var added = new List<string>();
        var managed = new List<string?>();
        IReadOnlyList<TrayMenuEntry> Menu() => PluginMenu.Entries(world.Bar.ViewModel.SpecialIcons, kind => added.Add(kind.Kind), managed.Add);
        Assert.Equal([Strings.Plugins_Manage], Menu().Select(entry => entry.Text));
        var approval = world.Install(BuiltPlugins.Sample, isApproved: false);
        world.Install(BuiltPlugins.Test, isApproved: true);
        world.Begin();
        world.Until(() => world.Bar.ViewModel.SpecialIcons.PluginsWaiting.Count == 1 && world.Offered(TestId).Any(), "the menu knows nothing");
        var sample = world.Name(approval);
        wpf.Invoke(() =>
        {
            var menu = Menu();
            Assert.Equal([Strings.Plugins_Add, null, Strings.Plugins_Manage], menu.Select(entry => entry.Text));
            var waits = menu[0].Children!.Single(entry => entry.IsDimmed);
            Assert.Equal((string.Format(Strings.Plugins_MenuWaiting, sample), true), (waits.Text, waits.IsEnabled));
            waits.Execute!();
            menu[2].Execute!();
            Assert.Equal([SampleId, null], managed);
            var kinds = menu[0].Children!.Single(entry => entry.Text == "Test").Children!;
            Assert.Equal(3, kinds.Count);
            kinds[0].Execute!();
            Assert.Equal(["plugin:com.example.test/shows"], added);
            var item = Assert.IsType<MenuItem>(TrayMenuHost.ItemOf(menu[0]));
            Assert.Equal(2, item.Items.Count);
        });

        var window = new Shown(wpf, world);
        wpf.Invoke(() => window.View.Select(SampleId));
        window.Until(view => view.Data is { Id: SampleId, Step: PluginStep.Approve, HasIcon: false }, "it does not wait");
        window.Answer = _ => false;
        window.Do(view => view.StepAsync());
        Assert.Equal(2, world.Hosts.Store.List().Count); // it was here before, and still is
        window.Answer = _ => true;
        window.Do(view => view.StepAsync());
        Assert.NotNull(world.Hosts.Trust.ApprovalOf(approval.Hash));
        world.Until(() => world.Offered(SampleId).Any() && world.Bar.ViewModel.SpecialIcons.PluginsWaiting.Count == 0, "the menu still says that it waits");
    }

    [Fact]
    public void As_administrator_the_window_says_why_and_installs_nothing()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new PluginWorld(wpf, isAdministrator: true);
        world.Begin();
        var window = new Shown(wpf, world);
        Assert.Equal((Strings.Plugins_Administrator, false), (window.View.Banner, window.View.CanInstall));
        var file = Pack(world, BuiltPlugins.Sample, "one");
        window.Do(view => view.OpenFilesAsync([file]));
        window.Do(view => view.DropFilesAsync([file]));
        window.Do(view => view.OpenFolderAsync(BuiltPlugins.Sample));
        Assert.Empty(window.Asked);
        Assert.Empty(world.Hosts.Store.List());
        Assert.Empty(world.Hosts.Trust.Approvals);

        // One that waits is listed, and the step does nothing; an approved one shows no picture of its own.
        world.Install(BuiltPlugins.Sample, isApproved: false);
        window.Do(view => view.RefreshAsync());
        window.Until(view => view.Data is { Step: PluginStep.Approve }, "it is not listed");
        window.Do(view => view.StepAsync());
        Assert.Empty(window.Asked);
        Assert.Empty(world.Hosts.Trust.Approvals);
        var icon = Pack(world, BuiltPlugins.Sample, "icon", "1.5.0", ("icon.png", "x"));
        File.WriteAllBytes(Path.Combine(world.Folder, "pack-icon", "icon.png"), Png(wpf));
        world.Install(Path.Combine(world.Folder, "pack-icon"), isApproved: true);
        window.Do(view => view.RefreshAsync());
        window.Until(view => view.Data is { Version: "1.5.0", IsInstalled: true }, "it is not listed");
        Assert.False(window.View.Data!.HasIcon);
        Assert.True(File.Exists(icon));
    }

    [Fact]
    public void The_window_is_one_keeps_its_size_and_follows_a_bar_that_sync_replaces()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new PluginWorld(wpf);
        world.Install(BuiltPlugins.Sample, isApproved: true);
        world.Add(new SpecialIconItem { Name = "Time", Kind = Words });
        world.Begin();
        var dialogs = new DialogService(new NoIcons());
        PluginsWindow? window = null;
        wpf.Invoke(() =>
        {
            var desk = new PluginDesk(world.Hosts, world.Bar.ViewModel);
            dialogs.ShowPlugins(desk, null);
            dialogs.ShowPlugins(desk, SampleId);
            window = Assert.Single(Application.Current.Windows.OfType<PluginsWindow>());
        });
        try
        {
            world.Until(() => window!.ViewModel.Data is { Id: SampleId } data && data.Kinds[0].OnBar == string.Format(Strings.Plugins_OnBar, 1), "the tile is not counted");
            wpf.Invoke(() =>
            {
                window!.UpdateLayout();
                var container = (ListBoxItem)window.PluginRows.ItemContainerGenerator.ContainerFromItem(window.ViewModel.Selected!);
                Assert.True(container.IsSelected);
                Assert.True(window.FactList.Items.Count >= 5);
                Assert.True(window.RemoveButton.IsVisible && !window.StepButton.IsVisible && window.SwitchButton.IsVisible);
                world.Bar.ViewModel.ReplaceLayout(new LauncherModel().ToLayout());
            });
            world.Until(() => window!.ViewModel.Data is { Id: SampleId } data && data.Kinds[0].OnBar == string.Format(Strings.Plugins_OnBar, 0), "it counts the bar of before");

            wpf.Invoke(() =>
            {
                window!.PauseBox.IsChecked = true;
                Assert.True(world.Bar.ViewModel.Local.PluginsPaused);
                window.Width = 900;
                window.Height = 600;
                window.UpdateLayout();
                window.Close();
                Assert.NotNull(world.Bar.ViewModel.Local.PluginsWindow);

                // Settings that were open beside it keep what it did.
                var settings = new LocalSettings { VoiceHotkey = "Ctrl+Alt+V" };
                settings.TakePluginsFrom(world.Bar.ViewModel.Local);
                Assert.Equal((true, "Ctrl+Alt+V"), (settings.PluginsPaused, settings.VoiceHotkey));
            });
        }
        finally
        {
            wpf.Invoke(() => window!.Close());
        }
    }

    [Theory]
    [InlineData(700, 60)]
    [InlineData(420, 60)]
    [InlineData(420, 2)]
    public void Approve_waits_until_the_list_was_seen_to_its_end(double height, int files)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var manifest = PluginManifest.Parse(File.ReadAllBytes(Path.Combine(BuiltPlugins.Sample, "plugin.json")));
        PluginApprovalWindow.ShortListTime = TimeSpan.FromMilliseconds(100);
        PluginApprovalWindow? window = null;
        try
        {
            wpf.Invoke(() =>
            {
                window = new PluginApprovalWindow(new PluginToApprove(manifest, @"C:\a.digplugin", new string('a', 64), [.. Enumerable.Range(0, files).Select(i => new PluginFileLine($"lib/{i}.dll", 1000, PluginFileChange.New))], PluginVersion.Parse("0.9.0")));
                window.Show();
                window.MaxHeight = height;
                window.UpdateLayout();
            });
            Thread.Sleep(400);
            wpf.Settle();
            wpf.Invoke(() =>
            {
                // A click on it is the only way: Enter is the default button's, also with the focus on it.
                var clicks = 0;
                window!.ApproveButton.Click += (_, _) => clicks++;
                window.ApproveButton.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
                Assert.Equal(0, clicks);
                Assert.True(window!.CancelButton.IsDefault && window.CancelButton.IsCancel && !window.ApproveButton.IsDefault);
                Assert.False(KeyboardNavigation.GetAcceptsReturn(window.ApproveButton)); // Enter on it is the default button's
                Assert.Equal("插件是程式。核准之後，它能在這台電腦做你能做的任何事，包括讀取你的檔案和這台電腦記住的密碼。只核准你自己做的、而且確定是這一份的插件。",
                    Strings.ResourceManager.GetString(nameof(Strings.Plugins_WarningStart), new System.Globalization.CultureInfo("zh-Hant")) + Strings.ResourceManager.GetString(nameof(Strings.Plugins_WarningRest), new System.Globalization.CultureInfo("zh-Hant")));
                Assert.Contains("aaaa aaaa", window.HashText.Text, StringComparison.Ordinal);
                Assert.Contains("0.9.0", window.VersionText.Text, StringComparison.Ordinal);
                var root = (FrameworkElement)window.Content;
                Assert.True(window.ApproveButton.TranslatePoint(new Point(0, window.ApproveButton.ActualHeight), root).Y <= root.ActualHeight + 0.5);
                Assert.False(window.ApproveButton.IsEnabled, "not seen yet");
                window.FileList.ScrollToEnd();
                window.UpdateLayout();
                Assert.Equal(height > 600, window.ApproveButton.IsEnabled); // at its end, and on a low window still out of view
                window.Body.ScrollToEnd();
                window.UpdateLayout();
            });
            wpf.Settle();
            wpf.Invoke(() => Assert.True(window!.ApproveButton.IsEnabled, "seen to its end"));
        }
        finally
        {
            PluginApprovalWindow.ShortListTime = TimeSpan.FromSeconds(2);
            wpf.Invoke(() => window?.Close());
        }
    }

    [Fact]
    public void A_picture_is_shown_only_when_it_is_the_approved_one_and_of_a_sane_size()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var file = Path.Combine(Directory.CreateTempSubdirectory("dig-icon-").FullName, "icon.png");
        File.WriteAllBytes(file, Png(wpf));
        Assert.NotNull(PluginIcon.Read(file, HashOf(file)));
        Assert.NotNull(PluginIcon.Read(file, null));
        Assert.Null(PluginIcon.Read(file, new string('0', 64)));
        var bytes = File.ReadAllBytes(file);
        for (var length = 33; length < bytes.Length; length += 7)
        {
            File.WriteAllBytes(file, bytes[..length]); // half written, as in a build folder: shown or not, and nothing thrown
            PluginIcon.Read(file, null);
        }

        File.WriteAllBytes(file, [.. bytes[..33], .. new byte[200]]);
        Assert.Null(PluginIcon.Read(file, null));
        bytes[16] = 0x7F; // says that it is two thousand million pixels wide
        File.WriteAllBytes(file, bytes);
        Assert.Null(PluginIcon.Read(file, null));
        Assert.Null(PluginIcon.Read(file + "x", null));
        Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
    }

    [Fact]
    public void What_a_plugin_uses_is_said_in_words()
    {
        var manifest = PluginManifest.Parse(File.ReadAllBytes(Path.Combine(BuiltPlugins.Test, "plugin.json")));
        var text = PluginsViewModel.UsesText(manifest);
        Assert.All([Strings.Plugins_TakesWheel, Strings.Plugins_TakesFiles, Strings.Plugins_TakesText], word => Assert.Contains(word, text, StringComparison.Ordinal));
        Assert.Equal(Strings.Plugins_UsesNothing, PluginsViewModel.UsesText(manifest with { Uses = [], Tiles = [manifest.Tiles[0] with { Takes = PluginTakes.None }] }));
        foreach (var problem in Enum.GetValues<PluginProblem>())
        {
            Assert.NotEmpty(PluginsViewModel.ProblemText(problem));
        }
    }

    [Fact]
    public void A_plugin_that_stopped_is_told_of_once_in_a_while_and_each_by_itself()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new PluginWorld(wpf);
        var told = new List<Notice>();
        world.Hosts.ShowNotice = told.Add;
        var sample = PluginManifest.Parse(File.ReadAllBytes(Path.Combine(BuiltPlugins.Sample, "plugin.json")));
        var test = PluginManifest.Parse(File.ReadAllBytes(Path.Combine(BuiltPlugins.Test, "plugin.json")));
        foreach (var plugin in new[] { sample, sample, test })
        {
            world.Hosts.OnPluginStopped(plugin);
        }

        wpf.Settle();
        Assert.Equal([(NoticeTarget.PluginLog, SampleId), (NoticeTarget.PluginLog, TestId)], told.Select(notice => (notice.Target, notice.Path)));
        world.Hosts.StopNoticeEvery = TimeSpan.Zero;
        world.Hosts.OnPluginStopped(sample);
        wpf.Settle();
        Assert.Equal(3, told.Count);
    }

    [Theory]
    [InlineData("en-US", 1.0, false)]
    [InlineData("zh-Hant", 1.0, false)]
    [InlineData("zh-Hans", 1.0, false)]
    [InlineData("zh-Hant", 1.0, true)]
    [InlineData("en-US", 1.5, true)]
    [InlineData("zh-Hant", 1.5, false)]
    public void Every_button_of_the_three_windows_is_whole_and_in_sight(string language, double scale, bool isFluent)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var before = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture;
        var ofThread = before;
        using var world = new PluginWorld(wpf);
        world.Install(BuiltPlugins.Sample, isApproved: true);
        world.Begin();
        var file = Pack(world, BuiltPlugins.Sample, "later", "2.0.0", ("lib/new.txt", "new"));
        var windows = new List<Window>();
        var wasFluent = DialogTheme.UseFluent;
        try
        {
            PluginsWindow? plugins = null;
            wpf.Invoke(() =>
            {
                ofThread = Thread.CurrentThread.CurrentUICulture;
                Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = new System.Globalization.CultureInfo(language);
                UiFonts.Configure(null, null, scale);
                DialogTheme.Configure(isFluent);
                plugins = new PluginsWindow(new PluginDesk(world.Hosts, world.Bar.ViewModel));
                windows.Add(plugins);
                plugins.Show();
                _ = plugins.ViewModel.DropFilesAsync([file]);
            });
            world.Until(() => plugins!.ViewModel.Rows.Count == 2 && plugins.ViewModel.IsIdle, "the two are not listed");
            wpf.Invoke(() => plugins!.ViewModel.Select(SampleId));
            world.Until(() => plugins!.ViewModel.Data is { IsInstalled: true, Kinds.Count: 2 } data && data.Kinds.All(kind => kind.CanAdd), "its details are not there");
            wpf.Invoke(() =>
            {
                var manifest = plugins!.ViewModel.Data!.Known!.Manifest;
                windows.Add(new PluginApprovalWindow(new PluginToApprove(manifest with { Uses = Enum.GetValues<PluginUse>() }, file, HashOf(file),
                    [.. Enumerable.Range(0, 30).Select(i => new PluginFileLine($"lib/Some.Library.Number{i}.dll", 1234567 * i, (PluginFileChange)(i % 4)))], PluginVersion.Parse("0.9.0"))));
                windows.Add(new PluginRemoveWindow(manifest.Name.For(new System.Globalization.CultureInfo(language)), isFolder: false));
                windows.Skip(1).ToList().ForEach(window => window.Show());
            });
            wpf.Settle();
            wpf.Invoke(() =>
            {
                foreach (var window in windows)
                {
                    window.UpdateLayout();
                    if (window is PluginsWindow { FilesPart: { } part })
                    {
                        part.IsExpanded = language == "zh-Hant";
                        window.UpdateLayout();
                    }

                    Picture(window, $"{window.GetType().Name}-{language}-{scale * 100:0}{(isFluent ? "-fluent" : string.Empty)}");
                }

                windows.ForEach(window => ButtonsAreWhole(window));
            });
        }
        finally
        {
            wpf.Invoke(() =>
            {
                windows.ForEach(window => window.Close());
                UiFonts.Configure(null);
                DialogTheme.Configure(wasFluent);
                Thread.CurrentThread.CurrentUICulture = ofThread!;
                System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = before;
            });
        }
    }

    /// <summary>On the WPF thread, laid out.</summary>
    /// <param name="withScrolled">Those of a page that scrolls too.</param>
    internal static void ButtonsAreWhole(Window window, bool withScrolled = true)
    {
        var root = (FrameworkElement)window.Content;
        var buttons = PluginWorld.Descendants(root).OfType<Button>().Where(button => button.IsVisible && (button.Content is string or TextBlock { Text.Length: > 0 }) && (withScrolled || !PluginWorld.Ancestors(button).OfType<ScrollViewer>().Any())).ToList();
        Assert.NotEmpty(buttons);
        Assert.All(buttons, button =>
        {
            var place = button.TransformToAncestor(root).TransformBounds(new Rect(button.RenderSize));
            Assert.True(place.Left >= -0.5 && place.Right <= root.ActualWidth + 0.5 && place.Bottom <= root.ActualHeight + 0.5, $"{window.GetType().Name}: {button.Content} is at {place} of {root.RenderSize}");
            var text = PluginWorld.Descendants(button).OfType<TextBlock>().First();
            var whole = new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight };
            System.Windows.Media.TextOptions.SetTextFormattingMode(whole, System.Windows.Media.TextOptions.GetTextFormattingMode(text)); // whole pixels are narrower
            whole.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(text.ActualWidth >= whole.DesiredSize.Width - 1.5, $"{window.GetType().Name}: {button.Content} is cut");
        });
    }

    /// <summary>Goes with the test results, for somebody to look at; only where CI runs.</summary>
    internal static void Picture(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") is not { Length: > 0 } place)
        {
            return;
        }

        var root = (FrameworkElement)window.Content;
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        var ground = new System.Windows.Media.DrawingVisual();
        using (var context = ground.RenderOpen())
        {
            context.DrawRectangle(window.Background ?? System.Windows.Media.Brushes.White, null, new Rect(0, 0, window.ActualWidth, window.ActualHeight));
        }

        bitmap.Render(ground);
        bitmap.Render(root);
        var folder = Directory.CreateDirectory(Path.Combine(place, "TestResults", "pictures")).FullName;
        using var stream = File.Create(Path.Combine(folder, name + ".png"));
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(bitmap) } };
        encoder.Save(stream);
    }

    /// <summary>A list that fits is to be seen for a while too.</summary>
    [Fact]
    public void A_short_list_in_view_has_its_wait()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var manifest = PluginManifest.Parse(File.ReadAllBytes(Path.Combine(BuiltPlugins.Sample, "plugin.json")));
        PluginApprovalWindow.ShortListTime = TimeSpan.FromMilliseconds(700);
        PluginApprovalWindow? window = null;
        try
        {
            wpf.Invoke(() =>
            {
                window = new PluginApprovalWindow(new PluginToApprove(manifest, @"C:\a.digplugin", new string('a', 64), [new PluginFileLine("lib/a.dll", 1, PluginFileChange.None)], null));
                window.Show();
                window.UpdateLayout();
            });
            wpf.Invoke(() => Assert.False(window!.ApproveButton.IsEnabled, "too soon"));
            for (var end = Environment.TickCount64 + 30_000; ; Thread.Sleep(20))
            {
                var isEnabled = false;
                wpf.Invoke(() => isEnabled = window!.ApproveButton.IsEnabled);
                if (isEnabled)
                {
                    break;
                }

                Assert.True(Environment.TickCount64 < end, "never");
            }
        }
        finally
        {
            PluginApprovalWindow.ShortListTime = TimeSpan.FromSeconds(2);
            wpf.Invoke(() => window?.Close());
        }
    }

    private static byte[] Png(WpfThread wpf)
    {
        using var stream = new MemoryStream();
        wpf.Invoke(() =>
        {
            var pixels = new byte[16 * 16 * 4];
            new Random(1).NextBytes(pixels);
            new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(16, 16, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, 64)) } }.Save(stream);
        });
        return stream.ToArray();
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
    }

    internal static string HashOf(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));

    internal static string Pack(PluginWorld world, string build, string name, string? version = null, params (string Path, string Text)[] more)
    {
        var folder = Directory.CreateDirectory(Path.Combine(world.Folder, "pack-" + name)).FullName;
        CopyFolder(build, folder);
        foreach (var (path, text) in more)
        {
            File.WriteAllText(Path.Combine(folder, path), text);
        }

        if (version is not null)
        {
            var manifest = Path.Combine(folder, "plugin.json");
            File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"1.0.0\"", $"\"{version}\"", StringComparison.Ordinal));
        }

        var target = Path.Combine(world.Folder, name + PluginPackage.Extension);
        PluginPacker.Pack(folder, target);
        return target;
    }

    /// <summary>The window's work with the questions answered here. Its members are called from the test's thread.</summary>
    internal sealed class Shown
    {
        private readonly WpfThread _wpf;
        private readonly PluginWorld _world;

        public Shown(WpfThread wpf, PluginWorld world)
        {
            (_wpf, _world) = (wpf, world);
            PluginsViewModel? made = null;
            wpf.Invoke(() => made = new PluginsViewModel(world.Desk)
            {
                AskApproval = question =>
                {
                    Asked.Add(question);
                    return Answer(question);
                },
                Confirm = (_, _) =>
                {
                    Confirmed++;
                    return ConfirmAnswer;
                },
                AskRemove = (_, _, sharesData) =>
                {
                    SharedData = sharesData;
                    return RemoveAnswer;
                },
                AskExportFile = _ => ExportTo,
            });
            View = made!;
            Do(view => view.RefreshAsync());
        }

        public PluginsViewModel View { get; }

        public List<PluginToApprove> Asked { get; } = [];

        public int Confirmed { get; private set; }

        public Func<PluginToApprove, bool> Answer { get; set; } = _ => true;

        public bool ConfirmAnswer { get; set; } = true;

        public bool? RemoveAnswer { get; set; }

        public bool SharedData { get; private set; }

        public string? ExportTo { get; set; }

        /// <summary>To its end, as a click and what follows it.</summary>
        public void Do(Func<PluginsViewModel, Task> what)
        {
            Task? task = null;
            _wpf.Invoke(() => task = what(View));
            _world.Until(() => task!.IsCompleted, "it does not end");
            task!.GetAwaiter().GetResult();
            _wpf.Settle();
        }

        public void Until(Func<PluginsViewModel, bool> isSo, string what) => _world.Until(() => isSo(View), $"{what}: {View.Data?.Spoken}; {View.Status}");
    }
}
