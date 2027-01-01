using DesktopIconGrid.Core.SpecialIcons;

namespace DesktopIconGrid.Core.Tests;

/// <summary>What may be shown before it is acted on, read by whole characters (review 85 P5).</summary>
public class ShowableTextTests
{
    [Theory]
    [InlineData("")]
    [InlineData("Word 2024 (中文) – ünïcödé")]
    [InlineData("e\u0301 หนังสือ हिन्दी العربية עברית 한국어")]
    [InlineData("👍🏽 🇹🇼 😀")]
    [InlineData("❤\uFE0F ▶\uFE0F ⚙\uFE0F ‼\uFE0F ↔\uFE0F ©\uFE0F 〰\uFE0F 🅰\uFE0F ㊗\uFE0F ▶\uFE0E")]
    [InlineData("1\uFE0F\u20E3 #\uFE0F\u20E3")]
    [InlineData("葛\U000E0100城 \uE700 \U0001F6DC")] // a form of a letter, Windows' symbol font, a newer emoji
    public void What_passed_before_and_is_seen_still_passes(string text)
    {
        Assert.True(ShowableText.Is(text));
        Assert.True(CommandTileSettings.IsShowable(text));
        Assert.Equal(text, ShowableText.Mend(text, "?"));
    }

    [Theory]
    [InlineData("\u200D")]
    [InlineData("\u202E")]
    [InlineData("\u00A0")]
    [InlineData("\u2028")]
    [InlineData("\n")]
    [InlineData("\U000E0061")] // tags
    [InlineData("\U000E0001")]
    [InlineData("\U000E007F")]
    [InlineData("\U0001D173")] // format characters of music
    [InlineData("\U0001D17A")]
    [InlineData("\U0001BCA0")]
    [InlineData("\U00013430")]
    [InlineData("\u3164")] // blank letters
    [InlineData("\uFFA0")]
    [InlineData("\u115F")]
    [InlineData("\u1160")]
    [InlineData("\u2800")]
    [InlineData("\u034F")]
    [InlineData("\u17B4")]
    [InlineData("\u180B")]
    [InlineData("\uFE0F")] // selectors after what has no other form
    [InlineData("\uFE00")]
    [InlineData("\U000E0100")]
    public void What_is_not_seen_is_refused_and_mended(string hidden)
    {
        Assert.False(ShowableText.Is(hidden));
        Assert.False(ShowableText.Is($"a{hidden}"));
        Assert.False(ShowableText.Is($"a{hidden}b"));
        Assert.Equal("a?b", ShowableText.Mend($"a{hidden}b", "?"));
    }

    [Fact]
    public void Two_selectors_and_a_digit_alone_are_no_emoji()
    {
        Assert.False(ShowableText.Is("❤\uFE0F\uFE0F"));
        Assert.False(ShowableText.Is("1\uFE0F"));
        Assert.True(ShowableText.Is(new string(' ', 8)));
        Assert.False(ShowableText.Is(new string(' ', 9)));
    }
}
