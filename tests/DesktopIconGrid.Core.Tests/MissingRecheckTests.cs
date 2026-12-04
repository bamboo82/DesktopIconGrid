using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Core.Tests;

/// <summary>0.17.1 plan 43 WP2: when the bar looks again for missing targets, and what it never calls missing.</summary>
public sealed class MissingRecheckTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_bars_use_checks_at_most_once_a_minute()
    {
        var recheck = new MissingRecheck();

        Assert.True(recheck.TryStart(Start));
        Assert.False(recheck.TryStart(Start.AddSeconds(1)));
        Assert.False(recheck.TryStart(Start.AddSeconds(59.9)));
        Assert.True(recheck.TryStart(Start.AddSeconds(60)));
        Assert.False(recheck.TryStart(Start.AddSeconds(100)));
        Assert.True(recheck.TryStart(Start.AddSeconds(121)));
    }

    [Fact]
    public void A_check_for_another_reason_starts_the_minute_again()
    {
        var recheck = new MissingRecheck();
        Assert.True(recheck.TryStart(Start));

        recheck.Checked(Start.AddSeconds(50)); // a layout arrived

        Assert.False(recheck.TryStart(Start.AddSeconds(70)));
        Assert.True(recheck.TryStart(Start.AddSeconds(110)));
    }

    [Fact]
    public void A_clock_that_went_back_does_not_stop_the_checks()
    {
        var recheck = new MissingRecheck();
        Assert.True(recheck.TryStart(Start));

        Assert.True(recheck.TryStart(Start.AddHours(-1)));
    }

    [Theory]
    [InlineData(@"\\server\share\app.exe")]
    [InlineData(@"\\?\C:\Gone\app.exe")]
    [InlineData(@"shell:Downloads")]
    [InlineData(@"::{20D04FE0-3AEA-1069-A2D8-08002B30309D}")]
    [InlineData(@"notepad.exe")]
    [InlineData(@"https://example.com")]
    public void Paths_off_a_drive_letter_are_never_missing(string location)
    {
        Assert.False(LocationProbe.IsMissing(new ShortcutItem { Location = location }, _ => false, _ => false));
        Assert.False(LocationProbe.IsMissing(new ShortcutItem { Location = location, OpenAsStack = true }, _ => false, _ => false));
    }

    [Fact]
    public void A_folder_stack_is_checked_by_the_same_rule()
    {
        var stack = new ShortcutItem { Location = @"D:\Projects", OpenAsStack = true };

        Assert.True(LocationProbe.IsMissing(stack, _ => false, _ => false));
        Assert.False(LocationProbe.IsMissing(stack, _ => false, path => path == @"D:\Projects"));
        Assert.False(LocationProbe.IsMissing(stack, _ => true, _ => false)); // a removable or network drive: never
    }
}
