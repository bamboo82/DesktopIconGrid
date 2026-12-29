using System.Windows.Threading;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Resources;

namespace DesktopIconGrid.Services;

/// <summary>How a mapping stands, for its row, its line in the icon's tooltip and the icon's dot.</summary>
public readonly record struct DriveStanding(string Text, bool IsConnected, bool HasFailed);

/// <summary>
/// The drive list at work (0.20.0 plan 52 WP3): what the window, the icon and the program's start share. Used on the
/// bar's thread; the calls themselves run on <see cref="DriveDesk"/>'s. It keeps how each letter's last try ended and
/// what is behind every letter, and says when either changed.
/// </summary>
public sealed class DriveService
{
    private readonly DriveMappings _mappings;
    private readonly DriveDesk _desk;
    private readonly Action<Notice> _notify;
    private readonly Dictionary<char, DriveResult> _failures = [];
    private readonly HashSet<char> _working = [];
    private readonly DriveRetries _retries;
    private readonly DispatcherTimer _retryTimer;
    private Task _looking = Task.CompletedTask;
    private bool _lookAgain;

    public DriveService(DriveMappings mappings, DriveDesk desk, IAccountMemory accounts, Action<Notice> notify, Dispatcher dispatcher, DriveRetries? retries = null)
    {
        ArgumentNullException.ThrowIfNull(desk);
        ArgumentNullException.ThrowIfNull(dispatcher);
        _mappings = mappings ?? throw new ArgumentNullException(nameof(mappings));
        _desk = desk;
        Accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
        _notify = notify ?? throw new ArgumentNullException(nameof(notify));
        _retries = retries ?? new DriveRetries();
        _retryTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
        _retryTimer.Tick += (_, _) => Retrying = RetryAsync();
        desk.Changed += (_, root) => dispatcher.InvokeAsync(() =>
        {
            RootChanged?.Invoke(this, root);
            _ = RefreshAsync(); // also a call that ended after its time
        });
    }

    public IAccountMemory Accounts { get; }

    public DriveList List => _mappings.Current;

    /// <summary>What is behind each letter as last seen; none before the first look.</summary>
    public IReadOnlyDictionary<char, DriveLook> Looks { get; private set; } = new Dictionary<char, DriveLook>();

    /// <summary>The list, a state or what is behind a letter changed.</summary>
    public event EventHandler? Changed;

    /// <summary>A drive was made or removed: its root (<c>Y:\</c>), for the tiles under it.</summary>
    public event EventHandler<string>? RootChanged;

    /// <summary>A drive was made or removed, or tried to be, or a connected one's entry or password changed: what the elevated helper is told of (plan 53).</summary>
    public event EventHandler? Acted;

    /// <summary>The drives for programs run as administrator, when the program has them to offer (plan 53).</summary>
    public AdminDrives? ForAdministrators { get; set; }

    /// <summary>A drive is being made or removed.</summary>
    public bool IsWorking => _working.Count > 0;

    /// <summary>The last round of drives tried again by themselves (tests).</summary>
    internal Task Retrying { get; private set; } = Task.CompletedTask;

    public void Load() => _mappings.Load();

    /// <summary>Changes this PC's list and writes it; false when it could not be written.</summary>
    public bool Update(Func<DriveList, DriveList> change)
    {
        var before = Connected();
        var written = _mappings.Update(change);
        _retries.Keep(List);
        Changed?.Invoke(this, EventArgs.Empty);
        if (!before.SequenceEqual(Connected())) // an entry without a drive is nothing to the helper (review 76)
        {
            Acted?.Invoke(this, EventArgs.Empty);
        }

        return written;
    }

    private List<(char Letter, string Path)> Connected() => List.Mappings.Where(IsConnected).Select(mapping => (mapping.Letter, mapping.Path)).ToList();

    /// <summary>
    /// The entry was saved (review 76): no drive is made. How its last try ended was the entry's before, so its row starts
    /// again; a drive that is there gets a changed label.
    /// </summary>
    public async Task SavedAsync(DriveMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        _failures.Remove(mapping.Letter);
        Changed?.Invoke(this, EventArgs.Empty);
        if (IsConnected(mapping))
        {
            await _desk.LabelAsync(mapping);
        }
    }

    /// <summary>Remembers the password for the mapping's server and user, tried or not. A connected drive's is news to the elevated helper.</summary>
    public bool Remember(DriveMapping mapping, string password)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        if (DrivePaths.ServerOf(mapping.Path) is not { } server || !Accounts.Remember(server, mapping.User, password))
        {
            return false;
        }

        if (IsConnected(mapping))
        {
            Acted?.Invoke(this, EventArgs.Empty);
        }

        return true;
    }

    public bool IsConnected(DriveMapping mapping) => StateOf(mapping) == DriveStateKind.Connected;

    /// <summary>Every mapping's drive is there, and there is at least one.</summary>
    public bool AllConnected => List.Mappings.Count > 0 && List.Mappings.All(IsConnected);

    public DriveStanding Standing(DriveMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        if (_working.Contains(mapping.Letter))
        {
            return new(Strings.Drives_Working, false, false);
        }

        return StateOf(mapping) switch
        {
            DriveStateKind.Connected => new(Strings.Drives_Connected, true, false),
            DriveStateKind.Taken => new(Strings.Drives_Short_LetterTaken, false, true),
            _ when _failures.TryGetValue(mapping.Letter, out var failure) => new(ShortWords(failure.Failure), false, true),
            _ => new(Strings.Drives_NotConnected, false, false),
        };
    }

    /// <summary>The remembered password for the mapping's server, when it is remembered for the mapping's user.</summary>
    public string? RememberedPassword(string? path, string? user) =>
        !string.IsNullOrWhiteSpace(user) && DrivePaths.ServerOf(path) is { } server && Accounts.Find(server) is { } account
        && string.Equals(account.User, user.Trim(), StringComparison.OrdinalIgnoreCase)
            ? account.Password
            : null;

    /// <summary>Makes the mapping's drive, with <paramref name="password"/> or the remembered one. Without either, a named user is not tried.</summary>
    /// <param name="byUser">
    /// The user asked for it just now: a remembered password the server refuses is forgotten then, and they are there to enter it
    /// again. Not at the start or a retry (review 77): a server still starting may refuse a good one once.
    /// </param>
    public async Task<DriveResult> ConnectAsync(DriveMapping mapping, string? password = null, bool byUser = false)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        string? remembered = null;
        if (mapping.Kind == DriveKind.Network && mapping.User.Length > 0 && !IsConnected(mapping))
        {
            password ??= remembered = RememberedPassword(mapping.Path, mapping.User);
            if (password is null)
            {
                return Ended(mapping, new DriveResult(DriveFailure.PasswordNeeded));
            }
        }

        var result = await WorkAsync(mapping, () => _desk.ConnectAsync(mapping, password));
        if (byUser && result.Failure == DriveFailure.WrongAccount && remembered is not null && DrivePaths.ServerOf(mapping.Path) is { } server
            && RememberedPassword(mapping.Path, mapping.User) == remembered // not one saved while the call ran
            && Accounts.Forget(server))
        {
            result = result with { Failure = DriveFailure.PasswordForgotten };
        }

        if (result.Ok && !_isRetrying)
        {
            _retries.Forget(mapping.Letter); // the user's own doing: nothing to tell later
        }

        return Ended(mapping, result);
    }

    /// <summary>Removes the mapping's drive. How it ended is the caller's to say: the drive is still there when it failed.</summary>
    public async Task<DriveResult> DisconnectAsync(DriveMapping mapping, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        _failures.Remove(mapping.Letter);
        _retries.Forget(mapping.Letter);
        return await WorkAsync(mapping, () => _desk.DisconnectAsync(mapping, force));
    }

    /// <summary>At the program's start (the window's first box), one after another; what fails gives a notice (its second).</summary>
    public async Task StartAsync()
    {
        await RefreshAsync();
        if (!List.CreateAtStart)
        {
            return;
        }

        foreach (var mapping in List.Mappings.Where(mapping => mapping.ConnectAtStart).ToList())
        {
            var began = _retries.Now;
            var result = await ConnectAsync(mapping);
            if (!result.Ok)
            {
                _retries.Failed(mapping, result, List.NotifyFailures, began);
                _retries.Keep(List); // it may have been changed while the call ran
            }

            if (!result.Ok && List.NotifyFailures)
            {
                _notify(FailedNotice(mapping, result));
            }
        }

        SetRetryTimer();
    }

    /// <summary>The network changed: drives that failed at start for want of it are tried again in a moment (review 72 F2).</summary>
    public void NetworkChanged()
    {
        _retries.NetworkChanged();
        SetRetryTimer();
    }

    private bool _isRetrying;

    private void SetRetryTimer()
    {
        _retryTimer.Stop();
        if (!_isRetrying && _retries.Next is { } next)
        {
            var wait = next - _retries.Now;
            _retryTimer.Interval = wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
            _retryTimer.Start();
        }
    }

    private async Task RetryAsync()
    {
        _retryTimer.Stop();
        if (_isRetrying)
        {
            return;
        }

        _isRetrying = true;
        try
        {
            foreach (var mapping in _retries.TakeDue())
            {
                if (IsConnected(mapping))
                {
                    _retries.Forget(mapping.Letter); // there already, by a late answer or other software
                    continue;
                }

                if (_working.Contains(mapping.Letter) || !_retries.Letters.Contains(mapping.Letter))
                {
                    continue; // the user is at it, or ended it while the one before was tried
                }

                var result = await ConnectAsync(mapping);
                if (_retries.Ended(mapping, result))
                {
                    _notify(new Notice(Strings.Special_Drives_Name, string.Format(Strings.Drives_ConnectedNotice, mapping.Drive), NoticeKind.Information, NoticeTarget.Drives, mapping.Letter.ToString()));
                }
            }
        }
        finally
        {
            _isRetrying = false;
            SetRetryTimer();
        }
    }

    /// <summary>The icon's 全部連線: what fails says so whatever the boxes, since the user asked just now.</summary>
    public async Task ConnectAllAsync()
    {
        foreach (var mapping in List.Mappings.ToList())
        {
            var result = await ConnectAsync(mapping, byUser: true);
            if (!result.Ok)
            {
                _notify(FailedNotice(mapping, result));
            }
        }
    }

    /// <summary>The icon's 全部中斷連線: never by force; a drive with open files stays, and its notice leads to the window, which asks.</summary>
    public async Task DisconnectAllAsync()
    {
        foreach (var mapping in List.Mappings.Where(IsConnected).ToList())
        {
            var result = await DisconnectAsync(mapping);
            if (!result.Ok)
            {
                _notify(FailedNotice(mapping, result, Strings.Drives_StillConnected));
            }
        }
    }

    /// <summary>Looks at every letter again; asked for while a look runs, once more after it.</summary>
    public Task RefreshAsync()
    {
        if (!_looking.IsCompleted)
        {
            _lookAgain = true;
            return _looking;
        }

        return _looking = LookAsync();
    }

    private async Task LookAsync()
    {
        do
        {
            _lookAgain = false;
            if (await _desk.LookAsync() is { } looks)
            {
                Looks = looks;
            }
        }
        while (_lookAgain);

        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal static Notice FailedNotice(DriveMapping mapping, DriveResult result, string? words = null) =>
        new(Strings.Special_Drives_Name, string.Format(words ?? Strings.Drives_FailedNotice, mapping.Drive, result.Words), NoticeKind.Warning, NoticeTarget.Drives, mapping.Letter.ToString());

    internal static string ShortWords(DriveFailure failure) => failure switch
    {
        DriveFailure.NotFound => Strings.Drives_Short_NotFound,
        DriveFailure.WrongAccount or DriveFailure.PasswordForgotten => Strings.Drives_Short_WrongAccount,
        DriveFailure.Denied => Strings.Drives_Short_Denied,
        DriveFailure.LetterTaken => Strings.Drives_Short_LetterTaken,
        DriveFailure.OtherAccount => Strings.Drives_Short_OtherAccount,
        DriveFailure.NoNetwork => Strings.Drives_Short_NoNetwork,
        DriveFailure.NoFolder => Strings.Drives_Short_NoFolder,
        DriveFailure.NoAnswer => Strings.Drives_Short_NoAnswer,
        DriveFailure.PasswordNeeded => Strings.Drives_Short_PasswordNeeded,
        _ => Strings.Drives_Short_Other,
    };

    private DriveStateKind StateOf(DriveMapping mapping) => DriveState.Of(mapping, Looks.GetValueOrDefault(mapping.Letter)).Kind;

    private DriveResult Ended(DriveMapping mapping, DriveResult result)
    {
        if (result.Ok)
        {
            _failures.Remove(mapping.Letter);
        }
        else
        {
            _failures[mapping.Letter] = result;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return result;
    }

    private async Task<DriveResult> WorkAsync(DriveMapping mapping, Func<Task<DriveResult>> call)
    {
        _working.Add(mapping.Letter);
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            return await call();
        }
        finally
        {
            await RefreshAsync(); // what is there now, before the word "working" goes
            _working.Remove(mapping.Letter);
            Changed?.Invoke(this, EventArgs.Empty);
            Acted?.Invoke(this, EventArgs.Empty);
        }
    }
}
