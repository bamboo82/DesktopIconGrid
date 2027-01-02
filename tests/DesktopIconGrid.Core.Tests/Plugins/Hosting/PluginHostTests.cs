using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Plugins.Hosting;

namespace DesktopIconGrid.Core.Tests.Plugins.Hosting;

/// <summary>The sample and the test plugin in the real host's code, packed, installed and approved as a user's would be (plan 56).</summary>
[Collection("This device")]
public sealed class PluginHostTests : IDisposable
{
    private const string Words = "plugin:com.example.clock-words/words";
    private const string Starter = "plugin:com.example.clock-words/starter";

    private readonly HostWorld _world = new();

    public void Dispose() => _world.Dispose();

    private Guid Run(string what)
    {
        if (_world.Store.List().Count == 0)
        {
            _world.Install(BuiltPlugins.Test);
            _world.Runner.Begin();
        }

        var tile = _world.AddTest(what);
        _world.UntilText(tile, $"do {what}");
        _world.UntilState(tile, PluginTileState.Running);
        Assert.True(_world.Runner.Click(tile));
        return tile;
    }

    [Fact]
    public void The_sample_shows_its_time_its_form_and_its_menu()
    {
        _world.Install(BuiltPlugins.Sample);
        var tile = _world.AddTile(Words, ("style", "digits"), ("caption", "Here"), ("gauge", "true"), ("dot", "#102030"));
        Assert.Equal(PluginTileState.Starting, _world.StateOf(tile)); // nothing starts before the bar shows
        Assert.Empty(_world.Processes);

        _world.Runner.Begin();
        _world.UntilState(tile, PluginTileState.Running);
        _world.Until(() => _world.Runner.ViewOf(tile) is { Face: not null, Menu.Count: 1 }, () => "no face or menu");
        _world.Until(() => _world.Runner.FormOf(PluginTile.Parse(Starter)!) is not null, () => "no form");
        var face = _world.Runner.ViewOf(tile).Face!;
        Assert.Matches(@"\A\d\d:\d\d\z", face.Text);
        Assert.Equal(("Here", 48, 48), (face.Caption, face.Width, face.Height));
        Assert.InRange(face.Gauge!.Value, 0, 1);
        Assert.Equal([0x30, 0x20, 0x10, 0xFF], face.Pixels.Slice(((24 * 48) + 24) * 4, 4).ToArray());

        // The two forms have every kind of field there is.
        var fields = _world.Runner.FormOf(PluginTile.Parse(Words)!)!.Concat(_world.Runner.FormOf(PluginTile.Parse(Starter)!)!).ToList();
        Assert.Equal(Enum.GetValues<PluginFieldType>().Order(), fields.Select(field => field.Type).Distinct().Order());

        Assert.True(_world.Runner.ChooseMenuLine(tile, "say"));
        _world.Until(() => _world.Notices.Count == 1, () => "no notice");
        Assert.StartsWith("Clock in words|The time|", Assert.Single(_world.Notices));
        Assert.Equal(Path.Combine(_world.Data, PluginRunner.DataName, "com.example.clock-words"), Assert.Single(_world.WorkingFolders));

        _world.Runner.Dispose();
        Assert.Contains("Plugin com.example.clock-words: plugin> Goodbye", _world.Lines());
    }

    [Fact]
    public void The_samples_second_tile_acts_only_once_its_settings_are_approved_and_starts_an_item()
    {
        var word = new BarItem(Guid.NewGuid(), "Word", "shortcut");
        _world.Items.AddRange([new BarItem(Guid.NewGuid(), "Word", "group"), word]);
        _world.Install(BuiltPlugins.Sample);
        _world.Runner.Begin();
        var tile = _world.AddTile(Starter, ("item", "Word"));
        _world.UntilState(tile, PluginTileState.WaitsForSettings);
        Assert.False(_world.Runner.Click(tile));

        _world.TileTrust.ApprovePluginTile(PluginTile.Parse(Starter)!.HashOf(new Dictionary<string, string> { ["item"] = "Word" }, null)!, "com.example.clock-words");
        _world.UntilState(tile, PluginTileState.Running);
        _world.Until(() => _world.Runner.ViewOf(tile).Face?.Caption == "Word", () => "no face");
        Assert.True(_world.Runner.Click(tile));
        _world.Until(() => _world.Runner.ViewOf(tile).Face?.Tone == PluginTone.Good, () => "not started");
        Assert.Equal([word.Id], _world.Launched);
        Assert.Equal(["Clock in words|Started|Word"], _world.Notices);

        // With a code it wants Ctrl too.
        _world.Secrets.Keep("com.example.clock-words", tile, "code", "1234");
        _world.Runner.Click(tile);
        _world.Until(() => _world.Runner.ViewOf(tile).Face?.Caption == "hold Ctrl", () => "no word of Ctrl");
        _world.Runner.Click(tile, ctrl: true);
        _world.Until(() => _world.Launched.Count == 2, () => "not started with Ctrl");

        // Other settings that arrive are not approved: the tile is taken from the plugin, and its face goes.
        // A click at that very moment does not overtake them.
        _world.Set(tile, Starter, ("item", "Excel"));
        _world.Runner.Click(tile, ctrl: true);
        _world.UntilState(tile, PluginTileState.WaitsForSettings);
        Assert.Null(_world.Runner.ViewOf(tile).Face);
        Assert.Equal(2, _world.Launched.Count);
    }

    [Fact]
    public void A_view_says_which_plugin_it_is_and_a_typed_secret_is_told_as_changed_settings()
    {
        var early = _world.AddTile("plugin:com.example.test/shows");
        _world.Runner.Begin();
        _world.Until(() => _world.Runner.Knows(early), () => "not looked at"); // what it says before that is NotInstalled too
        Assert.Equal(PluginTileState.NotInstalled, _world.StateOf(early));
        Assert.Null(_world.Runner.ViewOf(early).Manifest);
        Assert.False(_world.Runner.Knows(Guid.NewGuid()));

        var tile = Run("keys");
        _world.UntilText(tile, "None");
        Assert.Equal(("com.example.test", null), (_world.Runner.ViewOf(tile).Manifest!.Id, _world.Runner.ViewOf(tile).BuildFolder));
        _world.Runner.Edit(tile, isSecretChanged: false, () => { });
        _world.Idle();
        Assert.Equal("None", _world.Runner.ViewOf(tile).Face!.Text); // nothing changed, and nothing is told
        _world.Runner.Edit(tile, isSecretChanged: true, () => { });
        _world.UntilText(tile, "do keys"); // what the test plugin shows when its settings changed
    }

    [Fact]
    public void A_tile_is_told_only_what_its_kind_takes()
    {
        var all = Run("keys");
        var none = _world.AddTile("plugin:com.example.test/plain", ("do", "keys"));
        _world.UntilText(none, "do keys");
        Assert.Equal([true, true, true], Takes(all));
        Assert.Equal([false, false, false], Takes(none));
        Assert.Equal((false, false, false), (_world.Runner.Wheel(none, 1), _world.Runner.Drop(none, ["a"]), _world.Runner.DropText(none, "a")));
        Assert.True(_world.Runner.Click(none));
        Assert.False(_world.Runner.Drop(all, [.. Enumerable.Repeat(new string('x', 1000), 1100)])); // more than one message holds
        Assert.Single(_world.Processes);

        bool[] Takes(Guid tile) => [.. new[] { PluginTakes.Wheel, PluginTakes.Files, PluginTakes.Text }.Select(what => _world.Runner.Takes(tile, what))];
    }

    [Fact]
    public void What_a_call_throws_is_in_the_log_and_the_plugin_runs_on()
    {
        var tile = Run("throw");
        _world.UntilLogged("Plugin com.example.test: plugin> A call failed: System.InvalidOperationException: thrown in a call");
        _world.Set(tile, "plugin:com.example.test/shows", ("do", "keys"));
        _world.UntilText(tile, "do keys");
        _world.Runner.Click(tile, ctrl: true, alt: true);
        _world.UntilText(tile, "Ctrl, Alt");
        Assert.Single(_world.Processes);
    }

    [Fact]
    public void Every_call_is_on_one_thread_and_what_is_awaited_goes_on_there()
    {
        _world.UntilText(Run("await"), "same thread True");
    }

    [Fact]
    public void Wheel_files_and_menu_lines_reach_the_tile_and_a_grey_line_does_not()
    {
        var tile = Run("keys");
        _world.UntilText(tile, "None");
        Assert.True(_world.Runner.Wheel(tile, -2));
        _world.UntilText(tile, "wheel -2");
        Assert.True(_world.Runner.Drop(tile, ["a", "b"]));
        _world.UntilText(tile, "dropped a b");
        Assert.True(_world.Runner.DropText(tile, "some\ntext"));
        _world.UntilText(tile, "text some\ntext");
        Assert.False(_world.Runner.DropText(tile, new string('x', BarDropText.MaxLength + 1)));
        _world.Until(() => _world.Runner.ViewOf(tile).Menu.Count == 2, () => "no menu");
        Assert.True(_world.Runner.ChooseMenuLine(tile, "one"));
        _world.UntilText(tile, "menu one");
        Assert.False(_world.Runner.ChooseMenuLine(tile, "grey"));
        Assert.False(_world.Runner.ChooseMenuLine(tile, "other"));
    }

    [Fact]
    public void The_plugin_has_a_context_of_its_own_the_hosts_contract_and_none_of_the_bars_assemblies()
    {
        _world.UntilText(Run("where"), "plugin, True, True");
        _world.UntilText(Run("load:DesktopIconGrid.Core"), "refused FileNotFoundException");
        _world.UntilText(Run("load:DesktopIconGrid.Core.Tests"), "refused FileNotFoundException");
        _world.UntilText(Run("load:System.Text.Json"), "LOADED System.Text.Json");
    }

    [Fact]
    public void Of_many_faces_a_few_are_shown_and_the_last_one_is()
    {
        // Listened to from before the click: the faces may all have come when it returns.
        var shown = 0;
        _world.Runner.TileChanged += id =>
        {
            if (_world.Runner.ViewOf(id).Face?.Text?.StartsWith("face ", StringComparison.Ordinal) == true)
            {
                Interlocked.Increment(ref shown);
            }
        };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var tile = Run("faces:500");
        _world.UntilText(tile, "face 500");
        _world.Until(() => Volatile.Read(ref shown) > 0, () => "no change was told"); // a face is there just before it is told of
        Assert.InRange(shown, 1, 4 + (int)(4 * watch.Elapsed.TotalSeconds)); // four a second, however slow this machine is
    }

    [Fact]
    public void A_face_over_a_limit_is_told_to_the_author_and_not_shown()
    {
        var tile = Run("long");
        _world.UntilLogged("Not shown, over a limit: face: text");
        _world.UntilText(tile, "do long");
    }

    [Fact]
    public void A_flood_of_lines_is_cut_and_counted()
    {
        Run("log:100");
        _world.UntilLogged("more line(s) in a second were left out");
        Assert.InRange(_world.Lines().Count(line => line.Contains("> line ", StringComparison.Ordinal)), 1, 2 * PluginLog.PerSecond);
    }

    [Fact]
    public void A_secret_goes_to_its_own_tile_by_its_own_name_and_into_no_line()
    {
        _world.Install(BuiltPlugins.Test);
        _world.Runner.Begin();
        var tile = _world.AddTest("secret:key");
        _world.Secrets.Keep("com.example.test", tile, "KEY", "tell nobody");
        _world.Secrets.Keep("com.example.test", tile, "do", "no secret field");
        _world.UntilState(tile, PluginTileState.Running);
        _world.Runner.Click(tile);
        _world.UntilText(tile, "secret of 11");
        _world.UntilLogged("secret •••");
        Assert.DoesNotContain(_world.Lines(), line => line.Contains("tell nobody", StringComparison.Ordinal));

        var other = Run("secret:key"); // another tile of the same plugin
        _world.UntilText(other, "secret of ");
        var wrong = _world.Set(tile, "plugin:com.example.test/shows", ("do", "secret:do")); // a field, but no secret one
        _world.UntilText(wrong, "do secret:do");
        _world.Runner.Click(wrong);
        _world.UntilText(wrong, "secret of ");
    }

    [Fact]
    public void The_bar_is_read_by_names_and_only_a_shortcut_is_started()
    {
        var word = new BarItem(Guid.NewGuid(), "Word", "shortcut");
        var group = new BarItem(Guid.NewGuid(), "Work", "group");
        _world.Items.AddRange([word, group, new BarItem(Guid.NewGuid(), "Clock", "special")]);
        _world.UntilText(Run("bar"), "Word=Shortcut Work=Group Clock=Tile");
        _world.UntilText(Run($"launch:{word.Id}"), "launched True");
        _world.UntilText(Run($"launch:{group.Id}"), "launched False");
    }

    [Fact]
    public void At_most_five_notices_and_ten_starts_a_minute()
    {
        var word = new BarItem(Guid.NewGuid(), "Word", "shortcut");
        _world.Items.Add(word);
        var notices = Run("notice:hello");
        var starts = Run($"launch:{word.Id}");
        for (var i = 0; i < 12; i++)
        {
            _world.Runner.Click(notices);
            _world.Runner.Click(starts);
        }

        _world.UntilLogged("Too many starts in a minute");
        _world.Until(() => _world.Launched.Count == 10, () => "not all started");
        _world.UntilLogged("Too many notices in a minute");
        Assert.Equal((5, 10), (_world.Notices.Count, _world.Launched.Count));
    }

    [Fact]
    public void The_language_and_the_colours_follow_the_bar_and_the_form_with_them()
    {
        var tile = Run("keys");
        Assert.Equal("Do (en)", _world.Runner.FormOf(PluginTile.Parse("plugin:com.example.test/shows")!)![0].Label);
        _world.Language = "zh-TW";
        _world.Theme = _world.Theme with { Background = "#FFFFFF" };
        _world.Runner.LookChanged();
        _world.UntilLogged("look: zh-TW #FFFFFF zh-TW");
        _world.Until(() => _world.Runner.FormOf(PluginTile.Parse("plugin:com.example.test/shows")!)![0].Label == "Do (zh-TW)", () => "the old form");
        Assert.Equal(PluginTileState.Running, _world.StateOf(tile));
    }

    [Fact]
    public void A_tile_knows_its_name_and_the_size_its_picture_is_drawn_at_and_hears_of_new_ones()
    {
        _world.PictureSize = 400; // 256 at 156 %
        var tile = Run("name");
        _world.UntilText(tile, "A tile 256");
        _world.PictureSize = 96;
        _world.Runner.LookChanged();
        _world.UntilLogged("look: en");
        _world.TileName = "台北";
        _world.Set(tile, "plugin:com.example.test/shows", ("do", "name"));
        _world.UntilText(tile, "do name"); // told, though no setting changed
        _world.Runner.Click(tile);
        _world.UntilText(tile, "台北 96");
    }

    [Fact]
    public void A_tile_that_leaves_is_disposed_and_the_host_ends_with_the_last_one()
    {
        var one = Run("keys");
        var two = Run("keys");
        _world.Remove(one);
        _world.UntilLogged("Plugin com.example.test: plugin> disposed");
        Assert.Equal(PluginTileState.NotInstalled, _world.StateOf(one)); // not on the bar: nothing is known of it
        Assert.Equal(PluginTileState.Running, _world.StateOf(two));
        _world.Remove(two);
        _world.UntilLogged("Ended: no tile of it is left");
        Assert.True(File.Exists(Path.Combine(_world.Data, PluginRunner.DataName, "com.example.test", "stopped.txt")));
    }

    /// <summary>A plugin's texts in several languages are assemblies of their own, asked for from the nearest language to the farthest.</summary>
    [Theory]
    [InlineData("zh-TW", "樣式", "以通知報時")]
    [InlineData("zh-Hant", "樣式", "以通知報時")]
    [InlineData("zh-CN", "样式", "用通知报时")]
    [InlineData("en", "Style", "Say it as a notice")]
    [InlineData("fr-FR", "Style", "Say it as a notice")]
    public void The_sample_speaks_the_bars_language(string language, string style, string say)
    {
        _world.Language = language;
        _world.Install(BuiltPlugins.Sample);
        _world.Runner.Begin();
        var tile = _world.AddTile(Words);
        _world.Until(() => _world.Runner.ViewOf(tile) is { Face: not null, Menu.Count: 1 }, () => "no face or menu");
        _world.Until(() => _world.Runner.FormOf(PluginTile.Parse(Starter)!) is not null, () => "no form");
        Assert.Equal(say, _world.Runner.ViewOf(tile).Menu[0].Text);
        Assert.Equal(style, _world.Runner.FormOf(PluginTile.Parse(Words)!)![0].Label);
        Assert.Equal(language.StartsWith("zh", StringComparison.Ordinal), _world.Runner.ViewOf(tile).Face!.Text!.Contains('\u9EDE') || _world.Runner.ViewOf(tile).Face!.Text!.Contains('\u70B9'));
        _world.Language = language == "en" ? "zh-TW" : "en";
        _world.Runner.LookChanged();
        _world.Until(() => _world.Runner.ViewOf(tile).Menu[0].Text == (language == "en" ? "以通知報時" : "Say it as a notice"), () => "the old language");
    }

    [Fact]
    public void A_plugin_has_things_opened_and_a_wrong_target_is_its_authors_mistake()
    {
        _world.UntilText(Run("open:https://example.com/"), "opened True");
        Assert.Equal(["https://example.com/"], _world.Opened);
        _world.UntilText(Run("open:ms-settings"), "ArgumentException");
        Assert.Single(_world.Opened);
    }

    /// <summary>What the contract warns of is a wait for the plugin's own; the bar's answers do come.</summary>
    [Fact]
    public void A_wait_for_an_answer_of_the_bars_ends()
    {
        _world.Items.Add(new BarItem(Guid.NewGuid(), "Word", "shortcut"));
        _world.UntilText(Run("result"), "1 item");
    }

    [Fact]
    public void A_start_that_throws_is_tried_again_and_its_reason_is_kept()
    {
        var data = Path.Combine(_world.Data, PluginRunner.DataName, "com.example.test");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "start.txt"), "throw");
        _world.Install(BuiltPlugins.Test);
        _world.Runner.Begin();
        var tile = _world.AddTest("keys");
        _world.UntilLogged("Failed, and is started again: it could not start");
        Assert.Contains("plugin> System.InvalidOperationException: thrown in Start", _world.Runner.LastLinesOf("com.example.test"));
        File.Delete(Path.Combine(data, "start.txt"));
        _world.UntilState(tile, PluginTileState.Running);
        Assert.Equal(2, _world.Processes.Count);
    }
}
