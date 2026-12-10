using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Tests;

/// <summary>The words of the transfers' log lines (review 70 E3).</summary>
public sealed class TransferLogTests
{
    [Theory]
    [InlineData(0, 1000, "0 B/s")]
    [InlineData(512, 1000, "512 B/s")]
    [InlineData(3_500, 1000, "3.4 KB/s")]
    [InlineData(6_291_456, 1000, "6.0 MB/s")]
    [InlineData(31_457_280, 5000, "6.0 MB/s")]
    [InlineData(2_147_483_648, 1000, "2.0 GB/s")]
    [InlineData(1_000, 0, "976.6 KB/s")] // no time at all is taken as a millisecond
    public void The_rate_is_the_mean_in_units_of_1024(long bytes, int milliseconds, string rate) =>
        Assert.Equal(rate, TransferLog.Rate(bytes, TimeSpan.FromMilliseconds(milliseconds)));

    [Fact]
    public void Counts_bytes_and_names_read_alike_in_every_line()
    {
        Assert.Equal("300 of 5,000", TransferLog.Count(300, 5000));
        Assert.Equal("1 byte", TransferLog.Bytes(1));
        Assert.Equal("1,048,576 bytes", TransferLog.Bytes(1_048_576));
        Assert.Equal("Study (0123abcd)", TransferLog.Who("Study", "0123abcd" + new string('0', 24)));
        Assert.Equal("0123abcd", TransferLog.Who("​\n", "0123abcd" + new string('0', 24))); // no printable name: the id's start
        Assert.Equal("\"photo.jpg\"", TransferLog.Quoted("photo‮.jpg\r\n")); // no control or invisible characters
        Assert.Equal(TransferLog.MaxPathLength + 2, TransferLog.Quoted(new string('a', 400)).Length);
        Assert.Equal("\"\"", TransferLog.Quoted(null));
    }

    [Theory]
    [InlineData(FileSendOutcome.Sent, null, false, "sent")]
    [InlineData(FileSendOutcome.Refused, "off", true, "refused there (off)")]
    [InlineData(FileSendOutcome.Failed, "hash", true, "failed there (hash)")]
    [InlineData(FileSendOutcome.Failed, "photos/a.jpg: The cloud file provider is not running.", false, "failed here (photos/a.jpg: The cloud file provider is not running.)")]
    [InlineData(FileSendOutcome.Cancelled, null, false, "cancelled here")]
    [InlineData(FileSendOutcome.CancelledThere, null, false, "cancelled there")]
    [InlineData(FileSendOutcome.Closed, null, false, "not ended: the connection closed")]
    [InlineData(FileSendOutcome.TooLarge, null, false, "not sent: over 2 GB")]
    [InlineData(FileSendOutcome.TooOld, null, false, "not sent: the other PC's version takes no folder")]
    public void How_a_send_ended_is_said_in_words(FileSendOutcome outcome, string? reason, bool fromThere, string words) =>
        Assert.Equal(words, TransferLog.Words(new FileSendResult(outcome, reason, FromThere: fromThere)));

    [Fact]
    public void The_other_PCs_words_are_printable_ascii_of_at_most_40_characters()
    {
        Assert.Equal("refused there (abc)", TransferLog.Words(new FileSendResult(FileSendOutcome.Refused, "a\u0007b中c", FromThere: true)));
        Assert.Equal(TransferLog.MaxReasonLength, TransferLog.FromThere(new string('x', 100)).Length);
        Assert.Equal("not sent: over the limit of Files", TransferLog.Words(new FileSendResult(FileSendOutcome.OverLimit, Limit: FolderLimit.Files)));
    }

    [Fact]
    public void A_folders_file_lines_are_info_up_to_50_files_and_debug_past_them_with_info_every_100()
    {
        var log = new AppLog(capacity: 1000);
        for (var i = 1; i <= 50; i++)
        {
            TransferLog.FolderFileSent(log, "Laptop (eeeeeeee)", "Fifty", i, 50, $"f{i}.txt", 1);
        }

        Assert.Equal(50, log.Snapshot().Count(entry => entry.Level == LogLevel.Info));
        log.Clear();
        for (var i = 1; i <= 251; i++)
        {
            TransferLog.FolderFileReceived(log, "Study (11111111)", "Many", i, 251, $"f{i}.txt", 1);
        }

        Assert.Equal(251, log.Snapshot().Count(entry => entry.Level == LogLevel.Debug));
        Assert.Equal(
            ["Study (11111111): the folder \"Many\" arriving: 100 of 251 files", "Study (11111111): the folder \"Many\" arriving: 200 of 251 files"],
            log.Snapshot().Where(entry => entry.Level == LogLevel.Info).Select(entry => entry.Message));
    }
}
