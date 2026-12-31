using System.Globalization;
using System.Text;

namespace DesktopIconGrid.Core.Remote;

/// <summary>
/// The one invisible character that text from a phone may have: the joiner between two parts of an emoji ("a family"), and only
/// there (reviews 82 and 83). For what is typed and for a phone's name alike.
/// </summary>
internal static class EmojiJoiner
{
    /// <param name="before">The character before it, if any.</param>
    /// <param name="after">Where in <paramref name="text"/> the next one begins.</param>
    public static bool Is(Rune rune, Rune? before, string text, int after) =>
        rune.Value == 0x200D && before is { } last && IsPart(last) && after < text.Length && Rune.TryGetRuneAt(text, after, out var next) && IsPart(next);

    private static bool IsPart(Rune rune) => rune.Value == 0xFE0F || Rune.GetUnicodeCategory(rune) is UnicodeCategory.OtherSymbol or UnicodeCategory.ModifierSymbol;
}
