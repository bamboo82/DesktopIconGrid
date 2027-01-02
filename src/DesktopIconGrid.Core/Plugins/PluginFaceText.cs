namespace DesktopIconGrid.Core.Plugins;

/// <summary>How a face's text is laid on a tile: in one line, or in two where that lets it be drawn larger.</summary>
public static class PluginFaceText
{
    /// <summary>About as wide as a tile takes in one line before it has to be small: this many digits, or half as many Chinese characters.</summary>
    public const int OneLine = 9;

    /// <summary>What closes or ends something, and so begins no line.</summary>
    private const string NotFirst = "，。、！？：；）」』》〉】〕…％,.!?:;)]}%'\"";

    /// <summary>What opens something, and so ends no line.</summary>
    private const string NotLast = "（「『《〈【〔([{";

    /// <summary>The text with its own line break, or with one put where the longer line becomes shortest.</summary>
    public static string Lines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.Trim();
        if (text.Contains('\n') || Width(text) <= OneLine)
        {
            return text;
        }

        var best = text;
        var least = Width(text);
        for (var i = 1; i < text.Length; i++)
        {
            var isSpace = text[i] == ' ';
            if (!isSpace && !(IsWide(text[i - 1]) && IsWide(text[i])))
            {
                continue;
            }

            var (first, second) = (text[..i].TrimEnd(), text[i..].TrimStart());
            if (NotFirst.Contains(second[0]) || NotLast.Contains(first[^1]))
            {
                continue;
            }

            var width = Math.Max(Width(first), Width(second));
            if (width < least)
            {
                (best, least) = ($"{first}\n{second}", width);
            }
        }

        return best;
    }

    private static int Width(string text) => text.Sum(c => IsWide(c) ? 2 : 1);

    /// <summary>A Chinese or Japanese character, a Korean syllable or a full-width form, between two of which a line may end.</summary>
    private static bool IsWide(char c) => c is >= '\u2E80' and <= '\uD7A3' or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFF60';
}
