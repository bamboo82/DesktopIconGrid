using System.Globalization;
using System.Resources;

namespace ClockWords;

/// <summary>
/// The plugin's texts: Strings.resx is English, the two others beside it are found by the language of the thread, which is the bar's.
/// A bar in zh-TW gets zh-Hant, and one in a language that is not there gets English.
/// </summary>
internal static class Strings
{
    private static readonly ResourceManager Texts = new("ClockWords.Strings", typeof(Strings).Assembly);

    public static string Of(string name) => Texts.GetString(name) ?? throw new ArgumentException($"no text {name}", nameof(name));

    public static string Of(string name, object value) => string.Format(CultureInfo.CurrentCulture, Of(name), value);
}
