using System.Globalization;
using DesktopIconGrid.Core.Diagnostics;

namespace DesktopIconGrid.Core.Sync.Direct;

/// <summary>
/// The log lines of the files and folders that go and come over the direct connection (0.20.0 review 70 E3), so that the
/// log alone tells what was sent, to whom, how much, how long it took and how it ended:
/// <list type="bullet">
/// <item>a file or folder sent has a line when it starts and one when it ends (bytes, time, mean rate; a folder's files
/// answered of its files); a cancel at either side and a refusal are its end line, with its name;</item>
/// <item>each file of a folder has a line as the other PC answers it (sent) or as this PC keeps it (received); past
/// <see cref="ManyFiles"/> files those are Debug, with an Info line every <see cref="InfoEvery"/> files.</item>
/// </list>
/// Every line names the other PC as the connection's story does (<see cref="Who"/>: its name and the start of its id),
/// so the log filtered to that PC shows them; names and paths go through the printable rule.
/// </summary>
public static class TransferLog
{
    public const string Category = "Direct";

    /// <summary>A folder of more files than this has its per-file lines at Debug.</summary>
    public const int ManyFiles = 50;

    /// <summary>Such a folder has an Info line every this many files ("300 of 5,000 files").</summary>
    public const int InfoEvery = 100;

    /// <summary>The most of a name or path a line holds.</summary>
    public const int MaxPathLength = 260;

    /// <summary>The most of the other PC's own words (a reason) a line holds (review 59 S2).</summary>
    public const int MaxReasonLength = 40;

    /// <summary>The other PC as the story names it: "Study (1a2b3c4d)", or the start of its id alone.</summary>
    public static string Who(string? name, string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var printable = DirectStory.PrintableName(name);
        return printable.Length == 0 ? DirectStory.Short(id) : $"{printable} ({DirectStory.Short(id)})";
    }

    /// <summary>A name or path in quotes, through the printable rule.</summary>
    public static string Quoted(string? text) => $"\"{DirectStory.Printable(text, MaxPathLength)}\"";

    public static string Bytes(long bytes) => bytes == 1 ? "1 byte" : $"{bytes.ToString("N0", CultureInfo.InvariantCulture)} bytes";

    /// <summary>"300 of 5,000".</summary>
    public static string Count(int number, int of) =>
        $"{number.ToString("N0", CultureInfo.InvariantCulture)} of {of.ToString("N0", CultureInfo.InvariantCulture)}";

    /// <summary>The mean rate, in units of 1,024: "512 B/s", "3.4 KB/s", "6.0 MB/s".</summary>
    public static string Rate(long bytes, TimeSpan took)
    {
        var seconds = Math.Max(took.TotalSeconds, 0.001);
        var perSecond = Math.Max(0, bytes) / seconds;
        string[] units = ["KB/s", "MB/s", "GB/s"];
        if (perSecond < 1024)
        {
            return $"{Math.Round(perSecond).ToString("0", CultureInfo.InvariantCulture)} B/s";
        }

        var unit = -1;
        while (perSecond >= 1024 && unit < units.Length - 1)
        {
            perSecond /= 1024;
            unit++;
        }

        return $"{perSecond.ToString("0.0", CultureInfo.InvariantCulture)} {units[unit]}";
    }

    /// <summary>How a send ended, in words, with its reason: the other PC's as printable ASCII of at most 40 characters.</summary>
    public static string Words(FileSendResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var words = result.Outcome switch
        {
            FileSendOutcome.Sent => "sent",
            FileSendOutcome.Refused => "refused there",
            FileSendOutcome.Failed => result.FromThere ? "failed there" : "failed here",
            FileSendOutcome.Cancelled => "cancelled here",
            FileSendOutcome.CancelledThere => "cancelled there",
            FileSendOutcome.Closed => "not ended: the connection closed",
            FileSendOutcome.NotAFile => "not sent: it is no file",
            FileSendOutcome.TooLarge => "not sent: over 2 GB",
            FileSendOutcome.TooOld => "not sent: the other PC's version takes no folder",
            FileSendOutcome.OverLimit => $"not sent: over the limit of {result.Limit}",
            _ => result.Outcome.ToString(),
        };
        if (result.Reason is not { Length: > 0 } reason)
        {
            return words;
        }

        return $"{words} ({(result.FromThere ? FromThere(reason) : DirectStory.Printable(reason, MaxPathLength))})";
    }

    /// <summary>The other PC's own text as the log may hold it: printable ASCII only, at most 40 characters.</summary>
    public static string FromThere(string? text)
    {
        var kept = new string((text ?? string.Empty).Where(c => c is >= ' ' and <= '~').ToArray());
        return kept.Length <= MaxReasonLength ? kept : kept[..MaxReasonLength];
    }

    public static void SendingFile(AppLog log, string who, string name, long bytes) =>
        log.Info(Category, $"{who}: sending {Quoted(name)} ({Bytes(bytes)})");

    public static void SentFile(AppLog log, string who, string name, FileSendResult result, long bytes, TimeSpan took) =>
        log.Info(Category, $"{who}: {Quoted(name)}: {Words(result)}: {Bytes(bytes)} in {DirectStory.Seconds(took)}, {Rate(bytes, took)}");

    /// <summary>A folder's first line names its full path on this PC (review 70: "which bb").</summary>
    public static void SendingFolder(AppLog log, string who, FolderSend folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var links = folder.Skipped > 0 ? $", {folder.Skipped.ToString("N0", CultureInfo.InvariantCulture)} link(s) left out" : string.Empty;
        log.Info(Category, $"{who}: sending the folder {Quoted(folder.Name)} ({Quoted(folder.Root)}): {Files(folder.Files.Count)}, {Bytes(folder.Size)}{links}");
    }

    public static void FolderFileSent(AppLog log, string who, string folder, int number, int files, string path, long bytes) =>
        FolderFile(log, $"{who}: the folder {Quoted(folder)}: file {Count(number, files)} received there: {Quoted(path)} ({Bytes(bytes)})", who, folder, number, files, arriving: false);

    public static void SentFolder(AppLog log, string who, string folder, FileSendResult result, int answered, int files, long bytes, TimeSpan took) =>
        log.Info(Category, $"{who}: the folder {Quoted(folder)}: {Words(result)}: {Count(answered, files)} files, {Bytes(bytes)} in {DirectStory.Seconds(took)}, {Rate(bytes, took)}");

    public static void FolderFileReceived(AppLog log, string who, string folder, int number, int files, string path, long bytes) =>
        FolderFile(log, $"{who}: the folder {Quoted(folder)} arriving: file {Count(number, files)} kept: {Quoted(path)} ({Bytes(bytes)})", who, folder, number, files, arriving: true);

    /// <summary>A folder's file: Info for a folder of up to <see cref="ManyFiles"/> files; past that Debug, and Info at every <see cref="InfoEvery"/>th.</summary>
    private static void FolderFile(AppLog log, string line, string who, string folder, int number, int files, bool arriving)
    {
        if (files <= ManyFiles)
        {
            log.Info(Category, line);
            return;
        }

        log.Debug(Category, line);
        if (number % InfoEvery == 0)
        {
            log.Info(Category, $"{who}: the folder {Quoted(folder)}{(arriving ? " arriving" : string.Empty)}: {Count(number, files)} files");
        }
    }

    private static string Files(int files) => files == 1 ? "1 file" : $"{files.ToString("N0", CultureInfo.InvariantCulture)} files";
}
