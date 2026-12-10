using DesktopIconGrid.Core.SpecialIcons;

namespace DesktopIconGrid.Core.Tests;

/// <summary>
/// 0.19.0 plan 48 P3: This PC's name in its tile, as a pure function of the name and the widths the font gives. The fake
/// font: a Latin character 0.6 wide at size 1, a space 0.3, anything else (a CJK character) 1.0, half of that for each half
/// of a surrogate pair. The room is 100 less 6 each side: 88.
/// </summary>
public sealed class PcNameFitTests
{
    private static double Width(string text) => text.Sum(c => c == ' ' ? 0.3 : char.IsSurrogate(c) ? 0.5 : c < 0x2E80 ? 0.6 : 1.0);

    [Fact]
    public void A_short_name_is_one_line_at_34()
    {
        var layout = PcNameFit.Choose("PC-1", Width); // 2.4 × 34 = 81.6 of 88
        Assert.Equal(new PcNameLayout(34, "PC-1", null, false), layout);
        Assert.False(layout.HasSecond);
        Assert.Equal(88, PcNameFit.Room());
    }

    [Fact]
    public void A_longer_name_is_made_smaller_on_one_line_down_to_16()
    {
        var layout = PcNameFit.Choose("Desktop", Width); // 4.2 wide: 88 / 4.2
        Assert.Equal("Desktop", layout.First);
        Assert.Null(layout.Second);
        Assert.Equal(88 / 4.2, layout.Size, 6);
        Assert.False(layout.Cut);

        var sixteen = PcNameFit.Choose(new string('A', 9) + " ", Width); // trimmed: 5.4 wide, 16.3
        Assert.Null(sixteen.Second);
        Assert.True(sixteen.Size >= PcNameFit.SmallestOneLine);
    }

    [Fact]
    public void Below_16_it_breaks_at_a_space_and_the_two_lines_grow_back_up_to_what_fits()
    {
        var layout = PcNameFit.Choose("Work laptop", Width); // one line 6.3 wide: 14.0, below 16
        Assert.Equal(("Work", "laptop"), (layout.First, layout.Second));
        Assert.Equal(88 / 3.6, layout.Size, 6); // the longer line, "laptop", fits
        Assert.False(layout.Cut);
    }

    [Fact]
    public void After_a_hyphen_the_hyphen_stays_on_the_first_line()
    {
        var layout = PcNameFit.Choose("DESKTOP-7H3K2QF", Width); // Windows' own name: 9.0 wide, 9.8 on one line
        Assert.Equal(("DESKTOP-", "7H3K2QF"), (layout.First, layout.Second));
        Assert.Equal(88 / 4.8, layout.Size, 6);
    }

    [Fact]
    public void Between_a_CJK_and_a_Latin_run_the_break_that_leaves_the_shorter_longer_line_is_taken()
    {
        // 7.4 wide, 11.9 on one line. Two places: 辦公室 | Mini電腦 (4.4) and 辦公室Mini | 電腦 (5.4); the first is shorter.
        var layout = PcNameFit.Choose("辦公室Mini電腦", Width);
        Assert.Equal(("辦公室", "Mini電腦"), (layout.First, layout.Second));
        Assert.Equal(88 / 4.4, layout.Size, 6);
        Assert.False(layout.Cut);

        // A space and a run boundary are both places to break: 我的Surface | Pro (6.2) is more even than 我的 | Surface Pro (6.3).
        Assert.Equal(("我的Surface", "Pro"), PcNameFit.Split("我的Surface Pro", Width));
    }

    [Fact]
    public void Of_several_spaces_the_most_even_break_is_taken_and_no_line_has_spaces_at_its_ends()
    {
        var (first, second) = PcNameFit.Split("Studio  PC upstairs", Width)!.Value;
        Assert.Equal(("Studio  PC", "upstairs"), (first, second)); // 5.4 against 4.8; "Studio" | "PC upstairs" leaves 6.3
        Assert.Equal(first.Trim(), first);
        Assert.Equal(second.Trim(), second);
    }

    [Fact]
    public void A_name_with_nowhere_to_break_is_broken_in_the_middle()
    {
        var layout = PcNameFit.Choose("我的工作用桌上型電腦", Width); // 10.0 wide: 8.8 on one line
        Assert.Equal(("我的工作用", "桌上型電腦"), (layout.First, layout.Second));
        Assert.Equal(88 / 5.0, layout.Size, 6);

        // By text elements: a surrogate pair is never cut in two.
        var pairs = string.Concat(Enumerable.Repeat("\U0002000B", 20)); // 20.0 wide
        var (first, second) = PcNameFit.Split(pairs, Width)!.Value;
        Assert.Equal((20, 20), (first.Length, second.Length));
        Assert.False(char.IsHighSurrogate(first[^1]));
    }

    [Fact]
    public void Two_lines_never_go_below_16_and_what_still_does_not_fit_is_cut()
    {
        var name = new string('W', 30); // 18.0 wide: two lines of 9.0 would be 9.8
        var layout = PcNameFit.Choose(name, Width);
        Assert.Equal(PcNameFit.SmallestOneLine, layout.Size);
        Assert.True(layout.HasSecond);
        Assert.True(layout.Cut);

        var one = PcNameFit.Choose("我", s => 10); // one character too wide: nothing to break, cut
        Assert.Equal(new PcNameLayout(16, "我", null, true), one);
    }

    [Fact]
    public void A_look_s_size_is_where_it_starts_and_shrinking_still_applies()
    {
        Assert.Equal(88 / 2.4, PcNameFit.Choose("PC-1", Width, start: 50).Size, 6); // 120 wide at 50: made smaller
        Assert.Equal(20, PcNameFit.Choose("PC-1", Width, start: 20).Size); // never larger than asked

        // A look smaller than 16: one line while it fits at that size, and two lines no smaller than it.
        Assert.Equal(new PcNameLayout(12, "Desktop", null, false), PcNameFit.Choose("Desktop", Width, start: 12));
        var small = PcNameFit.Choose("Work laptop computer", Width, start: 12);
        Assert.True(small.HasSecond);
        Assert.Equal(12, small.Size);
    }

    [Fact]
    public void An_empty_name_draws_nothing_at_the_start_size()
    {
        Assert.Equal(new PcNameLayout(34, string.Empty, null, false), PcNameFit.Choose("  ", Width));
        Assert.Equal(new PcNameLayout(34, string.Empty, null, false), PcNameFit.Choose(null, Width));
    }

    [Theory]
    [InlineData('辦', true)]
    [InlineData('か', true)]
    [InlineData('한', true)]
    [InlineData('Ａ', true)]
    [InlineData('A', false)]
    [InlineData('é', false)]
    public void CJK_and_Latin_are_told_apart(char c, bool cjk)
    {
        Assert.Equal(cjk, PcNameFit.IsCjk(c));
        Assert.Equal(!cjk, PcNameFit.IsLatin(c));
    }

    [Fact]
    public void The_kind_and_its_stand_in_for_older_versions()
    {
        Assert.Equal("pc-name", SpecialIconKinds.PcName);
        Assert.True(BuiltInTextIcons.IsStandIn("PC-NAME", BuiltInTextIcons.PcName));
        Assert.Equal("", BuiltInTextIcons.PcName.Text);
        Assert.False(BuiltInTextIcons.IsStandIn(SpecialIconKinds.Computer, BuiltInTextIcons.PcName));
        Assert.False(BuiltInTextIcons.IsStandIn(SpecialIconKinds.PcName, BuiltInTextIcons.PcName with { FontSize = 30 }));
        Assert.Null(BuiltInTextIcons.For(SpecialIconKinds.PcName)); // the tile draws the name, not a glyph
    }
}
