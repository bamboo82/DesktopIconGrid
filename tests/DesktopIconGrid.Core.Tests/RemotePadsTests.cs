using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Remote;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Core.Tests;

/// <summary>0.21.0 plan 55 WP0a: the pads, what their buttons may do, and what is approved.</summary>
[Collection("This device")]
public sealed class RemotePadsTests : IDisposable
{
    private readonly string? _id = ThisDevice.Id;
    private readonly bool _ofThisMachine = ThisDevice.IsOfThisMachine;

    public RemotePadsTests()
    {
        ThisDevice.Id = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        ThisDevice.IsOfThisMachine = true;
    }

    public void Dispose()
    {
        ThisDevice.Id = _id;
        ThisDevice.IsOfThisMachine = _ofThisMachine;
    }

    private static readonly Guid Item = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly PadAction[] OneOfEach =
    [
        new PadAction.Steps([new PadAction.SwitchTo(["chrome.exe"], "- YouTube"), new PadAction.Wait(200), new PadAction.Keys(["K"])]),
        new PadAction.Keys(["Ctrl", "Shift", "Escape"]),
        new PadAction.Type("您好 🙂"),
        new PadAction.SwitchTo(["notepad.exe", "code.exe"]),
        new PadAction.StartItem(Item),
        new PadAction.OpenWorkspace("Work"),
        new PadAction.Media(PadMedia.PlayPause),
        new PadAction.Wait(100),
    ];

    private static PadButton Button(PadAction action, int cell = 0, string label = "B") => new(Guid.NewGuid(), cell, label, action);

    private static RemotePad Pad(params PadButton[] buttons) => new(Guid.NewGuid(), "Pad", 3, buttons);

    private static JsonElement Section(params RemotePad[] pads) => RemotePads.Write(pads, null)!.Value;

    private static string Text(params RemotePad[] pads) => RemotePads.Write(pads, null)?.GetRawText() ?? "";

    // ---- in the layout ----

    [Fact]
    public void A_pad_with_every_action_is_written_and_read_back()
    {
        var pad = Pad([.. OneOfEach.Select((action, i) => Button(action, i, $"B{i}") with { Colour = "#5AAEFF", Symbol = new TextIcon("A", Bold: true) })]) with
        {
            Programs = ["chrome.exe"], Title = "- YouTube", StripName = "跳到", Strip = [Button(new PadAction.Keys(["0"]))],
        };
        var read = Assert.Single(RemotePads.Read(Section(pad)));
        Assert.Equal(Text(pad), Text(read));
        Assert.Equal((pad.Id, "Pad", 3, "- YouTube", "跳到"), (read.Id, read.Name, read.Columns, read.Title, read.StripName));
        Assert.Equal(OneOfEach.Select(action => action.GetType()), read.Buttons.Select(button => button.Action.GetType()));
        Assert.Equal(OneOfEach.Select(PadRules.HashOf), read.Buttons.Select(button => PadRules.HashOf(button.Action)));
        Assert.All(read.Buttons, button => Assert.True(PadRules.CanRun(button.Action)));
    }

    [Fact]
    public void The_pads_travel_with_the_layout_and_through_the_model()
    {
        var layout = new LauncherLayout { Pads = Section(Pad(Button(OneOfEach[0]))) };
        var text = layout.Pads!.Value.GetRawText();
        var folder = Directory.CreateTempSubdirectory("dig-pads-").FullName;
        try
        {
            var storage = new LayoutStorage(Path.Combine(folder, "layout.json"));
            storage.Save(LauncherModel.FromLayout(layout).ToLayout());
            Same(storage.Load().Layout);

            var profile = SyncProfile.FromJson(SyncProfile.FromLayout("Home", storage.Load().Layout, "PC", DateTimeOffset.UnixEpoch, "0.21.0").ToJson());
            Same(profile.Layout);

            Assert.Null(DataImport.Run(folder, Path.Combine(folder, "copy"), "E:", DateTimeOffset.UnixEpoch).Problem);
            Same(new LayoutStorage(Path.Combine(folder, "copy", "layout.json")).Load().Layout);

            // A version before this one: a property it does not know, written back.
            storage.Save(new LauncherLayout { ExtensionData = new() { ["pads"] = layout.Pads.Value } });
            Same(storage.Load().Layout);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        void Same(LauncherLayout read) => Assert.True(JsonElement.DeepEquals(JsonElement.Parse(text), read.Pads!.Value));
    }

    [Theory]
    [InlineData("7")]
    [InlineData("\"x\"")]
    [InlineData("{\"later\":true}")]
    [InlineData("[7, null, {}, {\"id\":3}, {\"id\":\"x\"}, {\"id\":\"00000000-0000-0000-0000-000000000000\"}]")]
    public void A_section_that_is_something_else_costs_nothing_and_stays(string section)
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, $"{{\"version\":1,\"items\":[],\"pads\":{section}}}");
            var loaded = new LayoutStorage(file).Load();
            Assert.Null(loaded.Error);
            Assert.Empty(RemotePads.Read(loaded.Layout.Pads));
            Assert.True(JsonElement.DeepEquals(JsonElement.Parse(section), RemotePads.Write([], loaded.Layout.Pads)!.Value));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void What_a_newer_version_wrote_stays_at_every_level()
    {
        var pad = Pad(Button(OneOfEach[1]), Button(OneOfEach[2], 1));
        var root = JsonNode.Parse(Text(pad))!.AsArray();
        root[0]!["glow"] = 1;
        root[0]!["buttons"]![0]!["hold"] = "x";
        root[0]!["buttons"]![1]!["action"] = JsonNode.Parse("{\"kind\":\"dance\",\"steps\":3}");
        root[0]!["buttons"]!.AsArray().Add(JsonNode.Parse("{\"kind\":\"slider\"}"));
        root.Add(JsonNode.Parse("{\"type\":\"folder\"}"));
        var section = JsonSerializer.SerializeToElement(root);

        var read = Assert.Single(RemotePads.Read(section));
        Assert.IsType<PadAction.Unknown>(read.Buttons[1].Action);
        Assert.True(JsonElement.DeepEquals(section, RemotePads.Write([read], section)!.Value));

        // Changed and deleted, the rest is still there; with fewer columns nothing is written twice.
        var written = JsonNode.Parse(RemotePads.Write([read with { Name = "New", Columns = 1, Buttons = [read.Buttons[0] with { Label = "L" }] }], section)!.Value.GetRawText())!.AsArray();
        Assert.Equal(2, written.Count);
        Assert.Equal(("New", 1, "x", "L"), ((string?)written[0]!["name"], (int?)written[0]!["glow"], (string?)written[0]!["buttons"]![0]!["hold"], (string?)written[0]!["buttons"]![0]!["label"]));
        Assert.Equal(2, written[0]!["buttons"]!.AsArray().Count);
        Assert.Equal("folder", (string?)Assert.Single(JsonNode.Parse(RemotePads.Write([], section)!.Value.GetRawText())!.AsArray())!["type"]);
    }

    [Fact]
    public void Odd_values_cost_a_button_at_most()
    {
        var id = Guid.NewGuid();
        var section = JsonElement.Parse($$"""
            [{"id":"{{id}}","name":"A\u202EB\n","columns":99,"programs":["chrome.exe","C:\\x.exe","cmd"],"buttons":[
              {"id":"{{Guid.NewGuid()}}","cell":0,"cell":2,"label":"{{new string('x', 99)}}","colour":"red","symbol":{"text":7 },"action":{"kind":"wait","milliseconds":"1" } },
              {"id":"{{Guid.NewGuid()}}","cell":2,"label":"same place"},
              {"id":"{{Guid.NewGuid()}}","cell":-1},{"id":"{{Guid.NewGuid()}}","cell":48},{"id":"{{Guid.NewGuid()}}","cell":1.5},5,null]},
             {"id":"{{id}}","name":"twice"}]
            """);
        var pad = Assert.Single(RemotePads.Read(section));
        Assert.Equal(("AB", RemotePads.MaxColumns), (pad.Name, pad.Columns));
        Assert.Equal(["chrome.exe"], pad.Programs);
        var button = Assert.Single(pad.Buttons);
        Assert.Equal((2, RemotePads.MaxLabelLength, null, null), (button.Cell, button.Label.Length, button.Colour, button.Symbol));
        Assert.Null(PadRules.Needs(button.Action));
        Assert.Equal(7, JsonNode.Parse(RemotePads.Write([pad], section)!.Value.GetRawText())![0]!["buttons"]!.AsArray().Count);
    }

    [Fact]
    public void There_are_at_most_twenty_and_the_others_stay()
    {
        var pads = Enumerable.Range(0, RemotePads.MaxPads + 1).Select(_ => Pad()).ToList();
        var section = JsonSerializer.SerializeToElement(new JsonArray([.. pads.Select(pad => JsonNode.Parse(Text(pad))![0]!.DeepClone())]));
        var read = RemotePads.Read(section);
        Assert.Equal(RemotePads.MaxPads, read.Count);
        Assert.Equal(RemotePads.MaxPads + 1, RemotePads.Write(read, section)!.Value.GetArrayLength());
    }

    // ---- what runs ----

    [Fact]
    public void Only_whole_actions_run()
    {
        PadAction[] wrong =
        [
            new PadAction.Unknown(),
            new PadAction.Steps([]),
            new PadAction.Steps([new PadAction.Steps([new PadAction.Wait(1)])]),
            new PadAction.Steps([new PadAction.Keys(["K"]), new PadAction.Unknown()]),
            new PadAction.Steps([.. Enumerable.Repeat(new PadAction.Wait(1), PadAction.MaxSteps + 1)]),
            new PadAction.Steps([new PadAction.Wait(5000), new PadAction.Wait(5000), new PadAction.Wait(1)]),
            new PadAction.Wait(0), new PadAction.Wait(-1), new PadAction.Wait(5001),
            new PadAction.Keys([]), new PadAction.Keys(["k"]), new PadAction.Keys(["K", "Ctrl"]), new PadAction.Keys(["A", "B"]), new PadAction.Keys(["Ctrl", "Ctrl"]),
            new PadAction.Type(""), new PadAction.Type("a\nb"), new PadAction.Type("a\u202Eb"), new PadAction.Type(new string('a', PadAction.MaxText + 1)), new PadAction.Type("\uD83D"),
            new PadAction.SwitchTo([]), new PadAction.SwitchTo(["cmd"]), new PadAction.SwitchTo([@"C:\a.exe"]), new PadAction.SwitchTo(["a.exe"], " "), new PadAction.SwitchTo([.. Enumerable.Repeat("a.exe", 11)]),
            new PadAction.StartItem(Guid.Empty), new PadAction.OpenWorkspace(""), new PadAction.OpenWorkspace("a\nb"), new PadAction.Media((PadMedia)99),
        ];
        Assert.All(wrong, action => Assert.True(!PadRules.CanRun(action) && PadRules.Needs(action) is null && PadRules.HashOf(action) is null, action.ToString()));
        Assert.All(OneOfEach, action => Assert.True(PadRules.CanRun(action), action.ToString()));
        Assert.True(PadRules.CanRun(new PadAction.Keys(["Win"])));
        Assert.True(PadRules.CanRun(new PadAction.OpenWorkspace("Multi Launch")));
        Assert.DoesNotContain("pa55", $"{new PadAction.Type("pa55")}", StringComparison.Ordinal);
    }

    [Fact]
    public void A_button_needs_the_ticks_of_all_it_does()
    {
        Assert.Equal(
            [PhoneTicks.Input, PhoneTicks.Input, PhoneTicks.Input, PhoneTicks.Input, PhoneTicks.Bar, PhoneTicks.Bar, PhoneTicks.Media, PhoneTicks.None],
            OneOfEach.Select(PadRules.Needs));
        var both = new PadAction.Steps([new PadAction.StartItem(Item), new PadAction.Media(PadMedia.Mute)]);
        Assert.Equal(PhoneTicks.Bar | PhoneTicks.Media, PadRules.Needs(both));
        Assert.Equal(new PhoneVerdict(false, PhoneTicks.Bar), PhoneMessages.Check(PhoneMessage.PadButton, PhoneTicks.Media, PadRules.Needs(both)));
        Assert.False(PhoneMessages.Check(PhoneMessage.PadButton, (PhoneTicks)63, PadRules.Needs(new PadAction.Unknown())).Allowed);
    }

    // ---- approval ----

    [Fact]
    public void Every_step_is_in_the_hash_and_only_keys_and_text_need_one()
    {
        Assert.Equal([true, true, true, false, false, false, false, false], OneOfEach.Select(action => PadRules.HashOf(action) is not null));
        PadAction With(params PadAction[] steps) => new PadAction.Steps([.. steps]);
        var k = new PadAction.Keys(["K"]);
        PadAction[] different =
        [
            k, new PadAction.Keys(["Shift", "K"]), new PadAction.Type("K"), new PadAction.Type("k"), With(k, k), With(k, new PadAction.Wait(1)), With(new PadAction.Wait(1), k), With(k, new PadAction.Wait(2)),
            With(new PadAction.SwitchTo(["a.exe"]), k), With(new PadAction.SwitchTo(["b.exe"]), k), With(new PadAction.SwitchTo(["a.exe", "b.exe"]), k), With(new PadAction.SwitchTo(["a.exe"], "b"), k),
            With(new PadAction.StartItem(Item), k), With(new PadAction.StartItem(Guid.NewGuid()), k), With(new PadAction.OpenWorkspace("A"), k), With(new PadAction.Media(PadMedia.Mute), k), With(new PadAction.Media(PadMedia.Next), k),
        ];
        Assert.Equal(different.Length, different.Select(PadRules.HashOf).Distinct().Count());
        Assert.All(different, action => Assert.Equal(64, PadRules.HashOf(action)!.Length));
        Assert.Equal("b838c70f", PadRules.HashOf(k)![..8]); // a change of its form would pause every button of every PC
    }

    [Fact]
    public void Made_here_is_approved_and_what_arrived_is_paused()
    {
        var trust = new CommandTrust(null);
        var mine = Pad(Button(new PadAction.Keys(["K"])), Button(new PadAction.Media(PadMedia.Next), 1));
        Assert.True(RemotePads.IsPaused(mine.Buttons[0], trust));
        Assert.False(RemotePads.IsPaused(mine.Buttons[1], trust)); // nothing to approve
        Assert.Equal(1, RemotePads.ApproveSaved([], [mine], trust));
        Assert.False(RemotePads.IsPaused(mine.Buttons[0], trust));

        // Changed here from something approved here.
        var changed = mine with { Buttons = [mine.Buttons[0] with { Action = new PadAction.Type("hello") }] };
        Assert.Equal(1, RemotePads.ApproveSaved([mine], [changed], trust));
        Assert.False(RemotePads.IsPaused(changed.Buttons[0], trust));

        // Changed on another PC: the same button, other steps.
        var arrived = changed with { Buttons = [changed.Buttons[0] with { Action = new PadAction.Type("bad") }] };
        Assert.True(RemotePads.IsPaused(arrived.Buttons[0], trust));
        Assert.Equal(0, RemotePads.ApproveSaved([arrived], [arrived with { Name = "renamed here" }], trust));
        Assert.True(RemotePads.IsPaused(arrived.Buttons[0], trust));
    }

    [Fact]
    public void An_arrived_button_stays_paused_when_it_is_edited_or_copied_here()
    {
        var trust = new CommandTrust(null);
        var arrived = Pad(Button(new PadAction.Steps([new PadAction.Type("bad"), new PadAction.Keys(["Enter"])])), Button(new PadAction.Unknown(), 1));
        var edited = arrived.Buttons[0] with { Action = new PadAction.Steps([new PadAction.Type("bad"), new PadAction.Keys(["Enter"]), new PadAction.Wait(1)]) };
        var copy = arrived.Duplicate("copy");
        var again = copy.Duplicate("copy of the copy");
        var after = new[]
        {
            arrived with { Buttons = [edited, arrived.Buttons[1] with { Action = new PadAction.Type("x") }] },
            copy with { Buttons = [copy.Buttons[0] with { Action = new PadAction.Type("bad, a little changed") }] },
            again,
            Pad(Button(arrived.Buttons[0].Action)), // the same steps under a new id
        };
        Assert.Equal(0, RemotePads.ApproveSaved([arrived], after, trust));
        Assert.All(after.SelectMany(pad => pad.Buttons).Where(button => PadRules.HashOf(button.Action) is not null), button => Assert.True(RemotePads.IsPaused(button, trust)));

        // Approved in the approval window, then all of that is the owner's.
        trust.Approve(PadRules.HashOf(arrived.Buttons[0].Action)!);
        Assert.Equal(1, RemotePads.ApproveSaved([arrived], [arrived with { Buttons = [edited] }], trust));
    }

    [Fact]
    public void Several_approvals_are_one_change_and_all_pads_fit()
    {
        var trust = new CommandTrust(null);
        var changes = 0;
        trust.Changed += (_, _) => changes++;
        var buttons = Enumerable.Range(0, 48).Select(i => Button(new PadAction.Type($"text {i}"), i % 18)).ToList();
        Assert.Equal(48, RemotePads.ApproveSaved([], [Pad([.. buttons])], trust));
        Assert.Equal(1, changes);
        Assert.All(buttons, button => Assert.False(RemotePads.IsPaused(button, trust)));
        Assert.Equal(0, RemotePads.ApproveSaved([], [Pad([.. buttons])], trust));
        Assert.Equal(1, changes);
        Assert.True(CommandTrust.MaxEntries >= RemotePads.MaxPads * ((RemotePads.MaxColumns * RemotePads.MaxRows) + RemotePads.MaxStrip));
    }

    // ---- which pad ----

    [Theory]
    [InlineData("Song - YouTube", true)]
    [InlineData("Song - YouTube - Google Chrome", true)]
    [InlineData("(3) Song - YouTube - Google Chrome", true)]
    [InlineData("Song - YouTube and 3 more pages - Personal - Microsoft\u200B Edge", true)]
    [InlineData("Song - YouTube 和其他 3 個頁面 - 個人 - Microsoft Edge", true)]
    [InlineData("How - YouTube Music works - YouTube - Google Chrome", true)]
    [InlineData("Song - YouTube Music - Google Chrome", false)]
    [InlineData("YouTube - Google Chrome", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_title_rule_is_met_by_the_page_and_the_browsers_words(string? title, bool met) => Assert.Equal(met, PadRules.TitleHas(title, ReadyMadePads.YouTubeTitle));

    [Fact]
    public void The_pad_for_the_window_in_front_is_the_most_exact_one()
    {
        var chrome = Pad() with { Name = "Chrome", Programs = ["chrome.exe"] };
        var youTube = ReadyMadePads.YouTube(label => $"{label}");
        var none = Pad();
        RemotePad[] pads = [none, chrome, youTube];
        Assert.Equal("YouTube", RemotePads.For(pads, "Chrome.exe", "Song - YouTube - Google Chrome")?.Name);
        Assert.Equal("Chrome", RemotePads.For(pads, "chrome.exe", "News - Google Chrome")?.Name);
        Assert.Equal("YouTube", RemotePads.For(pads, "msedge.exe", "Song - YouTube")?.Name);
        Assert.Null(RemotePads.For(pads, "msedge.exe", "News"));
        Assert.Null(RemotePads.For(pads, null, null));
    }

    [Fact]
    public void The_youtube_pad_is_whole()
    {
        var pad = ReadyMadePads.YouTube(label => $"{label}");
        Assert.Equal(Enum.GetNames<YouTubeLabel>().Order(), pad.AllButtons.Select(button => button.Label).Append(pad.StripName!).Order());
        Assert.All(pad.AllButtons, button => Assert.Equal(PhoneTicks.Input, PadRules.Needs(button.Action)));
        Assert.All(pad.AllButtons, button => Assert.IsType<PadAction.SwitchTo>(PadRules.StepsOf(button.Action)[0]));
        Assert.Equal(Text(pad), Text(Assert.Single(RemotePads.Read(Section(pad)))));
        Assert.Equal(17, RemotePads.ApproveSaved([], [pad], new CommandTrust(null)));

        // The same keys on every PC: approved once here, another one of these is approved too.
        Assert.Equal(pad.AllButtons.Select(b => PadRules.HashOf(b.Action)), ReadyMadePads.YouTube(_ => "x").AllButtons.Select(b => PadRules.HashOf(b.Action)));
    }
}
