using System.Windows.Threading;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Core.Drives.Elevated;
using DesktopIconGrid.Resources;

namespace DesktopIconGrid.Services;

/// <summary>
/// The option 也為以系統管理員身分執行的程式建立磁碟機 (0.20.0 plan 53 WP5, WP7). Whether it is on is read from the registered task
/// itself, never from a stored wish. While it is, the bar writes down which of its drives are connected and starts the task
/// after each of its own changes; the elevated helper makes the same ones. Used on the bar's thread.
/// </summary>
public sealed class AdminDrives
{
    private readonly DriveService _drives;
    private readonly IAdminHelper _helper;
    private readonly DispatcherTimer _soon;
    private readonly TimeSpan _patience;
    private readonly TimeSpan _look;
    private ElevatedTaskCheck _check;
    private ElevatedState _state = ElevatedState.Empty; // of a run in this program's life: an earlier one may be of another sign-in
    private string _problem = string.Empty;
    private bool _isRunning;
    private bool _again;
    private bool _looked;

    /// <param name="settle">How long after a change the task is started: several in a row are one run.</param>
    /// <param name="patience">How long the task's answer is waited for: its own limit is two minutes.</param>
    public AdminDrives(DriveService drives, IAdminHelper helper, Dispatcher dispatcher, TimeSpan? settle = null, TimeSpan? patience = null, TimeSpan? look = null)
    {
        _drives = drives ?? throw new ArgumentNullException(nameof(drives));
        _helper = helper ?? throw new ArgumentNullException(nameof(helper));
        ArgumentNullException.ThrowIfNull(dispatcher);
        _patience = patience ?? TimeSpan.FromSeconds(125);
        _look = look ?? TimeSpan.FromMilliseconds(500);
        _soon = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = settle ?? TimeSpan.FromSeconds(1) };
        _soon.Tick += (_, _) =>
        {
            if (_drives.IsWorking)
            {
                return; // the next tick: a drive is still being made
            }

            _soon.Stop();
            Running = RunAsync();
        };
        _drives.Acted += (_, _) => Request();
    }

    public event EventHandler? Changed;

    /// <summary>The task is there, as registered or not.</summary>
    public bool IsOn => _check.Kind != ElevatedTaskKind.None;

    /// <summary>Windows' question is open, or the helper is at it.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>The box may be used: there is an elevated half and the program that serves it.</summary>
    public bool CanChange => _looked && !IsBusy && _helper.Account == AdminAccount.Administrator && _helper.HasProgram;

    /// <summary>已登錄的是舊版: a click registers this one.</summary>
    public bool CanUpdate => CanChange && _check.Kind == ElevatedTaskKind.OtherVersion && _problem.Length == 0;

    /// <summary>What there is to say under the box; empty when all is as it should be.</summary>
    public string Note => _helper.Account switch
    {
        AdminAccount.BarIsElevated => Strings.Drives_Elevated_BarIs,
        AdminAccount.Standard => Strings.Drives_Elevated_NotAdministrator,
        AdminAccount.OneSession => Strings.Drives_Elevated_NotNeeded,
        _ when _problem.Length > 0 => _problem,
        _ when !_helper.HasProgram => string.Format(Strings.Drives_Elevated_NoProgram, ElevatedNames.Exe),
        _ when _check.Kind == ElevatedTaskKind.Changed => Strings.Drives_Elevated_Changed,
        _ when _check.Kind == ElevatedTaskKind.OtherVersion => string.Format(Strings.Drives_Elevated_Old, _check.Version),
        _ when RanElsewhere => Strings.Drives_Elevated_OtherSession,
        _ when _helper.HasOwnSignIn => Strings.Drives_Elevated_OwnSignIn,
        _ => string.Empty,
    };

    /// <summary>The last start of the task (tests).</summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// The helper's session is not the one this user's elevated programs are in. Microsoft does not say in so many words that
    /// the task gets that one, so it is looked at on each PC.
    /// </summary>
    private bool RanElsewhere => IsStarted && _state is { Finished: > 0, Session.Length: > 0 } && _helper.ElevatedSession is { } session && session != _state.Session;

    /// <summary>The task is one the bar starts.</summary>
    private bool IsStarted => _helper.Account == AdminAccount.Administrator && _check.Kind is ElevatedTaskKind.Current or ElevatedTaskKind.OtherVersion;

    /// <summary>
    /// How the drive stands for programs run as administrator, where that differs from the bar's own; empty where it does not,
    /// while the task is at it, and while the option is off.
    /// </summary>
    public string Words(DriveMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        if (!IsStarted || _isRunning || _soon.IsEnabled || _state.Finished == 0)
        {
            return string.Empty;
        }

        var there = _state.Find(mapping.Letter) is { } drive && DrivePaths.Same(drive.Path, mapping.Path) ? drive : null;
        var isThere = there?.IsThere == true;
        if (isThere == _drives.IsConnected(mapping))
        {
            return string.Empty;
        }

        return string.Format(
            Strings.Drives_Elevated_State,
            isThere ? Strings.Drives_Connected : there is { Failure: not DriveFailure.None } ? DriveService.ShortWords(there.Failure) : Strings.Drives_NotConnected);
    }

    /// <summary>Reads the task, off this thread.</summary>
    public async Task RefreshAsync()
    {
        if (_helper.Account == AdminAccount.Administrator)
        {
            _check = await Task.Run(_helper.Check);
        }

        _looked = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>After the program's start has made its own drives. Without any in the list there is nothing to ask Windows about.</summary>
    public async Task BeginAsync()
    {
        if (_drives.List.Mappings.Count == 0)
        {
            return;
        }

        await RefreshAsync();
        Request();
    }

    /// <summary>The box: registers this version's helper, or removes everything of the option; each after Windows' own question.</summary>
    public async Task SetAsync(bool on)
    {
        if (!CanChange)
        {
            Changed?.Invoke(this, EventArgs.Empty); // the box goes back to what is so
            return;
        }

        IsBusy = true;
        _problem = string.Empty;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            var exit = await (on ? _helper.RegisterAsync() : _helper.UnregisterAsync());
            _problem = exit switch
            {
                null or ElevatedExit.Done => string.Empty, // "no" to Windows' question is an answer, not a problem
                ElevatedExit.WrongUser => Strings.Drives_Elevated_NotAdministrator,
                ElevatedExit.WrongFolder or ElevatedExit.BadArguments => Strings.Drives_Elevated_WrongFolder,
                ElevatedExit.NotProtected => Strings.Drives_Elevated_NotProtected,
                { } other => string.Format(Strings.Drives_Elevated_Failed, other),
            };
            await RefreshAsync();
            if (on)
            {
                Request();
            }
            else if (!IsOn)
            {
                _soon.Stop();
                _state = ElevatedState.Empty;
                if (_drives.List.Elevated.Length > 0)
                {
                    _drives.Update(list => list with { Elevated = string.Empty });
                }
            }
        }
        finally
        {
            IsBusy = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>A drive or the list changed: the task is started in a moment.</summary>
    private void Request()
    {
        if (IsStarted)
        {
            _soon.Stop();
            _soon.Start();
        }
    }

    /// <summary>One run at a time; asked for while one goes, once more after it.</summary>
    private async Task RunAsync()
    {
        if (_isRunning)
        {
            _again = true;
            return;
        }

        _isRunning = true;
        try
        {
            do
            {
                _again = false;
                var connected = string.Concat(_drives.List.Mappings.Where(_drives.IsConnected).Select(mapping => mapping.Letter).Order());
                if (_drives.List.Elevated != connected && !_drives.Update(list => list with { Elevated = connected }))
                {
                    _problem = Strings.Drives_NotSaved;
                    break;
                }

                var before = (await Task.Run(_helper.ReadState)).Finished;
                if (!await Task.Run(_helper.Start))
                {
                    await RefreshAsync(); // gone or changed since: the box says so
                    break;
                }

                var answer = await AnswerAsync(before);
                _problem = answer is null ? Strings.Drives_Elevated_NoAnswer : string.Empty;
                _state = answer ?? ElevatedState.Empty;
            }
            while (_again);
        }
        finally
        {
            _isRunning = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task<ElevatedState?> AnswerAsync(long before)
    {
        var end = Environment.TickCount64 + (long)_patience.TotalMilliseconds;
        while (Environment.TickCount64 < end)
        {
            await Task.Delay(_look);
            if (await Task.Run(_helper.ReadState) is { Finished: > 0 } state && state.Finished != before)
            {
                return state;
            }
        }

        return null;
    }
}
