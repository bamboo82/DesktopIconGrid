using System.IO;
using DesktopIconGrid.Core;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>What is said and done at a start that was not clean (review 86): the words follow the load, and everything goes by where the bar is saved now.</summary>
public sealed class HeldStartTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dig-held-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string File_ => Path.Combine(_folder, LayoutStorage.FileName);

    private LayoutStorage Storage() => new(File_) { Patience = TimeSpan.Zero };

    private static LauncherLayout Bar(string name) => new() { Items = [new ShortcutItem { Name = name, Location = "x" }] };

    private static LoadResult Load(string? error = null) => new(new LauncherLayout(), false, null, error) { IsUnconfirmed = true };

    [Fact]
    public void The_message_names_the_bar_the_others_and_each_file_by_what_happened_to_it()
    {
        var text = HeldStart.Describe(Load("no json") with
        {
            Shown = LayoutFileKind.Chosen,
            AlsoKept = [LayoutFileKind.Backup, LayoutFileKind.Meanwhile],
            UnreadableKeptAt = @"C:\a.corrupt-1",
            LeftAsTheyAre = @"C:\layout.json",
            SavedBeside = @"C:\layout.json.meanwhile",
        });
        Assert.StartsWith(string.Format(Strings.App_LayoutHeldUnreadable, "no json"), text, StringComparison.Ordinal);
        Assert.Contains(string.Format(Strings.App_LayoutHeldShown, Strings.App_LayoutKindChosen), text, StringComparison.Ordinal);
        Assert.Contains(string.Format(Strings.App_LayoutHeldOthers, $"• {Strings.App_LayoutKindBackup}\n• {Strings.App_LayoutKindMeanwhile}"), text, StringComparison.Ordinal);
        Assert.Contains(string.Format(Strings.App_LayoutPutAside, @"C:\a.corrupt-1"), text, StringComparison.Ordinal);
        Assert.Contains(string.Format(Strings.App_LayoutLeft, @"C:\layout.json"), text, StringComparison.Ordinal);
        Assert.Contains(string.Format(Strings.App_LayoutSavedBeside, @"C:\layout.json.meanwhile"), text, StringComparison.Ordinal);

        Assert.Equal($"{Strings.App_LayoutHeldMissing}\n{string.Format(Strings.App_LayoutHeldShown, Strings.App_LayoutKindEmpty)}", HeldStart.Describe(Load() with { IsMainMissing = true }));
        foreach (var kind in new[] { LayoutFileKind.Main, LayoutFileKind.Chosen })
        {
            Assert.StartsWith(Strings.App_LayoutHeldEarlier, HeldStart.Describe(Load() with { Shown = kind }), StringComparison.Ordinal);
        }

        Assert.StartsWith(string.Format(Strings.App_LayoutNotReached, "no drive"), HeldStart.Describe(Load("no drive") with { IsOutOfReach = true }), StringComparison.Ordinal);
    }

    /// <summary>Review 87 C7: no list makes the question longer than a screen.</summary>
    [Fact]
    public void A_long_list_ends_with_how_many_more_there_are()
    {
        var files = Enumerable.Range(1, 12).Select(i => Path.Combine(_folder, $"file {i}")).ToArray();
        var text = HeldStart.PutAside(string.Join('\n', files));
        Assert.Contains(files[4], text, StringComparison.Ordinal);
        Assert.DoesNotContain(files[5], text, StringComparison.Ordinal);
        Assert.Contains(string.Format(Strings.App_LayoutAndMore, 7, _folder), text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_question_about_a_held_file_says_with_what_the_bar_would_start()
    {
        var busy = Load("held") with { IsBusy = true, BusyFile = @"C:\layout.json.bak", BusyKind = LayoutFileKind.Backup };
        Assert.Contains(@"C:\layout.json.bak", HeldStart.Busy(busy), StringComparison.Ordinal);
        Assert.Contains(Strings.App_LayoutKindEmpty, HeldStart.Busy(busy), StringComparison.Ordinal);
        Assert.Contains(Strings.App_LayoutKindMeanwhile, HeldStart.Busy(busy with { Shown = LayoutFileKind.Meanwhile }), StringComparison.Ordinal);
        Assert.Contains("held", HeldStart.Busy(busy with { IsOutOfReach = true }), StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_found_at_a_start_is_told_apart_in_the_list_of_earlier_layouts()
    {
        var entry = new LayoutHistoryEntry("x", DateTimeOffset.UnixEpoch, 2, 1);
        Assert.DoesNotContain(Strings.App_LayoutKindBackup, LayoutHistoryWindow.What(entry), StringComparison.Ordinal);
        Assert.Contains(Strings.App_LayoutKindBackup, LayoutHistoryWindow.What(entry with { Kind = LayoutFileKind.Backup }), StringComparison.Ordinal);
        Assert.Contains($"{Strings.App_LayoutKindMain} / {Strings.App_LayoutKindBackup}", LayoutHistoryWindow.What(entry with { Kind = LayoutFileKind.Main | LayoutFileKind.Backup }), StringComparison.Ordinal);
    }

    /// <summary>Review 86 S6 and S3: a restore keeps the bar that is saved beside, and a move of the data takes that one and its hold.</summary>
    [Fact]
    public async Task A_bar_saved_beside_is_the_one_a_restore_keeps_and_a_move_takes()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Storage().Save(Bar("older"));
        Storage().Save(Bar("newer"));
        var storage = Storage();
        using var held = new FileStream(File_, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var load = storage.LoadAnyway();
        using var bar = new TestBar(_folder, LauncherModel.FromLayout(load.Layout), storage: storage);
        bar.ViewModel.AddPaths([@"C:\mine.exe"], bar.ViewModel.RootItems, int.MaxValue);
        Assert.Equal(storage.MeanwhilePath, bar.ViewModel.LayoutFilePath);

        var target = Path.Combine(_folder, "program", "data");
        Directory.CreateDirectory(Path.Combine(_folder, "program"));
        bar.ViewModel.DataFoldersNow = () => new DataFolders(Path.Combine(_folder, "program"), _folder, _folder, false, string.Empty, false);
        bar.Dialogs.ChoiceAnswers.Enqueue(1); // Later
        await bar.ViewModel.MoveDataAsync(new DataMove(true, "data", target, Copy: true));
        var there = new LayoutStorage(Path.Combine(target, LayoutStorage.FileName)).Load();
        Assert.True(there.IsUnconfirmed);
        Assert.Equal(["older", "mine"], there.Layout.Items.Select(item => item.Name));

        bar.Dialogs.HistoryAnswer = storage.History.List().First(entry => entry.Kind == LayoutFileKind.Backup);
        bar.ViewModel.RestoreLayout();
        Assert.Contains(storage.History.List(), entry => LayoutHistory.Read(entry.FilePath)!.Items.Count == 2); // so the restore can be undone
    }
}
