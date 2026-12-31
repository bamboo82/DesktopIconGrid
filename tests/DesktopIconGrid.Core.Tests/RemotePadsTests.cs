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
        Assert.Null(pad.Programs); // not understood whole: it follows nothing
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
    public void Every_step_is_in_the_hash_and_only_keys_text_and_switching_need_approval()
    {
        Assert.Equal([true, true, true, true, false, false, false, false], OneOfEach.Select(PadRules.NeedsApproval));
        Assert.All(OneOfEach, action => Assert.NotNull(PadRules.HashOf(action)));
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
        Assert.True(RemotePads.IsPaused(mine.Buttons[0].Action, trust));
        Assert.False(RemotePads.IsPaused(mine.Buttons[1].Action, trust)); // nothing to approve
        Assert.Equal(new PadsApproved(2, true), RemotePads.ApproveSaved([], [mine], trust)); // the second is recorded as made here
        Assert.False(RemotePads.IsPaused(mine.Buttons[0].Action, trust));

        // Changed here from something approved here.
        var changed = mine with { Buttons = [mine.Buttons[0] with { Action = new PadAction.Type("hello") }] };
        Assert.Equal(1, RemotePads.ApproveSaved([mine], [changed], trust).Approved);
        Assert.False(RemotePads.IsPaused(changed.Buttons[0].Action, trust));

        // Changed on another PC: the same button, other steps.
        var arrived = changed with { Buttons = [changed.Buttons[0] with { Action = new PadAction.Type("bad") }] };
        Assert.True(RemotePads.IsPaused(arrived.Buttons[0].Action, trust));
        Assert.Equal(0, RemotePads.ApproveSaved([arrived], [arrived with { Name = "renamed here" }], trust).Approved);
        Assert.True(RemotePads.IsPaused(arrived.Buttons[0].Action, trust));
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
        Assert.Equal(0, RemotePads.ApproveSaved([arrived], after, trust).Approved);
        Assert.All(after.SelectMany(pad => pad.Buttons).Where(button => PadRules.HashOf(button.Action) is not null), button => Assert.True(RemotePads.IsPaused(button.Action, trust)));

        // Approved in the approval window, then all of that is the owner's.
        Assert.True(RemotePads.Approve(arrived.Buttons[0], trust));
        Assert.Equal(1, RemotePads.ApproveSaved([arrived], [arrived with { Buttons = [edited] }], trust).Approved);
    }

    [Fact]
    public void Several_approvals_are_one_change_and_all_pads_fit()
    {
        var trust = new CommandTrust(null);
        var changes = 0;
        trust.Changed += (_, _) => changes++;
        var buttons = Enumerable.Range(0, 48).Select(i => Button(new PadAction.Type($"text {i}"), i % 18)).ToList();
        Assert.Equal(48, RemotePads.ApproveSaved([], [Pad([.. buttons])], trust).Approved);
        Assert.Equal(1, changes);
        Assert.All(buttons, button => Assert.False(RemotePads.IsPaused(button.Action, trust)));
        Assert.Equal(0, RemotePads.ApproveSaved([], [Pad([.. buttons])], trust).Approved);
        Assert.Equal(1, changes);
        Assert.True(CommandTrust.MaxPadEntries >= RemotePads.MaxPads * ((RemotePads.MaxColumns * RemotePads.MaxRows) + RemotePads.MaxStrip));
    }

    [Fact]
    public void An_arrived_button_without_keys_acts_and_stays_an_arrived_one()
    {
        var trust = new CommandTrust(null);
        var next = new PadAction.Media(PadMedia.Next);
        var arrived = Pad(Button(new PadAction.Steps([next])));
        Assert.Equal(PadAnswerKind.Yes, RemotePads.MayAct(arrived.Buttons[0], trust, PhoneTicks.Media).Kind);
        RemotePad With(params PadAction[] steps) => arrived with { Buttons = [arrived.Buttons[0] with { Action = new PadAction.Steps([.. steps]) }] };

        // Saved unchanged, then edited twice: it never becomes one made here.
        Assert.Equal(0, RemotePads.ApproveSaved([arrived], [arrived], trust).Approved);
        var edited = With(next, new PadAction.Wait(1));
        Assert.Equal(0, RemotePads.ApproveSaved([arrived], [edited], trust).Approved);
        var withKey = With(next, new PadAction.Wait(1), new PadAction.Keys(["K"]));
        Assert.Equal(0, RemotePads.ApproveSaved([edited], [withKey], trust).Approved);
        Assert.Equal(PadAnswerKind.Paused, RemotePads.MayAct(withKey.Buttons[0], trust, PhoneTicks.All).Kind);

        // The same, made here.
        var mine = Pad(Button(new PadAction.Steps([next])));
        Assert.Equal(1, RemotePads.ApproveSaved([], [mine], trust).Approved);
        var mineWithKey = mine with { Buttons = [mine.Buttons[0] with { Action = new PadAction.Steps([next, new PadAction.Keys(["K"])]) }] };
        Assert.Equal(1, RemotePads.ApproveSaved([mine], [mineWithKey], trust).Approved);
        Assert.Equal(PadAnswerKind.Yes, RemotePads.MayAct(mineWithKey.Buttons[0], trust, PhoneTicks.All).Kind);
    }

    [Fact]
    public void An_id_used_twice_approves_nothing_that_arrived()
    {
        var trust = new CommandTrust(null);
        var mine = Button(new PadAction.Keys(["K"]));
        RemotePads.ApproveSaved([], [Pad(mine)], trust);
        var twin = mine with { Action = new PadAction.Type("bad") };

        // As pads that were not read by this version would have it, in either order.
        foreach (var before in new RemotePad[][] { [Pad(mine), Pad(twin)], [Pad(twin), Pad(mine)] })
        {
            Assert.Equal(0, RemotePads.ApproveSaved(before, before, trust).Approved);
            var edited = before.Select(pad => pad with { Buttons = [pad.Buttons[0] with { Action = new PadAction.Steps([pad.Buttons[0].Action, new PadAction.Wait(1)]) }] }).ToList();
            Assert.Equal(0, RemotePads.ApproveSaved(before, edited, trust).Approved);
            Assert.True(RemotePads.IsPaused(twin.Action, trust));
        }

        // Read: the later one is no button, and stays as it was.
        var strip = Pad(Button(new PadAction.Wait(1)), mine with { Cell = 1 }) with { Strip = [twin] };
        var section = JsonElement.Parse($"[{Text(Pad(mine)).Trim()[1..^1]},{Text(Pad(twin)).Trim()[1..^1]},{Text(strip).Trim()[1..^1]}]");
        var read = RemotePads.Read(section);
        Assert.Equal([1, 0, 1], read.Select(pad => pad.AllButtons.Count()));
        Assert.True(JsonElement.DeepEquals(section, RemotePads.Write(read, section)!.Value));
    }

    [Fact]
    public void The_one_question_says_why_not()
    {
        var trust = new CommandTrust(null);
        var key = Button(new PadAction.Steps([new PadAction.StartItem(Item), new PadAction.Keys(["K"])]));
        Assert.Equal(new PadAnswer(PadAnswerKind.CannotRun), RemotePads.MayAct(Button(new PadAction.Type("a\nb")), trust, PhoneTicks.All));
        Assert.Equal(new PadAnswer(PadAnswerKind.Paused), RemotePads.MayAct(key, trust, PhoneTicks.None));
        Assert.True(RemotePads.Approve(key, trust));
        Assert.Equal(new PadAnswer(PadAnswerKind.NotTicked, PhoneTicks.Input), RemotePads.MayAct(key, trust, PhoneTicks.Bar));
        Assert.Equal(new PadAnswer(PadAnswerKind.Yes), RemotePads.MayAct(key, trust, PhoneTicks.Bar | PhoneTicks.Input));
        Assert.True(RemotePads.IsPaused(new PadAction.Type("a\nb"), trust));
        Assert.False(RemotePads.Approve(Button(new PadAction.Unknown()), trust));

        ThisDevice.IsOfThisMachine = false;
        Assert.Equal(new PadsApproved(1, false), RemotePads.ApproveSaved([], [Pad(Button(new PadAction.Type("until the end")))], trust));
    }

    [Fact]
    public void Approvals_of_pads_go_with_their_buttons_and_push_out_no_others()
    {
        var folder = Directory.CreateTempSubdirectory("dig-pads-").FullName;
        try
        {
            var file = Path.Combine(folder, CommandTrust.FileName);
            var now = DateTimeOffset.UnixEpoch;
            var trust = new CommandTrust(file, () => now);
            var tile = new string('a', 64);
            trust.Approve(tile);
            now = now.AddDays(1);
            var first = Pad(Button(new PadAction.Keys(["K"])), Button(new PadAction.Wait(7), 1));
            RemotePads.ApproveSaved([], [first], trust);
            Assert.Equal(new PadsApproved(0, true), RemotePads.ApproveSaved([first], [first with { Buttons = [first.Buttons[1]] }], trust));
            trust = new CommandTrust(file, () => now);
            Assert.True(RemotePads.IsPaused(first.Buttons[0].Action, trust));
            Assert.True(trust.IsApproved(PadRules.HashOf(first.Buttons[1].Action)!));
            Assert.True(trust.IsApproved(tile));

            now = now.AddDays(1);
            trust.ApprovePadButtons([.. Enumerable.Range(0, CommandTrust.MaxPadEntries).Select(i => i.ToString("x64"))]);
            Assert.True(trust.IsApproved(tile));
            Assert.False(trust.IsApproved(PadRules.HashOf(first.Buttons[1].Action)!)); // the oldest pad approval
            Assert.True(trust.IsApproved(0.ToString("x64")));
            Assert.ThrowsAny<ArgumentException>(() => trust.ApprovePadButtons([new string('b', 64), " "]));
            Assert.False(trust.IsApproved(new string('b', 64)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // ---- half characters (review 82 D3) ----

    [Theory]
    [InlineData("\"name\":\"Pad\"", "\"name\":\"P\\uD800ad\"")]
    [InlineData("\"label\":\"B\"", "\"label\":\"\\uDC00\"")]
    [InlineData("\"programs\":[\"chrome.exe\"]", "\"programs\":[\"chr\\uD83Dome.exe\"]")]
    [InlineData("\"title\":\"- YouTube\"", "\"title\":\"- YouTube\\uD800\"")]
    [InlineData("\"name\":\"Pad\"", "\"name\":\"Pad\",\"\\uD800\":1,\"\\uD801\":2")]
    [InlineData("\"text\":\"hello\"", "\"text\":\"hel\\uD800\\uD800lo\"")]
    public void Half_a_character_costs_what_it_is_in_and_stops_no_save(string from, string to)
    {
        var pad = Pad(Button(new PadAction.Type("hello")), Button(new PadAction.Wait(1), 1, "other")) with { Programs = ["chrome.exe"], Title = "- YouTube" };
        var compact = JsonSerializer.Serialize(Section(pad), JsonSerializerOptions.Web);
        Assert.Contains(from, compact, StringComparison.Ordinal);
        var section = compact.Replace(from, to, StringComparison.Ordinal);
        Assert.Equal(1, RemotePads.Read(JsonElement.Parse(section)).Count(p => p.Id == pad.Id)); // also when nothing cleaned it before
        Assert.NotNull(RemotePads.Write(RemotePads.Read(JsonElement.Parse(section)), JsonElement.Parse(section)));

        var folder = Directory.CreateTempSubdirectory("dig-pads-").FullName;
        try
        {
            var file = Path.Combine(folder, "layout.json");
            File.WriteAllText(file, $"{{\"version\":1,\"items\":[],\"pads\":{section}}}");
            var storage = new LayoutStorage(file);
            var loaded = storage.Load();
            Assert.Null(loaded.Error);
            storage.Save(loaded.Layout); // threw before
            var profile = SyncProfile.FromJson(SyncProfile.FromLayout("Home", loaded.Layout, "PC", DateTimeOffset.UnixEpoch, "0.21.0").ToJson());
            var read = Assert.Single(RemotePads.Read(storage.Load().Layout.Pads));
            Assert.Equal(Text(read), Text(Assert.Single(RemotePads.Read(profile.Layout.Pads))));
            Assert.Equal("other", read.Buttons[1].Label);
            var isRule = from.Contains("programs", StringComparison.Ordinal) || from.Contains("title", StringComparison.Ordinal);
            Assert.Equal(isRule, RemotePads.For([read], "chrome.exe", "Song - YouTube") is null);
            Assert.Equal(from.Contains("text", StringComparison.Ordinal), !PadRules.CanRun(read.Buttons[0].Action));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"a":"\uD83D\uDE42 \\uD800 \n"}""", null)]
    [InlineData("""["\uD83D","\uDE42"]""", """["\uFFFD","\uFFFD"]""")]
    [InlineData("""["\uD83D\uD83D\uDE42","\\\uD800","\ud83dx"]""", """["\uFFFD\uD83D\uDE42","\\\uFFFD","\uFFFDx"]""")]
    public void Only_halves_are_replaced(string json, string? expected) => Assert.Equal(expected ?? json, PadSectionConverter.WithoutHalves(json));

    // ---- read strictly ----

    [Theory]
    [InlineData("\"title\":7")]
    [InlineData("\"title\":\" \"")]
    [InlineData("\"title\":[\"- YouTube\"]")]
    public void A_title_that_is_not_understood_follows_nothing_and_stays(string title)
    {
        var section = JsonElement.Parse($$"""[{"id":"{{Guid.NewGuid()}}","name":"P","columns":3,"programs":["chrome.exe"],{{title}},"buttons":[]}]""");
        var pad = Assert.Single(RemotePads.Read(section));
        Assert.Null(RemotePads.For([pad], "chrome.exe", "Anything"));
        Assert.True(JsonElement.DeepEquals(section, RemotePads.Write([pad], section)!.Value));
        var written = JsonNode.Parse(RemotePads.Write([pad with { Programs = ["code.exe"] }], section)!.Value.GetRawText())![0]!;
        Assert.Equal(("code.exe", null), ((string?)written["programs"]![0], written["title"])); // the owner gave it another rule
    }

    [Fact]
    public void An_action_with_a_property_this_version_does_not_know_does_nothing_and_stays()
    {
        var pad = Pad(Button(new PadAction.Steps([new PadAction.Keys(["K"])])));
        foreach (var path in new[] { "action", "step" })
        {
            var root = JsonNode.Parse(Text(pad))!.AsArray();
            var action = root[0]!["buttons"]![0]!["action"]!;
            (path == "action" ? action : action["steps"]![0]!)["hold"] = 500;
            var section = JsonSerializer.SerializeToElement(root);
            var read = Assert.Single(RemotePads.Read(section));
            Assert.False(PadRules.CanRun(read.Buttons[0].Action));
            var renamed = RemotePads.Write([read with { Name = "New" }], section)!.Value.GetRawText();
            Assert.Contains("\"hold\"", renamed, StringComparison.Ordinal);
            Assert.Contains("\"K\"", renamed, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("K.exe", true)] // the letter K
    [InlineData("\u212A.exe", true)] // the Kelvin sign: another letter, see below
    [InlineData("記事本.exe", true)]
    [InlineData("記事本 2.exe", true)]
    [InlineData("𠮷.exe", true)] // a letter of two units
    [InlineData("é.exe", true)]
    [InlineData("e\u0301.exe", true)]
    [InlineData("記\u200B事.exe", false)]
    [InlineData("a\u202Eexe.exe", false)]
    [InlineData("a\u3000b.exe", false)]
    [InlineData("a\uFF1Ab.exe", false)] // looks like a colon
    [InlineData("記/事.exe", false)]
    [InlineData("a\uD800.exe", false)]
    public void Programs_are_named_in_letters_of_any_script(string name, bool isOne) => Assert.Equal(isOne, PadRules.CanRun(new PadAction.SwitchTo([name])));

    [Fact]
    public void Two_names_are_one_program_in_the_hash_exactly_when_they_match_the_same_window()
    {
        string[] names = ["K.exe", "k.EXE", "\u212A.exe", "記事本.exe", "記事本.EXE", "é.exe", "É.exe", "e\u0301.exe", "i.exe", "I.exe", "\u0130.exe", "\u0131.exe", "ß.exe", "\u1E9E.exe", "ſ.exe", "s.exe", "ς.exe", "σ.exe", "Σ.exe"];
        foreach (var one in names)
        {
            foreach (var other in names)
            {
                var isSame = PadRules.HashOf(new PadAction.SwitchTo([one])) == PadRules.HashOf(new PadAction.SwitchTo([other]));
                Assert.Equal(isSame, RemotePads.For([Pad() with { Programs = [one] }], other, null) is not null);
            }
        }

        Assert.NotNull(RemotePads.For([Pad() with { Programs = ["記事本.exe"] }], "記事本.EXE", null));
        Assert.Null(RemotePads.For([Pad() with { Programs = ["K.exe"] }], "\u212A.exe", null));
    }

    [Fact]
    public void Half_characters_are_in_no_title_or_workspace_and_a_cut_label_reads_the_same()
    {
        Assert.False(PadRules.CanRun(new PadAction.SwitchTo(["a.exe"], "x\uD800")));
        Assert.False(PadRules.CanRun(new PadAction.OpenWorkspace("x\uD800")));
        var label = new string('a', RemotePads.MaxLabelLength - 1) + " bcd";
        var once = Text(Pad(Button(new PadAction.Wait(1), 0, label)));
        Assert.Equal(new string('a', RemotePads.MaxLabelLength - 1), (string?)JsonNode.Parse(once)![0]!["buttons"]![0]!["label"]);
        Assert.Equal(once, Text([.. RemotePads.Read(JsonElement.Parse(once))]));
    }

    // ---- which pad ----

    [Theory]
    [InlineData("Song - YouTube", true)]
    [InlineData("Song - YouTube - Google Chrome", true)]
    [InlineData("(3) Song - YouTube - Google Chrome", true)]
    [InlineData("Song - YouTube and 3 more pages - Personal - Microsoft\u200B Edge", true)]
    [InlineData("Song - YouTube 和其他 3 個頁面 - 個人 - Microsoft Edge", true)]
    [InlineData("Song - YouTube 和另外 1 个页面 - 个人 - Microsoft\u200B Edge", true)]
    [InlineData("Song - YouTube and 1 more page - Personal - Microsoft Edge", true)]
    [InlineData("How to use - YouTube and more - Google Chrome", false)]
    [InlineData("- YouTube and 3 more pages of news - Google Chrome", false)]
    [InlineData("Song - YouTube - my notes - Google Chrome", false)]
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
        Assert.Equal(17, RemotePads.ApproveSaved([], [pad], new CommandTrust(null)).Approved);

        // The same keys on every PC: approved once here, another one of these is approved too.
        Assert.Equal(pad.AllButtons.Select(b => PadRules.HashOf(b.Action)), ReadyMadePads.YouTube(_ => "x").AllButtons.Select(b => PadRules.HashOf(b.Action)));
    }
}
