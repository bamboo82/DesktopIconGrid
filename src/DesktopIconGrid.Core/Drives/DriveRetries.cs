namespace DesktopIconGrid.Core.Drives;

/// <summary>
/// Which network drives that failed at the program's start are tried again by themselves, and when (0.20.0 review 72 F2):
/// a laptop that starts before its Wi-Fi. Only where the server was not reached; what a person has to put right (the
/// account, access, the letter) never. A try follows a change of the network, <see cref="AfterChange"/> after its last
/// event, at most every <see cref="Every"/> for each drive and <see cref="Most"/> times. Used on one thread.
/// </summary>
public sealed class DriveRetries(Func<DateTimeOffset>? clock = null, TimeSpan? afterChange = null)
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(60);
    public const int Most = 10;

    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Dictionary<char, Waiting> _waiting = [];
    private DateTimeOffset? _changed;

    public TimeSpan AfterChange { get; } = afterChange ?? TimeSpan.FromSeconds(5);

    public DateTimeOffset Now => _clock();

    /// <summary>The letters that wait for a change of the network, or for their time.</summary>
    public IReadOnlyCollection<char> Letters => _waiting.Keys;

    /// <summary>The server was not reached: not found, no network, or no answer in time.</summary>
    public static bool IsRetried(DriveMapping mapping, DriveFailure failure)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        return mapping.Kind == DriveKind.Network && failure is DriveFailure.NotFound or DriveFailure.NoNetwork or DriveFailure.NoAnswer;
    }

    /// <summary>
    /// A drive failed at the program's start. A change of the network since <paramref name="began"/> counts: the network may
    /// have come while the call was still failing, and no other event would follow.
    /// </summary>
    /// <param name="notified">The user was told of the failure, so is told when it connects.</param>
    public void Failed(DriveMapping mapping, DriveResult result, bool notified, DateTimeOffset began)
    {
        if (IsRetried(mapping, result.Failure))
        {
            _waiting[mapping.Letter] = new Waiting(mapping, notified) { IsDue = _changed >= began };
        }
    }

    /// <summary>An event of the network: the time counts from the last one.</summary>
    public void NetworkChanged()
    {
        _changed = Now;
        foreach (var waiting in _waiting.Values)
        {
            waiting.IsDue = true;
        }
    }

    /// <summary>When the next try is; none while nothing waits or the network has not changed.</summary>
    public DateTimeOffset? Next => _waiting.Values.Where(waiting => waiting.IsDue).Select(TimeOf).Min(time => (DateTimeOffset?)time);

    /// <summary>The drives whose time has come; each is counted as tried.</summary>
    public IReadOnlyList<DriveMapping> TakeDue()
    {
        var now = Now;
        var due = _waiting.Values.Where(waiting => waiting.IsDue && TimeOf(waiting) <= now).ToList();
        foreach (var waiting in due)
        {
            waiting.IsDue = false;
            waiting.Tried = now;
            waiting.Tries++;
        }

        return due.Select(waiting => waiting.Mapping).ToList();
    }

    /// <summary>How a try ended; true when the user is to be told that the drive is there now.</summary>
    public bool Ended(DriveMapping mapping, DriveResult result)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        if (!_waiting.TryGetValue(mapping.Letter, out var waiting) || waiting.Mapping != mapping)
        {
            return false; // changed or taken over by the user meanwhile
        }

        if (result.Ok || !IsRetried(mapping, result.Failure) || waiting.Tries >= Most)
        {
            _waiting.Remove(mapping.Letter);
        }

        return result.Ok && waiting.Notified;
    }

    /// <summary>The user connected or disconnected the drive: it is not tried by itself any more.</summary>
    public void Forget(char letter) => _waiting.Remove(letter);

    /// <summary>The list changed: only entries still as they were wait on, and none while drives are not made at start.</summary>
    public void Keep(DriveList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        foreach (var waiting in _waiting.Values.Where(waiting => !list.CreateAtStart || list.Find(waiting.Mapping.Letter) != waiting.Mapping).ToList())
        {
            _waiting.Remove(waiting.Mapping.Letter);
        }
    }

    private DateTimeOffset TimeOf(Waiting waiting)
    {
        var settled = (_changed ?? DateTimeOffset.MinValue) + AfterChange;
        return waiting.Tried + Every is { } again && again > settled ? again : settled;
    }

    private sealed class Waiting(DriveMapping mapping, bool notified)
    {
        public DriveMapping Mapping { get; } = mapping;

        public bool Notified { get; } = notified;

        public bool IsDue { get; set; }

        public DateTimeOffset? Tried { get; set; }

        public int Tries { get; set; }
    }
}
