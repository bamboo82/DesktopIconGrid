namespace DesktopIconGrid.Core.Remote;

/// <summary>
/// Everything a phone can ask for after its connection was allowed (plan 55, rule 6): this list and nothing else. None of
/// them carries a command line, a path or a shortcut's parameters.
/// </summary>
public enum PhoneMessage
{
    /// <summary>Not one this version knows; always refused.</summary>
    Unknown = 0,

    // The connection's own: they do nothing on the PC but stop or keep what the phone may do anyway.
    Holding,
    Pause,
    Resume,
    WatchPads,

    // 媒體與音量
    WatchMedia,
    MediaCommand,
    Seek,
    Volume,
    ProgramVolume,

    /// <summary>One of the browser's back and forward and F11, and no other key.</summary>
    BrowserKey,

    // 滑鼠與鍵盤
    PointerMove,
    PointerButton,
    Wheel,
    Key,
    Text,

    // 啟動列上的項目
    WatchBar,
    StartItem,
    OpenWorkspace,

    // 視窗清單
    WatchWindows,
    WindowForward,
    WindowClose,

    // 按鈕板: needs what the button does.
    PadButton,

    // 傳送檔案與文字
    SendText,
    SendFile,
    ReadClipboard,

    // 鎖定與電源
    Lock,
    ScreenOff,
    Sleep,
}

/// <summary>Whether a message may be acted on, and when not, what the phone is told.</summary>
/// <param name="Missing">The ticks the phone lacks; none for a message that is refused whatever is ticked.</param>
public readonly record struct PhoneVerdict(bool Allowed, PhoneTicks Missing = PhoneTicks.None);

/// <summary>The one place that says which tick a message needs (plan 55, rule 5).</summary>
public static class PhoneMessages
{
    private static readonly Dictionary<PhoneMessage, (string Name, PhoneTicks Needs)> All = new()
    {
        [PhoneMessage.Holding] = ("holding", PhoneTicks.None),
        [PhoneMessage.Pause] = ("pause", PhoneTicks.None),
        [PhoneMessage.Resume] = ("resume", PhoneTicks.None),
        [PhoneMessage.WatchPads] = ("watchPads", PhoneTicks.None),
        [PhoneMessage.WatchMedia] = ("watchMedia", PhoneTicks.Media),
        [PhoneMessage.MediaCommand] = ("media", PhoneTicks.Media),
        [PhoneMessage.Seek] = ("seek", PhoneTicks.Media),
        [PhoneMessage.Volume] = ("volume", PhoneTicks.Media),
        [PhoneMessage.ProgramVolume] = ("programVolume", PhoneTicks.Media),
        [PhoneMessage.BrowserKey] = ("browserKey", PhoneTicks.Media),
        [PhoneMessage.PointerMove] = ("move", PhoneTicks.Input),
        [PhoneMessage.PointerButton] = ("button", PhoneTicks.Input),
        [PhoneMessage.Wheel] = ("wheel", PhoneTicks.Input),
        [PhoneMessage.Key] = ("key", PhoneTicks.Input),
        [PhoneMessage.Text] = ("text", PhoneTicks.Input),
        [PhoneMessage.WatchBar] = ("watchBar", PhoneTicks.Bar),
        [PhoneMessage.StartItem] = ("start", PhoneTicks.Bar),
        [PhoneMessage.OpenWorkspace] = ("workspace", PhoneTicks.Bar),
        [PhoneMessage.WatchWindows] = ("watchWindows", PhoneTicks.Windows),
        [PhoneMessage.WindowForward] = ("windowForward", PhoneTicks.Windows),
        [PhoneMessage.WindowClose] = ("windowClose", PhoneTicks.Windows),
        [PhoneMessage.PadButton] = ("padButton", PhoneTicks.None),
        [PhoneMessage.SendText] = ("sendText", PhoneTicks.Send),
        [PhoneMessage.SendFile] = ("sendFile", PhoneTicks.Send),
        [PhoneMessage.ReadClipboard] = ("readClipboard", PhoneTicks.Send),
        [PhoneMessage.Lock] = ("lock", PhoneTicks.Power),
        [PhoneMessage.ScreenOff] = ("screenOff", PhoneTicks.Power),
        [PhoneMessage.Sleep] = ("sleep", PhoneTicks.Power),
    };

    private static readonly Dictionary<string, PhoneMessage> ByName = All.ToDictionary(entry => entry.Value.Name, entry => entry.Key, StringComparer.Ordinal);

    /// <summary>The kind a message's name on the wire stands for, letter by letter; anything else is <see cref="PhoneMessage.Unknown"/>.</summary>
    public static PhoneMessage KindOf(string? name) => name is not null && ByName.TryGetValue(name, out var kind) ? kind : PhoneMessage.Unknown;

    public static string? NameOf(PhoneMessage kind) => All.TryGetValue(kind, out var entry) ? entry.Name : null;

    /// <param name="buttonNeeds">For <see cref="PhoneMessage.PadButton"/>, the ticks of what the button does; without them it is refused.</param>
    public static PhoneVerdict Check(PhoneMessage kind, PhoneTicks ticks, PhoneTicks? buttonNeeds = null)
    {
        if (!All.TryGetValue(kind, out var entry) || (kind == PhoneMessage.PadButton && buttonNeeds is null))
        {
            return new PhoneVerdict(false);
        }

        var missing = (kind == PhoneMessage.PadButton ? buttonNeeds!.Value : entry.Needs) & ~ticks;
        return new PhoneVerdict(missing == PhoneTicks.None, missing);
    }
}
