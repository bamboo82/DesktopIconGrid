using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Storage;

namespace DesktopIconGrid.Core.Tests;

/// <summary>
/// After a load that failed the bar is unconfirmed until the user says otherwise, over restarts too; and a file that only
/// cannot be read right now is never replaced by an older one (0.21.0).
/// </summary>
public sealed class LayoutHoldTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dig-hold-").FullName;

    private string File_ => Path.Combine(_folder, "layout.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private LayoutStorage Storage(double seconds = 0.2) => new(File_) { Patience = TimeSpan.FromSeconds(seconds) };

    private static LauncherLayout Bar(string name) => new() { Items = [new ShortcutItem { Name = name, Location = "x" }] };

    private static string NameOf(LoadResult load) => Assert.Single(load.Layout.Items).Name;

    private void TwoSaves()
    {
        Storage().Save(Bar("older"));
        Storage().Save(Bar("newer"));
    }

    [Fact]
    public void A_first_start_and_a_good_load_are_not_held()
    {
        var first = Storage().Load();
        Assert.True(first is { IsFirstRun: true, IsUnconfirmed: false, IsBusy: false });
        TwoSaves();
        var good = Storage().Load();
        Assert.True(good is { IsUnconfirmed: false, IsBusy: false, UnreadableKeptAt: null });
        Assert.Equal("newer", NameOf(good));
        Assert.False(File.Exists(Storage().UnconfirmedPath));
    }

    [Fact]
    public void An_empty_start_stays_unconfirmed_over_restarts_and_saves_until_the_user_says_so()
    {
        File.WriteAllText(File_, "{ no json");
        var failed = Storage().Load();
        Assert.True(failed is { IsUnconfirmed: true, IsFirstRun: false, IsBusy: false });
        Assert.NotNull(failed.Error);
        Assert.Equal("{ no json", File.ReadAllText(failed.UnreadableKeptAt!));

        // Closed without a change: the next start finds no layout, and is still no first start.
        var again = Storage().Load();
        Assert.True(again is { IsUnconfirmed: true, IsFirstRun: false, Error: null });
        Assert.Equal(failed.UnreadableKeptAt, again.UnreadableKeptAt);

        // Changed and closed: the small bar reads well and is still not the right one.
        Storage().Save(Bar("new"));
        var saved = Storage().Load();
        Assert.True(saved is { IsUnconfirmed: true, RecoveredFromBackup: false, Error: null });
        Assert.Equal("new", NameOf(saved));

        Storage().Confirm();
        Assert.False(Storage().Load().IsUnconfirmed);
        Storage().Confirm(); // nothing to confirm is fine
    }

    [Fact]
    public void A_start_from_the_backup_is_held_whether_the_file_was_unreadable_or_gone()
    {
        TwoSaves();
        File.WriteAllText(File_, "5");
        var load = Storage().Load();
        Assert.True(load is { RecoveredFromBackup: true, IsUnconfirmed: true });
        Assert.NotNull(load.UnreadableKeptAt);
        Assert.Equal("older", NameOf(load));
        Storage().Confirm();

        var gone = Storage().Load(); // moved aside, and nothing was saved since
        Assert.True(gone is { RecoveredFromBackup: true, IsUnconfirmed: true, UnreadableKeptAt: null });
    }

    [Fact]
    public void A_backup_alone_that_is_unreadable_is_no_first_start()
    {
        File.WriteAllText(File_ + ".bak", "[");
        var load = Storage().Load();
        Assert.True(load is { IsFirstRun: false, IsUnconfirmed: true });
        Assert.NotNull(load.Error);
        Assert.Equal("[", File.ReadAllText(load.UnreadableKeptAt!)); // at a name no save uses
        Storage().Save(Bar("a"));
        Storage().Save(Bar("b"));
        Assert.Equal("[", File.ReadAllText(load.UnreadableKeptAt!));
    }

    [Fact]
    public void Both_unreadable_files_are_kept_and_named_over_restarts_and_saves()
    {
        File.WriteAllText(File_, "{ main");
        File.WriteAllText(File_ + ".bak", "{ backup");
        var load = Storage().Load();
        Assert.Empty(load.Layout.Items);
        Assert.Equal(["{ main", "{ backup"], load.UnreadableKeptAt!.Split('\n').Select(File.ReadAllText));

        // "No" and closed, twice: nothing was saved, and the mark still says where they are (L3).
        Assert.Equal(load.UnreadableKeptAt, Storage().Load().UnreadableKeptAt);
        Assert.Equal(load.UnreadableKeptAt, Storage().Load().UnreadableKeptAt);

        for (var i = 0; i < 3; i++)
        {
            Storage().Save(Bar($"new {i}"));
        }

        Assert.Equal(["{ main", "{ backup"], load.UnreadableKeptAt!.Split('\n').Select(File.ReadAllText));
        File.WriteAllText(File_, "{ again"); // and a later failure adds to it
        Assert.Equal(["{ main", "{ backup", "{ again"], Storage().Load().UnreadableKeptAt!.Split('\n').Select(File.ReadAllText));
    }

    [Fact]
    public void Nothing_saved_after_no_to_a_start_from_the_backup_still_names_the_unreadable_file()
    {
        TwoSaves();
        File.WriteAllText(File_, "{ no json");
        var kept = Storage().Load().UnreadableKeptAt;
        Assert.NotNull(kept);
        var again = Storage().Load(); // no Confirm in between
        Assert.True(again is { RecoveredFromBackup: true, IsUnconfirmed: true });
        Assert.Equal(kept, again.UnreadableKeptAt);
    }

    /// <summary>The user's "start without it": what they then do is saved beside the held file, which comes back untouched.</summary>
    [Fact]
    public void Started_without_a_held_file_the_bar_is_saved_beside_it_until_it_can_be_read()
    {
        TwoSaves();
        var backup = File.ReadAllText(File_ + ".bak");
        using (new FileStream(File_, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.True(Storage().Load() is { IsBusy: true } busy && busy.UnreadableKeptAt == File_);
            var storage = Storage();
            var load = storage.LoadAnyway();
            Assert.True(load is { IsBusy: false, IsUnconfirmed: true, RecoveredFromBackup: true });
            Assert.Equal(("older", storage.MeanwhilePath, File_), (NameOf(load), load.SavedBeside, load.UnreadableKeptAt));
            storage.Save(Bar("meanwhile 1"));
            storage.Save(Bar("meanwhile 2"));

            // A restart while it is still held goes on with that bar.
            var next = Storage().LoadAnyway();
            Assert.True(next is { IsFromMeanwhile: true, IsUnconfirmed: true });
            Assert.Equal("meanwhile 2", NameOf(next));
        }

        Assert.Equal(backup, File.ReadAllText(File_ + ".bak"));
        var back = Storage().Load();
        Assert.True(back is { IsUnconfirmed: false, IsMeanwhileInHistory: true, SavedBeside: null });
        Assert.Equal("newer", NameOf(back));
        Assert.Contains(Storage().History.List(), entry => Assert.Single(LayoutHistory.Read(entry.FilePath)!.Items).Name == "meanwhile 2");
        Assert.False(File.Exists(Storage().MeanwhilePath));
        Assert.False(Storage().Load().IsMeanwhileInHistory); // told once
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_bar_the_user_chose_takes_the_files_place_once_that_can_be_moved(bool savesAfterwards)
    {
        TwoSaves();
        LayoutStorage storage;
        using (new FileStream(File_, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            storage = Storage();
            storage.LoadAnyway();
            storage.Save(Bar("mine"));
            if (OperatingSystem.IsWindows())
            {
                storage.Confirm();
                storage.Save(Bar("mine too")); // still held, still saved
                var next = Storage().Load(); // and no question
                Assert.True(next is { IsUnconfirmed: false, IsBusy: false } && next.SavedBeside == storage.ChosenPath);
                Assert.Equal("mine too", NameOf(next));
            }
        }

        storage.Confirm();
        if (savesAfterwards)
        {
            storage.Save(Bar("mine too"));
            Assert.Equal("mine too", NameOf(Storage().Load()));
            Assert.Contains("mine too", File.ReadAllText(File_), StringComparison.Ordinal);
        }

        var load = Storage().Load();
        Assert.True(load is { IsUnconfirmed: false, SavedBeside: null });
        Assert.StartsWith("mine", NameOf(load), StringComparison.Ordinal);
        Assert.False(File.Exists(storage.ChosenPath));
        Assert.Contains("newer", File.ReadAllText(Assert.Single(Directory.GetFiles(_folder, "*.replaced-*"))), StringComparison.Ordinal);
    }

    /// <summary>A bad sector, or rights: no lock, so no question, and the good backup is the bar (review 85 L1).</summary>
    [Fact]
    public void A_file_that_can_never_be_read_costs_no_bar()
    {
        TwoSaves();
        if (OperatingSystem.IsWindows())
        {
            var file = new FileInfo(File_);
            var rights = file.GetAccessControl();
            rights.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                System.Security.Principal.WindowsIdentity.GetCurrent().User!, System.Security.AccessControl.FileSystemRights.ReadData, System.Security.AccessControl.AccessControlType.Deny));
            file.SetAccessControl(rights);
        }
        else
        {
            File.Delete(File_);
            File.CreateSymbolicLink(File_, "/proc/self/mem"); // reading it is an input/output error
        }

        var load = Storage().Load();
        Assert.True(load is { IsBusy: false, RecoveredFromBackup: true, IsUnconfirmed: true, SavedBeside: null });
        Assert.NotNull(load.Error);
        Assert.Equal("older", NameOf(load));
        Assert.Contains(".corrupt-", load.UnreadableKeptAt, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_file_another_program_holds_is_busy_and_nothing_takes_its_place(bool isBackup)
    {
        TwoSaves();
        if (isBackup)
        {
            File.WriteAllText(File_, "{ no json"); // and the backup, which would be needed, is held
        }

        var before = Directory.GetFileSystemEntries(_folder).Order();
        using (new FileStream(isBackup ? File_ + ".bak" : File_, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var busy = Storage().Load();
            Assert.True(busy is { IsBusy: true, RecoveredFromBackup: false, IsFirstRun: false, CorruptFileBackupPath: null });
            Assert.NotNull(busy.Error);
        }

        Assert.Equal(before, Directory.GetFileSystemEntries(_folder).Order());
        Assert.Equal(isBackup ? "older" : "newer", NameOf(Storage().Load()));
    }

    [Fact]
    public async Task A_file_held_only_for_a_moment_is_read_as_always()
    {
        TwoSaves();
        var held = new FileStream(File_, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var freeing = Task.Run(() =>
        {
            Thread.Sleep(300);
            held.Dispose();
        });
        var load = Storage(seconds: 30).Load();
        Assert.True(load is { IsBusy: false, IsUnconfirmed: false });
        Assert.Equal("newer", NameOf(load));
        await freeing;
    }

    [Fact]
    public void An_unreadable_file_that_cannot_be_moved_aside_keeps_the_good_backup()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // elsewhere an open file can be moved
        }

        TwoSaves();
        File.WriteAllText(File_, "{ no json");
        using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var storage = Storage();
            var load = storage.Load(); // no lock on reading it, so no question: the backup, saved beside
            Assert.True(load is { IsBusy: false, RecoveredFromBackup: true, IsUnconfirmed: true } && load.SavedBeside == storage.MeanwhilePath);
            storage.Save(Bar("meanwhile"));
            storage.Save(Bar("meanwhile"));
            Assert.Contains("older", File.ReadAllText(File_ + ".bak"), StringComparison.Ordinal);
        }

        var next = Storage().Load(); // now it can be moved: the bar used since takes its place, still held
        Assert.True(next is { IsFromMeanwhile: true, IsUnconfirmed: true, SavedBeside: null });
        Assert.Equal("meanwhile", NameOf(next));
        Assert.Equal("{ no json", File.ReadAllText(next.UnreadableKeptAt!));
    }

    [Fact]
    public void A_bar_brought_from_elsewhere_is_the_users_choice()
    {
        TwoSaves();
        var target = Path.Combine(_folder, "portable");
        Directory.CreateDirectory(target);
        var there = new LayoutStorage(Path.Combine(target, "layout.json"));
        File.WriteAllText(there.FilePath, "{ no json");
        Assert.True(there.Load().IsUnconfirmed);
        Assert.Null(DataImport.Run(_folder, target, "E:", DateTimeOffset.UnixEpoch).Problem);
        Assert.False(there.Load().IsUnconfirmed);
    }
}
