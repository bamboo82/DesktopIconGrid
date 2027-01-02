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
public sealed class PcSending
{
    private readonly CancellationTokenSource _cancel = new();

    internal PcSending(string peerId) => PeerId = peerId;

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
/// Files dropped on a Computer icon, or picked in its window (0.19.0 plan 44 WP4), and since 0.20.0 those dropped on a
/// Send to PC icon whose PC is online (plan 45 WP2; until then named <c>ComputerSends</c>): to that PC over the direct
/// connection while it is online; else, for a Computer icon, through the sync place, as a Send to PC icon sends, while
/// that PC takes files there; else nowhere, and the notice says the PC is not reachable now. The notice always says
/// which way. A folder goes only directly (0.20.0 plan 45 WP1). While files go directly, <see cref="Sending"/> says how
/// far, and they can be cancelled; each is a row of the Transfers window too (<see cref="Shown"/>, plan 45 WP3).
/// </summary>
/// <remarks>Used on the dispatcher's thread; the work runs on the thread pool.</remarks>
public sealed class PcSends(Func<string, FileTransfers?> direct, IReceiving receiving, IDialogService dialogs, Dispatcher dispatcher)
{
    private readonly Dictionary<string, PcSending> _sending = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What goes to a PC changed (started, moved on by a percent, ended); raised on the dispatcher's thread.</summary>
    public event EventHandler<string>? Changed;

    /// <summary>The Transfers window's rows (0.20.0 plan 45 WP3): each file or folder that goes directly is one, with a ✕ of its own.</summary>
    public Transfers? Shown { get; set; }

    /// <summary>What goes to <paramref name="peerId"/> directly now, if anything.</summary>
    public PcSending? Sending(string? peerId) => peerId is not null ? _sending.GetValueOrDefault(peerId) : null;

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

    /// <summary>
    /// An installed plugin's package to a PC that is online, as a plugin: it waits there to be approved and lands in no folder of the
    /// user's (0.21.0 plan 56). The window that asked tells how it ended.
    /// </summary>
    /// <returns>Why it did not go; <see langword="null"/> when it did.</returns>
    public async Task<string?> SendPluginAsync(string peerId, string shownName, string package, string name)
    {
        if (direct(peerId) is not { } transfers)
        {
            return Strings.Computer_NotReachable;
        }

        using var cancel = new CancellationTokenSource();
        var row = Shown?.BeginSending(peerId, shownName, name, isFolder: false, 1, SizeOf(package), cancel.Cancel);
        var progress = new Throttled(done =>
        {
            if (row is not null)
            {
                Shown!.Sending(row, done, 0);
            }
        }, dispatcher);
        var outcome = FileSendOutcome.Failed;
        try
        {
            var result = await Task.Run(() => transfers.SendPluginAsync(package, name, progress, cancel.Token));
            outcome = result.Outcome;
            return outcome switch
            {
                FileSendOutcome.Sent => null,
                FileSendOutcome.TooOld => string.Format(Strings.Plugins_SendTooOld, shownName),
                FileSendOutcome.Cancelled => Strings.Plugins_SendCancelled,
                _ => Problem(result) ?? Strings.Computer_ProblemNotKept,
            };
        }
        finally
        {
            if (row is not null)
            {
                Shown!.EndSending(row, outcome);
            }
        }
    }

    /// <param name="shownName">The PC's name as the icon shows it, for the notices.</param>
    /// <param name="title">The notice's title: the icon's own name where it is not the PC's (a Send to PC icon).</param>
    public async Task<LaunchResult> SendAsync(string peerId, string shownName, IReadOnlyList<string> paths, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var problems = new List<string>();
        if (paths.Count == 0)
        {
            return Ended(problems);
        }

        if (direct(peerId) is { } transfers)
        {
            await SendDirectAsync(transfers, peerId, shownName, title ?? shownName, paths, problems);
            return Ended(problems);
        }

        // Not online: a folder goes only directly (0.20.0 plan 45 WP1); the files dropped with it go the way that is open.
        var files = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                problems.Add($"{NameOf(path)}: {Strings.Computer_ProblemFolderDirect}");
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

        if (receiving.Current() is { } inbox && await TakesFilesAsync(inbox, peerId))
        {
            AppLog.Default.Info("Direct", $"{TransferLog.Who(shownName, peerId)} is not online: {files.Count} file(s) go through the sync place (their lines are the category Inbox's)");
            var (sent, failed) = await Task.Run(() => SendToDeviceHandler.SendAsync(inbox, peerId, files, shownName));
            problems.AddRange(failed);
            if (sent > 0)
            {
                dialogs.Inform(title ?? shownName, string.Format(Strings.Computer_SentBySync, What(files, sent), shownName));
            }

            return Ended(problems);
        }

        problems.Add(Strings.Computer_NotReachable);
        return Ended(problems);
    }

    /// <summary>
    /// Files and folders over the connection, one after another in the order given. A folder is walked first on a worker
    /// (<see cref="FolderSend.Walk"/>), so its size counts in the progress; one over a limit, or to a PC whose version takes
    /// none, sends nothing and is told (plan 45 WP1).
    /// </summary>
    private async Task SendDirectAsync(FileTransfers transfers, string peerId, string shownName, string title, IReadOnlyList<string> paths, List<string> problems)
    {
        var items = new List<(string Path, FolderSend? Folder, long Size)>();
        foreach (var path in paths)
        {
            if (!Directory.Exists(path))
            {
                items.Add((path, null, SizeOf(path)));
                continue;
            }

            if (!transfers.TakesFolders)
            {
                AppLog.Default.Info("Direct", $"{transfers.Who}: the folder {TransferLog.Quoted(path)} was not sent: its version takes no folder");
                problems.Add($"{NameOf(path)}: {Strings.Computer_ProblemFolderOld}");
                continue;
            }

            try
            {
                var folder = await Task.Run(() => FolderSend.Walk(path));
                if (FolderProblem(path, folder, transfers.Who) is { } problem)
                {
                    problems.Add(problem);
                    continue;
                }

                items.Add((path, folder, folder.Size));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                AppLog.Default.Info("Direct", $"{transfers.Who}: the folder {TransferLog.Quoted(path)} was not sent: it could not be read whole ({ex.Message})");
                problems.Add($"{NameOf(path)}: {ex.Message}");
            }
        }

        if (items.Count == 0)
        {
            return;
        }

        if (!_sending.TryGetValue(peerId, out var sending))
        {
            _sending[peerId] = sending = new PcSending(peerId);
        }

        var total = items.Sum(item => item.Size);
        sending.Total += total;
        Changed?.Invoke(this, peerId);
        var sent = new List<(string Path, FolderSend? Folder)>();
        try
        {
            foreach (var (path, folder, size) in items)
            {
                var name = NameOf(path);
                sending.Current = name;
                var before = sending.Done;
                var shown = sending.Percent;

                // Its own cancel, for its row's ✕ (plan 45 WP3); the Computer window's Cancel still gives up all of them.
                using var one = CancellationTokenSource.CreateLinkedTokenSource(sending.Token);
                var row = Shown?.BeginSending(peerId, shownName, name, folder is not null, folder?.Files.Count ?? 1, size, one.Cancel);
                var ends = folder is null ? null : Ends(folder);
                var progress = new Throttled(done =>
                {
                    sending.Done = Math.Max(sending.Done, before + done); // a late report of the one before changes nothing
                    if (row is not null)
                    {
                        Shown!.Sending(row, done, ends is null ? 0 : FilesGone(ends, done));
                    }

                    if (sending.Percent != shown)
                    {
                        shown = sending.Percent;
                        Changed?.Invoke(this, peerId);
                    }
                }, dispatcher);
                Changed?.Invoke(this, peerId);
                var result = await Task.Run(() => folder is null
                    ? transfers.SendAsync(path, progress, one.Token)
                    : transfers.SendFolderAsync(folder, progress, one.Token));
                if (row is not null)
                {
                    Shown!.EndSending(row, result.Outcome);
                }

                sending.Done = before + size; // its lines, start and end, are the engine's (review 70 E3)
                if (result.Outcome == FileSendOutcome.Sent)
                {
                    sent.Add((path, folder));
                }
                else if (Problem(result) is { } problem)
                {
                    problems.Add($"{name}: {problem}");
                }
            }
        }
        finally
        {
            sending.Total -= total;
            sending.Done = Math.Max(0, sending.Done - total);
            if (sending.Total <= 0)
            {
                _sending.Remove(peerId);
            }

            Changed?.Invoke(this, peerId);
        }

        if (sent.Count > 0)
        {
            dialogs.Inform(title, SentNotice(sent, shownName));
        }
    }

    /// <summary>
    /// Why a walked folder is not sent, logged; null when it goes. Over a limit; or nothing in it but links, which would
    /// arrive as an empty folder without a word (review 70 E2). A folder with nothing in it at all goes, and its notice
    /// says it was empty (<see cref="SentNotice"/>).
    /// </summary>
    internal static string? FolderProblem(string path, FolderSend folder, string who)
    {
        if (folder.Over is { } over)
        {
            AppLog.Default.Info("Direct", $"{who}: the folder {TransferLog.Quoted(path)} was not sent: over the limit of {over}");
            return $"{NameOf(path)}: {LimitProblem(over)}";
        }

        if (folder.Files.Count == 0 && folder.Skipped > 0)
        {
            AppLog.Default.Info("Direct", $"{who}: the folder {TransferLog.Quoted(path)} was not sent: it holds only links ({folder.Skipped}), which are not sent");
            return string.Format(Strings.Computer_OnlyLinks, NameOf(path));
        }

        return null;
    }

    /// <summary>
    /// What the notice says of the files and folders sent directly: the ones with files in one line as before; an empty
    /// folder in a line of its own, so that it is never taken for one whose files went missing; and the links a folder
    /// left out (review 70 E2).
    /// </summary>
    internal static string SentNotice(IReadOnlyList<(string Path, FolderSend? Folder)> sent, string shownName)
    {
        var lines = new List<string>();
        var withFiles = sent.Where(item => item.Folder is not { Files.Count: 0 }).ToList();
        if (withFiles.Count > 0)
        {
            var what = withFiles.Count == 1
                ? NameOf(withFiles[0].Path)
                : string.Format(withFiles.Any(item => item.Folder is not null) ? Strings.Computer_Items : Strings.Computer_Files, withFiles.Count);
            lines.Add(string.Format(Strings.Computer_SentDirect, what, shownName));
        }

        lines.AddRange(sent.Where(item => item.Folder is { Files.Count: 0 }).Select(item => string.Format(Strings.Computer_SentEmptyFolder, NameOf(item.Path), shownName)));
        lines.AddRange(sent.Where(item => item.Folder is { Skipped: > 0 }).Select(item => string.Format(Strings.Computer_LinksNotSent, NameOf(item.Path), item.Folder!.Skipped)));
        return string.Join("\n", lines);
    }

    /// <summary>Where each of a folder's files ends in its bytes, in the order they go.</summary>
    private static long[] Ends(FolderSend folder)
    {
        var ends = new long[folder.Files.Count];
        long total = 0;
        for (var i = 0; i < ends.Length; i++)
        {
            total += folder.Files[i].Size;
            ends[i] = total;
        }

        return ends;
    }

    /// <summary>How many of a folder's files went whole once <paramref name="bytes"/> of it went.</summary>
    internal static int FilesGone(long[] ends, long bytes)
    {
        var at = Array.BinarySearch(ends, bytes);
        if (at < 0)
        {
            return ~at;
        }

        while (at + 1 < ends.Length && ends[at + 1] == bytes)
        {
            at++; // empty files after it went with it
        }

        return at + 1;
    }

    /// <summary>A file's or folder's name as the notices say it.</summary>
    internal static string NameOf(string path) => Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : path;

    /// <summary>"the folder is over the limit (5,000 files)." (plan 45 WP1).</summary>
    internal static string LimitProblem(FolderLimit limit) => string.Format(
        Strings.Computer_ProblemFolderLimit,
        string.Format(
            limit switch
            {
                FolderLimit.Files => Strings.Computer_Files,
                FolderLimit.Levels => Strings.Computer_LimitLevels,
                FolderLimit.FileSize => Strings.Computer_LimitFileSize,
                _ => Strings.Computer_LimitSize,
            },
            FolderSend.Amount(limit)));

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

    /// <summary>
    /// The words for a file that did not go; a cancel here needs none. The other PC's reason is its own text: only the
    /// words this program sends choose what is shown; anything else is told as "could not keep it" and goes to the log at
    /// Debug, cut (review 59 S2). This PC's own read error is shown as it is.
    /// </summary>
    internal static string? Problem(FileSendResult result)
    {
        switch (result.Outcome)
        {
            case FileSendOutcome.Cancelled:
                return null;
            case FileSendOutcome.NotAFile:
                return Strings.SendTo_ProblemNotAFile;
            case FileSendOutcome.TooLarge:
                return Strings.SendTo_ProblemTooLarge;
            case FileSendOutcome.CancelledThere:
                return Strings.Computer_ProblemCancelledThere;
            case FileSendOutcome.Closed:
                return Strings.Computer_ProblemClosed;
            case FileSendOutcome.TooOld:
                return Strings.Computer_ProblemFolderOld;
            case FileSendOutcome.OverLimit:
                return LimitProblem(result.Limit ?? FolderLimit.Size);
            case FileSendOutcome.Failed when !result.FromThere:
                return result.Reason ?? Strings.Computer_ProblemNotKept;
        }

        var known = (result.Outcome, result.Reason) switch
        {
            (FileSendOutcome.Refused, FileMessages.Off) => Strings.SendTo_ProblemDirectOff, // the setting counts at once here, no minute to wait (plan 51 WP2)
            (FileSendOutcome.Refused, FileMessages.TooLarge) => Strings.SendTo_ProblemTooLarge,
            (FileSendOutcome.Refused, FileMessages.NoRoom) => Strings.Computer_ProblemNoRoom,
            (FileSendOutcome.Refused or FileSendOutcome.Failed, FileMessages.Full) => Strings.Plugins_PeerFull,
            (FileSendOutcome.Refused, FileMessages.Bad) => Strings.Computer_ProblemBad,
            (FileSendOutcome.Refused or FileSendOutcome.Failed, FileMessages.Disk) => Strings.Computer_ProblemDisk,
            (FileSendOutcome.Failed, FileMessages.Hash or FileMessages.Size) => Strings.Computer_ProblemDamaged,
            _ => null,
        };
        if (known is null)
        {
            AppLog.Default.Debug("Direct", $"The other PC said {result.Outcome} with a word this version does not know: \"{Printable(result.Reason)}\"");
        }

        return known ?? Strings.Computer_ProblemNotKept;
    }

    /// <summary>Another PC's text as the log may hold it: printable ASCII only, at most 40 characters.</summary>
    internal static string Printable(string? text) => TransferLog.FromThere(text);

    /// <summary>One file by its name, several by how many.</summary>
    internal static string What(IReadOnlyList<string> files, int sent) =>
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
