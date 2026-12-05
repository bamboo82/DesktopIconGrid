using System.IO;
using System.Windows.Threading;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;
using DesktopIconGrid.Resources;
using DesktopIconGrid.SpecialIcons;

namespace DesktopIconGrid.Services;

/// <summary>What is being sent to one PC now: the file going, and how far all of them are.</summary>
public sealed class ComputerSending
{
    private readonly CancellationTokenSource _cancel = new();

    internal ComputerSending(string peerId) => PeerId = peerId;

    public string PeerId { get; }

    /// <summary>The name of the file going now.</summary>
    public string Current { get; internal set; } = string.Empty;

    /// <summary>Every byte of the files given, and those gone.</summary>
    public long Total { get; internal set; }

    public long Done { get; internal set; }

    /// <summary>How far, in whole percent (0 for empty files).</summary>
    public int Percent => Total <= 0 ? 0 : (int)Math.Min(100, Done * 100 / Total);

    internal CancellationToken Token => _cancel.Token;

    public bool IsCancelled => _cancel.IsCancellationRequested;

    /// <summary>The file going and those waiting are not sent; nothing of them stays on the other PC.</summary>
    public void Cancel() => _cancel.Cancel();
}

/// <summary>
/// Files dropped on a Computer icon, or picked in its window (0.19.0 plan 44 WP4): to that PC over the direct connection
/// while it is online; else through the sync place, as a Send to PC icon sends, while that PC takes files there; else
/// nowhere, and the notice says the PC is not reachable now. The notice always says which way. Folders are refused as
/// a Send to PC icon refuses them. While files go directly, <see cref="Sending"/> says how far, and they can be cancelled.
/// </summary>
/// <remarks>Used on the dispatcher's thread; the work runs on the thread pool.</remarks>
public sealed class ComputerSends(Func<string, FileTransfers?> direct, IReceiving receiving, IDialogService dialogs, Dispatcher dispatcher)
{
    private readonly Dictionary<string, ComputerSending> _sending = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What goes to a PC changed (started, moved on by a percent, ended); raised on the dispatcher's thread.</summary>
    public event EventHandler<string>? Changed;

    /// <summary>What goes to <paramref name="peerId"/> directly now, if anything.</summary>
    public ComputerSending? Sending(string? peerId) => peerId is not null ? _sending.GetValueOrDefault(peerId) : null;

    /// <summary>Whether <paramref name="peerId"/> is online, so files would go directly.</summary>
    public bool IsOnline(string? peerId) => peerId is not null && direct(peerId) is not null;

    /// <summary>
    /// Whether files can go to <paramref name="peerId"/> now either way (WP6's <em>Send files…</em>): online, or taking
    /// files through the sync place.
    /// </summary>
    public async Task<bool> IsReachableAsync(string peerId) =>
        IsOnline(peerId) || (receiving.Current() is { } inbox && await TakesFilesAsync(inbox, peerId));

    /// <summary>What the window's <em>Send files…</em> sends: as a drop, and what did not go is told in a warning notice.</summary>
    public async Task SendAndTellAsync(string peerId, string shownName, IReadOnlyList<string> paths)
    {
        var result = await SendAsync(peerId, shownName, paths);
        if (result.Outcome == LaunchOutcome.Failed && result.ErrorMessage is { } problem)
        {
            dialogs.Show(DesktopIconGrid.Core.Models.Notice.Warning(shownName, problem));
        }
    }

    /// <param name="shownName">The PC's name as the icon shows it, for the notices.</param>
    public async Task<LaunchResult> SendAsync(string peerId, string shownName, IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var problems = new List<string>();
        var files = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                problems.Add($"{Path.GetFileName(path.TrimEnd('\\'))}: {Strings.SendTo_ProblemNotAFile}");
            }
            else
            {
                files.Add(path);
            }
        }

        if (files.Count == 0)
        {
            return Ended(problems);
        }

        if (direct(peerId) is { } transfers)
        {
            await SendDirectAsync(transfers, peerId, shownName, files, problems);
            return Ended(problems);
        }

        if (receiving.Current() is { } inbox && await TakesFilesAsync(inbox, peerId))
        {
            AppLog.Default.Info("Direct", $"{shownName} is not online: {files.Count} file(s) go through the sync place");
            var (sent, failed) = await Task.Run(() => SendToDeviceHandler.SendAsync(inbox, peerId, files));
            problems.AddRange(failed);
            if (sent > 0)
            {
                dialogs.Inform(shownName, string.Format(Strings.Computer_SentBySync, What(files, sent), shownName));
            }

            return Ended(problems);
        }

        problems.Add(Strings.Computer_NotReachable);
        return Ended(problems);
    }

    private async Task SendDirectAsync(FileTransfers transfers, string peerId, string shownName, List<string> files, List<string> problems)
    {
        if (!_sending.TryGetValue(peerId, out var sending))
        {
            _sending[peerId] = sending = new ComputerSending(peerId);
        }

        var sizes = files.Select(SizeOf).ToList();
        sending.Total += sizes.Sum();
        Changed?.Invoke(this, peerId);
        var sent = 0;
        try
        {
            for (var i = 0; i < files.Count; i++)
            {
                var name = Path.GetFileName(files[i]);
                sending.Current = name;
                var before = sending.Done;
                var shown = sending.Percent;
                var progress = new Throttled(done =>
                {
                    sending.Done = Math.Max(sending.Done, before + done); // a late report of the file before changes nothing
                    if (sending.Percent != shown)
                    {
                        shown = sending.Percent;
                        Changed?.Invoke(this, peerId);
                    }
                }, dispatcher);
                Changed?.Invoke(this, peerId);
                var result = await Task.Run(() => transfers.SendAsync(files[i], progress, sending.Token));
                sending.Done = before + sizes[i];
                AppLog.Default.Info("Direct", $"\"{name}\" to {shownName}: {result.Outcome}{(result.Reason is null ? string.Empty : $" ({result.Reason})")}");
                if (result.Outcome == FileSendOutcome.Sent)
                {
                    sent++;
                }
                else if (Problem(result) is { } problem)
                {
                    problems.Add($"{name}: {problem}");
                }
            }
        }
        finally
        {
            sending.Total -= sizes.Sum();
            sending.Done = Math.Max(0, sending.Done - sizes.Sum());
            if (sending.Total <= 0)
            {
                _sending.Remove(peerId);
            }

            Changed?.Invoke(this, peerId);
        }

        if (sent > 0)
        {
            dialogs.Inform(shownName, string.Format(Strings.Computer_SentDirect, What(files, sent), shownName));
        }
    }

    /// <summary>Whether <paramref name="peerId"/> takes files through the sync place now: it is listed as receiving there.</summary>
    private static async Task<bool> TakesFilesAsync(IInbox inbox, string peerId)
    {
        try
        {
            var devices = await Task.Run(() => inbox.DevicesAsync(CancellationToken.None));
            return devices.Any(device => string.Equals(device.Id, peerId, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DriveException or System.Net.Http.HttpRequestException or InvalidOperationException)
        {
            AppLog.Default.Debug("Direct", $"The PCs taking files through the sync place could not be listed: {ex.Message}");
            return false;
        }
    }

    /// <summary>The words for a file that did not go; a cancel here needs none.</summary>
    internal static string? Problem(FileSendResult result) => result.Outcome switch
    {
        FileSendOutcome.Cancelled => null,
        FileSendOutcome.NotAFile => Strings.SendTo_ProblemNotAFile,
        FileSendOutcome.TooLarge => Strings.SendTo_ProblemTooLarge,
        FileSendOutcome.Refused when result.Reason == FileMessages.Off => Strings.SendTo_ProblemNoInbox,
        FileSendOutcome.Refused when result.Reason == FileMessages.TooLarge => Strings.SendTo_ProblemTooLarge,
        FileSendOutcome.Refused when result.Reason == FileMessages.NoRoom => Strings.Computer_ProblemNoRoom,
        FileSendOutcome.CancelledThere => Strings.Computer_ProblemCancelledThere,
        FileSendOutcome.Closed => Strings.Computer_ProblemClosed,
        FileSendOutcome.Failed when result.Reason is FileMessages.Hash or FileMessages.Size or FileMessages.Disk or FileMessages.Bad
            => string.Format(Strings.Computer_ProblemNotKept, result.Reason),
        _ => result.Reason ?? Strings.Computer_ProblemClosed,
    };

    /// <summary>One file by its name, several by how many.</summary>
    private static string What(IReadOnlyList<string> files, int sent) =>
        files.Count == 1 ? Path.GetFileName(files[0]) : string.Format(Strings.Computer_Files, sent);

    private static long SizeOf(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 0;
        }
    }

    private static LaunchResult Ended(List<string> problems) => problems.Count == 0 ? LaunchResult.Started : LaunchResult.Failure(string.Join("\n", problems));

    /// <summary>Progress from the sending thread, passed to the dispatcher only when it moved on (a 2 GB file is 130 000 chunks).</summary>
    private sealed class Throttled(Action<long> report, Dispatcher dispatcher) : IProgress<long>
    {
        private long _last = -1;
        private DateTime _at;

        public void Report(long value)
        {
            var now = DateTime.UtcNow;
            if (value != _last && now - _at >= TimeSpan.FromMilliseconds(200))
            {
                _last = value;
                _at = now;
                dispatcher.InvokeAsync(() => report(value), DispatcherPriority.Background);
            }
        }
    }
}
