using DesktopIconGrid.Core.Plugins;

namespace DesktopIconGrid.Core.Tests.Plugins;

/// <summary>How a plugin's text is laid on its tile (plan 56).</summary>
public sealed class PluginFaceTextTests
{
    [Theory]
    [InlineData("12:34", "12:34")]
    [InlineData(" 九點半 ", "九點半")]
    [InlineData("half past nine", "half\npast nine")]
    [InlineData("quarter past eleven", "quarter\npast eleven")]
    [InlineData("十一點四十五分", "十一點\n四十五分")]
    [InlineData("its own\nbreak stays here", "its own\nbreak stays here")]
    [InlineData("indivisible", "indivisible")]
    [InlineData("一二三，四五", "一二\n三，四五")]
    [InlineData("一二三「四」五六", "一二三\n「四」五六")]
    [InlineData("seventeen ... more", "seventeen ...\nmore")]
    public void A_long_text_is_broken_where_its_lines_are_shortest(string text, string lines) => Assert.Equal(lines, PluginFaceText.Lines(text));
}
