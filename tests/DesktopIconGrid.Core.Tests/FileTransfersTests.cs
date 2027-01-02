using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Tests;

/// <summary>
/// 0.19.0 plan 44 WP4: files over the channel on a memory link. The whole file, a wrong hash, too large, receiving off, no
/// room, a name with a path, more bytes than said, a cancel at each side, a close mid-file, and two files in order.
/// </summary>
public sealed class FileTransfersTests : IDisposable
{
    private static readonly string Low = new('1', 32);
    private static readonly string High = new('e', 32);
    private static readonly string Session = new('5', 32);

    private readonly string _root = Directory.CreateTempSubdirectory("dig-files-").FullName;
    private readonly MemoryPeerLink _lowLink;
    private readonly MemoryPeerLink _highLink;
    private readonly DirectPeer _low;
    private readonly DirectPeer _high;
    private readonly FakeInbox _inbox;
    private readonly FileTransfers _sender;
    private readonly FileTransfers _receiver;
    private readonly AppLog _log = new(capacity: 10_000);

    /// <summary>The sender's lines name the receiving PC (High, "Laptop"), the receiver's the sending one (Low, "Study").</summary>
    private const string ToLaptop = "Laptop (eeeeeeee)";
    private const string FromStudy = "Study (11111111)";

    public FileTransfersTests()
    {
        (_lowLink, _highLink) = MemoryPeerLink.Pair();
        var now = DateTimeOffset.UtcNow;
        _low = new DirectPeer(_lowLink, Low, High, Session, now.AddMinutes(1), () => DateTimeOffset.UtcNow, "0.19.0");
        _high = new DirectPeer(_highLink, High, Low, Session, now.AddMinutes(1), () => DateTimeOffset.UtcNow, "0.19.0");
        _inbox = new FakeInbox(Path.Combine(_root, "in"));
        _sender = new FileTransfers(_low, null) { Log = _log, WhoIs = Name };
        _receiver = new FileTransfers(_high, _inbox) { Log = _log, WhoIs = Name };
        _lowLink.Open();
        Assert.True(_low.IsOnline && _high.IsOnline);
    }

    internal static string Name(string id) => TransferLog.Who(id == High ? "Laptop" : "Study", id);

    /// <summary>The transfers' lines at <paramref name="least"/> or above (review 70 E3).</summary>
    private List<string> Lines(LogLevel least = LogLevel.Info) =>
        _log.Snapshot().Where(entry => entry.Category == "Direct" && entry.Level >= least).Select(entry => entry.Message).ToList();

    public void Dispose()
    {
        _lowLink.Close();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task A_whole_file_arrives_checked_marked_and_told()
    {
        var path = MakeFile("report.pdf", 100_000);
        var progress = new List<long>();
        var result = await _sender.SendAsync(path, new SyncProgress(progress), CancellationToken.None);

        Assert.Equal(new FileSendResult(FileSendOutcome.Sent), result);
        var arrived = Path.Combine(_inbox.Folder, "report.pdf");
        Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(arrived));
        Assert.Equal([arrived], Directory.GetFiles(_inbox.Folder)); // no .part left
        Assert.Equal([(arrived, Low, true, (string?)null)], _inbox.Delivered);
        Assert.Equal([arrived + FolderInbox.PartSuffix], _inbox.Marked);
        Assert.Equal(100_000, progress[^1]);
        Assert.True(_lowLink.Sent.Where(message => message.Bytes is not null).All(message => message.Bytes!.Length <= FileMessages.ChunkSize));

        // Review 70 E3: the sender's start and end lines, the receiver's arriving and received lines.
        var lines = Lines();
        Assert.Contains($"{ToLaptop}: sending \"report.pdf\" (100,000 bytes)", lines);
        Assert.Contains(lines, line => Regex.IsMatch(line, @"^Laptop \(eeeeeeee\): ""report\.pdf"": sent: 100,000 bytes in \d+\.\d s, \d+(\.\d)? (B|KB|MB|GB)/s$"));
        Assert.Contains($"{FromStudy}: \"report.pdf\" (100,000 bytes) is arriving", lines);
        Assert.Contains($"Received \"report.pdf\" (100000 bytes) from {FromStudy} directly", lines);
        Assert.True(lines.IndexOf($"{ToLaptop}: sending \"report.pdf\" (100,000 bytes)") < lines.FindIndex(line => line.StartsWith($"{ToLaptop}: \"report.pdf\": sent: ", StringComparison.Ordinal)));

        // A second file of the same name is not put over the first (the inbox's own rule).
        Assert.Equal(FileSendOutcome.Sent, (await _sender.SendAsync(path, null, CancellationToken.None)).Outcome);
        Assert.True(File.Exists(Path.Combine(_inbox.Folder, "report (2).pdf")));
    }

    [Fact]
    public void A_wrong_hash_leaves_no_file_and_says_failed()
    {
        var transfer = FileMessages.NewTransfer();
        _low.Send(FileMessage(transfer, "a.txt", 3, new string('0', 64)));
        Assert.Equal("accept", LastFrom(_highLink)["type"]!.GetValue<string>());
        _low.Send([1, 2, 3], 0, 3);
        _low.Send(Message("done", transfer));

        var reply = LastFrom(_highLink);
        Assert.Equal(("failed", FileMessages.Hash), (reply["type"]!.GetValue<string>(), reply["reason"]!.GetValue<string>()));
        Assert.Empty(Directory.GetFiles(_inbox.Folder));
        Assert.Empty(_inbox.Delivered);
        Assert.True(_high.IsOnline); // a wrong hash is not a broken protocol
    }

    [Fact]
    public void Too_large_is_refused_before_any_byte()
    {
        _low.Send(FileMessage(FileMessages.NewTransfer(), "big.iso", FolderInbox.MaxFileSize + 1, new string('a', 64)));
        var reply = LastFrom(_highLink);
        Assert.Equal(("refuse", FileMessages.TooLarge), (reply["type"]!.GetValue<string>(), reply["reason"]!.GetValue<string>()));
        Assert.False(Directory.Exists(_inbox.Folder) && Directory.EnumerateFileSystemEntries(_inbox.Folder).Any());
        Assert.Empty(_inbox.Refusals); // only "this PC does not take files now" is told to the inbox (plan 51 WP1)
    }

    [Fact]
    public async Task Receiving_off_refuses_and_writes_nothing()
    {
        _inbox.Receives = false;
        var result = await _sender.SendAsync(MakeFile("a.txt", 10), null, CancellationToken.None);
        Assert.Equal(new FileSendResult(FileSendOutcome.Refused, FileMessages.Off, FromThere: true), result);
        Assert.False(Directory.Exists(_inbox.Folder));

        // Review 70 E3: the refusal has its line with the name on both sides.
        var lines = Lines();
        Assert.Contains($"{FromStudy}: \"a.txt\" (10 bytes) was refused: this PC does not take files now", lines);
        Assert.Contains(lines, line => line.StartsWith($"{ToLaptop}: \"a.txt\": refused there (off): 0 bytes in ", StringComparison.Ordinal));
        Assert.Equal([(Low, false)], _inbox.Refusals); // the inbox is told who, and that it was a file (plan 51 WP1)

        // Each refusal is told; how often it is said is the inbox's (RefusedNotices).
        await _sender.SendAsync(MakeFile("b.txt", 10), null, CancellationToken.None);
        Assert.Equal([(Low, false), (Low, false)], _inbox.Refusals);
    }

    [Fact]
    public async Task Without_room_it_is_refused()
    {
        _inbox.Free = FolderInbox.FreeSpaceFloor; // the floor is always left
        var result = await _sender.SendAsync(MakeFile("a.txt", 10), null, CancellationToken.None);
        Assert.Equal(new FileSendResult(FileSendOutcome.Refused, FileMessages.NoRoom, FromThere: true), result);
        Assert.False(Directory.Exists(_inbox.Folder));
    }

    [Theory]
    [InlineData(@"..\..\evil.txt", ".._.._evil.txt")]
    [InlineData(@"C:\Users\Public\Desktop\link.lnk", "C__Users_Public_Desktop_link.lnk.received")]
    [InlineData("../up/desktop.ini", ".._up_desktop.ini")]
    [InlineData("desktop.ini", "desktop.ini.received")]
    public void A_name_with_a_path_stays_a_name_in_the_receive_folder(string sent, string kept)
    {
        var bytes = "hi!"u8.ToArray();
        var transfer = FileMessages.NewTransfer();
        _low.Send(FileMessage(transfer, sent, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes))));
        _low.Send(bytes, 0, bytes.Length);
        _low.Send(Message("done", transfer));

        Assert.Equal("received", LastFrom(_highLink)["type"]!.GetValue<string>());
        Assert.Equal([Path.Combine(_inbox.Folder, kept)], Directory.GetFiles(_inbox.Folder));
        Assert.Equal([Path.Combine(_root, "in")], Directory.GetFileSystemEntries(_root)); // nothing beside or above it
    }

    [Fact]
    public void More_bytes_than_said_close_the_connection_and_leave_nothing()
    {
        var transfer = FileMessages.NewTransfer();
        _low.Send(FileMessage(transfer, "a.txt", 3, new string('0', 64)));
        _low.Send([1, 2, 3, 4], 0, 4);
        Assert.False(_high.IsOnline || _low.IsOnline);
        Assert.Empty(Directory.GetFiles(_inbox.Folder));
    }

    [Fact]
    public void A_binary_message_over_16_KB_closes_the_connection_though_the_file_has_room()
    {
        var transfer = FileMessages.NewTransfer();
        var bytes = new byte[FileMessages.ChunkSize + 1];
        _low.Send(FileMessage(transfer, "a.bin", 100_000, new string('0', 64)));
        Assert.True(_high.IsOnline);
        _low.Send(bytes, 0, bytes.Length);
        Assert.False(_high.IsOnline || _low.IsOnline);
        Assert.Empty(Directory.GetFiles(_inbox.Folder));
    }

    [Fact]
    public void A_binary_message_of_16_KB_is_taken()
    {
        var transfer = FileMessages.NewTransfer();
        var bytes = new byte[FileMessages.ChunkSize];
        _low.Send(FileMessage(transfer, "a.bin", 100_000, new string('0', 64)));
        _low.Send(bytes, 0, bytes.Length);
        Assert.True(_high.IsOnline);
    }

    [Fact]
    public void Bytes_without_a_file_or_a_second_file_close_the_connection()
    {
        _low.Send([1], 0, 1);
        Assert.False(_high.IsOnline);
    }

    [Fact]
    public void A_second_file_before_the_first_ended_closes_the_connection()
    {
        _low.Send(FileMessage(FileMessages.NewTransfer(), "a.txt", 3, new string('0', 64)));
        _low.Send(FileMessage(FileMessages.NewTransfer(), "b.txt", 3, new string('0', 64)));
        Assert.False(_high.IsOnline);
        Assert.Empty(Directory.GetFiles(_inbox.Folder));
    }

    [Fact]
    public async Task A_cancel_here_stops_it_there_and_the_next_file_goes()
    {
        _lowLink.Buffered = FileMessages.HoldBackAbove + 1; // the channel is full: the sender holds back
        using var cancel = new CancellationTokenSource();
        var sending = _sender.SendAsync(MakeFile("a.bin", 200_000), null, cancel.Token);
        Assert.True(Until(() => _receiver.IsReceiving));
        Assert.Single(Directory.GetFiles(_inbox.Folder, "*" + FolderInbox.PartSuffix));

        cancel.Cancel();
        Assert.Equal(FileSendOutcome.Cancelled, (await sending).Outcome);
        Assert.False(_receiver.IsReceiving);
        Assert.Empty(Directory.GetFiles(_inbox.Folder));
        Assert.Contains(Lines(), line => line.StartsWith($"{ToLaptop}: \"a.bin\": cancelled here: ", StringComparison.Ordinal)); // review 70 E3
        Assert.Contains($"{FromStudy}: the file \"a.bin\" arriving was cancelled there", Lines());

        _lowLink.Buffered = 0;
        Assert.Equal(FileSendOutcome.Sent, (await _sender.SendAsync(MakeFile("b.bin", 50_000), null, CancellationToken.None)).Outcome);
        Assert.Equal([Path.Combine(_inbox.Folder, "b.bin")], Directory.GetFiles(_inbox.Folder));
    }

    [Fact]
    public async Task A_cancel_there_stops_it_here_and_the_next_file_goes()
    {
        _lowLink.Buffered = FileMessages.HoldBackAbove + 1;
        var sending = _sender.SendAsync(MakeFile("a.bin", 200_000), null, CancellationToken.None);
        Assert.True(Until(() => _receiver.IsReceiving));

        _receiver.CancelIncoming();
        Assert.Equal(FileSendOutcome.CancelledThere, (await sending).Outcome);
        Assert.Empty(Directory.GetFiles(_inbox.Folder));
        Assert.Contains(Lines(), line => line.StartsWith($"{ToLaptop}: \"a.bin\": cancelled there: ", StringComparison.Ordinal)); // review 70 E3
        Assert.Contains($"{FromStudy}: the file \"a.bin\" arriving was cancelled here", Lines());

        _lowLink.Buffered = 0;
        Assert.Equal(FileSendOutcome.Sent, (await _sender.SendAsync(MakeFile("b.bin", 50_000), null, CancellationToken.None)).Outcome);
        Assert.True(_high.IsOnline);
    }

    [Fact]
    public void Bytes_still_on_the_way_after_a_cancel_here_are_dropped()
    {
        var transfer = FileMessages.NewTransfer();
        _low.Send(FileMessage(transfer, "a.txt", 6, new string('0', 64)));
        _low.Send([1, 2, 3], 0, 3);
        _receiver.CancelIncoming();
        Assert.Equal("cancel", LastFrom(_highLink)["type"]!.GetValue<string>());
        _low.Send([4, 5, 6], 0, 3); // sent before the sender saw the cancel
        _low.Send(Message("done", transfer));
        Assert.True(_high.IsOnline);
        Assert.Empty(Directory.GetFiles(_inbox.Folder));
    }

    [Fact]
    public async Task A_close_mid_file_leaves_no_file()
    {
        _lowLink.Buffered = FileMessages.HoldBackAbove + 1;
        var sending = _sender.SendAsync(MakeFile("a.bin", 200_000), null, CancellationToken.None);
        Assert.True(Until(() => _receiver.IsReceiving));

        _highLink.Close();
        Assert.Equal(FileSendOutcome.Closed, (await sending).Outcome);
        Assert.False(_receiver.IsReceiving);
        Assert.Empty(Directory.GetFiles(_inbox.Folder));
        Assert.Equal(FileSendOutcome.Closed, (await _sender.SendAsync(MakeFile("b.bin", 10), null, CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task Two_files_go_one_at_a_time_in_order()
    {
        var first = _sender.SendAsync(MakeFile("first.bin", 300_000), null, CancellationToken.None);
        var second = _sender.SendAsync(MakeFile("second.bin", 1_000), null, CancellationToken.None);
        Assert.Equal(FileSendOutcome.Sent, (await first).Outcome);
        Assert.Equal(FileSendOutcome.Sent, (await second).Outcome);
        Assert.Equal(["first.bin", "second.bin"], _inbox.Delivered.Select(file => Path.GetFileName(file.Path)));

        // Neither file's messages were between the other's: the second "file" came after the first's "received".
        var texts = _lowLink.Sent.Where(message => message.Text is not null).Select(message => JsonNode.Parse(message.Text!)!["type"]?.GetValue<string>()).ToList();
        Assert.Equal(["hello", "file", "done", "file", "done"], texts);
    }

    [Fact]
    public async Task A_folder_is_not_sent()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "folder")).FullName;
        Assert.Equal(FileSendOutcome.NotAFile, (await _sender.SendAsync(folder, null, CancellationToken.None)).Outcome);
        Assert.Single(_lowLink.Sent); // the hello only
    }

    private string MakeFile(string name, int size)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "out")).FullName;
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(size));
        return path;
    }

    private static string FileMessage(string transfer, string name, long size, string sha) =>
        new JsonObject { ["type"] = "file", ["transfer"] = transfer, ["name"] = name, ["size"] = size, ["sha256"] = sha }.ToJsonString();

    private static string Message(string type, string transfer) => new JsonObject { ["type"] = type, ["transfer"] = transfer }.ToJsonString();

    private static JsonNode LastFrom(MemoryPeerLink link) => JsonNode.Parse(link.Sent.Last(message => message.Text is not null).Text!)!;

    private static bool Until(Func<bool> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(10);
        }

        return condition();
    }

    /// <summary>Progress reported where it happens, not posted to a context the test does not run.</summary>
    private sealed class SyncProgress(List<long> into) : IProgress<long>
    {
        public void Report(long value)
        {
            lock (into)
            {
                into.Add(value);
            }
        }
    }

    internal sealed class FakeInbox(string folder) : IDirectInbox
    {
        public string Folder { get; } = folder;

        public bool Receives { get; set; } = true;

        public DesktopIconGrid.Core.Plugins.PluginInbox? Plugins { get; set; }

        public long? Free { get; set; } = long.MaxValue / 2;

        public List<string> Marked { get; } = [];

        public List<(string Path, string FromId, bool Marked, string? FellBackFrom)> Delivered { get; } = [];

        public (string Folder, string? FellBackFrom) Target() => (Folder, null);

        public long? FreeBytes(string folder) => Free;

        /// <summary>Runs while a file is marked, before it is moved to its name (review 68 C1: a mark that holds the file).</summary>
        public Action<string>? WhileMarking { get; set; }

        public bool Mark(string path)
        {
            Marked.Add(path);
            WhileMarking?.Invoke(path);
            return true;
        }

        void IDirectInbox.Delivered(string path, string fromId, bool marked, string? fellBackFrom) => Delivered.Add((path, fromId, marked, fellBackFrom));

        public List<(string Path, int Files, string FromId, bool Marked)> Folders { get; } = [];

        void IDirectInbox.DeliveredFolder(string path, int files, string fromId, bool marked, string? fellBackFrom) => Folders.Add((path, files, fromId, marked));

        /// <summary>Each refusal because this PC does not take files now (plan 51 WP1): the sender and whether a folder.</summary>
        public List<(string FromId, bool IsFolder)> Refusals { get; } = [];

        void IDirectInbox.Refused(string fromId, bool isFolder)
        {
            lock (Refusals)
            {
                Refusals.Add((fromId, isFolder));
            }
        }
    }
}
