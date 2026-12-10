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
}

/// <param name="Reason">For <see cref="FileSendOutcome.Refused"/> and <see cref="FileSendOutcome.Failed"/>: the other PC's word when
/// <paramref name="FromThere"/>, which is that PC's text and shown only when it is one of <see cref="FileMessages"/>' own
/// (review 59 S2); else this PC's own read error.</param>
public sealed record FileSendResult(FileSendOutcome Outcome, string? Reason = null, bool FromThere = false);

/// <summary>
/// The file messages on the channel (0.19.0 plan 44 WP4), all JSON text but the bytes: <c>file</c> (<c>transfer</c>,
/// <c>name</c>, <c>size</c>, <c>sha256</c>) → <c>accept</c> or <c>refuse</c> (<c>reason</c>) → the bytes, as binary
/// messages of at most <see cref="ChunkSize"/> → <c>done</c> → <c>received</c> or <c>failed</c> (<c>reason</c>);
/// <c>cancel</c> from either side.
/// </summary>
public static class FileMessages
{
    /// <summary>The most bytes in one binary message.</summary>
    public const int ChunkSize = 16 * 1024;

    /// <summary>The sender holds back while the channel has more than this waiting to go.</summary>
    public const long HoldBackAbove = 1024 * 1024;

    /// <summary>The longest file message read: a file message with a long name is under a kilobyte.</summary>
    public const int MaxTextLength = 4096;

    /// <summary>The longest name accepted, as Windows allows one name in a path.</summary>
    public const int MaxNameLength = 255;

    public const string Off = "off";
    public const string TooLarge = "too-large";
    public const string NoRoom = "no-room";
    public const string Bad = "bad";
    public const string Disk = "disk";
    public const string Hash = "hash";
    public const string Size = "size";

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
/// file before the first ended close the connection.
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
    private string? _dropping;
    private bool _closed;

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

    /// <summary>A file is arriving from the other PC now.</summary>
    public bool IsReceiving
    {
        get
        {
            lock (_lock)
            {
                return _in is not null;
            }
        }
    }

    /// <summary>
    /// Sends <paramref name="path"/> after the files sent before it; <paramref name="progress"/> gets the bytes gone so
    /// far. Never throws: the result says how it ended.
    /// </summary>
    public Task<FileSendResult> SendAsync(string path, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        lock (_lock)
        {
            var mine = _tail.ContinueWith(_ => SendOneAsync(path, progress, cancellationToken), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            _tail = mine;
            return mine;
        }
    }

    /// <summary>Gives up the file arriving now: its <c>.part</c> is deleted and the sender is told.</summary>
    public void CancelIncoming()
    {
        string? id;
        lock (_lock)
        {
            id = _in?.Id;
            if (id is null)
            {
                return;
            }

            DropIncoming();
            _dropping = id; // its bytes still on the way are dropped
        }

        AppLog.Default.Info("Direct", $"A file from {PeerId} was cancelled here");
        Say("cancel", id);
    }

    public void Dispose() => OnClosed();

    private async Task<FileSendResult> SendOneAsync(string path, IProgress<long>? progress, CancellationToken cancellationToken)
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
            var file = new JsonObject { ["type"] = "file", ["transfer"] = outgoing.Id, ["name"] = Path.GetFileName(path), ["size"] = size, ["sha256"] = sha };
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
            AppLog.Default.Debug("Direct", $"A file message to {PeerId} could not be sent: {ex.Message}");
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
            AppLog.Default.Debug("Direct", $"A file's bytes to {PeerId} could not be sent: {ex.Message}");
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
                OnDone(transfer);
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
                AppLog.Default.Debug("Direct", $"A message \"{type}\" from {PeerId} is not known to this version and is left alone");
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

        if (outgoing is null || outgoing.Id != transfer)
        {
            return; // for a file this side gave up already
        }

        (outcome ? outgoing.Outcome : outgoing.Answer).TrySetResult(reply);
    }

    private void OnCancel(string? transfer)
    {
        Outgoing? outgoing;
        bool incoming;
        lock (_lock)
        {
            outgoing = _out is { } current && current.Id == transfer ? current : null;
            incoming = _in is { } arriving && arriving.Id == transfer;
            if (incoming)
            {
                DropIncoming(); // nothing of it stays; the bytes it sent before the cancel came before it
            }
        }

        outgoing?.Stopped.TrySetResult(new Reply("cancel", null));
        if (incoming)
        {
            AppLog.Default.Info("Direct", $"A file from {PeerId} was cancelled there");
        }
    }

    private void OnFile(JsonObject file, string? transfer)
    {
        if (!FileMessages.IsHex(transfer, 32))
        {
            Break("a file message without a transfer id");
            return;
        }

        var name = Text(file, "name");
        var size = file["size"] is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<long>(out var number) ? number : -1;
        var sha = Text(file, "sha256");
        bool busy;
        lock (_lock)
        {
            busy = _in is not null;
            _dropping = null; // the sender saw the cancel: what follows is this file's
        }

        if (busy)
        {
            Break("a second file before the first ended");
            return;
        }

        if (name is not { Length: > 0 and <= FileMessages.MaxNameLength } || size < 0 || !FileMessages.IsHex(sha, 64))
        {
            Say("refuse", transfer!, FileMessages.Bad);
            return;
        }

        if (_inbox is null || !_inbox.Receives)
        {
            AppLog.Default.Info("Direct", $"A file from {PeerId} was refused: this PC does not take files now");
            Say("refuse", transfer!, FileMessages.Off);
            return;
        }

        if (size > FolderInbox.MaxFileSize)
        {
            Say("refuse", transfer!, FileMessages.TooLarge);
            return;
        }

        var (folder, fellBackFrom) = _inbox.Target();
        var plain = FolderInbox.PlainName(name); // the log sees the name as the disk would (review 59 S5)
        if (_inbox.FreeBytes(folder) is { } free && !FolderInbox.HasRoom(free, size))
        {
            AppLog.Default.Warning("Direct", $"\"{plain}\" ({size} bytes) from {PeerId} was refused: {free} bytes free on the drive of {folder}");
            Say("refuse", transfer!, FileMessages.NoRoom);
            return;
        }

        Incoming incoming;
        try
        {
            Directory.CreateDirectory(folder);
            var destination = FolderInbox.Unique(folder, plain);
            var part = destination + FolderInbox.PartSuffix;
            var stream = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            incoming = new Incoming(transfer!, size, sha!, destination, part, stream, fellBackFrom);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            AppLog.Default.Warning("Direct", $"\"{plain}\" from {PeerId} could not be written in {folder}: {ex.Message}");
            Say("refuse", transfer!, FileMessages.Disk);
            return;
        }

        lock (_lock)
        {
            if (_closed)
            {
                incoming.Remove();
                return;
            }

            _in = incoming;
        }

        Say("accept", transfer!);
    }

    private void OnBytes(byte[] bytes)
    {
        string? failed = null;
        string? broken = null;
        lock (_lock)
        {
            if (bytes.Length > FileMessages.ChunkSize)
            {
                broken = $"a binary message of {bytes.Length} bytes"; // the sender sends 16 KB at most (review 59 S3)
            }
            else if (_in is not { } incoming)
            {
                broken = _dropping is null ? "bytes without a file" : null; // else of a file cancelled or failed here, still on the way
            }
            else if (incoming.Got + bytes.Length > incoming.Size)
            {
                broken = "more bytes than the file message said";
            }
            else
            {
                failed = Write(incoming, bytes);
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
            AppLog.Default.Warning("Direct", $"A file from {PeerId} could not be written: {ex.Message}");
            DropIncoming();
            _dropping = incoming.Id;
            return incoming.Id;
        }
    }

    private void OnDone(string? transfer)
    {
        Incoming? incoming;
        bool dropped;
        lock (_lock)
        {
            incoming = _in is { } arriving && arriving.Id == transfer ? arriving : null;
            dropped = _dropping is not null && _dropping == transfer; // the end of a file cancelled or failed here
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

        string? reason = null;
        var marked = false;
        try
        {
            incoming.Stream.Dispose();
            if (incoming.Got != incoming.Size)
            {
                reason = FileMessages.Size;
            }
            else if (Convert.ToHexStringLower(incoming.Hash.GetHashAndReset()) != incoming.Sha256)
            {
                reason = FileMessages.Hash;
            }
            else
            {
                marked = FolderInbox.Deliver(incoming.Part, incoming.Destination, _inbox!.Mark);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Warning("Direct", $"A file from {PeerId} could not be delivered as {incoming.Destination}: {ex.Message}");
            reason = FileMessages.Disk;
        }
        finally
        {
            incoming.Hash.Dispose();
        }

        if (reason is not null)
        {
            incoming.Remove();
            AppLog.Default.Warning("Direct", $"A file from {PeerId} was not kept: {reason}");
            Say("failed", incoming.Id, reason);
            return;
        }

        AppLog.Default.Info("Direct", $"Received \"{Path.GetFileName(incoming.Destination)}\" ({incoming.Size} bytes) from {PeerId} directly{(marked ? string.Empty : ", not marked as downloaded")}");
        Say("received", incoming.Id);
        _inbox!.Delivered(incoming.Destination, PeerId, marked, incoming.FellBackFrom);
    }

    /// <summary>The other PC broke the protocol: the connection closes, and with it what was arriving.</summary>
    private void Break(string what)
    {
        AppLog.Default.Warning("Direct", $"The connection to {PeerId} is closed: it sent {what}");
        _peer.Close(DirectEnd.BrokeRules);
        OnClosed(); // at once, whatever the link's own Closed does
    }

    private void OnClosed()
    {
        Outgoing? outgoing;
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            DropIncoming();
            outgoing = _out;
        }

        outgoing?.Stopped.TrySetResult(new Reply("closed", null));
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

    private static string? Text(JsonObject message, string key) =>
        message[key] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? (string?)value : null;

    private sealed record Reply(string Type, string? Reason)
    {
        public static readonly Reply CancelledHere = new("cancel-here", null);
    }

    private sealed class Outgoing(string id)
    {
        public string Id { get; } = id;

        public TaskCompletionSource<Reply> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<Reply> Outcome { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<Reply> Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Stopped (closed, cancelled), or the other PC already said how it ended (it failed while the bytes went).</summary>
        public bool IsOver => Stopped.Task.IsCompleted || Outcome.Task.IsCompleted;
    }

    private sealed class Incoming(string id, long size, string sha256, string destination, string part, FileStream stream, string? fellBackFrom)
    {
        public string Id { get; } = id;

        public long Size { get; } = size;

        public string Sha256 { get; } = sha256;

        public string Destination { get; } = destination;

        public string Part { get; } = part;

        public FileStream Stream { get; } = stream;

        public string? FellBackFrom { get; } = fellBackFrom;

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
