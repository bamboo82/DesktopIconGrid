using System.IO;
using System.Windows;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Sync.Direct;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.SpecialIcons;

/// <summary>
/// "Send to PC": drop files on it (or paste them) and they go to another PC that shares the sync folder or the Google
/// account, which puts them in its receive folder, Downloads unless changed there (<see cref="InboxService"/>). Its properties also say whether this
/// PC receives: the icon's local mark, set or taken away there on OK and never synced.
/// Since 0.20.0 (plan 45 WP2) it goes directly while its PC is online (<see cref="PcSends"/>), and has the Computer
/// icon's dot and Online / Offline line, all only while this PC's direct connection is on and that PC has a card in
/// Neighbors; else it works as in 0.19.0. A folder goes only that way (plan 45 WP1): offline, with a card, it is said to
/// wait for that PC to be online; without a card it is refused as in 0.19.0.
/// </summary>
/// <param name="neighbors">The cards and who is online; none: as in 0.19.0.</param>
/// <param name="thisPcId">This PC's id: an icon that points at this PC (it came with a synced bar) never goes directly.</param>
/// <param name="sends">The direct way, shared with the Computer icons.</param>
public sealed class SendToDeviceHandler(
    IReceiving receiving,
    IDialogService dialogs,
    Func<Window?> ownerProvider,
    string pasteDirectory,
    CommandTrust trust,
    INeighbors? neighbors = null,
    Func<string?>? thisPcId = null,
    PcSends? sends = null) : ISpecialIconHandler
{
    public const string DeviceIdKey = SendToNames.DeviceIdKey;
    public const string DeviceNameKey = SendToNames.DeviceNameKey;

    /// <summary>The paper plane symbol, one colour like the bar (0.12.0 A3; 0.11.0 had the outbox emoji, review 27 S5).</summary>
    public static TextIcon Glyph => BuiltInTextIcons.SendToDevice;

    public string Kind => SpecialIconKinds.SendToDevice;

    public string DisplayName => Strings.SendTo_Name;

    public string Description => Strings.SendTo_Desc;

    public SpecialIconItem CreateItem() => new() { Name = Strings.SendTo_Name, Kind = Kind, TextIcon = Glyph };

    /// <summary>An icon made before it had the glyph is drawn with it too, without changing the layout.</summary>
    public TextIcon? DefaultTextIcon => Glyph;

    public GaugeState? CreateState(SpecialIconItem item) => null;

    /// <summary>
    /// Under the name: <em>Online</em> or <em>Offline</em> and how far a sending is, as on a Computer icon (plan 45 WP2,
    /// only while <see cref="Card"/> has one), then what the icon is for.
    /// </summary>
    public string? GetToolTip(SpecialIconItem item)
    {
        if (item.GetSetting(DeviceIdKey) is not { } id)
        {
            return Strings.SendTo_NoDevice;
        }

        var lines = new List<string>();
        if (Card(id) is not null)
        {
            lines.Add(neighbors!.IsOnline(id) ? Strings.Neighbors_Online : Strings.Neighbors_Offline);
        }

        if (NotReceiving(id))
        {
            lines.Add(Strings.Neighbors_NotReceiving);
        }

        if (sends?.Sending(id) is { } sending)
        {
            lines.Add(ComputerHandler.SendingLine(sending));
        }

        lines.Add(string.Format(Strings.SendTo_ToolTip, StoredName(item, id)));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// The icon's PC's card says it does not take files now (0.20.0 plan 51 WP3), whichever way the icon would send: a line in
    /// the tooltip. Not for this PC, nor a PC without a card or with one that does not say.
    /// </summary>
    private bool NotReceiving(string id) =>
        neighbors is not null
        && !string.Equals(id, thisPcId?.Invoke(), StringComparison.OrdinalIgnoreCase)
        && neighbors.Cards.FirstOrDefault(card => string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase))?.Receives == false;

    /// <summary>The green dot at the tile's lower right while its PC is online, as on a Computer icon (plan 45 WP2).</summary>
    public bool IsOnline(SpecialIconItem item) =>
        item.GetSetting(DeviceIdKey) is { } id && Card(id) is not null && neighbors!.IsOnline(id);

    /// <summary>
    /// The card of the icon's PC while the direct way is there to choose: this PC's direct connection on, the direct way
    /// given, and that PC (not this one) in Neighbors. <see langword="null"/>: the icon works as in 0.19.0.
    /// </summary>
    private NeighborCard? Card(string id) =>
        sends is null || neighbors is not { DirectIsOn: true } || string.Equals(id, thisPcId?.Invoke(), StringComparison.OrdinalIgnoreCase)
            ? null
            : neighbors.Cards.FirstOrDefault(card => string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>A click sends nothing: it says what the icon is for (a hint, not a failure).</summary>
    public LaunchResult Activate(SpecialIconItem item, ActivationModifiers modifiers)
    {
        dialogs.Inform(item.Name, item.GetSetting(DeviceIdKey) is { } id ? string.Format(Strings.SendTo_ToolTip, StoredName(item, id)) : Strings.SendTo_NoDevice);
        return LaunchResult.Started;
    }

    /// <summary>The name kept with the icon, made fit to show: it may have come with a synced bar (review 24 I4).</summary>
    private static string StoredName(SpecialIconItem item, string id) =>
        FolderInbox.ShownName(item.GetSetting(DeviceNameKey), id.Length >= 8 ? id : "????????");

    public bool AcceptsFileDrops(SpecialIconItem item) => item.GetSetting(DeviceIdKey) is not null;

    public bool AcceptsPaste(SpecialIconItem item) => AcceptsFileDrops(item);

    public Task<LaunchResult> PasteAsync(SpecialIconItem item)
    {
        var files = ClipboardFiles.Take(
            pasteDirectory,
            DateTime.Now,
            text => dialogs.ConfirmDefaultNo(Strings.Paste_TextTitle, ClipboardFiles.TextQuestion(Strings.Paste_TextQuestion, item.Name, text)));
        if (files is null)
        {
            return Task.FromResult(LaunchResult.Cancelled);
        }

        return files.Count == 0 ? Task.FromResult(LaunchResult.Failure(Strings.Bucket_NothingToPaste)) : SendPastedAsync(item, files);
    }

    /// <summary>Sends what was pasted, then removes the temporary picture or text file it was saved as (review 24 P2).</summary>
    private async Task<LaunchResult> SendPastedAsync(SpecialIconItem item, IReadOnlyList<string> files)
    {
        try
        {
            return await DropFilesAsync(item, files);
        }
        finally
        {
            foreach (var file in files.Where(file => file.StartsWith(pasteDirectory, StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The start-up purge takes it.
                }
            }
        }
    }

    public async Task<LaunchResult> DropFilesAsync(SpecialIconItem item, IReadOnlyList<string> paths)
    {
        if (item.GetSetting(DeviceIdKey) is not { } target)
        {
            return LaunchResult.Failure(Strings.SendTo_NoDevice);
        }

        var card = Card(target);
        if (card is not null && sends!.IsOnline(target))
        {
            // Online: over the direct connection, with the Computer icon's words (plan 45 WP2).
            return await sends.SendAsync(target, FolderInbox.ShownName(card.Name, target), paths, item.Name);
        }

        // With the direct way there to choose, a folder waits for it: it goes only while that PC is online (plan 45 WP1).
        var folderProblems = new List<string>();
        var files = paths;
        if (card is not null)
        {
            folderProblems.AddRange(paths.Where(Directory.Exists).Select(path => $"{PcSends.NameOf(path)}: {Strings.Computer_ProblemFolderDirect}"));
            files = [.. paths.Where(path => !Directory.Exists(path))];
            if (files.Count == 0)
            {
                return LaunchResult.Failure(string.Join("\n", folderProblems));
            }
        }

        if (receiving.Current() is not { } mine)
        {
            return LaunchResult.Failure(Strings.SendTo_NeedsFolder);
        }

        var stored = item.GetSetting(DeviceNameKey);
        var (sent, problems, name) = await Task.Run(async () =>
        {
            var result = await SendAsync(mine, target, files).ConfigureAwait(false);
            string shown;
            try
            {
                shown = await mine.NameOfDeviceAsync(target, stored, CancellationToken.None).ConfigureAwait(false); // the PC's own name as it is now
            }
            catch (Exception ex) when (ex is IOException or DriveException or System.Net.Http.HttpRequestException)
            {
                shown = FolderInbox.ShownName(stored, target);
            }

            return (result.Sent, result.Problems, shown);
        });
        if (sent > 0)
        {
            // With the direct way there to choose, the notice says this one went through the sync place (WP2).
            dialogs.Inform(item.Name, card is null
                ? string.Format(Strings.SendTo_Sent, sent, name)
                : string.Format(Strings.Computer_SentBySync, PcSends.What(files, sent), name));
        }

        problems.InsertRange(0, folderProblems);
        return problems.Count == 0 ? LaunchResult.Started : LaunchResult.Failure(string.Join("\n", problems));
    }

    /// <summary>
    /// Puts each file into <paramref name="target"/>'s inbox in the sync place; each has its log line, in the category
    /// Inbox, with that PC's name and the start of its id (review 70 E3): its name, bytes and the name it has there, or
    /// why it was not sent.
    /// </summary>
    internal static async Task<(int Sent, List<string> Problems)> SendAsync(IInbox mine, string target, IReadOnlyList<string> paths, string? targetName = null)
    {
        var sent = 0;
        var problems = new List<string>();
        var who = TransferLog.Who(targetName, target);
        var place = mine is FolderInbox ? "the sync folder" : "Google Drive";
        foreach (var path in paths)
        {
            try
            {
                var began = System.Diagnostics.Stopwatch.GetTimestamp();
                var there = await mine.SendAsync(target, path, CancellationToken.None).ConfigureAwait(false);
                var took = System.Diagnostics.Stopwatch.GetElapsedTime(began);
                var bytes = SizeOf(path);
                AppLog.Default.Info("Inbox", $"{who}: {TransferLog.Quoted(Path.GetFileName(path))} ({TransferLog.Bytes(bytes)}) put in its inbox in {place} as {TransferLog.Quoted(there)} in {DirectStory.Seconds(took)}");
                sent++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DriveException or System.Net.Http.HttpRequestException)
            {
                // The reasons this app knows, in the user's language; anything else as Windows says it.
                var reason = ex is InboxSendException known
                    ? known.Problem switch
                    {
                        SendProblem.NoInbox => Strings.SendTo_ProblemNoInbox,
                        SendProblem.NotAFile => Strings.SendTo_ProblemNotAFile,
                        SendProblem.TooLarge => Strings.SendTo_ProblemTooLarge,
                        _ => Strings.SendTo_ProblemNotAnotherPc,
                    }
                    : ex.Message;
                problems.Add($"{Path.GetFileName(path.TrimEnd('\\'))}: {reason}");
                AppLog.Default.Warning("Inbox", $"{who}: {TransferLog.Quoted(path)} was not sent through the sync place: {ex.Message}");
            }
        }

        return (sent, problems);
    }

    /// <summary>A file's bytes for its log line; 0 when it cannot be read now (gone since it was sent).</summary>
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

    /// <summary>
    /// The dialog opens at once and lists the other PCs after it shows (review 27 S2). Nothing is announced or changed
    /// before OK; then the box "This PC also receives files" sets this icon's mark on this PC or takes it away (S3, the
    /// answer to entry 55: an icon that arrived turns receiving on only when the user ticks the box), and the inbox
    /// service says this PC's name or takes it back (S1). Without Sync across PCs a new icon is added all the same,
    /// without a PC (<see cref="AddWithoutPc"/>), and an existing one's properties only say where sync is set up.
    /// </summary>
    public bool ShowProperties(SpecialIconItem item, bool isNew)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (receiving.Current() is not { } mine)
        {
            if (isNew)
            {
                AddWithoutPc(item);
                return true;
            }

            dialogs.Show(new Notice(DisplayName, Strings.SendTo_NeedsFolder, NoticeKind.Warning, NoticeTarget.Sync)); // where it is set up
            return false;
        }

        receiving.Opened();
        var viewModel = new SendToDeviceViewModel(item, receives: StartsTicked(item, isNew), receivesByMenu: receiving.ReceiveSetting, mine.DevicesAsync, receiving.ReceiveFolderName);
        var window = new SendToDeviceWindow { DataContext = viewModel, Owner = ownerProvider() };
        if (window.ShowDialog() != true)
        {
            return false;
        }

        Saved(item, viewModel);
        return true;
    }

    /// <summary>
    /// A new icon while Sync across PCs is not set up (0.13.0 WP5; until then adding one added nothing): it goes on the
    /// bar without a PC, and one notice, whose click opens the Sync window, says what comes next. Nothing is announced
    /// and this PC does not receive (no <see cref="FolderInbox.IconMark"/>); <see cref="FolderInbox.AddedHereMark"/>
    /// only remembers that it was added here. Its tooltip and a click say that no PC is chosen yet, and files dropped or
    /// pasted on it are refused, as for any icon without a PC.
    /// </summary>
    internal void AddWithoutPc(SpecialIconItem item)
    {
        trust.Approve(FolderInbox.AddedHereMark(item.Id));
        dialogs.Show(new Notice(DisplayName, Strings.SendTo_AddedWithoutSync, NoticeKind.Information, NoticeTarget.Sync));
    }

    /// <summary>
    /// Whether "This PC also receives files" starts ticked: for a new icon, for one this PC receives through, and for one
    /// added here before a PC could be chosen that has none yet (0.13.0 WP5); not for one that arrived (review 27 S3).
    /// </summary>
    internal bool StartsTicked(SpecialIconItem item, bool isNew) =>
        isNew
        || trust.IsApproved(FolderInbox.IconMark(item.Id))
        || (item.GetSetting(DeviceIdKey) is null && trust.IsApproved(FolderInbox.AddedHereMark(item.Id)));

    /// <summary>After OK: the PC and name go on the icon, the box sets or takes away its mark, and the note that it was added without a PC has done its work.</summary>
    internal void Saved(SpecialIconItem item, SendToDeviceViewModel viewModel)
    {
        viewModel.Apply(item);
        var mark = FolderInbox.IconMark(item.Id);
        if (!viewModel.ReceivesByMenu)
        {
            // While the menu turns receiving on, the box only shows that, and the icon's mark stays as it was.
            if (viewModel.Receives)
            {
                trust.Approve(mark); // kept on this PC: a synced copy of the icon elsewhere does not receive
            }
            else
            {
                trust.Revoke(mark);
            }
        }

        trust.Revoke(FolderInbox.AddedHereMark(item.Id));
        receiving.Changed();
    }
}
