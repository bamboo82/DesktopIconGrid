using System.Globalization;
using System.Text;

namespace DesktopIconGrid.Core.Remote;

public enum RemoteButton
{
    Left,
    Right,
    Middle,
}

public enum PressKind
{
    /// <summary>Down and up at once.</summary>
    Press,

    /// <summary>Down, and held until <see cref="Up"/> or a release of all (rule 12).</summary>
    Down,
    Up,
}

public enum ModifierKind
{
    Off,

    /// <summary>For the next key or click only; nothing is down until then.</summary>
    Once,
    Held,
}

/// <summary>
/// What a phone's touchpad and keyboard ask for, as the wire will give it. Checked by <see cref="InputPlanner"/>, not here.
/// No <c>ToString</c> of a message or an input says which key or character it is: one may be part of a password, and a log line
/// is soon written.
/// </summary>
public abstract record InputMessage
{
    /// <summary>In the PC's pixels before Windows' own pointer speed.</summary>
    public sealed record Move(double X, double Y) : InputMessage;

    /// <summary>In notches of a wheel, fractions too; down and right are positive. <paramref name="Zoom"/> is a pinch: with Ctrl.</summary>
    public sealed record Wheel(double Down, double Right, bool Zoom = false) : InputMessage;

    public sealed record Button(RemoteButton Which, PressKind Kind) : InputMessage;

    public sealed record Key(string Name, PressKind Kind) : InputMessage
    {
        public override string ToString() => $"Key {{ {Kind} }}";
    }

    public sealed record Modifier(string Name, ModifierKind Kind) : InputMessage
    {
        public override string ToString() => $"Modifier {{ {Kind} }}";
    }

    /// <summary>
    /// From the phone's own keyboard once it is done composing: so many characters back, then this text. <paramref name="AsKeys"/>
    /// is the tick 以按鍵輸入.
    /// </summary>
    public sealed record Text(string Value, int Back = 0, bool AsKeys = false) : InputMessage
    {
        public override string ToString() => $"Text {{ {Value?.Length ?? 0} units, {Back} back }}";
    }

    /// <summary>One of <see cref="RemoteKeys.OfMedia"/>, for a phone without the keyboard.</summary>
    public sealed record BrowserKey(string Name) : InputMessage
    {
        public override string ToString() => nameof(BrowserKey);
    }

    /// <summary>"Still holding", twice a second while something is held.</summary>
    public sealed record Holding : InputMessage;
}

/// <summary>One input for Windows, as data.</summary>
public abstract record PlannedInput
{
    public sealed record PointerBy(int X, int Y) : PlannedInput;

    /// <summary>In Windows' units, 120 to a notch; up and right are positive.</summary>
    public sealed record WheelBy(int Amount, bool Sideways) : PlannedInput;

    public sealed record ButtonIs(RemoteButton Button, bool Down) : PlannedInput;

    /// <summary>A down of a key that is down already is one more stroke of it, as Windows' own repeating is.</summary>
    public sealed record KeyIs(RemoteKey Key, bool Down) : PlannedInput
    {
        public override string ToString() => $"KeyIs {{ {(Down ? "down" : "up")} }}";
    }

    /// <summary>One UTF-16 unit as text (<c>KEYEVENTF_UNICODE</c>); an emoji is two of them.</summary>
    public sealed record UnitIs(char Unit, bool Down) : PlannedInput
    {
        public override string ToString() => $"UnitIs {{ {(Down ? "down" : "up")} }}";
    }

    /// <summary>A character by the key the PC's layout has for it, a whole press; one it has none for is told to the phone as not sent.</summary>
    public sealed record CharacterKey(char Unit) : PlannedInput
    {
        public override string ToString() => "CharacterKey";
    }
}

public enum InputRefusal
{
    None,

    /// <summary>Not a number, a key without a name in <see cref="RemoteKeys"/>, half an emoji, a control or invisible character.</summary>
    NotValid,

    /// <summary>Over a limit of <see cref="InputPlanner"/>.</summary>
    TooMuch,

    /// <summary>A shortcut with a key this phone holds down already: it cannot be pressed.</summary>
    IsHeld,
}

public sealed record InputPlan(IReadOnlyList<PlannedInput> Inputs, InputRefusal Refusal = InputRefusal.None);

/// <summary>
/// What one phone's messages become (plan 55, WP0a): a message in, the inputs out as data, or a refusal. It sends nothing and
/// reads no clock. It knows what it holds down for its phone, so everything can be let go (rule 12): call
/// <see cref="ReleaseAll"/> when the phone disconnects, is paused, is removed or loses 滑鼠與鍵盤, and <see cref="ReleaseWhenSilent"/>
/// several times a second. One for each phone.
/// </summary>
/// <remarks>
/// For the one who sends (WP0, review 82 I12): messages and <see cref="ReleaseWhenSilent"/> come from two threads, so lock around
/// each call together with the sending of what it gave. Send one plan with one SendInput call; when that takes fewer than given, send
/// the ups of what went down and is not held. A held Win or Alt that goes up with no key in between would open the start menu or a
/// program's menu; the plans have a stroke of a key nobody has (<see cref="RemoteKeys.Unassigned"/>) before such an up (review 83),
/// so the sender adds nothing, but must send that key by its number.
/// </remarks>
public sealed class InputPlanner
{
    /// <summary>The farthest one message moves the pointer, each way, in pixels.</summary>
    public const int MaxMove = 2000;

    /// <summary>The most one message turns the wheel, each way, in notches.</summary>
    public const int MaxNotches = 10;

    /// <summary>The longest text of one message, in UTF-16 units.</summary>
    public const int MaxText = 1000;

    /// <summary>The most characters one message takes back.</summary>
    public const int MaxBack = 200;

    /// <summary>The most keys and buttons held at a time, modifiers with them.</summary>
    public const int MaxHeld = 8;

    /// <summary>A phone that holds something and is silent for this long lets go of it.</summary>
    public const long SilentMilliseconds = 2000;

    /// <summary>A modifier tapped for the next key waits this long after the last tap; the phone's page counts the same.</summary>
    public const long OnceMilliseconds = 10_000;

    private const int Notch = 120;

    private static readonly InputPlan Nothing = new([]);

    /// <summary>What is down on the PC for this phone, in the order it went down; every entry has <c>Down</c> true.</summary>
    private readonly List<PlannedInput> _held = [];

    private readonly List<RemoteKey> _once = [];

    /// <summary>"Win" or "Alt" when it is down and no other key went down since.</summary>
    private string? _alone;
    private double _x;
    private double _y;
    private double _wheel;
    private double _sideways;
    private long _heard;
    private long _tapped;

    public bool IsHolding => _held.Count > 0;

    /// <param name="message">What the phone sent, after <see cref="PhoneMessages.Check"/> allowed it.</param>
    /// <param name="now"><see cref="Environment.TickCount64"/> or a stopwatch's milliseconds, never the time of day; one that went back counts as silence.</param>
    public InputPlan Plan(InputMessage message, long now)
    {
        ArgumentNullException.ThrowIfNull(message);
        _heard = now;
        LetOnceLapse(now);
        var plan = message switch
        {
            InputMessage.Move move => PlanMove(move),
            InputMessage.Wheel wheel => PlanWheel(wheel),
            InputMessage.Button button => PlanButton(button),
            InputMessage.Key key => PlanKey(key),
            InputMessage.Modifier modifier => PlanModifier(modifier, now),
            InputMessage.Text text => PlanText(text),
            InputMessage.BrowserKey key => RemoteKeys.OfMedia.Contains(key.Name ?? string.Empty) ? PlanKey(new InputMessage.Key(key.Name!, PressKind.Press)) : Refused(InputRefusal.NotValid),
            InputMessage.Holding => Nothing,
            _ => Refused(InputRefusal.NotValid),
        };
        return plan.Inputs.Count == 0 ? plan : plan with { Inputs = WithoutMenus(plan.Inputs) };
    }

    /// <summary>The inputs with a stroke of <see cref="RemoteKeys.Unassigned"/> before each up of Win or Alt that had no key since its down. A press of just that key stays as it is: it asks for the menu.</summary>
    private List<PlannedInput> WithoutMenus(IReadOnlyList<PlannedInput> inputs)
    {
        var all = new List<PlannedInput>();
        foreach (var input in inputs)
        {
            if (input is PlannedInput.KeyIs { Down: true } down)
            {
                _alone = down.Key.Name is "Win" or "Alt" ? down.Key.Name : null;
            }
            else if (input is PlannedInput.KeyIs up && up.Key.Name == _alone)
            {
                _alone = null;
                if (all.Count > 0 && all[^1] == up with { Down = true })
                {
                    all.Add(up);
                    continue;
                }

                all.Add(new PlannedInput.KeyIs(RemoteKeys.Unassigned, true));
                all.Add(new PlannedInput.KeyIs(RemoteKeys.Unassigned, false));
            }

            all.Add(input);
        }

        return all;
    }

    /// <summary>The ups for everything this phone holds, the last down first; afterwards it holds nothing.</summary>
    public IReadOnlyList<PlannedInput> ReleaseAll()
    {
        var ups = Enumerable.Reverse(_held).Select(Up).ToList();
        _held.Clear();
        _once.Clear();
        return WithoutMenus(ups);
    }

    /// <summary><see cref="ReleaseAll"/> when something is held and the phone has said nothing for <see cref="SilentMilliseconds"/>.</summary>
    public IReadOnlyList<PlannedInput> ReleaseWhenSilent(long now)
    {
        LetOnceLapse(now);
        return IsHolding && HavePassed(SilentMilliseconds, _heard, now) ? ReleaseAll() : [];
    }

    private static bool HavePassed(long milliseconds, long since, long now) => now < since || now - since >= milliseconds;

    private void LetOnceLapse(long now)
    {
        if (_once.Count > 0 && HavePassed(OnceMilliseconds, _tapped, now))
        {
            _once.Clear();
        }
    }

    private static InputPlan Refused(InputRefusal why) => new([], why);

    private static PlannedInput Up(PlannedInput down) => down switch
    {
        PlannedInput.KeyIs key => key with { Down = false },
        PlannedInput.ButtonIs button => button with { Down = false },
        _ => throw new InvalidOperationException("Only keys and buttons are held"),
    };

    /// <summary>One stroke of a key that text asks for; one that is held stays down, and gets one more down.</summary>
    private PlannedInput[] Stroke(string name)
    {
        var down = new PlannedInput.KeyIs(RemoteKeys.Find(name)!, true);
        return _held.Contains(down) ? [down] : [down, Up(down)];
    }

    // ---- the pointer ----

    private InputPlan PlanMove(InputMessage.Move move)
    {
        if (!double.IsFinite(move.X) || !double.IsFinite(move.Y))
        {
            return Refused(InputRefusal.NotValid);
        }

        var (x, y) = (Whole(ref _x, move.X, MaxMove), Whole(ref _y, move.Y, MaxMove));
        return x == 0 && y == 0 ? Nothing : new InputPlan([new PlannedInput.PointerBy(x, y)]);
    }

    /// <summary>The whole part to send; the rest waits for the next message, so a slow finger still moves the pointer.</summary>
    private static int Whole(ref double rest, double more, double most)
    {
        var sum = rest + Math.Clamp(more, -most, most);
        var whole = Math.Clamp(Math.Truncate(sum), -most, most);
        rest = sum - whole;
        return (int)whole;
    }

    private InputPlan PlanWheel(InputMessage.Wheel wheel)
    {
        if (!double.IsFinite(wheel.Down) || !double.IsFinite(wheel.Right))
        {
            return Refused(InputRefusal.NotValid);
        }

        var down = Whole(ref _wheel, Math.Clamp(wheel.Down, -MaxNotches, MaxNotches) * Notch, MaxNotches * Notch);
        var right = Whole(ref _sideways, Math.Clamp(wheel.Right, -MaxNotches, MaxNotches) * Notch, MaxNotches * Notch);
        var inputs = new List<PlannedInput>();
        if (down != 0)
        {
            inputs.Add(new PlannedInput.WheelBy(-down, Sideways: false)); // Windows counts up as positive
        }

        if (right != 0)
        {
            inputs.Add(new PlannedInput.WheelBy(right, Sideways: true));
        }

        return inputs.Count == 0 ? Nothing : new InputPlan(wheel.Zoom ? With([RemoteKeys.Find("Ctrl")!], inputs) : inputs);
    }

    private InputPlan PlanButton(InputMessage.Button message)
    {
        if (!Enum.IsDefined(message.Which) || !Enum.IsDefined(message.Kind))
        {
            return Refused(InputRefusal.NotValid);
        }

        return PlanPress(new PlannedInput.ButtonIs(message.Which, true), message.Kind);
    }

    // ---- keys ----

    private InputPlan PlanKey(InputMessage.Key message) =>
        RemoteKeys.Find(message.Name) is not { } key || !Enum.IsDefined(message.Kind) ? Refused(InputRefusal.NotValid)
        : PlanPress(new PlannedInput.KeyIs(key, true), message.Kind);

    private InputPlan PlanPress(PlannedInput down, PressKind kind)
    {
        var held = _held.Contains(down);
        switch (kind)
        {
            case PressKind.Up:
                // Only what this phone holds: a key the owner holds at the PC, or one already let go, is left alone.
                return _held.Remove(down) ? new InputPlan([Up(down)]) : Nothing;
            case PressKind.Down when held:
                return Nothing;
            case PressKind.Down when _held.Count >= MaxHeld:
                return Refused(InputRefusal.TooMuch);
            case PressKind.Down:
                _held.Add(down);
                return new InputPlan(WithOnce([down]));
            default:
                // Pressing what is held is its next stroke: up, down and up again would end the hold unseen.
                return held ? Nothing : new InputPlan(WithOnce([down, Up(down)]));
        }
    }

    private InputPlan PlanModifier(InputMessage.Modifier message, long now)
    {
        if (RemoteKeys.Find(message.Name) is not { IsModifier: true } key || !Enum.IsDefined(message.Kind))
        {
            return Refused(InputRefusal.NotValid);
        }

        var down = new PlannedInput.KeyIs(key, true);
        var held = _held.Contains(down);
        if (message.Kind == ModifierKind.Held && !held && _held.Count >= MaxHeld)
        {
            return Refused(InputRefusal.TooMuch); // and it still waits, if it did
        }

        _once.Remove(key);
        if (message.Kind == ModifierKind.Held)
        {
            if (held)
            {
                return Nothing;
            }

            _held.Add(down);
            return new InputPlan([down]);
        }

        if (message.Kind == ModifierKind.Once)
        {
            _once.Add(key);
            _tapped = now;
        }

        // Also from held to once: up now, and down again with the next key.
        return _held.Remove(down) ? new InputPlan([Up(down)]) : Nothing;
    }

    /// <summary>The inputs between the modifiers waiting for them, which are used up.</summary>
    private List<PlannedInput> WithOnce(IReadOnlyList<PlannedInput> inputs)
    {
        var all = With(_once, inputs);
        _once.Clear();
        return all;
    }

    /// <summary>The inputs with <paramref name="modifiers"/> down around them; one that is held already is not touched.</summary>
    private List<PlannedInput> With(IReadOnlyList<RemoteKey> modifiers, IReadOnlyList<PlannedInput> inputs)
    {
        var downs = modifiers.Select(key => (PlannedInput)new PlannedInput.KeyIs(key, true)).Where(down => !_held.Contains(down) && !inputs.Contains(down)).ToList();
        return [.. downs, .. inputs, .. Enumerable.Reverse(downs).Select(Up)];
    }

    // ---- text ----

    private InputPlan PlanText(InputMessage.Text message)
    {
        if (message.Value is { Length: > MaxText } || message.Back > MaxBack)
        {
            return Refused(InputRefusal.TooMuch); // before every character is looked at
        }

        if (message.Value is not { } value || message.Back < 0 || !IsTypable(value))
        {
            return Refused(InputRefusal.NotValid);
        }

        // Ctrl tapped, then C on the phone's own keyboard: a shortcut and not the letter. Shift alone makes none: the phone's keyboard
        // has its own, and the text comes as it is meant.
        var modifiers = _held.Where(down => down is PlannedInput.KeyIs { Key.IsModifier: true }).ToList();
        if (message.Back == 0 && value.Length == 1 && RemoteKeys.OfCharacter(value[0]) is { } shortcut
            && _once.Concat(modifiers.Select(down => ((PlannedInput.KeyIs)down).Key)).Any(key => key.Name != "Shift"))
        {
            var key = new PlannedInput.KeyIs(shortcut, true);
            return _held.Contains(key) ? Refused(InputRefusal.IsHeld) : PlanPress(key, PressKind.Press);
        }

        if (value.Length == 0 && message.Back == 0)
        {
            return Nothing;
        }

        // Any other text goes without the modifiers: with Ctrl or Win down its letters would be commands. Other keys and buttons stay
        // as they are: up and down again around the text would be a stroke, a click or a drop that nobody asked for.
        _once.Clear();
        var inputs = new List<PlannedInput>(Enumerable.Reverse(modifiers).Select(Up));
        for (var i = 0; i < message.Back; i++)
        {
            inputs.AddRange(Stroke("Backspace"));
        }

        foreach (var unit in value.Replace("\r\n", "\n", StringComparison.Ordinal))
        {
            switch (unit)
            {
                case '\n' or '\r' or '\u2028' or '\u2029':
                    inputs.AddRange(Stroke("Enter"));
                    break;
                case '\t':
                    inputs.AddRange(Stroke("Tab"));
                    break;
                default:
                    inputs.AddRange(message.AsKeys ? [new PlannedInput.CharacterKey(unit)] : [new PlannedInput.UnitIs(unit, true), new PlannedInput.UnitIs(unit, false)]);
                    break;
            }
        }

        inputs.AddRange(modifiers);
        return new InputPlan(inputs);
    }

    /// <summary>
    /// Whole characters that can be seen, new lines and tabs: no control character, none that turns the direction of text or shows
    /// nothing. The joiner inside an emoji ("a family") is let through between two emoji only.
    /// </summary>
    private static bool IsTypable(string text)
    {
        Rune? before = null;
        for (var i = 0; i < text.Length;)
        {
            if (!Rune.TryGetRuneAt(text, i, out var rune) || (rune.Value & 0xFFFE) == 0xFFFE || rune.Value is >= 0xFDD0 and <= 0xFDEF)
            {
                return false; // half a pair, or a number that is no character
            }

            i += rune.Utf16SequenceLength;
            if (!EmojiJoiner.Is(rune, before, text, i) && rune.Value is not ('\n' or '\r' or '\t') && Rune.GetUnicodeCategory(rune) is (UnicodeCategory.Control or UnicodeCategory.Format))
            {
                return false;
            }

            before = rune;
        }

        return true;
    }
}
