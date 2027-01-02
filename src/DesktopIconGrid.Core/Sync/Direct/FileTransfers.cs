using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopIconGrid.Core.Diagnostics;

namespace DesktopIconGrid.Core.Sync.Direct;

/// <summary>
/// What the receiving PC lends the direct connection (0.19.0 plan 44 WP4): the inbox's own rules, so that a file over the
/// channel is taken exactly when, where and as a file through the sync place would be.
/// </summary>
public interface IDirectInbox
{
    /// <summary>Whether this PC takes files now (the inbox's own rule: receiving turned on, or a Send to PC icon here).</summary>
    bool Receives { get; }

    /// <summary>Where a file arriving now goes: the receive folder, else Downloads with the folder that could not be used.</summary>
    (string Folder, string? FellBackFrom) Target();

    /// <summary>The free bytes on the drive of <paramref name="folder"/>; <see langword="null"/> when not known (a share).</summary>
    long? FreeBytes(string folder);

    /// <summary>Marks a file as downloaded from another computer; false when the drive keeps no such mark.</summary>
    bool Mark(string path);

    /// <summary>A file was delivered from <paramref name="fromId"/>: the inbox's own notice.</summary>
    void Delivered(string path, string fromId, bool marked, string? fellBackFrom);

    /// <summary>
    /// A folder of <paramref name="files"/> files was delivered from <paramref name="fromId"/> (0.20.0 plan 45 WP1): one
    /// notice for it, with its name and its file count; <paramref name="marked"/> when every file was marked.
    /// </summary>
    void DeliveredFolder(string path, int files, string fromId, bool marked, string? fellBackFrom);

    /// <summary>
    /// A file or folder from <paramref name="fromId"/> was refused because this PC does not take files now
    /// (<see cref="FileMessages.Off"/>; 0.20.0 plan 51 WP1): the inbox may offer to turn receiving on. Called on the
    /// connection's thread, once for each refusal; whether and how often it is said is the inbox's (<see cref="RefusedNotices"/>).
    /// </summary>
    void Refused(string fromId, bool isFolder);

    /// <summary>Where plugins sent as such wait (0.21.0 plan 56); <see langword="null"/> takes none.</summary>
    Plugins.PluginInbox? Plugins => null;
}

/// <summary>How a file sent over the channel ended.</summary>
public enum FileSendOutcome
{
    /// <summary>The other PC has it, checked by its hash.</summary>
    Sent,

    /// <summary>The other PC said no before any byte went (<see cref="FileSendResult.Reason"/> says why).</summary>
    Refused,

    /// <summary>The bytes went but the other PC could not keep them (wrong hash, its disk), or this PC could not read them.</summary>
    Failed,

    /// <summary>Cancelled here.</summary>
    Cancelled,

    /// <summary>Cancelled on the other PC.</summary>
    CancelledThere,

    /// <summary>The connection closed first.</summary>
    Closed,

    /// <summary>A folder, or nothing at that path: only files are sent.</summary>
    NotAFile,

    /// <summary>Larger than <see cref="FolderInbox.MaxFileSize"/>.</summary>
    TooLarge,

    /// <summary>A folder to a PC whose version takes none (before 0.20.0), or a plugin (before 0.21.0): nothing was sent.</summary>
    TooOld,

    /// <summary>A folder over a limit (<see cref="FileSendResult.Limit"/> says which): nothing was sent.</summary>
    OverLimit,
}

/// <param name="Reason">For <see cref="FileSendOutcome.Refused"/> and <see cref="FileSendOutcome.Failed"/>: the other PC's word when
/// <paramref name="FromThere"/>, which is that PC's text and shown only when it is one of <see cref="FileMessages"/>' own
/// (review 59 S2); else this PC's own read error.</param>
/// <param name="Limit">For <see cref="FileSendOutcome.OverLimit"/>: the limit the folder is over.</param>
public sealed record FileSendResult(FileSendOutcome Outcome, string? Reason = null, bool FromThere = false, FolderLimit? Limit = null);

/// <summary>How a file or folder arriving over the connection stands (0.20.0 plan 45 WP3).</summary>
public enum ArrivingState
{
    Running,

    /// <summary>Kept: delivered whole.</summary>
    Done,

    /// <summary>Given up here (<see cref="FileTransfers.CancelIncoming(string)"/>) or by the sender.</summary>
    Cancelled,

    /// <summary>Not kept: a wrong hash or size, a refused file of a folder, the disk, or the connection closed.</summary>
    Failed,
}

/// <summary>
/// A file or folder arriving over the connection as the Transfers window shows it (0.20.0 plan 45 WP3): when it began,
/// how far it is (at most <see cref="FileTransfers.ReportEvery"/> apart), and how it ended. Raised outside the lock on
/// the engine's thread, so two can come out of their order: <paramref name="Sequence"/> grows with each, and a reader
/// takes none older than the last it took of that transfer.
/// </summary>
/// <param name="Transfer">The file's or folder's transfer id, as <see cref="FileTransfers.CancelIncoming(string)"/> takes it.</param>
/// <param name="Name">The name as it is saved here (through <see cref="FolderInbox.PlainName"/>).</param>
/// <param name="Files">A folder's files as its <c>folder</c> message said; 1 for a file.</param>
/// <param name="FilesDone">A folder's files kept so far.</param>
/// <param name="Size">The bytes it said it has.</param>
/// <param name="Bytes">The bytes arrived so far.</param>
public sealed record Arriving(string Transfer, string Name, bool IsFolder, int Files, int FilesDone, long Size, long Bytes, ArrivingState State, long Sequence);

/// <summary>
/// The file messages on the channel (0.19.0 plan 44 WP4), all JSON text but the bytes: <c>file</c> (<c>transfer</c>,
/// <c>name</c>, <c>size</c>, <c>sha256</c>) → <c>accept</c> or <c>refuse</c> (<c>reason</c>) → the bytes, as binary
/// messages of at most <see cref="ChunkSize"/> → <c>done</c> → <c>received</c> or <c>failed</c> (<c>reason</c>);
/// <c>cancel</c> from either side. A plugin (0.21.0 plan 56, only to a PC whose hello says 0.21.0 or later) is a <c>file</c>
/// with <c>kind</c> <c>plugin</c>, and goes to <see cref="Plugins.PluginInbox"/>, never to the receive folder. A folder (0.20.0 plan 45 WP1, only to a PC whose hello says 0.20.0 or later):
/// <c>folder</c> (<c>transfer</c>, <c>name</c>, <c>files</c>, <c>size</c>) → <c>accept</c> or <c>refuse</c>, then for
/// each file <c>file</c> with <c>folder</c> (the folder's transfer) and <c>path</c> (the folders between,
/// <c>/</c>-separated) and no hash → the bytes → <c>done</c> with <c>sha256</c>, one after another without waiting, each
/// answered by <c>received</c> as it goes; at most <see cref="MaxUnansweredFiles"/> files or
/// <see cref="MaxUnansweredBytes"/> unanswered; then <c>folder-done</c> → <c>received</c> or <c>failed</c>. A folder's
/// failure and its <c>cancel</c> name the folder's transfer, and end all of it.
/// </summary>
public static class FileMessages
{
    /// <summary>The most bytes in one binary message.</summary>
    public const int ChunkSize = 16 * 1024;

    /// <summary>The sender holds back while the channel has more than this waiting to go.</summary>
    public const long HoldBackAbove = 1024 * 1024;

    /// <summary>
    /// The longest file message read. A file of a folder 16 folders down, every name 255 characters each written as
    /// <c>\uXXXX</c>, is under 27 000 (0.20.0 plan 45 WP1; 4096 before, for a file's name alone).
    /// </summary>
    public const int MaxTextLength = 32 * 1024;

    /// <summary>The most files of a folder sent and not yet answered by <c>received</c>.</summary>
    public const int MaxUnansweredFiles = 64;

    /// <summary>The most bytes of a folder's files sent and not yet answered (one file always goes, whatever its size).</summary>
    public const long MaxUnansweredBytes = 8L * 1024 * 1024;

    /// <summary>The longest name accepted, as Windows allows one name in a path.</summary>
    public const int MaxNameLength = 255;

    public const string Off = "off";
    public const string TooLarge = "too-large";
    public const string NoRoom = "no-room";
    public const string Bad = "bad";
    public const string Disk = "disk";
    public const string Hash = "hash";
    public const string Size = "size";

    /// <summary>As many plugins wait there as may.</summary>
    public const string Full = "full";

    /// <summary>The <c>kind</c> of a file that is a plugin's package; a lone file without one is the user's own.</summary>
    public const string PluginKind = "plugin";

    /// <summary>The first version that takes a plugin.</summary>
    public static readonly Version FirstPluginVersion = new(0, 21, 0);

    /// <summary>A transfer's id: 32 hex digits.</summary>
    public static string NewTransfer() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    internal static bool IsHex(string? text, int length) => text is not null && text.Length == length && text.All(char.IsAsciiHexDigitLower);
}

/// <summary>
/// Files both ways on one connection (0.19.0 plan 44 WP4). Sending: one file at a time, the rest wait in order; its
/// hash first, then <c>file</c>, and the bytes only after <c>accept</c>, holding back while the channel has more than
/// <see cref="FileMessages.HoldBackAbove"/> waiting. Receiving: by the inbox's own rules (<see cref="IDirectInbox"/>):
/// only while this PC takes files, at most <see cref="FolderInbox.MaxFileSize"/>, with room by
/// <see cref="FolderInbox.HasRoom"/>, the name through <see cref="FolderInbox.PlainName"/>, written as <c>.part</c> in
/// the receive folder, its SHA-256 checked at <c>done</c>, then delivered by <see cref="FolderInbox.Deliver"/>. A
/// connection that closes, a wrong hash or a cancel leaves no file; more bytes than said, bytes with no file, or a second
/// file before the first ended close the connection. A folder (0.20.0 plan 45 WP1) goes through <see cref="FolderSend"/>
/// and arrives through <see cref="FolderReceive"/> by the same rules, all or nothing; more files or bytes than its
/// <c>folder</c> message said, a path that leaves it, or a file for a folder not open close the connection.
/// </summary>
/// <remarks>Messages come on the engine's threads; sending runs on the thread pool; the state is under one lock.</remarks>
public sealed class FileTransfers : IDisposable
{
    /// <summary>How long the sender waits before it looks again at what the channel holds.</summary>
    internal static TimeSpan HoldBackWait { get; set; } = TimeSpan.FromMilliseconds(5);

    private readonly DirectPeer _peer;
    private readonly IDirectInbox? _inbox;
    private readonly object _lock = new();
    private Task _tail = Task.CompletedTask;
    private Outgoing? _out;
    private Incoming? _in;
    private FolderReceive? _folderIn;
    private string? _dropping;
    private string? _droppingFolder;
    private bool _closed;
    private ArrivingNow? _arriving;
    private long _sequence;

    /// <summary>How far apart <see cref="Receiving"/> says how far a file or folder is (0.20.0 plan 45 WP3: five a second).</summary>
    public static TimeSpan ReportEvery { get; internal set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// A file or folder from the other PC began, moved on, or ended (0.20.0 plan 45 WP3). Raised on the engine's thread or
    /// the caller of <see cref="CancelIncoming()"/>, outside the lock; see <see cref="Arriving.Sequence"/>.
    /// </summary>
    public event EventHandler<Arriving>? Receiving;

    /// <summary>Where the lines go (tests: a log of their own).</summary>
    public AppLog Log { get; init; } = AppLog.Default;

    /// <summary>How the log names a PC by its id: the connection's story's <see cref="DirectStory.Who"/> (review 70 E3).</summary>
    public Func<string, string>? WhoIs { get; init; }

    /// <summary>The other PC as the log names it: its name and the start of its id, so the log filtered to it shows the line.</summary>
    public string Who => WhoIs?.Invoke(PeerId) ?? DirectStory.Short(PeerId);

    /// <param name="inbox">The receiving side's rules; <see langword="null"/> refuses every file (this PC does not take files).</param>
    public FileTransfers(DirectPeer peer, IDirectInbox? inbox)
    {
        _peer = peer ?? throw new ArgumentNullException(nameof(peer));
        _inbox = inbox;
        peer.MessageReceived += (_, message) => OnMessage(message);
        peer.Closed += (_, _) => OnClosed();
        if (peer.IsClosed)
        {
            OnClosed();
        }
    }

    public string PeerId => _peer.PeerId;

    /// <summary>A file or a folder is arriving from the other PC now.</summary>
    public bool IsReceiving
    {
        get
        {
            lock (_lock)
            {
                return _in is not null || _folderIn is not null;
            }
        }
    }

    /// <summary>Whether the other PC takes a folder: its hello said 0.20.0 or later (plan 45 WP1).</summary>
    public bool TakesFolders => FolderSend.TakesFolders(_peer.PeerVersion);

    /// <summary>Whether the other PC takes a plugin as one: an older version would put it among the received files.</summary>
    public bool TakesPlugins => FolderSend.IsAtLeast(_peer.PeerVersion, FileMessages.FirstPluginVersion);

    /// <summary>
    /// Sends <paramref name="folder"/> (walked already) after what was sent before it; <paramref name="progress"/> gets
    /// its bytes gone so far. Nothing is sent when it is over a limit or the other PC takes no folder. Never throws.
    /// </summary>
    public Task<FileSendResult> SendFolderAsync(FolderSend folder, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        lock (_lock)
        {
            var mine = _tail.ContinueWith(_ => SendFolderLoggedAsync(folder, progress, cancellationToken), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            _tail = mine;
            return mine;
        }
    }

    /// <summary>
    /// Sends <paramref name="path"/> after the files sent before it; <paramref name="progress"/> gets the bytes gone so
    /// far. Never throws: the result says how it ended.
    /// </summary>
    public Task<FileSendResult> SendAsync(string path, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        return SendAsync(path, Path.GetFileName(path), kind: null, progress, cancellationToken);
    }

    /// <summary>Sends a plugin's package under <paramref name="name"/> to wait there; otherwise as <see cref="SendAsync(string, IProgress{long}?, CancellationToken)"/>.</summary>
    public Task<FileSendResult> SendPluginAsync(string package, string name, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(name);
        return TakesPlugins ? SendAsync(package, name, FileMessages.PluginKind, progress, cancellationToken) : Task.FromResult(new FileSendResult(FileSendOutcome.TooOld));
    }

    private Task<FileSendResult> SendAsync(string path, string name, string? kind, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            var mine = _tail.ContinueWith(_ => SendLoggedAsync(path, name, kind, progress, cancellationToken), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            _tail = mine;
            return mine;
        }
    }

    /// <summary>Gives up the file or folder arriving now: nothing of it stays, and the sender is told.</summary>
    public void CancelIncoming() => CancelIncoming(null);

    /// <summary>
    /// Gives up the file or folder <paramref name="transfer"/> if it is the one arriving now (the Transfers window's ✕,
    /// plan 45 WP3: one that ended meanwhile, and the next one, are left alone); <see langword="null"/> is whichever.
    /// </summary>
    public void CancelIncoming(string? transfer)
    {
        string? id;
        bool folder;
        Arriving? ended;
        lock (_lock)
        {
            folder = _folderIn is not null;
            id = _folderIn?.Id ?? _in?.Id;
            if (id is null || (transfer is not null && transfer != id))
            {
                return;
            }

            ended = EndArriving(id, ArrivingState.Cancelled);

            if (folder)
            {
                DropFolderIn(); // what of it is still on the way is dropped
            }
            else
            {
                DropIncoming();
                _dropping = id; // its bytes still on the way are dropped
            }
        }

        Log.Info("Direct", $"{Who}: the {(folder ? "folder" : "file")} {TransferLog.Quoted(ended?.Name)} arriving was cancelled here");
        Say("cancel", id);
        Report(ended);
    }

    public void Dispose() => OnClosed();

    /// <summary>A file sent, with its end line (review 70 E3): how it ended, the bytes that went, how long, the mean rate.</summary>
    private async Task<FileSendResult> SendLoggedAsync(string path, string name, string? kind, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        var began = Stopwatch.GetTimestamp();
        var counted = new Counted(progress);
        var result = await SendOneAsync(path, name, kind, counted, cancellationToken).ConfigureAwait(false);
        TransferLog.SentFile(Log, Who, name, result, counted.Most, Stopwatch.GetElapsedTime(began));
        return result;
    }

    /// <summary>
    /// A folder sent, with its first line (its full path here, files, bytes, links left out) and its end line (files
    /// answered of its files, their bytes, how long, the mean rate); each file answered has its line on the way.
    /// </summary>
    private async Task<FileSendResult> SendFolderLoggedAsync(FolderSend folder, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        var began = Stopwatch.GetTimestamp();
        TransferLog.SendingFolder(Log, Who, folder);
        var tally = new FolderTally(folder);
        var result = await SendFolderOneAsync(folder, tally, progress, cancellationToken).ConfigureAwait(false);
        TransferLog.SentFolder(Log, Who, folder.Name, result, tally.Files, folder.Files.Count, tally.Bytes, Stopwatch.GetElapsedTime(began));
        return result;
    }

    private async Task<FileSendResult> SendOneAsync(string path, string name, string? kind, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return new FileSendResult(FileSendOutcome.Cancelled);
        }

        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.Directory) != 0)
            {
                return new FileSendResult(FileSendOutcome.NotAFile);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new FileSendResult(FileSendOutcome.Failed, ex.Message);
        }

        var size = info.Length;
        TransferLog.SendingFile(Log, Who, name, size);
        if (size > FolderInbox.MaxFileSize)
        {
            return new FileSendResult(FileSendOutcome.TooLarge);
        }

        string sha;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
            sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            return new FileSendResult(FileSendOutcome.Cancelled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FileSendResult(FileSendOutcome.Failed, ex.Message);
        }

        var outgoing = new Outgoing(FileMessages.NewTransfer());
        lock (_lock)
        {
            if (_closed)
            {
                return new FileSendResult(FileSendOutcome.Closed);
            }

            _out = outgoing;
        }

        var cancelled = default(CancellationTokenRegistration);
        try
        {
            cancelled = cancellationToken.Register(() => outgoing.Stopped.TrySetResult(Reply.CancelledHere));
            var file = new JsonObject { ["type"] = "file", ["transfer"] = outgoing.Id, ["name"] = name, ["size"] = size, ["sha256"] = sha };
            if (kind is not null)
            {
                file["kind"] = kind;
            }

            if (!TrySend(file.ToJsonString()))
            {
                return new FileSendResult(FileSendOutcome.Closed);
            }

            var answer = await Task.WhenAny(outgoing.Answer.Task, outgoing.Stopped.Task).ConfigureAwait(false);
            var reply = await answer.ConfigureAwait(false);
            if (reply.Type != "accept")
            {
                return Ended(outgoing, reply);
            }

            var sent = await SendBytesAsync(path, size, outgoing, progress).ConfigureAwait(false);
            await cancelled.DisposeAsync().ConfigureAwait(false); // once all went, the file is the other PC's to keep or not
            if (sent is not null)
            {
                return sent;
            }

            if (outgoing.IsOver)
            {
                return Ended(outgoing, outgoing.Stopped.Task.IsCompleted ? outgoing.Stopped.Task.Result : outgoing.Outcome.Task.Result);
            }

            if (!TrySend(Message("done", outgoing.Id)))
            {
                return new FileSendResult(FileSendOutcome.Closed);
            }

            var outcome = await Task.WhenAny(outgoing.Outcome.Task, outgoing.Stopped.Task).ConfigureAwait(false);
            return Ended(outgoing, await outcome.ConfigureAwait(false));
        }
        finally
        {
            await cancelled.DisposeAsync().ConfigureAwait(false);
            lock (_lock)
            {
                if (_out == outgoing)
                {
                    _out = null;
                }
            }
        }
    }

    private async Task<FileSendResult> SendFolderOneAsync(FolderSend folder, FolderTally tally, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return new FileSendResult(FileSendOutcome.Cancelled);
        }

        if (folder.Over is { } over)
        {
            return new FileSendResult(FileSendOutcome.OverLimit, Limit: over);
        }

        if (!TakesFolders)
        {
            return new FileSendResult(FileSendOutcome.TooOld);
        }

        var outgoing = new Outgoing(FileMessages.NewTransfer()) { Tally = tally };
        lock (_lock)
        {
            if (_closed)
            {
                return new FileSendResult(FileSendOutcome.Closed);
            }

            _out = outgoing;
        }

        var cancelled = default(CancellationTokenRegistration);
        try
        {
            cancelled = cancellationToken.Register(() => outgoing.Stopped.TrySetResult(Reply.CancelledHere));
            var message = new JsonObject { ["type"] = "folder", ["transfer"] = outgoing.Id, ["name"] = folder.Name, ["files"] = folder.Files.Count, ["size"] = folder.Size };
            if (!TrySend(message.ToJsonString()))
            {
                return new FileSendResult(FileSendOutcome.Closed);
            }

            var answer = await Task.WhenAny(outgoing.Answer.Task, outgoing.Stopped.Task).ConfigureAwait(false);
            var reply = await answer.ConfigureAwait(false);
            if (reply.Type != "accept")
            {
                return Ended(outgoing, reply);
            }

            long gone = 0;
            foreach (var file in folder.Files)
            {
                // Pipelined (review 64 Q4): the next file goes without waiting for this one's answer, up to a window.
                while (outgoing.IsFull && !outgoing.IsOver)
                {
                    await Task.Delay(HoldBackWait).ConfigureAwait(false);
                }

                if (outgoing.IsOver)
                {
                    return Stopped(outgoing);
                }

                var id = FileMessages.NewTransfer();
                outgoing.Wait(id, file);
                var head = new JsonObject
                {
                    ["type"] = "file", ["transfer"] = id, ["folder"] = outgoing.Id, ["path"] = file.Path, ["name"] = file.Name, ["size"] = file.Size,
                };
                if (!TrySend(head.ToJsonString()))
                {
                    return new FileSendResult(FileSendOutcome.Closed);
                }

                var before = gone;
                var (sha, ended) = await SendFolderFileAsync(file, outgoing, progress is null ? null : new Offset(progress, before)).ConfigureAwait(false);
                if (ended is not null)
                {
                    return ended;
                }

                gone += file.Size;
                progress?.Report(gone);
                if (!TrySend(new JsonObject { ["type"] = "done", ["transfer"] = id, ["sha256"] = sha }.ToJsonString()))
                {
                    return new FileSendResult(FileSendOutcome.Closed);
                }
            }

            await cancelled.DisposeAsync().ConfigureAwait(false); // once all went, the folder is the other PC's to keep or not
            if (outgoing.IsOver)
            {
                return Stopped(outgoing);
            }

            if (!TrySend(Message("folder-done", outgoing.Id)))
            {
                return new FileSendResult(FileSendOutcome.Closed);
            }

            var outcome = await Task.WhenAny(outgoing.Outcome.Task, outgoing.Stopped.Task).ConfigureAwait(false);
            return Ended(outgoing, await outcome.ConfigureAwait(false));
        }
        finally
        {
            await cancelled.DisposeAsync().ConfigureAwait(false);
            lock (_lock)
            {
                if (_out == outgoing)
                {
                    _out = null;
                }
            }
        }
    }

    /// <summary>
    /// One file of a folder: its bytes in chunks, holding back while the channel is full, hashed as they go (the hash goes
    /// in <c>done</c>, so the file is read once). The hash, or how the folder ended.
    /// </summary>
    private async Task<(string? Sha, FileSendResult? Ended)> SendFolderFileAsync(FolderFile file, Outgoing outgoing, IProgress<long>? progress)
    {
        var buffer = new byte[FileMessages.ChunkSize];
        long done = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            await using var stream = new FileStream(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
            while (done < file.Size)
            {
                while (_peer.Link.BufferedAmount > FileMessages.HoldBackAbove && !outgoing.IsOver)
                {
                    await Task.Delay(HoldBackWait).ConfigureAwait(false);
                }

                if (outgoing.IsOver)
                {
                    return (null, Stopped(outgoing));
                }

                var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, file.Size - done))).ConfigureAwait(false);
                if (read == 0)
                {
                    break; // shorter than when it was walked: the other PC says "size"
                }

                if (!TrySend(buffer, read))
                {
                    return (null, new FileSendResult(FileSendOutcome.Closed));
                }

                hash.AppendData(buffer, 0, read);
                done += read;
                progress?.Report(done);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TrySend(Message("cancel", outgoing.Id));
            return (null, new FileSendResult(FileSendOutcome.Failed, $"{FolderFilePath(file)}: {ex.Message}"));
        }

        return (Convert.ToHexStringLower(hash.GetHashAndReset()), null);
    }

    private static string FolderFilePath(FolderFile file) => file.Path.Length == 0 ? file.Name : $"{file.Path}/{file.Name}";

    /// <summary>How a transfer ended that was stopped (closed, cancelled) or already answered (failed there).</summary>
    private FileSendResult Stopped(Outgoing outgoing) =>
        Ended(outgoing, outgoing.Stopped.Task.IsCompleted ? outgoing.Stopped.Task.Result : outgoing.Outcome.Task.Result);

    /// <summary>The bytes, in chunks, holding back while the channel is full; <see langword="null"/> when all went.</summary>
    private async Task<FileSendResult?> SendBytesAsync(string path, long size, Outgoing outgoing, IProgress<long>? progress)
    {
        var buffer = new byte[FileMessages.ChunkSize];
        long done = 0;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
            while (done < size)
            {
                while (_peer.Link.BufferedAmount > FileMessages.HoldBackAbove && !outgoing.IsOver)
                {
                    await Task.Delay(HoldBackWait).ConfigureAwait(false);
                }

                if (outgoing.IsOver)
                {
                    return Ended(outgoing, outgoing.Stopped.Task.IsCompleted ? outgoing.Stopped.Task.Result : outgoing.Outcome.Task.Result);
                }

                var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, size - done))).ConfigureAwait(false);
                if (read == 0)
                {
                    break; // shorter than when it was hashed: the other PC says "size"
                }

                if (!TrySend(buffer, read))
                {
                    return new FileSendResult(FileSendOutcome.Closed);
                }

                done += read;
                progress?.Report(done);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TrySend(Message("cancel", outgoing.Id));
            return new FileSendResult(FileSendOutcome.Failed, ex.Message);
        }

        return null;
    }

    /// <summary>How a file ended by the reply that ended it; a cancel here is told to the other PC.</summary>
    private FileSendResult Ended(Outgoing outgoing, Reply reply)
    {
        switch (reply.Type)
        {
            case "received":
                return new FileSendResult(FileSendOutcome.Sent);
            case "refuse":
                return new FileSendResult(FileSendOutcome.Refused, reply.Reason, FromThere: true);
            case "failed":
                return new FileSendResult(FileSendOutcome.Failed, reply.Reason, FromThere: true);
            case "cancel":
                return new FileSendResult(FileSendOutcome.CancelledThere);
            case "cancel-here":
                TrySend(Message("cancel", outgoing.Id));
                return new FileSendResult(FileSendOutcome.Cancelled);
            default:
                return new FileSendResult(FileSendOutcome.Closed);
        }
    }

    private bool TrySend(string text)
    {
        try
        {
            return _peer.Send(text);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Debug("Direct", $"A file message to {Who} could not be sent: {ex.Message}");
            return false;
        }
    }

    private bool TrySend(byte[] data, int count)
    {
        try
        {
            return _peer.Send(data, 0, count);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Debug("Direct", $"A file's bytes to {Who} could not be sent: {ex.Message}");
            return false;
        }
    }

    private void Say(string type, string transfer, string? reason = null)
    {
        var message = new JsonObject { ["type"] = type, ["transfer"] = transfer };
        if (reason is not null)
        {
            message["reason"] = reason;
        }

        TrySend(message.ToJsonString());
    }

    private static string Message(string type, string transfer) => new JsonObject { ["type"] = type, ["transfer"] = transfer }.ToJsonString();

    private void OnMessage(PeerMessage message)
    {
        if (message.Bytes is { } bytes)
        {
            OnBytes(bytes);
            return;
        }

        if (message.Text is not { Length: > 0 and <= FileMessages.MaxTextLength } text)
        {
            Break($"a message of {message.Text?.Length ?? 0} characters");
            return;
        }

        JsonObject? read;
        try
        {
            read = JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            read = null;
        }

        if (read is null || Text(read, "type") is not { } type)
        {
            Break("a message that is not JSON with a type");
            return;
        }

        var transfer = Text(read, "transfer");
        switch (type)
        {
            case "file":
                OnFile(read, transfer);
                break;
            case "done":
                OnDone(transfer, Text(read, "sha256"));
                break;
            case "folder":
                OnFolder(read, transfer);
                break;
            case "folder-done":
                OnFolderDone(transfer);
                break;
            case "accept":
            case "refuse":
                Answered(transfer, new Reply(type, Text(read, "reason")), outcome: false);
                break;
            case "received":
            case "failed":
                Answered(transfer, new Reply(type, Text(read, "reason")), outcome: true);
                break;
            case "cancel":
                OnCancel(transfer);
                break;
            default:
                Log.Debug("Direct", $"A message \"{type}\" from {Who} is not known to this version and is left alone");
                break;
        }
    }

    private void Answered(string? transfer, Reply reply, bool outcome)
    {
        Outgoing? outgoing;
        lock (_lock)
        {
            outgoing = _out;
        }

        if (outgoing is null || transfer is null)
        {
            return;
        }

        if (outgoing.Id == transfer)
        {
            (outcome ? outgoing.Outcome : outgoing.Answer).TrySetResult(reply);
        }
        else if (outcome && outgoing.Answered(transfer) is { } file)
        {
            if (reply.Type != "received")
            {
                outgoing.Outcome.TrySetResult(reply); // a file of the folder was not kept: the folder ends (plan 45 WP1)
            }
            else if (outgoing.Tally is { } tally)
            {
                var (number, files) = tally.Received(file.Size);
                TransferLog.FolderFileSent(Log, Who, tally.Name, number, files, FolderFilePath(file), file.Size);
            }
        }

        // Anything else is for a file or folder this side gave up already.
    }

    private void OnCancel(string? transfer)
    {
        Outgoing? outgoing;
        bool incoming;
        bool folder;
        Arriving? ended;
        lock (_lock)
        {
            outgoing = _out is { } current && current.Id == transfer ? current : null;
            folder = _folderIn is { } open && open.Id == transfer;
            incoming = !folder && _in is { } arriving && arriving.Id == transfer && arriving.Folder is null;
            if (folder)
            {
                DropFolderIn(); // nothing of it stays; what it sent before the cancel came before it, and what follows is dropped
            }
            else if (incoming)
            {
                DropIncoming(); // nothing of it stays; the bytes it sent before the cancel came before it
            }

            ended = incoming || folder ? EndArriving(transfer, ArrivingState.Cancelled) : null;
        }

        Report(ended);
        outgoing?.Stopped.TrySetResult(new Reply("cancel", null));
        if (incoming || folder)
        {
            Log.Info("Direct", $"{Who}: the {(folder ? "folder" : "file")} {TransferLog.Quoted(ended?.Name)} arriving was cancelled there");
        }
    }

    private void OnFile(JsonObject file, string? transfer)
    {
        if (!FileMessages.IsHex(transfer, 32))
        {
            Break("a file message without a transfer id");
            return;
        }

        if (file["folder"] is not null)
        {
            OnFolderFile(file, transfer!);
            return;
        }

        var name = Text(file, "name");
        var size = Number(file, "size");
        var sha = Text(file, "sha256");
        bool busy;
        lock (_lock)
        {
            busy = _in is not null || _folderIn is not null;
            _dropping = null; // the sender saw the cancel: what follows is this file's
            _droppingFolder = null;
        }

        if (busy)
        {
            Break("a second file before the first ended");
            return;
        }

        var isPlugin = file["kind"] is not null && Text(file, "kind") == FileMessages.PluginKind;
        if (name is not { Length: > 0 and <= FileMessages.MaxNameLength } || size < 0 || !FileMessages.IsHex(sha, 64) || (file["kind"] is not null && !isPlugin))
        {
            Log.Info("Direct", $"{Who}: a file {TransferLog.Quoted(name)} was refused: its name, size or hash is not one this PC takes");
            Say("refuse", transfer!, FileMessages.Bad);
            return;
        }

        if (_inbox is null || !_inbox.Receives)
        {
            Log.Info("Direct", $"{Who}: {TransferLog.Quoted(name)} ({TransferLog.Bytes(size)}) was refused: this PC does not take files now");
            Say("refuse", transfer!, FileMessages.Off);
            _inbox?.Refused(PeerId, isFolder: false);
            return;
        }

        if (size > FolderInbox.MaxFileSize)
        {
            Log.Info("Direct", $"{Who}: {TransferLog.Quoted(name)} ({TransferLog.Bytes(size)}) was refused: over 2 GB");
            Say("refuse", transfer!, FileMessages.TooLarge);
            return;
        }

        if (isPlugin && (_inbox.Plugins is { } waits ? waits.Refusal(size) : FileMessages.Bad) is { } refusal)
        {
            Log.Info("Direct", $"{Who}: the plugin {TransferLog.Quoted(name)} ({TransferLog.Bytes(size)}) was refused: {refusal}");
            Say("refuse", transfer!, refusal);
            return;
        }

        var (folder, fellBackFrom) = isPlugin ? (_inbox.Plugins!.Folder, null) : _inbox.Target();
        var plain = FolderInbox.PlainName(name); // the log sees the name as the disk would (review 59 S5)
        if (_inbox.FreeBytes(folder) is { } free && !FolderInbox.HasRoom(free, size))
        {
            Log.Warning("Direct", $"\"{plain}\" ({size} bytes) from {Who} was refused: {free} bytes free on the drive of {folder}");
            Say("refuse", transfer!, FileMessages.NoRoom);
            return;
        }

        Incoming incoming;
        try
        {
            Directory.CreateDirectory(folder);
            var destination = isPlugin ? Path.Combine(folder, transfer!) : FolderInbox.Unique(folder, plain); // a plugin is named by its content once it is here
            var part = destination + FolderInbox.PartSuffix;
            var stream = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            incoming = new Incoming(transfer!, size, sha!, destination, part, stream, fellBackFrom) { PluginName = isPlugin ? plain : null };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.Warning("Direct", $"\"{plain}\" from {Who} could not be written in {folder}: {ex.Message}");
            Say("refuse", transfer!, FileMessages.Disk);
            return;
        }

        Arriving began;
        lock (_lock)
        {
            if (_closed)
            {
                incoming.Remove();
                return;
            }

            _in = incoming;
            began = BeginArriving(transfer!, incoming.PluginName ?? Path.GetFileName(incoming.Destination), isFolder: false, 1, size);
        }

        Log.Info("Direct", $"{Who}: {TransferLog.Quoted(plain)} ({TransferLog.Bytes(size)}) is arriving");
        Say("accept", transfer!);
        Report(began);
    }

    private void OnBytes(byte[] bytes)
    {
        string? failed = null;
        string? broken = null;
        Arriving? report = null;
        lock (_lock)
        {
            if (bytes.Length > FileMessages.ChunkSize)
            {
                broken = $"a binary message of {bytes.Length} bytes"; // the sender sends 16 KB at most (review 59 S3)
            }
            else if (_in is not { } incoming)
            {
                broken = _dropping is null && _droppingFolder is null ? "bytes without a file" : null; // else of a file or folder given up here, still on the way
            }
            else if (incoming.Got + bytes.Length > incoming.Size)
            {
                broken = "more bytes than the file message said";
            }
            else
            {
                failed = Write(incoming, bytes);
                report = failed is null ? MovedOn(incoming.Folder is { } folder ? folder.ArrivedBytes + incoming.Got : incoming.Got) : EndArriving(failed, ArrivingState.Failed);
            }
        }

        if (broken is not null)
        {
            Break(broken);
        }
        else if (failed is not null)
        {
            Say("failed", failed, FileMessages.Disk);
        }

        Report(report);
    }

    /// <summary>Under the lock: the bytes go to the <c>.part</c> file and the hash; the transfer's id when the disk failed.</summary>
    private string? Write(Incoming incoming, byte[] bytes)
    {
        try
        {
            incoming.Stream.Write(bytes);
            incoming.Hash.AppendData(bytes);
            incoming.Got += bytes.Length;
            return null;
        }
        catch (IOException ex)
        {
            Log.Warning("Direct", $"A file from {Who} could not be written: {ex.Message}");
            if (incoming.Folder is { } folder)
            {
                DropFolderIn(); // all or nothing (plan 45 WP1)
                return folder.Id;
            }

            DropIncoming();
            _dropping = incoming.Id;
            return incoming.Id;
        }
    }

    /// <param name="doneSha">The hash a folder's file carries in <c>done</c> (plan 45 WP1); a lone file's is in its <c>file</c>.</param>
    private void OnDone(string? transfer, string? doneSha)
    {
        Incoming? incoming;
        bool dropped;
        lock (_lock)
        {
            incoming = _in is { } arriving && arriving.Id == transfer ? arriving : null;
            dropped = (_dropping is not null && _dropping == transfer) || _droppingFolder is not null; // the end of a file or folder given up here
            if (incoming is not null)
            {
                _in = null;
            }
        }

        if (incoming is null)
        {
            if (!dropped)
            {
                Break("a done without its file");
            }

            return;
        }

        // A lone file's hash came first; a folder's file has it in done, and both, when sent, agree.
        var expected = incoming.Folder is null ? incoming.Sha256 : incoming.Sha256 ?? doneSha;
        var agrees = incoming.Folder is null || incoming.Sha256 is null || doneSha is null || doneSha == incoming.Sha256;
        string? reason = null;
        var marked = false;
        try
        {
            incoming.Stream.Dispose();
            if (incoming.Got != incoming.Size)
            {
                reason = FileMessages.Size;
            }
            else if (!agrees || !FileMessages.IsHex(expected, 64) || Convert.ToHexStringLower(incoming.Hash.GetHashAndReset()) != expected)
            {
                reason = FileMessages.Hash;
            }
            else if (incoming.PluginName is not null)
            {
                _inbox!.Mark(incoming.Part);
                reason = _inbox.Plugins!.Take(incoming.Part, PeerId);
            }
            else
            {
                marked = FolderInbox.Deliver(incoming.Part, incoming.Destination, _inbox!.Mark);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Direct", $"A file from {Who} could not be delivered as {incoming.Destination}: {ex.Message}");
            reason = FileMessages.Disk;
        }
        finally
        {
            incoming.Hash.Dispose();
        }

        if (incoming.Folder is { } folder)
        {
            FolderFileDone(incoming, folder, reason, marked);
            return;
        }

        if (reason is not null)
        {
            incoming.Remove();
            Log.Warning("Direct", $"A file from {Who} was not kept: {reason}");
            Say("failed", incoming.Id, reason);
            Report(Ending(incoming.Id, ArrivingState.Failed));
            return;
        }

        if (incoming.PluginName is { } plugin)
        {
            Log.Info("Direct", $"Received the plugin {TransferLog.Quoted(plugin)} ({incoming.Size} bytes) from {Who} directly");
            Say("received", incoming.Id);
            Report(Ending(incoming.Id, ArrivingState.Done));
            return; // whoever keeps it tells of it
        }

        Log.Info("Direct", $"Received \"{Path.GetFileName(incoming.Destination)}\" ({incoming.Size} bytes) from {Who} directly{(marked ? string.Empty : ", not marked as downloaded")}");
        Say("received", incoming.Id);
        Report(Ending(incoming.Id, ArrivingState.Done));
        _inbox!.Delivered(incoming.Destination, PeerId, marked, incoming.FellBackFrom);
    }

    /// <summary>A folder's file ended: answered as it goes; one that was not kept ends the folder, all of it (plan 45 WP1).</summary>
    private void FolderFileDone(Incoming incoming, FolderReceive folder, string? reason, bool marked)
    {
        bool open;
        Arriving? report = null;
        lock (_lock)
        {
            open = _folderIn == folder;
            if (open && reason is null)
            {
                folder.Arrive(incoming.Size, marked);
                report = MovedOn(folder.ArrivedBytes, force: false);
            }
            else if (open)
            {
                incoming.Remove();
                DropFolderIn();
                report = EndArriving(folder.Id, ArrivingState.Failed);
            }
        }

        Report(report);

        if (!open)
        {
            // Cancelled or closed while this file was being delivered (review 68 C1): said then, and its directory was
            // removed then, as far as it could be while Deliver held the file or moved it in after. This file, under
            // either name, and the directory go now (Remove is safe twice). It runs on the message thread before any
            // later message, so no new folder has taken the directory's name meanwhile.
            incoming.Remove();
            FolderInbox.RemoveArriving(incoming.Destination);
            folder.Remove();
            return;
        }

        if (reason is not null)
        {
            Log.Warning("Direct", $"A folder from {Who} was not kept: a file of it ended with {reason}");
            Say("failed", folder.Id, reason);
            return;
        }

        Say("received", incoming.Id);
        TransferLog.FolderFileReceived(Log, Who, folder.Name, folder.Arrived, folder.Files, Path.GetRelativePath(folder.Part, incoming.Destination).Replace('\\', '/'), incoming.Size);
    }

    private void OnFolder(JsonObject message, string? transfer)
    {
        if (!FileMessages.IsHex(transfer, 32))
        {
            Break("a folder message without a transfer id");
            return;
        }

        var name = Text(message, "name");
        var files = Number(message, "files");
        var size = Number(message, "size");
        bool busy;
        lock (_lock)
        {
            busy = _in is not null || _folderIn is not null;
            _dropping = null; // the sender saw what ended before: what follows is this folder's
            _droppingFolder = null;
        }

        if (busy)
        {
            Break("a folder before what came before it ended");
            return;
        }

        if (name is not { Length: > 0 and <= FileMessages.MaxNameLength } || files < 0 || size < 0)
        {
            Log.Info("Direct", $"{Who}: a folder {TransferLog.Quoted(name)} was refused: its name or size is not one this PC takes");
            Say("refuse", transfer!, FileMessages.Bad);
            return;
        }

        if (_inbox is null || !_inbox.Receives)
        {
            Log.Info("Direct", $"{Who}: the folder {TransferLog.Quoted(name)} ({files} files, {TransferLog.Bytes(size)}) was refused: this PC does not take files now");
            Say("refuse", transfer!, FileMessages.Off);
            _inbox?.Refused(PeerId, isFolder: true);
            return;
        }

        var plain = FolderInbox.PlainName(name);
        if (files > FolderSend.MaxFiles || size > FolderSend.MaxSize)
        {
            Log.Info("Direct", $"{Who}: the folder {TransferLog.Quoted(plain)} ({files} files, {TransferLog.Bytes(size)}) was refused: over the limits");
            Say("refuse", transfer!, FileMessages.TooLarge);
            return;
        }

        var (target, fellBackFrom) = _inbox.Target();
        if (_inbox.FreeBytes(target) is { } free && !FolderInbox.HasRoom(free, size))
        {
            Log.Warning("Direct", $"The folder \"{plain}\" ({size} bytes) from {Who} was refused: {free} bytes free on the drive of {target}");
            Say("refuse", transfer!, FileMessages.NoRoom);
            return;
        }

        FolderReceive receive;
        Arriving began;
        try
        {
            receive = new FolderReceive(transfer!, target, name, (int)files, size, fellBackFrom);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.Warning("Direct", $"The folder \"{plain}\" from {Who} could not be made in {target}: {ex.Message}");
            Say("refuse", transfer!, FileMessages.Disk);
            return;
        }

        lock (_lock)
        {
            if (_closed)
            {
                receive.Remove();
                return;
            }

            _folderIn = receive;
            began = BeginArriving(transfer!, plain, isFolder: true, (int)files, size);
        }

        Log.Info("Direct", $"The folder \"{plain}\" ({files} files, {size} bytes) from {Who} is arriving");
        Say("accept", transfer!);
        Report(began);
    }

    /// <summary>
    /// A file of the folder arriving: admitted by <see cref="FolderReceive.Admit"/> and written as <c>.part</c> in its
    /// directory, without an <c>accept</c> (its bytes follow at once).
    /// </summary>
    private void OnFolderFile(JsonObject file, string transfer)
    {
        var folderId = Text(file, "folder");
        var path = Text(file, "path");
        if (!FileMessages.IsHex(folderId, 32) || (file["path"] is not null && path is null))
        {
            Break("a file of a folder without the folder's id or with a path that is not text");
            return;
        }

        var name = Text(file, "name") ?? string.Empty;
        var size = Number(file, "size");
        var sha = Text(file, "sha256");
        string? broken = null;
        string? failed = null;
        Arriving? ended = null;
        lock (_lock)
        {
            if (_droppingFolder == folderId)
            {
                return; // a file of a folder given up here, still on the way
            }

            if (_folderIn is not { } folder || folder.Id != folderId)
            {
                broken = "a file for a folder not open";
            }
            else if (_in is not null)
            {
                broken = "a second file before the first ended";
            }
            else if (sha is not null && !FileMessages.IsHex(sha, 64))
            {
                failed = FileMessages.Bad;
            }
            else
            {
                var (refusal, arriving, final) = folder.Admit(path, name, size);
                switch (refusal)
                {
                    case FolderRefusal.Leaves:
                        broken = "a path that leaves its folder";
                        break;
                    case FolderRefusal.TooMany:
                        broken = "more files than its folder message said";
                        break;
                    case FolderRefusal.TooMuch:
                        broken = "more bytes than its folder message said";
                        break;
                    case FolderRefusal.Bad:
                        failed = FileMessages.Bad;
                        break;
                    case FolderRefusal.TooLarge:
                        failed = FileMessages.TooLarge;
                        break;
                    case FolderRefusal.Disk:
                        failed = FileMessages.Disk;
                        break;
                    default:
                        try
                        {
                            var stream = new FileStream(arriving!, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                            _in = new Incoming(transfer, size, sha, final!, arriving!, stream, folder.FellBackFrom, folder);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                        {
                            Log.Warning("Direct", $"A file of a folder from {Who} could not be written: {ex.Message}");
                            failed = FileMessages.Disk;
                        }

                        break;
                }
            }

            if (broken is null && failed is not null)
            {
                DropFolderIn(); // all or nothing; what of it is still on the way is dropped
                ended = EndArriving(folderId, ArrivingState.Failed);
            }
        }

        Report(ended);

        if (broken is not null)
        {
            Break(broken);
        }
        else if (failed is not null)
        {
            Log.Warning("Direct", $"A folder from {Who} was not kept: a file of it was refused ({failed})");
            Say("failed", folderId!, failed);
        }
    }

    private void OnFolderDone(string? transfer)
    {
        FolderReceive? folder;
        bool dropped;
        bool busy;
        lock (_lock)
        {
            folder = _folderIn is { } open && open.Id == transfer ? open : null;
            busy = _in is not null;
            dropped = folder is null && _droppingFolder is not null && _droppingFolder == transfer;
            if (dropped)
            {
                _droppingFolder = null; // all of it came
            }

            if (folder is not null && !busy)
            {
                _folderIn = null;
            }
        }

        if (dropped)
        {
            return;
        }

        if (folder is null || busy)
        {
            Break(folder is null ? "a folder-done without its folder" : "a folder-done before its last file ended");
            return;
        }

        string? final = null;
        string? reason = null;
        try
        {
            final = folder.Finish();
            reason = final is null ? FileMessages.Size : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Direct", $"A folder from {Who} could not be given its name: {ex.Message}");
            reason = FileMessages.Disk;
        }

        if (reason is not null)
        {
            folder.Remove();
            Log.Warning("Direct", $"A folder from {Who} was not kept: {reason} ({folder.Arrived} of {folder.Files} files)");
            Say("failed", folder.Id, reason);
            Report(Ending(folder.Id, ArrivingState.Failed));
            return;
        }

        Log.Info("Direct", $"Received the folder \"{Path.GetFileName(final)}\" ({folder.Files} files, {folder.Size} bytes) from {Who} directly{(folder.AllMarked ? string.Empty : ", not all marked as downloaded")}");
        Say("received", folder.Id);
        Report(Ending(folder.Id, ArrivingState.Done));
        _inbox!.DeliveredFolder(final!, folder.Files, PeerId, folder.AllMarked, folder.FellBackFrom);
    }

    /// <summary>The other PC broke the protocol: the connection closes, and with it what was arriving.</summary>
    private void Break(string what)
    {
        Log.Warning("Direct", $"The connection to {Who} is closed: it sent {what}");
        _peer.Close(DirectEnd.BrokeRules);
        OnClosed(); // at once, whatever the link's own Closed does
    }

    private void OnClosed()
    {
        Outgoing? outgoing;
        Arriving? ended;
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;

            // Only what was still arriving failed: a file or folder whose end was being delivered says so itself.
            ended = _in is not null || _folderIn is not null ? EndArriving(null, ArrivingState.Failed) : null;
            DropIncoming();
            if (_folderIn is { } folder)
            {
                _folderIn = null;
                folder.Remove();
            }

            outgoing = _out;
        }

        Report(ended);
        outgoing?.Stopped.TrySetResult(new Reply("closed", null));
    }

    /// <summary>Under the lock: a file or folder began arriving (plan 45 WP3).</summary>
    private Arriving BeginArriving(string transfer, string name, bool isFolder, int files, long size)
    {
        _arriving = new ArrivingNow(transfer, name, isFolder, files, size) { Reported = Environment.TickCount64 };
        return _arriving.Now(ArrivingState.Running, ++_sequence);
    }

    /// <summary>Under the lock: how far it is, when <see cref="ReportEvery"/> passed since it was last said (or always with <paramref name="force"/>).</summary>
    private Arriving? MovedOn(long bytes, bool force = false)
    {
        if (_arriving is not { } now)
        {
            return null;
        }

        now.Bytes = bytes;
        now.FilesDone = _folderIn?.Arrived ?? 0;
        var tick = Environment.TickCount64;
        if (!force && tick - now.Reported < (long)ReportEvery.TotalMilliseconds)
        {
            return null;
        }

        now.Reported = tick;
        return now.Now(ArrivingState.Running, ++_sequence);
    }

    /// <summary>Under the lock: the file or folder <paramref name="transfer"/> (any with <see langword="null"/>) ended, said once.</summary>
    private Arriving? EndArriving(string? transfer, ArrivingState state)
    {
        if (_arriving is not { } now || (transfer is not null && now.Transfer != transfer))
        {
            return null;
        }

        _arriving = null;
        if (state == ArrivingState.Done)
        {
            now.Bytes = now.Size;
            now.FilesDone = now.Files;
        }

        return now.Now(state, ++_sequence);
    }

    /// <summary><see cref="EndArriving"/> taking the lock.</summary>
    private Arriving? Ending(string transfer, ArrivingState state)
    {
        lock (_lock)
        {
            return EndArriving(transfer, state);
        }
    }

    /// <summary>Outside the lock: tells <see cref="Receiving"/>.</summary>
    private void Report(Arriving? arriving)
    {
        if (arriving is not null)
        {
            Receiving?.Invoke(this, arriving);
        }
    }

    /// <summary>Under the lock: what was arriving is closed and deleted.</summary>
    private void DropIncoming()
    {
        if (_in is { } incoming)
        {
            _in = null;
            incoming.Remove();
            incoming.Hash.Dispose();
        }
    }

    /// <summary>Under the lock: the folder arriving and its file are removed, and what of it is still on the way is dropped.</summary>
    private void DropFolderIn()
    {
        DropIncoming();
        if (_folderIn is { } folder)
        {
            _folderIn = null;
            folder.Remove();
            _droppingFolder = folder.Id;
        }
    }

    private static string? Text(JsonObject message, string key) =>
        message[key] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? (string?)value : null;

    /// <summary>A whole number in the message, or -1.</summary>
    private static long Number(JsonObject message, string key) =>
        message[key] is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<long>(out var number) ? number : -1;

    /// <summary>A folder's file's progress as the folder's: the bytes of the files before it added.</summary>
    private sealed class Offset(IProgress<long> folder, long before) : IProgress<long>
    {
        public void Report(long value) => folder.Report(before + value);
    }

    private sealed record Reply(string Type, string? Reason)
    {
        public static readonly Reply CancelledHere = new("cancel-here", null);
    }

    private sealed class ArrivingNow(string transfer, string name, bool isFolder, int files, long size)
    {
        public string Transfer { get; } = transfer;

        public long Size { get; } = size;

        public int Files { get; } = files;

        public long Bytes { get; set; }

        public int FilesDone { get; set; }

        public long Reported { get; set; }

        public Arriving Now(ArrivingState state, long sequence) => new(Transfer, name, isFolder, Files, FilesDone, Size, Bytes, state, sequence);
    }

    /// <summary>The files of a folder the other PC said it kept, and their bytes (review 70 E3).</summary>
    private sealed class FolderTally(FolderSend folder)
    {
        private readonly object _lock = new();
        private int _files;
        private long _bytes;

        public string Name => folder.Name;

        public int Files
        {
            get
            {
                lock (_lock)
                {
                    return _files;
                }
            }
        }

        public long Bytes
        {
            get
            {
                lock (_lock)
                {
                    return _bytes;
                }
            }
        }

        /// <summary>One more kept there: its number, of the folder's files.</summary>
        public (int Number, int Of) Received(long size)
        {
            lock (_lock)
            {
                _files++;
                _bytes += size;
                return (_files, folder.Files.Count);
            }
        }
    }

    /// <summary>The bytes reported so far, the most of them, passed on.</summary>
    private sealed class Counted(IProgress<long>? inner) : IProgress<long>
    {
        private long _most;

        public long Most => Interlocked.Read(ref _most);

        public void Report(long value)
        {
            long seen;
            while (value > (seen = Interlocked.Read(ref _most)) && Interlocked.CompareExchange(ref _most, value, seen) != seen)
            {
            }

            inner?.Report(value);
        }
    }

    private sealed class Outgoing(string id)
    {
        public string Id { get; } = id;

        public TaskCompletionSource<Reply> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<Reply> Outcome { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<Reply> Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Stopped (closed, cancelled), or the other PC already said how it ended (it failed while the bytes went).</summary>
        public bool IsOver => Stopped.Task.IsCompleted || Outcome.Task.IsCompleted;

        private readonly Dictionary<string, FolderFile> _unanswered = new(StringComparer.Ordinal);
        private long _unansweredBytes;

        /// <summary>A folder's files answered so far, for its log lines (review 70 E3); none for a lone file.</summary>
        public FolderTally? Tally { get; init; }

        /// <summary>A folder's file went: it waits for its <c>received</c>.</summary>
        public void Wait(string id, FolderFile file)
        {
            lock (_unanswered)
            {
                _unanswered[id] = file;
                _unansweredBytes += file.Size;
            }
        }

        /// <summary>A folder's file was answered: which one; null when it is not one of this folder's waiting.</summary>
        public FolderFile? Answered(string id)
        {
            lock (_unanswered)
            {
                if (!_unanswered.Remove(id, out var file))
                {
                    return null;
                }

                _unansweredBytes -= file.Size;
                return file;
            }
        }

        /// <summary>As many files or bytes of a folder are unanswered as may be (review 64 Q4): the next waits.</summary>
        public bool IsFull
        {
            get
            {
                lock (_unanswered)
                {
                    return _unanswered.Count >= FileMessages.MaxUnansweredFiles || (_unanswered.Count > 0 && _unansweredBytes >= FileMessages.MaxUnansweredBytes);
                }
            }
        }
    }

    /// <param name="sha256">A lone file's hash from its <c>file</c>; a folder's file may have none until <c>done</c>.</param>
    /// <param name="folder">The folder it is a file of, if any.</param>
    private sealed class Incoming(string id, long size, string? sha256, string destination, string part, FileStream stream, string? fellBackFrom, FolderReceive? folder = null)
    {
        public string Id { get; } = id;

        public long Size { get; } = size;

        public string? Sha256 { get; } = sha256;

        public FolderReceive? Folder { get; } = folder;

        public string Destination { get; } = destination;

        public string Part { get; } = part;

        public FileStream Stream { get; } = stream;

        public string? FellBackFrom { get; } = fellBackFrom;

        /// <summary>For a plugin: what the sender called it, for the transfers' rows and the log.</summary>
        public string? PluginName { get; init; }

        public IncrementalHash Hash { get; } = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public long Got { get; set; }

        /// <summary>Closed and deleted: nothing of it stays.</summary>
        public void Remove()
        {
            try
            {
                Stream.Dispose();
            }
            catch (IOException)
            {
                // The disk failed under it: deleted all the same below.
            }

            FolderInbox.RemoveArriving(Part);
        }
    }
}
