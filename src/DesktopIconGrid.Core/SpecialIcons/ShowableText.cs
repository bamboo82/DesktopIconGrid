using System.Globalization;
using System.Text;

namespace DesktopIconGrid.Core.SpecialIcons;

/// <summary>
/// The rule of <see cref="CommandTileSettings.IsShowable"/>, in a file of its own because the elevated drive helper is
/// compiled with it too (0.20.0 plan 53): no character that changes how the rest reads without being seen, and none that is
/// there without being seen. Read by whole characters: those outside the first plane too (review 85 P5).
/// </summary>
public static class ShowableText
{
    public const int MaxSpaceRun = 8;

    public static bool Is(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return !Marked(text).Any(rune => !rune.IsShown) && !text.Contains(new string(' ', MaxSpaceRun + 1), StringComparison.Ordinal);
    }

    /// <summary><paramref name="text"/> with <paramref name="instead"/> for every character that is not showable where it stands.</summary>
    public static string Mend(string text, string instead)
    {
        ArgumentNullException.ThrowIfNull(text);
        return string.Concat(Marked(text).Select(rune => rune.IsShown ? rune.Rune.ToString() : instead));
    }

    private static IEnumerable<(Rune Rune, bool IsShown)> Marked(string text)
    {
        var runes = text.EnumerateRunes().ToArray();
        for (var i = 0; i < runes.Length; i++)
        {
            yield return (runes[i], IsShown(runes[i], i > 0 ? runes[i - 1] : null, i + 1 < runes.Length ? runes[i + 1] : null));
        }
    }

    private static bool IsShown(Rune rune, Rune? before, Rune? after) => rune.Value switch
    {
        0xFE0E or 0xFE0F => before is { } shape && IsEmojiBase(shape, after), // "as text", "as an emoji": a part of ❤️ and 1️⃣
        (>= 0xFE00 and <= 0xFE02) or (>= 0xE0100 and <= 0xE01EF) => before is { } letter && IsHan(letter), // one of several forms of it, as names have
        >= 0xFE03 and <= 0xFE0D => false,

        // Blank letters and marks, and what Unicode says to show nothing for, assigned or not (tags among it).
        0x034F or 0x115F or 0x1160 or 0x17B4 or 0x17B5 or (>= 0x180B and <= 0x180F) or 0x2065 or 0x2800 or 0x3164 or 0xFFA0
            or (>= 0xFFF0 and <= 0xFFF8) or 0x1D159 or (>= 0xE0000 and <= 0xE0FFF) => false,
        ' ' => true,
        _ => Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator),
    };

    private static bool IsEmojiBase(Rune rune, Rune? after) => rune.IsAscii
        ? (Rune.IsDigit(rune) || rune.Value is '#' or '*') && after?.Value == 0x20E3
        : Rune.GetUnicodeCategory(rune) is UnicodeCategory.OtherSymbol or UnicodeCategory.ModifierSymbol or UnicodeCategory.MathSymbol
            or UnicodeCategory.OtherPunctuation or UnicodeCategory.DashPunctuation or UnicodeCategory.OtherNotAssigned;

    private static bool IsHan(Rune rune) => rune.Value is (>= 0x3400 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF) or (>= 0x20000 and <= 0x3FFFF);
}
