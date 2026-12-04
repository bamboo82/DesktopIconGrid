using System.Globalization;
using System.IO;
using System.Windows;
using DesktopIconGrid.Converters;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Resources;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.App.Tests;

/// <summary>
/// 0.17.0 WP4: in 跨電腦同步's list, the copy this device is linked to says 已連結, by the rule the sync uses, and the tag
/// follows the link at once after a save, an overwrite, a load, an unlink, a change of place and a refresh. The window
/// itself (the tag drawn, its fit, the rows' names as a screen reader reads them) is in <see cref="DialogFitTests"/>.
/// </summary>
public sealed class SyncLinkedTagTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dig-sync-linked-").FullName;
    private readonly string _otherFolder = Directory.CreateTempSubdirectory("dig-sync-linked-other-").FullName;

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        Directory.Delete(_otherFolder, recursive: true);
    }

    /// <summary>The name of the one row that has the tag; none when no row has it.</summary>
    private static string? Tagged(SyncViewModel viewModel) =>
        viewModel.Profiles.SingleOrDefault(p => SyncViewModel.IsLinkedRow(p, viewModel.LinkedCopy))?.Name;

    [Fact]
    public async Task The_tag_follows_the_link_after_a_save_an_overwrite_a_load_an_unlink_a_change_of_place_and_a_refresh()
    {
        var dialog = SyncWindowStates.Make(_folder, account: false, bucket: false);
        var viewModel = dialog.ViewModel;
        var told = 0;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SyncViewModel.LinkedCopy))
            {
                told++;
            }
        };
        await viewModel.InitializeAsync();
        Assert.Empty(viewModel.Profiles);
        Assert.Null(viewModel.LinkedCopy);

        // Save as: the copy saved is the linked one.
        viewModel.NewProfileName = "Work";
        await viewModel.SaveAsAsync();
        Assert.Equal("Work", Tagged(viewModel));
        viewModel.NewProfileName = "Home";
        await viewModel.SaveAsAsync();
        Assert.Equal(["Home", "Work"], viewModel.Profiles.Select(p => p.Name));
        Assert.Equal("Home", Tagged(viewModel));

        // Overwrite: the copy replaced is.
        viewModel.SelectedProfile = viewModel.Profiles.Single(p => p.Name == "Work");
        told = 0;
        await viewModel.OverwriteAsync();
        Assert.True(told > 0, "the tag was not told after Overwrite");
        Assert.Equal("Work", Tagged(viewModel));

        // Load: the copy loaded is, at once (a load lists nothing).
        viewModel.SelectedProfile = viewModel.Profiles.Single(p => p.Name == "Home");
        told = 0;
        await viewModel.LoadAsync();
        Assert.True(told > 0, "the tag was not told after Load");
        Assert.Equal("Home", Tagged(viewModel));

        // A sync program's copy of Home: loading it keeps the link, and so the tag, on Home.
        File.Copy(Path.Combine(_folder, "Home.json"), Path.Combine(_folder, "Home-LAPTOP.json"));
        await viewModel.RefreshAsync();
        var conflictCopy = viewModel.Profiles.Single(p => p.Name == "Home-LAPTOP");
        Assert.True(conflictCopy.IsConflictCopy);
        Assert.Equal("Home", Tagged(viewModel));
        viewModel.SelectedProfile = conflictCopy;
        await viewModel.LoadAsync();
        Assert.Equal(string.Format(Strings.Sync_LoadedConflictCopy, "Home-LAPTOP", "Home"), viewModel.StatusText);
        Assert.Equal("Home", dialog.Settings.LinkedProfile);
        Assert.Equal("Home", Tagged(viewModel));
        Assert.False(SyncViewModel.IsLinkedRow(conflictCopy, viewModel.LinkedCopy));

        // Refresh: the linked copy gone (another PC deleted it), then back. The line under the buttons stays as it was.
        var home = File.ReadAllBytes(Path.Combine(_folder, "Home.json"));
        File.Delete(Path.Combine(_folder, "Home.json"));
        await viewModel.RefreshAsync();
        Assert.Null(viewModel.LinkedCopy);
        Assert.Null(Tagged(viewModel)); // not on the sync program's copy either
        Assert.StartsWith(string.Format(Strings.Sync_LinkedTo, "Home", string.Empty), viewModel.LinkedText, StringComparison.Ordinal);
        File.WriteAllBytes(Path.Combine(_folder, "Home.json"), home);
        await viewModel.RefreshAsync();
        Assert.Equal("Home", Tagged(viewModel));

        // With nothing selected, the list selects the tagged copy first.
        viewModel.SelectedProfile = null;
        await viewModel.RefreshAsync();
        Assert.Equal("Home", viewModel.SelectedProfile?.Name);

        // Unlink: no row has it.
        await viewModel.UnlinkAsync();
        Assert.Null(viewModel.LinkedCopy);
        Assert.Null(Tagged(viewModel));
        Assert.Equal(3, viewModel.Profiles.Count);

        // A change of place unlinks this device: none of the copies there has it until one is saved or loaded there.
        viewModel.SelectedProfile = viewModel.Profiles.Single(p => p.Name == "Work");
        await viewModel.LoadAsync();
        Assert.Equal("Work", Tagged(viewModel));
        File.Copy(Path.Combine(_folder, "Work.json"), Path.Combine(_otherFolder, "Work.json"));
        dialog.Dialogs.Folder = _otherFolder;
        await viewModel.ChooseFolderAsync();
        Assert.Equal(Path.GetFullPath(_otherFolder), viewModel.SyncFolder);
        Assert.Null(dialog.Settings.LinkedProfile);
        Assert.Equal(["Work"], viewModel.Profiles.Select(p => p.Name));
        Assert.Null(viewModel.LinkedCopy);
        Assert.Null(Tagged(viewModel));
        viewModel.NewProfileName = "Home";
        await viewModel.SaveAsAsync();
        Assert.Equal("Home", Tagged(viewModel));
    }

    [Fact]
    public void The_list_and_the_sync_find_the_same_copy()
    {
        // One rule: the row the tag is on is the copy FindLinkedAsync gives the uploads.
        var dialog = SyncWindowStates.Make(_folder, account: false, bucket: false);
        var work = new RemoteProfile("Work", "Work.json", null, "PC-2", 10) { NameInside = "Work" };
        var workLaptop = new RemoteProfile("Work-LAPTOP", "Work-LAPTOP.json", null, "PC-3", 10) { NameInside = "Work" };
        var homeUnderWorksName = new RemoteProfile("Work", "Work (2).json", null, "PC-3", 10) { NameInside = "Home" };
        foreach (var copy in new[] { workLaptop, homeUnderWorksName, work })
        {
            dialog.ViewModel.Profiles.Add(copy);
        }

        dialog.Settings.LinkedProfile = "Work";
        Assert.Equal(work, dialog.ViewModel.LinkedCopy); // by name: never a conflict copy
        dialog.Settings.LinkedFileId = "Work-LAPTOP.json";
        Assert.Equal(workLaptop, dialog.ViewModel.LinkedCopy); // by id: the one with it
        Assert.Equal(SyncService.LinkedCopy(dialog.ViewModel.Profiles, "Work", "Work-LAPTOP.json"), dialog.ViewModel.LinkedCopy);
        dialog.Settings.LinkedProfile = null;
        Assert.Null(dialog.ViewModel.LinkedCopy); // not linked
    }

    [Theory]
    [InlineData("en-US", "Linked", "Work, linked")]
    [InlineData("zh-Hant", "已連結", "Work，已連結")]
    [InlineData("zh-Hans", "已链接", "Work，已链接")]
    public void A_row_is_named_by_its_copy_and_the_linked_ones_name_says_so(string language, string tag, string linkedName)
    {
        // Before, a row read as the record, its file id included: RemoteProfile { Name = Work, FileId = Work.json, … }.
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        try
        {
            var work = new RemoteProfile("Work", "Work.json", null, "PC-2", 10);
            var home = new RemoteProfile("Home", "Home.json", null, "PC-2", 10);
            Assert.Equal(tag, Strings.Sync_LinkedTag);
            Assert.Equal(linkedName, SyncViewModel.RowName(work, work));
            Assert.Equal("Home", SyncViewModel.RowName(home, work));
            Assert.Equal("Work", SyncViewModel.RowName(work, linkedCopy: null));

            var names = new CopyRowNameConverter();
            Assert.Equal(linkedName, names.Convert([work, work], typeof(string), null, CultureInfo.InvariantCulture));
            Assert.Equal("Home", names.Convert([home, work], typeof(string), null, CultureInfo.InvariantCulture));
            Assert.Equal("Work", names.Convert([work, DependencyProperty.UnsetValue], typeof(string), null, CultureInfo.InvariantCulture)); // the list not found yet

            var tagShown = new LinkedTagVisibilityConverter();
            Assert.Equal(Visibility.Visible, tagShown.Convert([work, work], typeof(Visibility), null, CultureInfo.InvariantCulture));
            Assert.Equal(Visibility.Collapsed, tagShown.Convert([home, work], typeof(Visibility), null, CultureInfo.InvariantCulture));
            Assert.Equal(Visibility.Collapsed, tagShown.Convert([work, null!], typeof(Visibility), null, CultureInfo.InvariantCulture));
            Assert.Equal(Visibility.Collapsed, tagShown.Convert([DependencyProperty.UnsetValue, DependencyProperty.UnsetValue], typeof(Visibility), null, CultureInfo.InvariantCulture));
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }
}
