namespace DesktopIconGrid.Core.Launching;

/// <summary>
/// Looks at the roots of slow storage (0.20.0 plan 45 WP4): a network, removable or optical drive's <c>E:\</c>, or a
/// share's <c>\\server\share\</c>. A look runs on a thread of its own, never the caller's: whether the root answers, then
/// whether each path asked under it is there. It is given <see cref="LookTime"/>; one that does not answer in time
/// counts as not reachable, and no new look of that root starts while it still hangs. When such a look returns at last
/// with the root there, what it found is taken and <see cref="Changed"/> says so (review 67 B1: a NAS or a disk waking
/// from sleep often answers after 3–10 s); a late "not there" or a late failure changes nothing. A root is looked at
/// again at most once in <see cref="Every"/>, unless a click asks or the network's addresses changed
/// (<see cref="MakeDue"/>). Until a root's first look ended nothing under it is said (<see cref="StateOf"/> gives none).
/// </summary>
public sealed class RootLooks
{
    public static readonly TimeSpan DefaultLookTime = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private readonly Func<string, bool> _rootThere;
    private readonly Func<string, bool> _pathThere;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _lock = new();
    private readonly Dictionary<string, Root> _roots = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="rootThere">Whether the root answers (I/O that may hang); by default whether it is a folder.</param>
    /// <param name="pathThere">Whether a path under an answering root is there; by default a file or a folder.</param>
    /// <param name="clock">Now, for the minute between looks.</param>
    /// <param name="lookTime">How long a look is given; <see cref="DefaultLookTime"/> unless a test says otherwise.</param>
    public RootLooks(Func<string, bool>? rootThere = null, Func<string, bool>? pathThere = null, Func<DateTimeOffset>? clock = null, TimeSpan? lookTime = null)
    {
        _rootThere = rootThere ?? Directory.Exists;
        _pathThere = pathThere ?? (path => File.Exists(path) || Directory.Exists(path));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        LookTime = lookTime ?? DefaultLookTime;
    }

    /// <summary>How long a look is given before it counts as not reachable.</summary>
    public TimeSpan LookTime { get; }

    /// <summary>How many looks were started, all roots together (tests).</summary>
    public int Started { get; private set; }

    /// <summary>
    /// A look that ran out of its time returned with its root there, and what it found is now what <see cref="StateOf"/>
    /// says (the root, once per such look). Raised on the look's thread, outside the lock: a bar sets the marks of the
    /// tiles under that root again on its own thread. Not raised for a look that answered in time: its caller of
    /// <see cref="LookAsync"/> does that.
    /// </summary>
    public event EventHandler<string>? Changed;

    /// <summary>
    /// What the last look of <paramref name="root"/> said of <paramref name="path"/>, without any I/O: none until a look
    /// ended or for a path it was not asked about; not reachable for a root that did not answer in time; missing for a
    /// path that was not there.
    /// </summary>
    public MissingState StateOf(string root, string path)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(path);
        lock (_lock)
        {
            if (!_roots.TryGetValue(root, out var entry) || entry.Reachable is not { } reachable)
            {
                return MissingState.None;
            }

            if (!reachable)
            {
                return MissingState.NoReach(root);
            }

            return entry.Paths.TryGetValue(path, out var there) && !there ? MissingState.Gone : MissingState.None;
        }
    }

    /// <summary>Whether the last look of <paramref name="root"/> was asked about <paramref name="path"/>.</summary>
    public bool Knows(string root, string path)
    {
        lock (_lock)
        {
            return _roots.TryGetValue(root, out var entry) && entry.Reachable is not null
                && (entry.Reachable == false || entry.Paths.ContainsKey(path));
        }
    }

    /// <summary>Whether a look of <paramref name="root"/> started and has not returned (a hanging one included).</summary>
    public bool IsLooking(string root)
    {
        lock (_lock)
        {
            return _roots.TryGetValue(root, out var entry) && entry.Running is not null;
        }
    }

    /// <summary>
    /// The root's drive went (its letter has no drive behind it now): what its looks found is forgotten, so the next
    /// look, when the drive is back, goes at once. A look that still hangs keeps the root from a new one.
    /// </summary>
    public void Forget(string root)
    {
        lock (_lock)
        {
            if (_roots.TryGetValue(root, out var entry))
            {
                entry.Reachable = null;
                entry.Paths = new(StringComparer.OrdinalIgnoreCase);
                entry.LastStart = null;
                entry.Forgotten++; // a look still hanging answers of the drive before: its late answer is not taken
            }
        }
    }

    /// <summary>The network's addresses changed: every root may be looked at again at its next chance.</summary>
    public void MakeDue()
    {
        lock (_lock)
        {
            foreach (var entry in _roots.Values)
            {
                entry.Due = true;
            }
        }
    }

    /// <summary>
    /// Starts a look of each root in <paramref name="wanted"/> that may be looked at now (none running; never looked at,
    /// made due, asked with <paramref name="force"/> (a click), or its last look a minute ago or more), about the paths
    /// asked under it. Completes when each look of these roots, new or already running, ended or ran out of its time,
    /// so <see cref="StateOf"/> then says what there is to say. Never waits for a look that hangs past its time.
    /// </summary>
    public Task LookAsync(IEnumerable<(string Root, string Path)> wanted, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        var waits = new List<Task>();
        var now = _clock();
        lock (_lock)
        {
            foreach (var group in wanted.GroupBy(entry => entry.Root, StringComparer.OrdinalIgnoreCase))
            {
                if (!_roots.TryGetValue(group.Key, out var entry))
                {
                    _roots[group.Key] = entry = new Root();
                }

                if (entry.Running is not null)
                {
                    if (entry.Timed is { IsCompleted: false } timed)
                    {
                        waits.Add(timed); // within its time: its answer is worth the wait
                    }

                    continue;
                }

                var due = force || entry.Due || entry.LastStart is not { } last || now - last >= Every || last > now;
                if (!due)
                {
                    continue;
                }

                waits.Add(Start(group.Key, entry, group.Select(item => item.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), now));
            }
        }

        return Task.WhenAll(waits);
    }

    private Task Start(string root, Root entry, List<string> paths, DateTimeOffset now)
    {
        Started++;
        entry.LastStart = now;
        entry.Due = false;
        var look = Task.Factory.StartNew(
            () =>
            {
                try
                {
                    if (!_rootThere(root))
                    {
                        return ((bool There, Dictionary<string, bool>? Paths))(false, null);
                    }

                    var answers = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                    foreach (var path in paths)
                    {
                        answers[path] = _pathThere(path);
                    }

                    return (true, answers);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    return (false, null); // a root that refuses or fails a look is not reachable
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning, // its own thread: one that hangs on a dead share holds nothing else up
            TaskScheduler.Default);
        entry.Running = look;
        var timed = WaitAsync(root, entry, look, entry.Forgotten);
        entry.Timed = timed;
        return timed;
    }

    private async Task WaitAsync(string root, Root entry, Task<(bool There, Dictionary<string, bool>? Paths)> look, int forgotten)
    {
        var inTime = await Task.WhenAny(look, Task.Delay(LookTime)).ConfigureAwait(false) == look;
        if (inTime)
        {
            _ = look.Exception; // a look that failed otherwise than by I/O: read here, so it never reaches the finaliser
        }

        lock (_lock)
        {
            if (inTime && look.IsCompletedSuccessfully)
            {
                entry.Reachable = look.Result.There;
                entry.Paths = look.Result.Paths ?? new(StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                entry.Reachable = false; // no answer in time (or the look failed): not reachable
                entry.Paths = new(StringComparer.OrdinalIgnoreCase);
            }

            if (inTime)
            {
                entry.Running = null;
            }
        }

        if (!inTime)
        {
            // It still hangs: no new look of this root starts until it returns. If it then says the root is there, what
            // it found is taken (review 67 B1), unless the root's drive went meanwhile (Forget); anything else changes
            // nothing.
            _ = look.ContinueWith(
                ended =>
                {
                    _ = ended.Exception; // review 67 B2: a late failure is read, so it never reaches the finaliser
                    var taken = false;
                    lock (_lock)
                    {
                        if (ReferenceEquals(entry.Running, look))
                        {
                            entry.Running = null;
                            if (look.IsCompletedSuccessfully && look.Result.There && entry.Forgotten == forgotten)
                            {
                                entry.Reachable = true;
                                entry.Paths = look.Result.Paths ?? new(StringComparer.OrdinalIgnoreCase);
                                taken = true;
                            }
                        }
                    }

                    if (taken)
                    {
                        Changed?.Invoke(this, root);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private sealed class Root
    {
        public bool? Reachable { get; set; }

        public Dictionary<string, bool> Paths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public DateTimeOffset? LastStart { get; set; }

        public bool Due { get; set; }

        public Task? Running { get; set; }

        public Task? Timed { get; set; }

        /// <summary>How many times the root's drive went (<see cref="Forget"/>), so a late answer knows it is stale.</summary>
        public int Forgotten { get; set; }
    }
}
