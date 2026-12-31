using DesktopIconGrid.Core.Remote;

namespace DesktopIconGrid.Core.Tests;

/// <summary>0.21.0 plan 55 WP0a: what a phone's messages become, and that nothing stays down (rule 12).</summary>
public sealed class InputPlanTests
{
    private readonly InputPlanner _planner = new();
    private long _now = 1000;

    /// <summary>The plan as short words: "Ctrl+" down, "Ctrl-" up, "'a+" a unit of text.</summary>
    private string Plan(InputMessage message)
    {
        var plan = _planner.Plan(message, _now);
        Assert.True(plan.Refusal == InputRefusal.None || plan.Inputs.Count == 0);
        return plan.Refusal == InputRefusal.None ? Words(plan.Inputs) : plan.Refusal.ToString();
    }

    private static string Words(IEnumerable<PlannedInput> inputs) => string.Join(' ', inputs.Select(input => input switch
    {
        PlannedInput.PointerBy by => $"move {by.X},{by.Y}",
        PlannedInput.WheelBy by => $"{(by.Sideways ? "side" : "wheel")} {by.Amount}",
        PlannedInput.ButtonIs button => $"{button.Button}{(button.Down ? '+' : '-')}",
        PlannedInput.KeyIs key => $"{key.Key.Name}{(key.Down ? '+' : '-')}",
        PlannedInput.UnitIs unit => $"'{(char.IsSurrogate(unit.Unit) ? $"{(int)unit.Unit:X4}" : unit.Unit.ToString())}{(unit.Down ? '+' : '-')}",
        PlannedInput.CharacterKey key => $"[{key.Unit}]",
        _ => "?",
    }));

    private static InputMessage.Key Press(string name) => new(name, PressKind.Press);

    // ---- the pointer ----

    [Fact]
    public void Moves_are_whole_pixels_and_the_rest_waits()
    {
        Assert.Equal("move 3,-2", Plan(new InputMessage.Move(3.4, -2.6)));
        Assert.Equal("move 0,-1", Plan(new InputMessage.Move(0.4, -0.6)));
        Assert.Equal("", Plan(new InputMessage.Move(0.1, 0)));
        Assert.Equal("move 1,0", Plan(new InputMessage.Move(0.2, 0)));
        Assert.Equal("move 2000,-2000", Plan(new InputMessage.Move(1e9, -1e9)));
        Assert.Equal("NotValid", Plan(new InputMessage.Move(double.NaN, 0)));
        Assert.Equal("NotValid", Plan(new InputMessage.Move(0, double.PositiveInfinity)));
    }

    [Fact]
    public void The_wheel_turns_both_ways_in_windows_units()
    {
        Assert.Equal("wheel -120", Plan(new InputMessage.Wheel(1, 0)));
        Assert.Equal("wheel 60 side 30", Plan(new InputMessage.Wheel(-0.5, 0.25)));
        Assert.Equal("wheel -1200 side -1200", Plan(new InputMessage.Wheel(500, -500)));
        Assert.Equal("", Plan(new InputMessage.Wheel(0.004, 0)));
        Assert.Equal("Ctrl+ wheel 120 Ctrl-", Plan(new InputMessage.Wheel(-1.004, 0, Zoom: true)));
        Assert.Equal("NotValid", Plan(new InputMessage.Wheel(double.NaN, 0)));
    }

    [Fact]
    public void Buttons_click_and_are_held()
    {
        Assert.Equal("Right+ Right-", Plan(new InputMessage.Button(RemoteButton.Right, PressKind.Press)));
        Assert.Equal("Left+", Plan(new InputMessage.Button(RemoteButton.Left, PressKind.Down)));
        Assert.Equal("", Plan(new InputMessage.Button(RemoteButton.Left, PressKind.Down)));
        Assert.Equal("move 5,5", Plan(new InputMessage.Move(5, 5)));
        Assert.Equal("Left-", Plan(new InputMessage.Button(RemoteButton.Left, PressKind.Up)));
        Assert.Equal("", Plan(new InputMessage.Button(RemoteButton.Left, PressKind.Up)));
        Assert.Equal("NotValid", Plan(new InputMessage.Button((RemoteButton)9, PressKind.Press)));
        Assert.Equal("NotValid", Plan(new InputMessage.Button(RemoteButton.Left, (PressKind)9)));
    }

    // ---- keys ----

    [Fact]
    public void A_modifier_is_for_the_next_key_or_held()
    {
        Assert.Equal("", Plan(new InputMessage.Modifier("Ctrl", ModifierKind.Once)));
        Assert.Equal("", Plan(new InputMessage.Modifier("Shift", ModifierKind.Once)));
        Assert.False(_planner.IsHolding);
        Assert.Equal("Ctrl+ Shift+ Escape+ Escape- Shift- Ctrl-", Plan(Press("Escape")));
        Assert.Equal("Escape+ Escape-", Plan(Press("Escape")));

        Assert.Equal("Alt+", Plan(new InputMessage.Modifier("Alt", ModifierKind.Held)));
        Assert.Equal("Tab+ Tab-", Plan(Press("Tab")));
        Assert.Equal("Tab+ Tab-", Plan(Press("Tab")));
        Assert.Equal("Alt-", Plan(new InputMessage.Modifier("Alt", ModifierKind.Off)));
        Assert.Equal("", Plan(new InputMessage.Modifier("Alt", ModifierKind.Off)));

        Assert.Equal("", Plan(new InputMessage.Modifier("Ctrl", ModifierKind.Once)));
        Assert.Equal("Ctrl+ Left+ Left- Ctrl-", Plan(new InputMessage.Button(RemoteButton.Left, PressKind.Press)));
        Assert.Equal("", Plan(new InputMessage.Modifier("Win", ModifierKind.Once)));
        Assert.Equal("", Plan(new InputMessage.Modifier("Win", ModifierKind.Off)));
        Assert.Equal("D+ D-", Plan(Press("D")));
    }

    [Fact]
    public void Only_named_keys_are_pressed()
    {
        Assert.All(new[] { "", "a", "enter", "VK_LWIN", "Power", "Sleep", "0x5B", null }, name => Assert.Equal("NotValid", Plan(Press(name!))));
        Assert.Equal("NotValid", Plan(new InputMessage.Modifier("A", ModifierKind.Held)));
        Assert.Equal("NotValid", Plan(new InputMessage.Modifier("Ctrl", (ModifierKind)7)));
    }

    [Fact]
    public void A_phone_without_the_keyboard_has_three_keys()
    {
        Assert.Equal("BrowserBack+ BrowserBack-", Plan(new InputMessage.BrowserKey("BrowserBack")));
        Assert.Equal("F11+ F11-", Plan(new InputMessage.BrowserKey("F11")));
        Assert.All(new[] { "Space", "F", "Enter", "F4", "BrowserRefresh", null }, name => Assert.Equal("NotValid", Plan(new InputMessage.BrowserKey(name!))));
        Assert.All(RemoteKeys.OfMedia, name => Assert.NotNull(RemoteKeys.Find(name)));
    }

    [Fact]
    public void The_keys_have_their_places_and_numbers()
    {
        Assert.Equal((0x1E, 0x41, false), Of("A"));
        Assert.Equal((0x0B, 0x30, false), Of("0"));
        Assert.Equal((0x25, 0x4B, false), Of("K"));
        Assert.Equal((0x32, 0x4D, false), Of("M"));
        Assert.Equal((0x3B, 0x70, false), Of("F1"));
        Assert.Equal((0x44, 0x79, false), Of("F10"));
        Assert.Equal((0x57, 0x7A, false), Of("F11"));
        Assert.Equal((0x58, 0x7B, false), Of("F12"));
        Assert.Equal((0x53, 0x2E, true), Of("Delete"));
        Assert.Equal((0x5B, 0x5B, true), Of("Win"));
        Assert.Equal((0x22, 0xB3, true), Of("MediaPlayPause"));
        Assert.Equal(RemoteKeys.All.Count, RemoteKeys.All.Select(key => (key.Scan, key.Extended)).Distinct().Count());
        Assert.Equal(RemoteKeys.All.Count, RemoteKeys.All.Select(key => key.VirtualKey).Distinct().Count());

        static (int, int, bool) Of(string name) => RemoteKeys.Find(name) is { } key ? (key.Scan, key.VirtualKey, key.Extended) : default;
    }

    // ---- text ----

    [Fact]
    public void Text_goes_as_units_an_emoji_as_two_halves()
    {
        Assert.Equal("'a+ 'a- '中+ '中-", Plan(new InputMessage.Text("a中")));
        Assert.Equal("'D83D+ 'D83D- 'DE42+ 'DE42-", Plan(new InputMessage.Text("🙂")));
        Assert.Equal("'a+ 'a- Enter+ Enter- Tab+ Tab- Enter+ Enter-", Plan(new InputMessage.Text("a\r\n\t\n")));
        Assert.Equal("[a] [中] Enter+ Enter-", Plan(new InputMessage.Text("a中\n", AsKeys: true)));
    }

    [Fact]
    public void Differences_go_back_and_then_type()
    {
        Assert.Equal("Backspace+ Backspace- Backspace+ Backspace- 'o+ 'o-", Plan(new InputMessage.Text("o", Back: 2)));
        Assert.Equal("Backspace+ Backspace-", Plan(new InputMessage.Text("", Back: 1)));
        Assert.Equal("", Plan(new InputMessage.Text("")));
    }

    [Fact]
    public void Text_that_is_too_much_or_no_text_is_refused_whole()
    {
        Assert.Equal(InputPlanner.MaxText * 2, _planner.Plan(new InputMessage.Text(new string('a', InputPlanner.MaxText)), _now).Inputs.Count);
        Assert.Equal("TooMuch", Plan(new InputMessage.Text(new string('a', InputPlanner.MaxText + 1))));
        Assert.Equal("TooMuch", Plan(new InputMessage.Text("a", InputPlanner.MaxBack + 1)));
        Assert.Equal("NotValid", Plan(new InputMessage.Text("a", -1)));
        Assert.All(new[] { "a\u001Bb", "\0", "\uD83D", "\uDE42", "\uD83Da", "a\u009B", null }, text => Assert.Equal("NotValid", Plan(new InputMessage.Text(text!))));
    }

    [Fact]
    public void A_letter_after_a_modifier_is_a_shortcut_and_other_text_goes_without_it()
    {
        Plan(new InputMessage.Modifier("Ctrl", ModifierKind.Once));
        Assert.Equal("Ctrl+ C+ C- Ctrl-", Plan(new InputMessage.Text("c")));
        Assert.Equal("'c+ 'c-", Plan(new InputMessage.Text("c")));

        Plan(new InputMessage.Modifier("Win", ModifierKind.Held));
        Assert.Equal("R+ R-", Plan(new InputMessage.Text("r")));
        Assert.Equal("Win- 'r+ 'r- 'm+ 'm- Win+", Plan(new InputMessage.Text("rm")));
        Assert.True(_planner.IsHolding);
        Assert.Equal("Win-", Words(_planner.ReleaseAll()));

        Plan(new InputMessage.Modifier("Ctrl", ModifierKind.Once));
        Assert.Equal("'中+ '中-", Plan(new InputMessage.Text("中")));
        Assert.Equal("Escape+ Escape-", Plan(Press("Escape"))); // the Ctrl went with the text
    }

    [Fact]
    public void What_is_typed_is_in_no_text_of_a_message_or_an_input()
    {
        var message = new InputMessage.Text("pa55", 1);
        Assert.DoesNotContain("pa55", $"{message}", StringComparison.Ordinal);
        Assert.DoesNotContain("p", string.Concat(_planner.Plan(message, _now).Inputs.Where(input => input is PlannedInput.UnitIs)).Replace("up", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal("CharacterKey", $"{new PlannedInput.CharacterKey('p')}");
    }

    // ---- rule 12 ----

    [Fact]
    public void Everything_held_is_let_go_the_last_first_and_once()
    {
        Plan(new InputMessage.Modifier("Ctrl", ModifierKind.Held));
        Plan(new InputMessage.Button(RemoteButton.Left, PressKind.Down));
        Plan(new InputMessage.Key("Up", PressKind.Down));
        Plan(new InputMessage.Modifier("Alt", ModifierKind.Once));
        Assert.Equal("Up- Left- Ctrl-", Words(_planner.ReleaseAll()));
        Assert.Empty(_planner.ReleaseAll());
        Assert.False(_planner.IsHolding);
        Assert.Equal("", Plan(new InputMessage.Key("Up", PressKind.Up))); // the phone's own up comes late
        Assert.Equal("Tab+ Tab-", Plan(Press("Tab"))); // and the waiting Alt is gone too
    }

    [Fact]
    public void A_silent_phone_lets_go_after_two_seconds()
    {
        Plan(new InputMessage.Button(RemoteButton.Left, PressKind.Down));
        Assert.Empty(_planner.ReleaseWhenSilent(_now + 1999));
        _now += 1500;
        Plan(new InputMessage.Holding());
        Assert.Empty(_planner.ReleaseWhenSilent(_now + 1999));
        Assert.Equal("Left-", Words(_planner.ReleaseWhenSilent(_now + 2000)));
        Assert.Empty(_planner.ReleaseWhenSilent(_now + 9000));
    }

    [Fact]
    public void At_most_eight_are_held()
    {
        foreach (var name in "ABCDEFG")
        {
            Plan(new InputMessage.Key(name.ToString(), PressKind.Down));
        }

        Assert.Equal("Shift+", Plan(new InputMessage.Modifier("Shift", ModifierKind.Held)));
        Assert.Equal("TooMuch", Plan(new InputMessage.Key("H", PressKind.Down)));
        Assert.Equal("TooMuch", Plan(new InputMessage.Modifier("Ctrl", ModifierKind.Held)));
        Assert.Equal("H+ H-", Plan(Press("H")));
        Assert.Equal(8, _planner.ReleaseAll().Count);
    }

    /// <summary>Whatever comes, in whatever order: after the release every down has had its up.</summary>
    [Fact]
    public void After_any_messages_and_a_release_nothing_is_down()
    {
        var random = new Random(55);
        string[] names = ["Ctrl", "Shift", "Alt", "Win", "A", "Up", "F11", "Enter", "Backspace", "nothing"];
        for (var round = 0; round < 500; round++)
        {
            var planner = new InputPlanner();
            var down = new HashSet<string>();
            void Take(IEnumerable<PlannedInput> inputs)
            {
                foreach (var input in inputs)
                {
                    switch (input)
                    {
                        case PlannedInput.KeyIs key:
                            Assert.True(key.Down ? down.Add(key.Key.Name) : down.Remove(key.Key.Name), key.Key.Name);
                            break;
                        case PlannedInput.ButtonIs button:
                            Assert.True(button.Down ? down.Add($"{button.Button}") : down.Remove($"{button.Button}"), $"{button.Button}");
                            break;
                    }
                }
            }

            for (var step = 0; step < 40; step++)
            {
                var name = names[random.Next(names.Length)];
                InputMessage message = random.Next(6) switch
                {
                    0 => new InputMessage.Key(name, (PressKind)random.Next(3)),
                    1 => new InputMessage.Modifier(name, (ModifierKind)random.Next(3)),
                    2 => new InputMessage.Button((RemoteButton)random.Next(3), (PressKind)random.Next(3)),
                    3 => new InputMessage.Text(random.Next(2) == 0 ? "a" : "ab\n", random.Next(2)),
                    4 => new InputMessage.Wheel(1, 1, random.Next(2) == 0),
                    _ => new InputMessage.BrowserKey(name),
                };
                Take(planner.Plan(message, step).Inputs);
            }

            Assert.Equal(down.Count > 0, planner.IsHolding);
            Take(planner.ReleaseAll());
            Assert.Empty(down);
        }
    }
}
