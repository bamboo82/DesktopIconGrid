using System.Globalization;

namespace DesktopIconGrid.Core.SpecialIcons;

/// <summary>
/// The rule of <see cref="CommandTileSettings.IsShowable"/>, in a file of its own because the elevated drive helper is
/// compiled with it too (0.20.0 plan 53): no character that changes how the rest reads without being seen.
/// </summary>
public static class ShowableText
{
    public const int MaxSpaceRun = 8;

    public static bool Is(string text) =>
        !text.Any(c => char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            || (char.GetUnicodeCategory(c) is UnicodeCategory.SpaceSeparator && c != ' '))
        && !text.Contains(new string(' ', MaxSpaceRun + 1), StringComparison.Ordinal);
}
