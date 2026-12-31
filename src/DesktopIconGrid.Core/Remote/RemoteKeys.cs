namespace DesktopIconGrid.Core.Remote;

/// <summary>
/// A key a phone or a pad may press, by name. <paramref name="Scan"/> is its place on the keyboard (set 1), which programs
/// that read the keyboard themselves see too; <paramref name="VirtualKey"/> is Windows' number for it. For a letter, a digit
/// or a sign the place is the US keyboard's: the sender asks Windows for the place on this PC's own layout by the number.
/// </summary>
public sealed record RemoteKey(string Name, ushort Scan, ushort VirtualKey, bool Extended = false, bool IsModifier = false, bool IsPlaceByLayout = false)
{
    /// <summary>Not which one: a key pressed for a phone may be part of a password.</summary>
    public override string ToString() => nameof(RemoteKey);
}

/// <summary>Every key there is for a phone. No name outside this list presses anything.</summary>
public static class RemoteKeys
{
    /// <summary>What <see cref="PhoneMessage.BrowserKey"/> may press: all a phone with only 媒體與音量 has of the keyboard.</summary>
    public static readonly IReadOnlySet<string> OfMedia = new HashSet<string>(StringComparer.Ordinal) { "BrowserBack", "BrowserForward", "F11" };

    /// <summary>
    /// A key no keyboard has and no program knows, which <see cref="InputPlanner"/> strikes itself; it has no place, so it is sent by
    /// its number. Not among <see cref="All"/>: no phone and no pad can name it.
    /// </summary>
    internal static readonly RemoteKey Unassigned = new("Unassigned", 0, 0xE8);

    private static readonly Dictionary<string, RemoteKey> ByName = Make().ToDictionary(key => key.Name, StringComparer.Ordinal);

    private static readonly Dictionary<char, RemoteKey> ByCharacter = ByName.Values.Where(key => key.IsPlaceByLayout && key.Name.Length == 1).ToDictionary(key => key.Name[0]);

    public static IReadOnlyCollection<RemoteKey> All => ByName.Values;

    /// <summary>The key, letter by letter ("A", "7", "Enter"), or <see langword="null"/>.</summary>
    public static RemoteKey? Find(string? name) => name is not null && ByName.TryGetValue(name, out var key) ? key : null;

    /// <summary>The key of a letter or digit typed on the phone's own keyboard, for a shortcut; <see langword="null"/> for any other sign.</summary>
    public static RemoteKey? OfCharacter(char character) => ByCharacter.GetValueOrDefault(char.IsAsciiLetterLower(character) ? (char)(character - 32) : character);

    private static IEnumerable<RemoteKey> Make()
    {
        // The rows of the US keyboard, each from its first key's place on.
        foreach (var (row, first) in new[] { ("1234567890", 0x02), ("QWERTYUIOP", 0x10), ("ASDFGHJKL", 0x1E), ("ZXCVBNM", 0x2C) })
        {
            for (var i = 0; i < row.Length; i++)
            {
                yield return new RemoteKey(row[i].ToString(), (ushort)(first + i), row[i], IsPlaceByLayout: true);
            }
        }

        foreach (var (name, scan, number) in new[]
        {
            ("Minus", 0x0C, 0xBD), ("Equals", 0x0D, 0xBB), ("BracketLeft", 0x1A, 0xDB), ("BracketRight", 0x1B, 0xDD), ("Semicolon", 0x27, 0xBA),
            ("Quote", 0x28, 0xDE), ("Backquote", 0x29, 0xC0), ("Backslash", 0x2B, 0xDC), ("Comma", 0x33, 0xBC), ("Period", 0x34, 0xBE), ("Slash", 0x35, 0xBF),
        })
        {
            yield return new RemoteKey(name, (ushort)scan, (ushort)number, IsPlaceByLayout: true);
        }

        for (var i = 1; i <= 12; i++)
        {
            yield return new RemoteKey($"F{i}", (ushort)(i <= 10 ? 0x3A + i : 0x4C + i), (ushort)(0x6F + i));
        }

        yield return new RemoteKey("Escape", 0x01, 0x1B);
        yield return new RemoteKey("Backspace", 0x0E, 0x08);
        yield return new RemoteKey("Tab", 0x0F, 0x09);
        yield return new RemoteKey("Enter", 0x1C, 0x0D);
        yield return new RemoteKey("Space", 0x39, 0x20);

        yield return new RemoteKey("Ctrl", 0x1D, 0x11, IsModifier: true);
        yield return new RemoteKey("Shift", 0x2A, 0x10, IsModifier: true);
        yield return new RemoteKey("Alt", 0x38, 0x12, IsModifier: true);
        yield return new RemoteKey("Win", 0x5B, 0x5B, Extended: true, IsModifier: true);

        foreach (var (name, scan, number) in new[]
        {
            ("Home", 0x47, 0x24), ("Up", 0x48, 0x26), ("PageUp", 0x49, 0x21), ("Left", 0x4B, 0x25), ("Right", 0x4D, 0x27), ("End", 0x4F, 0x23),
            ("Down", 0x50, 0x28), ("PageDown", 0x51, 0x22), ("Insert", 0x52, 0x2D), ("Delete", 0x53, 0x2E), ("PrintScreen", 0x37, 0x2C), ("Menu", 0x5D, 0x5D),
            ("BrowserBack", 0x6A, 0xA6), ("BrowserForward", 0x69, 0xA7), ("BrowserRefresh", 0x67, 0xA8),
            ("VolumeMute", 0x20, 0xAD), ("VolumeDown", 0x2E, 0xAE), ("VolumeUp", 0x30, 0xAF),
            ("MediaNext", 0x19, 0xB0), ("MediaPrevious", 0x10, 0xB1), ("MediaStop", 0x24, 0xB2), ("MediaPlayPause", 0x22, 0xB3),
        })
        {
            yield return new RemoteKey(name, (ushort)scan, (ushort)number, Extended: true);
        }
    }
}
