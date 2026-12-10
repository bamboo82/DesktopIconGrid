using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Tests;

/// <summary>
/// 0.20.0 plan 51 WP1: a refusal because this PC does not take files now is said at most once for each sending PC in
/// ten minutes; a batch of files is one notice.
/// </summary>
public sealed class RefusedNoticesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);
    private static readonly string Laptop = new('a', 32);
    private static readonly string Study = new('b', 32);

    [Fact]
    public void A_batch_of_refusals_from_one_PC_is_said_once()
    {
        var notices = new RefusedNotices();

        var said = Enumerable.Range(0, 20).Select(i => notices.Tell(Laptop, T0.AddSeconds(i))).ToList();

        Assert.Equal([true, .. Enumerable.Repeat(false, 19)], said);
    }

    [Fact]
    public void The_same_PC_is_said_again_ten_minutes_after_it_was_said_not_after_its_last_refusal()
    {
        var notices = new RefusedNotices();
        Assert.True(notices.Tell(Laptop, T0));
        Assert.False(notices.Tell(Laptop, T0.AddMinutes(9)));
        Assert.False(notices.Tell(Laptop, T0 + RefusedNotices.Every - TimeSpan.FromSeconds(1)));
        Assert.True(notices.Tell(Laptop, T0 + RefusedNotices.Every)); // from the notice, not from the refusal at 9 minutes
        Assert.False(notices.Tell(Laptop, T0 + RefusedNotices.Every + TimeSpan.FromMinutes(1)));
        Assert.Equal(TimeSpan.FromMinutes(10), RefusedNotices.Every);
    }

    [Fact]
    public void Each_PC_has_its_own_ten_minutes_and_an_id_is_one_whatever_its_case()
    {
        var notices = new RefusedNotices();
        Assert.True(notices.Tell(Laptop, T0));
        Assert.True(notices.Tell(Study, T0.AddMinutes(1)));
        Assert.False(notices.Tell(Laptop.ToUpperInvariant(), T0.AddMinutes(2)));
        Assert.False(notices.Tell(Study, T0.AddMinutes(10)));
        Assert.True(notices.Tell(Laptop, T0.AddMinutes(10)));
        Assert.True(notices.Tell(Study, T0.AddMinutes(11)));
    }

    [Fact]
    public void A_clock_that_went_back_says_it_again()
    {
        var notices = new RefusedNotices();
        Assert.True(notices.Tell(Laptop, T0));
        Assert.True(notices.Tell(Laptop, T0.AddHours(-1)));
        Assert.False(notices.Tell(Laptop, T0.AddHours(-1).AddMinutes(1)));
    }

    [Fact]
    public void Refusals_from_many_threads_are_said_once()
    {
        var notices = new RefusedNotices();
        var said = 0;

        Parallel.For(0, 200, _ =>
        {
            if (notices.Tell(Laptop, T0))
            {
                Interlocked.Increment(ref said);
            }
        });

        Assert.Equal(1, said);
    }
}
