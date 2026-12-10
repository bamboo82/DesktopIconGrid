using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Tests;

/// <summary>
/// 0.20.0 plan 45 WP1: a folder over the channel on a memory link, with review 64's decisions. A tree whole with its
/// paths; a path that leaves it; 17 levels; over the count or the size; no room for the whole; a wrong hash; a cancel at
/// each side and a close mid-folder; a file for a folder not open; a PC before 0.20.0; the window of unanswered files;
/// the names Windows cannot keep; a free name for a file or folder in the way.
/// </summary>
public sealed class FolderTransfersTests : IDisposable
{
    private static readonly string Low = new('1', 32);
    private static readonly string High = new('e', 32);
    private static readonly string Session = new('5', 32);

    private readonly string _root = Directory.CreateTempSubdirectory("dig-folders-").FullName;
    private readonly List<MemoryPeerLink> _links = [];
    private readonly AppLog _log = new(capacity: 10_000);

    /// <summary>The transfers' lines at <paramref name="level"/> exactly (review 70 E3).</summary>
    private List<string> Lines(LogLevel level) =>
        _log.Snapshot().Where(entry => entry.Category == "Direct" && entry.Level == level).Select(entry => entry.Message).ToList();

    public void Dispose()
    {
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

    /// <summary>Two PCs on a memory link; the receiving one takes files into <c>in</c> unless <paramref name="withReceiver"/> is false.</summary>
    private Pcs Connect(string version = "0.20.0", bool withReceiver = true)
    {
        var (lowLink, highLink) = MemoryPeerLink.Pair();
        _links.Add(lowLink);
        var now = DateTimeOffset.UtcNow;
        var low = new DirectPeer(lowLink, Low, High, Session, now.AddMinutes(1), () => DateTimeOffset.UtcNow, "0.20.0");
        var high = new DirectPeer(highLink, High, Low, Session, now.AddMinutes(1), () => DateTimeOffset.UtcNow, version);
        var inbox = new FileTransfersTests.FakeInbox(Path.Combine(_root, "in"));
        var sender = new FileTransfers(low, null) { Log = _log, WhoIs = FileTransfersTests.Name };
        var receiver = withReceiver ? new FileTransfers(high, inbox) { Log = _log, WhoIs = FileTransfersTests.Name } : null;
        lowLink.Open();
        Assert.True(low.IsOnline && high.IsOnline);
        return new Pcs(lowLink, highLink, low, high, sender, receiver, inbox);
    }

    private sealed record Pcs(MemoryPeerLink LowLink, MemoryPeerLink HighLink, DirectPeer Low, DirectPeer High, FileTransfers Sender, FileTransfers? Receiver, FileTransfersTests.FakeInbox Inbox);

    /// <summary>A folder under the test's root with the files given (relative paths with <c>/</c>) and their sizes.</summary>
    private string MakeTree(string name, params (string Path, int Size)[] files)
    {
        var folder = Path.Combine(_root, "out", name);
        Directory.CreateDirectory(folder);
        foreach (var (path, size) in files)
        {
            var full = Path.Combine([folder, .. path.Split('/')]);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, RandomNumberGenerator.GetBytes(size));
        }

        return folder;
    }

    /// <summary>Every entry under the receive folder, relative, with <c>/</c>.</summary>
    private static List<string> Under(string folder) =>
        !Directory.Exists(folder) ? [] : [.. Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)
            .Select(entry => Path.GetRelativePath(folder, entry).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)];

    [Fact]
    public async Task A_tree_arrives_whole_with_its_paths_as_one_folder_and_one_notice()
    {
        var pcs = Connect();
        var tree = MakeTree("Photos", ("a.txt", 100), ("sub/b.bin", 50_000), ("sub/deeper/c.txt", 10), ("zz/d.bin", 40_000));
        Directory.CreateDirectory(Path.Combine(tree, "empty", "too")); // no files: not sent
        var walk = FolderSend.Walk(tree);
        Assert.Equal(["a.txt", "sub/b.bin", "sub/deeper/c.txt", "zz/d.bin"], walk.Files.Select(file => file.Path.Length == 0 ? file.Name : $"{file.Path}/{file.Name}"));
        var progress = new List<long>();

        var result = await pcs.Sender.SendFolderAsync(walk, new Progress(progress), CancellationToken.None);

        Assert.Equal(new FileSendResult(FileSendOutcome.Sent), result);
        var arrived = Path.Combine(pcs.Inbox.Folder, "Photos");
        Assert.Equal(["Photos", "Photos/a.txt", "Photos/sub", "Photos/sub/b.bin", "Photos/sub/deeper", "Photos/sub/deeper/c.txt", "Photos/zz", "Photos/zz/d.bin"], Under(pcs.Inbox.Folder));
        foreach (var file in walk.Files)
        {
            Assert.Equal(File.ReadAllBytes(file.FullPath), File.ReadAllBytes(Path.Combine([arrived, .. file.Path.Split('/', StringSplitOptions.RemoveEmptyEntries), file.Name])));
        }

        Assert.Equal([(arrived, 4, Low, true)], pcs.Inbox.Folders); // one notice for the folder
        Assert.Empty(pcs.Inbox.Delivered); // none for its files
        Assert.Equal(4, pcs.Inbox.Marked.Count);
        Assert.All(pcs.Inbox.Marked, path => Assert.EndsWith(FolderInbox.PartSuffix, path, StringComparison.Ordinal)); // marked before named
        Assert.Equal(walk.Size, progress[^1]);

        // The sender did not wait for a file's answer before the next (review 64 Q4); files carry no hash, done does.
        var sent = Texts(pcs.LowLink);
        Assert.Equal(["hello", "folder", "file", "done", "file", "done", "file", "done", "file", "done", "folder-done"], sent.Select(message => (string)message["type"]!));
        Assert.All(sent.Where(message => (string)message["type"]! == "file"), message => Assert.Null(message["sha256"]));
        Assert.All(sent.Where(message => (string)message["type"]! == "done"), message => Assert.Equal(64, ((string)message["sha256"]!).Length));
        Assert.Equal(["hello", "accept", "received", "received", "received", "received", "received"], Texts(pcs.HighLink).Select(message => (string)message["type"]!));

        // The same folder again does not go into the first.
        Assert.Equal(FileSendOutcome.Sent, (await pcs.Sender.SendFolderAsync(walk, null, CancellationToken.None)).Outcome);
        Assert.True(Directory.Exists(Path.Combine(pcs.Inbox.Folder, "Photos (2)", "sub", "deeper")));
        Assert.True(pcs.High.IsOnline);
    }

    [Fact]
    public async Task A_folder_with_no_files_arrives_as_an_empty_folder()
    {
        var pcs = Connect();
        var tree = MakeTree("Nothing yet");
        Directory.CreateDirectory(Path.Combine(tree, "inside"));

        Assert.Equal(FileSendOutcome.Sent, (await pcs.Sender.SendFolderAsync(FolderSend.Walk(tree), null, CancellationToken.None)).Outcome);

        Assert.Equal(["Nothing yet"], Under(pcs.Inbox.Folder));
        Assert.Equal(0, Assert.Single(pcs.Inbox.Folders).Files);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a/../..")]
    [InlineData("a//b")]
    [InlineData(".")]
    [InlineData("a\\..\\..")]
    [InlineData("/etc")]
    public void A_path_that_leaves_its_folder_closes_the_connection_and_leaves_nothing(string path)
    {
        var pcs = Connect();
        var folder = FileMessages.NewTransfer();
        pcs.Low.Send(FolderMessage(folder, "Trip", 1, 3));
        Assert.Equal("accept", (string)Texts(pcs.HighLink)[^1]["type"]!);
        Assert.Single(Directory.GetDirectories(pcs.Inbox.Folder)); // Trip.part

        pcs.Low.Send(FileOf(FileMessages.NewTransfer(), folder, path, "x.txt", 3));

        Assert.False(pcs.High.IsOnline);
        Assert.Empty(Under(pcs.Inbox.Folder));
        Assert.Empty(Directory.GetFiles(_root, "x.txt", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Seventeen_levels_are_not_sent_and_not_taken()
    {
        var pcs = Connect();
        var sixteen = string.Join('/', Enumerable.Range(1, 16).Select(level => $"l{level}"));
        var tree = MakeTree("Deep", ($"{sixteen}/ok.txt", 5));
        Assert.Null(FolderSend.Walk(tree).Over); // sixteen folders down is the most

        MakeTree("Deep", ($"{sixteen}/l17/far.txt", 5));
        var walk = FolderSend.Walk(tree);
        Assert.Equal(FolderLimit.Levels, walk.Over);
        Assert.Equal(new FileSendResult(FileSendOutcome.OverLimit, Limit: FolderLimit.Levels), await pcs.Sender.SendFolderAsync(walk, null, CancellationToken.None));
        Assert.Single(pcs.LowLink.SentNow()); // the hello only

        // A sender that sends one all the same: the connection closes.
        var folder = FileMessages.NewTransfer();
        pcs.Low.Send(FolderMessage(folder, "Deep", 1, 5));
        pcs.Low.Send(FileOf(FileMessages.NewTransfer(), folder, $"{sixteen}/l17", "far.txt", 5));
        Assert.False(pcs.High.IsOnline);
        Assert.Empty(Under(pcs.Inbox.Folder));
    }

    [Fact]
    public async Task Over_the_file_count_or_the_size_nothing_is_sent_and_the_receiver_refuses_the_same()
    {
        var tree = MakeTree("Many", ("a", 10), ("b", 10), ("c", 10), ("d", 20));
        Assert.Equal(FolderLimit.Files, FolderSend.Walk(tree, maxFiles: 3, maxLevels: 16, maxFileSize: 100, maxSize: 1000).Over);
        Assert.Equal(FolderLimit.FileSize, FolderSend.Walk(tree, maxFiles: 10, maxLevels: 16, maxFileSize: 15, maxSize: 1000).Over);
        Assert.Equal(FolderLimit.Size, FolderSend.Walk(tree, maxFiles: 10, maxLevels: 16, maxFileSize: 100, maxSize: 45).Over);
        Assert.Null(FolderSend.Walk(tree, maxFiles: 4, maxLevels: 16, maxFileSize: 20, maxSize: 50).Over); // each limit is the most, not over it

        var pcs = Connect();
        var tooMany = FileMessages.NewTransfer();
        pcs.Low.Send(FolderMessage(tooMany, "Many", FolderSend.MaxFiles + 1, 10));
        Assert.Equal(("refuse", FileMessages.TooLarge), Last(pcs.HighLink));
        pcs.Low.Send(FolderMessage(FileMessages.NewTransfer(), "Big", 3, FolderSend.MaxSize + 1));
        Assert.Equal(("refuse", FileMessages.TooLarge), Last(pcs.HighLink));
        Assert.Empty(Under(pcs.Inbox.Folder));

        // A sender that says fewer than it sends: the connection closes.
        var folder = FileMessages.NewTransfer();
        pcs.Low.Send(FolderMessage(folder, "Few", 1, 6));
        SendFile(pcs, folder, string.Empty, "a.txt", [1, 2, 3]);
        Assert.True(pcs.High.IsOnline);
        pcs.Low.Send(FileOf(FileMessages.NewTransfer(), folder, string.Empty, "b.txt", 3));
        Assert.False(pcs.High.IsOnline);
        Assert.Empty(Under(pcs.Inbox.Folder));
        await Task.CompletedTask;
    }

    [Fact]
    public void More_bytes_than_the_folder_said_close_the_connection()
    {
        var pcs = Connect();
        var folder = FileMessages.NewTransfer();
        pcs.Low.Send(FolderMessage(folder, "Small", 2, 4));
        SendFile(pcs, folder, string.Empty, "a.txt", [1, 2, 3]);
        pcs.Low.Send(FileOf(FileMessages.NewTransfer(), folder, string.Empty, "b.txt", 3)); // 6 of the 4 said
        Assert.False(pcs.High.IsOnline);
        Assert.Empty(Under(pcs.Inbox.Folder));
    }

    [Fact]
    public async Task Without_room_for_the_whole_it_is_refused_before_anything_is_made()
    {
        var pcs = Connect();
        var tree = MakeTree("Room", ("a.bin", 1000), ("b.bin", 1000));
        pcs.Inbox.Free = FolderInbox.FreeSpaceFloor + 1500; // each file has room, the two together do not

        var result = await pcs.Sender.SendFolderAsync(FolderSend.Walk(tree), null, CancellationToken.None);

        Assert.Equal(new FileSendResult(FileSendOutcome.Refused, FileMessages.NoRoom, FromThere: true), result);
        Assert.Empty(Under(pcs.Inbox.Folder));
        Assert.Equal(["hello", "folder"], Texts(pcs.LowLink).Select(message => (string)message["type"]!)); // no file went
    }

    [Fact]
    public void A_wrong_hash_removes_the_whole_folder_and_what_of_it_follows_is_dropped()
    {
        var pcs = Connect();
        var folder = FileMessages.NewTransfer();
        pcs.Low.Send(FolderMessage(folder, "Album", 3, 9));
        SendFile(pcs, folder, "one", "a.txt", [1, 2, 3]);
        Assert.Equal("received", (string)Texts(pcs.HighLink)[^1]["type"]!);
        Assert.Contains("Album.part/one/a.txt", Under(pcs.Inbox.Folder));

        var second = FileMessages.NewTransfer();
        pcs.Low.Send(FileOf(second, folder, string.Empty, "b.txt", 3));
        pcs.Low.Send([4, 5, 6], 0, 3);
        pcs.Low.Send(Done(second, new string('0', 64)));

        Assert.Equal(("failed", FileMessages.Hash), Last(pcs.HighLink));
        Assert.Equal(folder, (string)Texts(pcs.HighLink)[^1]["transfer"]!); // the folder's failure, all of it
        Assert.Empty(Under(pcs.Inbox.Folder));

        // What the sender sent before it saw the failure is dropped, and the next transfer goes.
        SendFile(pcs, folder, string.Empty, "c.txt", [7, 8, 9]);
        pcs.Low.Send(Message("folder-done", folder));
        Assert.True(pcs.High.IsOnline);
        Assert.Empty(Under(pcs.Inbox.Folder));
        Assert.Empty(pcs.Inbox.Folders);
        var next = FileMessages.NewTransfer();
        pcs.Low.Send(FolderMessage(next, "Next", 0, 0));
        pcs.Low.Send(Message("folder-done", next));
        Assert.Equal(["Next"], Under(pcs.Inbox.Folder));
    }

    [Fact]
    public async Task A_wrong_hash_through_the_sender_ends_the_folder_there_too()
    {
        var pcs = Connect(withReceiver: false);
        var tree = MakeTree("Album", ("a.txt", 3), ("b.txt", 3));
        var sending = pcs.Sender.SendFolderAsync(FolderSend.Walk(tree), null, CancellationToken.None);
        var folder = Until(() => TextsOf(pcs.LowLink, "folder").FirstOrDefault());
        pcs.High.Send(Message("accept", (string)folder!["transfer"]!));
        var file = Until(() => TextsOf(pcs.LowLink, "done").FirstOrDefault());
        pcs.High.Send(Reason("failed", (string)folder["transfer"]!, FileMessages.Hash));

        var result = await sending.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(new FileSendResult(FileSendOutcome.Failed, FileMessages.Hash, FromThere: true), result);
        Assert.NotNull(file);
    }

    [Fact]
    public async Task A_cancel_here_mid_folder_stops_it_there_leaves_nothing_and_the_next_goes()
    {
        var pcs = Connect();
        var tree = MakeTree("Big", ("a.bin", 300_000), ("b.bin", 300_000));
        pcs.LowLink.Buffered = FileMessages.HoldBackAbove + 1; // the channel is full: the sender holds back
        using var cancel = new CancellationTokenSource();
        var sending = pcs.Sender.SendFolderAsync(FolderSend.Walk(tree), null, cancel.Token);
        Assert.True(Until(() => pcs.Receiver!.IsReceiving));
        Assert.Single(Directory.GetDirectories(pcs.Inbox.Folder));

        cancel.Cancel();

        Assert.Equal(FileSendOutcome.Cancelled, (await sending).Outcome);
        Assert.False(pcs.Receiver!.IsReceiving);
        Assert.Empty(Under(pcs.Inbox.Folder));
        pcs.LowLink.Buffered = 0;
        Assert.Equal(FileSendOutcome.Sent, (await pcs.Sender.SendFolderAsync(FolderSend.Walk(MakeTree("Small", ("c.txt", 10))), null, CancellationToken.None)).Outcome);
        Assert.Equal(["Small", "Small/c.txt"], Under(pcs.Inbox.Folder));
    }

    [Fact]
    public async Task A_cancel_there_mid_folder_stops_it_here_and_leaves_nothing()
    {
        var pcs = Connect();
        var tree = MakeTree("Big", ("a.bin", 300_000), ("b.bin", 300_000));
        pcs.LowLink.Buffered = FileMessages.HoldBackAbove + 1;
        var sending = pcs.Sender.SendFolderAsync(FolderSend.Walk(tree), null, CancellationToken.None);
        Assert.True(Until(() => pcs.Receiver!.IsReceiving));

        pcs.Receiver!.CancelIncoming();

        Assert.Equal(FileSendOutcome.CancelledThere, (await sending).Outcome);
        Assert.Empty(Under(pcs.Inbox.Folder));
        pcs.LowLink.Buffered = 0;
        Assert.Equal(FileSendOutcome.Sent, (await pcs.Sender.SendAsync(MakeTree("Then", ("c.txt", 10)) + "/c.txt", null, CancellationToken.None)).Outcome);
        Assert.True(pcs.High.IsOnline);
    }

    [Fact]
    public async Task Receiving_off_refuses_a_folder_and_tells_the_inbox_it_was_a_folder()
    {
        var pcs = Connect();
        pcs.Inbox.Receives = false;

        var result = await pcs.Sender.SendFolderAsync(FolderSend.Walk(MakeTree("Album", ("a.txt", 3))), null, CancellationToken.None);

        Assert.Equal(new FileSendResult(FileSendOutcome.Refused, FileMessages.Off, FromThere: true), result);
        Assert.Equal([(Low, true)], pcs.Inbox.Refusals); // plan 51 WP1
        Assert.Empty(Under(pcs.Inbox.Folder));
        Assert.True(pcs.High.IsOnline);
    }

    [Fact]
    public async Task A_close_mid_folder_leaves_nothing()
    {
        var pcs = Connect();
        var tree = MakeTree("Big", ("a.bin", 300_000), ("b.bin", 300_000));
        pcs.LowLink.Buffered = FileMessages.HoldBackAbove + 1;
        var sending = pcs.Sender.SendFolderAsync(FolderSend.Walk(tree), null, CancellationToken.None);
        Assert.True(Until(() => pcs.Receiver!.IsReceiving));

        pcs.HighLink.Close();

        Assert.Equal(FileSendOutcome.Closed, (await sending).Outcome);
        Assert.False(pcs.Receiver!.IsReceiving);
        Assert.Empty(Under(pcs.Inbox.Folder));
    }

    /// <summary>
    /// Review 68 C1: the folder is given up (a cancel here, or the connection closing) while one of its files is being
    /// delivered, with the file held open the way Windows' own mark holds it. The folder's directory cannot be removed
    /// whole then, and the file is moved into it after; once the delivery ends nothing of <c>Album.part</c> may stay.
    /// On Windows (CI) this fails without the fix; elsewhere an open file can be deleted, so it passes either way.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_folder_given_up_while_its_file_is_delivered_leaves_nothing(bool close)
    {
        var pcs = Connect();
        using var marking = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        pcs.Inbox.WhileMarking = path =>
        {
            using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            marking.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };
        var folder = FileMessages.NewTransfer();
        pcs.Low.Send(FolderMessage(folder, "Album", 2, 6));
        var delivering = Task.Run(() => SendFile(pcs, folder, "one", "a.txt", [1, 2, 3])); // the mark runs on this thread
        Assert.True(marking.Wait(TimeSpan.FromSeconds(10)));

        if (close)
        {
            pcs.HighLink.Close();
        }
        else
        {
            pcs.Receiver!.CancelIncoming();
        }

        release.Set();
        await delivering.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Empty(Under(pcs.Inbox.Folder));
        Assert.Empty(pcs.Inbox.Folders);
        Assert.False(pcs.Receiver!.IsReceiving);
    }

    [Fact]
    public void A_file_for_a_folder_not_open_or_a_second_folder_closes_the_connection()
    {
        var pcs = Connect();
        pcs.Low.Send(FileOf(FileMessages.NewTransfer(), FileMessages.NewTransfer(), string.Empty, "a.txt", 3));
        Assert.False(pcs.High.IsOnline);

        pcs = Connect();
        pcs.Low.Send(FolderMessage(FileMessages.NewTransfer(), "First", 1, 3));
        pcs.Low.Send(FolderMessage(FileMessages.NewTransfer(), "Second", 1, 3));
        Assert.False(pcs.High.IsOnline);
        Assert.Empty(Under(pcs.Inbox.Folder));

        pcs = Connect();
        var folder = FileMessages.NewTransfer();
        pcs.Low.Send(FolderMessage(folder, "Open", 2, 6));
        pcs.Low.Send(FileMessage(FileMessages.NewTransfer(), "lone.txt", 3, new string('0', 64))); // a lone file while a folder is open
        Assert.False(pcs.High.IsOnline);
        Assert.Empty(Under(pcs.Inbox.Folder));
    }

    [Fact]
    public void A_folder_done_before_all_its_files_arrived_fails_and_leaves_nothing()
    {
        var pcs = Connect();
        var folder = FileMessages.NewTransfer();
        pcs.Low.Send(FolderMessage(folder, "Half", 2, 6));
        SendFile(pcs, folder, string.Empty, "a.txt", [1, 2, 3]);
        pcs.Low.Send(Message("folder-done", folder));
        Assert.Equal(("failed", FileMessages.Size), Last(pcs.HighLink));
        Assert.Empty(Under(pcs.Inbox.Folder));
        Assert.Empty(pcs.Inbox.Folders);
        Assert.True(pcs.High.IsOnline);
    }

    [Fact]
    public async Task A_PC_before_0_20_0_gets_no_folder_and_nothing_is_sent()
    {
        var pcs = Connect(version: "0.19.0");
        Assert.False(pcs.Sender.TakesFolders);

        var result = await pcs.Sender.SendFolderAsync(FolderSend.Walk(MakeTree("Old", ("a.txt", 3))), null, CancellationToken.None);

        Assert.Equal(FileSendOutcome.TooOld, result.Outcome);
        Assert.Single(pcs.LowLink.SentNow()); // the hello only
    }

    [Theory]
    [InlineData("0.20.0", true)]
    [InlineData("0.20.1", true)]
    [InlineData("0.21", true)]
    [InlineData("1.0.0", true)]
    [InlineData("0.20.0-beta+abc", true)]
    [InlineData("0.19.9", false)]
    [InlineData("0.9.0", false)]
    [InlineData("?", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_a_hello_of_0_20_0_or_later_takes_a_folder(string? version, bool takes) =>
        Assert.Equal(takes, FolderSend.TakesFolders(version));

    [Fact]
    public async Task At_most_64_files_or_8_MB_go_unanswered()
    {
        var pcs = Connect(withReceiver: false);
        var tree = MakeTree("Many", [.. Enumerable.Range(0, 70).Select(n => ($"f{n:D2}.txt", 1))]);
        var sending = pcs.Sender.SendFolderAsync(FolderSend.Walk(tree), null, CancellationToken.None);
        var folder = (string)Until(() => TextsOf(pcs.LowLink, "folder").FirstOrDefault())!["transfer"]!;
        pcs.High.Send(Message("accept", folder));

        Assert.True(Until(() => TextsOf(pcs.LowLink, "done").Count == 64));
        Thread.Sleep(100);
        Assert.Equal(64, TextsOf(pcs.LowLink, "file").Count); // the 65th waits

        var files = TextsOf(pcs.LowLink, "file");
        pcs.High.Send(Message("received", (string)files[0]["transfer"]!));
        Assert.True(Until(() => TextsOf(pcs.LowLink, "file").Count == 65));
        Thread.Sleep(100);
        Assert.Equal(65, TextsOf(pcs.LowLink, "file").Count);

        for (var answered = 1; answered < 70; answered++)
        {
            var index = answered;
            Assert.True(Until(() => TextsOf(pcs.LowLink, "file").Count > index));
            pcs.High.Send(Message("received", (string)TextsOf(pcs.LowLink, "file")[index]["transfer"]!));
        }

        Assert.True(Until(() => TextsOf(pcs.LowLink, "folder-done").Count == 1));
        pcs.High.Send(Message("received", folder));
        Assert.Equal(FileSendOutcome.Sent, (await sending.WaitAsync(TimeSpan.FromSeconds(10))).Outcome);

        // Bytes: three files of 3 MB leave 9 MB unanswered, and the fourth waits.
        pcs = Connect(withReceiver: false);
        tree = MakeTree("Large", ("a.bin", 3 << 20), ("b.bin", 3 << 20), ("c.bin", 3 << 20), ("d.bin", 10));
        sending = pcs.Sender.SendFolderAsync(FolderSend.Walk(tree), null, CancellationToken.None);
        folder = (string)Until(() => TextsOf(pcs.LowLink, "folder").FirstOrDefault())!["transfer"]!;
        pcs.High.Send(Message("accept", folder));
        Assert.True(Until(() => TextsOf(pcs.LowLink, "done").Count == 3));
        Thread.Sleep(100);
        Assert.Equal(3, TextsOf(pcs.LowLink, "file").Count);
        pcs.High.Send(Message("received", (string)TextsOf(pcs.LowLink, "file")[0]["transfer"]!));
        Assert.True(Until(() => TextsOf(pcs.LowLink, "file").Count == 4));
        pcs.High.Send(Message("cancel", folder));
        Assert.Equal(FileSendOutcome.CancelledThere, (await sending.WaitAsync(TimeSpan.FromSeconds(10))).Outcome);
    }

    [Fact]
    public void A_name_Windows_cannot_keep_or_one_received_before_ends_the_folder()
    {
        // Review 64 Q3: device names in any part, with or without an extension; a trailing dot or space; a colon; a twin
        // differing only in case; a file where a folder is and a folder where a file is.
        foreach (var (path, name) in new[]
        {
            (string.Empty, "CON"), (string.Empty, "nul.txt"), ("COM1", "a.txt"), ("ok/lpt9.log", "a.txt"), (string.Empty, "a."),
            (string.Empty, "a "), ("dir.", "a.txt"), (string.Empty, "a:stream"), ("x:y", "a.txt"),
        })
        {
            var receive = NewReceive(files: 5, size: 100);
            Assert.Equal(FolderRefusal.Bad, receive.Admit(path, name, 1).Refusal);
            Assert.Equal(0, receive.Admitted);
            receive.Remove();
        }

        var folder = NewReceive(files: 10, size: 100);
        Assert.Equal(FolderRefusal.None, folder.Admit(string.Empty, "Read.me", 1).Refusal);
        Assert.Equal(FolderRefusal.Bad, folder.Admit(string.Empty, "READ.ME", 1).Refusal);
        Assert.Equal(FolderRefusal.None, folder.Admit("x", "y", 1).Refusal);
        Assert.Equal(FolderRefusal.Bad, folder.Admit(string.Empty, "X", 1).Refusal); // a file where a folder is
        Assert.Equal(FolderRefusal.Bad, folder.Admit("read.me", "z", 1).Refusal); // a folder where a file is
        Assert.Equal(FolderRefusal.None, folder.Admit(string.Empty, "Notes.part", 1).Refusal);
        Assert.Equal(FolderRefusal.Bad, folder.Admit(string.Empty, "notes", 1).Refusal); // its .part would be on the one before
        var (refusal, arriving, final) = folder.Admit("a?b", "desktop.ini", 1);
        Assert.Equal(FolderRefusal.None, refusal);
        Assert.Equal(Path.Combine(folder.Part, "a_b", "desktop.ini" + FolderInbox.InertSuffix), final); // made plain, as a lone file
        Assert.Equal(final + FolderInbox.PartSuffix, arriving);
        Assert.Equal(4, folder.Admitted);
        Assert.Equal(FolderRefusal.Leaves, folder.Admit(string.Join('/', Enumerable.Repeat("d", 17)), "a", 1).Refusal);
        Assert.Equal(FolderRefusal.Leaves, folder.Admit("a/./b", "c", 1).Refusal);
        Assert.Equal(FolderRefusal.Leaves, folder.Admit(string.Empty, new string('n', 256), 1).Refusal);
        Assert.Equal(FolderRefusal.TooMuch, folder.Admit(string.Empty, "huge", 98).Refusal);
        folder.Remove();
        Assert.False(Directory.Exists(folder.Part));
    }

    [Fact]
    public void A_device_name_in_a_folder_ends_the_folder_over_the_channel()
    {
        var pcs = Connect();
        var folder = FileMessages.NewTransfer();
        pcs.Low.Send(FolderMessage(folder, "Odd", 1, 3));
        pcs.Low.Send(FileOf(FileMessages.NewTransfer(), folder, "aux", "a.txt", 3));
        Assert.Equal(("failed", FileMessages.Bad), Last(pcs.HighLink));
        Assert.True(pcs.High.IsOnline);
        Assert.Empty(Under(pcs.Inbox.Folder));
    }

    [Fact]
    public async Task A_file_or_folder_in_the_way_of_either_kind_gives_the_next_free_name()
    {
        // Review 64 Q2: a folder's number goes after its whole name; a file named like a folder there is numbered too.
        var target = Directory.CreateDirectory(Path.Combine(_root, "target")).FullName;
        Directory.CreateDirectory(Path.Combine(target, "v1.2"));
        Assert.Equal(Path.Combine(target, "v1.2 (2)"), FolderInbox.Unique(target, "v1.2", isFolder: true));
        Directory.CreateDirectory(Path.Combine(target, "report.pdf"));
        Assert.Equal(Path.Combine(target, "report (2).pdf"), FolderInbox.Unique(target, "report.pdf"));
        File.WriteAllText(Path.Combine(target, "Notes"), "a file");
        Directory.CreateDirectory(Path.Combine(target, "Notes (2).part"));
        Assert.Equal(Path.Combine(target, "Notes (3)"), FolderInbox.Unique(target, "Notes", isFolder: true));
        Assert.Equal(Path.Combine(target, "Notes"), FolderInbox.Unique(target, "Notes", isFolder: true, own: Path.Combine(target, "Notes")));

        // Over the channel: a file named like a folder already there arrives as "name (2)", no longer failing at its move.
        var pcs = Connect();
        Directory.CreateDirectory(Path.Combine(pcs.Inbox.Folder, "data.csv"));
        var file = Path.Combine(MakeTree("Lone", ("data.csv", 20)), "data.csv");
        Assert.Equal(FileSendOutcome.Sent, (await pcs.Sender.SendAsync(file, null, CancellationToken.None)).Outcome);
        Assert.True(File.Exists(Path.Combine(pcs.Inbox.Folder, "data (2).csv")));
    }

    [Fact]
    public async Task A_folder_of_three_files_has_a_start_line_a_line_for_each_file_and_an_end_line_on_both_sides()
    {
        // Review 70 E3: up to 50 files, each file's line is Info.
        var tree = MakeTree("Three", ("a.txt", 10), ("sub/b.txt", 20), ("sub/deep/c.txt", 30));
        var pcs = Connect();
        Assert.Equal(FileSendOutcome.Sent, (await pcs.Sender.SendFolderAsync(FolderSend.Walk(tree), null, CancellationToken.None)).Outcome);

        const string ToLaptop = "Laptop (eeeeeeee)";
        const string FromStudy = "Study (11111111)";
        var info = Lines(LogLevel.Info);
        var sent = info.Where(line => line.StartsWith(ToLaptop, StringComparison.Ordinal)).ToList();
        Assert.Equal($"{ToLaptop}: sending the folder \"Three\" (\"{tree}\"): 3 files, 60 bytes", sent[0]); // its full path here
        Assert.Equal(
            [
                $"{ToLaptop}: the folder \"Three\": file 1 of 3 received there: \"a.txt\" (10 bytes)",
                $"{ToLaptop}: the folder \"Three\": file 2 of 3 received there: \"sub/b.txt\" (20 bytes)",
                $"{ToLaptop}: the folder \"Three\": file 3 of 3 received there: \"sub/deep/c.txt\" (30 bytes)",
            ],
            sent[1..4]);
        Assert.Matches(@"^Laptop \(eeeeeeee\): the folder ""Three"": sent: 3 of 3 files, 60 bytes in \d+\.\d s, \d+(\.\d)? (B|KB|MB|GB)/s$", sent[4]);
        Assert.Equal(5, sent.Count);

        var received = info.Where(line => line.Contains(FromStudy, StringComparison.Ordinal)).ToList();
        Assert.Equal(
            [
                $"The folder \"Three\" (3 files, 60 bytes) from {FromStudy} is arriving",
                $"{FromStudy}: the folder \"Three\" arriving: file 1 of 3 kept: \"a.txt\" (10 bytes)",
                $"{FromStudy}: the folder \"Three\" arriving: file 2 of 3 kept: \"sub/b.txt\" (20 bytes)",
                $"{FromStudy}: the folder \"Three\" arriving: file 3 of 3 kept: \"sub/deep/c.txt\" (30 bytes)",
                $"Received the folder \"Three\" (3 files, 60 bytes) from {FromStudy} directly",
            ],
            received);
        Assert.Empty(Lines(LogLevel.Debug));
    }

    [Fact]
    public async Task A_folder_of_120_files_has_its_files_lines_at_debug_and_an_info_line_at_100()
    {
        // Review 70 E3: past 50 files each file's line is Debug, and an Info line comes every 100 files.
        var files = Enumerable.Range(0, 120).Select(i => (i < 40 ? $"f{i:D3}.txt" : i < 80 ? $"one/f{i:D3}.txt" : $"one/two/f{i:D3}.txt", 1)).ToArray();
        var tree = MakeTree("Many", files);
        var pcs = Connect();
        var walk = FolderSend.Walk(tree);
        Assert.Equal(FileSendOutcome.Sent, (await pcs.Sender.SendFolderAsync(walk, null, CancellationToken.None)).Outcome);

        var debug = Lines(LogLevel.Debug);
        var sentFiles = debug.Where(line => line.StartsWith("Laptop (eeeeeeee): the folder \"Many\": file ", StringComparison.Ordinal)).ToList();
        var keptFiles = debug.Where(line => line.StartsWith("Study (11111111): the folder \"Many\" arriving: file ", StringComparison.Ordinal)).ToList();
        Assert.Equal(120, sentFiles.Count);
        Assert.Equal(120, keptFiles.Count);
        Assert.Equal("Laptop (eeeeeeee): the folder \"Many\": file 120 of 120 received there: \"one/two/f119.txt\" (1 byte)", sentFiles[^1]);
        Assert.Equal("Study (11111111): the folder \"Many\" arriving: file 41 of 120 kept: \"one/f040.txt\" (1 byte)", keptFiles[40]);

        var info = Lines(LogLevel.Info);
        Assert.DoesNotContain(info, line => line.Contains(" received there: ", StringComparison.Ordinal) || line.Contains(" kept: ", StringComparison.Ordinal));
        Assert.Equal(["Laptop (eeeeeeee): the folder \"Many\": 100 of 120 files"], info.Where(line => line.EndsWith(" of 120 files", StringComparison.Ordinal) && line.StartsWith("Laptop", StringComparison.Ordinal)));
        Assert.Equal(["Study (11111111): the folder \"Many\" arriving: 100 of 120 files"], info.Where(line => line.EndsWith(" of 120 files", StringComparison.Ordinal) && line.StartsWith("Study", StringComparison.Ordinal)));
        Assert.Contains($"Laptop (eeeeeeee): sending the folder \"Many\" (\"{tree}\"): 120 files, 120 bytes", info);
        Assert.Contains(info, line => line.StartsWith("Laptop (eeeeeeee): the folder \"Many\": sent: 120 of 120 files, 120 bytes in ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_folder_cancelled_here_ends_with_its_line_and_the_files_answered()
    {
        var tree = MakeTree("Stopped", ("a.bin", 200_000), ("b.bin", 200_000));
        var pcs = Connect();
        pcs.LowLink.Buffered = FileMessages.HoldBackAbove + 1; // the channel is full: the sender holds back
        using var cancel = new CancellationTokenSource();
        var sending = pcs.Sender.SendFolderAsync(FolderSend.Walk(tree), null, cancel.Token);
        Assert.True(Until(() => pcs.Receiver!.IsReceiving));
        cancel.Cancel();
        Assert.Equal(FileSendOutcome.Cancelled, (await sending).Outcome);

        var info = Lines(LogLevel.Info);
        Assert.Contains(info, line => line.StartsWith("Laptop (eeeeeeee): the folder \"Stopped\": cancelled here: 0 of 2 files, 0 bytes in ", StringComparison.Ordinal));
        Assert.Contains("Study (11111111): the folder \"Stopped\" arriving was cancelled there", info);
    }

    [Fact]
    public void A_link_inside_the_folder_is_neither_followed_nor_sent()
    {
        var tree = MakeTree("Linked", ("real.txt", 5));
        var outside = MakeTree("Outside", ("secret.txt", 5));
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(tree, "to-outside"), outside);
            File.CreateSymbolicLink(Path.Combine(tree, "to-secret.txt"), Path.Combine(outside, "secret.txt"));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return; // Windows without the right to make links: the walk's rule is checked where links can be made (Linux)
        }

        var walk = FolderSend.Walk(tree);

        Assert.Equal(["real.txt"], walk.Files.Select(file => file.Name));
        Assert.Equal(2, walk.Skipped);
    }

    [Fact]
    public async Task A_folder_whose_every_entry_is_a_reparse_point_without_a_link_target_is_sent_whole()
    {
        // OneDrive marks every file and folder it keeps as a reparse point, none with a link target (review 70 E1);
        // Linux cannot make one, so the walk is given that look of every entry.
        static bool AsOneDriveShowsIt(FileSystemInfo entry) => FileLinks.IsLink(entry.Attributes | FileAttributes.ReparsePoint, entry.LinkTarget);
        var tree = MakeTree("Cloud", ("a.txt", 30), ("Sub/b.bin", 400), ("Sub/Deeper/c.txt", 50));
        var outside = MakeTree("Elsewhere", ("secret.txt", 5));
        var linked = true;
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(tree, "Sub", "to-elsewhere"), outside);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            linked = false; // Windows without the right to make links: the files are still walked
        }

        var walk = FolderSend.Walk(tree, FolderSend.MaxFiles, FolderSend.MaxLevels, FolderInbox.MaxFileSize, FolderSend.MaxSize, AsOneDriveShowsIt);

        Assert.Null(walk.Over);
        Assert.Equal(["Sub/Deeper/c.txt", "Sub/b.bin", "a.txt"], walk.Files.Select(file => file.Path.Length == 0 ? file.Name : $"{file.Path}/{file.Name}").Order(StringComparer.Ordinal));
        Assert.Equal(linked ? 1 : 0, walk.Skipped); // a real link is left out still

        var pcs = Connect();
        Assert.Equal(FileSendOutcome.Sent, (await pcs.Sender.SendFolderAsync(walk, null, CancellationToken.None)).Outcome);
        Assert.Equal(400, new FileInfo(Path.Combine(pcs.Inbox.Folder, "Cloud", "Sub", "b.bin")).Length);
        Assert.False(Directory.Exists(Path.Combine(pcs.Inbox.Folder, "Cloud", "Sub", "to-elsewhere")));
    }

    private FolderReceive NewReceive(int files, long size) =>
        new(FileMessages.NewTransfer(), Path.Combine(_root, "admit"), "Admit", files, size, null);

    /// <summary>A whole file of a folder, sent by hand with its right hash.</summary>
    private static void SendFile(Pcs pcs, string folder, string path, string name, byte[] bytes)
    {
        var id = FileMessages.NewTransfer();
        pcs.Low.Send(FileOf(id, folder, path, name, bytes.Length));
        pcs.Low.Send(bytes, 0, bytes.Length);
        pcs.Low.Send(Done(id, Convert.ToHexStringLower(SHA256.HashData(bytes))));
    }

    private static string FolderMessage(string transfer, string name, long files, long size) =>
        new JsonObject { ["type"] = "folder", ["transfer"] = transfer, ["name"] = name, ["files"] = files, ["size"] = size }.ToJsonString();

    private static string FileOf(string transfer, string folder, string path, string name, long size) =>
        new JsonObject { ["type"] = "file", ["transfer"] = transfer, ["folder"] = folder, ["path"] = path, ["name"] = name, ["size"] = size }.ToJsonString();

    private static string FileMessage(string transfer, string name, long size, string sha) =>
        new JsonObject { ["type"] = "file", ["transfer"] = transfer, ["name"] = name, ["size"] = size, ["sha256"] = sha }.ToJsonString();

    private static string Done(string transfer, string sha) => new JsonObject { ["type"] = "done", ["transfer"] = transfer, ["sha256"] = sha }.ToJsonString();

    private static string Message(string type, string transfer) => new JsonObject { ["type"] = type, ["transfer"] = transfer }.ToJsonString();

    private static string Reason(string type, string transfer, string reason) =>
        new JsonObject { ["type"] = type, ["transfer"] = transfer, ["reason"] = reason }.ToJsonString();

    private static List<JsonNode> Texts(MemoryPeerLink link) =>
        [.. link.SentNow().Where(message => message.Text is not null).Select(message => JsonNode.Parse(message.Text!)!)];

    private static List<JsonNode> TextsOf(MemoryPeerLink link, string type) => [.. Texts(link).Where(message => (string?)message["type"] == type)];

    private static (string Type, string? Reason) Last(MemoryPeerLink link)
    {
        var last = Texts(link)[^1];
        return ((string)last["type"]!, (string?)last["reason"]);
    }

    private static bool Until(Func<bool> condition)
    {
        for (var i = 0; i < 500; i++)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(10);
        }

        return condition();
    }

    private static T? Until<T>(Func<T?> value)
        where T : class
    {
        for (var i = 0; i < 500; i++)
        {
            if (value() is { } found)
            {
                return found;
            }

            Thread.Sleep(10);
        }

        return value();
    }

    /// <summary>Progress reported where it happens.</summary>
    private sealed class Progress(List<long> into) : IProgress<long>
    {
        public void Report(long value)
        {
            lock (into)
            {
                into.Add(value);
            }
        }
    }
}
