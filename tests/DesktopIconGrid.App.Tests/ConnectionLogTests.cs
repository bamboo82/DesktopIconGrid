using System.IO;
using System.Windows.Threading;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>The direct connection's actions as a test gives them (0.19.0 plan 47).</summary>
internal sealed class FakeDirect : IDirectActions
{
    public event EventHandler? CheckingChanged;

    public bool IsChecking { get; set; }

    public Dictionary<string, DirectStatus> Statuses { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<IReadOnlyList<string>> Retried { get; } = [];

    public List<IReadOnlyList<string>> Checked { get; } = [];

    public DirectStatus StatusOf(string id) => Statuses.TryGetValue(id, out var status) ? status : new DirectStatus(null, false, null);

    public void RetryNow(IEnumerable<string> ids) => Retried.Add(ids.ToList());

    public Task<bool> CheckAsync(IEnumerable<string> ids)
    {
        Checked.Add(ids.ToList());
        return Task.FromResult(true);
    }

    public void SetChecking(bool checking)
    {
        IsChecking = checking;
        CheckingChanged?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>0.19.0 plan 47 W2 and W3: the map's buttons and offline word, the log's filter, the Computer window's button, the engine's steps.</summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class ConnectionLogTests(WpfThread wpf)
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("Map", TimeSpan.FromHours(8), "Map", "Map");

    private static readonly DateTimeOffset Now = new(2026, 12, 10, 15, 0, 0, TimeSpan.FromHours(8));

    private static (FakeNeighbors Neighbors, FakeDirect Direct, NeighborMapViewModel Map, List<string?> Opened) MapWithTwo()
    {
        var neighbors = new FakeNeighbors { DirectIsOn = true };
        neighbors.List.Add(FakeNeighbors.Card('a', "Desk", Now, "10.0.0.2"));
        neighbors.List.Add(FakeNeighbors.Card('b', "Laptop", Now));
        var direct = new FakeDirect();
        var opened = new List<string?>();
        var map = new NeighborMapViewModel(neighbors, () => Now, Zone) { Direct = direct, OpenLog = opened.Add };
        return (neighbors, direct, map, opened);
    }

    [Fact]
    public async Task Check_and_retry_act_on_the_selected_PC_or_on_every_PC_listed_and_the_log_opens_on_what_was_checked()
    {
        var (_, direct, map, opened) = MapWithTwo();
        using (map)
        {
            Assert.True(map.CanCheck && map.CanRetry && map.CanOpenLog);
            Assert.Equal(Strings.Neighbors_CheckToolTip, map.CheckToolTip);

            map.RetryNow();
            await map.CheckAsync();
            Assert.Equal([FakeNeighbors.Id('a'), FakeNeighbors.Id('b')], direct.Retried[0]);
            Assert.Equal([FakeNeighbors.Id('a'), FakeNeighbors.Id('b')], direct.Checked[0]);
            Assert.Equal([null], opened); // every PC's lines

            map.SelectedRow = map.Rows[1];
            map.RetryNow();
            await map.CheckAsync();
            Assert.Equal([FakeNeighbors.Id('b')], direct.Retried[1]);
            Assert.Equal([FakeNeighbors.Id('b')], direct.Checked[1]);
            Assert.Equal(FakeNeighbors.Id('b'), opened[1]); // that PC's lines

            map.OpenConnectionLog();
            map.OpenConnectionLog(map.Rows[0]);
            Assert.Equal([null, FakeNeighbors.Id('b'), null, FakeNeighbors.Id('a')], opened);

            direct.SetChecking(true); // greyed while a check runs
            Assert.False(map.CanCheck);
            await map.CheckAsync();
            Assert.Equal(2, direct.Checked.Count);
            direct.SetChecking(false);
            Assert.True(map.CanCheck);
        }
    }

    [Fact]
    public void Check_and_retry_are_greyed_with_why_while_the_connection_is_off_and_the_log_is_not()
    {
        var (neighbors, direct, map, opened) = MapWithTwo();
        using (map)
        {
            neighbors.DirectIsOn = false;
            neighbors.RaiseOnline();
            Assert.False(map.CanCheck || map.CanRetry);
            Assert.True(map.CanOpenLog); // W2.2
            Assert.Equal(Strings.Neighbors_DirectOffHint, map.CheckToolTip);
            Assert.Equal(Strings.Neighbors_DirectOffHint, map.RetryToolTip);
            map.RetryNow();
            Assert.Empty(direct.Retried);
            map.OpenConnectionLog();
            Assert.Equal([null], opened);
        }
    }

    [Fact]
    public void The_offline_word_tells_the_next_try_or_the_wait_and_the_logs_last_reason()
    {
        var (neighbors, direct, map, _) = MapWithTwo();
        using (map)
        {
            var due = new DateTimeOffset(2026, 12, 10, 11, 12, 3, TimeSpan.Zero);
            direct.Statuses[FakeNeighbors.Id('a')] = new DirectStatus(due, false, "try 3: did not answer within 2 min: the offer was taken but no answer came back");
            direct.Statuses[FakeNeighbors.Id('b')] = new DirectStatus(null, true, null);
            neighbors.RaiseOnline();

            Assert.Equal(
                string.Format(Strings.Neighbors_StateDetail, Strings.Neighbors_Offline, string.Format(Strings.Neighbors_NextTry, DirectStory.Clock(due)))
                + Environment.NewLine + "try 3: did not answer within 2 min: the offer was taken but no answer came back",
                map.Rows[0].StateToolTip);
            Assert.Equal(string.Format(Strings.Neighbors_StateDetail, Strings.Neighbors_Offline, Strings.Neighbors_WaitsForOffer), map.Rows[1].StateToolTip);

            // Asked again each time it opens: what the connection says now.
            direct.Statuses[FakeNeighbors.Id('b')] = new DirectStatus(null, true, "try 1 ended: its card is gone");
            Assert.EndsWith("try 1 ended: its card is gone", map.Rows[1].StateToolTip);

            neighbors.Online.Add(FakeNeighbors.Id('a'));
            neighbors.RaiseOnline();
            Assert.Null(map.Rows[0].StateToolTip); // online: no tooltip on the word
            neighbors.DirectIsOn = false;
            neighbors.RaiseOnline();
            Assert.Null(map.Rows[1].StateToolTip);
        }
    }

    [Fact]
    public void The_log_opens_on_one_category_and_a_text_following_the_newest_and_Reset_gives_it_all()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var log = new AppLog();
            log.Info("Sync", "Saved");
            log.Info("Direct", "PP1 (e48334aa): try 1: offer written to the sync place (session 1a2b3c4d)");
            log.Info("Direct", "Desk (11111111): waits for its offer");
            using var view = new AppLogViewModel(log, Dispatcher.CurrentDispatcher) { FollowTail = false };
            var appended = 0;
            view.Appended += (_, _) => appended++;

            view.FilterTo("Direct", "e48334aa");
            Assert.Equal(["PP1 (e48334aa): try 1: offer written to the sync place (session 1a2b3c4d)"], view.Visible.Select(row => row.Message));
            Assert.Equal(("Direct", "e48334aa"), (view.Category, view.FilterText));
            Assert.True(view.FollowTail);
            Assert.Equal(1, appended);

            view.FilterTo("Direct", null);
            Assert.Equal(2, view.Visible.Count);
            view.ResetFilters();
            Assert.Equal(3, view.Visible.Count);

            view.FilterTo("Brand new", null); // a category with no line yet is shown in the box all the same
            Assert.Contains("Brand new", view.Categories);
            Assert.Empty(view.Visible);
        });
    }

    [Fact]
    public void The_Computer_window_has_Connection_log_left_of_Copy_for_another_PC_only()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var opened = new List<string?>();
            var card = FakeNeighbors.Card('a', "Desk", Now, "10.0.0.2");
            var window = new ComputerWindow("Desk", new ComputerView(card, false, false, Online: false), DateTimeOffset.Now, TimeZoneInfo.Local, null, card.Id, opened.Add);
            try
            {
                window.Show();
                Assert.True(window.ConnectionLogButton.IsVisible);
                Assert.True(window.ConnectionLogButton.TranslatePoint(default, window.CopyButton).X < 0); // at the left of Copy
                window.ConnectionLogButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal([card.Id], opened);
                Assert.True(window.ConnectionLogButton.TranslatePoint(new System.Windows.Point(window.ConnectionLogButton.ActualWidth, 0), window.CloseButton).X <= 0, "the buttons overlap");
            }
            finally
            {
                window.Close();
            }

            window = new ComputerWindow("STUDY", new ComputerView(new NeighborCard(FakeNeighbors.Id('0'), "STUDY", [], null), true, false), DateTimeOffset.Now, TimeZoneInfo.Local, null, FakeNeighbors.Id('0'), opened.Add);
            try
            {
                window.Show();
                Assert.False(window.ConnectionLogButton.IsVisible); // this PC has no connection to itself
            }
            finally
            {
                window.Close();
            }

            window = new ComputerWindow("Desk", new ComputerView(card, false, false), DateTimeOffset.Now, TimeZoneInfo.Local, null, card.Id);
            try
            {
                window.Show();
                Assert.False(window.ConnectionLogButton.IsVisible); // nothing to open it with
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task Two_links_tell_their_steps_in_order_and_only_the_other_end_says_it_was_closed_there()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var offerer = new PeerLink(new PeerLinkOptions(null));
        using var answerer = new PeerLink(new PeerLinkOptions(null));
        var offererSteps = new List<PeerLinkStep>();
        var answererSteps = new List<PeerLinkStep>();
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answererClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        offerer.StepTaken += (_, step) => { lock (offererSteps) { offererSteps.Add(step); } };
        answerer.StepTaken += (_, step) => { lock (answererSteps) { answererSteps.Add(step); } };
        answerer.Opened += (_, _) => opened.TrySetResult();
        answerer.Closed += (_, _) => answererClosed.TrySetResult();

        var offer = await offerer.OfferAsync(CancellationToken.None);
        var answer = await answerer.AnswerAsync(offer, CancellationToken.None);
        offerer.TakeAnswer(answer);
        await opened.Task.WaitAsync(TimeSpan.FromSeconds(20));
        offerer.Close();
        await answererClosed.Task.WaitAsync(TimeSpan.FromSeconds(45));

        List<PeerLinkStepKind> Kinds(List<PeerLinkStep> steps)
        {
            lock (steps)
            {
                return steps.Where(step => step.Kind is not (PeerLinkStepKind.State or PeerLinkStepKind.Address)).Select(step => step.Kind).ToList();
            }
        }

        var gathered = offererSteps.First(step => step.Kind == PeerLinkStepKind.Gathered);
        Assert.True(gathered.OnThisNetwork > 0);
        Assert.Equal(0, gathered.FromStun + gathered.Relayed);
        Assert.Equal(gathered.OnThisNetwork, offererSteps.Count(step => step.Kind == PeerLinkStepKind.Address)); // each at Debug
        Assert.DoesNotContain(PeerLinkStepKind.StunNoAnswer, Kinds(offererSteps)); // none was asked
        Assert.Equal([PeerLinkStepKind.Gathered, PeerLinkStepKind.Checking, PeerLinkStepKind.Connected], Kinds(offererSteps).Where(kind => kind != PeerLinkStepKind.Gathering).Take(3));
        var connected = answererSteps.First(step => step.Kind == PeerLinkStepKind.Connected);
        Assert.True(connected.SameNetwork);
        Assert.False(string.IsNullOrEmpty(connected.Local) || string.IsNullOrEmpty(connected.Remote));
        Assert.DoesNotContain(PeerLinkStepKind.ClosedThere, Kinds(offererSteps)); // closed here: no step of its own
        Assert.Equal(PeerLinkStepKind.ClosedThere, Kinds(answererSteps).Last());
        Assert.All(offererSteps.Concat(answererSteps), step => Assert.DoesNotContain("fingerprint", step.Text ?? string.Empty, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_STUN_server_that_does_not_answer_is_told_when_gathering_ends()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // An address of the documentation range: nothing answers there, so gathering runs out its time.
        using var link = new PeerLink(new PeerLinkOptions("192.0.2.1:3478") { GatherTimeout = TimeSpan.FromSeconds(1) });
        var steps = new List<PeerLinkStep>();
        link.StepTaken += (_, step) => { lock (steps) { steps.Add(step); } };
        await link.OfferAsync(CancellationToken.None);

        lock (steps)
        {
            var gathered = Assert.Single(steps, step => step.Kind == PeerLinkStepKind.Gathered);
            Assert.Equal(0, gathered.FromStun);
            Assert.Contains(steps, step => step.Kind == PeerLinkStepKind.StunNoAnswer);
        }
    }

    /// <summary>A plugin's lines are in a log of their own (0.21.0 plan 56): shown with the others, and pushing out none of them.</summary>
    [Fact]
    public void A_log_beside_the_bars_is_shown_with_it_and_has_room_of_its_own()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Directory.CreateTempSubdirectory("dig-log-").FullName;
        try
        {
            wpf.Invoke(() =>
            {
                var log = new AppLog(20);
                log.AttachFile(Path.Combine(folder, "app.log"));
                var early = new AppLog(10);
                log.AddBeside(early);
                early.Info("Plugin a", "plugin> first");
                log.Info("Sync", "the bar's own");
                using var view = new AppLogViewModel(log, Dispatcher.CurrentDispatcher);
                Assert.Equal(["plugin> first", "the bar's own"], view.Visible.Select(row => row.Message));

                var late = new AppLog(10);
                late.AttachFile(Path.Combine(folder, "plugins", "b", "plugin.log"));
                log.AddBeside(late);
                for (var i = 0; i < 50; i++)
                {
                    late.Warning("Plugin b", $"plugin> {i}");
                }

                log.Warning("Plugin b", "what the bar says of it");
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal(13, view.Visible.Count); // of the late one the last ten, each once
                Assert.Contains("the bar's own", view.Visible.Select(row => row.Message));
                Assert.Equal(log.FilePath, view.FilePath);

                view.Category = "Plugin b";
                Assert.Equal(11, view.Visible.Count);
                Assert.Equal(late.FilePath, view.FilePath);
                view.ClearCommand.Execute(null);
                Assert.Empty(view.Visible);
                Assert.Empty(late.Snapshot());
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
