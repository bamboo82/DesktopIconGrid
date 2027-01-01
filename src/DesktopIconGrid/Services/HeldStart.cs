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
    public static string Name(LayoutFileKind? kind) => kind switch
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

    /// <summary>The start's message, without the question at its end.</summary>
    public static string Describe(LoadResult load)
    {
        var parts = new List<string>
        {
            (load.Error is not null ? string.Format(Strings.App_LayoutHeldUnreadable, load.Error)
                : load.Shown == LayoutFileKind.Main ? Strings.App_LayoutHeldEarlier
                : Strings.App_LayoutHeldMissing)
            + " " + string.Format(Strings.App_LayoutHeldShown, Name(load.Shown)),
        };
        if (load.AlsoKept.Count > 0)
        {
            parts.Add(string.Format(Strings.App_LayoutHeldOthers, string.Join('\n', load.AlsoKept.Select(kind => "• " + Name(kind)))));
        }

        if (load.UnreadableKeptAt is { } aside)
        {
            parts.Add(string.Format(Strings.App_LayoutPutAside, aside));
        }

        if (load.LeftAsTheyAre is { } left)
        {
            parts.Add(string.Format(Strings.App_LayoutLeft, left));
        }

        if (load.SavedBeside is { } beside)
        {
            parts.Add(string.Format(Strings.App_LayoutSavedBeside, beside));
        }

        return string.Join("\n\n", parts);
    }
}
