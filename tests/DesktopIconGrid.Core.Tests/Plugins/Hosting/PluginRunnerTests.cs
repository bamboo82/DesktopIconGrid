using System.Collections.Concurrent;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Plugins.Hosting;

namespace DesktopIconGrid.Core.Tests.Plugins.Hosting;

/// <summary>When a host is started, looked after, started again and ended (plan 56), with a clock the test moves and hosts it speaks for.</summary>
[Collection("This device")]
public sealed class PluginRunnerTests : IDisposable
{
    private const string TestId = "com.example.test";

    private readonly ManualTime _time = new();
    private readonly ConcurrentQueue<ScriptedProcess> _processes = new();
    private readonly HostWorld _world;
    private int _seen;

    public PluginRunnerTests() => _world = new HostWorld(_time, _ =>
    {
        var process = new ScriptedProcess();
        _processes.Enqueue(process);
        return process;
    });

    public void Dispose() => _world.Dispose();

    /// <summary>The next host that is started.</summary>
    private ScriptedProcess Next()
    {
        _world.Until(() => _processes.Count > _seen, () => "no host was started");
        return _processes.ElementAt(_seen++);
    }

    private void NoneStarts()
    {
        _world.Runner.IdleAsync().Wait();
        Assert.Equal(_seen, _processes.Count);
    }

    private void Advance(double seconds)
    {
        for (; seconds > 0; seconds--)
        {
            _time.Advance(TimeSpan.FromSeconds(Math.Min(1, seconds)));
            _world.Runner.IdleAsync().Wait(); // a second as the runner sees it
            if (_processes.TryPeek(out _) && _processes.Last() is { AnswersPings: true, IsEnded: false })
            {
                _world.Until(() => !_world.Runner.IsAsked(TestId), () => "no answer");
            }
        }
    }

    /// <summary>The next host, after as many seconds as the runner waits.</summary>
    private ScriptedProcess NextInTime()
    {
        for (var i = 0; i < 30 && _processes.Count == _seen; i++)
        {
            Advance(1);
        }

        return Next();
    }

    private (ScriptedProcess Process, Guid Tile) Running()
    {
        _world.Install(BuiltPlugins.Test);
        _world.Runner.Begin();
        var tile = _world.AddTest("x");
        var process = Next();
        process.Say(new HostReady(1));
        _world.UntilState(tile, PluginTileState.Running);
        return (process, tile);
    }

    private ScriptedProcess ReadyAgain(Guid tile)
    {
        var process = NextInTime();
        process.Say(new HostReady(1));
        _world.UntilState(tile, PluginTileState.Running);
        return process;
    }

    [Fact]
    public void A_host_is_told_its_start_and_its_tiles_and_nothing_starts_before_the_bar_shows()
    {
        var place = _world.Install(BuiltPlugins.Test);
        var tile = _world.AddTest("x");
        NoneStarts();
        _world.Runner.Begin();
        var process = Next();
        Assert.Equal(new BarStart(1, place.Folder, Path.Combine(_world.Data, PluginRunner.DataName, TestId), "en", _world.Theme, 48), process.Hear<BarStart>());
        var given = process.Hear<BarTile>();
        Assert.Equal((tile, "shows", "x"), (given.Tile, given.Kind, given.Settings["do"]));
        Assert.Equal(PluginTileState.Starting, _world.StateOf(tile));
        process.Say(new HostReady(1));
        _world.UntilState(tile, PluginTileState.Running);
        Assert.Equal(PluginRun.Running, _world.Runner.Runs[TestId]);

        _world.Set(tile, "plugin:com.example.test/shows", ("do", "x")); // the same again is not told
        _world.Set(tile, "plugin:com.example.test/shows", ("do", "y"));
        Assert.Equal("y", process.Hear<BarTile>().Settings["do"]);
    }

    /// <summary>Review 91 M2: the plugin's word is taken at its worst moments, between each two steps of an OK.</summary>
    [Fact]
    public void A_secret_goes_only_with_the_settings_it_was_typed_with()
    {
        var (process, tile) = Running();
        process.Say(new HostForm("shows", [new("do", PluginFieldType.Text, "Server"), new("key", PluginFieldType.Secret, "Key")]));
        _world.KeepSecret(tile, "key", "old");
        var question = 0;
        string? Ask(int settings)
        {
            process.Say(new HostReadSecret(++question, tile, "key", settings));
            return process.Hear<BarSecret>().Value;
        }

        var before = process.Hear<BarTile>();
        Assert.Equal(("x", "old"), (before.Settings["do"], Ask(before.Number)));
        _world.Runner.Edit(tile, isSecretChanged: true, () =>
        {
            Assert.Null(Ask(before.Number));
            _world.Set(tile, "plugin:com.example.test/shows", ("do", "y"));
            Assert.Null(Ask(before.Number));
            _world.KeepSecret(tile, "key", "new");
            _world.Idle(); // the new settings have come to the runner, and wait there
            Assert.Null(Ask(before.Number));
        });
        var after = process.Hear<BarTile>();
        Assert.Equal(("y", "new"), (after.Settings["do"], Ask(after.Number)));
        Assert.Null(Ask(before.Number)); // still on its way with the old server
        Assert.NotEqual(before.Number, after.Number);

        // Once, not once for each: the next it hears is the next change.
        _world.Set(tile, "plugin:com.example.test/shows", ("do", "z"));
        var other = process.Hear<BarTile>();
        Assert.Equal("z", other.Settings["do"]);

        // Those came from elsewhere, and so do the ones of before, which were confirmed once: no password goes with them (review 92).
        Assert.Null(Ask(other.Number));
        Assert.Null(Ask(other.Number));
        _world.Set(tile, "plugin:com.example.test/shows", ("do", "x"));
        Assert.Null(Ask(process.Hear<BarTile>().Number));
        _world.Idle();
        Assert.Equal(2, _world.Lines().Count(line => line.Contains("A password was not given", StringComparison.Ordinal))); // once for each settings
        Assert.DoesNotContain(_world.Lines(), line => line.Contains("old", StringComparison.Ordinal) || line.Contains("\"new", StringComparison.Ordinal));

        // The button in Properties: the same settings are told again, and the password goes with them.
        var confirmed = PluginTile.Parse("plugin:com.example.test/shows")!.HashOf(new Dictionary<string, string> { ["do"] = "x" }, null)!;
        _world.Runner.Edit(tile, isSecretChanged: true, () => Assert.True(_world.Secrets.Confirm(TestId, tile, confirmed)));
        after = process.Hear<BarTile>();
        Assert.Equal(("x", "new"), (after.Settings["do"], Ask(after.Number)));

        // An edit that fails leaves everything as it was.
        Assert.Throws<InvalidOperationException>(() => _world.Runner.Edit(tile, isSecretChanged: false, () => throw new InvalidOperationException()));
        _world.Idle();
        Assert.Equal("new", Ask(after.Number));
    }

    [Fact]
    public void Nothing_starts_that_is_not_approved_enabled_and_wanted()
    {
        var tile = _world.AddTest("x");
        _world.Runner.Begin();
        Assert.Equal(PluginTileState.NotInstalled, _world.StateOf(tile));
        _world.Install(BuiltPlugins.Test, isApproved: false);
        _world.Runner.Refresh();
        Assert.Equal(PluginTileState.WaitsForPlugin, _world.StateOf(tile));

        _world.Choices = _world.Choices with { Disabled = new HashSet<string> { TestId } };
        _world.Install(BuiltPlugins.Test); // approving tells the runner by itself
        Assert.Equal(PluginTileState.Disabled, _world.StateOf(tile));

        _world.Choices = new PluginChoices(true, new HashSet<string>(), []);
        _world.Runner.Refresh();
        Assert.Equal(PluginTileState.Paused, _world.StateOf(tile));

        _world.Choices = _world.Choices with { IsPaused = false };
        _world.IsAdministrator = true;
        _world.Runner.Refresh();
        Assert.Equal(PluginTileState.Administrator, _world.StateOf(tile));
        NoneStarts();

        _world.IsAdministrator = false;
        _world.Runner.Refresh();
        Next();
    }

    [Fact]
    public void An_installed_plugin_without_a_tile_on_the_bar_does_not_run()
    {
        _world.Install(BuiltPlugins.Sample);
        _world.Install(BuiltPlugins.Test);
        _world.Runner.Begin();
        _world.AddTile("cpu-usage");
        NoneStarts();
        _world.AddTest("x");
        Assert.Contains(TestId, Next().Hear<BarStart>().Folder);
        NoneStarts();
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("added")]
    [InlineData("missing")]
    public void Files_that_are_not_the_approved_ones_are_not_started(string how)
    {
        var place = _world.Install(BuiltPlugins.Test);
        var file = Path.Combine(place.Folder, "lib", "TestPlugin.deps.json");
        if (how == "missing")
        {
            File.Delete(file);
        }
        else
        {
            File.AppendAllText(how == "added" ? Path.Combine(place.Folder, "lib", "more.dll") : file, " ");
        }

        _world.Runner.Begin();
        var tile = _world.AddTest("x");
        Assert.Equal(PluginTileState.Changed, _world.StateOf(tile));
        Assert.Equal(PluginRun.Changed, _world.Runner.Runs[TestId]);
        Assert.Contains("Not started: its files are not the approved ones", Assert.Single(_world.Runner.LastLinesOf(TestId)));
        NoneStarts();

        _world.Install(BuiltPlugins.Test); // mends it, and the approval says so
        Next();
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("paused")]
    [InlineData("revoked")]
    [InlineData("removed")]
    public async Task What_ends_the_right_to_run_ends_the_process(string how)
    {
        var (process, tile) = Running();
        switch (how)
        {
            case "disabled":
                _world.Choices = _world.Choices with { Disabled = new HashSet<string> { TestId } };
                _world.Runner.Refresh();
                break;
            case "paused":
                _world.Choices = _world.Choices with { IsPaused = true };
                _world.Runner.Refresh();
                break;
            case "revoked":
                _world.Trust.RemovePlugin(TestId, _world.TileTrust);
                break;
            case "removed":
                using (await _world.Runner.HoldAsync(TestId))
                {
                    Assert.True(process.WasEnded); // before its files are touched
                    Assert.True(_world.Store.Remove(TestId));
                }

                break;
        }

        process.Hear<BarStop>();
        Assert.NotEqual(PluginTileState.Running, _world.StateOf(tile));
        Assert.True(process.WasEnded);
        Assert.False(_world.Runner.Click(tile));
        NoneStarts();
    }

    [Fact]
    public void An_update_takes_the_place_of_the_version_that_runs()
    {
        var (process, tile) = Running();
        var folder = Path.Combine(_world.Data, "next");
        Copy(BuiltPlugins.Test, folder);
        var manifest = Path.Combine(folder, "plugin.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"version\": \"1.0.0\"", "\"version\": \"1.1.0\"", StringComparison.Ordinal));
        var later = _world.Install(folder);
        var next = Next();
        Assert.True(process.WasEnded);
        Assert.Equal(later.Folder, next.Hear<BarStart>().Folder);
        next.Say(new HostReady(1));
        _world.UntilState(tile, PluginTileState.Running);
    }

    [Fact]
    public void One_starts_after_the_other()
    {
        _world.Install(BuiltPlugins.Test);
        _world.Install(BuiltPlugins.Sample);
        var one = _world.AddTest("x");
        var two = _world.AddTile("plugin:com.example.clock-words/words");
        _world.Runner.Begin();
        var first = Next();
        NoneStarts();
        first.Say(new HostReady(1));
        Next().Say(new HostReady(1));
        _world.UntilState(one, PluginTileState.Running);
        _world.UntilState(two, PluginTileState.Running);
    }

    [Fact]
    public void A_host_that_fails_is_started_again_three_times_in_ten_minutes_and_then_no_more()
    {
        var (process, tile) = Running();
        var told = new List<string>();
        _world.Runner.PluginStopped += plugin => told.Add(plugin.Id);
        for (var i = 0; i < PluginRunner.MostRestarts; i++)
        {
            Assert.Empty(told);
            process.Say(new HostLog(true, $"last words {i}"));
            process.Crash();
            _world.Until(() => _world.Lines().Count(line => line.Contains("is started again: its process ended (code 7)", StringComparison.Ordinal)) == i + 1, () => "no failure was seen");
            process = ReadyAgain(tile);
        }

        process.Crash();
        _world.UntilState(tile, PluginTileState.Stopped);
        Assert.Equal([TestId], told); // the bar says so once
        Advance(3600);
        NoneStarts();
        Assert.Equal(PluginRun.Stopped, _world.Runner.Runs[TestId]);
        Assert.Contains("plugin> last words 2", _world.Runner.LastLinesOf(TestId));

        _world.Runner.TryAgain(TestId);
        ReadyAgain(tile).Crash(); // and has its three again
        _world.UntilState(tile, PluginTileState.Starting);
    }

    [Fact]
    public void Failures_more_than_ten_minutes_apart_never_stop_it()
    {
        var (process, tile) = Running();
        for (var i = 0; i < 6; i++)
        {
            process.Crash();
            _world.UntilState(tile, PluginTileState.Starting);
            process = ReadyAgain(tile);
            _time.Advance(TimeSpan.FromMinutes(4)); // no second by second: this host answers no ping
            process.Crash();
            _world.UntilState(tile, PluginTileState.Starting);
            _time.Advance(TimeSpan.FromMinutes(11));
            process = ReadyAgain(tile);
        }
    }

    [Fact]
    public void A_host_that_answers_runs_on_and_one_that_does_not_is_ended()
    {
        var (process, tile) = Running();
        for (var i = 1; i <= 3; i++)
        {
            Advance(11);
            Assert.Equal(i, process.Hear<BarPing>().Number);
            process.Say(new HostPong(i));
            Thread.Sleep(100); // it is read on another thread
        }

        Advance(11);
        process.Hear<BarPing>();
        Advance(4);
        Assert.Equal(PluginTileState.Running, _world.StateOf(tile));
        Advance(5);
        Assert.True(process.WasEnded);
        Assert.Contains(_world.Lines(), line => line.Contains("it did not answer for 10 seconds", StringComparison.Ordinal));
    }

    [Fact]
    public void A_host_that_is_never_ready_is_ended()
    {
        _world.Install(BuiltPlugins.Test);
        _world.Runner.Begin();
        _world.AddTest("x");
        var process = Next();
        Advance(18);
        Assert.False(process.WasEnded);
        Advance(3);
        Assert.True(process.WasEnded);
    }

    [Fact]
    public void Memory_near_the_limit_for_a_minute_is_a_failure_and_a_peak_is_none()
    {
        var (process, tile) = Running();
        process.AnswersPings = true;
        process.PrivateBytes = PluginRunner.NearLimit;
        Advance(50);
        process.PrivateBytes = 100 << 20;
        Advance(2);
        process.PrivateBytes = PluginRunner.NearLimit;
        Advance(50);
        Assert.Equal(PluginTileState.Running, _world.StateOf(tile));
        Advance(13);
        Assert.True(process.WasEnded);
        Assert.Contains(_world.Lines(), line => line.Contains("more than 280 MB", StringComparison.Ordinal));
    }

    [Fact]
    public void A_host_that_speaks_no_language_of_ours_is_ended_and_one_wrong_message_is_a_line()
    {
        var (process, tile) = Running();
        process.Say(new HostFace(Guid.NewGuid(), new PluginFace("a")));
        process.Say(new HostFace(tile, new PluginFace(new string('x', 999))));
        process.Say(new HostFace(tile, new PluginFace("right")));
        _world.UntilText(tile, "right");
        Assert.Equal(2, _world.Lines().Count(line => line.Contains("A message was refused: face: ", StringComparison.Ordinal)));
        process.SayRaw([0xFF, 0xFF, 0xFF, 0x7F]);
        _world.UntilLogged("it does not speak as a host does");
        Assert.True(process.WasEnded);
    }

    [Fact]
    public void The_bar_limits_the_faces_itself_and_ends_with_the_last()
    {
        var (process, tile) = Running();
        var shown = new ConcurrentQueue<string?>();
        _world.Runner.TileChanged += id => shown.Enqueue(_world.Runner.ViewOf(id).Face?.Text);
        for (var i = 0; i < 50; i++)
        {
            process.Say(new HostFace(tile, new PluginFace($"{i}")));
        }

        process.Say(new HostLog(false, "all said"));
        _world.UntilLogged("all said");
        Assert.Equal(["0"], shown);
        _time.Advance(TimeSpan.FromMilliseconds(250));
        Assert.Equal(["0", "49"], shown);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, shown.Count);
    }

    [Fact]
    public void The_bars_end_asks_every_host_to_stop_and_ends_it()
    {
        var (process, _) = Running();
        _world.Runner.Dispose();
        process.Hear<BarStop>();
        Assert.True(process.WasEnded);
    }

    // ----- a host that is none of ours, and a bar in trouble (review 89) ------------------------------------

    [Fact]
    public void A_flood_of_questions_about_the_bar_is_answered_thirty_times_a_minute_and_each_one_is_answered()
    {
        _world.Items.Add(new BarItem(Guid.NewGuid(), "Word", "shortcut"));
        var (process, tile) = Running();
        for (var i = 1; i <= 200; i++)
        {
            process.Say(new HostReadBar(i));
        }

        for (var i = 1; i <= 200; i++)
        {
            if (i <= PluginQuotas.ReadsAMinute)
            {
                Assert.Equal((i, "Word"), process.Hear<BarItems>() is { } items ? (items.Number, items.Items[0].Name) : default);
            }
            else
            {
                Assert.Equal(new BarAnswer(i, false), process.Hear<BarAnswer>());
            }
        }

        Assert.Equal(PluginTileState.Running, _world.StateOf(tile));
        _time.Advance(TimeSpan.FromMinutes(1));
        process.Say(new HostReadBar(201));
        Assert.Equal(201, process.Hear<BarItems>().Number);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_flood_of_messages_ends_the_host(bool isOfBytes)
    {
        var (process, tile) = Running();
        HostMessage message = isOfBytes ? new HostFace(tile, new PluginFace(Width: 256, Height: 256) { Pixels = new byte[256 * 256 * 4] }) : new HostPong(0);
        try
        {
            for (var i = 0; i < 2000; i++)
            {
                process.Say(message);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Nobody reads any more.
        }

        _world.UntilLogged("Failed, and is started again: it sends more than a host ever does");
        Assert.True(process.WasEnded);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(BarDropText.MaxLength)]
    public void A_host_that_never_reads_is_ended_and_nobody_waits_for_it(int length)
    {
        var (process, tile) = Running();
        process.IsDeaf = true;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var told = 0;
        for (; told < 4000 && _world.Runner.DropText(tile, new string('x', length)); told++)
        {
            if (told % 50 == 0)
            {
                _world.Idle();
            }
        }

        _world.UntilLogged("Failed, and is started again: it does not take what it is told");
        Assert.True(process.WasEnded);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 10);
        Assert.True(length == 1 || told < 700, $"{told} long texts waited"); // the bytes that wait have an end too, before the messages do
    }

    [Fact]
    public void Whatever_the_bar_throws_the_plugin_is_answered_and_both_run_on()
    {
        var (process, tile) = Running();
        _world.Failure = new NotSupportedException("of a kind nobody thought of");
        process.Say(new HostReadBar(1));
        Assert.Equal(new BarAnswer(1, false), process.Hear<BarAnswer>());
        process.Say(new HostLaunch(2, Guid.NewGuid()));
        Assert.Equal(new BarAnswer(2, false), process.Hear<BarAnswer>());
        process.Say(new HostOpen(3, "https://example.com/"));
        Assert.Equal(new BarAnswer(3, false), process.Hear<BarAnswer>());
        Assert.Equal(3, _world.Log.Snapshot().Count(entry => entry.Message.Contains("NotSupportedException: of a kind nobody thought of", StringComparison.Ordinal)));
        Assert.Equal(PluginTileState.Running, _world.StateOf(tile));
    }

    [Fact]
    public void Ten_things_are_opened_in_a_minute_and_each_is_in_the_log()
    {
        var (process, _) = Running();
        for (var i = 1; i <= 12; i++)
        {
            process.Say(new HostOpen(i, $"https://example.com/{i}"));
            Assert.Equal(new BarAnswer(i, i <= 10), process.Hear<BarAnswer>());
        }

        Assert.Equal(10, _world.Opened.Count);
        Assert.Equal(10, _world.Log.Snapshot().Count(entry => entry.Message.StartsWith("It had this opened: https://example.com/", StringComparison.Ordinal)));
        process.Say(new HostOpen(13, "ms-settings:"));
        _world.UntilLogged("A message was refused: open: ");
        Assert.Equal(10, _world.Opened.Count);
    }

    [Fact]
    public void A_bar_with_more_items_than_a_message_holds_says_the_first_and_that_there_are_more()
    {
        _world.Items.AddRange(Enumerable.Range(0, 5000).Select(i => new BarItem(Guid.NewGuid(), new string('字', 300), "shortcut")));
        var (process, _) = Running();
        process.Say(new HostReadBar(1));
        var items = process.Hear<BarItems>();
        Assert.True(items.IsCut);
        Assert.InRange(items.Items.Count, 300, 4999);
        Assert.Equal(200, items.Items[0].Name.Length);
    }

    [Fact]
    public void A_start_that_throws_anything_is_a_failure_and_no_start_for_ever()
    {
        var isBroken = true;
        using var world = new HostWorld(_time, _ => isBroken ? throw new NotSupportedException("no such thing") : new ScriptedProcess());
        world.Install(BuiltPlugins.Test);
        world.Runner.Begin();
        var tile = world.AddTest("x");
        world.UntilLogged("Failed, and is started again: it could not be started: NotSupportedException: no such thing");
        isBroken = false;
        for (var i = 0; i < 3; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            world.Idle();
        }

        ((ScriptedProcess)Assert.Single(world.Processes)).Say(new HostReady(1));
        world.UntilState(tile, PluginTileState.Running);
    }

    [Fact]
    public void A_face_of_a_tile_that_was_taken_is_shown_nowhere_nor_when_it_comes_back()
    {
        var (process, tile) = Running();
        var other = _world.AddTest("y");
        process.Say(new HostFace(tile, new PluginFace("one")));
        process.Say(new HostFace(tile, new PluginFace("two"))); // waits for its time
        process.Say(new HostLog(false, "all said"));
        _world.UntilLogged("all said");
        _world.Remove(tile);
        _world.UntilState(tile, PluginTileState.NotInstalled);
        process.Say(new HostFace(tile, new PluginFace("three"))); // on its way when it was taken
        process.Say(new HostLog(false, "that too"));
        _world.UntilLogged("that too");
        _world.Set(tile, "plugin:com.example.test/shows", ("do", "x"));
        _world.UntilState(tile, PluginTileState.Running);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(_world.Runner.ViewOf(tile).Face);
        Assert.Equal(PluginTileState.Running, _world.StateOf(other));
        Assert.DoesNotContain(_world.Lines(), line => line.Contains("refused", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("starting")]
    [InlineData("asked")]
    [InlineData("near its limit")]
    public void A_night_asleep_is_held_against_no_host(string phase)
    {
        ScriptedProcess process;
        if (phase == "starting")
        {
            _world.Install(BuiltPlugins.Test);
            _world.Runner.Begin();
            _world.AddTest("x");
            process = Next();
            Advance(15);
        }
        else
        {
            (process, _) = Running();
            process.AnswersPings = phase != "asked";
            process.PrivateBytes = phase == "asked" ? 0 : PluginRunner.NearLimit;
            Advance(phase == "asked" ? 14 : 50); // asked after 10
        }

        _time.Sleep(TimeSpan.FromHours(8));
        _world.Idle();
        Assert.False(process.WasEnded);
        Advance(phase switch { "starting" => 15, "asked" => 7, _ => 50 });
        Assert.False(process.WasEnded);
        Advance(12); // its time began anew, and ends
        Assert.True(process.WasEnded);
    }

    [Fact]
    public void Hosts_that_take_their_time_to_stop_take_it_together()
    {
        _world.Install(BuiltPlugins.Test);
        _world.Install(BuiltPlugins.Sample);
        _world.Runner.Begin();
        _world.AddTest("x");
        _world.AddTile("plugin:com.example.clock-words/words");
        var both = new[] { Next(), default! };
        both[0].Say(new HostReady(1));
        both[1] = Next();
        both[1].Say(new HostReady(1));
        _world.Until(() => _world.Runner.Runs.Values.All(run => run == PluginRun.Running), () => "not both run");
        Array.ForEach(both, process => process.IsSlowToStop = true);
        _world.Choices = _world.Choices with { IsPaused = true };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _world.Runner.Refresh();
        _world.Idle();
        Assert.InRange(watch.Elapsed.TotalSeconds, 1.5, 3.5);
        Assert.All(both, process => Assert.True(process.WasEnded));
    }

    [Fact]
    public async Task The_bars_end_waits_half_a_second_at_most_also_in_the_middle_of_a_start()
    {
        using var mayGoOn = new ManualResetEventSlim();
        using var isStarting = new ManualResetEventSlim();
        var process = new ScriptedProcess { IsSlowToStop = true };
        using var world = new HostWorld(_time, _ =>
        {
            isStarting.Set();
            mayGoOn.Wait();
            return process;
        });
        world.Install(BuiltPlugins.Test);
        world.Runner.Begin();
        world.AddTest("x");
        isStarting.Wait();
        var held = world.Runner.HoldAsync(TestId); // waits for the start, and for nothing once the bar has gone
        var watch = System.Diagnostics.Stopwatch.StartNew();
        world.Runner.Dispose();
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 1.5);
        mayGoOn.Set();
        (await held.WaitAsync(TimeSpan.FromSeconds(10))).Dispose();
        world.Until(() => process.WasEnded, () => "the host that was being started is left");
    }

    [Fact]
    public async Task Where_no_plugin_runs_a_hold_makes_no_thread_and_holds_all_the_same()
    {
        _world.Install(BuiltPlugins.Test);
        _world.Runner.Begin();
        var hold = await _world.Runner.HoldAsync(TestId);
        Assert.False(_world.Runner.HasThread);
        _world.AddTest("x");
        NoneStarts();
        hold.Dispose();
        Next();
    }

    [Fact]
    public void A_bar_that_is_no_exe_of_its_own_starts_no_plugin_and_says_so_once()
    {
        using var world = new HostWorld(_time, hasHost: false);
        world.Install(BuiltPlugins.Test);
        world.Runner.Begin();
        Assert.Equal(PluginTileState.NoHost, world.StateOf(world.AddTest("x")));
        world.Runner.Refresh();
        world.Idle();
        Assert.Single(world.Lines(), line => line.Contains("not started from its own exe", StringComparison.Ordinal));
    }

    [Fact]
    public void What_is_installed_is_read_again_only_when_it_may_have_changed()
    {
        var place = _world.Install(BuiltPlugins.Test, isApproved: false);
        _world.Runner.Begin();
        var tile = _world.AddTest("x");
        Assert.Equal(PluginTileState.WaitsForPlugin, _world.StateOf(tile));
        File.WriteAllText(place.PackageFile, "no package");
        _world.AddTest("y"); // a change of the layout: nothing is hashed for it
        Assert.Equal(PluginTileState.WaitsForPlugin, _world.StateOf(tile));
        _world.Runner.Refresh();
        Assert.Equal(PluginTileState.NotInstalled, _world.StateOf(tile));
    }

    // ----- 開發模式 ------------------------------------------------------------------------------------------

    private string BuildFolder(bool isApproved = true)
    {
        var folder = Path.Combine(_world.Data, "build");
        Copy(BuiltPlugins.Test, folder);
        if (isApproved)
        {
            _world.Trust.ApproveFolder(folder, TestId, _world.Rules);
        }

        _world.Choices = _world.Choices with { BuildFolders = [folder] };
        return folder;
    }

    private static void Copy(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    [Fact]
    public void A_build_folder_runs_from_a_copy_and_its_package_hash_is_in_the_log()
    {
        var folder = BuildFolder();
        _world.Runner.Begin();
        _world.AddTest("x");
        var start = Next().Hear<BarStart>();
        Assert.StartsWith(Path.Combine(_world.Data, PluginRunner.CacheName) + Path.DirectorySeparatorChar, start.Folder);
        Assert.True(File.Exists(Path.Combine(start.Folder, "lib", "TestPlugin.pdb"))); // for the debugger
        var package = Path.Combine(_world.Data, "packed");
        PluginPacker.Pack(folder, package);
        using (var packed = PluginPackage.Open(package))
        {
            _world.UntilLogged($"from the build folder {folder}, package hash {packed.Hash}");
        }

        _world.Runner.Dispose();
        Assert.False(Directory.Exists(start.Folder));
    }

    [Fact]
    public void A_build_folder_runs_only_while_it_is_approved_and_allowed()
    {
        var folder = BuildFolder(isApproved: false);
        _world.Runner.Begin();
        var tile = _world.AddTest("x");
        Assert.Equal(PluginTileState.NotInstalled, _world.StateOf(tile));
        NoneStarts();
        _world.Trust.ApproveFolder(folder, TestId, _world.Rules);
        var process = Next();
        _world.Rules = PluginSamples.Anywhere with { Arriving = [_world.Data] }; // the receive folder is there now
        _world.Runner.Refresh();
        Assert.Equal(PluginTileState.NotInstalled, _world.StateOf(tile));
        Assert.True(process.WasEnded);
    }

    [Fact]
    public void The_build_folder_stands_in_for_the_installed_plugin_and_gives_way_when_it_is_gone()
    {
        var (installed, tile) = Running();
        var folder = BuildFolder();
        _world.Runner.Refresh();
        var built = ReadyAgain(tile);
        Assert.True(installed.WasEnded);
        built.AnswersPings = true;
        Directory.Move(folder, folder + "-away");
        Advance(25);
        Assert.False(built.WasEnded); // a build may take it away for a moment
        Advance(10);
        Assert.Contains(PluginStore.FolderName, Next().Hear<BarStart>().Folder);
        Assert.True(built.WasEnded);
    }

    [Fact]
    public void A_new_build_is_taken_after_a_second_of_quiet_and_only_when_it_can_be_read()
    {
        var folder = BuildFolder();
        _world.Runner.Begin();
        var tile = _world.AddTest("x");
        var process = ReadyAgain(tile);
        var assembly = Path.Combine(folder, "lib", "TestPlugin.dll");
        var bytes = File.ReadAllBytes(assembly);

        File.WriteAllBytes(assembly, bytes[..(bytes.Length / 2)]); // half written
        Advance(4);
        NoneStarts();
        Assert.False(process.WasEnded);
        Assert.Single(_world.Lines(), line => line.Contains("The new build is not taken: NoAssembly", StringComparison.Ordinal)); // once, not each second

        File.WriteAllText(Path.Combine(folder, "plugin.json"), "{");
        File.WriteAllBytes(assembly, bytes);
        Advance(4);
        NoneStarts();

        // Every second another change: it waits.
        File.Copy(Path.Combine(BuiltPlugins.Test, "plugin.json"), Path.Combine(folder, "plugin.json"), overwrite: true);
        for (var i = 0; i < 5; i++)
        {
            File.WriteAllText(Path.Combine(folder, "lib", "data.txt"), new string('x', i));
            Advance(1);
        }

        NoneStarts();
        Advance(1);
        var next = Next();
        Assert.True(process.WasEnded);
        Assert.NotEqual(process.Hear<BarStart>().Folder, next.Hear<BarStart>().Folder);

        // Such restarts are no failures: however many there are, it goes on.
        for (var i = 0; i < 6; i++)
        {
            next.Say(new HostReady(1));
            _world.UntilState(tile, PluginTileState.Running);
            File.WriteAllText(Path.Combine(folder, "lib", "data.txt"), new string('y', 10 + i));
            Advance(2);
            next = Next();
        }

        Assert.DoesNotContain(_world.Lines(), line => line.Contains("Failed", StringComparison.Ordinal));
    }

    [Fact]
    public void A_build_that_stopped_after_its_failures_runs_again_after_the_next_build()
    {
        var folder = BuildFolder();
        _world.Runner.Begin();
        var tile = _world.AddTest("x");
        for (var i = 0; i <= PluginRunner.MostRestarts; i++)
        {
            NextInTime().Crash();
            _world.Until(() => _world.Lines().Count(line => line.Contains("its process ended", StringComparison.Ordinal)) == i + 1, () => "no failure was seen");
        }

        Assert.Equal(PluginTileState.Stopped, _world.StateOf(tile));
        File.WriteAllText(Path.Combine(folder, "lib", "data.txt"), "mended");
        Advance(2);
        ReadyAgain(tile);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_debugger_stops_the_time_a_host_has_to_answer(bool isSaid)
    {
        BuildFolder();
        _world.Runner.Begin();
        var tile = _world.AddTest("x");
        var process = Next();
        void Debug(bool isOn)
        {
            if (isSaid)
            {
                process.Say(new HostDebugged(isOn));
                Thread.Sleep(100);
            }
            else
            {
                process.IsDebugged = isOn;
            }
        }

        Debug(true);
        Advance(60); // a breakpoint in Start
        process.Say(new HostReady(1));
        _world.UntilState(tile, PluginTileState.Running);
        Debug(false);
        Advance(11);
        process.Hear<BarPing>();
        Debug(true);
        Advance(120);
        Assert.False(process.WasEnded);
        Debug(false);
        Advance(12);
        Assert.True(process.WasEnded);
    }

    [Fact]
    public void The_others_do_not_wait_for_one_that_a_debugger_holds_at_its_start()
    {
        BuildFolder();
        _world.Install(BuiltPlugins.Sample);
        _world.AddTest("x");
        var other = _world.AddTile("plugin:com.example.clock-words/words");
        _world.Runner.Begin();
        var held = Next();
        NoneStarts();
        held.IsDebugged = true;
        Advance(1);
        Next().Say(new HostReady(1));
        _world.UntilState(other, PluginTileState.Running);
        Advance(60);
        Assert.False(held.WasEnded);
    }

    [Fact]
    public void An_installed_plugins_host_has_no_say_about_a_debugger()
    {
        var (process, _) = Running();
        process.Say(new HostDebugged(true));
        Advance(25);
        Assert.True(process.WasEnded);
    }
}
