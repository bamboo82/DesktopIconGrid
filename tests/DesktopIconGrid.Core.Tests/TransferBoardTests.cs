using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Tests;

/// <summary>
/// 0.20.0 plan 45 WP3: what the Transfers window shows and when, without a window. Shown at once, from a transfer's start
/// (review 70 E4), an ended one too; an ended row says how for 3 s; the window goes 3 s after the last row ended; its ✕ hides it until every
/// row went; a row's ✕ gives up that row alone; the rate is what was measured, never before a second of it.
/// </summary>
public sealed class TransferBoardTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void A_transfer_is_shown_at_once_and_one_that_ended_within_100_ms_for_its_three_seconds()
    {
        // Review 70 E4: no wait; a zip over the LAN or an empty folder ends at once, and is seen for 3 s all the same.
        var board = new TransferBoard();
        board.Begin("slow", TransferDirection.Sending, "b.iso", "Laptop", false, 1, 1000, At(0), null);
        Assert.True(board.Tick(At(0)));
        Assert.Null(board.NextChange(At(0))); // nothing to wait for while it runs

        var quick = new TransferBoard();
        quick.Begin("quick", TransferDirection.Sending, "a.zip", "Laptop", false, 1, 100, At(10), null);
        quick.End("quick", TransferState.Done, At(10.1));
        Assert.True(quick.Tick(At(10.1)));
        Assert.Equal(TransferState.Done, quick.Rows.Single().State);
        Assert.Equal(At(13.1), quick.NextChange(At(10.1)));
        Assert.True(quick.Tick(At(13.05)));
        Assert.False(quick.Tick(At(13.1)));
        Assert.Empty(quick.Rows);
    }

    [Fact]
    public void An_ended_row_says_how_for_three_seconds_and_the_window_goes_three_seconds_after_the_last()
    {
        var board = new TransferBoard();
        board.Begin("a", TransferDirection.Sending, "a.iso", "Laptop", false, 1, 1000, At(0), null);
        board.Begin("b", TransferDirection.Sending, "b.iso", "Laptop", false, 1, 1000, At(0.5), null);
        Assert.True(board.Tick(At(2)));

        board.End("a", TransferState.Cancelled, At(3));
        Assert.True(board.Tick(At(5.9)));
        Assert.Equal([TransferState.Cancelled, TransferState.Running], board.Rows.Select(row => row.State));
        Assert.Equal(At(6), board.NextChange(At(5.9)));
        Assert.True(board.Tick(At(6))); // "a" went, "b" runs on
        Assert.Equal(["b"], board.Rows.Select(row => row.Key));

        board.End("b", TransferState.Failed, At(7));
        board.End("b", TransferState.Done, At(7.5)); // one that ended keeps how it ended
        Assert.Equal(TransferState.Failed, board.Rows.Single().State);
        Assert.True(board.Tick(At(9.9)));
        Assert.False(board.Tick(At(10)));
        Assert.Empty(board.Rows);
    }

    [Fact]
    public void The_windows_cross_hides_it_until_every_row_went_and_the_transfers_go_on()
    {
        var board = new TransferBoard();
        board.Begin("a", TransferDirection.Receiving, "a.iso", "Desk", false, 1, 1000, At(0), null);
        Assert.True(board.Tick(At(2)));

        board.Dismiss();
        Assert.False(board.Tick(At(2.1)));
        board.Begin("b", TransferDirection.Receiving, "b.iso", "Desk", false, 1, 1000, At(3), null); // a batch's next file
        board.Progress("a", 500, 0, At(4));
        Assert.False(board.Tick(At(6)));
        Assert.Equal(500, board.Rows[0].Bytes); // it goes on
        board.End("a", TransferState.Done, At(7));
        board.End("b", TransferState.Done, At(8));
        Assert.False(board.Tick(At(10)));
        Assert.False(board.Tick(At(11))); // every row went
        Assert.False(board.IsDismissed);

        board.Begin("c", TransferDirection.Receiving, "c.iso", "Desk", false, 1, 1000, At(20), null);
        Assert.True(board.Tick(At(22)));
    }

    [Fact]
    public void A_rows_cross_gives_up_that_row_alone_and_only_while_it_runs()
    {
        var board = new TransferBoard();
        var cancelled = new List<string>();
        board.Begin("a", TransferDirection.Sending, "a.iso", "Laptop", false, 1, 1000, At(0), () => cancelled.Add("a"));
        board.Begin("b", TransferDirection.Sending, "b.iso", "Laptop", false, 1, 1000, At(0), () => cancelled.Add("b"));

        board.CancelRow("b");
        Assert.Equal(["b"], cancelled);
        Assert.Equal(TransferState.Running, board.Rows[1].State); // its end comes as it ends

        board.End("a", TransferState.Done, At(1));
        board.CancelRow("a");
        board.CancelRow("none");
        Assert.Equal(["b"], cancelled);
    }

    [Fact]
    public void A_folders_row_counts_its_files_and_how_far_never_goes_back_or_past_its_size()
    {
        var board = new TransferBoard();
        var row = board.Begin("f", TransferDirection.Sending, "Trip", "Laptop", true, 340, 1000, At(0), null);
        board.Progress("f", 420, 12, At(1));
        Assert.Equal((420, 12, 42), (row.Bytes, row.FilesDone, row.Percent));

        board.Progress("f", 300, 10, At(1.2)); // a late report of before
        Assert.Equal((420, 12), (row.Bytes, row.FilesDone));
        board.Progress("f", 5000, 400, At(1.4));
        Assert.Equal((1000, 340, 100), (row.Bytes, row.FilesDone, row.Percent));

        var empty = board.Begin("e", TransferDirection.Sending, "Empty", "Laptop", true, 0, 0, At(0), null);
        Assert.Equal((1, 0), (empty.Files, empty.Percent));
        board.End("e", TransferState.Done, At(1));
        Assert.Equal(100, empty.Percent);
    }

    [Fact]
    public void The_rate_is_what_was_measured_never_before_a_second_of_it_and_the_time_left_follows_it()
    {
        var board = new TransferBoard();
        var row = board.Begin("a", TransferDirection.Sending, "a.iso", "Laptop", false, 1, 100_000_000, At(0), null);
        board.Progress("a", 500_000, 0, At(0.5));
        Assert.Null(row.Rate); // half a second is no measure
        Assert.Null(row.Left);

        board.Progress("a", 10_000_000, 0, At(2));
        Assert.Equal(5_000_000, row.Rate!.Value, 1);
        Assert.Equal(TimeSpan.FromSeconds(18), row.Left);

        // It slows: the last 5 s count, not the start.
        for (var second = 3; second <= 10; second++)
        {
            board.Progress("a", 10_000_000 + ((second - 2) * 1_000_000L), 0, At(second));
        }

        Assert.InRange(row.Rate!.Value, 900_000, 1_100_000);
        Assert.InRange(row.Left!.Value.TotalSeconds, 75, 90);

        // Nothing moves: the rate falls as the seconds pass.
        board.Tick(At(14));
        Assert.True(row.Rate < 500_000);

        board.End("a", TransferState.Cancelled, At(15));
        Assert.Null(row.Rate);
        Assert.Null(row.Left);
    }

    [Fact]
    public void Receiving_rows_take_the_newest_message_and_an_end_seen_before_its_beginning_stays_ended()
    {
        var board = new TransferBoard();
        var cancelled = new List<string>();
        var transfer = new string('a', 32);
        Arriving Message(ArrivingState state, long bytes, long sequence) => new(transfer, "Trip", true, 3, 1, 900, bytes, state, sequence);

        board.Take("desk-id", "Desk", Message(ArrivingState.Running, 0, 1), At(0), cancelled.Add);
        board.Take("desk-id", "Desk", Message(ArrivingState.Running, 600, 3), At(1));
        board.Take("desk-id", "Desk", Message(ArrivingState.Running, 300, 2), At(1.1), cancelled.Add); // older: left
        var row = board.Rows.Single();
        Assert.Equal((TransferBoard.KeyOf("desk-id", transfer), TransferDirection.Receiving, "Desk", true, 3, 600L), (row.Key, row.Direction, row.Peer, row.IsFolder, row.Files, row.Bytes));

        board.CancelRow(row.Key);
        Assert.Equal([transfer], cancelled); // the transfer by its id, as CancelIncoming(transfer) takes it
        board.Take("desk-id", "Desk", Message(ArrivingState.Cancelled, 600, 4), At(2));
        Assert.Equal(TransferState.Cancelled, row.State);

        // Another one whose end came first (raised on another thread): its beginning, older, does not start it again.
        var other = new string('b', 32);
        board.Take("desk-id", "Desk", new Arriving(other, "b.bin", false, 1, 0, 10, 10, ArrivingState.Done, 9), At(3));
        board.Take("desk-id", "Desk", new Arriving(other, "b.bin", false, 1, 0, 10, 0, ArrivingState.Running, 8), At(3.1));
        Assert.Equal(TransferState.Done, board.Rows.Single(r => r.Name == "b.bin").State);
        Assert.False(board.Tick(At(6.5))); // both ended 3 s ago or more: gone
    }
}
