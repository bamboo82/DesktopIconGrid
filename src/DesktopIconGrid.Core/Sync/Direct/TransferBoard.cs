namespace DesktopIconGrid.Core.Sync.Direct;

/// <summary>Which way a transfer goes (0.20.0 plan 45 WP3).</summary>
public enum TransferDirection
{
    Sending,
    Receiving,
}

/// <summary>A row of the Transfers window: a file or folder going to or coming from another PC (0.20.0 plan 45 WP3).</summary>
public sealed class TransferRow
{
    private readonly Queue<(DateTimeOffset At, long Bytes)> _samples = new();

    internal TransferRow(string key, TransferDirection direction, string name, string peer, bool isFolder, int files, long size, DateTimeOffset now, Action? cancel)
    {
        Key = key;
        Direction = direction;
        Name = name;
        Peer = peer;
        IsFolder = isFolder;
        Files = files;
        Size = size;
        Started = now;
        Cancel = cancel;
        _samples.Enqueue((now, 0));
    }

    public string Key { get; }

    public TransferDirection Direction { get; }

    /// <summary>The file's or folder's name.</summary>
    public string Name { get; }

    /// <summary>The other PC's name, as the notices say it.</summary>
    public string Peer { get; }

    public bool IsFolder { get; }

    /// <summary>A folder's files; 1 for a file.</summary>
    public int Files { get; }

    public int FilesDone { get; internal set; }

    public long Size { get; }

    public long Bytes { get; internal set; }

    public TransferState State { get; internal set; } = TransferState.Running;

    public DateTimeOffset Started { get; }

    public DateTimeOffset? Ended { get; internal set; }

    /// <summary>Gives up this file or folder alone; none once it ended.</summary>
    internal Action? Cancel { get; set; }

    /// <summary>The last <see cref="Arriving.Sequence"/> taken for it (receiving rows).</summary>
    internal long Sequence { get; set; } = -1;

    /// <summary>How far, in whole percent; an empty file or folder that is running is at 0.</summary>
    public int Percent => State == TransferState.Done ? 100 : Size <= 0 ? 0 : (int)Math.Min(100, Bytes * 100 / Size);

    /// <summary>
    /// The bytes a second measured over the last <see cref="TransferBoard.RateSpan"/> (at least
    /// <see cref="TransferBoard.RateAfter"/> of it): what went, not what is promised; none before, and none once it ended.
    /// </summary>
    public double? Rate { get; private set; }

    /// <summary>What is left at <see cref="Rate"/>, rounded up to a whole second; none without a rate.</summary>
    public TimeSpan? Left => Rate is > 0 and var rate && State == TransferState.Running
        ? TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0, Size - Bytes) / rate))
        : null;

    internal void Measure(DateTimeOffset now)
    {
        if (State != TransferState.Running)
        {
            Rate = null;
            return;
        }

        if (_samples.Count == 0 || _samples.Last().Bytes != Bytes || now - _samples.Last().At >= TimeSpan.FromSeconds(1))
        {
            _samples.Enqueue((now, Bytes));
        }

        while (_samples.Count > 2 && now - _samples.Peek().At > TransferBoard.RateSpan)
        {
            _samples.Dequeue();
        }

        var (at, bytes) = _samples.Peek();
        var span = now - at;
        Rate = span >= TransferBoard.RateAfter && Bytes >= bytes ? (Bytes - bytes) / span.TotalSeconds : null;
    }
}

/// <summary>How a transfer stands.</summary>
public enum TransferState
{
    Running,
    Done,
    Cancelled,
    Failed,
}

/// <summary>
/// What the Transfers window shows and when (0.20.0 plan 45 WP3), without a window: rows in the order they began; it is to
/// be shown once a transfer has run <see cref="ShowAfter"/> and has not ended, and until <see cref="KeepEnded"/> after
/// the last row ended, each ended row showing how it ended for that long; the window's ✕ (<see cref="Dismiss"/>) hides it
/// until every row went and a new one begins. Used on one thread.
/// </summary>
public sealed class TransferBoard
{
    public static readonly TimeSpan ShowAfter = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan KeepEnded = TimeSpan.FromSeconds(3);

    /// <summary>The span the rate is measured over.</summary>
    public static readonly TimeSpan RateSpan = TimeSpan.FromSeconds(5);

    /// <summary>The least span a rate is said for.</summary>
    public static readonly TimeSpan RateAfter = TimeSpan.FromSeconds(1);

    private readonly List<TransferRow> _rows = [];
    private bool _shown;
    private bool _dismissed;

    /// <summary>The rows to show now, in the order they began: running ones, and ended ones for <see cref="KeepEnded"/>.</summary>
    public IReadOnlyList<TransferRow> Rows => _rows;

    /// <summary>Whether any row is still running.</summary>
    public bool IsRunning => _rows.Any(row => row.State == TransferState.Running);

    /// <summary>Whether the window was closed with its ✕ and stays hidden until every row went.</summary>
    public bool IsDismissed => _dismissed;

    /// <summary>A sending row began; <paramref name="cancel"/> gives up this one alone.</summary>
    public TransferRow Begin(string key, TransferDirection direction, string name, string peer, bool isFolder, int files, long size, DateTimeOffset now, Action? cancel)
    {
        ArgumentNullException.ThrowIfNull(key);
        Tick(now);
        _rows.RemoveAll(row => row.Key == key);
        var row = new TransferRow(key, direction, name, peer, isFolder, Math.Max(1, files), Math.Max(0, size), now, cancel);
        _rows.Add(row);
        return row;
    }

    /// <summary>How far a row is; nothing for one that ended or is not here.</summary>
    public void Progress(string key, long bytes, int filesDone, DateTimeOffset now)
    {
        if (Find(key) is { State: TransferState.Running } row)
        {
            row.Bytes = Math.Clamp(bytes, row.Bytes, Math.Max(row.Bytes, row.Size));
            row.FilesDone = Math.Clamp(filesDone, row.FilesDone, row.Files);
            row.Measure(now);
        }
    }

    /// <summary>A row ended; one that ended already keeps how it ended.</summary>
    public void End(string key, TransferState state, DateTimeOffset now)
    {
        if (Find(key) is { State: TransferState.Running } row && state != TransferState.Running)
        {
            Close(row, state, now);
        }
    }

    /// <summary>
    /// A file or folder arriving from <paramref name="peer"/> as <see cref="FileTransfers.Receiving"/> says it: begun, moved
    /// on or ended, never taking one older than the last taken (they can come out of their order). One that ended before
    /// its beginning was seen keeps its end.
    /// </summary>
    public void Take(string peerId, string peer, Arriving arriving, DateTimeOffset now, Action<string>? cancel = null)
    {
        ArgumentNullException.ThrowIfNull(arriving);
        var key = KeyOf(peerId, arriving.Transfer);
        var row = Find(key);
        if (row is not null && arriving.Sequence <= row.Sequence)
        {
            return;
        }

        if (row is null)
        {
            Tick(now);
            row = new TransferRow(key, TransferDirection.Receiving, arriving.Name, peer, arriving.IsFolder, Math.Max(1, arriving.Files), Math.Max(0, arriving.Size), now,
                cancel is null ? null : () => cancel(arriving.Transfer));
            _rows.Add(row);
        }

        row.Sequence = arriving.Sequence;
        if (row.State != TransferState.Running)
        {
            return;
        }

        row.Bytes = Math.Clamp(arriving.Bytes, 0, row.Size);
        row.FilesDone = Math.Clamp(arriving.FilesDone, 0, row.Files);
        if (arriving.State == ArrivingState.Running)
        {
            row.Measure(now);
            return;
        }

        Close(row, arriving.State switch
        {
            ArrivingState.Done => TransferState.Done,
            ArrivingState.Cancelled => TransferState.Cancelled,
            _ => TransferState.Failed,
        }, now);
    }

    /// <summary>The key of a receiving row.</summary>
    public static string KeyOf(string peerId, string transfer) => $"in:{peerId}:{transfer}";

    /// <summary>The ✕ on a running row: its own transfer is given up (its end comes as it ends).</summary>
    public void CancelRow(string key)
    {
        if (Find(key) is { State: TransferState.Running, Cancel: { } cancel })
        {
            cancel();
        }
    }

    /// <summary>The window's ✕: hidden until every row went and a new one begins; the transfers go on.</summary>
    public void Dismiss() => _dismissed = true;

    /// <summary>
    /// Takes away the rows that ended <see cref="KeepEnded"/> ago or more, measures the rates, and says whether the window
    /// is to be shown now.
    /// </summary>
    public bool Tick(DateTimeOffset now)
    {
        _rows.RemoveAll(row => row.Ended is { } ended && now - ended >= KeepEnded);
        foreach (var row in _rows)
        {
            row.Measure(now);
        }

        if (_rows.Count == 0)
        {
            _shown = false;
            _dismissed = false; // the next transfer shows again
            return false;
        }

        if (!_shown && _rows.Any(row => row.State == TransferState.Running && now - row.Started >= ShowAfter))
        {
            _shown = true;
        }

        return _shown && !_dismissed;
    }

    /// <summary>When something shown changes next without a new message: a row reaching its 2 s, or its 3 s after it ended.</summary>
    public DateTimeOffset? NextChange(DateTimeOffset now)
    {
        DateTimeOffset? next = null;
        foreach (var row in _rows)
        {
            var at = row.Ended is { } ended ? ended + KeepEnded : !_shown ? row.Started + ShowAfter : (DateTimeOffset?)null;
            if (at is { } when && when > now && (next is null || when < next))
            {
                next = when;
            }
        }

        return next;
    }

    private TransferRow? Find(string key) => _rows.FirstOrDefault(row => row.Key == key);

    private static void Close(TransferRow row, TransferState state, DateTimeOffset now)
    {
        row.State = state;
        row.Ended = now;
        row.Cancel = null;
        row.Measure(now);
        if (state == TransferState.Done)
        {
            row.Bytes = row.Size;
            row.FilesDone = row.Files;
        }
    }
}
