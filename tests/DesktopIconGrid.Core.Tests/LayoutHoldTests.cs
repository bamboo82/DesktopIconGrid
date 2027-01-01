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
        Assert.Equal("[", File.ReadAllText(File_ + ".bak"));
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
            Assert.True(Storage().Load().IsBusy);
        }

        Assert.Equal("older", NameOf(Storage().Load()));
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
