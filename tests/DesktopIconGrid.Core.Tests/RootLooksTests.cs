using System.Diagnostics;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Core.Tests;

/// <summary>
/// 0.20.0 plan 45 WP4: where a path lives (no I/O), and the looks at slow storage's roots: off the caller's thread, one
/// at a time a root, 2 s each, a hanging one not repeated, at most once a minute unless a click or the network asks.
/// </summary>
public class RootLooksTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(@"E:\Tools\app.exe", @"E:\")]
    [InlineData("e:/Tools/app.exe", @"E:\")]
    [InlineData(@"\\nas\photos\2026\a.jpg", @"\\nas\photos\")]
    [InlineData(@"\\nas\photos", @"\\nas\photos\")]
    [InlineData(@"\\nas", null)]
    [InlineData(@"\\nas\", null)]
    [InlineData(@"\\?\C:\Tools\app.exe", null)]
    [InlineData(@"\\.\pipe\x", null)]
    [InlineData("notepad.exe", null)]
    [InlineData("", null)]
    public void A_root_is_a_drive_or_a_share(string path, string? root) => Assert.Equal(root, LocationProbe.RootOf(path));

    [Fact]
    public void Where_a_path_lives_comes_from_the_drive_table_and_a_unc_path_is_slow()
    {
        var asked = new List<string>();
        StorageKind Table(string path)
        {
            asked.Add(path);
            return path[0] switch { 'C' => StorageKind.Local, 'Z' => StorageKind.NoDrive, _ => StorageKind.Slow };
        }

        Assert.Equal((StorageKind.Local, @"C:\a.exe", @"C:\"), LocationProbe.Classify(new ShortcutItem { Location = @"C:\a.exe" }, Table));
        Assert.Equal((StorageKind.NoDrive, @"Z:\b\c.exe", @"Z:\"), LocationProbe.Classify(new ShortcutItem { Location = "\"Z:\\b\\c.exe\"" }, Table));
        Assert.Equal((StorageKind.Slow, @"E:\d.exe", @"E:\"), LocationProbe.Classify(new ShortcutItem { Location = @"E:\d.exe" }, Table));
        Assert.Equal((StorageKind.Slow, @"\\nas\share\e.exe", @"\\nas\share\"), LocationProbe.Classify(new ShortcutItem { Location = @"\\nas\share\e.exe" }, Table));
        Assert.Equal((StorageKind.None, null, null), LocationProbe.Classify(new ShortcutItem { Location = "notepad.exe" }, Table));
        Assert.Equal((StorageKind.None, null, null), LocationProbe.Classify(new ShortcutItem { Location = "https://example.org" }, Table));
        Assert.Equal((StorageKind.None, null, null), LocationProbe.Classify(new ShortcutItem { Location = "shell:Downloads" }, Table));
        Assert.DoesNotContain(asked, path => path.StartsWith(@"\\", StringComparison.Ordinal)); // a share needs no table
    }

    [Fact]
    public void A_root_is_shown_as_its_drive_or_its_share()
    {
        Assert.Equal("E:", MissingState.NoDrive(@"E:\").Shown);
        Assert.Equal(@"\\nas\photos", MissingState.NoReach(@"\\nas\photos\").Shown);
        Assert.Equal(string.Empty, MissingState.Gone.Shown);
        Assert.False(MissingState.None.IsMissing);
        Assert.True(MissingState.Gone.IsMissing && MissingState.NoDrive(@"E:\").IsMissing && MissingState.NoReach(@"E:\").IsMissing);
    }

    [Fact]
    public async Task Nothing_is_said_until_a_look_ended_then_what_it_found()
    {
        var there = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"\\nas\share\", @"\\nas\share\a.exe" };
        var looks = new RootLooks(there.Contains, there.Contains, () => T0);
        var root = @"\\nas\share\";

        Assert.Equal(MissingState.None, looks.StateOf(root, @"\\nas\share\a.exe"));
        Assert.False(looks.Knows(root, @"\\nas\share\a.exe"));

        await looks.LookAsync([(root, @"\\nas\share\a.exe"), (root, @"\\nas\share\b.exe")]);

        Assert.Equal(MissingState.None, looks.StateOf(root, @"\\nas\share\a.exe"));
        Assert.Equal(MissingState.Gone, looks.StateOf(root, @"\\NAS\share\B.exe")); // as Windows compares paths
        Assert.Equal(MissingState.None, looks.StateOf(root, @"\\nas\share\c.exe")); // not asked: nothing said
        Assert.False(looks.Knows(root, @"\\nas\share\c.exe"));

        var away = new RootLooks(_ => false, _ => true, () => T0);
        await away.LookAsync([(@"E:\", @"E:\a.exe")]);
        Assert.Equal(MissingState.NoReach(@"E:\"), away.StateOf(@"E:\", @"E:\a.exe"));
        Assert.Equal(MissingState.NoReach(@"E:\"), away.StateOf(@"E:\", @"E:\never asked.exe")); // the root is what is not there
        Assert.True(away.Knows(@"E:\", @"E:\never asked.exe"));
    }

    [Fact]
    public async Task A_look_runs_on_a_thread_of_its_own_and_one_that_fails_is_not_reachable()
    {
        var caller = Environment.CurrentManagedThreadId;
        var on = -1;
        var looks = new RootLooks(
            _ =>
            {
                on = Environment.CurrentManagedThreadId;
                throw new IOException("the network name is no longer available");
            },
            _ => true,
            () => T0);

        await looks.LookAsync([(@"\\nas\share\", @"\\nas\share\a.exe")]);

        Assert.NotEqual(-1, on);
        Assert.NotEqual(caller, on);
        Assert.Equal(MissingState.NoReach(@"\\nas\share\"), looks.StateOf(@"\\nas\share\", @"\\nas\share\a.exe"));
        Assert.False(looks.IsLooking(@"\\nas\share\"));
    }

    [Fact]
    public async Task A_look_that_hangs_is_not_reachable_after_its_time_and_no_second_look_starts_while_it_hangs()
    {
        using var release = new ManualResetEventSlim(false);
        var root = @"\\dead\share\";
        var path = @"\\dead\share\a.exe";
        var answer = false;
        var looks = new RootLooks(
            _ =>
            {
                release.Wait(TimeSpan.FromSeconds(30));
                return answer;
            },
            _ => true,
            () => T0,
            TimeSpan.FromMilliseconds(200));

        // Nothing blocks the caller: with a minute for the look, the call is back while its wait is still open.
        var patient = new RootLooks(_ => release.Wait(TimeSpan.FromSeconds(30)), _ => true, () => T0, TimeSpan.FromMinutes(1));
        Assert.False(patient.LookAsync([(root, path)]).IsCompleted, "the caller waited for the look");
        Assert.True(patient.IsLooking(root));

        var watch = Stopwatch.StartNew();
        var first = looks.LookAsync([(root, path)]);
        await first.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(5)); // its time, not the hang's

        Assert.Equal(MissingState.NoReach(root), looks.StateOf(root, path));
        Assert.True(looks.IsLooking(root));
        Assert.Equal(1, looks.Started);

        // A click while it hangs: no second look, and nothing to wait for.
        Assert.True(looks.LookAsync([(root, path)], force: true).IsCompletedSuccessfully, "a hanging look was waited for again");
        Assert.Equal(1, looks.Started);
        Assert.Equal(MissingState.NoReach(root), looks.StateOf(root, path));

        // It returns at last saying the root is not there: nothing changes, and a new look may start.
        answer = false;
        release.Set();
        Assert.True(SpinWait.SpinUntil(() => !looks.IsLooking(root), TimeSpan.FromSeconds(10)));
        Assert.Equal(MissingState.NoReach(root), looks.StateOf(root, path));
        answer = true;
        await looks.LookAsync([(root, path)], force: true).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, looks.Started);
        Assert.Equal(MissingState.None, looks.StateOf(root, path));
    }

    [Fact]
    public async Task A_look_that_answers_after_3_times_its_time_that_the_root_is_there_is_taken_and_said_once()
    {
        // Review 67 B1: a NAS or a disk waking from sleep answers after 3–10 s; its tiles should not stay grey a minute.
        using var release = new ManualResetEventSlim(false);
        var root = @"\\nas\share\";
        var watch = Stopwatch.StartNew();
        var looks = new RootLooks(
            _ =>
            {
                release.Wait(TimeSpan.FromSeconds(30));
                return true;
            },
            path => !path.EndsWith("gone.exe", StringComparison.Ordinal),
            () => T0,
            TimeSpan.FromMilliseconds(200));
        var changed = new List<string>();
        looks.Changed += (_, which) =>
        {
            lock (changed)
            {
                changed.Add(which);
            }
        };

        await looks.LookAsync([(root, root + "a.exe"), (root, root + "gone.exe")]).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(MissingState.NoReach(root), looks.StateOf(root, root + "a.exe")); // its time ran out first
        lock (changed)
        {
            Assert.Empty(changed);
        }

        await Task.Delay(TimeSpan.FromMilliseconds(600) - watch.Elapsed is { Ticks: > 0 } rest ? rest : TimeSpan.Zero);
        release.Set(); // it answers after 3 × its 200 ms
        Assert.True(SpinWait.SpinUntil(() => !looks.IsLooking(root), TimeSpan.FromSeconds(10)));
        Assert.Equal(MissingState.None, looks.StateOf(root, root + "a.exe"));
        Assert.Equal(MissingState.Gone, looks.StateOf(root, root + "gone.exe")); // the paths it found, too
        Assert.True(looks.Knows(root, root + "gone.exe"));
        await Task.Delay(100);
        lock (changed)
        {
            Assert.Equal([root], changed); // once
        }

        Assert.Equal(1, looks.Started);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_late_failure_changes_nothing_and_its_exception_is_read(bool late)
    {
        // Review 67 B2: a look that fails otherwise than by I/O, in its time or after it, never leaves an exception
        // nobody read for the finaliser.
        var token = "not I/O " + Guid.NewGuid();
        var unobserved = 0;
        EventHandler<UnobservedTaskExceptionEventArgs> seen = (_, e) =>
        {
            if (e.Exception.Flatten().InnerExceptions.Any(ex => ex.Message == token))
            {
                Interlocked.Increment(ref unobserved);
            }
        };
        TaskScheduler.UnobservedTaskException += seen;
        try
        {
            await FailOnce(late, token);
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Assert.Equal(0, Volatile.Read(ref unobserved));
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= seen;
        }
    }

    /// <summary>A look of E:\ that throws <paramref name="token"/>, after its time or in it; nothing of it is kept here.</summary>
    private static async Task FailOnce(bool late, string token)
    {
        using var release = new ManualResetEventSlim(!late);
        var root = @"E:\";
        var looks = new RootLooks(
            _ =>
            {
                release.Wait(TimeSpan.FromSeconds(30));
                throw new InvalidOperationException(token);
            },
            _ => true,
            () => T0,
            TimeSpan.FromMilliseconds(late ? 100 : 5000));
        var changed = 0;
        looks.Changed += (_, _) => Interlocked.Increment(ref changed);

        await looks.LookAsync([(root, root + "a.exe")]).WaitAsync(TimeSpan.FromSeconds(10));
        release.Set();
        Assert.True(SpinWait.SpinUntil(() => !looks.IsLooking(root), TimeSpan.FromSeconds(10)));
        Assert.Equal(MissingState.NoReach(root), looks.StateOf(root, root + "a.exe"));
        Assert.Equal(0, Volatile.Read(ref changed));
    }

    [Fact]
    public async Task A_late_not_there_changes_nothing()
    {
        using var release = new ManualResetEventSlim(false);
        var root = @"\\nas\share\";
        var looks = new RootLooks(_ => !release.Wait(TimeSpan.FromSeconds(30)), _ => true, () => T0, TimeSpan.FromMilliseconds(100));
        var changed = 0;
        looks.Changed += (_, _) => Interlocked.Increment(ref changed);
        await looks.LookAsync([(root, root + "a.exe")]).WaitAsync(TimeSpan.FromSeconds(10));

        release.Set(); // returns false: not there
        Assert.True(SpinWait.SpinUntil(() => !looks.IsLooking(root), TimeSpan.FromSeconds(10)));
        Assert.Equal(MissingState.NoReach(root), looks.StateOf(root, root + "a.exe"));
        Assert.Equal(0, Volatile.Read(ref changed));
    }

    [Fact]
    public async Task A_late_answer_of_a_drive_that_went_meanwhile_is_not_taken()
    {
        using var release = new ManualResetEventSlim(false);
        var root = @"F:\";
        var looks = new RootLooks(_ => release.Wait(TimeSpan.FromSeconds(30)), _ => true, () => T0, TimeSpan.FromMilliseconds(100));
        var changed = 0;
        looks.Changed += (_, _) => Interlocked.Increment(ref changed);
        await looks.LookAsync([(root, root + "a.exe")]).WaitAsync(TimeSpan.FromSeconds(10));

        looks.Forget(root); // the stick was pulled while its look hung
        release.Set();
        Assert.True(SpinWait.SpinUntil(() => !looks.IsLooking(root), TimeSpan.FromSeconds(10)));
        Assert.Equal(MissingState.None, looks.StateOf(root, root + "a.exe"));
        Assert.False(looks.Knows(root, root + "a.exe"));
        Assert.Equal(0, Volatile.Read(ref changed));
    }

    [Fact]
    public async Task A_look_within_its_time_is_waited_for_by_a_second_ask()
    {
        using var release = new ManualResetEventSlim(false);
        var looks = new RootLooks(_ => release.Wait(TimeSpan.FromSeconds(30)), _ => false, () => T0, TimeSpan.FromSeconds(10));
        var first = looks.LookAsync([(@"E:\", @"E:\a.exe")]);
        var second = looks.LookAsync([(@"E:\", @"E:\a.exe")], force: true);
        Assert.False(second.IsCompleted);

        release.Set();
        await second.WaitAsync(TimeSpan.FromSeconds(10));
        await first.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, looks.Started);
        Assert.Equal(MissingState.Gone, looks.StateOf(@"E:\", @"E:\a.exe"));
    }

    [Fact]
    public async Task A_root_is_looked_at_again_at_most_once_a_minute_unless_a_click_or_the_network_asks()
    {
        var now = T0;
        var looks = new RootLooks(_ => true, _ => true, () => now);
        (string, string)[] wanted = [(@"E:\", @"E:\a.exe"), (@"\\nas\share\", @"\\nas\share\b.exe")];

        await looks.LookAsync(wanted);
        Assert.Equal(2, looks.Started); // one look a root

        now = T0.AddSeconds(59);
        await looks.LookAsync(wanted);
        Assert.Equal(2, looks.Started);

        now = T0.AddSeconds(60);
        await looks.LookAsync(wanted);
        Assert.Equal(4, looks.Started);

        now = T0.AddSeconds(61);
        await looks.LookAsync([(@"E:\", @"E:\a.exe")], force: true); // a click
        Assert.Equal(5, looks.Started);

        now = T0.AddSeconds(62);
        await looks.LookAsync(wanted);
        Assert.Equal(5, looks.Started);
        looks.MakeDue(); // the network's addresses changed
        await looks.LookAsync(wanted);
        Assert.Equal(7, looks.Started);
        await looks.LookAsync(wanted);
        Assert.Equal(7, looks.Started); // made due once

        now = T0.AddHours(-1); // a clock set back does not hold a root
        await looks.LookAsync([(@"E:\", @"E:\a.exe")]);
        Assert.Equal(8, looks.Started);
    }

    [Fact]
    public async Task A_drive_that_went_is_forgotten_and_looked_at_at_once_when_it_is_back()
    {
        var now = T0;
        var there = true;
        var looks = new RootLooks(_ => there, _ => true, () => now);

        await looks.LookAsync([(@"F:\", @"F:\a.exe")]);
        Assert.Equal(MissingState.None, looks.StateOf(@"F:\", @"F:\a.exe"));

        looks.Forget(@"F:\"); // the stick was pulled: its letter has no drive now
        Assert.Equal(MissingState.None, looks.StateOf(@"F:\", @"F:\a.exe"));
        Assert.False(looks.Knows(@"F:\", @"F:\a.exe"));

        now = T0.AddSeconds(5);
        there = false;
        await looks.LookAsync([(@"F:\", @"F:\a.exe")]); // back within the minute: looked at all the same
        Assert.Equal(2, looks.Started);
        Assert.Equal(MissingState.NoReach(@"F:\"), looks.StateOf(@"F:\", @"F:\a.exe"));
    }
}
