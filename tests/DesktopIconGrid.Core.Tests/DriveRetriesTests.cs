using DesktopIconGrid.Core.Drives;

namespace DesktopIconGrid.Core.Tests;

/// <summary>0.20.0 review 72 F2: a network drive that failed at start is tried again when the network changes.</summary>
public sealed class DriveRetriesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 29, 8, 0, 0, TimeSpan.Zero);
    private static readonly DriveMapping Share = DriveMapping.Make('Y', @"\\nas\share")!;
    private static readonly DriveResult NotFound = new(DriveFailure.NotFound, 53);
    private DateTimeOffset _now = Start;

    private DriveRetries Waiting(bool notified = true)
    {
        var retries = new DriveRetries(() => _now);
        retries.Failed(Share, NotFound, notified, _now);
        return retries;
    }

    [Theory]
    [InlineData(53, true)]
    [InlineData(67, true)]
    [InlineData(1222, true)]
    [InlineData(1231, true)]
    [InlineData(5, false)]
    [InlineData(85, false)]
    [InlineData(86, false)]
    [InlineData(1219, false)]
    [InlineData(1326, false)]
    [InlineData(9999, false)]
    public void Only_a_server_that_was_not_reached_is_tried_again(int code, bool retried)
    {
        Assert.Equal(retried, DriveRetries.IsRetried(Share, DriveResult.FromCode(DriveKind.Network, code).Failure));
        var retries = new DriveRetries(() => _now);
        retries.Failed(Share, DriveResult.FromCode(DriveKind.Network, code), true, _now);
        Assert.Equal(retried ? 1 : 0, retries.Letters.Count);
    }

    [Fact]
    public void No_answer_in_time_is_tried_again_but_a_missing_password_a_taken_letter_and_a_folder_are_not()
    {
        Assert.True(DriveRetries.IsRetried(Share, DriveFailure.NoAnswer));
        Assert.False(DriveRetries.IsRetried(Share, DriveFailure.PasswordNeeded));
        Assert.False(DriveRetries.IsRetried(Share, DriveFailure.LetterTaken));
        Assert.False(DriveRetries.IsRetried(DriveMapping.Make('X', @"D:\Work")!, DriveFailure.NoAnswer));
    }

    [Fact]
    public void A_try_waits_for_the_network_to_change_and_5_s_after_the_last_event()
    {
        var retries = Waiting();
        Assert.Null(retries.Next);
        _now += TimeSpan.FromHours(1);
        Assert.Empty(retries.TakeDue());

        retries.NetworkChanged();
        _now += TimeSpan.FromSeconds(4);
        retries.NetworkChanged();
        Assert.Equal(_now.AddSeconds(5), retries.Next);
        _now += TimeSpan.FromSeconds(4.9);
        Assert.Empty(retries.TakeDue());
        _now += TimeSpan.FromSeconds(0.1);
        Assert.Equal([Share], retries.TakeDue());
        Assert.Empty(retries.TakeDue()); // once for a change
        Assert.Null(retries.Next);
    }

    [Fact]
    public void A_network_that_came_while_the_start_was_failing_counts()
    {
        var retries = new DriveRetries(() => _now);
        retries.NetworkChanged();
        _now += TimeSpan.FromSeconds(1);
        var began = _now;
        retries.Failed(Share, NotFound, true, began);
        Assert.Null(retries.Next); // that change was before the try

        _now += TimeSpan.FromSeconds(3);
        retries.NetworkChanged();
        _now += TimeSpan.FromSeconds(12);
        retries.Failed(Share, new(DriveFailure.NoAnswer), true, began);
        Assert.Equal([Share], retries.TakeDue());
    }

    [Fact]
    public void Tries_are_60_s_apart_and_10_at_most()
    {
        var retries = Waiting();
        for (var tried = 1; tried <= DriveRetries.Most; tried++)
        {
            Assert.Single(retries.Letters);
            retries.NetworkChanged();
            _now += TimeSpan.FromSeconds(5);
            if (tried > 1)
            {
                Assert.Empty(retries.TakeDue());
                Assert.Equal(_now.AddSeconds(55), retries.Next); // put off, not lost
                _now += TimeSpan.FromSeconds(55);
            }

            Assert.Single(retries.TakeDue());
            Assert.False(retries.Ended(Share, NotFound));
        }

        Assert.Empty(retries.Letters);
        retries.NetworkChanged();
        Assert.Null(retries.Next);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Connecting_at_last_is_told_only_when_the_failure_was(bool notified)
    {
        var retries = Waiting(notified);
        Assert.Equal(notified, retries.Ended(Share, DriveResult.Done));
        Assert.Empty(retries.Letters);
        Assert.False(retries.Ended(Share, DriveResult.Done)); // once
    }

    [Fact]
    public void A_wrong_password_the_user_and_a_changed_list_end_it()
    {
        var retries = Waiting();
        Assert.False(retries.Ended(Share, new(DriveFailure.WrongAccount)));
        Assert.Empty(retries.Letters);

        retries = Waiting();
        retries.Forget('Y');
        Assert.Empty(retries.Letters);

        retries = Waiting();
        retries.Keep(new DriveList([Share]));
        Assert.Single(retries.Letters);
        retries.Keep(new DriveList([Share], CreateAtStart: false));
        Assert.Empty(retries.Letters);

        retries = Waiting();
        retries.Keep(new DriveList([Share with { User = "admin" }]));
        Assert.Empty(retries.Letters);
    }
}
