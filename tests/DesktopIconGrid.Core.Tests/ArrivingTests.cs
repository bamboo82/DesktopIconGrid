using System.Security.Cryptography;
using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Tests;

/// <summary>
/// 0.20.0 plan 45 WP3: <see cref="FileTransfers.Receiving"/>, what the receiving PC's Transfers window is told: a file or
/// folder as it begins, moves on (at most five a second) and ends (kept, cancelled at either side, or failed), each
/// message numbered; and <see cref="FileTransfers.CancelIncoming(string)"/> giving up only the transfer it names.
/// </summary>
[Collection(Name)]
public sealed class ArrivingTests : IDisposable
{
    public const string Name = "Report every";

    private static readonly string Low = new('1', 32);
    private static readonly string High = new('e', 32);
    private static readonly string Session = new('5', 32);

    private readonly string _root = Directory.CreateTempSubdirectory("dig-arriving-").FullName;
    private readonly List<MemoryPeerLink> _links = [];
    private readonly TimeSpan _reportEvery = FileTransfers.ReportEvery;

    public void Dispose()
    {
        FileTransfers.ReportEvery = _reportEvery;
        foreach (var link in _links)
        {
            link.Close();
        }

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private (MemoryPeerLink LowLink, FileTransfers Sender, FileTransfers Receiver, List<Arriving> Said, string Folder) Connect(bool receives = true)
    {
        var (lowLink, highLink) = MemoryPeerLink.Pair();
        _links.Add(lowLink);
        var now = DateTimeOffset.UtcNow;
        var low = new DirectPeer(lowLink, Low, High, Session, now.AddMinutes(1), () => DateTimeOffset.UtcNow, "0.20.0");
        var high = new DirectPeer(highLink, High, Low, Session, now.AddMinutes(1), () => DateTimeOffset.UtcNow, "0.20.0");
        var folder = Path.Combine(_root, "in");
        var inbox = new FileTransfersTests.FakeInbox(folder) { Receives = receives };
        var sender = new FileTransfers(low, null);
        var receiver = new FileTransfers(high, inbox);
        var said = new List<Arriving>();
        receiver.Receiving += (_, arriving) =>
        {
            lock (said)
            {
                said.Add(arriving);
            }
        };
        lowLink.Open();
        return (lowLink, sender, receiver, said, folder);
    }

    private string MakeFile(string name, int size)
    {
        var path = Path.Combine(_root, "out", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(size));
        return path;
    }

    private static List<Arriving> InOrder(List<Arriving> said)
    {
        lock (said)
        {
            return [.. said.OrderBy(arriving => arriving.Sequence)];
        }
    }

    private static bool Until(Func<bool> condition) => SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(10));

    [Fact]
    public async Task A_file_is_said_as_it_begins_moves_on_and_is_kept_each_message_numbered()
    {
        FileTransfers.ReportEvery = TimeSpan.Zero;
        var pcs = Connect();
        var path = MakeFile("a.bin", 100_000);

        Assert.Equal(FileSendOutcome.Sent, (await pcs.Sender.SendAsync(path, null, CancellationToken.None)).Outcome);
        Assert.True(Until(() => InOrder(pcs.Said).LastOrDefault()?.State == ArrivingState.Done));

        var said = InOrder(pcs.Said);
        Assert.Single(said.Select(arriving => arriving.Transfer).Distinct());
        Assert.Equal(said.Count, said.Select(arriving => arriving.Sequence).Distinct().Count());
        Assert.Equal(("a.bin", false, 1, 100_000L, 0L, ArrivingState.Running), (said[0].Name, said[0].IsFolder, said[0].Files, said[0].Size, said[0].Bytes, said[0].State));
        Assert.True(said.Count >= 4, $"only {said.Count} messages for 7 chunks"); // it moved on as the bytes came
        Assert.Equal(said.Select(arriving => arriving.Bytes).Order(), said.Select(arriving => arriving.Bytes));
        Assert.Equal((100_000L, ArrivingState.Done), (said[^1].Bytes, said[^1].State));
        Assert.Single(said, arriving => arriving.State != ArrivingState.Running);
    }

    [Fact]
    public async Task How_far_is_said_at_most_five_times_a_second()
    {
        var pcs = Connect();
        var path = MakeFile("b.bin", 4_000_000); // 245 chunks
        var watch = System.Diagnostics.Stopwatch.StartNew();

        Assert.Equal(FileSendOutcome.Sent, (await pcs.Sender.SendAsync(path, null, CancellationToken.None)).Outcome);
        Assert.True(Until(() => InOrder(pcs.Said).LastOrDefault()?.State == ArrivingState.Done));
        var took = watch.Elapsed;
        var running = InOrder(pcs.Said).Count(arriving => arriving.State == ArrivingState.Running);
        Assert.InRange(running, 1, 2 + (int)(took.TotalMilliseconds / 200)); // its beginning, then one each fifth of a second
    }

    [Fact]
    public async Task A_folder_counts_its_files_as_they_are_kept()
    {
        FileTransfers.ReportEvery = TimeSpan.Zero;
        var pcs = Connect();
        MakeFile("Trip/a.bin", 20_000);
        MakeFile("Trip/b.bin", 20_000);
        MakeFile("Trip/day 2/c.bin", 20_000);

        var result = await pcs.Sender.SendFolderAsync(FolderSend.Walk(Path.Combine(_root, "out", "Trip")), null, CancellationToken.None);
        Assert.Equal(FileSendOutcome.Sent, result.Outcome);
        Assert.True(Until(() => InOrder(pcs.Said).LastOrDefault()?.State == ArrivingState.Done));

        var said = InOrder(pcs.Said);
        Assert.Equal(("Trip", true, 3, 60_000L), (said[0].Name, said[0].IsFolder, said[0].Files, said[0].Size));
        Assert.Equal(said.Select(arriving => arriving.FilesDone).Order(), said.Select(arriving => arriving.FilesDone));
        Assert.Contains(said, arriving => arriving.State == ArrivingState.Running && arriving.FilesDone == 1);
        Assert.Equal((3, 60_000L, ArrivingState.Done), (said[^1].FilesDone, said[^1].Bytes, said[^1].State));
    }

    [Fact]
    public async Task A_cancel_here_names_its_transfer_another_id_leaves_it_and_it_ends_cancelled()
    {
        var pcs = Connect();
        var path = MakeFile("big.bin", 300_000);
        pcs.LowLink.Buffered = FileMessages.HoldBackAbove + 1; // the sender holds back: it stays arriving
        var sending = pcs.Sender.SendAsync(path, null, CancellationToken.None);
        Assert.True(Until(() => pcs.Receiver.IsReceiving && InOrder(pcs.Said).Count > 0)); // it is said just after it counts as receiving
        var transfer = InOrder(pcs.Said)[0].Transfer;

        pcs.Receiver.CancelIncoming(new string('9', 32)); // one that ended meanwhile, or the next: left alone
        Assert.True(pcs.Receiver.IsReceiving);

        pcs.Receiver.CancelIncoming(transfer);
        Assert.False(pcs.Receiver.IsReceiving);
        Assert.Equal(FileSendOutcome.CancelledThere, (await sending).Outcome);
        var said = InOrder(pcs.Said);
        Assert.Equal((transfer, ArrivingState.Cancelled), (said[^1].Transfer, said[^1].State));
        Assert.Single(said, arriving => arriving.State != ArrivingState.Running);
    }

    [Fact]
    public async Task A_cancel_there_ends_it_cancelled_here()
    {
        var pcs = Connect();
        var path = MakeFile("big.bin", 300_000);
        pcs.LowLink.Buffered = FileMessages.HoldBackAbove + 1;
        using var cancel = new CancellationTokenSource();
        var sending = pcs.Sender.SendAsync(path, null, cancel.Token);
        Assert.True(Until(() => pcs.Receiver.IsReceiving));

        cancel.Cancel();
        Assert.Equal(FileSendOutcome.Cancelled, (await sending).Outcome);
        Assert.True(Until(() => InOrder(pcs.Said).LastOrDefault()?.State == ArrivingState.Cancelled));
    }

    [Fact]
    public void A_close_while_a_folder_arrives_ends_it_failed_once()
    {
        var pcs = Connect();
        MakeFile("Big/a.bin", 300_000);
        MakeFile("Big/b.bin", 300_000);
        pcs.LowLink.Buffered = FileMessages.HoldBackAbove + 1;
        _ = pcs.Sender.SendFolderAsync(FolderSend.Walk(Path.Combine(_root, "out", "Big")), null, CancellationToken.None);
        Assert.True(Until(() => pcs.Receiver.IsReceiving));

        pcs.LowLink.Close();

        Assert.True(Until(() => InOrder(pcs.Said).LastOrDefault()?.State == ArrivingState.Failed));
        Assert.Single(InOrder(pcs.Said), arriving => arriving.State != ArrivingState.Running);
        Assert.Empty(Directory.GetFileSystemEntries(pcs.Folder));
    }

    [Fact]
    public async Task A_file_refused_here_is_never_said()
    {
        var pcs = Connect(receives: false);
        var path = MakeFile("a.bin", 10);

        Assert.Equal(FileSendOutcome.Refused, (await pcs.Sender.SendAsync(path, null, CancellationToken.None)).Outcome);
        Assert.Empty(InOrder(pcs.Said));
    }
}

[CollectionDefinition(ArrivingTests.Name, DisableParallelization = true)]
public sealed class ReportEveryCollection;
