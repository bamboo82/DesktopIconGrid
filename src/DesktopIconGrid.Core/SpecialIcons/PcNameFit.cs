using System.Globalization;

namespace DesktopIconGrid.Core.SpecialIcons;

/// <summary>
/// How This PC's name is laid out in its tile (0.19.0 plan 48 P3): one line, or two, and the size, in the tile's 100 units.
/// </summary>
/// <param name="Size">The text's size in the tile's 100 units.</param>
/// <param name="First">The first line (the only one when <paramref name="Second"/> is <see langword="null"/>).</param>
/// <param name="Second">The second line, or <see langword="null"/> for one line.</param>
/// <param name="Cut">A line is still wider than the room at <paramref name="Size"/>: it ends in an ellipsis where it is drawn.</param>
public sealed record PcNameLayout(double Size, string First, string? Second, bool Cut)
{
    public bool HasSecond => Second is not null;
}

/// <summary>
/// The fitting rule of the PC name tile (0.19.0 plan 48 P3), apart from fonts, so it can be tested anywhere: the name
/// starts at <see cref="StartSize"/> (or the size a look sets) and is made smaller to fit the tile's width less
/// <see cref="Side"/> each side; where that would go below <see cref="SmallestOneLine"/> it is broken into two lines at a
/// space, after a hyphen, or between a CJK and a Latin run (the break whose longer line is shortest), else in the middle,
/// and the two lines are as large as fits up to the start size, never below <see cref="SmallestOneLine"/>; a line that
/// still does not fit is cut with an ellipsis where it is drawn. Widths are asked of the caller, at size 1.
/// </summary>
public static class PcNameFit
{
    /// <summary>The size the name starts at without a look, in the tile's 100 units.</summary>
    public const double StartSize = 34;

    /// <summary>Below this the name is not made smaller on one line: it is broken into two.</summary>
    public const double SmallestOneLine = 16;

    /// <summary>The room kept clear at each side of the tile, in its units.</summary>
    public const double Side = 6;

    /// <summary>The tile's width in its own units.</summary>
    public const double TileWidth = 100;

    /// <summary>How wide the name may be: the tile less <see cref="Side"/> each side.</summary>
    public static double Room(double tileWidth = TileWidth) => Math.Max(0, tileWidth - (2 * Side));

    /// <summary>
    /// The layout of <paramref name="name"/> in a tile <paramref name="tileWidth"/> wide, starting at
    /// <paramref name="start"/>; <paramref name="widthAtOne"/> gives a text's width at size 1 in the font it is drawn in.
    /// </summary>
    public static PcNameLayout Choose(string? name, Func<string, double> widthAtOne, double start = StartSize, double tileWidth = TileWidth)
    {
        ArgumentNullException.ThrowIfNull(widthAtOne);
        var text = (name ?? string.Empty).Trim();
        start = start > 0 ? start : StartSize;
        if (text.Length == 0)
        {
            return new PcNameLayout(start, string.Empty, null, false);
        }

        var room = Room(tileWidth);
        var floor = Math.Min(SmallestOneLine, start); // a look smaller than 16 is not broken for being small
        var wide = widthAtOne(text);
        var one = wide <= 0 ? start : Math.Min(start, room / wide);
        if (one >= floor - 1e-9)
        {
            return new PcNameLayout(one, text, null, false);
        }

        if (Split(text, widthAtOne) is not var (first, second))
        {
            return new PcNameLayout(floor, text, null, true); // one character: nothing to break
        }

        var longer = Math.Max(widthAtOne(first), widthAtOne(second));
        var size = Math.Max(floor, longer <= 0 ? start : Math.Min(start, room / longer));
        return new PcNameLayout(size, first, second, longer * size > room + 1e-9);
    }

    /// <summary>
    /// Where <paramref name="text"/> breaks into two lines: at a space (dropped), after a hyphen (kept on the first line), or
    /// between a CJK and a Latin run, whichever leaves the shorter longer line; with none of them, in the middle (by text
    /// elements, so a surrogate pair or a combining mark stays whole). <see langword="null"/> for fewer than two elements.
    /// </summary>
    public static (string First, string Second)? Split(string text, Func<string, double> widthAtOne)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(widthAtOne);
        (string, string)? best = null;
        var bestWidth = double.MaxValue;
        for (var i = 1; i < text.Length; i++)
        {
            var before = text[i - 1];
            var after = text[i];
            if (char.IsLowSurrogate(after))
            {
                continue;
            }

            var breaks = before == ' ' || IsHyphen(before) || (IsCjk(before) && IsLatin(after)) || (IsLatin(before) && IsCjk(after));
            if (!breaks)
            {
                continue;
            }

            var first = text[..i].TrimEnd();
            var second = text[i..].TrimStart();
            if (first.Length == 0 || second.Length == 0)
            {
                continue;
            }

            var width = Math.Max(widthAtOne(first), widthAtOne(second));
            if (width < bestWidth)
            {
                best = (first, second);
                bestWidth = width;
            }
        }

        if (best is { } found)
        {
            return found;
        }

        var elements = StringInfo.ParseCombiningCharacters(text); // where each text element starts
        if (elements.Length < 2)
        {
            return null;
        }

        var middle = elements[elements.Length / 2];
        return (text[..middle], text[middle..]);
    }

    private static bool IsHyphen(char c) => c is '-' or '‐' or '‑';

    /// <summary>Han, kana, Hangul, bopomofo and their punctuation and full-width forms.</summary>
    internal static bool IsCjk(char c) =>
        c is (>= '⺀' and <= '⿟') or (>= '　' and <= '〿') or (>= '぀' and <= 'ヿ') or (>= '㄀' and <= 'ㇿ')
            or (>= '㐀' and <= '䶿') or (>= '一' and <= '鿿') or (>= '가' and <= '힯') or (>= '豈' and <= '﫿')
            or (>= '＀' and <= '￯');

    /// <summary>Latin letters and digits.</summary>
    internal static bool IsLatin(char c) => char.IsAsciiLetterOrDigit(c) || (c is >= 'À' and <= 'ɏ' && char.IsLetter(c));
}
