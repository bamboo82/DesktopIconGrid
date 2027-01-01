using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Resources;

namespace DesktopIconGrid.Services;

/// <summary>
/// What is said at a start that was not clean (<see cref="LayoutStorage"/>): which bar this is, which others there were and
/// where each file is. Every list is the load's own, so nothing is said of a file that is not so (review 86).
/// </summary>
internal static class HeldStart
{
    /// <summary>A bar by the file it came from, as it fits into a sentence; none is an empty one.</summary>
    public static string Name(LayoutFileKind? kind) => kind is { } kinds && !Enum.IsDefined(kinds)
        ? string.Join(" / ", Enum.GetValues<LayoutFileKind>().Where(one => kinds.HasFlag(one)).Select(one => Name(one))) // it held the same as another
        : kind switch
    {
        LayoutFileKind.Main => Strings.App_LayoutKindMain,
        LayoutFileKind.Backup => Strings.App_LayoutKindBackup,
        LayoutFileKind.Meanwhile => Strings.App_LayoutKindMeanwhile,
        LayoutFileKind.Chosen => Strings.App_LayoutKindChosen,
        _ => Strings.App_LayoutKindEmpty,
    };

    /// <summary>The question while a file cannot be got at: with what the bar would start without it.</summary>
    public static string Busy(LoadResult load) =>
        string.Format(load.IsOutOfReach ? Strings.App_LayoutOutOfReach : Strings.App_LayoutBusy, load.BusyFile, Name(load.Shown), load.Error);

    private const int MostPlaces = 5;

    /// <summary>Files one a line, the first five of them: the rest are in the same folder.</summary>
    private static string Places(string files)
    {
        var all = files.Split('\n');
        return all.Length <= MostPlaces ? files
            : string.Join('\n', all.Take(MostPlaces).Append(string.Format(Strings.App_LayoutAndMore, all.Length - MostPlaces, System.IO.Path.GetDirectoryName(all[0]))));
    }

    /// <summary>What is said once the hold has ended, of files no message has named yet.</summary>
    public static string PutAside(string files) => string.Format(Strings.App_LayoutPutAsideLater, Places(files));

    /// <summary>The start's message, without the question at its end.</summary>
    public static string Describe(LoadResult load)
    {
        var parts = new List<string>
        {
            (load.IsOutOfReach ? string.Format(Strings.App_LayoutNotReached, load.Error)
                : load.Error is not null ? string.Format(Strings.App_LayoutHeldUnreadable, load.Error)
                : load.IsMainMissing ? Strings.App_LayoutHeldMissing
                : Strings.App_LayoutHeldEarlier)
            + "\n" + string.Format(Strings.App_LayoutHeldShown, Name(load.Shown)),
        };
        if (load.AlsoKept.Count > 0)
        {
            parts.Add(string.Format(Strings.App_LayoutHeldOthers, string.Join('\n', load.AlsoKept.Select(kind => "• " + Name(kind)))));
        }

        if (load.UnreadableKeptAt is { } aside)
        {
            parts.Add(string.Format(Strings.App_LayoutPutAside, Places(aside)));
        }

        if (load.LeftAsTheyAre is { } left)
        {
            parts.Add(string.Format(Strings.App_LayoutLeft, Places(left)));
        }

        if (load.SavedBeside is { } beside)
        {
            parts.Add(string.Format(Strings.App_LayoutSavedBeside, beside));
        }

        return string.Join("\n\n", parts);
    }
}
