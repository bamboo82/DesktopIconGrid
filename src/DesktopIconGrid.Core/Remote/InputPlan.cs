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

/// <summary>What a phone's touchpad and keyboard ask for, as the wire will give it. Checked by <see cref="InputPlanner"/>, not here.</summary>
public abstract record InputMessage
{
    /// <summary>In the PC's pixels before Windows' own pointer speed.</summary>
    public sealed record Move(double X, double Y) : InputMessage;

    /// <summary>In notches of a wheel, fractions too; down and right are positive. <paramref name="Zoom"/> is a pinch: with Ctrl.</summary>
    public sealed record Wheel(double Down, double Right, bool Zoom = false) : InputMessage;

    public sealed record Button(RemoteButton Which, PressKind Kind) : InputMessage;

    public sealed record Key(string Name, PressKind Kind) : InputMessage;

    public sealed record Modifier(string Name, ModifierKind Kind) : InputMessage;

    /// <summary>
    /// From the phone's own keyboard once it is done composing: so many characters back, then this text. <paramref name="AsKeys"/>
    /// is the tick 以按鍵輸入. What is typed is never in a log line: <see cref="ToString"/> gives only how much.
    /// </summary>
    public sealed record Text(string Value, int Back = 0, bool AsKeys = false) : InputMessage
    {
        public override string ToString() => $"Text {{ {Value?.Length ?? 0} units, {Back} back }}";
    }

    /// <summary>One of <see cref="RemoteKeys.OfMedia"/>, for a phone without the keyboard.</summary>
    public sealed record BrowserKey(string Name) : InputMessage;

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

    public sealed record KeyIs(RemoteKey Key, bool Down) : PlannedInput;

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

    /// <summary>Not a number, a key without a name in <see cref="RemoteKeys"/>, half an emoji, a control character.</summary>
    NotValid,

    /// <summary>Over a limit of <see cref="InputPlanner"/>.</summary>
    TooMuch,
}

public sealed record InputPlan(IReadOnlyList<PlannedInput> Inputs, InputRefusal Refusal = InputRefusal.None);

/// <summary>
/// What one phone's messages become (plan 55, WP0a): a message in, the inputs out as data, or a refusal. It sends nothing and
/// reads no clock. It knows what it holds down for its phone, so everything can be let go (rule 12): call
/// <see cref="ReleaseAll"/> when the phone disconnects, is paused, is removed or loses 滑鼠與鍵盤, and <see cref="ReleaseWhenSilent"/>
/// several times a second. One for each phone; not for several threads at once.
/// </summary>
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

    private const int Notch = 120;

    private static readonly InputPlan Nothing = new([]);

    /// <summary>What is down on the PC for this phone, in the order it went down; every entry has <c>Down</c> true.</summary>
    private readonly List<PlannedInput> _held = [];

    private readonly List<RemoteKey> _once = [];
    private double _x;
    private double _y;
    private double _wheel;
    private double _sideways;
    private long _heard;

    public bool IsHolding => _held.Count > 0;

    /// <param name="message">What the phone sent, after <see cref="PhoneMessages.Check"/> allowed it.</param>
    /// <param name="now">A clock in milliseconds that only goes forward.</param>
    public InputPlan Plan(InputMessage message, long now)
    {
        ArgumentNullException.ThrowIfNull(message);
        _heard = now;
        return message switch
        {
            InputMessage.Move move => PlanMove(move),
            InputMessage.Wheel wheel => PlanWheel(wheel),
            InputMessage.Button button => PlanButton(button),
            InputMessage.Key key => PlanKey(key),
            InputMessage.Modifier modifier => PlanModifier(modifier),
            InputMessage.Text text => PlanText(text),
            InputMessage.BrowserKey key => RemoteKeys.OfMedia.Contains(key.Name ?? string.Empty) ? PlanKey(new InputMessage.Key(key.Name!, PressKind.Press)) : Refused(InputRefusal.NotValid),
            InputMessage.Holding => Nothing,
            _ => Refused(InputRefusal.NotValid),
        };
    }

    /// <summary>The ups for everything this phone holds, the last down first; afterwards it holds nothing.</summary>
    public IReadOnlyList<PlannedInput> ReleaseAll()
    {
        var ups = Enumerable.Reverse(_held).Select(Up).ToList();
        _held.Clear();
        _once.Clear();
        return ups;
    }

    /// <summary><see cref="ReleaseAll"/> when something is held and the phone has said nothing for <see cref="SilentMilliseconds"/>.</summary>
    public IReadOnlyList<PlannedInput> ReleaseWhenSilent(long now) => IsHolding && now - _heard >= SilentMilliseconds ? ReleaseAll() : [];

    private static InputPlan Refused(InputRefusal why) => new([], why);

    private static PlannedInput Up(PlannedInput down) => down switch
    {
        PlannedInput.KeyIs key => key with { Down = false },
        PlannedInput.ButtonIs button => button with { Down = false },
        _ => throw new InvalidOperationException("Only keys and buttons are held"),
    };

    private static PlannedInput[] Pressed(RemoteKey key) => [new PlannedInput.KeyIs(key, true), new PlannedInput.KeyIs(key, false)];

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

    private InputPlan PlanModifier(InputMessage.Modifier message)
    {
        if (RemoteKeys.Find(message.Name) is not { IsModifier: true } key || !Enum.IsDefined(message.Kind))
        {
            return Refused(InputRefusal.NotValid);
        }

        var down = new PlannedInput.KeyIs(key, true);
        _once.Remove(key);
        switch (message.Kind)
        {
            case ModifierKind.Held:
                if (_held.Contains(down))
                {
                    return Nothing;
                }

                if (_held.Count >= MaxHeld)
                {
                    return Refused(InputRefusal.TooMuch);
                }

                _held.Add(down);
                return new InputPlan([down]);
            case ModifierKind.Once when !_held.Contains(down):
                _once.Add(key);
                return Nothing;
            case ModifierKind.Off:
                return _held.Remove(down) ? new InputPlan([Up(down)]) : Nothing;
            default:
                return Nothing;
        }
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
        if (message.Value is not { } value || message.Back < 0 || !IsTypable(value))
        {
            return Refused(InputRefusal.NotValid);
        }

        if (value.Length > MaxText || message.Back > MaxBack)
        {
            return Refused(InputRefusal.TooMuch);
        }

        // Ctrl tapped, then C on the phone's own keyboard: a shortcut and not the letter.
        var held = _held.Where(down => down is PlannedInput.KeyIs).ToList();
        if (message.Back == 0 && value.Length == 1 && (_once.Count > 0 || held.Any(down => down is PlannedInput.KeyIs { Key.IsModifier: true })) && RemoteKeys.OfCharacter(value[0]) is { } shortcut)
        {
            return PlanPress(new PlannedInput.KeyIs(shortcut, true), PressKind.Press);
        }

        if (value.Length == 0 && message.Back == 0)
        {
            return Nothing;
        }

        // Any other text goes without what is held: with Ctrl or Win down its letters would be commands, and a held Enter could not be pressed.
        _once.Clear();
        var inputs = new List<PlannedInput>(Enumerable.Reverse(held).Select(Up));
        for (var i = 0; i < message.Back; i++)
        {
            inputs.AddRange(Pressed(RemoteKeys.Find("Backspace")!));
        }

        foreach (var unit in value.Replace("\r\n", "\n", StringComparison.Ordinal))
        {
            switch (unit)
            {
                case '\n' or '\r':
                    inputs.AddRange(Pressed(RemoteKeys.Find("Enter")!));
                    break;
                case '\t':
                    inputs.AddRange(Pressed(RemoteKeys.Find("Tab")!));
                    break;
                default:
                    inputs.AddRange(message.AsKeys ? [new PlannedInput.CharacterKey(unit)] : [new PlannedInput.UnitIs(unit, true), new PlannedInput.UnitIs(unit, false)]);
                    break;
            }
        }

        inputs.AddRange(held);
        return new InputPlan(inputs);
    }

    /// <summary>No control characters but new lines and tabs, and no half of a pair.</summary>
    private static bool IsTypable(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsControl(text[i]) && text[i] is not ('\n' or '\r' or '\t'))
            {
                return false;
            }

            if (char.IsSurrogate(text[i]) && !(i + 1 < text.Length && char.IsSurrogatePair(text[i], text[++i])))
            {
                return false;
            }
        }

        return true;
    }
}
