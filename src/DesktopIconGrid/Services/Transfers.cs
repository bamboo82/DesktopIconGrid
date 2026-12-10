using System.Globalization;
using System.Windows.Threading;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;
using DesktopIconGrid.Resources;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.Services;

/// <summary>What shows the transfers: the Transfers window, or a test's stand-in.</summary>
public interface ITransfersView
{
    /// <summary>Shows the rows (the window appears without taking the focus) or shows them again as they are now.</summary>
    void Present(IReadOnlyList<TransferRow> rows);

    /// <summary>Hides the window; the transfers go on.</summary>
    void Conceal();

    /// <summary>Closes the window for good (the program ends).</summary>
    void CloseForGood();
}

/// <summary>
/// The files and folders going to or coming from the other PCs over the direct connection, as one small window shows
/// them (0.20.0 plan 45 WP3): <see cref="PcSends"/> says what it sends, each <see cref="FileTransfers"/> what arrives;
/// <see cref="TransferBoard"/> decides what shows and when. Off with the setting <c>showTransfers</c>, this PC's own: the
/// transfers go on unseen. The tooltips, the Computer window's line and the notice at the end stay as they were.
/// </summary>
/// <remarks>Used on the dispatcher's thread; <see cref="Watch"/> brings what arrives there.</remarks>
public sealed class Transfers : IDisposable
{
    /// <summary>Now, for the 2 s, the 3 s and the rate (tests set it).</summary>
    internal static Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>How often the rows are shown again while any is there: the rate and the time left move on.</summary>
    internal static TimeSpan TickEvery { get; set; } = TimeSpan.FromMilliseconds(250);

    private readonly TransferBoard _board = new();
    private readonly Dispatcher _dispatcher;
    private readonly Func<Transfers, ITransfersView> _makeView;
    private readonly DispatcherTimer _timer;
    private ITransfersView? _view;
    private bool _presented;
    private bool _show = true;
    private long _sent;

    /// <param name="makeView">The window to show; a test gives its own.</param>
    public Transfers(Dispatcher dispatcher, Func<Transfers, ITransfersView>? makeView = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _makeView = makeView ?? (transfers => new TransfersWindow(transfers));
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TickEvery };
        _timer.Tick += (_, _) => Refresh();
    }

    /// <summary>The setting: whether the window shows at all. Turned off while it shows, it goes.</summary>
    public bool Show
    {
        get => _show;
        set
        {
            _show = value;
            Refresh();
        }
    }

    /// <summary>A PC's name as the notices say it, by its id (receiving rows).</summary>
    public Func<string, string>? NameOfPc { get; set; }

    internal TransferBoard Board => _board;

    /// <summary>Whether the window is shown now (tests).</summary>
    internal bool IsPresented => _presented;

    /// <summary>A file or folder begins to go directly; <paramref name="cancel"/> gives up this one alone. The row's key.</summary>
    public string BeginSending(string peerId, string peer, string name, bool isFolder, int files, long size, Action cancel)
    {
        var key = $"out:{peerId}:{++_sent}";
        _board.Begin(key, TransferDirection.Sending, name, peer, isFolder, files, size, Clock(), cancel);
        Refresh();
        return key;
    }

    /// <summary>How far it went: the bytes, and of a folder the files whose bytes all went.</summary>
    public void Sending(string key, long bytes, int filesDone)
    {
        _board.Progress(key, bytes, filesDone, Clock());
        Refresh();
    }

    /// <summary>It ended as the sender's result says.</summary>
    public void EndSending(string key, FileSendOutcome outcome)
    {
        _board.End(key, outcome switch
        {
            FileSendOutcome.Sent => TransferState.Done,
            FileSendOutcome.Cancelled or FileSendOutcome.CancelledThere => TransferState.Cancelled,
            _ => TransferState.Failed,
        }, Clock());
        Refresh();
    }

    /// <summary>What arrives on a connection is shown too; its rows' ✕ gives up that transfer alone.</summary>
    public void Watch(FileTransfers files)
    {
        ArgumentNullException.ThrowIfNull(files);
        files.Receiving += (_, arriving) => _dispatcher.InvokeAsync(() =>
        {
            var name = NameOfPc?.Invoke(files.PeerId) ?? FolderInbox.ShownName(null, files.PeerId);
            _board.Take(files.PeerId, name, arriving, Clock(), files.CancelIncoming);
            Refresh();
        });
    }

    /// <summary>A row's ✕.</summary>
    public void Cancel(string key)
    {
        _board.CancelRow(key);
        Refresh();
    }

    /// <summary>The window's ✕: hidden until every row went and a new one begins.</summary>
    public void Dismiss()
    {
        _board.Dismiss();
        Refresh();
    }

    /// <summary>Shows what there is to show now, hides the window when nothing is, and keeps the clock going while rows are there.</summary>
    internal void Refresh()
    {
        var shown = _board.Tick(Clock()) && _show;
        if (shown)
        {
            _view ??= _makeView(this);
            _view.Present(_board.Rows);
            _presented = true;
        }
        else if (_presented)
        {
            _view?.Conceal();
            _presented = false;
        }

        if (_board.Rows.Count > 0)
        {
            _timer.Interval = TickEvery;
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _view?.CloseForGood();
        _view = null;
        _presented = false;
    }

    /// <summary>
    /// A row's second line: the PC, a folder's files, how far and, from a second of measuring on, the rate and the time
    /// left at it (what was measured, never a promise); once it ended, how.
    /// </summary>
    internal static string LineOf(TransferRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var parts = new List<string> { string.Format(CultureInfo.CurrentCulture, row.Direction == TransferDirection.Sending ? Strings.Transfers_Sending : Strings.Transfers_Receiving, row.Peer) };
        switch (row.State)
        {
            case TransferState.Running:
                if (row.IsFolder)
                {
                    parts.Add(string.Format(CultureInfo.CurrentCulture, "{0:N0} / {1:N0}", row.FilesDone, row.Files));
                }

                parts.Add(string.Format(CultureInfo.CurrentCulture, "{0} %", row.Percent));
                if (row.Rate is { } rate)
                {
                    parts.Add(string.Format(CultureInfo.CurrentCulture, Strings.Transfers_Rate, SystemMonitor.FormatBytes((long)rate)));
                }

                if (row.Left is { } left)
                {
                    parts.Add(string.Format(CultureInfo.CurrentCulture, Strings.Transfers_Left, Duration(left)));
                }

                break;
            case TransferState.Done:
                parts.Add(Strings.Transfers_Done);
                break;
            case TransferState.Cancelled:
                parts.Add(Strings.Transfers_Cancelled);
                break;
            default:
                parts.Add(Strings.Transfers_Failed);
                break;
        }

        return string.Join(" · ", parts);
    }

    /// <summary>A time left in words: up to a minute by 5 s, up to an hour by the minute, beyond in hours and minutes; always up.</summary>
    internal static string Duration(TimeSpan left)
    {
        var seconds = Math.Max(1, (long)Math.Ceiling(left.TotalSeconds));
        if (seconds < 60)
        {
            return string.Format(CultureInfo.CurrentCulture, Strings.Transfers_Seconds, Math.Min(60, (seconds + 4) / 5 * 5));
        }

        var minutes = (seconds + 59) / 60;
        return minutes < 60
            ? string.Format(CultureInfo.CurrentCulture, Strings.Transfers_Minutes, minutes)
            : string.Format(CultureInfo.CurrentCulture, Strings.Transfers_Hours, minutes / 60, minutes % 60);
    }
}
