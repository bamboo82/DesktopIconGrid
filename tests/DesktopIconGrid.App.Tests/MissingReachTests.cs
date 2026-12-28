using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using DesktopIconGrid.Core;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.App.Tests;

/// <summary>
/// 0.20.0 plan 45 WP4: a tile grey for a letter without a drive (no I/O) and for a root that does not answer (a fake
/// drive table and fake looks); a click on it says so instead of opening Repair…, and goes on when the root answers.
/// </summary>
[Collection("Shared icon worker")]
public sealed class MissingReachTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dig-reach-").FullName;
    private readonly RecordingLauncher _launcher = new();
    private StorageKind _zIs = StorageKind.NoDrive;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>Z: has no drive, Y: is a slow drive, \\nas\share a share; C: is local and there.</summary>
    private (LauncherViewModel ViewModel, RecordingDialogs Dialogs) Create(RootLooks roots)
    {
        var model = new LauncherModel();
        model.Add(new ShortcutItem { Name = "C", Location = @"C:\c.exe" });
        model.Add(new ShortcutItem { Name = "Z", Location = @"Z:\Tools\z.exe" });
        model.Add(new ShortcutItem { Name = "Y", Location = @"Y:\Tools\y.exe" });
        model.Add(new ShortcutItem { Name = "N", Location = @"\\nas\share\n.exe" });
        model.Add(new ShortcutItem { Name = "S", Location = @"\\nas\share\Photos", OpenAsStack = true });
        var dialogs = new RecordingDialogs();
        var viewModel = new LauncherViewModel(
            model,
            new LayoutStorage(Path.Combine(_directory, "layout.json")),
            new NoIcons(),
            dialogs,
            _launcher,
            new ProcessTracker(Dispatcher.CurrentDispatcher, Path.Combine(_directory, "logs")),
            new SpecialIconRegistry([]),
            action => action(),
            isMissing: _ => false,
            storageOf: path => path[0] switch { 'Z' => _zIs, 'Y' => StorageKind.Slow, _ => StorageKind.Local },
            roots: roots);
        return (viewModel, dialogs);
    }

    private static ItemViewModel Tile(LauncherViewModel viewModel, string name) => viewModel.RootItems.Items.Single(item => item.Name == name);

    [Fact]
    public async Task A_letter_without_a_drive_is_grey_at_once_and_its_click_says_so_instead_of_Repair()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var roots = new RootLooks(_ => true, _ => true);
        var (viewModel, dialogs) = Create(roots);
        viewModel.RecheckMissing();
        await viewModel.MissingRechecked.WaitAsync(TimeSpan.FromSeconds(10));

        var z = Tile(viewModel, "Z");
        var noDrive = string.Format(Strings.Missing_NoDrive, "Z:");
        Assert.Equal(MissingState.NoDrive(@"Z:\"), z.Missing);
        Assert.True(z.IsMissing);
        Assert.EndsWith(noDrive, z.ToolTipText, StringComparison.Ordinal);
        Assert.DoesNotContain(Strings.Item_MissingHere, z.ToolTipText, StringComparison.Ordinal);
        Assert.True(z.CanRepair); // Repair… stays in the menu: the owner may really have moved it
        Assert.False(Tile(viewModel, "C").IsMissing);
        Assert.Equal(2, roots.Started); // Y:\ and \\nas\share\: no look for a letter without a drive
        Assert.False(roots.IsLooking(@"Z:\") || roots.Knows(@"Z:\", @"Z:\Tools\z.exe"));

        viewModel.Activate(z, null, ActivationModifiers.None);

        Assert.Empty(dialogs.RepairRequests);
        Assert.Empty(_launcher.Launches);
        Assert.Contains(dialogs.Shown, notice => notice.Title == "Z" && notice.Message == noDrive);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_letter_of_the_drive_list_is_offered_and_the_notices_click_connects_it_and_starts_the_tile(bool connects)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // 0.20.0 plan 52 WP4.
        var (viewModel, dialogs) = Create(new RootLooks(_ => true, _ => true));
        var mapping = Core.Drives.DriveMapping.Make('Z', @"\\nas\tools")!;
        var asked = 0;
        viewModel.MappedDrive = letter => letter == 'Z' ? mapping : null;
        viewModel.ConnectDrive = wanted =>
        {
            asked++;
            Assert.Equal(mapping, wanted);
            _zIs = connects ? StorageKind.Slow : StorageKind.NoDrive;
            return Task.FromResult(new Core.Drives.DriveResult(connects ? Core.Drives.DriveFailure.None : Core.Drives.DriveFailure.NoAnswer));
        };
        viewModel.RecheckMissing();
        await viewModel.MissingRechecked.WaitAsync(TimeSpan.FromSeconds(10));
        var z = Tile(viewModel, "Z");
        viewModel.Activate(z, null, ActivationModifiers.None);

        var offer = dialogs.Shown[^1];
        Assert.Equal(("Z", string.Format(Strings.Drives_Offer, "Z:"), NoticeTarget.ConnectDrive, z.Id.ToString()), (offer.Title, offer.Message, offer.Target, offer.Path));
        Assert.Equal(0, asked); // nothing before the click

        await viewModel.ConnectDriveThenStartAsync(offer.Path).WaitAsync(TimeSpan.FromSeconds(10));
        await viewModel.ClickLooked.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, asked);
        Assert.Equal(connects ? 1 : 0, _launcher.Launches.Count);
        Assert.Equal(!connects, z.IsMissing);
        if (!connects)
        {
            Assert.Equal((NoticeTarget.Drives, "Z"), (dialogs.Shown[^1].Target, dialogs.Shown[^1].Path));
        }

        await viewModel.ConnectDriveThenStartAsync(Guid.NewGuid().ToString()); // a tile that is gone
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task A_root_that_does_not_answer_is_grey_with_its_name_and_a_click_goes_on_once_it_answers()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var reachable = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"\\nas\share\" };
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new RootLooks(reachable.Contains, present.Contains, lookTime: TimeSpan.FromMilliseconds(500));

        // The new tiles' gathered look is held back, so "before the first look" does not race a slow runner (run 339:
        // building the bar took longer than the 250 ms gather there, and the look had greyed Y already).
        var savedGather = LauncherViewModel.SlowLookGather;
        LauncherViewModel.SlowLookGather = TimeSpan.FromMinutes(10);
        LauncherViewModel viewModel;
        RecordingDialogs dialogs;
        try
        {
            (viewModel, dialogs) = Create(roots);
        }
        finally
        {
            LauncherViewModel.SlowLookGather = savedGather;
        }

        // Until the first look ended nothing on slow storage is grey.
        Assert.False(Tile(viewModel, "Y").IsMissing || Tile(viewModel, "N").IsMissing || Tile(viewModel, "S").IsMissing);
        Assert.Equal(0, roots.Started);

        viewModel.RecheckMissing();
        await viewModel.MissingRechecked.WaitAsync(TimeSpan.FromSeconds(10));

        var y = Tile(viewModel, "Y");
        var n = Tile(viewModel, "N");
        var s = Tile(viewModel, "S");
        Assert.Equal(MissingState.NoReach(@"Y:\"), y.Missing);
        Assert.EndsWith(string.Format(Strings.Missing_NoReach, "Y:"), y.ToolTipText, StringComparison.Ordinal);
        Assert.Equal(MissingState.Gone, n.Missing); // the share answered, the program is not there: grey as before
        Assert.EndsWith(Strings.Item_MissingHere, n.ToolTipText, StringComparison.Ordinal);
        Assert.Equal(MissingState.Gone, s.Missing);
        Assert.EndsWith(Strings.Grid_Missing, s.ToolTipText, StringComparison.Ordinal);
        Assert.Equal(2, roots.Started); // one look a root: Y:\ and \\nas\share\

        // A click on Y: its root is looked at again (not here), still no answer: said, no Repair…, nothing started.
        viewModel.Activate(y, null, ActivationModifiers.None);
        await viewModel.ClickLooked.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(3, roots.Started);
        Assert.Contains(dialogs.Shown, notice => notice.Title == "Y" && notice.Message == string.Format(Strings.Missing_NoReach, "Y:"));
        Assert.Empty(dialogs.RepairRequests);
        Assert.Empty(_launcher.Launches);

        // N and S answered without their target: Repair… for a shortcut, the stack's own notice for a stack.
        viewModel.Activate(n, null, ActivationModifiers.None);
        await viewModel.ClickLooked.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(["N"], dialogs.RepairRequests);
        viewModel.Activate(s, null, ActivationModifiers.None);
        await viewModel.ClickLooked.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains(dialogs.Shown, notice => notice.Title == "S" && notice.Message == string.Format(Strings.Stack_MissingHere, @"\\nas\share\Photos"));
        Assert.Empty(_launcher.Launches);

        // Y's drive answers now and the program is there: the same click goes on and starts it.
        reachable.Add(@"Y:\");
        present.Add(@"Y:\Tools\y.exe");
        viewModel.Activate(y, null, ActivationModifiers.None);
        await viewModel.ClickLooked.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(y.IsMissing);
        Assert.Equal([(@"Y:\Tools\y.exe", false)], _launcher.Launches);
    }

    [Fact]
    public async Task A_root_that_hangs_holds_nothing_up_and_is_not_looked_at_again_while_it_hangs()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var release = new ManualResetEventSlim(false);
        var roots = new RootLooks(root => root.StartsWith(@"\\", StringComparison.Ordinal) || release.Wait(TimeSpan.FromSeconds(30)), _ => true); // 2 s a look
        try
        {
            var (viewModel, dialogs) = Create(roots);

            var watch = Stopwatch.StartNew();
            viewModel.RecheckMissing();
            Assert.True(watch.ElapsedMilliseconds < 1000, $"the re-check held the bar for {watch.ElapsedMilliseconds} ms");
            await viewModel.MissingRechecked.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(8)); // its 2 s, not the hang's 30 s

            var y = Tile(viewModel, "Y");
            Assert.Equal(MissingState.NoReach(@"Y:\"), y.Missing);
            Assert.False(Tile(viewModel, "N").IsMissing);
            Assert.True(roots.IsLooking(@"Y:\"));
            var started = roots.Started;

            // A click while it hangs: no new look, and it says so at once.
            watch.Restart();
            viewModel.Activate(y, null, ActivationModifiers.None);
            await viewModel.ClickLooked.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(watch.ElapsedMilliseconds < 1000, $"the click waited {watch.ElapsedMilliseconds} ms for a look that hangs");
            Assert.Equal(started, roots.Started);
            Assert.Contains(dialogs.Shown, notice => notice.Title == "Y" && notice.Message == string.Format(Strings.Missing_NoReach, "Y:"));
            Assert.Empty(_launcher.Launches);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task A_root_that_answers_after_its_time_that_it_is_there_turns_its_tiles_back_without_a_new_look()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Review 67 B1: a disk waking from sleep answers after its 2 s; its tiles do not stay grey for the minute.
        using var release = new ManualResetEventSlim(false);
        var roots = new RootLooks(
            root => root.StartsWith(@"\\", StringComparison.Ordinal) || release.Wait(TimeSpan.FromSeconds(30)),
            _ => true,
            lookTime: TimeSpan.FromMilliseconds(300));
        try
        {
            var (viewModel, _) = Create(roots);
            viewModel.RecheckMissing();
            await viewModel.MissingRechecked.WaitAsync(TimeSpan.FromSeconds(10));
            var y = Tile(viewModel, "Y");
            Assert.Equal(MissingState.NoReach(@"Y:\"), y.Missing);
            var started = roots.Started;

            release.Set(); // it answers at last: the root is there
            for (var i = 0; i < 200 && y.Missing != MissingState.None; i++)
            {
                await Task.Delay(50);
            }

            await viewModel.LateLooked.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(MissingState.None, y.Missing);
            Assert.False(y.IsMissing);
            Assert.Equal(started, roots.Started); // what the late look found, no new one
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task The_network_changing_looks_at_the_roots_again_after_five_seconds()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var saved = LauncherViewModel.AfterAddressChange;
        LauncherViewModel.AfterAddressChange = TimeSpan.FromMilliseconds(100);
        try
        {
            var roots = new RootLooks(_ => true, _ => true);
            var (viewModel, _) = Create(roots);
            viewModel.RecheckMissing();
            await viewModel.MissingRechecked.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(2, roots.Started);

            viewModel.RecheckMissing(); // within the minute: no new look
            await viewModel.MissingRechecked.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(2, roots.Started);

            viewModel.AddressesChanged();
            viewModel.AddressesChanged(); // several at once: one round of looks
            Assert.True(SpinWait.SpinUntil(() => roots.Started == 4, TimeSpan.FromSeconds(10)), $"{roots.Started} looks");
            await Task.Delay(300);
            Assert.Equal(4, roots.Started);
        }
        finally
        {
            LauncherViewModel.AfterAddressChange = saved;
        }
    }
}
